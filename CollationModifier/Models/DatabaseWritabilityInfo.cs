using System;
using System.Collections.Generic;

namespace CollationModifier.Models
{
    public sealed class DatabaseWritabilityInfo
    {
        public const string MultiUserMode = "MULTI_USER";
        public const string RestrictedUserMode = "RESTRICTED_USER";
        public const string SingleUserMode = "SINGLE_USER";

        public string DatabaseName { get; init; } = string.Empty;
        public bool DatabaseFound { get; init; } = true;
        public string StateDesc { get; init; } = "ONLINE";
        public string UserAccessDesc { get; init; } = MultiUserMode;
        public bool IsReadOnly { get; init; }
        public int? SourceDatabaseId { get; init; }
        public Guid? ReplicaId { get; init; }
        public Guid? MirroringGuid { get; init; }

        public bool IsOnline =>
            DatabaseFound &&
            string.Equals(StateDesc?.Trim(), "ONLINE", StringComparison.OrdinalIgnoreCase);

        public bool IsSnapshot => SourceDatabaseId.HasValue;
        public bool IsAvailabilityReplica => ReplicaId.HasValue;
        public bool IsMirrored => MirroringGuid.HasValue;

        public bool IsWritable =>
            DatabaseFound &&
            IsOnline &&
            !IsReadOnly &&
            !IsSnapshot &&
            !IsAvailabilityReplica &&
            !IsMirrored;

        public string NormalizedRestoreAccessMode => NormalizeRestoreAccessMode(UserAccessDesc);

        public static string NormalizeRestoreAccessMode(string? userAccessDesc)
        {
            return string.Equals(userAccessDesc?.Trim(), RestrictedUserMode, StringComparison.OrdinalIgnoreCase)
                ? RestrictedUserMode
                : MultiUserMode;
        }

        public string BuildSelectionWarningMessage()
        {
            if (IsWritable)
            {
                return string.Empty;
            }

            string dbLabel = string.IsNullOrWhiteSpace(DatabaseName) ? "Selected database" : DatabaseName.Trim();
            if (!DatabaseFound)
            {
                return $"{dbLabel} was not found in sys.databases. Collation changes are disabled until the database catalog is refreshed.";
            }

            var reasons = new List<string>(5);
            if (!IsOnline)
            {
                string stateLabel = string.IsNullOrWhiteSpace(StateDesc) ? "NON-ONLINE" : StateDesc.Trim().ToUpperInvariant();
                reasons.Add(stateLabel);
            }

            if (IsSnapshot)
            {
                reasons.Add("a database snapshot");
            }
            else if (IsReadOnly)
            {
                reasons.Add("READ_ONLY");
            }

            if (IsAvailabilityReplica)
            {
                reasons.Add("joined to an Always On availability group");
            }

            if (IsMirrored)
            {
                reasons.Add("configured for database mirroring");
            }

            string reasonPhrase = FormatConjunctionList(reasons);
            string accessLabel = string.IsNullOrWhiteSpace(UserAccessDesc)
                ? MultiUserMode
                : UserAccessDesc.Trim().ToUpperInvariant();

            return $"{dbLabel} is {reasonPhrase} (current access: {accessLabel}). Collation changes are disabled until writability blockers are resolved.";
        }

        public List<string> GetValidationErrors()
        {
            var errors = new List<string>();
            if (IsWritable)
            {
                return errors;
            }

            string dbLabel = string.IsNullOrWhiteSpace(DatabaseName) ? "Unknown" : DatabaseName.Trim();
            if (!DatabaseFound)
            {
                errors.Add($"Database '{dbLabel}' was not found in sys.databases on the target SQL Server instance.");
                return errors;
            }

            if (!IsOnline)
            {
                string stateLabel = string.IsNullOrWhiteSpace(StateDesc) ? "UNKNOWN" : StateDesc.Trim().ToUpperInvariant();
                if (string.Equals(stateLabel, "OFFLINE", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Database '{dbLabel}' is OFFLINE and cannot be accessed or modified. Bring the database ONLINE before changing collation.");
                }
                else if (string.Equals(stateLabel, "RESTORING", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Database '{dbLabel}' is RESTORING and rejects ALTER DATABASE COLLATE statements until recovery completes.");
                }
                else
                {
                    errors.Add($"Database '{dbLabel}' is in '{stateLabel}' state rather than ONLINE and cannot be modified.");
                }
            }

            if (IsSnapshot)
            {
                errors.Add($"Database '{dbLabel}' is a database snapshot (source_database_id = {SourceDatabaseId!.Value}). ALTER DATABASE cannot modify database snapshots.");
            }
            else if (IsReadOnly)
            {
                errors.Add($"Database '{dbLabel}' is READ_ONLY. Set the database to READ_WRITE before changing collation.");
            }

            if (IsMirrored)
            {
                errors.Add($"Database '{dbLabel}' participates in database mirroring and cannot enter SINGLE_USER mode or change collation while mirrored.");
            }

            if (IsAvailabilityReplica)
            {
                errors.Add($"Database '{dbLabel}' belongs to an Always On availability group replica and cannot enter SINGLE_USER mode.");
            }

            return errors;
        }

        private static string FormatConjunctionList(IReadOnlyList<string> items)
        {
            if (items.Count == 0)
            {
                return "not writable";
            }

            if (items.Count == 1)
            {
                return items[0];
            }

            if (items.Count == 2)
            {
                return $"{items[0]} and {items[1]}";
            }

            var prefix = new string[items.Count - 1];
            for (int i = 0; i < items.Count - 1; i++)
            {
                prefix[i] = items[i];
            }

            return $"{string.Join(", ", prefix)}, and {items[items.Count - 1]}";
        }
    }
}
