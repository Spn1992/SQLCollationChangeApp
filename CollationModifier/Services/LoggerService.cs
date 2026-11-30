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
        private bool _disposed;

        public string LogFilePath => _logFilePath;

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
            Log("INFO", GlobalExceptionHandler.SanitizeExceptionMessage(message));
        }

        public void LogWarning(string message)
        {
            Log("WARN", GlobalExceptionHandler.SanitizeExceptionMessage(message));
        }

        public void LogError(string message, Exception? ex = null)
        {
            Log("ERROR", FormatRedactedErrorLog(message, ex));
        }

        private static string FormatRedactedErrorLog(string message, Exception? ex)
        {
            string safeMessage = GlobalExceptionHandler.SanitizeExceptionMessage(message);
            if (ex == null)
            {
                return safeMessage;
            }

            var sb = new System.Text.StringBuilder();
            sb.Append(safeMessage);
            sb.Append(" Exception: ");
            sb.Append(GlobalExceptionHandler.SanitizeExceptionMessage(ex.Message));
            sb.Append("\nStackTrace: ");
            sb.Append(GlobalExceptionHandler.SanitizeExceptionMessage(ex.StackTrace));

            AppendInnerExceptionsForLog(sb, ex);

            return GlobalExceptionHandler.SanitizeExceptionMessage(sb.ToString());
        }

        private static void AppendInnerExceptionsForLog(System.Text.StringBuilder sb, Exception ex)
        {
            if (ex is AggregateException aggEx)
            {
                var flattened = aggEx.Flatten().InnerExceptions;
                for (int i = 0; i < flattened.Count; i++)
                {
                    var inner = flattened[i];
                    sb.Append($"\nInnerException[{i + 1}] ({inner.GetType().FullName}): ");
                    sb.Append(GlobalExceptionHandler.SanitizeExceptionMessage(inner.Message));
                    if (!string.IsNullOrWhiteSpace(inner.StackTrace))
                    {
                        sb.Append("\nInnerStackTrace: ");
                        sb.Append(GlobalExceptionHandler.SanitizeExceptionMessage(inner.StackTrace));
                    }
                    if (inner.InnerException != null)
                    {
                        AppendInnerExceptionsForLog(sb, inner);
                    }
                }
            }
            else if (ex.InnerException != null)
            {
                var current = ex.InnerException;
                int depth = 1;
                while (current != null && depth <= 10)
                {
                    sb.Append($"\nInnerException[{depth}] ({current.GetType().FullName}): ");
                    sb.Append(GlobalExceptionHandler.SanitizeExceptionMessage(current.Message));
                    if (!string.IsNullOrWhiteSpace(current.StackTrace))
                    {
                        sb.Append("\nInnerStackTrace: ");
                        sb.Append(GlobalExceptionHandler.SanitizeExceptionMessage(current.StackTrace));
                    }

                    if (current is AggregateException nestedAgg)
                    {
                        AppendInnerExceptionsForLog(sb, nestedAgg);
                        break;
                    }

                    current = current.InnerException;
                    depth++;
                }
            }
        }

        private void Log(string level, string message)
        {
            string safeMessage = GlobalExceptionHandler.SanitizeExceptionMessage(message);
            try
            {
                var logEntry = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {safeMessage}{Environment.NewLine}";
                if (!_logChannel.Writer.TryWrite(logEntry))
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to log: {level} - {safeMessage}");
                }
            }
            catch
            {
                // Fallback for logger failure (e.g., debug output)
                System.Diagnostics.Debug.WriteLine($"Failed to log: {level} - {safeMessage}");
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
