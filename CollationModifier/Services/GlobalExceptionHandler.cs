using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CollationModifier.ViewModels;

namespace CollationModifier.Services
{
    public static class GlobalExceptionHandler
    {
        internal static readonly TimeSpan RedactionRegexTimeout = TimeSpan.FromMilliseconds(250);
        private static readonly TimeSpan DefaultActiveShutdownRecoveryTimeout = TimeSpan.FromSeconds(30);
        private static Task? _pendingShutdownTask;
        private static int _shutdownGate;

        public static Task PendingShutdownTask => Volatile.Read(ref _pendingShutdownTask) ?? Task.CompletedTask;

        internal static readonly Regex CredentialRedactionRegex = new Regex(
            @"\b(?:(?<eqKey>password|pwd|user\s*id|uid)\s*=\s*(?:""(?:[^""]|"""")*""|'(?:[^']|'')*'|['""][^;'""\r\n]+|[^;'""\r\n]*)|(?<colonKey>password|pwd|user\s*id|uid)\s*:\s*(?:""(?:[^""]|"""")*""|'(?:[^']|'')*'|['""][^,\r\n'""]+|[^,\r\n'""]*))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
            RedactionRegexTimeout);

        public static string SanitizeExceptionMessage(string? message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;

            try
            {
                return CredentialRedactionRegex.Replace(
                    message,
                    static match => match.Groups["eqKey"].Success
                        ? $"{match.Groups["eqKey"].Value}=********"
                        : $"{match.Groups["colonKey"].Value}: ********");
            }
            catch (RegexMatchTimeoutException)
            {
                return "[Redacted error message: credential sanitization timed out]";
            }
        }

        public static bool IsFatalException(Exception? ex)
        {
            if (ex == null) return false;

            if (ex is OutOfMemoryException
                || ex is StackOverflowException
                || ex is AccessViolationException)
            {
                return true;
            }

            if (ex is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    if (IsFatalException(inner)) return true;
                }
            }

            if (ex.InnerException != null && IsFatalException(ex.InnerException))
            {
                return true;
            }

            return false;
        }

        public static bool HandleDispatcherException(
            Exception ex,
            LoggerService logger,
            Func<string, string, bool>? promptHandler = null,
            Action? shutdownAction = null)
        {
            if (ex == null) return true;

            if (IsFatalException(ex))
            {
                logger.LogError($"Fatal UI thread exception ({ex.GetType().Name}) encountered. The exception will not be suppressed.", ex);
                FlushLogger(logger, TimeSpan.FromSeconds(5));
                return false;
            }

            logger.LogError("Unhandled UI thread exception caught by DispatcherUnhandledException pipeline.", ex);

            string safeMessage = ErrorFormattingHelper.GetSafeErrorMessage(ex);
            string dialogMessage =
                $"An unexpected application error occurred:\n\n{safeMessage}\n\n" +
                "Would you like to attempt to continue working?\n" +
                "Click 'Yes' to continue your session, or 'No' to close the application.";
            string dialogCaption = "Application Error - Recovery Option";

            bool shouldContinue = promptHandler?.Invoke(dialogMessage, dialogCaption) ?? false;

            if (shouldContinue)
            {
                logger.LogInfo("User elected to continue application session after unhandled UI exception.");
                return true;
            }
            else
            {
                logger.LogInfo("User elected to exit application after unhandled UI exception. Initiating shutdown.");
                MainViewModel.CancelAllActiveOperations(prepareForShutdown: true);

                if (shutdownAction == null)
                {
                    FlushLogger(logger, TimeSpan.FromSeconds(5));
                    return false;
                }

                if (!MainViewModel.HasAnyActiveOperations)
                {
                    FlushLogger(logger, TimeSpan.FromSeconds(5));
                    shutdownAction.Invoke();
                    return true;
                }

                var capturedSyncContext = SynchronizationContext.Current;
                BeginAsyncRecoveryAndShutdown(logger, shutdownAction, capturedSyncContext);
                return true;
            }
        }

