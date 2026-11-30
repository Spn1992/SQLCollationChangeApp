using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace CollationModifier.Services
{
    public class LoggerService : IDisposable
    {
        private readonly string _logFilePath;
        private readonly Channel<string> _logChannel;
        private readonly Task _processQueueTask;
        private int _flushAttempted;
        private int _availabilityNotified;
        private bool _disposed;

        public event Action? LogAvailabilityChanged;

        public string LogFilePath => _logFilePath;

        public bool HasLogFile => !string.IsNullOrWhiteSpace(_logFilePath) && File.Exists(_logFilePath);

        public bool HasLogDirectory
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_logFilePath))
                {
                    return false;
                }

                try
                {
                    string? directory = Path.GetDirectoryName(_logFilePath);
                    return !string.IsNullOrEmpty(directory) && Directory.Exists(directory);
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool HasAvailableLogTarget() => HasLogFile || HasLogDirectory;

        internal bool IsDisposed => _disposed;

        public LoggerService() : this(null, null)
        {
        }

        public LoggerService(string? customLogFilePath) : this(customLogFilePath, null)
        {
        }

        internal LoggerService(string? customLogFilePath, Func<ChannelReader<string>, Task>? queueProcessor)
        {
            if (!string.IsNullOrWhiteSpace(customLogFilePath))
            {
                _logFilePath = customLogFilePath;
            }
            else
            {
                try
                {
                    var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    var appDirectory = Path.Combine(appDataPath, "CollationModifier");
                    _logFilePath = Path.Combine(appDirectory, $"log_{DateTime.Now:yyyyMMdd}.txt");
                }
                catch (Exception ex)
                {
                    _logFilePath = $"log_{DateTime.Now:yyyyMMdd}.txt";
                    System.Diagnostics.Debug.WriteLine($"Failed to resolve app log directory: {ex.Message}");
                }
            }

            var options = new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            };
            _logChannel = Channel.CreateUnbounded<string>(options);
            _processQueueTask = Task.Run(() => queueProcessor != null
                ? queueProcessor(_logChannel.Reader)
                : ProcessQueueAsync());
        }

        public void LogInfo(string message)
        {
            Log("INFO", message);
        }

        public void LogWarning(string message)
        {
            Log("WARN", message);
        }

        public void LogError(string message, Exception? ex = null)
        {
            Log("ERROR", $"{message}{(ex != null ? $" Exception: {ex.Message}\nStackTrace: {ex.StackTrace}" : "")}");
        }

        private void Log(string level, string message)
        {
            try
            {
                var logEntry = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
                if (!_logChannel.Writer.TryWrite(logEntry))
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to log: {level} - {message}");
                }
            }
            catch
            {
                // Fallback for logger failure (e.g., debug output)
                System.Diagnostics.Debug.WriteLine($"Failed to log: {level} - {message}");
            }
        }

        private async Task ProcessQueueAsync()
        {
            StreamWriter? writer = null;

            try
            {
                while (await _logChannel.Reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    writer = await DrainAndFlushQueueAsync(writer).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Logger background worker encountered error: {ex.Message}");
            }
            finally
            {
                try
                {
                    writer = await DrainAndFlushQueueAsync(writer).ConfigureAwait(false);
                }
                finally
                {
                    DisposeWriter(ref writer);
                }
            }
        }

        private async Task<StreamWriter?> DrainAndFlushQueueAsync(StreamWriter? writer)
        {
            while (_logChannel.Reader.TryRead(out var logEntry))
            {
                if (writer == null)
                {
                    writer = CreateStreamWriter();
                }

                if (writer != null)
                {
                    try
                    {
                        await writer.WriteAsync(logEntry).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to write log entry: {ex.Message}");
                        DisposeWriter(ref writer);
                    }
                }
            }

            if (writer != null)
            {
                try
                {
                    await writer.FlushAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to flush log stream: {ex.Message}");
                    DisposeWriter(ref writer);
                }
            }

            return writer;
        }

        private StreamWriter? CreateStreamWriter()
        {
            try
            {
                var directory = Path.GetDirectoryName(_logFilePath);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var fileStream = new FileStream(
                    _logFilePath,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.ReadWrite,
                    bufferSize: 4096,
                    useAsync: true);

                var writer = new StreamWriter(fileStream, System.Text.Encoding.UTF8);

                if (Interlocked.Exchange(ref _availabilityNotified, 1) == 0)
                {
                    try
                    {
                        LogAvailabilityChanged?.Invoke();
                    }
                    catch
                    {
                        // Never allow UI listeners to disrupt background logging
                    }
                }

                return writer;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to create StreamWriter for log file '{_logFilePath}': {ex.Message}");
                return null;
            }
        }

        private static void DisposeWriter(ref StreamWriter? writer)
        {
            if (writer != null)
            {
                try
                {
                    writer.Dispose();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error disposing StreamWriter: {ex.Message}");
                }
                finally
                {
                    writer = null;
                }
            }
        }

        public void Flush()
        {
            Flush(TimeSpan.FromSeconds(5));
        }

        public void Flush(TimeSpan timeout)
        {
            if (_processQueueTask.IsCompleted)
            {
                _logChannel.Writer.TryComplete();
                return;
            }

            try
            {
                _logChannel.Writer.TryComplete();

                if (_processQueueTask.IsCompleted || Interlocked.Exchange(ref _flushAttempted, 1) != 0)
                {
                    return;
                }

                _processQueueTask.Wait(timeout);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error while flushing logger queue: {ex.Message}");
            }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_disposed) return;

            if (disposing)
            {
                Flush(TimeSpan.FromSeconds(5));
            }

            _disposed = true;
        }
    }
}
