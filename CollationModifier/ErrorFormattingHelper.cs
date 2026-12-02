using CollationModifier.Exceptions;
using CollationModifier.Services;
using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Net.Sockets;
using System.Text;

namespace CollationModifier
{
    public static class ErrorFormattingHelper
    {
        public const string SingleUserLockWarning = "WARNING: Database remains locked in SINGLE_USER mode.";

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

            return GlobalExceptionHandler.SanitizeExceptionMessage(message);
        }

        private static void AppendSafeInnerMessages(ref string message, Exception current, HashSet<Exception> visited)
        {
            if (current is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    if (inner == null || !visited.Add(inner))
                    {
                        continue;
                    }

                    string safeInner = GlobalExceptionHandler.SanitizeExceptionMessage(inner.Message);
                    if (!string.IsNullOrWhiteSpace(safeInner) &&
                        !message.Contains(safeInner, StringComparison.Ordinal))
                    {
                        message += $" ({safeInner})";
                    }

                    AppendSafeInnerMessages(ref message, inner, visited);
                }
            }
            else if (current.InnerException != null && visited.Add(current.InnerException))
            {
                var inner = current.InnerException;
                string safeInner = GlobalExceptionHandler.SanitizeExceptionMessage(inner.Message);
                if (!string.IsNullOrWhiteSpace(safeInner) &&
                    !message.Contains(safeInner, StringComparison.Ordinal))
                {
                    message += $" ({safeInner})";
                }

                AppendSafeInnerMessages(ref message, inner, visited);
            }
        }

        public static string GetDetailedErrorText(Exception? ex)
        {
            if (ex == null) return "An unknown error occurred.";

            if (ex is PreflightValidationException preflightEx)
            {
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
                var innerExceptions = aggEx.Flatten().InnerExceptions;
                if (innerExceptions.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("Inner Exceptions:");
                    int index = 1;
                    foreach (var inner in innerExceptions)
                    {
                        if (inner == null || !visited.Add(inner))
                        {
                            continue;
                        }

                        sb.AppendLine($"  [{index++}] {inner.GetType().FullName}: {GlobalExceptionHandler.SanitizeExceptionMessage(inner.Message)}");
                        if (!string.IsNullOrWhiteSpace(inner.StackTrace))
                        {
                            sb.AppendLine($"      Stack Trace:\n{GlobalExceptionHandler.SanitizeExceptionMessage(inner.StackTrace)}");
                        }

                        AppendNestedDetailedInnerExceptions(sb, inner, visited, ref index);
                    }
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

            return GlobalExceptionHandler.SanitizeExceptionMessage(sb.ToString().TrimEnd());
        }

        public static bool IsConnectionOrLoginError(Exception? ex)
        {
            if (ex == null) return false;

            if (ex is ArgumentException || ex is SocketException || ex is Win32Exception || ex is TimeoutException)
            {
                return true;
            }

            if (ex is SqlException sqlEx)
            {
                if (IsSqlLoginOrTransportErrorNumber(sqlEx.Number) || sqlEx.Class >= 20)
                {
                    return true;
                }

                foreach (SqlError err in sqlEx.Errors)
                {
                    if (IsSqlLoginOrTransportErrorNumber(err.Number) || err.Class >= 20)
                    {
                        return true;
                    }
                }
            }

            string msg = ex.Message ?? string.Empty;
            if (msg.IndexOf("login failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("requested by the login", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("user default database", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("network-related", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("transport-level", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("server was not found", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("could not open a connection", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("connection attempt failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("actively refused", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (ex is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    if (IsConnectionOrLoginError(inner)) return true;
                }
            }

            if (ex.InnerException != null && IsConnectionOrLoginError(ex.InnerException))
            {
                return true;
            }

            return false;
        }

        private static bool IsSqlLoginOrTransportErrorNumber(int errorNumber)
        {
            return errorNumber switch
            {
                // Login & authentication failures (including 4060 requested database login failure & 4064 default database login failure)
                18456 or 4060 or 4064 or 18452 or 18470 or 18486 or 18487 or 18488 => true,
                // Network / transport / timeout / endpoint failures
                -2 or -1 or 2 or 53 or 64 or 233 or 258 or 10053 or 10054 or 10060 or 10061 or 11001 or 40197 or 40501 or 40613 => true,
                _ => false
            };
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
                    foreach (var flatInner in nestedAgg.Flatten().InnerExceptions)
                    {
                        if (flatInner == null || !visited.Add(flatInner))
                        {
                            continue;
                        }

                        sb.AppendLine($"  [{index++}] {flatInner.GetType().FullName}: {GlobalExceptionHandler.SanitizeExceptionMessage(flatInner.Message)}");
                        if (!string.IsNullOrWhiteSpace(flatInner.StackTrace))
                        {
                            sb.AppendLine($"      Stack Trace:\n{GlobalExceptionHandler.SanitizeExceptionMessage(flatInner.StackTrace)}");
                        }

                        AppendNestedDetailedInnerExceptions(sb, flatInner, visited, ref index);
                    }
                    break;
                }

                sb.AppendLine($"  [{index++}] {inner.GetType().FullName}: {GlobalExceptionHandler.SanitizeExceptionMessage(inner.Message)}");
                if (!string.IsNullOrWhiteSpace(inner.StackTrace))
                {
                    sb.AppendLine($"      Stack Trace:\n{GlobalExceptionHandler.SanitizeExceptionMessage(inner.StackTrace)}");
                }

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
                sb.AppendLine($"  {current.GetType().FullName}: {GlobalExceptionHandler.SanitizeExceptionMessage(current.Message)}");
                if (!string.IsNullOrWhiteSpace(current.StackTrace))
                {
                    sb.AppendLine($"  Stack Trace:\n{GlobalExceptionHandler.SanitizeExceptionMessage(current.StackTrace)}");
                }

                if (current is AggregateException nestedAgg)
                {
                    int index = 1;
                    foreach (var flatInner in nestedAgg.Flatten().InnerExceptions)
                    {
                        if (flatInner == null || !visited.Add(flatInner))
                        {
                            continue;
                        }

                        sb.AppendLine($"  [{index++}] {flatInner.GetType().FullName}: {GlobalExceptionHandler.SanitizeExceptionMessage(flatInner.Message)}");
                        if (!string.IsNullOrWhiteSpace(flatInner.StackTrace))
                        {
                            sb.AppendLine($"      Stack Trace:\n{GlobalExceptionHandler.SanitizeExceptionMessage(flatInner.StackTrace)}");
                        }

                        AppendNestedDetailedInnerExceptions(sb, flatInner, visited, ref index);
                    }
                    break;
                }

                current = current.InnerException;
            }
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatConnectionError(Exception ex)
        {
            string summary = GetSafeErrorMessage(ex);
            string detailed = GetDetailedErrorText(ex);
            string status = GlobalExceptionHandler.SanitizeExceptionMessage($"Connection error: {summary}");
            return (status, status, detailed);
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatLoadDatabasesError(Exception ex)
        {
            string summary = GetSafeErrorMessage(ex);
            string detailed = GetDetailedErrorText(ex);
            string status = GlobalExceptionHandler.SanitizeExceptionMessage($"Failed to load databases: {summary}");
            return (status, status, detailed);
        }

        public static bool IsSingleUserLockState(Exception? ex)
        {
            if (ex == null) return false;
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
            string primarySummary = GetSafeErrorMessage(ex);
            string detailedPrimary = GetDetailedErrorText(ex);
            string? sanitizedBackupFile = backupFile != null ? GlobalExceptionHandler.SanitizeExceptionMessage(backupFile) : null;
            bool isSingleUserLocked = IsSingleUserLockState(ex) || IsSingleUserLockState(restoreEx);

            if (sanitizedBackupFile != null)
            {
                if (restoreEx != null)
                {
                    string restoreSummary = GetSafeErrorMessage(restoreEx);
                    string detailedRestore = GetDetailedErrorText(restoreEx);
                    string body = $"Process failed: {primarySummary}. CRITICAL: Auto-restore also failed: {restoreSummary}.";
                    string status = isSingleUserLocked ? $"{SingleUserLockWarning} {body}" : body;
                    string detailed = isSingleUserLocked
                        ? $"{SingleUserLockWarning}\n\nProcess failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\n=== CRITICAL: Auto-restore failed ({sanitizedBackupFile}) ===\n{detailedRestore}"
                        : $"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\n=== CRITICAL: Auto-restore failed ({sanitizedBackupFile}) ===\n{detailedRestore}";
                    status = GlobalExceptionHandler.SanitizeExceptionMessage(status);
                    detailed = GlobalExceptionHandler.SanitizeExceptionMessage(detailed.Trim());
                    return (status, status, detailed);
                }
                else
                {
                    if (isSingleUserLocked)
                    {
                        string status = GlobalExceptionHandler.SanitizeExceptionMessage($"{SingleUserLockWarning} Process failed: {primarySummary}.");
                        string detailed = GlobalExceptionHandler.SanitizeExceptionMessage($"{SingleUserLockWarning}\n\nProcess failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}");
                        return (status, status, detailed);
                    }
                    else
                    {
                        string status = GlobalExceptionHandler.SanitizeExceptionMessage($"Process failed: {primarySummary}. Database restored to MULTI_USER mode successfully.");
                        string detailed = GlobalExceptionHandler.SanitizeExceptionMessage($"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\nDatabase was restored to MULTI_USER mode successfully from backup: {sanitizedBackupFile}");
                        return (status, status, detailed);
                    }
                }
            }
            else
            {
                string body = $"Process failed before backup: {primarySummary}.";
                string status = isSingleUserLocked ? $"{SingleUserLockWarning} {body}" : body;
                status = GlobalExceptionHandler.SanitizeExceptionMessage(status);
                if (ex is PreflightValidationException)
                {
                    string preflightDetailed = isSingleUserLocked
                        ? $"{SingleUserLockWarning}\n\n{detailedPrimary}"
                        : detailedPrimary;
                    return (status, status, GlobalExceptionHandler.SanitizeExceptionMessage(preflightDetailed.Trim()));
                }

                string detailed = isSingleUserLocked
                    ? $"{SingleUserLockWarning}\n\nProcess failed before backup: {primarySummary}\n\n=== Error Details ===\n{detailedPrimary}"
                    : $"Process failed before backup: {primarySummary}\n\n=== Error Details ===\n{detailedPrimary}";
                return (status, status, GlobalExceptionHandler.SanitizeExceptionMessage(detailed.Trim()));
            }
        }
    }
}
