using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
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
        private bool _disposed;

        public string LogFilePath => _logFilePath;

        public string LogDirectoryPath
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_logFilePath))
                {
                    return string.Empty;
                }

                try
                {
                    string? directory = Path.GetDirectoryName(_logFilePath);
                    if (!string.IsNullOrWhiteSpace(directory))
                    {
                        return directory;
                    }

                    string fullPath = Path.GetFullPath(_logFilePath);
                    return Path.GetDirectoryName(fullPath) ?? string.Empty;
                }
                catch
                {
                    return string.Empty;
                }
            }
        }

        public string LogFileName
        {
            get
            {
                if (string.IsNullOrWhiteSpace(_logFilePath))
                {
                    return string.Empty;
                }

                try
                {
                    return Path.GetFileName(_logFilePath);
                }
                catch
                {
                    return _logFilePath;
                }
            }
        }

        public bool LogFileExists()
        {
            return !string.IsNullOrWhiteSpace(_logFilePath) && File.Exists(_logFilePath);
        }

        public bool LogDirectoryExists()
        {
            string directory = LogDirectoryPath;
            return !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory);
        }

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
                    System.Diagnostics.Debug.WriteLine($"Failed to resolve app log directory: {GlobalExceptionHandler.SanitizeExceptionMessage(ex.Message)}");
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
            var safeMessage = GlobalExceptionHandler.SanitizeExceptionMessage(message);
            if (ex == null)
            {
                Log("ERROR", safeMessage);
                return;
            }

            var sb = new StringBuilder();
            sb.Append(safeMessage);
            sb.Append(" Exception: ");
            sb.Append(GlobalExceptionHandler.SanitizeExceptionMessage(ex.Message));
            sb.Append("\nStackTrace: ");
            sb.Append(GlobalExceptionHandler.SanitizeExceptionMessage(ex.StackTrace));

            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance) { ex };
            AppendSanitizedExceptionChain(sb, ex, visited);

            Log("ERROR", sb.ToString());
        }

        private static void AppendSanitizedExceptionChain(StringBuilder sb, Exception current, HashSet<Exception> visited)
        {
            if (current is AggregateException aggEx)
            {
                var flattened = aggEx.Flatten().InnerExceptions;
                for (int i = 0; i < flattened.Count; i++)
                {
                    var inner = flattened[i];
                    if (inner == null || !visited.Add(inner))
                    {
                        continue;
                    }

                    sb.Append($"\nInnerException[{i}]: ({inner.GetType().FullName}) {GlobalExceptionHandler.SanitizeExceptionMessage(inner.Message)}");
                    if (!string.IsNullOrWhiteSpace(inner.StackTrace))
                    {
                        sb.Append($"\nInnerStackTrace[{i}]: {GlobalExceptionHandler.SanitizeExceptionMessage(inner.StackTrace)}");
                    }

                    AppendSanitizedExceptionChain(sb, inner, visited);
                }
            }
            else if (current.InnerException != null && visited.Add(current.InnerException))
            {
                var inner = current.InnerException;
                sb.Append($"\nInnerException: ({inner.GetType().FullName}) {GlobalExceptionHandler.SanitizeExceptionMessage(inner.Message)}");
                if (!string.IsNullOrWhiteSpace(inner.StackTrace))
                {
                    sb.Append($"\nInnerStackTrace: {GlobalExceptionHandler.SanitizeExceptionMessage(inner.StackTrace)}");
                }

                AppendSanitizedExceptionChain(sb, inner, visited);
            }
        }

        private void Log(string level, string message)
        {
            var sanitizedMessage = GlobalExceptionHandler.SanitizeExceptionMessage(message);
            try
            {
                var logEntry = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {sanitizedMessage}{Environment.NewLine}";
                if (!_logChannel.Writer.TryWrite(logEntry))
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to log: {level} - {sanitizedMessage}");
                }
            }
            catch
            {
                // Fallback for logger failure (e.g., debug output)
                System.Diagnostics.Debug.WriteLine($"Failed to log: {level} - {sanitizedMessage}");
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
                    FileShare.Read,
                    bufferSize: 4096,
                    useAsync: true);

                return new StreamWriter(fileStream, System.Text.Encoding.UTF8);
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
