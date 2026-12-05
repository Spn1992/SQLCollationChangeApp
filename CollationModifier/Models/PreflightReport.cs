using System;
using System.Collections.Generic;
using System.Text;

namespace CollationModifier.Models
{
    public class ActiveSessionInfo
    {
        public int SessionId { get; set; }
        public string LoginName { get; set; } = string.Empty;
        public string HostName { get; set; } = string.Empty;
        public string ProgramName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;

        public string DisplaySummary =>
            $"Session ID: {SessionId}, User: {LoginName}, Host: {HostName}, Program: {ProgramName}, Status: {Status}";

        public override string ToString() => DisplaySummary;
    }

    public class SchemaDependencyInfo
    {
        public string ObjectName { get; set; } = string.Empty;
        public string ObjectType { get; set; } = string.Empty;
        public string SchemaName { get; set; } = string.Empty;
        public string Details { get; set; } = string.Empty;

        internal string GetQualifiedObjectName() =>
            string.IsNullOrWhiteSpace(SchemaName) ? (ObjectName ?? string.Empty) : $"{SchemaName}.{ObjectName}";

        public string DisplaySummary =>
            $"[{ObjectType}] {GetQualifiedObjectName()}: {Details}";

        public override string ToString() => DisplaySummary;
    }

    public class PreflightReport
    {
        public const int MaxDiagnosticItemsPerSection = 25;
        public const int MaxRenderedDetailLength = 256;

        private int _totalActiveSessionCount;
        private int _totalSchemaDependencyCount;

        public string DatabaseName { get; set; } = string.Empty;
        public string TargetCollation { get; set; } = string.Empty;
        public string BackupDirectory { get; set; } = string.Empty;
        public int UserCharacterColumnCount { get; set; }
        public int RetainedColumnCount { get; set; }
        public bool PermissionsVerified { get; set; }
        public bool ActiveSessionsVerified { get; set; }
        public bool SchemaDependenciesVerified { get; set; }
        public bool CollationVerified { get; set; }
        public bool BackupDirectoryVerified { get; set; }
        public List<ActiveSessionInfo> ActiveSessions { get; set; } = new();
        public List<SchemaDependencyInfo> SchemaDependencies { get; set; } = new();
        public List<string> MissingPermissions { get; set; } = new();
        public List<string> ValidationErrors { get; set; } = new();

        public int TotalActiveSessionCount
        {
            get => Math.Max(_totalActiveSessionCount, ActiveSessions?.Count ?? 0);
            set => _totalActiveSessionCount = Math.Max(0, value);
        }

        public int TotalSchemaDependencyCount
        {
            get => Math.Max(_totalSchemaDependencyCount, SchemaDependencies?.Count ?? 0);
            set => _totalSchemaDependencyCount = Math.Max(0, value);
        }

        public bool HasActiveSessions => TotalActiveSessionCount > 0;
        public bool HasSchemaDependencies => TotalSchemaDependencyCount > 0;
        public bool HasMissingPermissions => (MissingPermissions?.Count ?? 0) > 0;
        public bool HasValidationErrors => (ValidationErrors?.Count ?? 0) > 0;

        public bool IsValid => !HasActiveSessions && !HasSchemaDependencies && !HasMissingPermissions && !HasValidationErrors;
        public bool HasBlockingConditions => !IsValid;

        public string StatusBadgeText => IsValid ? "PASSED" : "BLOCKED";

        public string SummaryMessage => IsValid
            ? $"All pre-flight readiness checks passed for database '{DatabaseName}'."
            : $"Blocking conditions detected for database '{DatabaseName}'. Resolve the items below before changing collation.";

