using CollationModifier.Exceptions;
using CollationModifier.Services;
using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace CollationModifier
{
    public static class ErrorFormattingHelper
    {
        public const string SingleUserLockWarningPrefix = "WARNING: Database remains locked in SINGLE_USER mode.";
        public static string GetSafeErrorMessage(Exception? ex)
        {
            if (ex == null) return "An unknown error occurred.";

            string message = GlobalExceptionHandler.SanitizeExceptionMessage(ex.Message);
            if (string.IsNullOrWhiteSpace(message))
            {
                message = ex.GetType().Name;
            }

            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance) { ex };
            AppendSafeInnerMessages(ref message, ex, visited);

            return message;
        }

        private static void AppendSafeInnerMessages(ref string message, Exception current, HashSet<Exception> visited)
        {
            if (current is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    AppendSafeInnerException(ref message, inner, visited);
                }
            }
            else
            {
                AppendSafeInnerException(ref message, current.InnerException, visited);
            }
        }

        private static void AppendSafeInnerException(ref string message, Exception? inner, HashSet<Exception> visited)
        {
            if (inner == null || !visited.Add(inner))
            {
                return;
            }

            string safeInner = GlobalExceptionHandler.SanitizeExceptionMessage(inner.Message);
            if (!string.IsNullOrWhiteSpace(safeInner) &&
                !message.Contains(safeInner, StringComparison.Ordinal))
            {
                message += $" ({safeInner})";
            }

            AppendSafeInnerMessages(ref message, inner, visited);
        }

        public static string GetDetailedErrorText(Exception? ex)
        {
            if (ex == null) return "An unknown error occurred.";

            if (ex is PreflightValidationException preflightEx)
            {
                if (!string.IsNullOrWhiteSpace(preflightEx.DiagnosticSummary))
                {
                    return GlobalExceptionHandler.SanitizeExceptionMessage(preflightEx.DiagnosticSummary).TrimEnd();
                }

                if (preflightEx.Report != null)
                {
                    return GlobalExceptionHandler.SanitizeExceptionMessage(preflightEx.Report.GetDiagnosticSummary()).TrimEnd();
                }

                string safePreflightMessage = GlobalExceptionHandler.SanitizeExceptionMessage(preflightEx.Message);
                return !string.IsNullOrWhiteSpace(safePreflightMessage)
                    ? safePreflightMessage.TrimEnd()
                    : "Pre-flight validation failed.";
            }

            var sb = new StringBuilder();
            sb.AppendLine($"Error Type: {ex.GetType().FullName}");
            sb.AppendLine($"Message: {GlobalExceptionHandler.SanitizeExceptionMessage(ex.Message)}");

            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance) { ex };

            if (ex is AggregateException aggEx)
            {
                if (aggEx.Flatten().InnerExceptions.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("Inner Exceptions:");
                    int index = 1;
                    AppendFlattenedDetailedInnerExceptions(sb, aggEx, visited, ref index);
                }
            }
            else if (ex.InnerException != null)
            {
                sb.AppendLine();
                sb.AppendLine("Inner Exception:");
                AppendChainedDetailedInnerExceptions(sb, ex.InnerException, visited);
            }

            if (!string.IsNullOrWhiteSpace(ex.StackTrace))
            {
                sb.AppendLine();
                sb.AppendLine("Stack Trace:");
                sb.AppendLine(GlobalExceptionHandler.SanitizeExceptionMessage(ex.StackTrace));
            }

            return sb.ToString().TrimEnd();
        }

        private static void AppendDetailedExceptionEntry(
            StringBuilder sb,
            Exception exception,
            string entryPrefix,
            string stackTracePrefix)
        {
            sb.AppendLine($"{entryPrefix}{exception.GetType().FullName}: {GlobalExceptionHandler.SanitizeExceptionMessage(exception.Message)}");
            if (!string.IsNullOrWhiteSpace(exception.StackTrace))
            {
                sb.AppendLine($"{stackTracePrefix}Stack Trace:\n{GlobalExceptionHandler.SanitizeExceptionMessage(exception.StackTrace)}");
            }
        }

        private static void AppendFlattenedDetailedInnerExceptions(
            StringBuilder sb,
            AggregateException aggEx,
            HashSet<Exception> visited,
            ref int index)
        {
            foreach (var inner in aggEx.Flatten().InnerExceptions)
            {
                if (inner == null || !visited.Add(inner))
                {
                    continue;
                }

                AppendDetailedExceptionEntry(sb, inner, $"  [{index++}] ", "      ");
                AppendNestedDetailedInnerExceptions(sb, inner, visited, ref index);
            }
        }

        private static void AppendNestedDetailedInnerExceptions(
            StringBuilder sb,
            Exception parent,
            HashSet<Exception> visited,
            ref int index)
        {
            var inner = parent.InnerException;
            while (inner != null && visited.Add(inner))
            {
                if (inner is AggregateException nestedAgg)
                {
                    AppendFlattenedDetailedInnerExceptions(sb, nestedAgg, visited, ref index);
                    break;
                }

                AppendDetailedExceptionEntry(sb, inner, $"  [{index++}] ", "      ");
                inner = inner.InnerException;
            }
        }

        private static void AppendChainedDetailedInnerExceptions(
            StringBuilder sb,
            Exception? firstInner,
            HashSet<Exception> visited)
        {
            var current = firstInner;
            while (current != null && visited.Add(current))
            {
                AppendDetailedExceptionEntry(sb, current, "  ", "  ");

                if (current is AggregateException nestedAgg)
                {
                    int index = 1;
                    AppendFlattenedDetailedInnerExceptions(sb, nestedAgg, visited, ref index);
                    break;
                }

                current = current.InnerException;
            }
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatConnectionError(Exception ex)
        {
            string summary = GetSafeErrorMessage(ex);
            string detailed = GetDetailedErrorText(ex);
            string status = $"Connection error occurred: {summary}";
            return (status, status, detailed);
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatLoadDatabasesError(Exception ex)
        {
            string summary = GetSafeErrorMessage(ex);
            string detailed = GetDetailedErrorText(ex);
            string status = $"Failed to load databases: {summary}";
            return (status, status, detailed);
        }

        public static bool IsConnectionOrLoginFailure(Exception? ex)
        {
            if (ex == null)
            {
                return false;
            }

            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            return IsConnectionOrLoginFailureCore(ex, visited);
        }

        private static bool IsConnectionOrLoginFailureCore(Exception? ex, HashSet<Exception> visited)
        {
            if (ex == null || !visited.Add(ex))
            {
                return false;
            }

            if (ex is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    if (IsConnectionOrLoginFailureCore(inner, visited))
                    {
                        return true;
                    }
                }
            }

            if (ex is ArgumentException ||
                ex is AuthenticationException ||
                ex is SocketException ||
                ex is Win32Exception ||
                ex is TimeoutException)
            {
                return true;
            }

            if (ex is SqlException sqlEx)
            {
                if (IsSqlConnectionOrLoginErrorNumber(sqlEx.Number) || sqlEx.Class >= 20)
                {
                    return true;
                }

                foreach (SqlError error in sqlEx.Errors)
                {
                    if (error != null && (IsSqlConnectionOrLoginErrorNumber(error.Number) || error.Class >= 20))
                    {
                        return true;
                    }
                }
            }

            string msg = ex.Message ?? string.Empty;
            if (msg.IndexOf("login failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("cannot open user default database", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("requested by the login", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("network-related", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("instance-specific", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("transport-level", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("tcp provider", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("named pipes provider", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("ssl provider", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("certificate chain", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("remote certificate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("target principal name", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("connection timeout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("establishing a connection", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("server was not found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("forcibly closed by the remote host", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return IsConnectionOrLoginFailureCore(ex.InnerException, visited);
        }

        private static bool IsSqlConnectionOrLoginErrorNumber(int errorNumber)
        {
            return errorNumber switch
            {
                18456 or 4060 or 4064 or 18452 or 18470 or 18486 or 18487 or 18488 => true,
                -1 or -2 or 2 or 53 or 64 or 233 or 10053 or 10054 or 10060 or 10061 or -2146893019 => true,
                _ => false
            };
        }

        public static bool IsSingleUserLockState(Exception? ex)
        {
            if (ex == null || ex is PreflightValidationException) return false;
            if (ex is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    if (IsSingleUserLockState(inner)) return true;
                }
            }
            string msg = ex.Message ?? string.Empty;
            return msg.IndexOf("SINGLE_USER", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("reset failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("emergency MULTI_USER reset", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatProcessError(Exception ex, string? backupFile, Exception? restoreEx = null)
        {
            if (ex is PreflightValidationException preflightEx && backupFile == null)
            {
                string singleLineSummary = preflightEx.Report != null
                    ? GlobalExceptionHandler.SanitizeExceptionMessage(preflightEx.Report.GetSingleLineFailureSummary())
                    : Models.PreflightReport.NormalizeSingleLine(GetSafeErrorMessage(preflightEx), Models.PreflightReport.MaxRenderedDetailLength);

                if (string.IsNullOrWhiteSpace(singleLineSummary))
                {
                    singleLineSummary = "Pre-flight validation failed";
                }

                string status = $"Process failed before backup: {singleLineSummary.TrimEnd('.')}.";
                string detailed = GetDetailedErrorText(preflightEx);
                return (status, status, detailed);
            }

            string primarySummary = GetSafeErrorMessage(ex);
            string detailedPrimary = GetDetailedErrorText(ex);
            bool isSingleUserLocked = IsSingleUserLockState(ex) || IsSingleUserLockState(restoreEx);

            if (backupFile != null)
            {
                if (restoreEx != null)
                {
                    string restoreSummary = GetSafeErrorMessage(restoreEx);
                    string detailedRestore = GetDetailedErrorText(restoreEx);
                    string lockPrefix = isSingleUserLocked ? $"{SingleUserLockWarningPrefix} " : string.Empty;
                    string status = $"{lockPrefix}Process failed: {primarySummary}. CRITICAL: Auto-restore also failed: {restoreSummary}.";
                    string detailed = isSingleUserLocked
                        ? $"{SingleUserLockWarningPrefix}\n\nProcess failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\n=== CRITICAL: Auto-restore failed ({backupFile}) ===\n{detailedRestore}"
                        : $"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\n=== CRITICAL: Auto-restore failed ({backupFile}) ===\n{detailedRestore}";
                    return (status, status, detailed.Trim());
                }
                else
                {
                    if (isSingleUserLocked)
                    {
                        string status = $"{SingleUserLockWarningPrefix} Process failed: {primarySummary}.";
                        string detailed = $"{SingleUserLockWarningPrefix}\n\nProcess failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}";
                        return (status, status, detailed);
                    }
                    else
                    {
                        string status = $"Process failed: {primarySummary}. Database restored to MULTI_USER mode successfully.";
                        string detailed = $"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\nDatabase was restored to MULTI_USER mode successfully from backup: {backupFile}";
                        return (status, status, detailed);
                    }
                }
            }
            else
            {
                string lockPrefix = isSingleUserLocked ? $"{SingleUserLockWarningPrefix} " : string.Empty;
                string status = $"{lockPrefix}Process failed before backup: {primarySummary}.";
                if (ex is PreflightValidationException)
                {
                    string preflightDetailed = isSingleUserLocked
                        ? $"{SingleUserLockWarningPrefix}\n\n{detailedPrimary}"
                        : detailedPrimary;
                    return (status, status, preflightDetailed.Trim());
                }

                string detailed = isSingleUserLocked
                    ? $"{SingleUserLockWarningPrefix}\n\nProcess failed before backup: {primarySummary}\n\n=== Error Details ===\n{detailedPrimary}"
                    : $"Process failed before backup: {primarySummary}\n\n=== Error Details ===\n{detailedPrimary}";
                return (status, status, detailed.Trim());
            }
        }
    }
}
