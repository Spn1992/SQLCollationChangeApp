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

        private static readonly string[] CertificateErrorIndicators = new[]
        {
            "certificate chain",
            "authority that is not trusted",
            "remote certificate",
            "RemoteCertificateChainErrors",
            "RemoteCertificateNameMismatch",
            "RemoteCertificateNotAvailable",
            "UntrustedRoot",
            "PartialChain",
            "SEC_E_UNTRUSTED_ROOT",
            "CERT_E_UNTRUSTEDROOT",
            "CERT_E_CHAINING",
            "CERT_E_CN_NO_MATCH",
            "CERT_E_EXPIRED",
            "certificate verify failed",
            "self-signed certificate",
            "self signed certificate",
            "unable to get local issuer certificate",
            "unable to verify the first certificate",
            "untrusted certificate",
            "certificate is not trusted",
            "certificate validation",
            "certificate has expired",
            "target principal name is incorrect",
            "Encryption(ssl/tls) handshake failed",
            "SSL Provider"
        };

        private static readonly System.Text.RegularExpressions.Regex ConnectionStringTrustOptionRegex =
            new System.Text.RegularExpressions.Regex(
                @"\bTrust\s*Server\s*Certificate\s*=\s*(?:True|False|Yes|No)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        public static bool IsCertificateTrustError(Exception? ex)
        {
            if (ex == null) return false;

            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            return IsCertificateTrustErrorRecursive(ex, visited);
        }

        private static bool IsCertificateTrustErrorRecursive(Exception? current, HashSet<Exception> visited)
        {
            if (current == null || !visited.Add(current))
            {
                return false;
            }

            string rawMessage = current.Message ?? string.Empty;
            string scrubbedMessage = ConnectionStringTrustOptionRegex.Replace(rawMessage, string.Empty);

            for (int i = 0; i < CertificateErrorIndicators.Length; i++)
            {
                if (scrubbedMessage.IndexOf(CertificateErrorIndicators[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            if (current is System.Security.Authentication.AuthenticationException &&
                (scrubbedMessage.IndexOf("TLS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 scrubbedMessage.IndexOf("SSL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 scrubbedMessage.IndexOf("certificate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 scrubbedMessage.IndexOf("handshake", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }

            if (current is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    if (IsCertificateTrustErrorRecursive(inner, visited))
                    {
                        return true;
                    }
                }
            }

            return IsCertificateTrustErrorRecursive(current.InnerException, visited);
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatConnectionError(Exception ex)
        {
            string summary = GetSafeErrorMessage(ex);
            string detailed = GetDetailedErrorText(ex);

            if (IsCertificateTrustError(ex))
            {
                const string tlsStatus =
                    "TLS certificate validation failed: untrusted certificate chain. Enable 'Trust Server Certificate' only for trusted servers.";
                string tlsToolTip = GlobalExceptionHandler.SanitizeExceptionMessage($"{tlsStatus} Cause: {summary}");
                string tlsDetailed = GlobalExceptionHandler.SanitizeExceptionMessage(
                    "TLS Certificate Validation Failed\n\n" +
                    "Cause:\n" +
                    "Mandatory TLS encryption rejected the SQL Server certificate because the certificate chain was issued by an untrusted authority (such as a self-signed development certificate) or the server hostname did not match the certificate.\n\n" +
                    "Recommended Recovery Steps:\n" +
                    "1. For a trusted local or test SQL Server instance using a self-signed certificate, check 'Trust Server Certificate' in the Authentication panel and click 'Connect' again. Enable 'Trust Server Certificate' only for servers you trust.\n" +
                    "2. For production SQL Server environments, install a certificate signed by a trusted Certificate Authority (CA) on the SQL Server host and connect using the matching server hostname so strict certificate validation remains active.\n\n" +
                    $"=== Technical Details ===\n{detailed}").TrimEnd();

                return (tlsStatus, tlsToolTip, tlsDetailed);
            }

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