        public IReadOnlyList<string> PassedChecks
        {
            get
            {
                if (!IsValid)
                {
                    return Array.Empty<string>();
                }

                var checks = new List<string>(5);
                if (PermissionsVerified && !HasMissingPermissions)
                {
                    checks.Add("Required database permissions verified (ALTER, BACKUP DATABASE).");
                }
                if (ActiveSessionsVerified && !HasActiveSessions)
                {
                    checks.Add("No active user sessions blocking SINGLE_USER mode.");
                }
                if (SchemaDependenciesVerified && !HasSchemaDependencies)
                {
                    checks.Add("No blocking schema dependencies detected.");
                }
                if (CollationVerified && !string.IsNullOrWhiteSpace(TargetCollation))
                {
                    checks.Add($"Target collation '{TargetCollation.Trim()}' verified on SQL Server.");
                }
                if (BackupDirectoryVerified && !string.IsNullOrWhiteSpace(BackupDirectory))
                {
                    checks.Add($"Backup directory '{BackupDirectory.Trim()}' verified on SQL Server host.");
                }

                return checks;
            }
        }

        public string GetSingleLineFailureSummary()
        {
            int sessionCount = TotalActiveSessionCount;
            int dependencyCount = TotalSchemaDependencyCount;
            int permissionCount = MissingPermissions?.Count ?? 0;
            int validationCount = ValidationErrors?.Count ?? 0;

            var sb = new StringBuilder(192);
            sb.Append("Pre-flight validation failed");
            if (!string.IsNullOrWhiteSpace(DatabaseName))
            {
                sb.Append(" for database '");
                sb.Append(NormalizeSingleLine(DatabaseName, 128));
                sb.Append('\'');
            }

            bool hasAnyCount = sessionCount > 0 || dependencyCount > 0 || permissionCount > 0 || validationCount > 0;
            if (hasAnyCount)
            {
                sb.Append(" (");
                bool needSeparator = false;

                if (sessionCount > 0)
                {
                    sb.Append(sessionCount);
                    sb.Append(sessionCount == 1 ? " active session" : " active sessions");
                    needSeparator = true;
                }

                if (dependencyCount > 0)
                {
                    if (needSeparator) sb.Append(", ");
                    sb.Append(dependencyCount);
                    sb.Append(dependencyCount == 1 ? " schema dependency" : " schema dependencies");
                    needSeparator = true;
                }

                if (permissionCount > 0)
                {
                    if (needSeparator) sb.Append(", ");
                    sb.Append(permissionCount);
                    sb.Append(permissionCount == 1 ? " missing permission" : " missing permissions");
                    needSeparator = true;
                }

                if (validationCount > 0)
                {
                    if (needSeparator) sb.Append(", ");
                    sb.Append(validationCount);
                    sb.Append(validationCount == 1 ? " validation error" : " validation errors");
                }

                sb.Append(')');
            }

            if (validationCount > 0 && ValidationErrors != null)
            {
                string firstError = NormalizeSingleLine(ValidationErrors[0], MaxRenderedDetailLength);
                if (!string.IsNullOrEmpty(firstError))
                {
                    sb.Append(": ");
                    sb.Append(firstError);
                }
            }

            return sb.ToString();
        }

