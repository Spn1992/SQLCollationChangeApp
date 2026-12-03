using CollationModifier.Exceptions;
using CollationModifier.Services;
using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;

namespace CollationModifier
{
    public static class ErrorFormattingHelper
    {
        private static readonly Regex DefaultClrExceptionMessageRegex = new Regex(
            @"^Exception of type '[A-Za-z0-9_.+`\[\], ]+' was thrown\.$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal readonly struct MappedSqlErrorInfo
        {
            public MappedSqlErrorInfo(
                int errorNumber,
                bool isCatalogError,
                string shortSummary,
                string connectionStatusText,
                string loadDatabasesStatusText,
                string cause,
                string recommendedActions)
            {
                ErrorNumber = errorNumber;
                IsCatalogError = isCatalogError;
                ShortSummary = shortSummary;
                ConnectionStatusText = connectionStatusText;
                LoadDatabasesStatusText = loadDatabasesStatusText;
                Cause = cause;
                RecommendedActions = recommendedActions;
            }

            public int ErrorNumber { get; }
            public bool IsCatalogError { get; }
            public string ShortSummary { get; }
            public string ConnectionStatusText { get; }
            public string LoadDatabasesStatusText { get; }
            public string Cause { get; }
            public string RecommendedActions { get; }
        }

        public static string GetSafeErrorMessage(Exception? ex)
        {
            if (ex == null) return "An unknown error occurred.";

            string message = SanitizePlainExceptionMessage(ex);
            if (string.IsNullOrWhiteSpace(message))
            {
                message = "An unexpected error occurred.";
            }

            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance) { ex };
            AppendSafeInnerMessages(ref message, ex, visited);

            return message;
        }

        private static string SanitizePlainExceptionMessage(Exception ex)
        {
            string raw = ex.Message ?? string.Empty;
            if (string.IsNullOrWhiteSpace(raw) || DefaultClrExceptionMessageRegex.IsMatch(raw.Trim()))
            {
                return string.Empty;
            }

            return GlobalExceptionHandler.SanitizeExceptionMessage(raw);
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

            string safeInner = SanitizePlainExceptionMessage(inner);
            if (!string.IsNullOrWhiteSpace(safeInner) &&
                !message.Contains(safeInner, StringComparison.Ordinal))
            {
                message += $" ({safeInner})";
            }

            AppendSafeInnerMessages(ref message, inner, visited);
        }

        internal static bool IsNonCatalogConnectionSqlError(Exception? ex)
        {
            return TryGetMappedSqlError(ex, out var info) && !info.IsCatalogError;
        }

        internal static bool TryGetMappedSqlError(Exception? ex, out MappedSqlErrorInfo info)
        {
            if (ex == null)
            {
                info = default;
                return false;
            }

            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            return TryFindMappedSqlErrorRecursive(ex, visited, out info);
        }

        private static bool TryFindMappedSqlErrorRecursive(
            Exception? current,
            HashSet<Exception> visited,
            out MappedSqlErrorInfo info)
        {
            if (current == null || !visited.Add(current))
            {
                info = default;
                return false;
            }

            if (current is SqlException sqlEx && TryMapSingleSqlException(sqlEx, out info))
            {
                return true;
            }

            if (current is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    if (TryFindMappedSqlErrorRecursive(inner, visited, out info))
                    {
                        return true;
                    }
                }
            }

            if (current.InnerException != null &&
                TryFindMappedSqlErrorRecursive(current.InnerException, visited, out info))
            {
                return true;
            }

            info = default;
            return false;
        }

        private static bool TryMapSingleSqlException(SqlException sqlEx, out MappedSqlErrorInfo info)
        {
            string fallbackServer = SanitizeServerName(sqlEx.Server);

            if (sqlEx.Errors != null)
            {
                foreach (SqlError? sqlError in sqlEx.Errors)
                {
                    if (sqlError == null)
                    {
                        continue;
                    }

                    string errorServer = !string.IsNullOrWhiteSpace(sqlError.Server)
                        ? SanitizeServerName(sqlError.Server)
                        : fallbackServer;

                    if (TryBuildMappedSqlErrorInfo(sqlError.Number, errorServer, out info))
                    {
                        return true;
                    }
                }
            }

            if (TryBuildMappedSqlErrorInfo(sqlEx.Number, fallbackServer, out info))
            {
                return true;
            }

            if (sqlEx.InnerException is Win32Exception win32Ex &&
                TryBuildMappedSqlErrorInfo(win32Ex.NativeErrorCode, fallbackServer, out info))
            {
                return true;
            }

            info = default;
            return false;
        }

        private static string SanitizeServerName(string? serverName)
        {
            if (string.IsNullOrWhiteSpace(serverName))
            {
                return string.Empty;
            }

            return GlobalExceptionHandler.SanitizeExceptionMessage(serverName.Trim());
        }

