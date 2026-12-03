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

        public string DisplaySummary
        {
            get
            {
                var schemaObj = string.IsNullOrWhiteSpace(SchemaName) ? ObjectName : $"{SchemaName}.{ObjectName}";
                return $"[{ObjectType}] {schemaObj}: {Details}";
            }
        }

        public override string ToString() => DisplaySummary;
    }

    public class PreflightReport
    {
        public const int MaxDiagnosticItemsPerSection = 25;
        public const int MaxRenderedDetailLength = 256;

        private int _totalActiveSessionCount;
        private int _totalCollationBlockerCount;
        private int _totalInformationalSchemaObjectCount;
        private List<SchemaDependencyInfo> _collationBlockers = new();
        private List<SchemaDependencyInfo> _informationalSchemaObjects = new();

        public string DatabaseName { get; set; } = string.Empty;
        public string TargetCollation { get; set; } = string.Empty;
        public string BackupDirectory { get; set; } = string.Empty;
        public int UserCharacterColumnCount { get; set; }
        public int RetainedColumnCount { get; set; }
        public bool PermissionsVerified { get; set; }
        public bool ActiveSessionsVerified { get; set; }
        public bool CollationBlockersVerified { get; set; }

        public bool SchemaDependenciesVerified
        {
            get => CollationBlockersVerified;
            set => CollationBlockersVerified = value;
        }

        public bool CollationVerified { get; set; }
        public bool BackupDirectoryVerified { get; set; }
        public List<ActiveSessionInfo> ActiveSessions { get; set; } = new();

        public List<SchemaDependencyInfo> CollationBlockers
        {
            get => _collationBlockers;
            set => _collationBlockers = value ?? new();
        }

        public List<SchemaDependencyInfo> InformationalSchemaObjects
        {
            get => _informationalSchemaObjects;
            set => _informationalSchemaObjects = value ?? new();
        }

        public List<SchemaDependencyInfo> SchemaDependencies
        {
            get => _collationBlockers;
            set => _collationBlockers = value ?? new();
        }

        public List<string> MissingPermissions { get; set; } = new();
        public List<string> ValidationErrors { get; set; } = new();

        public int TotalActiveSessionCount
        {
            get => Math.Max(_totalActiveSessionCount, ActiveSessions?.Count ?? 0);
            set => _totalActiveSessionCount = Math.Max(0, value);
        }

        public int TotalCollationBlockerCount
        {
            get => Math.Max(_totalCollationBlockerCount, _collationBlockers?.Count ?? 0);
            set => _totalCollationBlockerCount = Math.Max(0, value);
        }

        public int TotalSchemaDependencyCount
        {
            get => TotalCollationBlockerCount;
            set => TotalCollationBlockerCount = value;
        }

        public int TotalInformationalSchemaObjectCount
        {
            get => Math.Max(_totalInformationalSchemaObjectCount, _informationalSchemaObjects?.Count ?? 0);
            set => _totalInformationalSchemaObjectCount = Math.Max(0, value);
        }

        public bool HasActiveSessions => TotalActiveSessionCount > 0;
        public bool HasCollationBlockers => TotalCollationBlockerCount > 0;
        public bool HasSchemaDependencies => HasCollationBlockers;
        public bool HasInformationalSchemaObjects => TotalInformationalSchemaObjectCount > 0;
        public bool HasMissingPermissions => (MissingPermissions?.Count ?? 0) > 0;
        public bool HasValidationErrors => (ValidationErrors?.Count ?? 0) > 0;

        public bool IsValid => !HasActiveSessions && !HasCollationBlockers && !HasMissingPermissions && !HasValidationErrors;
        public bool HasBlockingConditions => !IsValid;

        public string StatusBadgeText => IsValid ? "PASSED" : "BLOCKED";

        public string SummaryMessage => IsValid
            ? $"All pre-flight readiness checks passed for database '{DatabaseName}'."
            : $"Blocking conditions detected for database '{DatabaseName}'. Resolve the items below before changing collation.";

        public string CollationBlockersHeaderText =>
            $"Blocking Collation Dependencies ({TotalCollationBlockerCount})";

        public string InformationalSchemaObjectsHeaderText =>
            $"Informational Schema Objects ({TotalInformationalSchemaObjectCount}) - Not blocking database default collation";

        public string InformationalSchemaObjectsScopeNote =>
            "Existing user table columns retain their current collations during ALTER DATABASE COLLATE. These objects only affect future column-level collation changes.";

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
                if (CollationBlockersVerified && !HasCollationBlockers)
                {
                    checks.Add("Blocking Collation Dependencies (0): No schema-bound objects or character constraints block ALTER DATABASE COLLATE.");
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
            int blockerCount = TotalCollationBlockerCount;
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

            bool hasAnyCount = sessionCount > 0 || blockerCount > 0 || permissionCount > 0 || validationCount > 0;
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

                if (blockerCount > 0)
                {
                    if (needSeparator) sb.Append(", ");
                    sb.Append(blockerCount);
                    sb.Append(blockerCount == 1 ? " schema dependency" : " schema dependencies");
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
            int renderedSessions = ActiveSessions != null ? Math.Min(ActiveSessions.Count, MaxDiagnosticItemsPerSection) : 0;

            int totalBlockers = TotalCollationBlockerCount;
            int renderedBlockers = CollationBlockers != null ? Math.Min(CollationBlockers.Count, MaxDiagnosticItemsPerSection) : 0;

            int totalInformational = TotalInformationalSchemaObjectCount;
            int renderedInformational = InformationalSchemaObjects != null ? Math.Min(InformationalSchemaObjects.Count, MaxDiagnosticItemsPerSection) : 0;

            int totalPermissions = MissingPermissions?.Count ?? 0;
            int renderedPermissions = Math.Min(totalPermissions, MaxDiagnosticItemsPerSection);

            int totalValidationErrors = ValidationErrors?.Count ?? 0;
            int renderedValidationErrors = Math.Min(totalValidationErrors, MaxDiagnosticItemsPerSection);

            int totalRenderedItems = renderedSessions + renderedBlockers + renderedInformational + renderedPermissions + renderedValidationErrors;
            int estimatedCapacity = 640 + (totalRenderedItems * 128);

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

            if (HasActiveSessions)
            {
                sb.AppendLine($"\n[Active User Sessions ({totalSessions})]");
                for (int i = 0; i < renderedSessions; i++)
                {
                    var s = ActiveSessions![i];
                    sb.AppendLine(
                        $"  - Session ID: {s.SessionId}, User: {NormalizeSingleLine(s.LoginName, 128)}, Host: {NormalizeSingleLine(s.HostName, 128)}, Program: {NormalizeSingleLine(s.ProgramName, 128)}, Status: {NormalizeSingleLine(s.Status, 64)}");
                }

                int omittedSessions = totalSessions - renderedSessions;
                if (omittedSessions > 0)
                {
                    sb.AppendLine($"  ... ({omittedSessions} additional active session(s) omitted)");
                }
            }

            if (HasCollationBlockers)
            {
                sb.AppendLine($"\n[Blocking Collation Dependencies ({totalBlockers})]");
                for (int i = 0; i < renderedBlockers; i++)
                {
                    var dep = CollationBlockers![i];
                    var schemaObj = string.IsNullOrWhiteSpace(dep.SchemaName) ? dep.ObjectName : $"{dep.SchemaName}.{dep.ObjectName}";
                    sb.AppendLine($"  - [{dep.ObjectType}] {schemaObj}: {NormalizeSingleLine(dep.Details, MaxRenderedDetailLength)}");
                }

                int omittedBlockers = totalBlockers - renderedBlockers;
                if (omittedBlockers > 0)
                {
                    sb.AppendLine($"  ... ({omittedBlockers} additional blocking collation dependency item(s) omitted)");
                }
            }

            if (HasInformationalSchemaObjects)
            {
                sb.AppendLine($"\n[Informational Schema Objects ({totalInformational}) - Not blocking database default collation]");
                sb.AppendLine($"  - Note: {InformationalSchemaObjectsScopeNote}");
                for (int i = 0; i < renderedInformational; i++)
                {
                    var info = InformationalSchemaObjects![i];
                    var schemaObj = string.IsNullOrWhiteSpace(info.SchemaName) ? info.ObjectName : $"{info.SchemaName}.{info.ObjectName}";
                    sb.AppendLine($"  - [{info.ObjectType}] {schemaObj}: {NormalizeSingleLine(info.Details, MaxRenderedDetailLength)}");
                }

                int omittedInformational = totalInformational - renderedInformational;
                if (omittedInformational > 0)
                {
                    sb.AppendLine($"  ... ({omittedInformational} additional informational schema object(s) omitted)");
                }
            }

            if (HasMissingPermissions)
            {
                sb.AppendLine($"\n[Missing Permissions ({totalPermissions})]");
                for (int i = 0; i < renderedPermissions; i++)
                {
                    sb.AppendLine($"  - {NormalizeSingleLine(MissingPermissions![i], MaxRenderedDetailLength)}");
                }

                int omittedPermissions = totalPermissions - renderedPermissions;
                if (omittedPermissions > 0)
                {
                    sb.AppendLine($"  ... ({omittedPermissions} additional missing permission(s) omitted)");
                }
            }

            if (HasValidationErrors)
            {
                sb.AppendLine($"\n[Validation Errors ({totalValidationErrors})]");
                for (int i = 0; i < renderedValidationErrors; i++)
                {
                    sb.AppendLine($"  - {NormalizeSingleLine(ValidationErrors![i], MaxRenderedDetailLength)}");
                }

                int omittedValidationErrors = totalValidationErrors - renderedValidationErrors;
                if (omittedValidationErrors > 0)
                {
                    sb.AppendLine($"  ... ({omittedValidationErrors} additional validation error(s) omitted)");
                }
            }

            return sb.ToString();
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
