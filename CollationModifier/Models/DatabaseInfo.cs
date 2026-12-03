using CollationModifier.ViewModels;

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
        private string _userCharacterColumns = "Not checked";
        private int _retainedColumnCount;
        private string _retainedColumns = "Not checked";
        private bool _isScopeInspected;
        private bool _isRetainedScopeOutdated;
        private string _scopeStatusMessage = "Not checked — click Inspect Columns to query";
        private string _scopeErrorMessage = string.Empty;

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
                SetProperty(ref _userCharacterColumnCount, normalized);
                UserCharacterColumns = normalized.ToString();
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
                SetProperty(ref _retainedColumnCount, normalized);
                RetainedColumns = normalized.ToString();
            }
        }

        public string RetainedColumns
        {
            get => _retainedColumns;
            set => SetProperty(ref _retainedColumns, value);
        }

        public bool IsScopeInspected
        {
            get => _isScopeInspected;
            private set => SetProperty(ref _isScopeInspected, value);
        }

        public bool IsRetainedScopeOutdated
        {
            get => _isRetainedScopeOutdated;
            private set => SetProperty(ref _isRetainedScopeOutdated, value);
        }

        public string ScopeStatusMessage
        {
            get => _scopeStatusMessage;
            set => SetProperty(ref _scopeStatusMessage, value);
        }

        public string ScopeErrorMessage
        {
            get => _scopeErrorMessage;
            set
            {
                bool hadError = HasScopeError;
                if (SetProperty(ref _scopeErrorMessage, value ?? string.Empty))
                {
                    if (hadError != HasScopeError)
                    {
                        OnPropertyChanged(nameof(HasScopeError));
                    }
                }
            }
        }

        public bool HasScopeError => !string.IsNullOrEmpty(_scopeErrorMessage);

        public void BeginScopeInspection()
        {
            ScopeErrorMessage = string.Empty;
            ScopeStatusMessage = "Checking column scope...";
        }

        public void CancelScopeInspectionProgress()
        {
            if (_scopeStatusMessage == "Checking column scope...")
            {
                ScopeStatusMessage = _isRetainedScopeOutdated
                    ? "Outdated — target collation changed"
                    : (_isScopeInspected ? "Checked on demand" : "Not checked — click Inspect Columns to query");
            }
        }

        public void ApplyScopeInspectionResult(int userCharacterColumnCount, int retainedColumnCount)
        {
            ScopeErrorMessage = string.Empty;
            UserCharacterColumnCount = userCharacterColumnCount;
            RetainedColumnCount = retainedColumnCount;
            IsScopeInspected = true;
            IsRetainedScopeOutdated = false;
            ScopeStatusMessage = "Checked on demand";
        }

        public void MarkRetainedScopeOutdated()
        {
            if (!_isScopeInspected)
            {
                return;
            }

            ScopeErrorMessage = string.Empty;
            IsRetainedScopeOutdated = true;
            RetainedColumns = "Outdated";
            ScopeStatusMessage = "Outdated — target collation changed";
        }

        public void ResetFailedScopeState(string errorMessage)
        {
            string normalizedError = errorMessage ?? string.Empty;
            bool countChanged = _userCharacterColumnCount != 0;
            bool retainedCountChanged = _retainedColumnCount != 0;
            bool columnsChanged = _userCharacterColumns != "Check failed";
            bool retainedChanged = _retainedColumns != "Check failed";
            bool inspectedChanged = _isScopeInspected;
            bool outdatedChanged = _isRetainedScopeOutdated;
            bool statusChanged = _scopeStatusMessage != string.Empty;
            bool errorChanged = _scopeErrorMessage != normalizedError;
            bool hadError = HasScopeError;

            _scopeErrorMessage = normalizedError;
            _scopeStatusMessage = string.Empty;
            _isScopeInspected = false;
            _isRetainedScopeOutdated = false;
            _userCharacterColumnCount = 0;
            _retainedColumnCount = 0;
            _userCharacterColumns = "Check failed";
            _retainedColumns = "Check failed";

            if (errorChanged)
            {
                OnPropertyChanged(nameof(ScopeErrorMessage));
            }
            if (hadError != HasScopeError)
            {
                OnPropertyChanged(nameof(HasScopeError));
            }
            if (statusChanged)
            {
                OnPropertyChanged(nameof(ScopeStatusMessage));
            }
            if (columnsChanged)
            {
                OnPropertyChanged(nameof(UserCharacterColumns));
            }
            if (retainedChanged)
            {
                OnPropertyChanged(nameof(RetainedColumns));
            }
            if (countChanged)
            {
                OnPropertyChanged(nameof(UserCharacterColumnCount));
            }
            if (retainedCountChanged)
            {
                OnPropertyChanged(nameof(RetainedColumnCount));
            }
            if (inspectedChanged)
            {
                OnPropertyChanged(nameof(IsScopeInspected));
            }
            if (outdatedChanged)
            {
                OnPropertyChanged(nameof(IsRetainedScopeOutdated));
            }
        }
    }
}