        private static bool TryBuildMappedSqlErrorInfo(int errorNumber, string safeServer, out MappedSqlErrorInfo info)
        {
            switch (errorNumber)
            {
                case 18456:
                {
                    string cause = !string.IsNullOrWhiteSpace(safeServer)
                        ? $"SQL Server rejected the login on {safeServer} (SQL Error 18456)."
                        : "SQL Server rejected the login credentials (SQL Error 18456).";
                    info = new MappedSqlErrorInfo(
                        errorNumber: 18456,
                        isCatalogError: false,
                        shortSummary: "SQL login failed (SQL Error 18456)",
                        connectionStatusText: "SQL login failed (Error 18456). Verify username and password.",
                        loadDatabasesStatusText: "Failed to load databases: SQL login failed (Error 18456). Verify username and password.",
                        cause: cause,
                        recommendedActions: "Verify the Username and Password, confirm SQL Server and Windows Authentication mode is enabled on the server (or switch to Windows Authentication), and check that the login is active and enabled.");
                    return true;
                }

                case -2146893019:
                {
                    string cause = !string.IsNullOrWhiteSpace(safeServer)
                        ? $"SQL Server TLS encryption handshake failed on {safeServer} because the server certificate was issued by an untrusted authority (SQL Error -2146893019)."
                        : "SQL Server TLS encryption handshake failed because the server certificate was issued by an untrusted authority (SQL Error -2146893019).";
                    info = new MappedSqlErrorInfo(
                        errorNumber: -2146893019,
                        isCatalogError: false,
                        shortSummary: "TLS certificate validation failed (SQL Error -2146893019)",
                        connectionStatusText: "TLS certificate validation failed (SQL Error -2146893019). Server certificate is not trusted.",
                        loadDatabasesStatusText: "Failed to load databases: TLS certificate validation failed (SQL Error -2146893019). Server certificate is not trusted.",
                        cause: cause,
                        recommendedActions: "Install a certificate signed by a trusted certificate authority on the SQL Server instance, or enable Trust Server Certificate in Connection Settings only when connecting on a trusted network.");
                    return true;
                }

                case 2:
                case 26:
                case 40:
                case 53:
                {
                    string cause = !string.IsNullOrWhiteSpace(safeServer)
                        ? $"Could not establish a network connection to SQL Server instance {safeServer} (SQL Error {errorNumber})."
                        : $"Could not establish a network connection to the SQL Server instance (SQL Error {errorNumber}).";
                    info = new MappedSqlErrorInfo(
                        errorNumber: errorNumber,
                        isCatalogError: false,
                        shortSummary: $"Cannot reach SQL Server instance (SQL Error {errorNumber})",
                        connectionStatusText: $"Cannot reach SQL Server instance (SQL Error {errorNumber}). Verify server name and network connectivity.",
                        loadDatabasesStatusText: $"Failed to load databases: Cannot reach SQL Server instance (SQL Error {errorNumber}). Verify server name and network connectivity.",
                        cause: cause,
                        recommendedActions: "Verify the Server / Instance name, confirm the SQL Server and SQL Server Browser services are running, and check that TCP/IP connections and firewall port 1433 are open.");
                    return true;
                }

                case -2:
                {
                    string cause = !string.IsNullOrWhiteSpace(safeServer)
                        ? $"SQL Server on {safeServer} did not respond before the timeout period expired (SQL Error -2)."
                        : "SQL Server did not respond before the timeout period expired (SQL Error -2).";
                    info = new MappedSqlErrorInfo(
                        errorNumber: -2,
                        isCatalogError: false,
                        shortSummary: "SQL Server operation timed out (SQL Error -2)",
                        connectionStatusText: "SQL Server connection timed out (SQL Error -2). Check server load and network latency.",
                        loadDatabasesStatusText: "Failed to load databases: SQL Server request timed out (SQL Error -2). Check server load and network latency.",
                        cause: cause,
                        recommendedActions: "Check SQL Server CPU/I/O load and active blocking sessions, verify network latency to the server, and retry the operation when server load subsides.");
                    return true;
                }

                case 4060:
                case 916:
                {
                    string cause = !string.IsNullOrWhiteSpace(safeServer)
                        ? $"SQL Server on {safeServer} rejected access to the requested database catalog (SQL Error {errorNumber})."
                        : $"SQL Server rejected access to the requested database catalog (SQL Error {errorNumber}).";
                    info = new MappedSqlErrorInfo(
                        errorNumber: errorNumber,
                        isCatalogError: true,
                        shortSummary: $"Database catalog access denied (SQL Error {errorNumber})",
                        connectionStatusText: $"Database catalog access denied (SQL Error {errorNumber}). Verify database state and login permissions.",
                        loadDatabasesStatusText: $"Failed to load databases: Database catalog access denied (SQL Error {errorNumber}). Verify database state and login permissions.",
                        cause: cause,
                        recommendedActions: "Confirm the target database is ONLINE and not in SINGLE_USER or restoring state, and verify that your SQL login has user mapping and CONNECT permissions for the database.");
                    return true;
                }

                default:
                    info = default;
                    return false;
            }
        }

