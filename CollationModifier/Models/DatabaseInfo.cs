using CollationModifier.ViewModels;
using System;

namespace CollationModifier.Models
{
    public enum ColumnScopeInspectionState
    {
        Uninspected = 0,
        Inspecting = 1,
        Resolved = 2,
        AccessError = 3
    }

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
        private ColumnScopeInspectionState _scopeInspectionState = ColumnScopeInspectionState.Uninspected;
        private bool _hasResolvedColumnScope;
        private string _evaluatedTargetCollation = string.Empty;
        private string _scopeAccessWarningMessage = string.Empty;

        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        public string Collation
        {
            get => _collation;
            set => SetProperty(ref _collation, value);
        }

        public string CompatibilityLevel
        {
            get => _compatibilityLevel;
            set => SetProperty(ref _compatibilityLevel, value);
        }

        public string Owner
        {
            get => _owner;
            set => SetProperty(ref _owner, value);
        }

        public string Size
        {
            get => _size;
            set => SetProperty(ref _size, value);
        }

        public int UserCharacterColumnCount
        {
            get => _userCharacterColumnCount;
            set
            {
                int normalized = value < 0 ? 0 : value;
                string formatted = normalized.ToString();
                string previousSummary = RetainedColumnsSummary;
                bool countChanged = _userCharacterColumnCount != normalized;
                bool textChanged = _userCharacterColumns != formatted;
                bool stateChanged = _scopeInspectionState != ColumnScopeInspectionState.Resolved;
                bool wasInspecting = IsScopeInspecting;
                bool wasAccessError = HasScopeAccessError;
                bool resolvedChanged = !_hasResolvedColumnScope;
                bool warningChanged = _scopeAccessWarningMessage.Length > 0;

                _userCharacterColumnCount = normalized;
                _userCharacterColumns = formatted;
                _scopeInspectionState = ColumnScopeInspectionState.Resolved;
                _hasResolvedColumnScope = true;
                _scopeAccessWarningMessage = string.Empty;

                NotifyAtomicScopeTransition(
                    stateChanged,
                    wasInspecting != IsScopeInspecting,
                    resolvedChanged,
                    wasAccessError != HasScopeAccessError,
                    countChanged,
                    retainedChanged: false,
                    collationChanged: false,
                    warningChanged,
                    textChanged,
                    previousSummary != RetainedColumnsSummary);
            }
        }

        public string UserCharacterColumns
        {
            get => _userCharacterColumns;
            set => SetProperty(ref _userCharacterColumns, value);
        }

        public int RetainedColumnCount
        {
            get => _retainedColumnCount;
            set
            {
                int normalized = value < 0 ? 0 : value;
                if (SetProperty(ref _retainedColumnCount, normalized))
                {
                    OnPropertyChanged(nameof(RetainedColumnsSummary));
                }
            }
        }

        public ColumnScopeInspectionState ScopeInspectionState => _scopeInspectionState;

        public bool IsScopeInspecting => _scopeInspectionState == ColumnScopeInspectionState.Inspecting;

        public bool HasResolvedColumnScope => _hasResolvedColumnScope;

        public bool HasScopeAccessError => _scopeInspectionState == ColumnScopeInspectionState.AccessError;

        public string EvaluatedTargetCollation => _evaluatedTargetCollation;

        public string ScopeAccessWarningMessage => _scopeAccessWarningMessage;

        public string RetainedColumnsSummary
        {
            get
            {
                if (_scopeInspectionState == ColumnScopeInspectionState.AccessError)
                {
                    return "Unavailable until database is online";
                }

                if (!_hasResolvedColumnScope)
                {
                    return _scopeInspectionState == ColumnScopeInspectionState.Inspecting
                        ? "Inspecting..."
                        : "Unknown";
                }

                if (_userCharacterColumnCount == 0)
                {
                    return "0 character columns in user tables";
                }

                if (string.IsNullOrWhiteSpace(_evaluatedTargetCollation))
                {
                    return _scopeInspectionState == ColumnScopeInspectionState.Inspecting
                        ? "Inspecting..."
                        : "Enter target collation to compare";
                }

                string columnLabel = _userCharacterColumnCount == 1 ? "column" : "columns";
                string verb = _retainedColumnCount == 1 ? "retains" : "retain";
                return $"{_retainedColumnCount} of {_userCharacterColumnCount} {columnLabel} {verb} prior collation";
            }
        }

