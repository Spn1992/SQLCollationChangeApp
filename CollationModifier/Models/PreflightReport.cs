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

        public bool HasActiveSessions => ActiveSessions.Count > 0;
        public bool HasSchemaDependencies => SchemaDependencies.Count > 0;
        public bool HasMissingPermissions => MissingPermissions.Count > 0;
        public bool HasValidationErrors => ValidationErrors.Count > 0;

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
                    return System.Array.Empty<string>();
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

        public string GetDiagnosticSummary()
        {
            var sb = new StringBuilder();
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
                sb.AppendLine($"\n[Active User Sessions ({ActiveSessions.Count})]");
                foreach (var s in ActiveSessions)
                {
                    sb.AppendLine($"  - Session ID: {s.SessionId}, User: {s.LoginName}, Host: {s.HostName}, Program: {s.ProgramName}, Status: {s.Status}");
                }
            }

            if (HasSchemaDependencies)
            {
                sb.AppendLine($"\n[Schema Dependencies ({SchemaDependencies.Count})]");
                foreach (var dep in SchemaDependencies)
                {
                    var schemaObj = string.IsNullOrWhiteSpace(dep.SchemaName) ? dep.ObjectName : $"{dep.SchemaName}.{dep.ObjectName}";
                    sb.AppendLine($"  - [{dep.ObjectType}] {schemaObj}: {dep.Details}");
                }
            }

            if (HasMissingPermissions)
            {
                sb.AppendLine($"\n[Missing Permissions ({MissingPermissions.Count})]");
                foreach (var perm in MissingPermissions)
                {
                    sb.AppendLine($"  - {perm}");
                }
            }

            if (HasValidationErrors)
            {
                sb.AppendLine($"\n[Validation Errors ({ValidationErrors.Count})]");
                foreach (var err in ValidationErrors)
                {
                    sb.AppendLine($"  - {err}");
                }
            }

            return sb.ToString();
        }
    }
}
