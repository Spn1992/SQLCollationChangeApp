using CollationModifier.Exceptions;
using CollationModifier.Services;
using System;
using System.Collections.Generic;
using System.Text;

namespace CollationModifier
{
    public static class ErrorFormattingHelper
    {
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

            return sb.ToString().TrimEnd();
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
            return ("Connection error occurred.", $"Error: {summary}", detailed);
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatLoadDatabasesError(Exception ex)
        {
            string summary = GetSafeErrorMessage(ex);
            string detailed = GetDetailedErrorText(ex);
            return ("Failed to load databases.", $"Failed to load databases: {summary}", detailed);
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
                    string lockWarning = isSingleUserLocked ? " WARNING: Database remains locked in SINGLE_USER mode." : "";
                    string status = $"Process failed: {primarySummary}. CRITICAL: Auto-restore also failed: {restoreSummary}.{lockWarning}";
                    string detailed = $"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\n=== CRITICAL: Auto-restore failed ({backupFile}) ===\n{detailedRestore}\n\n{lockWarning.Trim()}";
                    return (status, status, detailed.Trim());
                }
                else
                {
                    if (isSingleUserLocked)
                    {
                        string status = $"Process failed: {primarySummary}. WARNING: Database remains locked in SINGLE_USER mode.";
                        string detailed = $"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\nWARNING: Database remains locked in SINGLE_USER mode.";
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
                string lockWarning = isSingleUserLocked ? " WARNING: Database remains locked in SINGLE_USER mode." : "";
                string status = $"Process failed before backup: {primarySummary}.{lockWarning}";
                if (ex is PreflightValidationException)
                {
                    string preflightDetailed = string.IsNullOrEmpty(lockWarning)
                        ? detailedPrimary
                        : $"{detailedPrimary}\n\n{lockWarning.Trim()}";
                    return (status, status, preflightDetailed.Trim());
                }

                string detailed = $"Process failed before backup: {primarySummary}\n\n=== Error Details ===\n{detailedPrimary}\n\n{lockWarning.Trim()}";
                return (status, status, detailed.Trim());
            }
        }
    }
}