        public void ResetScopeState()
        {
            string previousSummary = RetainedColumnsSummary;
            bool stateChanged = _scopeInspectionState != ColumnScopeInspectionState.Uninspected;
            bool wasInspecting = IsScopeInspecting;
            bool wasAccessError = HasScopeAccessError;
            bool resolvedChanged = _hasResolvedColumnScope;
            bool totalChanged = _userCharacterColumnCount != 0;
            bool retainedChanged = _retainedColumnCount != 0;
            bool collationChanged = _evaluatedTargetCollation.Length > 0;
            bool warningChanged = _scopeAccessWarningMessage.Length > 0;
            bool textChanged = _userCharacterColumns != "Unknown";

            _scopeInspectionState = ColumnScopeInspectionState.Uninspected;
            _hasResolvedColumnScope = false;
            _userCharacterColumnCount = 0;
            _retainedColumnCount = 0;
            _evaluatedTargetCollation = string.Empty;
            _scopeAccessWarningMessage = string.Empty;
            _userCharacterColumns = "Unknown";

            NotifyAtomicScopeTransition(
                stateChanged,
                wasInspecting != IsScopeInspecting,
                resolvedChanged,
                wasAccessError != HasScopeAccessError,
                totalChanged,
                retainedChanged,
                collationChanged,
                warningChanged,
                textChanged,
                previousSummary != RetainedColumnsSummary);
        }

        public void BeginScopeInspection(bool preserveResolvedCounts = false)
        {
            string previousSummary = RetainedColumnsSummary;
            bool keepResolved = preserveResolvedCounts && _hasResolvedColumnScope;
            bool wasInspecting = IsScopeInspecting;
            bool wasAccessError = HasScopeAccessError;
            bool stateChanged = _scopeInspectionState != ColumnScopeInspectionState.Inspecting;
            bool warningChanged = _scopeAccessWarningMessage.Length > 0;

            _scopeInspectionState = ColumnScopeInspectionState.Inspecting;
            _scopeAccessWarningMessage = string.Empty;

            bool resolvedChanged = false;
            bool totalChanged = false;
            bool retainedChanged = false;
            bool collationChanged = false;
            bool textChanged = false;

            if (!keepResolved)
            {
                resolvedChanged = _hasResolvedColumnScope;
                totalChanged = _userCharacterColumnCount != 0;
                retainedChanged = _retainedColumnCount != 0;
                collationChanged = _evaluatedTargetCollation.Length > 0;
                textChanged = _userCharacterColumns != "Inspecting...";

                _hasResolvedColumnScope = false;
                _userCharacterColumnCount = 0;
                _retainedColumnCount = 0;
                _evaluatedTargetCollation = string.Empty;
                _userCharacterColumns = "Inspecting...";
            }

            NotifyAtomicScopeTransition(
                stateChanged,
                wasInspecting != IsScopeInspecting,
                resolvedChanged,
                wasAccessError != HasScopeAccessError,
                totalChanged,
                retainedChanged,
                collationChanged,
                warningChanged,
                textChanged,
                previousSummary != RetainedColumnsSummary);
        }

        public void ApplyResolvedScope(int userCharacterColumnCount, int retainedColumnCount, string? evaluatedTargetCollation = null)
        {
            int normalizedTotal = userCharacterColumnCount < 0 ? 0 : userCharacterColumnCount;
            int normalizedRetained = retainedColumnCount < 0 ? 0 : retainedColumnCount;
            string normalizedCollation = evaluatedTargetCollation?.Trim() ?? string.Empty;
            string formattedTotal = normalizedTotal.ToString();

            string previousSummary = RetainedColumnsSummary;
            bool wasInspecting = IsScopeInspecting;
            bool wasAccessError = HasScopeAccessError;
            bool stateChanged = _scopeInspectionState != ColumnScopeInspectionState.Resolved;
            bool resolvedChanged = !_hasResolvedColumnScope;
            bool totalChanged = _userCharacterColumnCount != normalizedTotal;
            bool retainedChanged = _retainedColumnCount != normalizedRetained;
            bool collationChanged = !string.Equals(_evaluatedTargetCollation, normalizedCollation, StringComparison.Ordinal);
            bool warningChanged = _scopeAccessWarningMessage.Length > 0;
            bool textChanged = _userCharacterColumns != formattedTotal;

            _scopeInspectionState = ColumnScopeInspectionState.Resolved;
            _hasResolvedColumnScope = true;
            _userCharacterColumnCount = normalizedTotal;
            _retainedColumnCount = normalizedRetained;
            _evaluatedTargetCollation = normalizedCollation;
            _scopeAccessWarningMessage = string.Empty;
            _userCharacterColumns = formattedTotal;

            NotifyAtomicScopeTransition(
                stateChanged,
                wasInspecting != IsScopeInspecting,
                resolvedChanged,
                wasAccessError != HasScopeAccessError,
                totalChanged,
                retainedChanged,
                collationChanged,
                warningChanged,
                textChanged,
                previousSummary != RetainedColumnsSummary);
        }

