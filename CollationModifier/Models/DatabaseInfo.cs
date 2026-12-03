using CollationModifier.ViewModels;
using System;
using System.Collections.Generic;

namespace CollationModifier.Models
{
    public class DatabaseInfo : ViewModelBase
    {
        private string _name = string.Empty;
        private string _collation = string.Empty;
        private string _compatibilityLevel = string.Empty;
        private string _owner = string.Empty;
        private string _size = string.Empty;
        private int _userCharacterColumnCount;
        private string _userCharacterColumns = "Unknown";
        private int _retainedColumnCount;
        private string _stateDesc = "ONLINE";
        private string _userAccessDesc = "MULTI_USER";
        private bool _isReadOnly;
        private int? _sourceDatabaseId;
        private bool _isDatabaseSnapshot;
        private Guid? _replicaId;
        private bool _isAvailabilityReplica;
        private Guid? _mirroringGuid;
        private bool _isMirrored;

        public string Name
        {
            get => _name;
            set
            {
                if (SetProperty(ref _name, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(SelectorSummary));
                }
            }
        }

        public string Collation
        {
            get => _collation;
            set => SetProperty(ref _collation, value ?? string.Empty);
        }

        public string CompatibilityLevel
        {
            get => _compatibilityLevel;
            set => SetProperty(ref _compatibilityLevel, value ?? string.Empty);
        }

        public string Owner
        {
            get => _owner;
            set => SetProperty(ref _owner, value ?? string.Empty);
        }

        public string Size
        {
            get => _size;
            set => SetProperty(ref _size, value ?? string.Empty);
        }

        public int UserCharacterColumnCount
        {
            get => _userCharacterColumnCount;
            set
            {
                int normalized = value < 0 ? 0 : value;
                SetProperty(ref _userCharacterColumnCount, normalized);
                UserCharacterColumns = normalized.ToString();
            }
        }

        public string UserCharacterColumns
        {
            get => _userCharacterColumns;
            set => SetProperty(ref _userCharacterColumns, value ?? string.Empty);
        }

        public int RetainedColumnCount
        {
            get => _retainedColumnCount;
            set => SetProperty(ref _retainedColumnCount, value < 0 ? 0 : value);
        }

        public string StateDesc
        {
            get => _stateDesc;
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? "ONLINE" : value.Trim();
                if (SetProperty(ref _stateDesc, normalized))
                {
                    NotifyWritabilityMetadataChanged();
                }
            }
        }

