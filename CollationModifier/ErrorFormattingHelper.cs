using CollationModifier.Exceptions;
using CollationModifier.Models;
using CollationModifier.Services;
using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CollationModifier
{
    public sealed class ErrorRemediationDetails
    {
        public string Summary { get; init; } = string.Empty;
        public string MaskingNotice { get; init; } = string.Empty;
        public string SeverityAndProvider { get; init; } = "Severity: Error • Provider: CollationModifier";
        public string StateBadge { get; init; } = string.Empty;
        public IReadOnlyList<string> RemediationSteps { get; init; } = Array.Empty<string>();
        public string TechnicalTrace { get; init; } = string.Empty;
        public bool CredentialsWereMasked { get; init; }
    }

    public static class ErrorFormattingHelper
    {
        public const string SummarySectionHeader = "Summary:";
        public const string MetadataPrefix = "Metadata: ";
        public const string StateBadgePrefix = "StateBadge: ";
        public const string MaskingNoticePrefix = "MaskingNotice: ";
        public const string RecommendedStepsSectionHeader = "Recommended Steps:";
        public const string TechnicalTraceSectionHeader = "=== Technical Trace ===";
        public const string DefaultMaskingNotice = "Connection string credentials were automatically masked: User ID=********, Password=********.";

        private static readonly int[] MappedSqlErrorCodes = { 18456, 26, 40, -1, -2, 4060 };
        private static readonly Regex NumberedStepRegex = new Regex(@"^\s*(\d+)[\.\)]\s*(.+)$", RegexOptions.Compiled);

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

        public static SqlException? FindSqlException(Exception? ex)
        {
            if (ex == null) return null;
            return FindSqlExceptionCore(ex, new HashSet<Exception>(ReferenceEqualityComparer.Instance));
        }

        private static SqlException? FindSqlExceptionCore(Exception? ex, HashSet<Exception> visited)
        {
            if (ex == null || !visited.Add(ex)) return null;
            if (ex is SqlException sqlEx) return sqlEx;

            if (ex is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    var found = FindSqlExceptionCore(inner, visited);
                    if (found != null) return found;
                }
            }

            if (ex.InnerException != null)
            {
                return FindSqlExceptionCore(ex.InnerException, visited);
            }

            return null;
        }

        public static bool TryGetMappedSqlErrorNumber(Exception? ex, out int errorNumber)
        {
            errorNumber = 0;
            var sqlEx = FindSqlException(ex);
            if (sqlEx == null) return false;

            if (MappedSqlErrorCodes.Contains(sqlEx.Number))
            {
                errorNumber = sqlEx.Number;
                return true;
            }

            if (sqlEx.Errors != null)
            {
                foreach (SqlError err in sqlEx.Errors)
                {
                    if (MappedSqlErrorCodes.Contains(err.Number))
                    {
                        errorNumber = err.Number;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool ExceptionChainContainsCredentials(Exception? ex)
        {
            if (ex == null) return false;
            return ExceptionChainContainsCredentialsCore(ex, new HashSet<Exception>(ReferenceEqualityComparer.Instance));
        }

        private static bool ExceptionChainContainsCredentialsCore(Exception? ex, HashSet<Exception> visited)
        {
            if (ex == null || !visited.Add(ex)) return false;
            if (GlobalExceptionHandler.ContainsCredentialMarkers(ex.Message) ||
                GlobalExceptionHandler.ContainsCredentialMarkers(ex.StackTrace))
            {
                return true;
            }

            if (ex is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    if (ExceptionChainContainsCredentialsCore(inner, visited)) return true;
                }
            }

            return ExceptionChainContainsCredentialsCore(ex.InnerException, visited);
        }

        private static (string ConnectionStatus, string CatalogStatus, string CauseSummary, IReadOnlyList<string> Steps, string SeverityMeta, string StateBadge)? GetMappedSqlRemediation(Exception? ex)
        {
            var sqlEx = FindSqlException(ex);
            if (sqlEx == null) return null;

            if (!TryGetMappedSqlErrorNumber(sqlEx, out int code))
            {
                return null;
            }

            string serverSuffix = !string.IsNullOrWhiteSpace(sqlEx.Server)
                ? $" on {GlobalExceptionHandler.SanitizeExceptionMessage(sqlEx.Server)}"
                : string.Empty;
            string serverTarget = !string.IsNullOrWhiteSpace(sqlEx.Server)
                ? GlobalExceptionHandler.SanitizeExceptionMessage(sqlEx.Server)
                : "the target SQL Server";

            byte stateValue = sqlEx.State;
            if (sqlEx.Errors != null)
            {
                foreach (SqlError err in sqlEx.Errors)
                {
                    if (err.Number == code)
                    {
                        stateValue = err.State;
                        if (string.IsNullOrEmpty(serverSuffix) && !string.IsNullOrWhiteSpace(err.Server))
                        {
                            string safeErrServer = GlobalExceptionHandler.SanitizeExceptionMessage(err.Server);
                            serverSuffix = $" on {safeErrServer}";
                            serverTarget = safeErrServer;
                        }
                        break;
                    }
                }
            }

            string stateBadge = $"State {stateValue}";
            string severityMeta = "Severity: Severe (High) • Provider: Microsoft.Data.SqlClient";

            return code switch
            {
                18456 => (
                    ConnectionStatus: "SQL login failed (Error 18456). Check username and password.",
                    CatalogStatus: "Failed to load databases: SQL login failed (Error 18456). Check username and password.",
                    CauseSummary: $"SQL Server rejected the login for user ********{serverSuffix} (SQL Error 18456).",
                    Steps: new[]
                    {
                        $"Verify the SQL Server username and password for {serverTarget}.",
                        "Confirm SQL Server and Windows Authentication mode is enabled on the server.",
                        "Check that the account is enabled and has permission to connect to master."
                    },
                    SeverityMeta: severityMeta,
                    StateBadge: stateBadge),

                26 => (
                    ConnectionStatus: "SQL Server instance not found (Error 26). Verify the server and instance name.",
                    CatalogStatus: "Failed to load databases: SQL Server instance not found (Error 26). Verify the server and instance name.",
                    CauseSummary: $"Could not locate the specified SQL Server instance{serverSuffix} on the network (SQL Error 26).",
                    Steps: new[]
                    {
                        "Check the Server Name spelling and named instance format (for example, host\\SQLEXPRESS or host,1433).",
                        "Verify the SQL Server Browser service is running when connecting to a named instance.",
                        "Confirm UDP port 1434 and the SQL Server TCP port are allowed through the firewall."
                    },
                    SeverityMeta: severityMeta,
                    StateBadge: stateBadge),

                40 => (
                    ConnectionStatus: "Could not open a connection to SQL Server (Error 40). Check server availability and network settings.",
                    CatalogStatus: "Failed to load databases: Could not open a connection to SQL Server (Error 40). Check server availability and network settings.",
                    CauseSummary: $"Could not open a network connection to SQL Server{serverSuffix} (SQL Error 40).",
                    Steps: new[]
                    {
                        $"Confirm the SQL Server service is running on {serverTarget}.",
                        "Enable TCP/IP or Named Pipes protocols in SQL Server Configuration Manager.",
                        "Verify firewall rules allow inbound connections on TCP port 1433 (or your custom SQL port)."
                    },
                    SeverityMeta: severityMeta,
                    StateBadge: stateBadge),

                -1 => (
                    ConnectionStatus: "Unable to reach SQL Server (Error -1). Check network connectivity and server address.",
                    CatalogStatus: "Failed to load databases: Unable to reach SQL Server (Error -1). Check network connectivity and server address.",
                    CauseSummary: $"A network-related or instance-specific failure prevented reaching SQL Server{serverSuffix} (SQL Error -1).",
                    Steps: new[]
                    {
                        $"Verify the hostname or IP address for {serverTarget} is reachable from this machine.",
                        "Confirm the SQL Server instance is online and configured to allow remote connections.",
                        "Check VPN, DNS resolution, and firewall rules between this client and the server."
                    },
                    SeverityMeta: severityMeta,
                    StateBadge: stateBadge),

                -2 => (
                    ConnectionStatus: "SQL Server connection timed out (Error -2). The server did not respond in time.",
                    CatalogStatus: "Failed to load databases: SQL Server query timed out (Error -2). The server did not respond in time.",
                    CauseSummary: $"The operation timed out before SQL Server{serverSuffix} finished responding (SQL Error -2).",
                    Steps: new[]
                    {
                        $"Check network latency and confirm {serverTarget} is not overloaded or blocked.",
                        "Verify the server address points to the active SQL Server listener and port.",
                        "Retry once heavy background workloads or blocking locks clear."
                    },
                    SeverityMeta: severityMeta,
                    StateBadge: stateBadge),

                4060 => (
                    ConnectionStatus: "Cannot open the requested database (Error 4060). Check database state and login permissions.",
                    CatalogStatus: "Failed to load databases: Cannot open the requested database (Error 4060). Check database state and login permissions.",
                    CauseSummary: $"SQL Server denied access to the requested database{serverSuffix} or the database is unavailable (SQL Error 4060).",
                    Steps: new[]
                    {
                        "Verify the requested database exists and is ONLINE (not OFFLINE, RESTORING, or locked in SINGLE_USER mode).",
                        "Confirm your login is mapped to an enabled database user with CONNECT permission.",
                        "Check that your login's default database is online and accessible."
                    },
                    SeverityMeta: severityMeta,
                    StateBadge: stateBadge),

                _ => null
            };
        }

        public static string FormatStructuredDetailedError(ErrorRemediationDetails details)
        {
            if (details == null) throw new ArgumentNullException(nameof(details));

            var sb = new StringBuilder();
            sb.AppendLine(SummarySectionHeader);
            sb.AppendLine(GlobalExceptionHandler.SanitizeExceptionMessage(details.Summary));

            if (!string.IsNullOrWhiteSpace(details.MaskingNotice))
            {
                sb.AppendLine($"{MaskingNoticePrefix}{GlobalExceptionHandler.SanitizeExceptionMessage(details.MaskingNotice)}");
            }

            if (!string.IsNullOrWhiteSpace(details.SeverityAndProvider))
            {
                sb.AppendLine($"{MetadataPrefix}{GlobalExceptionHandler.SanitizeExceptionMessage(details.SeverityAndProvider)}");
            }

            if (!string.IsNullOrWhiteSpace(details.StateBadge))
            {
                sb.AppendLine($"{StateBadgePrefix}{GlobalExceptionHandler.SanitizeExceptionMessage(details.StateBadge)}");
            }

            if (details.RemediationSteps != null && details.RemediationSteps.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(RecommendedStepsSectionHeader);
                for (int i = 0; i < details.RemediationSteps.Count; i++)
                {
                    string safeStep = GlobalExceptionHandler.SanitizeExceptionMessage(details.RemediationSteps[i]);
                    sb.AppendLine($"{i + 1}. {safeStep}");
                }
            }

            if (!string.IsNullOrWhiteSpace(details.TechnicalTrace))
            {
                sb.AppendLine();
                sb.AppendLine(TechnicalTraceSectionHeader);
                sb.AppendLine(GlobalExceptionHandler.SanitizeExceptionMessage(details.TechnicalTrace.TrimEnd()));
            }

            return GlobalExceptionHandler.SanitizeExceptionMessage(sb.ToString().TrimEnd());
        }

        public static ErrorRemediationDetails ParseErrorDetails(string? detailedError)
        {
            if (string.IsNullOrWhiteSpace(detailedError))
            {
                return new ErrorRemediationDetails
                {
                    Summary = "An unknown error occurred during the operation.",
                    RemediationSteps = new[]
                    {
                        "Check the SQL Server connection settings and database status.",
                        "Open the application log file for additional context and retry the operation."
                    },
                    TechnicalTrace = "No technical trace was recorded."
                };
            }

            bool hadSensitiveInput = GlobalExceptionHandler.ContainsCredentialMarkers(detailedError);
            string sanitized = GlobalExceptionHandler.SanitizeExceptionMessage(detailedError).Trim();

            int traceIndex = sanitized.IndexOf(TechnicalTraceSectionHeader, StringComparison.Ordinal);
            if (sanitized.StartsWith(SummarySectionHeader, StringComparison.Ordinal) || traceIndex >= 0)
            {
                string headerPortion = traceIndex >= 0 ? sanitized.Substring(0, traceIndex).Trim() : sanitized;
                string tracePortion = traceIndex >= 0
                    ? sanitized.Substring(traceIndex + TechnicalTraceSectionHeader.Length).Trim()
                    : string.Empty;

                var lines = headerPortion.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                var summaryBuilder = new List<string>();
                var steps = new List<string>();
                string maskingNotice = string.Empty;
                string metadata = "Severity: Error • Provider: CollationModifier";
                string stateBadge = string.Empty;

                bool inSummary = false;
                bool inSteps = false;

                foreach (var rawLine in lines)
                {
                    string line = rawLine.Trim();
                    if (string.Equals(line, SummarySectionHeader, StringComparison.Ordinal))
                    {
                        inSummary = true;
                        inSteps = false;
                        continue;
                    }

                    if (string.Equals(line, RecommendedStepsSectionHeader, StringComparison.Ordinal))
                    {
                        inSummary = false;
                        inSteps = true;
                        continue;
                    }

                    if (line.StartsWith(MaskingNoticePrefix, StringComparison.Ordinal))
                    {
                        maskingNotice = line.Substring(MaskingNoticePrefix.Length).Trim();
                        continue;
                    }

                    if (line.StartsWith(MetadataPrefix, StringComparison.Ordinal))
                    {
                        metadata = line.Substring(MetadataPrefix.Length).Trim();
                        continue;
                    }

                    if (line.StartsWith(StateBadgePrefix, StringComparison.Ordinal))
                    {
                        stateBadge = line.Substring(StateBadgePrefix.Length).Trim();
                        continue;
                    }

                    if (inSteps)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var match = NumberedStepRegex.Match(line);
                        steps.Add(match.Success ? match.Groups[2].Value.Trim() : line);
                    }
                    else if (inSummary && !string.IsNullOrWhiteSpace(line))
                    {
                        summaryBuilder.Add(line);
                    }
                }

                if (string.IsNullOrWhiteSpace(maskingNotice) && hadSensitiveInput)
                {
                    maskingNotice = DefaultMaskingNotice;
                }

                if (steps.Count == 0)
                {
                    steps.Add("Verify your SQL Server connection settings and database permissions.");
                    steps.Add("Review the redacted technical trace if the issue persists.");
                }

                string parsedSummary = summaryBuilder.Count > 0
                    ? string.Join(" ", summaryBuilder)
                    : "An unexpected database operation error occurred.";

                return new ErrorRemediationDetails
                {
                    Summary = GlobalExceptionHandler.SanitizeExceptionMessage(parsedSummary),
                    MaskingNotice = GlobalExceptionHandler.SanitizeExceptionMessage(maskingNotice),
                    SeverityAndProvider = GlobalExceptionHandler.SanitizeExceptionMessage(metadata),
                    StateBadge = GlobalExceptionHandler.SanitizeExceptionMessage(stateBadge),
                    RemediationSteps = steps.Select(GlobalExceptionHandler.SanitizeExceptionMessage).ToArray(),
                    TechnicalTrace = string.IsNullOrWhiteSpace(tracePortion) ? sanitized : GlobalExceptionHandler.SanitizeExceptionMessage(tracePortion),
                    CredentialsWereMasked = hadSensitiveInput || !string.IsNullOrWhiteSpace(maskingNotice)
                };
            }

            // Fallback for unstructured/raw text passed directly to ErrorDetailsWindow
            var rawLines = sanitized.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            string firstMeaningfulLine = rawLines.FirstOrDefault(l =>
                !l.TrimStart().StartsWith("at ", StringComparison.Ordinal) &&
                !l.TrimStart().StartsWith("Error Type:", StringComparison.Ordinal)) ?? rawLines[0];

            if (firstMeaningfulLine.StartsWith("Message:", StringComparison.OrdinalIgnoreCase))
            {
                firstMeaningfulLine = firstMeaningfulLine.Substring("Message:".Length).Trim();
            }

            string provider = sanitized.IndexOf("SqlClient", StringComparison.OrdinalIgnoreCase) >= 0
                ? "Severity: Severe (High) • Provider: Microsoft.Data.SqlClient"
                : "Severity: Error • Provider: CollationModifier";

            return new ErrorRemediationDetails
            {
                Summary = GlobalExceptionHandler.SanitizeExceptionMessage(firstMeaningfulLine),
                MaskingNotice = hadSensitiveInput ? DefaultMaskingNotice : string.Empty,
                SeverityAndProvider = provider,
                StateBadge = string.Empty,
                RemediationSteps = new[]
                {
                    "Verify the SQL Server connection settings, permissions, and target database state.",
                    "Confirm no active sessions or schema dependencies block the requested operation.",
                    "Expand the redacted technical trace below only if you need diagnostic details for support."
                },
                TechnicalTrace = sanitized,
                CredentialsWereMasked = hadSensitiveInput
            };
        }

        public static string BuildClipboardText(string? detailedError, bool includeTechnicalTrace)
        {
            var parsed = ParseErrorDetails(detailedError);
            return BuildClipboardText(parsed, includeTechnicalTrace, parsed.TechnicalTrace);
        }

        public static string BuildClipboardText(ErrorRemediationDetails details, bool includeTechnicalTrace, string? currentTraceText = null)
        {
            if (details == null) throw new ArgumentNullException(nameof(details));

            var sb = new StringBuilder();
            sb.AppendLine(SummarySectionHeader);
            sb.AppendLine(GlobalExceptionHandler.SanitizeExceptionMessage(details.Summary));

            if (!string.IsNullOrWhiteSpace(details.MaskingNotice))
            {
                sb.AppendLine(GlobalExceptionHandler.SanitizeExceptionMessage(details.MaskingNotice));
            }

            if (details.RemediationSteps != null && details.RemediationSteps.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(RecommendedStepsSectionHeader);
                for (int i = 0; i < details.RemediationSteps.Count; i++)
                {
                    sb.AppendLine($"{i + 1}. {GlobalExceptionHandler.SanitizeExceptionMessage(details.RemediationSteps[i])}");
                }
            }

            if (includeTechnicalTrace)
            {
                string trace = !string.IsNullOrWhiteSpace(currentTraceText) ? currentTraceText! : details.TechnicalTrace;
                if (!string.IsNullOrWhiteSpace(trace))
                {
                    sb.AppendLine();
                    sb.AppendLine(TechnicalTraceSectionHeader);
                    sb.AppendLine(GlobalExceptionHandler.SanitizeExceptionMessage(trace.TrimEnd()));
                }
            }

            return GlobalExceptionHandler.SanitizeExceptionMessage(sb.ToString().TrimEnd());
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
            string trace = GetDetailedErrorText(ex);
            bool hasCredentials = ExceptionChainContainsCredentials(ex);

            var mapped = GetMappedSqlRemediation(ex);
            if (mapped.HasValue)
            {
                bool showMaskNotice = hasCredentials || mapped.Value.ConnectionStatus.Contains("18456", StringComparison.Ordinal);
                var details = new ErrorRemediationDetails
                {
                    Summary = mapped.Value.CauseSummary,
                    MaskingNotice = showMaskNotice ? DefaultMaskingNotice : string.Empty,
                    SeverityAndProvider = mapped.Value.SeverityMeta,
                    StateBadge = mapped.Value.StateBadge,
                    RemediationSteps = mapped.Value.Steps,
                    TechnicalTrace = trace,
                    CredentialsWereMasked = showMaskNotice
                };
                string detailedText = FormatStructuredDetailedError(details);
                return (mapped.Value.ConnectionStatus, $"{mapped.Value.ConnectionStatus} ({summary})", detailedText);
            }

            var sqlEx = FindSqlException(ex);
            string statusText = sqlEx != null && sqlEx.Number != 0
                ? $"SQL connection error (Error {sqlEx.Number}). Check server settings and credentials."
                : "Connection error occurred.";

            string plainSummary = sqlEx != null && sqlEx.Number != 0
                ? $"Could not connect to SQL Server (SQL Error {sqlEx.Number}): {summary}"
                : $"Could not establish a connection to the SQL Server instance: {summary}";

            var fallbackDetails = new ErrorRemediationDetails
            {
                Summary = plainSummary,
                MaskingNotice = hasCredentials ? DefaultMaskingNotice : string.Empty,
                SeverityAndProvider = sqlEx != null
                    ? "Severity: Severe (High) • Provider: Microsoft.Data.SqlClient"
                    : "Severity: Error • Provider: CollationModifier",
                StateBadge = sqlEx != null ? $"State {sqlEx.State}" : string.Empty,
                RemediationSteps = new[]
                {
                    "Verify the Server Name, authentication mode, and credentials.",
                    "Confirm the target SQL Server service is running and reachable over the network.",
                    "Check firewall rules and ensure your account has permission to connect."
                },
                TechnicalTrace = trace,
                CredentialsWereMasked = hasCredentials
            };

            return (statusText, $"Error: {summary}", FormatStructuredDetailedError(fallbackDetails));
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatLoadDatabasesError(Exception ex)
        {
            string summary = GetSafeErrorMessage(ex);
            string trace = GetDetailedErrorText(ex);
            bool hasCredentials = ExceptionChainContainsCredentials(ex);

            var mapped = GetMappedSqlRemediation(ex);
            if (mapped.HasValue)
            {
                bool showMaskNotice = hasCredentials || mapped.Value.CatalogStatus.Contains("18456", StringComparison.Ordinal);
                var details = new ErrorRemediationDetails
                {
                    Summary = mapped.Value.CauseSummary,
                    MaskingNotice = showMaskNotice ? DefaultMaskingNotice : string.Empty,
                    SeverityAndProvider = mapped.Value.SeverityMeta,
                    StateBadge = mapped.Value.StateBadge,
                    RemediationSteps = mapped.Value.Steps,
                    TechnicalTrace = trace,
                    CredentialsWereMasked = showMaskNotice
                };
                string detailedText = FormatStructuredDetailedError(details);
                return (mapped.Value.CatalogStatus, $"Failed to load databases: {summary}", detailedText);
            }

            var sqlEx = FindSqlException(ex);
            string statusText = sqlEx != null && sqlEx.Number != 0
                ? $"Failed to load databases (SQL Error {sqlEx.Number}). Check catalog permissions."
                : "Failed to load databases.";

            var catalogDetails = new ErrorRemediationDetails
            {
                Summary = $"Unable to retrieve the database catalog from SQL Server: {summary}",
                MaskingNotice = hasCredentials ? DefaultMaskingNotice : string.Empty,
                SeverityAndProvider = sqlEx != null
                    ? "Severity: Error • Provider: Microsoft.Data.SqlClient"
                    : "Severity: Error • Provider: CollationModifier",
                StateBadge = sqlEx != null ? $"State {sqlEx.State}" : string.Empty,
                RemediationSteps = new[]
                {
                    "Confirm your SQL login has VIEW ANY DATABASE permission or access to sys.databases.",
                    "Verify user databases on the instance are ONLINE and not stuck in recovery.",
                    "Click Refresh or reconnect to reload the database catalog."
                },
                TechnicalTrace = trace,
                CredentialsWereMasked = hasCredentials
            };

            return (statusText, $"Failed to load databases: {summary}", FormatStructuredDetailedError(catalogDetails));
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatPreflightError(Exception ex, string? databaseName = null)
        {
            string safeDb = string.IsNullOrWhiteSpace(databaseName)
                ? "the selected database"
                : $"'{GlobalExceptionHandler.SanitizeExceptionMessage(databaseName)}'";
            bool hasCredentials = ExceptionChainContainsCredentials(ex);

            if (ex is PreflightValidationException preflightEx && preflightEx.Report != null)
            {
                var report = preflightEx.Report;
                string reportSummary = GlobalExceptionHandler.SanitizeExceptionMessage(report.GetDiagnosticSummary().TrimEnd());
                var steps = BuildPreflightRemediationSteps(report);
                string status = $"Pre-flight check blocked for {safeDb}: Blocking conditions found.";

                var details = new ErrorRemediationDetails
                {
                    Summary = $"Pre-flight readiness checks found blocking conditions for {safeDb}. No database changes were made.",
                    MaskingNotice = hasCredentials || GlobalExceptionHandler.ContainsCredentialMarkers(reportSummary) ? DefaultMaskingNotice : string.Empty,
                    SeverityAndProvider = "Severity: Warning (Pre-flight Blocked) • Provider: Pre-flight Validator",
                    RemediationSteps = steps,
                    TechnicalTrace = reportSummary,
                    CredentialsWereMasked = hasCredentials || GlobalExceptionHandler.ContainsCredentialMarkers(reportSummary)
                };
                string structured = FormatStructuredDetailedError(details);
                return (status, status, structured);
            }

            var mapped = GetMappedSqlRemediation(ex);
            string summary = GetSafeErrorMessage(ex);
            string trace = GetDetailedErrorText(ex);

            string statusText = mapped.HasValue
                ? $"Pre-flight check error: {mapped.Value.ConnectionStatus}"
                : $"Pre-flight check error: {summary}";

            var preflightDetails = new ErrorRemediationDetails
            {
                Summary = mapped.HasValue
                    ? mapped.Value.CauseSummary
                    : $"Pre-flight validation could not complete for {safeDb}: {summary}",
                MaskingNotice = hasCredentials ? DefaultMaskingNotice : string.Empty,
                SeverityAndProvider = mapped.HasValue
                    ? mapped.Value.SeverityMeta
                    : "Severity: Error • Provider: Pre-flight Validator",
                StateBadge = mapped.HasValue ? mapped.Value.StateBadge : string.Empty,
                RemediationSteps = mapped.HasValue
                    ? mapped.Value.Steps
                    : new[]
                    {
                        $"Verify the SQL Server connection is active and {safeDb} is ONLINE.",
                        "Confirm your login can query sys.dm_exec_sessions, sys.objects, and fn_my_permissions.",
                        "Review the technical trace and re-run Pre-flight Check."
                    },
                TechnicalTrace = trace,
                CredentialsWereMasked = hasCredentials
            };

            return (statusText, statusText, FormatStructuredDetailedError(preflightDetails));
        }

        private static IReadOnlyList<string> BuildPreflightRemediationSteps(PreflightReport report)
        {
            var steps = new List<string>();

            if (report.HasActiveSessions)
            {
                steps.Add($"Close or disconnect the {report.ActiveSessions.Count} active user session(s) connected to '{GlobalExceptionHandler.SanitizeExceptionMessage(report.DatabaseName)}'.");
            }

            if (report.HasMissingPermissions)
            {
                steps.Add("Grant ALTER and BACKUP DATABASE permissions to the current SQL login on the target database.");
            }

            if (report.HasSchemaDependencies)
            {
                steps.Add("Script out and drop schema-bound views, functions, computed columns, or constraints before altering collation, then recreate them afterward.");
            }

            if (report.HasValidationErrors)
            {
                steps.Add("Choose a valid target collation that differs from the current database collation and ensure the server-side backup path is valid.");
            }

            if (steps.Count == 0)
            {
                steps.Add("Resolve the blocking pre-flight conditions listed in the report and re-run Pre-flight Check.");
            }

            steps.Add("Re-run Pre-flight Check to confirm all readiness checks show PASSED before proceeding.");
            return steps;
        }

        public static bool IsSingleUserLockState(Exception? ex)
        {
            if (ex == null) return false;
            return IsSingleUserLockStateCore(ex, new HashSet<Exception>(ReferenceEqualityComparer.Instance));
        }

        private static bool IsSingleUserLockStateCore(Exception? ex, HashSet<Exception> visited)
        {
            if (ex == null || !visited.Add(ex)) return false;
            if (ex is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    if (IsSingleUserLockStateCore(inner, visited)) return true;
                }
            }
            if (ex.InnerException != null && IsSingleUserLockStateCore(ex.InnerException, visited))
            {
                return true;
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
            string? safeBackupFile = backupFile != null ? GlobalExceptionHandler.SanitizeExceptionMessage(backupFile) : null;
            bool isSingleUserLocked = IsSingleUserLockState(ex) || IsSingleUserLockState(restoreEx);
            bool hasCredentials = ExceptionChainContainsCredentials(ex) || ExceptionChainContainsCredentials(restoreEx);

            if (safeBackupFile != null)
            {
                if (restoreEx != null)
                {
                    string restoreSummary = GetSafeErrorMessage(restoreEx);
                    string detailedRestore = GetDetailedErrorText(restoreEx);
                    string lockWarning = isSingleUserLocked ? " WARNING: Database remains locked in SINGLE_USER mode." : "";
                    string status = $"Process failed: {primarySummary}. CRITICAL: Auto-restore also failed: {restoreSummary}.{lockWarning}";
                    string rawTrace = $"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\n=== CRITICAL: Auto-restore failed ({safeBackupFile}) ===\n{detailedRestore}\n\n{lockWarning.Trim()}".Trim();

                    var steps = new List<string>();
                    if (isSingleUserLocked)
                    {
                        steps.Add("Connect to master as sysadmin and run ALTER DATABASE [<DatabaseName>] SET MULTI_USER WITH ROLLBACK IMMEDIATE; once safe.");
                    }
                    steps.Add($"Manually restore the database from backup file '{safeBackupFile}' using RESTORE DATABASE ... WITH REPLACE.");
                    steps.Add("Check SQL Server disk space, backup path permissions, and active sessions before retrying.");

                    var details = new ErrorRemediationDetails
                    {
                        Summary = $"Collation change failed and automatic rollback from '{safeBackupFile}' also failed.{lockWarning}",
                        MaskingNotice = hasCredentials ? DefaultMaskingNotice : string.Empty,
                        SeverityAndProvider = "Severity: Critical • Provider: Database Rollback Recovery",
                        StateBadge = isSingleUserLocked ? "SINGLE_USER LOCK" : "ROLLBACK FAILED",
                        RemediationSteps = steps,
                        TechnicalTrace = rawTrace,
                        CredentialsWereMasked = hasCredentials
                    };
                    return (status, status, FormatStructuredDetailedError(details));
                }
                else
                {
                    if (isSingleUserLocked)
                    {
                        string status = $"Process failed: {primarySummary}. WARNING: Database remains locked in SINGLE_USER mode.";
                        string rawTrace = $"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\nWARNING: Database remains locked in SINGLE_USER mode.";
                        var details = new ErrorRemediationDetails
                        {
                            Summary = $"Collation change failed ({primarySummary}). WARNING: Database remains locked in SINGLE_USER mode.",
                            MaskingNotice = hasCredentials ? DefaultMaskingNotice : string.Empty,
                            SeverityAndProvider = "Severity: Critical • Provider: Database Rollback Recovery",
                            StateBadge = "SINGLE_USER LOCK",
                            RemediationSteps = new[]
                            {
                                "Connect to master with a sysadmin account and identify any session holding the single-user lock in sys.dm_exec_sessions.",
                                "Execute ALTER DATABASE [<DatabaseName>] SET MULTI_USER WITH ROLLBACK IMMEDIATE; to restore multi-user access.",
                                "Resolve the underlying collation conflict before attempting the change again."
                            },
                            TechnicalTrace = rawTrace,
                            CredentialsWereMasked = hasCredentials
                        };
                        return (status, status, FormatStructuredDetailedError(details));
                    }
                    else
                    {
                        string status = $"Process failed: {primarySummary}. Database restored to MULTI_USER mode successfully.";
                        string rawTrace = $"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\nDatabase was restored to MULTI_USER mode successfully from backup: {safeBackupFile}";
                        var details = new ErrorRemediationDetails
                        {
                            Summary = $"Collation change could not be completed ({primarySummary}). Your database was automatically restored from backup and returned to MULTI_USER mode.",
                            MaskingNotice = hasCredentials ? DefaultMaskingNotice : string.Empty,
                            SeverityAndProvider = "Severity: Error (Rolled Back Safely) • Provider: CollationModifier",
                            StateBadge = "MULTI_USER RESTORED",
                            RemediationSteps = new[]
                            {
                                "Confirm client applications can connect normally (multi-user access has been restored).",
                                "Inspect any dependent indexes, constraints, or schema-bound objects that blocked the collation change.",
                                "Drop or script out blocking objects before running Process Collation Change again."
                            },
                            TechnicalTrace = rawTrace,
                            CredentialsWereMasked = hasCredentials
                        };
                        return (status, status, FormatStructuredDetailedError(details));
                    }
                }
            }
            else
            {
                string lockWarning = isSingleUserLocked ? " WARNING: Database remains locked in SINGLE_USER mode." : "";
                string status = $"Process failed before backup: {primarySummary}.{lockWarning}";
                if (ex is PreflightValidationException preflightEx)
                {
                    string preflightTrace = string.IsNullOrEmpty(lockWarning)
                        ? detailedPrimary
                        : $"{detailedPrimary}\n\n{lockWarning.Trim()}";
                    var steps = preflightEx.Report != null
                        ? BuildPreflightRemediationSteps(preflightEx.Report)
                        : new[]
                        {
                            "Resolve the blocking pre-flight validation items reported below.",
                            "Re-run Pre-flight Check before starting the collation change."
                        };

                    bool reportHasCreds = hasCredentials || GlobalExceptionHandler.ContainsCredentialMarkers(preflightTrace);
                    var preflightDetails = new ErrorRemediationDetails
                    {
                        Summary = $"Pre-flight validation blocked the collation change before any backup or database alteration occurred.{lockWarning}",
                        MaskingNotice = reportHasCreds ? DefaultMaskingNotice : string.Empty,
                        SeverityAndProvider = "Severity: Warning (Pre-flight Blocked) • Provider: Pre-flight Validator",
                        StateBadge = "BLOCKED",
                        RemediationSteps = steps,
                        TechnicalTrace = preflightTrace.Trim(),
                        CredentialsWereMasked = reportHasCreds
                    };
                    return (status, status, FormatStructuredDetailedError(preflightDetails));
                }

                string rawPreBackupTrace = $"Process failed before backup: {primarySummary}\n\n=== Error Details ===\n{detailedPrimary}\n\n{lockWarning.Trim()}".Trim();
                var preBackupDetails = new ErrorRemediationDetails
                {
                    Summary = $"The operation stopped before altering the database ({primarySummary}).{lockWarning}",
                    MaskingNotice = hasCredentials ? DefaultMaskingNotice : string.Empty,
                    SeverityAndProvider = "Severity: Error • Provider: CollationModifier",
                    StateBadge = isSingleUserLocked ? "SINGLE_USER LOCK" : string.Empty,
                    RemediationSteps = isSingleUserLocked
                        ? new[]
                        {
                            "Connect to master as sysadmin and execute ALTER DATABASE [<DatabaseName>] SET MULTI_USER WITH ROLLBACK IMMEDIATE;.",
                            "Verify the server-side backup directory exists and the SQL Server service account has write permissions.",
                            "Confirm the target collation name is valid before retrying."
                        }
                        : new[]
                        {
                            "Verify the Backup Directory path exists on the SQL Server host and the SQL Server service account has write access.",
                            "Check available disk space on the backup volume and confirm the target collation format is valid.",
                            "Retry Process Collation Change once backup and validation prerequisites are met."
                        },
                    TechnicalTrace = rawPreBackupTrace,
                    CredentialsWereMasked = hasCredentials
                };
                return (status, status, FormatStructuredDetailedError(preBackupDetails));
            }
        }
    }
}