        public void CopyResolvedScopeFrom(DatabaseInfo? source)
        {
            if (source == null || !source.HasResolvedColumnScope)
            {
                return;
            }

            ApplyResolvedScope(
                source.UserCharacterColumnCount,
                source.RetainedColumnCount,
                source.EvaluatedTargetCollation);
        }

        public void ApplyScopeAccessError(string warningMessage)
        {
            string safeWarning = warningMessage?.Trim() ?? string.Empty;
            const string unavailableDisplay = "Unavailable (access error)";

            string previousSummary = RetainedColumnsSummary;
            bool wasInspecting = IsScopeInspecting;
            bool wasAccessError = HasScopeAccessError;
            bool stateChanged = _scopeInspectionState != ColumnScopeInspectionState.AccessError;
            bool resolvedChanged = _hasResolvedColumnScope;
            bool totalChanged = _userCharacterColumnCount != 0;
            bool retainedChanged = _retainedColumnCount != 0;
            bool collationChanged = _evaluatedTargetCollation.Length > 0;
            bool warningChanged = !string.Equals(_scopeAccessWarningMessage, safeWarning, StringComparison.Ordinal);
            bool textChanged = _userCharacterColumns != unavailableDisplay;

            _scopeInspectionState = ColumnScopeInspectionState.AccessError;
            _hasResolvedColumnScope = false;
            _userCharacterColumnCount = 0;
            _retainedColumnCount = 0;
            _evaluatedTargetCollation = string.Empty;
            _scopeAccessWarningMessage = safeWarning;
            _userCharacterColumns = unavailableDisplay;

            NotifyAtomicScopeTransition(
                stateChanged,
                wasInspecting != IsScopeInspecting,
                resolvedChanged,
                wasAccessError != HasScopeAccessError,
                totalChanged,
                retainedChanged,
                collationChanged,
                warningChanged,
                textChanged,
                previousSummary != RetainedColumnsSummary);
        }

        public void CancelScopeInspection()
        {
            if (!IsScopeInspecting)
            {
                return;
            }

            if (_hasResolvedColumnScope)
            {
                string formattedTotal = _userCharacterColumnCount.ToString();
                string previousSummary = RetainedColumnsSummary;
                bool wasInspecting = IsScopeInspecting;
                bool wasAccessError = HasScopeAccessError;
                bool stateChanged = _scopeInspectionState != ColumnScopeInspectionState.Resolved;
                bool warningChanged = _scopeAccessWarningMessage.Length > 0;
                bool textChanged = _userCharacterColumns != formattedTotal;

                _scopeInspectionState = ColumnScopeInspectionState.Resolved;
                _scopeAccessWarningMessage = string.Empty;
                _userCharacterColumns = formattedTotal;

                NotifyAtomicScopeTransition(
                    stateChanged,
                    wasInspecting != IsScopeInspecting,
                    false,
                    wasAccessError != HasScopeAccessError,
                    false,
                    false,
                    false,
                    warningChanged,
                    textChanged,
                    previousSummary != RetainedColumnsSummary);
            }
            else
            {
                ResetScopeState();
            }
        }

        private void NotifyAtomicScopeTransition(
            bool stateChanged,
            bool inspectingChanged,
            bool resolvedChanged,
            bool accessErrorChanged,
            bool totalChanged,
            bool retainedChanged,
            bool collationChanged,
            bool warningChanged,
            bool textChanged,
            bool summaryChanged)
        {
            if (stateChanged)
            {
                OnPropertyChanged(nameof(ScopeInspectionState));
            }

            if (inspectingChanged)
            {
                OnPropertyChanged(nameof(IsScopeInspecting));
            }

            if (resolvedChanged)
            {
                OnPropertyChanged(nameof(HasResolvedColumnScope));
            }

            if (accessErrorChanged)
            {
                OnPropertyChanged(nameof(HasScopeAccessError));
            }

            if (totalChanged)
            {
                OnPropertyChanged(nameof(UserCharacterColumnCount));
            }

            if (retainedChanged)
            {
                OnPropertyChanged(nameof(RetainedColumnCount));
            }

            if (collationChanged)
            {
                OnPropertyChanged(nameof(EvaluatedTargetCollation));
            }

            if (warningChanged)
            {
                OnPropertyChanged(nameof(ScopeAccessWarningMessage));
            }

            if (textChanged)
            {
                OnPropertyChanged(nameof(UserCharacterColumns));
            }

            if (summaryChanged)
            {
                OnPropertyChanged(nameof(RetainedColumnsSummary));
            }
        }
    }
}