        public virtual string GetDiagnosticSummary()
        {
            int totalSessions = TotalActiveSessionCount;
            int totalDependencies = TotalSchemaDependencyCount;
            int totalPermissions = MissingPermissions?.Count ?? 0;
            int totalValidationErrors = ValidationErrors?.Count ?? 0;

            int totalRenderedItems =
                GetRenderedItemCount(ActiveSessions) +
                GetRenderedItemCount(SchemaDependencies) +
                GetRenderedItemCount(MissingPermissions) +
                GetRenderedItemCount(ValidationErrors);
            int estimatedCapacity = 512 + (totalRenderedItems * 128);

            var sb = new StringBuilder(estimatedCapacity);
            sb.AppendLine($"Pre-flight Validation Report for Database '{DatabaseName}':");
            sb.AppendLine($"Status: {(IsValid ? "PASSED" : "FAILED (Blocking items found)")}");

            string targetCollationDetail = string.IsNullOrWhiteSpace(TargetCollation)
                ? string.Empty
                : $" (Differing from '{TargetCollation}')";
            sb.AppendLine("\n[Column Collation Scope (Informational)]");
            sb.AppendLine($"  - User Table Character Columns: {UserCharacterColumnCount}");
            sb.AppendLine($"  - User Columns Retaining Prior Collations{targetCollationDetail}: {RetainedColumnCount}");
            sb.AppendLine("  - Scope Note: ALTER DATABASE COLLATE changes only the database default collation and leaves existing user columns unchanged.");

            var passedChecks = PassedChecks;
            if (IsValid && passedChecks.Count > 0)
            {
                sb.AppendLine($"\n[Passed Checks ({passedChecks.Count})]");
                foreach (var check in passedChecks)
                {
                    sb.AppendLine($"  - {check}");
                }
            }

            AppendDiagnosticSection(
                sb,
                "Active User Sessions",
                ActiveSessions,
                totalSessions,
                "active session(s)",
                static (builder, s) => builder.Append(
                    $"Session ID: {s.SessionId}, User: {NormalizeSingleLine(s.LoginName, 128)}, Host: {NormalizeSingleLine(s.HostName, 128)}, Program: {NormalizeSingleLine(s.ProgramName, 128)}, Status: {NormalizeSingleLine(s.Status, 64)}"));

            AppendDiagnosticSection(
                sb,
                "Schema Dependencies",
                SchemaDependencies,
                totalDependencies,
                "schema dependency item(s)",
                static (builder, dep) => builder.Append(
                    $"[{dep.ObjectType}] {dep.GetQualifiedObjectName()}: {NormalizeSingleLine(dep.Details, MaxRenderedDetailLength)}"));

            AppendDiagnosticSection(
                sb,
                "Missing Permissions",
                MissingPermissions,
                totalPermissions,
                "missing permission(s)",
                static (builder, permission) => builder.Append(NormalizeSingleLine(permission, MaxRenderedDetailLength)));

            AppendDiagnosticSection(
                sb,
                "Validation Errors",
                ValidationErrors,
                totalValidationErrors,
                "validation error(s)",
                static (builder, error) => builder.Append(NormalizeSingleLine(error, MaxRenderedDetailLength)));

            return sb.ToString();
        }

        private static int GetRenderedItemCount<T>(IReadOnlyList<T>? items) =>
            items != null ? Math.Min(items.Count, MaxDiagnosticItemsPerSection) : 0;

        private static void AppendDiagnosticSection<T>(
            StringBuilder sb,
            string sectionTitle,
            IReadOnlyList<T>? items,
            int totalCount,
            string omittedItemLabel,
            Action<StringBuilder, T> formatItem)
        {
            if (totalCount <= 0)
            {
                return;
            }

            int renderedCount = GetRenderedItemCount(items);
            sb.AppendLine($"\n[{sectionTitle} ({totalCount})]");
            if (items != null)
            {
                for (int i = 0; i < renderedCount; i++)
                {
                    sb.Append("  - ");
                    formatItem(sb, items[i]);
                    sb.AppendLine();
                }
            }

            int omittedCount = totalCount - renderedCount;
            if (omittedCount > 0)
            {
                sb.AppendLine($"  ... ({omittedCount} additional {omittedItemLabel} omitted)");
            }
        }

        internal static string NormalizeSingleLine(string? text, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            string trimmed = text.Trim();
            bool hasLineBreak = trimmed.IndexOf('\r') >= 0 || trimmed.IndexOf('\n') >= 0;
            if (!hasLineBreak && trimmed.Length <= maxLength)
            {
                return trimmed;
            }

            int limit = Math.Min(trimmed.Length, maxLength);
            var sb = new StringBuilder(limit + 3);
            bool previousWasNewline = false;

            for (int i = 0; i < trimmed.Length && sb.Length < maxLength; i++)
            {
                char ch = trimmed[i];
                if (ch == '\r' || ch == '\n')
                {
                    if (!previousWasNewline && sb.Length > 0 && sb[sb.Length - 1] != ' ')
                    {
                        sb.Append(' ');
                    }
                    previousWasNewline = true;
                }
                else
                {
                    sb.Append(ch);
                    previousWasNewline = false;
                }
            }

            if (trimmed.Length > maxLength && sb.Length >= maxLength)
            {
                if (maxLength > 3)
                {
                    sb.Length = maxLength - 3;
                    sb.Append("...");
                }
            }

            return sb.ToString().TrimEnd();
        }
    }
}
