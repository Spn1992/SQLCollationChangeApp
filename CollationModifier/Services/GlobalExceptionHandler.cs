using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CollationModifier.Services
{
    public static class GlobalExceptionHandler
    {
        private static readonly char[] RedactionTriggerChars = { '=', ':', '\'', '"' };

        internal static readonly TimeSpan RedactionRegexTimeout = TimeSpan.FromMilliseconds(250);

        internal static readonly Regex CredentialRedactionRegex = new Regex(
            @"(?<![A-Za-z0-9])(?:(?<eqKey>password|pwd|user\s*id|uid)\s*=\s*(?!\*{8}(?:$|[\s,;.:!?\)\]}'""]))(?:""(?:[^""]|"""")*""|'(?:[^']|'')*'|['""][^;'""\r\n]+|[^;'""\r\n)]*)|(?<colonKey>password|pwd|user\s*id|uid)\s*:\s*(?!\*{8}(?:$|[\s,;.:!?\)\]}'""]))(?:""(?:[^""]|"""")*""|'(?:[^']|'')*'|['""][^,\r\n)'""]+|[^\s,)\r\n'""]+))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
            RedactionRegexTimeout);

        private static readonly Regex SqlLoginFailedUserRegex = new Regex(
            @"(Login\s+failed\s+for\s+user\s+)(?:'(?!\*{8}')[^'\r\n]*'|""(?!\*{8}"")[^""\r\n]*"")",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
            RedactionRegexTimeout);

        private static readonly Regex MaskedCredentialMarkerRegex = new Regex(
            @"(?:(?<![A-Za-z0-9])(?:password|pwd|user\s*id|uid)\s*[=:]\s*\*{8}|Login\s+failed\s+for\s+user\s+['""]\*{8}['""])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
            RedactionRegexTimeout);

        public static string SanitizeExceptionMessage(string? message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;

            if (message.IndexOfAny(RedactionTriggerChars) < 0)
            {
                return message;
            }

            try
            {
                string sanitized = CredentialRedactionRegex.Replace(
                    message,
                    static match => match.Groups["eqKey"].Success
                        ? $"{match.Groups["eqKey"].Value}=********"
                        : $"{match.Groups["colonKey"].Value}: ********");

                return SqlLoginFailedUserRegex.Replace(sanitized, "${1}'********'");
            }
            catch (RegexMatchTimeoutException)
            {
                return "[Redacted error message: credential sanitization timed out]";
            }
        }

        public static bool ContainsSensitiveCredentials(string? message)
        {
            if (string.IsNullOrEmpty(message)) return false;

            if (message.IndexOfAny(RedactionTriggerChars) < 0)
            {
                return false;
            }

            string sanitized = SanitizeExceptionMessage(message);
            return !string.Equals(sanitized, message, StringComparison.Ordinal);
        }

        public static bool ContainsCredentialMarkers(string? message)
        {
            if (string.IsNullOrEmpty(message)) return false;

            if (ContainsSensitiveCredentials(message))
            {
                return true;
            }

            try
            {
                return MaskedCredentialMarkerRegex.IsMatch(message);
            }
            catch (RegexMatchTimeoutException)
            {
                return true;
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
                FlushLogger(logger, TimeSpan.FromSeconds(5));
                if (shutdownAction != null)
                {
                    shutdownAction.Invoke();
                    return true;
                }
                return false;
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