        public static async Task<bool> HandleDispatcherExceptionAsync(
            Exception ex,
            LoggerService logger,
            Func<string, string, bool>? promptHandler = null,
            Action? shutdownAction = null)
        {
            bool handled = HandleDispatcherException(ex, logger, promptHandler, shutdownAction);
            await PendingShutdownTask.ConfigureAwait(false);
            return handled;
        }

        private static void BeginAsyncRecoveryAndShutdown(
            LoggerService logger,
            Action shutdownAction,
            SynchronizationContext? capturedSyncContext)
        {
            if (Interlocked.CompareExchange(ref _shutdownGate, 1, 0) != 0)
            {
                return;
            }

            var shutdownTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _pendingShutdownTask, shutdownTcs.Task);
            _ = ExecuteAsyncRecoveryAndShutdownCoreAsync(logger, shutdownAction, capturedSyncContext, shutdownTcs);
        }

        private static async Task ExecuteAsyncRecoveryAndShutdownCoreAsync(
            LoggerService logger,
            Action shutdownAction,
            SynchronizationContext? capturedSyncContext,
            TaskCompletionSource<bool> shutdownTcs)
        {
            try
            {
                bool completed = await MainViewModel
                    .CancelAndWaitForAllActiveOperationsAsync(DefaultActiveShutdownRecoveryTimeout)
                    .ConfigureAwait(false);

                if (!completed)
                {
                    logger.LogWarning("Timed out waiting for active database operations to finish during unhandled UI exception shutdown.");
                }
                else
                {
                    logger.LogInfo("Active database operations completed recovery prior to unhandled UI exception shutdown.");
                }

                FlushLogger(logger, TimeSpan.FromSeconds(5));

                if (capturedSyncContext != null && !ReferenceEquals(SynchronizationContext.Current, capturedSyncContext))
                {
                    var invokeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    capturedSyncContext.Post(
                        static state =>
                        {
                            var (action, completion) = ((Action, TaskCompletionSource<bool>))state!;
                            try
                            {
                                action.Invoke();
                                completion.TrySetResult(true);
                            }
                            catch (Exception invokeEx)
                            {
                                completion.TrySetException(invokeEx);
                            }
                        },
                        (shutdownAction, invokeTcs));
                    await invokeTcs.Task.ConfigureAwait(false);
                }
                else
                {
                    shutdownAction.Invoke();
                }
            }
            catch (Exception shutdownEx)
            {
                System.Diagnostics.Debug.WriteLine($"Error during unhandled UI exception shutdown recovery: {SanitizeExceptionMessage(shutdownEx.Message)}");
            }
            finally
            {
                Volatile.Write(ref _pendingShutdownTask, null);
                Interlocked.Exchange(ref _shutdownGate, 0);
                shutdownTcs.TrySetResult(true);
            }
        }

        public static void HandleAppDomainException(
            object? exceptionObject,
            bool isTerminating,
            LoggerService logger)
        {
            var ex = exceptionObject as Exception
                ?? new Exception($"Unhandled AppDomain error: {SanitizeExceptionMessage(exceptionObject?.ToString())}");
            logger.LogError($"Unhandled AppDomain exception encountered. IsTerminating={isTerminating}", ex);
            FlushLogger(logger, TimeSpan.FromSeconds(5));
        }

        public static void HandleUnobservedTaskException(
            AggregateException? exception,
            Action? setObservedAction,
            LoggerService logger)
        {
            logger.LogError("Unobserved task exception caught by TaskScheduler pipeline.", exception);
            try
            {
                setObservedAction?.Invoke();
            }
            catch (Exception ex)
            {
                logger.LogError("Failed to mark unobserved task exception as observed.", ex);
            }
        }

        public static void FlushLogger(LoggerService logger, TimeSpan timeout)
        {
            try
            {
                logger.Flush(timeout);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to flush logger: {SanitizeExceptionMessage(ex.Message)}");
            }
        }
    }
}