        public string UserAccessDesc
        {
            get => _userAccessDesc;
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? "MULTI_USER" : value.Trim();
                if (SetProperty(ref _userAccessDesc, normalized))
                {
                    NotifyWritabilityMetadataChanged();
                }
            }
        }

        public bool IsReadOnly
        {
            get => _isReadOnly;
            set
            {
                if (SetProperty(ref _isReadOnly, value))
                {
                    NotifyWritabilityMetadataChanged();
                }
            }
        }

        public int? SourceDatabaseId
        {
            get => _sourceDatabaseId;
            set
            {
                if (SetProperty(ref _sourceDatabaseId, value))
                {
                    _isDatabaseSnapshot = value.HasValue;
                    OnPropertyChanged(nameof(IsDatabaseSnapshot));
                    NotifyWritabilityMetadataChanged();
                }
            }
        }

        public bool IsDatabaseSnapshot
        {
            get => _isDatabaseSnapshot || _sourceDatabaseId.HasValue;
            set
            {
                if (_isDatabaseSnapshot != value || (!value && _sourceDatabaseId.HasValue))
                {
                    _isDatabaseSnapshot = value;
                    if (!value && _sourceDatabaseId.HasValue)
                    {
                        _sourceDatabaseId = null;
                        OnPropertyChanged(nameof(SourceDatabaseId));
                    }
                    OnPropertyChanged(nameof(IsDatabaseSnapshot));
                    NotifyWritabilityMetadataChanged();
                }
            }
        }

        public Guid? ReplicaId
        {
            get => _replicaId;
            set
            {
                if (SetProperty(ref _replicaId, value))
                {
                    _isAvailabilityReplica = value.HasValue;
                    OnPropertyChanged(nameof(IsAvailabilityReplica));
                    NotifyWritabilityMetadataChanged();
                }
            }
        }

        public bool IsAvailabilityReplica
        {
            get => _isAvailabilityReplica || _replicaId.HasValue;
            set
            {
                if (_isAvailabilityReplica != value || (!value && _replicaId.HasValue))
                {
                    _isAvailabilityReplica = value;
                    if (!value && _replicaId.HasValue)
                    {
                        _replicaId = null;
                        OnPropertyChanged(nameof(ReplicaId));
                    }
                    OnPropertyChanged(nameof(IsAvailabilityReplica));
                    NotifyWritabilityMetadataChanged();
                }
            }
        }

        public Guid? MirroringGuid
        {
            get => _mirroringGuid;
            set
            {
                if (SetProperty(ref _mirroringGuid, value))
                {
                    _isMirrored = value.HasValue;
                    OnPropertyChanged(nameof(IsMirrored));
                    NotifyWritabilityMetadataChanged();
                }
            }
        }

        public bool IsMirrored
        {
            get => _isMirrored || _mirroringGuid.HasValue;
            set
            {
                if (_isMirrored != value || (!value && _mirroringGuid.HasValue))
                {
                    _isMirrored = value;
                    if (!value && _mirroringGuid.HasValue)
                    {
                        _mirroringGuid = null;
                        OnPropertyChanged(nameof(MirroringGuid));
                    }
                    OnPropertyChanged(nameof(IsMirrored));
                    NotifyWritabilityMetadataChanged();
                }
            }
        }

        public bool IsOnline =>
            string.IsNullOrWhiteSpace(_stateDesc) ||
            string.Equals(_stateDesc.Trim(), "ONLINE", StringComparison.OrdinalIgnoreCase);

        public bool IsWritable =>
            IsOnline &&
            !IsReadOnly &&
            !IsDatabaseSnapshot &&
            !IsAvailabilityReplica &&
            !IsMirrored;

        public bool HasNonWritableBadge => !IsWritable;

        public string StateBadgeText
        {
            get
            {
                string effectiveAccess = string.IsNullOrWhiteSpace(_userAccessDesc)
                    ? "MULTI_USER"
                    : _userAccessDesc.Trim().ToUpperInvariant();

                if (IsWritable)
                {
                    return $"READ_WRITE \u00B7 {effectiveAccess}";
                }

                var badges = new List<string>(4);
                if (!IsOnline)
                {
                    badges.Add(_stateDesc.Trim().ToUpperInvariant());
                }
                if (IsDatabaseSnapshot)
                {
                    badges.Add("SNAPSHOT");
                }
                if (IsReadOnly)
                {
                    badges.Add("READ-ONLY");
                }
                if (IsMirrored)
                {
                    badges.Add("MIRRORED");
                }
                if (IsAvailabilityReplica)
                {
                    badges.Add("AVAILABILITY REPLICA");
                }

                return string.Join(" \u00B7 ", badges);
            }
        }

        public string AccessWritabilitySummary
        {
            get
            {
                string effectiveAccess = string.IsNullOrWhiteSpace(_userAccessDesc)
                    ? "MULTI_USER"
                    : _userAccessDesc.Trim().ToUpperInvariant();

                if (IsWritable)
                {
                    return $"Writable (READ_WRITE) \u00B7 {effectiveAccess}";
                }

                var reasons = new List<string>(4);
                if (!IsOnline)
                {
                    reasons.Add(_stateDesc.Trim());
                }
                if (IsDatabaseSnapshot)
                {
                    reasons.Add("Database Snapshot");
                }
                if (IsReadOnly)
                {
                    reasons.Add("Read-Only");
                }
                if (IsMirrored)
                {
                    reasons.Add("Mirrored");
                }
                if (IsAvailabilityReplica)
                {
                    reasons.Add("Availability Replica");
                }

                return $"Non-writable ({string.Join(", ", reasons)}) \u00B7 {effectiveAccess}";
            }
        }

        public string SelectorSummary =>
            string.IsNullOrWhiteSpace(_name)
                ? string.Empty
                : $"{_name}  [{StateBadgeText}]";

        public static string FormatCollationDisplay(string? collation, string? stateDesc)
        {
            if (!string.IsNullOrWhiteSpace(collation))
            {
                return collation;
            }

            if (!string.IsNullOrWhiteSpace(stateDesc) &&
                !string.Equals(stateDesc.Trim(), "ONLINE", StringComparison.OrdinalIgnoreCase))
            {
                return $"Unavailable ({stateDesc.Trim()})";
            }

            return "Unknown";
        }

        private void NotifyWritabilityMetadataChanged()
        {
            OnPropertyChanged(nameof(IsOnline));
            OnPropertyChanged(nameof(IsWritable));
            OnPropertyChanged(nameof(HasNonWritableBadge));
            OnPropertyChanged(nameof(StateBadgeText));
            OnPropertyChanged(nameof(AccessWritabilitySummary));
            OnPropertyChanged(nameof(SelectorSummary));
        }
    }
}