        public static string GetDetailedErrorText(Exception? ex)
        {
            return FormatDetailedErrorForLog(ex, logFilePath: null);
        }

        internal static string FormatDetailedErrorForLog(Exception? ex, string? logFilePath)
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

                string safePreflightMessage = SanitizePlainExceptionMessage(preflightEx);
                return !string.IsNullOrWhiteSpace(safePreflightMessage)
                    ? safePreflightMessage.TrimEnd()
                    : "Pre-flight validation failed.";
            }

            string resolvedLogPath = ResolveDiagnosticLogLocation(logFilePath);
            var sb = new StringBuilder();

            if (TryGetMappedSqlError(ex, out var sqlInfo))
            {
                sb.AppendLine($"Cause: {sqlInfo.Cause}");

                var contextMessages = CollectPlainExceptionMessages(ex);
                var filteredContext = new List<string>();
                foreach (string msg in contextMessages)
                {
                    if (!string.IsNullOrWhiteSpace(msg) &&
                        !string.Equals(msg, sqlInfo.Cause, StringComparison.OrdinalIgnoreCase))
                    {
                        filteredContext.Add(msg);
                    }
                }

                if (filteredContext.Count == 1)
                {
                    sb.AppendLine($"Server message: {filteredContext[0]}");
                }
                else if (filteredContext.Count > 1)
                {
                    sb.AppendLine("Additional details:");
                    foreach (string detail in filteredContext)
                    {
                        sb.AppendLine($"- {detail}");
                    }
                }

                sb.AppendLine();
                sb.AppendLine($"Recommended actions: {sqlInfo.RecommendedActions}");
                sb.AppendLine();
                sb.Append($"Diagnostic log: Full sanitized technical stack traces were written to {resolvedLogPath}.");
                return sb.ToString().TrimEnd();
            }

            var messages = CollectPlainExceptionMessages(ex);
            string primaryCause = messages.Count > 0 && !string.IsNullOrWhiteSpace(messages[0])
                ? messages[0]
                : "An unexpected error occurred.";

            sb.AppendLine($"Cause: {primaryCause}");

            if (messages.Count > 1)
            {
                sb.AppendLine();
                sb.AppendLine("Additional details:");
                for (int i = 1; i < messages.Count; i++)
                {
                    sb.AppendLine($"- {messages[i]}");
                }
            }

            sb.AppendLine();
            sb.AppendLine("Recommended actions: Verify the connection settings and database state, then retry the operation. Open the diagnostic log file if technical details are needed for support.");
            sb.AppendLine();
            sb.Append($"Diagnostic log: Full sanitized technical stack traces were written to {resolvedLogPath}.");

            return sb.ToString().TrimEnd();
        }

        private static string ResolveDiagnosticLogLocation(string? logFilePath)
        {
            string candidate = !string.IsNullOrWhiteSpace(logFilePath)
                ? logFilePath!.Trim()
                : LoggerService.GetDefaultLogFilePath();
            return GlobalExceptionHandler.SanitizeExceptionMessage(candidate);
        }

        private static List<string> CollectPlainExceptionMessages(Exception root)
        {
            var results = new List<string>();
            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance) { root };

            string rootMessage = SanitizePlainExceptionMessage(root);
            results.Add(!string.IsNullOrWhiteSpace(rootMessage) ? rootMessage : "An unexpected error occurred.");

            if (root is AggregateException aggEx)
            {
                AppendFlattenedPlainMessages(results, aggEx, visited);
            }
            else if (root.InnerException != null)
            {
                AppendChainedPlainMessages(results, root.InnerException, visited);
            }

            return results;
        }

        private static void AppendFlattenedPlainMessages(
            List<string> results,
            AggregateException aggEx,
            HashSet<Exception> visited)
        {
            foreach (var inner in aggEx.Flatten().InnerExceptions)
            {
                if (inner == null || !visited.Add(inner))
                {
                    continue;
                }

                string msg = SanitizePlainExceptionMessage(inner);
                if (!string.IsNullOrWhiteSpace(msg))
                {
                    results.Add(msg);
                }

                AppendNestedPlainMessages(results, inner, visited);
            }
        }

        private static void AppendNestedPlainMessages(
            List<string> results,
            Exception parent,
            HashSet<Exception> visited)
        {
            var inner = parent.InnerException;
            while (inner != null && visited.Add(inner))
            {
                if (inner is AggregateException nestedAgg)
                {
                    AppendFlattenedPlainMessages(results, nestedAgg, visited);
                    break;
                }

                string msg = SanitizePlainExceptionMessage(inner);
                if (!string.IsNullOrWhiteSpace(msg))
                {
                    results.Add(msg);
                }

                inner = inner.InnerException;
            }
        }

        private static void AppendChainedPlainMessages(
            List<string> results,
            Exception? firstInner,
            HashSet<Exception> visited)
        {
            var current = firstInner;
            while (current != null && visited.Add(current))
            {
                string msg = SanitizePlainExceptionMessage(current);
                if (!string.IsNullOrWhiteSpace(msg))
                {
                    results.Add(msg);
                }

                if (current is AggregateException nestedAgg)
                {
                    AppendFlattenedPlainMessages(results, nestedAgg, visited);
                    break;
                }

                current = current.InnerException;
            }
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatConnectionError(Exception ex)
        {
            return FormatConnectionErrorForLog(ex, logFilePath: null);
        }

        internal static (string StatusText, string ToolTipText, string DetailedError) FormatConnectionErrorForLog(
            Exception ex,
            string? logFilePath)
        {
            string summary = GetSafeErrorMessage(ex);
            string detailed = FormatDetailedErrorForLog(ex, logFilePath);

            if (TryGetMappedSqlError(ex, out var sqlInfo))
            {
                string toolTip = BuildMappedToolTip(sqlInfo.ConnectionStatusText, summary);
                return (sqlInfo.ConnectionStatusText, toolTip, detailed);
            }

            return ("Connection error occurred.", $"Error: {summary}", detailed);
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatLoadDatabasesError(Exception ex)
        {
            return FormatLoadDatabasesErrorForLog(ex, logFilePath: null);
        }

        internal static (string StatusText, string ToolTipText, string DetailedError) FormatLoadDatabasesErrorForLog(
            Exception ex,
            string? logFilePath)
        {
            string summary = GetSafeErrorMessage(ex);
            string detailed = FormatDetailedErrorForLog(ex, logFilePath);

            if (TryGetMappedSqlError(ex, out var sqlInfo))
            {
                string toolTip = BuildMappedToolTip(sqlInfo.LoadDatabasesStatusText, summary);
                return (sqlInfo.LoadDatabasesStatusText, toolTip, detailed);
            }

            return ("Failed to load databases.", $"Failed to load databases: {summary}", detailed);
        }

        private static string BuildMappedToolTip(string mappedStatus, string safeSummary)
        {
            if (string.IsNullOrWhiteSpace(safeSummary) ||
                string.Equals(safeSummary, "An unexpected error occurred.", StringComparison.Ordinal) ||
                mappedStatus.Contains(safeSummary, StringComparison.OrdinalIgnoreCase))
            {
                return mappedStatus;
            }

            return $"{mappedStatus} ({safeSummary})";
        }

        private static string GetProcessSummaryWithSqlGuidance(Exception ex)
        {
            string safeSummary = GetSafeErrorMessage(ex);
            if (!TryGetMappedSqlError(ex, out var sqlInfo))
            {
                return safeSummary;
            }

            if (string.IsNullOrWhiteSpace(safeSummary) ||
                string.Equals(safeSummary, "An unexpected error occurred.", StringComparison.Ordinal) ||
                safeSummary.Contains(sqlInfo.ShortSummary, StringComparison.OrdinalIgnoreCase))
            {
                return sqlInfo.ShortSummary;
            }

            return $"{sqlInfo.ShortSummary} ({safeSummary})";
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
            return FormatProcessErrorForLog(ex, backupFile, restoreEx, logFilePath: null);
        }

        internal static (string StatusText, string ToolTipText, string DetailedError) FormatProcessErrorForLog(
            Exception ex,
            string? backupFile,
            Exception? restoreEx,
            string? logFilePath)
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
                string detailed = FormatDetailedErrorForLog(preflightEx, logFilePath);
                return (status, status, detailed);
            }

            string primarySummary = GetProcessSummaryWithSqlGuidance(ex);
            string detailedPrimary = FormatDetailedErrorForLog(ex, logFilePath);
            bool isSingleUserLocked = IsSingleUserLockState(ex) || IsSingleUserLockState(restoreEx);

            if (backupFile != null)
            {
                if (restoreEx != null)
                {
                    string restoreSummary = GetProcessSummaryWithSqlGuidance(restoreEx);
                    string detailedRestore = FormatDetailedErrorForLog(restoreEx, logFilePath);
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
