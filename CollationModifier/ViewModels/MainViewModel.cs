using CollationModifier.Collections;
using CollationModifier.Exceptions;
using CollationModifier.Models;
using CollationModifier.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace CollationModifier.ViewModels
{
    public class MainViewModel : ViewModelBase, IDisposable
    {
        private static readonly ConcurrentDictionary<Task, byte> ActiveOperationsRegistry = new ConcurrentDictionary<Task, byte>();
        private static readonly ConcurrentDictionary<int, WeakReference<MainViewModel>> ActiveInstances = new ConcurrentDictionary<int, WeakReference<MainViewModel>>();
        private static int s_nextInstanceId;

        private readonly int _instanceId;
        private readonly IDatabaseService _databaseService;
        private readonly LoggerService _logger;
        private readonly bool _ownsLogger;
        private readonly AsyncRelayCommand _connectCommand;
        private readonly AsyncRelayCommand _refreshDatabasesCommand;
        private readonly AsyncRelayCommand _runPreflightCheckCommand;
        private readonly AsyncRelayCommand _processCommand;
        private readonly RelayCommand _cancelCommand;
        private readonly RelayCommand _openLogCommand;
        private readonly RelayCommand _showErrorDetailsCommand;
        private readonly RelayCommand _keepRunningCommand;
        private readonly AsyncRelayCommand _cancelAndExitSafelyCommand;
        private readonly List<CollationInfo> _collationCatalog = new();
        private readonly HashSet<string> _supportedCollationLookup = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _collationDescriptionsByName = new(StringComparer.OrdinalIgnoreCase);

        private SynchronizationContext? _uiSyncContext;
        private volatile bool _isWindowOpen = true;
        private readonly CancellationTokenSource _windowClosedCts = new();
        private CancellationTokenSource? _cts;
        private CancellationTokenSource? _selectionScopeCts;
        private DatabaseInfo? _subscribedDatabase;
        private bool _selectedDatabaseEvaluated;
        private bool _targetCollationEvaluated;
        private bool _suppressDisconnectFieldEvaluation;
        private int _operationGate;
        private int _deferredCloseGate;
        private Task? _activeOperationTask;
        private Task? _deferredCloseTask;
        private TaskCompletionSource<bool>? _activeOperationTcs;
        private TaskCompletionSource<bool>? _busyClearedTcs;
        private bool _allowImmediateClose;
        private volatile bool _disposeLoggerAfterOperation;
        private volatile bool _lastOperationRecoveryFailed;

        public MainViewModel() : this(null, null) { }

        public MainViewModel(IDatabaseService? databaseService = null, LoggerService? logger = null)
        {
            _instanceId = Interlocked.Increment(ref s_nextInstanceId);
            _uiSyncContext = SynchronizationContext.Current;
            ActiveInstances[_instanceId] = new WeakReference<MainViewModel>(this);

            _ownsLogger = logger == null;
            _logger = logger ?? new LoggerService();
            _databaseService = databaseService ?? CreateDefaultDatabaseService(_logger);

            AuthenticationTypes = new ObservableCollection<string>
            {
                "Windows Authentication",
                "SQL Server Authentication"
            };
            SelectedAuthenticationType = AuthenticationTypes[0];

            _connectCommand = new AsyncRelayCommand(ConnectAsync, CanConnect);
            _refreshDatabasesCommand = new AsyncRelayCommand(RefreshDatabasesAsync, () => IsConnected && !IsBusy);
            _runPreflightCheckCommand = new AsyncRelayCommand(RunPreflightCheckAsync, CanRunPreflightCheck);
            _processCommand = new AsyncRelayCommand(ProcessCollationChangeAsync, CanProcessCollationChange);
            _cancelCommand = new RelayCommand(_ => Cancel(), _ => IsBusy && !IsCancelling && !IsPendingSafeExit);
            _openLogCommand = new RelayCommand(_ => OpenLogFile());
            _showErrorDetailsCommand = new RelayCommand(_ => ShowErrorDetails(), _ => HasDetailedError);
            _keepRunningCommand = new RelayCommand(_ => KeepRunning(), _ => CanInteractWithCloseBanner);
            _cancelAndExitSafelyCommand = new AsyncRelayCommand(CancelAndExitSafelyAsync, () => CanInteractWithCloseBanner);

            ConnectCommand = _connectCommand;
            RefreshDatabasesCommand = _refreshDatabasesCommand;
            RunPreflightCheckCommand = _runPreflightCheckCommand;
            ProcessCommand = _processCommand;
            CancelCommand = _cancelCommand;
            OpenLogCommand = _openLogCommand;
            ShowErrorDetailsCommand = _showErrorDetailsCommand;
            KeepRunningCommand = _keepRunningCommand;
            CancelAndExitSafelyCommand = _cancelAndExitSafelyCommand;

            Databases = new ObservableRangeCollection<DatabaseInfo>();
            Databases.CollectionChanged += (s, e) =>
            {
                OnPropertyChanged(nameof(HasDatabases));
                OnPropertyChanged(nameof(MetadataEmptyStateText));
            };
            SupportedCollations = new ObservableRangeCollection<string>();
            FilteredCollations = new ObservableRangeCollection<CollationInfo>();
            SupportedCollations.CollectionChanged += (s, e) => RebuildCollationCatalogFromSupportedCollations();
        }

        private static IDatabaseService CreateDefaultDatabaseService(LoggerService logger)
        {
            return new DatabaseService(logger);
        }

        public static bool HasAnyActiveOperations => ActiveOperationsRegistry.Keys.Any(t => !t.IsCompleted);

        public static void CancelAllActiveOperations(bool prepareForShutdown = false)
        {
            foreach (var kvp in ActiveInstances)
            {
                if (kvp.Value.TryGetTarget(out var viewModel))
                {
                    if (prepareForShutdown)
                    {
                        viewModel.MarkWindowClosed();
                    }

                    viewModel.CancelSelectionScopeInspection();
                    viewModel.CancelForShutdown();
                }
                else
                {
                    ActiveInstances.TryRemove(kvp.Key, out _);
                }
            }
        }

        public static async Task<bool> CancelAndWaitForAllActiveOperationsAsync(TimeSpan timeout)
        {
            CancelAllActiveOperations(prepareForShutdown: true);

            var stopwatch = Stopwatch.StartNew();
            while (true)
            {
                var tasks = ActiveOperationsRegistry.Keys.Where(t => !t.IsCompleted).ToArray();
                if (tasks.Length == 0)
                {
                    return true;
                }

                TimeSpan remaining = timeout - stopwatch.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    return false;
                }

                var allTasks = Task.WhenAll(tasks);
                using var delayCts = new CancellationTokenSource();
                var timeoutTask = Task.Delay(remaining, delayCts.Token);
                var completedTask = await Task.WhenAny(allTasks, timeoutTask).ConfigureAwait(false);
                if (!ReferenceEquals(completedTask, allTasks))
                {
                    return ActiveOperationsRegistry.Keys.All(t => t.IsCompleted);
                }

                delayCts.Cancel();
                try
                {
                    await allTasks.ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        public static bool WaitForAllActiveOperations(TimeSpan timeout)
        {
            var tasks = ActiveOperationsRegistry.Keys.Where(t => !t.IsCompleted).ToArray();
            if (tasks.Length == 0)
            {
                return true;
            }

            try
            {
                return Task.WaitAll(tasks, timeout);
            }
            catch
            {
                return false;
            }
        }

        #region Properties

        private bool _isBusy;
        public bool IsBusy
        {
            get => Volatile.Read(ref _isBusy);
            set
            {
                if (Volatile.Read(ref _isBusy) != value)
                {
                    Volatile.Write(ref _isBusy, value);
                    OnPropertyChanged();
                    if (value)
                    {
                        _allowImmediateClose = false;
                        Volatile.Write(ref _busyClearedTcs, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
                    }
                    else
                    {
                        if (IsCloseConfirmationVisible && !IsPendingSafeExit)
                        {
                            IsCloseConfirmationVisible = false;
                        }

                        var busyTcs = Interlocked.Exchange(ref _busyClearedTcs, null);
                        busyTcs?.TrySetResult(true);
                    }

                    OnPropertyChanged(nameof(IsNotBusy));
                    OnPropertyChanged(nameof(IsConnecting));
                    OnPropertyChanged(nameof(CanEditConnectionParameters));
                    OnPropertyChanged(nameof(CanEditSqlCredentials));
                    InvalidateRequerySuggested();
                }
            }
        }
        public bool IsNotBusy => !IsBusy;
        public bool IsConnecting => IsBusy && !IsConnected;

        private bool _isCancelling;
        public bool IsCancelling
        {
            get => _isCancelling;
            set
            {
                if (SetProperty(ref _isCancelling, value))
                {
                    InvalidateRequerySuggested();
                }
            }
        }

        private bool _isCloseConfirmationVisible;
        public bool IsCloseConfirmationVisible
        {
            get => _isCloseConfirmationVisible;
            set
            {
                if (SetProperty(ref _isCloseConfirmationVisible, value))
                {
                    OnPropertyChanged(nameof(CanInteractWithCloseBanner));
                    OnPropertyChanged(nameof(CloseBannerTitle));
                    OnPropertyChanged(nameof(CloseBannerBadgeText));
                    OnPropertyChanged(nameof(CloseBannerMessage));
                    InvalidateRequerySuggested();
                }
            }
        }

        private bool _isPendingSafeExit;
        public bool IsPendingSafeExit
        {
            get => _isPendingSafeExit;
            private set
            {
                if (SetProperty(ref _isPendingSafeExit, value))
                {
                    OnPropertyChanged(nameof(CanInteractWithCloseBanner));
                    OnPropertyChanged(nameof(CloseBannerTitle));
                    OnPropertyChanged(nameof(CloseBannerBadgeText));
                    OnPropertyChanged(nameof(CloseBannerMessage));
                    InvalidateRequerySuggested();
                }
            }
        }

        public bool CanInteractWithCloseBanner => IsCloseConfirmationVisible && !IsPendingSafeExit;

        public string CloseBannerTitle => IsPendingSafeExit
            ? "Waiting for safe database rollback before exit"
            : "Active database operation in progress";

        public string CloseBannerBadgeText => IsPendingSafeExit
            ? "ROLLING BACK"
            : "CRITICAL STATE";

        public string CloseBannerMessage
        {
            get
            {
                if (IsPendingSafeExit)
                {
                    return "Cancelling active operation and waiting for database rollback and MULTI_USER recovery to finish before closing...";
                }

                if (SelectedDatabase != null && !string.IsNullOrWhiteSpace(SelectedDatabase.Name))
                {
                    return $"Closing now would interrupt the active operation on '{SelectedDatabase.Name}' and could strand the database in SINGLE_USER mode. Keep running, or cancel safely and wait for database rollback before exit.";
                }

                return "Closing now would interrupt an active server operation. Keep running, or cancel safely and wait for cleanup to finish before exit.";
            }
        }

        public event EventHandler? CloseBannerFocusRequested;
        public event EventHandler? RequestCloseWindow;

        public Task ActiveOperationTask => Volatile.Read(ref _activeOperationTask) ?? Task.CompletedTask;
        public bool HasActiveOperation => Volatile.Read(ref _operationGate) == 1 || !(Volatile.Read(ref _activeOperationTask)?.IsCompleted ?? true);
        public bool IsDeferredCloseInProgress => Volatile.Read(ref _deferredCloseGate) == 1;

        private volatile bool _isInDestructivePhase;
        public bool IsInDestructivePhase
        {
            get => _isInDestructivePhase;
            private set
            {
                if (_isInDestructivePhase == value)
                {
                    return;
                }

                _isInDestructivePhase = value;
                RunOnUiContext(() => OnPropertyChanged(nameof(IsInDestructivePhase)));
            }
        }
        private string _statusMessage = "Ready";
        public string StatusMessage
        {
            get => _statusMessage;
            set
            {
                if (SetProperty(ref _statusMessage, value))
                {
                    OnPropertyChanged(nameof(EffectiveStatusToolTip));
                }
            }
        }

        private string? _statusToolTip;
        public string? StatusToolTip
        {
            get => _statusToolTip;
            set
            {
                if (SetProperty(ref _statusToolTip, value))
                {
                    OnPropertyChanged(nameof(EffectiveStatusToolTip));
                }
            }
        }

        public string? EffectiveStatusToolTip => !string.IsNullOrEmpty(StatusToolTip) ? StatusToolTip : StatusMessage;

        private string? _detailedError;
        public string? DetailedError
        {
            get => _detailedError;
            set
            {
                if (SetProperty(ref _detailedError, value))
                {
                    OnPropertyChanged(nameof(HasDetailedError));
                    InvalidateRequerySuggested();
                }
            }
        }

        public bool HasDetailedError => !string.IsNullOrEmpty(DetailedError);

        public void SetStatus(string message, string? toolTip = null, string? detailedError = null)
        {
            StatusMessage = message;
            StatusToolTip = toolTip;
            DetailedError = detailedError;
        }

        private void ClearErrorDiagnosticsIfPresent()
        {
            if (HasDetailedError || !string.IsNullOrEmpty(StatusToolTip))
            {
                DetailedError = null;
                StatusToolTip = null;
            }
        }

        private int _progressPercent;
        public int ProgressPercent
        {
            get => _progressPercent;
            set => SetProperty(ref _progressPercent, value);
        }

        private bool _isIndeterminateProgress = true;
        public bool IsIndeterminateProgress
        {
            get => _isIndeterminateProgress;
            set => SetProperty(ref _isIndeterminateProgress, value);
        }

        // Authentication Properties
        private string _serverName = "localhost";
        public string ServerName
        {
            get => _serverName;
            set
            {
                if (SetProperty(ref _serverName, value))
                {
                    ClearErrorDiagnosticsIfPresent();
                    ValidateServerName();
                    InvalidateRequerySuggested();
                }
                else
                {
                    ValidateServerName();
                }
            }
        }

        public string ServerNameError => GetFirstError(nameof(ServerName));
        public bool HasServerNameError => !string.IsNullOrEmpty(ServerNameError);

        public ObservableCollection<string> AuthenticationTypes { get; }
        public ObservableRangeCollection<string> SupportedCollations { get; }
        public ObservableRangeCollection<CollationInfo> FilteredCollations { get; }

        private string _selectedAuthenticationType = string.Empty;
        public string SelectedAuthenticationType
        {
            get => _selectedAuthenticationType;
            set
            {
                string previous = _selectedAuthenticationType;
                if (SetProperty(ref _selectedAuthenticationType, value))
                {
                    ClearErrorDiagnosticsIfPresent();
                    if (value == "Windows Authentication")
                    {
                        Username = string.Empty;
                        ClearPassword();
                    }
                    OnPropertyChanged(nameof(IsSqlServerAuth));
                    OnPropertyChanged(nameof(CanEditSqlCredentials));
                    ValidateUsername();
                    InvalidateRequerySuggested();
                    if (!string.IsNullOrEmpty(previous) && previous != value)
                    {
                        if (value == "SQL Server Authentication")
                        {
                            StatusMessage = "SQL Server Authentication selected. Username and Password fields enabled.";
                        }
                        else if (value == "Windows Authentication")
                        {
                            StatusMessage = "Windows Authentication selected. Username and Password fields disabled.";
                        }
                    }
                }
            }
        }

        public bool IsSqlServerAuth => SelectedAuthenticationType == "SQL Server Authentication";

        private string _username = string.Empty;
        public string Username
        {
            get => _username;
            set
            {
                if (SetProperty(ref _username, value))
                {
                    ClearErrorDiagnosticsIfPresent();
                    ValidateUsername();
                    InvalidateRequerySuggested();
                }
                else
                {
                    ValidateUsername();
                }
            }
        }

        public string UsernameError => GetFirstError(nameof(Username));
        public bool HasUsernameError => !string.IsNullOrEmpty(UsernameError);

        private string _password = string.Empty;
        public string Password
        {
            get => _password;
            set
            {
                if (SetProperty(ref _password, value))
                {
                    ClearErrorDiagnosticsIfPresent();
                }
            }
        }

        private bool _trustServerCertificate;
        public bool TrustServerCertificate
        {
            get => _trustServerCertificate;
            set
            {
                if (SetProperty(ref _trustServerCertificate, value))
                {
                    ClearErrorDiagnosticsIfPresent();
                    InvalidateRequerySuggested();
                }
            }
        }

        private void ClearPassword()
        {
            if (!SetProperty(ref _password, string.Empty, nameof(Password)))
            {
                OnPropertyChanged(nameof(Password));
            }
            ClearErrorDiagnosticsIfPresent();
        }

        private bool _isConnected;
        public bool IsConnected
        {
            get => _isConnected;
            set
            {
                bool previous = _isConnected;
                if (SetProperty(ref _isConnected, value))
                {
                    if (!value)
                    {
                        _selectedDatabaseEvaluated = false;
                        _targetCollationEvaluated = false;
                    }
                    ClearPreflightReport();
                    OnPropertyChanged(nameof(ConnectButtonText));
                    OnPropertyChanged(nameof(CanEditConnectionParameters));
                    OnPropertyChanged(nameof(CanEditSqlCredentials));
                    OnPropertyChanged(nameof(IsConnecting));
                    OnPropertyChanged(nameof(ShowTargetCollationValidConfirmation));
                    InvalidateRequerySuggested();
                    if (previous != value)
                    {
                        if (value)
                        {
                            StatusMessage = "Connected to server. Database operations panel unlocked.";
                        }
                        else
                        {
                            StatusMessage = "Disconnected from server. Database operations panel locked.";
                        }
                    }
                }
            }
        }

        public string ConnectButtonText => IsConnected ? "Disconnect" : "Connect";

        public bool CanEditConnectionParameters => !IsBusy && !IsConnected;

        public bool CanEditSqlCredentials => CanEditConnectionParameters && IsSqlServerAuth;

        // Dashboard Properties
        public ObservableRangeCollection<DatabaseInfo> Databases { get; }

        private DatabaseInfo? _selectedDatabase;
        public DatabaseInfo? SelectedDatabase
        {
            get => _selectedDatabase;
            set
            {
                if (!_suppressDisconnectFieldEvaluation)
                {
                    _selectedDatabaseEvaluated = true;
                }

                if (SetProperty(ref _selectedDatabase, value))
                {
                    UpdateSelectedDatabaseSubscription(value);
                    CancelSelectionScopeInspection();
                    ClearErrorDiagnosticsIfPresent();
                    ClearPreflightReport();
                    OnPropertyChanged(nameof(HasSelectedDatabase));
                    OnPropertyChanged(nameof(MetadataEmptyStateText));
                    OnPropertyChanged(nameof(CloseBannerMessage));
                    ValidateSelectedDatabase();
                    ValidateTargetCollation();
                    NotifyTargetCollationStateChanged();
                    InvalidateRequerySuggested();

                    if (value != null)
                    {
                        var scopeCts = new CancellationTokenSource();
                        _selectionScopeCts = scopeCts;
                        _ = RunSelectionScopeInspectionAsync(scopeCts);
                    }
                }
                else
                {
                    ValidateSelectedDatabase();
                    ValidateTargetCollation();
                }
            }
        }

        public string SelectedDatabaseError => GetFirstError(nameof(SelectedDatabase));
        public bool HasSelectedDatabaseError => !string.IsNullOrEmpty(SelectedDatabaseError);

        private void UpdateSelectedDatabaseSubscription(DatabaseInfo? database)
        {
            if (_subscribedDatabase != null)
            {
                _subscribedDatabase.PropertyChanged -= SelectedDatabase_PropertyChanged;
                _subscribedDatabase = null;
            }

            if (database != null)
            {
                _subscribedDatabase = database;
                _subscribedDatabase.PropertyChanged += SelectedDatabase_PropertyChanged;
            }
        }

        private void SelectedDatabase_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) ||
                e.PropertyName == nameof(DatabaseInfo.Collation) ||
                e.PropertyName == nameof(DatabaseInfo.Name))
            {
                RunOnUiContext(() =>
                {
                    if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(DatabaseInfo.Collation))
                    {
                        ValidateTargetCollation();
                        NotifyTargetCollationStateChanged();
                    }

                    if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(DatabaseInfo.Name))
                    {
                        OnPropertyChanged(nameof(CloseBannerMessage));
                    }

                    InvalidateRequerySuggested();
                });
            }
        }

        private async Task RunSelectionScopeInspectionAsync(CancellationTokenSource scopeCts)
        {
            try
            {
                await InspectSelectedDatabaseScopeAsync(scopeCts.Token).ConfigureAwait(false);
            }
            finally
            {
                if (Interlocked.CompareExchange(ref _selectionScopeCts, null, scopeCts) == scopeCts)
                {
                    try
                    {
                        scopeCts.Dispose();
                    }
                    catch
                    {
                    }
                }
            }
        }

        private void CancelSelectionScopeInspection()
        {
            var cts = Interlocked.Exchange(ref _selectionScopeCts, null);
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch
                {
                }

                try
                {
                    cts.Dispose();
                }
                catch
                {
                }
            }
        }

        public bool HasSelectedDatabase => SelectedDatabase != null;
        public bool HasDatabases => Databases != null && Databases.Count > 0;

        public string MetadataEmptyStateText
        {
            get
            {
                if (!HasDatabases)
                {
                    return "No candidate databases found on this server.";
                }
                if (!HasSelectedDatabase)
                {
                    return "Select a database to view its metadata.";
                }
                return string.Empty;
            }
        }

        private string _targetCollation = string.Empty;
        public string TargetCollation
        {
            get => _targetCollation;
            set
            {
                if (!_suppressDisconnectFieldEvaluation)
                {
                    _targetCollationEvaluated = true;
                }

                if (SetProperty(ref _targetCollation, value))
                {
                    ClearErrorDiagnosticsIfPresent();
                    ClearPreflightReport();
                    UpdateFilteredCollations();
                    ValidateTargetCollation();
                    NotifyTargetCollationStateChanged();
                    InvalidateRequerySuggested();
                }
                else
                {
                    ValidateTargetCollation();
                }
            }
        }

        public string TargetCollationError => GetFirstError(nameof(TargetCollation));
        public bool HasTargetCollationError => !string.IsNullOrEmpty(TargetCollationError);

        public bool HasSupportedCollations => SupportedCollations.Count > 0;

        public int FilteredCollationCount => FilteredCollations.Count;

        public int TotalCollationCount => SupportedCollations.Count;

        public string CollationMatchCountText => SupportedCollations.Count == 0
            ? string.Empty
            : $"Showing {FilteredCollations.Count:N0} of {SupportedCollations.Count:N0} collations";

        public string TargetCollationValidationMessage
        {
            get
            {
                if (string.IsNullOrWhiteSpace(TargetCollation))
                {
                    return string.Empty;
                }

                string trimmed = TargetCollation.Trim();

                if (!DatabaseService.IsValidCollationName(trimmed))
                {
                    if (SupportedCollations.Count > 0 && FilteredCollations.Count > 0)
                    {
                        string noun = FilteredCollations.Count == 1 ? "collation" : "collations";
                        return $"Invalid collation identifier syntax ('{trimmed}'). Select one of the {FilteredCollations.Count:N0} matching {noun} from the dropdown, or enter letters, numbers, and underscores only.";
                    }

                    return $"Invalid collation format ('{trimmed}'). Collation names may contain only letters, numbers, and underscores.";
                }

                if (SelectedDatabase != null &&
                    !string.IsNullOrWhiteSpace(SelectedDatabase.Collation) &&
                    string.Equals(trimmed, SelectedDatabase.Collation.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return $"Target collation '{trimmed}' matches the current database collation ({SelectedDatabase.Collation.Trim()}). Select a different collation to proceed.";
                }

                if (SupportedCollations.Count > 0 && !_supportedCollationLookup.Contains(trimmed))
                {
                    if (FilteredCollations.Count > 0)
                    {
                        string noun = FilteredCollations.Count == 1 ? "collation" : "collations";
                        return $"'{trimmed}' is incomplete or not an exact collation name ({FilteredCollations.Count:N0} matching {noun}). Select a supported collation from the dropdown list.";
                    }

                    return $"'{trimmed}' is not recognized in the server's supported collation catalog ({SupportedCollations.Count:N0} collations). Check spelling or search by keyword (e.g., UTF8, CI_AS, case-insensitive).";
                }

                return string.Empty;
            }
        }

        public bool HasTargetCollationValidationError => !string.IsNullOrEmpty(TargetCollationValidationMessage);

        public bool IsTargetCollationValid
        {
            get
            {
                if (string.IsNullOrWhiteSpace(TargetCollation))
                {
                    return false;
                }

                string trimmed = TargetCollation.Trim();
                if (!DatabaseService.IsValidCollationName(trimmed))
                {
                    return false;
                }

                if (SelectedDatabase != null &&
                    !string.IsNullOrWhiteSpace(SelectedDatabase.Collation) &&
                    string.Equals(trimmed, SelectedDatabase.Collation.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (SupportedCollations.Count > 0 && !_supportedCollationLookup.Contains(trimmed))
                {
                    return false;
                }

                return true;
            }
        }

        public bool ShowTargetCollationValidConfirmation => IsConnected && IsTargetCollationValid;

        public string TargetCollationValidMessage
        {
            get
            {
                if (!IsTargetCollationValid)
                {
                    return string.Empty;
                }

                if (SelectedDatabase != null &&
                    !string.IsNullOrWhiteSpace(SelectedDatabase.Collation) &&
                    !string.Equals(SelectedDatabase.Collation.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase))
                {
                    return $"Valid target collation selected (differs from {SelectedDatabase.Collation.Trim()}).";
                }

                if (SupportedCollations.Count > 0)
                {
                    return "Valid target collation selected.";
                }

                return "Valid collation identifier format.";
            }
        }

        public void LoadCollationCatalog(IEnumerable<CollationInfo> catalog)
        {
            if (catalog == null)
            {
                throw new ArgumentNullException(nameof(catalog));
            }

            _collationDescriptionsByName.Clear();
            var names = new List<string>();
            foreach (var entry in catalog)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Name))
                {
                    continue;
                }

                string trimmedName = entry.Name.Trim();
                _collationDescriptionsByName[trimmedName] = entry.Description ?? string.Empty;
                names.Add(entry.Name);
            }

            SupportedCollations.ReplaceRange(names);
        }

        private void RebuildCollationCatalogFromSupportedCollations()
        {
            _collationCatalog.Clear();
            _supportedCollationLookup.Clear();

            for (int i = 0; i < SupportedCollations.Count; i++)
            {
                string collationName = SupportedCollations[i];
                if (string.IsNullOrWhiteSpace(collationName))
                {
                    continue;
                }

                string trimmedName = collationName.Trim();
                _supportedCollationLookup.Add(trimmedName);
                _collationDescriptionsByName.TryGetValue(trimmedName, out string? description);
                _collationCatalog.Add(new CollationInfo
                {
                    Name = collationName,
                    Description = description ?? string.Empty
                });
            }

            UpdateFilteredCollations();
            NotifyTargetCollationStateChanged();
            InvalidateRequerySuggested();
        }

        private void UpdateFilteredCollations()
        {
            if (_collationCatalog.Count == 0)
            {
                if (FilteredCollations.Count > 0)
                {
                    FilteredCollations.Clear();
                }
                return;
            }

            string query = _targetCollation?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(query))
            {
                if (!SequenceReferencesEqual(FilteredCollations, _collationCatalog))
                {
                    FilteredCollations.ReplaceRange(_collationCatalog);
                }
                return;
            }

            string[] tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var matches = new List<CollationInfo>(_collationCatalog.Count);

            for (int i = 0; i < _collationCatalog.Count; i++)
            {
                var candidate = _collationCatalog[i];
                if (MatchesAllTokens(candidate, tokens))
                {
                    matches.Add(candidate);
                }
            }

            if (!SequenceReferencesEqual(FilteredCollations, matches))
            {
                FilteredCollations.ReplaceRange(matches);
            }
        }

        private static bool MatchesAllTokens(CollationInfo candidate, string[] tokens)
        {
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i];
                bool inName = candidate.Name.Contains(token, StringComparison.OrdinalIgnoreCase);
                bool inDescription = !inName &&
                    !string.IsNullOrEmpty(candidate.Description) &&
                    candidate.Description.Contains(token, StringComparison.OrdinalIgnoreCase);
                if (!inName && !inDescription)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool SequenceReferencesEqual(IList<CollationInfo> current, IList<CollationInfo> next)
        {
            if (current.Count != next.Count)
            {
                return false;
            }

            for (int i = 0; i < current.Count; i++)
            {
                if (!ReferenceEquals(current[i], next[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private void NotifyTargetCollationStateChanged()
        {
            OnPropertyChanged(nameof(HasSupportedCollations));
            OnPropertyChanged(nameof(FilteredCollationCount));
            OnPropertyChanged(nameof(TotalCollationCount));
            OnPropertyChanged(nameof(CollationMatchCountText));
            OnPropertyChanged(nameof(TargetCollationValidationMessage));
            OnPropertyChanged(nameof(HasTargetCollationValidationError));
            OnPropertyChanged(nameof(IsTargetCollationValid));
            OnPropertyChanged(nameof(ShowTargetCollationValidConfirmation));
            OnPropertyChanged(nameof(TargetCollationValidMessage));
        }

        private bool _hasCustomBackupDirectory;
        private string _backupDirectory = string.Empty;
        public string BackupDirectory
        {
            get => _backupDirectory;
            set
            {
                if (SetProperty(ref _backupDirectory, value))
                {
                    ClearErrorDiagnosticsIfPresent();
                    ClearPreflightReport();
                    InvalidateRequerySuggested();
                }
                _hasCustomBackupDirectory = !string.IsNullOrWhiteSpace(value);
            }
        }

        private PreflightReport? _currentPreflightReport;
        public PreflightReport? CurrentPreflightReport
        {
            get => _currentPreflightReport;
            set
            {
                if (SetProperty(ref _currentPreflightReport, value))
                {
                    OnPropertyChanged(nameof(HasPreflightReport));
                    OnPropertyChanged(nameof(PreflightStatusText));
                }
            }
        }

        public bool HasPreflightReport => CurrentPreflightReport != null;

        public string PreflightStatusText => CurrentPreflightReport == null
            ? string.Empty
            : CurrentPreflightReport.StatusBadgeText;

        private void ClearPreflightReport()
        {
            CurrentPreflightReport = null;
        }

        private void ValidateServerName()
        {
            string? error = string.IsNullOrWhiteSpace(ServerName)
                ? "Server Name is required."
                : null;

            if (SetError(nameof(ServerName), error))
            {
                OnPropertyChanged(nameof(ServerNameError));
                OnPropertyChanged(nameof(HasServerNameError));
            }
        }

        private void ValidateUsername()
        {
            string? error = (IsSqlServerAuth && string.IsNullOrWhiteSpace(Username))
                ? "Username is required for SQL Server Authentication."
                : null;

            if (SetError(nameof(Username), error))
            {
                OnPropertyChanged(nameof(UsernameError));
                OnPropertyChanged(nameof(HasUsernameError));
            }
        }

        private void ValidateSelectedDatabase()
        {
            string? error = ((IsConnected || _selectedDatabaseEvaluated) && SelectedDatabase == null)
                ? "Select Database is required. Choose a database to continue."
                : null;

            if (SetError(nameof(SelectedDatabase), error))
            {
                OnPropertyChanged(nameof(SelectedDatabaseError));
                OnPropertyChanged(nameof(HasSelectedDatabaseError));
            }
        }

        private void ValidateTargetCollation()
        {
            string? error = null;

            if (string.IsNullOrWhiteSpace(TargetCollation))
            {
                if (IsConnected || SelectedDatabase != null || _targetCollationEvaluated)
                {
                    error = "New Collation Name is required.";
                }
            }
            else if (SelectedDatabase != null &&
                     !string.IsNullOrWhiteSpace(SelectedDatabase.Collation) &&
                     string.Equals(TargetCollation.Trim(), SelectedDatabase.Collation.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                error = $"New Collation Name matches Database Default Collation ({SelectedDatabase.Collation.Trim()}). Choose a different collation.";
            }

            if (SetError(nameof(TargetCollation), error))
            {
                OnPropertyChanged(nameof(TargetCollationError));
                OnPropertyChanged(nameof(HasTargetCollationError));
            }
        }

        #endregion

        #region Helpers

        private void InvalidateRequerySuggested()
        {
            _connectCommand?.RaiseCanExecuteChanged();
            _refreshDatabasesCommand?.RaiseCanExecuteChanged();
            _runPreflightCheckCommand?.RaiseCanExecuteChanged();
            _processCommand?.RaiseCanExecuteChanged();
            _cancelCommand?.RaiseCanExecuteChanged();
            _openLogCommand?.RaiseCanExecuteChanged();
            _showErrorDetailsCommand?.RaiseCanExecuteChanged();
            _keepRunningCommand?.RaiseCanExecuteChanged();
            _cancelAndExitSafelyCommand?.RaiseCanExecuteChanged();
#if NETFRAMEWORK || WINDOWS
            try
            {
                CommandManager.InvalidateRequerySuggested();
            }
            catch
            {
                // Safe fallthrough when running in test environment outside WPF runtime
            }
#endif
        }

        private CancellationTokenSource ReplaceCancellationTokenSource()
        {
            var nextCts = new CancellationTokenSource();
            var previousCts = Interlocked.Exchange(ref _cts, nextCts);
            if (previousCts != null)
            {
                try
                {
                    previousCts.Dispose();
                }
                catch
                {
                }
            }
            return nextCts;
        }

        private void ReleaseCancellationTokenSource(CancellationTokenSource cts)
        {
            Interlocked.CompareExchange(ref _cts, null, cts);
            try
            {
                cts.Dispose();
            }
            catch
            {
            }
        }

        private void CaptureUiSyncContextIfNeeded()
        {
            if (Volatile.Read(ref _uiSyncContext) == null)
            {
                var current = SynchronizationContext.Current;
                if (current != null)
                {
                    Interlocked.CompareExchange(ref _uiSyncContext, current, null);
                }
            }
        }

        public void MarkWindowClosed()
        {
            _isWindowOpen = false;
            try
            {
                _windowClosedCts.Cancel();
            }
            catch
            {
            }

            var busyTcs = Interlocked.Exchange(ref _busyClearedTcs, null);
            busyTcs?.TrySetResult(true);
        }

        private void RunOnUiContext(Action action)
        {
            var syncContext = Volatile.Read(ref _uiSyncContext);
            if (!_isWindowOpen || syncContext == null || ReferenceEquals(SynchronizationContext.Current, syncContext))
            {
                action();
                return;
            }

            syncContext.Post(static state => ((Action)state!).Invoke(), action);
        }

        private async Task<T> InvokeOnUiContextAsync<T>(Func<T> func, CancellationToken cancellationToken)
        {
            var syncContext = Volatile.Read(ref _uiSyncContext);
            if (!_isWindowOpen || syncContext == null || ReferenceEquals(SynchronizationContext.Current, syncContext))
            {
                return func();
            }

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _windowClosedCts.Token);
            using var registration = linkedCts.Token.Register(
                static state =>
                {
                    var (completion, token) = ((TaskCompletionSource<T>, CancellationToken))state!;
                    completion.TrySetCanceled(token);
                },
                (tcs, linkedCts.Token));

            syncContext.Post(
                state =>
                {
                    var (callback, completion, token) = ((Func<T>, TaskCompletionSource<T>, CancellationToken))state!;
                    if (completion.Task.IsCompleted)
                    {
                        return;
                    }

                    if (!_isWindowOpen || token.IsCancellationRequested)
                    {
                        completion.TrySetCanceled(token);
                        return;
                    }

                    try
                    {
                        completion.TrySetResult(callback());
                    }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                    }
                },
                (func, tcs, cancellationToken));

            return await tcs.Task.ConfigureAwait(false);
        }

        private IProgress<T> CreateUiProgress<T>(Action<T> handler)
        {
            return new UiContextProgress<T>(this, handler);
        }

        private sealed class UiContextProgress<T> : IProgress<T>
        {
            private readonly MainViewModel _owner;
            private readonly Action<T> _handler;

            public UiContextProgress(MainViewModel owner, Action<T> handler)
            {
                _owner = owner;
                _handler = handler;
            }

            public void Report(T value)
            {
                _owner.RunOnUiContext(() => _handler(value));
            }
        }

        private Task TrackActiveOperationAsync(Func<Task> operation)
        {
            CaptureUiSyncContextIfNeeded();

            if (IsBusy || Interlocked.CompareExchange(ref _operationGate, 1, 0) != 0)
            {
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _activeOperationTcs, tcs);
            ActiveOperationsRegistry.TryAdd(tcs.Task, 0);
            _lastOperationRecoveryFailed = false;

            Task task;
            try
            {
                task = RunTrackedOperationAsync(operation, tcs);
                if (!task.IsCompleted && ReferenceEquals(Volatile.Read(ref _activeOperationTcs), tcs))
                {
                    Volatile.Write(ref _activeOperationTask, task);
                }
            }
            catch
            {
                ActiveOperationsRegistry.TryRemove(tcs.Task, out _);
                Volatile.Write(ref _activeOperationTask, null);
                Interlocked.CompareExchange(ref _activeOperationTcs, null, tcs);
                Interlocked.Exchange(ref _operationGate, 0);
                tcs.TrySetResult(true);
                throw;
            }

            return task;
        }

        private async Task RunTrackedOperationAsync(Func<Task> operation, TaskCompletionSource<bool> tcs)
        {
            try
            {
                await operation().ConfigureAwait(false);
            }
            finally
            {
                var currentTask = Interlocked.Exchange(ref _activeOperationTask, null);
                if (currentTask != null)
                {
                    ActiveOperationsRegistry.TryRemove(currentTask, out _);
                }

                ActiveOperationsRegistry.TryRemove(tcs.Task, out _);
                Interlocked.CompareExchange(ref _activeOperationTcs, null, tcs);
                Interlocked.Exchange(ref _operationGate, 0);
                tcs.TrySetResult(true);

                if (_disposeLoggerAfterOperation && _ownsLogger)
                {
                    _disposeLoggerAfterOperation = false;
                    _logger?.Dispose();
                }
            }
        }

        public async Task WaitForActiveOperationAsync()
        {
            var opTcs = Volatile.Read(ref _activeOperationTcs);
            if (opTcs != null)
            {
                await opTcs.Task.ConfigureAwait(false);
            }

            var opTask = Volatile.Read(ref _activeOperationTask);
            if (opTask != null && !opTask.IsCompleted)
            {
                await opTask.ConfigureAwait(false);
            }

            while (IsBusy && _isWindowOpen)
            {
                var busyTcs = Volatile.Read(ref _busyClearedTcs);
                if (busyTcs == null)
                {
                    break;
                }
                await busyTcs.Task.ConfigureAwait(false);
            }
        }

        #endregion

        #region Commands & Close Guard

        public ICommand ConnectCommand { get; }
        public ICommand RefreshDatabasesCommand { get; }
        public ICommand RunPreflightCheckCommand { get; }
        public ICommand ProcessCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand OpenLogCommand { get; }
        public ICommand ShowErrorDetailsCommand { get; }
        public ICommand KeepRunningCommand { get; }
        public ICommand CancelAndExitSafelyCommand { get; }

        public bool ConsumeImmediateCloseAllowance()
        {
            if (_allowImmediateClose && !IsBusy && !HasActiveOperation)
            {
                _allowImmediateClose = false;
                return true;
            }

            return false;
        }

        public async Task CompleteDeferredCloseAsync()
        {
            if (!IsBusy && !HasActiveOperation)
            {
                if (_isWindowOpen && RequestCloseWindow != null)
                {
                    RunOnUiContext(() =>
                    {
                        if (!_isWindowOpen)
                        {
                            return;
                        }

                        _allowImmediateClose = true;
                        RequestCloseWindow?.Invoke(this, EventArgs.Empty);
                    });
                }
                return;
            }

            if (Interlocked.CompareExchange(ref _deferredCloseGate, 1, 0) != 0)
            {
                var existingDeferredTask = Volatile.Read(ref _deferredCloseTask);
                if (existingDeferredTask != null)
                {
                    await existingDeferredTask.ConfigureAwait(false);
                }
                return;
            }

            var deferredTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _deferredCloseTask, deferredTcs.Task);
            try
            {
                await WaitForActiveOperationAsync().ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _deferredCloseTask, null);
                Interlocked.Exchange(ref _deferredCloseGate, 0);
                deferredTcs.TrySetResult(true);
            }

            if (_isWindowOpen && RequestCloseWindow != null)
            {
                try
                {
                    await InvokeOnUiContextAsync(() =>
                    {
                        if (_isWindowOpen)
                        {
                            _allowImmediateClose = true;
                            RequestCloseWindow?.Invoke(this, EventArgs.Empty);
                        }
                        return true;
                    }, CancellationToken.None).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        public bool TryRequestClose()
        {
            if (ConsumeImmediateCloseAllowance())
            {
                return true;
            }

            if (IsBusy || HasActiveOperation || IsDeferredCloseInProgress)
            {
                IsCloseConfirmationVisible = true;
                if (!IsPendingSafeExit)
                {
                    _logger.LogWarning("Window close intercepted while an active database operation is running.");
                    CloseBannerFocusRequested?.Invoke(this, EventArgs.Empty);
                }
                return false;
            }

            IsCloseConfirmationVisible = false;
            return true;
        }

        public void KeepRunning()
        {
            if (!IsCloseConfirmationVisible || IsPendingSafeExit)
            {
                return;
            }

            IsCloseConfirmationVisible = false;
            _logger.LogInfo("Close confirmation dismissed by user; keeping active operation running.");
        }

        public async Task CancelAndExitSafelyAsync()
        {
            if (IsPendingSafeExit)
            {
                return;
            }

            if (!IsBusy && !HasActiveOperation)
            {
                RunOnUiContext(() =>
                {
                    IsCloseConfirmationVisible = false;
                    _allowImmediateClose = true;
                    RequestCloseWindow?.Invoke(this, EventArgs.Empty);
                });
                return;
            }

            RunOnUiContext(() =>
            {
                IsCloseConfirmationVisible = true;
                IsPendingSafeExit = true;
            });
            _logger.LogInfo("Safe exit requested during active operation; cancelling and awaiting database recovery.");

            Cancel();

            await WaitForActiveOperationAsync().ConfigureAwait(false);

            try
            {
                await InvokeOnUiContextAsync(() =>
                {
                    IsPendingSafeExit = false;
                    IsCloseConfirmationVisible = false;

                    if (_lastOperationRecoveryFailed && HasDetailedError)
                    {
                        _allowImmediateClose = false;
                        _logger.LogWarning("Window close aborted because database recovery reported an error during pending exit.");
                        ShowErrorDetails();
                        return false;
                    }

                    _allowImmediateClose = true;
                    RequestCloseWindow?.Invoke(this, EventArgs.Empty);
                    return true;
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private bool CanConnect()
        {
            if (IsBusy)
            {
                return false;
            }

            if (IsConnected)
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(ServerName))
            {
                return false;
            }

            if (IsSqlServerAuth && string.IsNullOrWhiteSpace(Username))
            {
                return false;
            }

            return true;
        }

        public void Cancel()
        {
            var cts = Volatile.Read(ref _cts);
            if (!IsCancelling && cts != null && !cts.IsCancellationRequested)
            {
                try
                {
                    RunOnUiContext(() =>
                    {
                        IsCancelling = true;
                        IsIndeterminateProgress = true;
                        StatusMessage = "Cancelling operation...";
                    });
                    _logger.LogInfo("Cancellation requested by user.");
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Ignored if already disposed concurrently
                    if (!IsBusy)
                    {
                        RunOnUiContext(() => IsCancelling = false);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError("Error requesting cancellation.", ex);
                }
            }
        }

        private void CancelForShutdown()
        {
            var cts = Volatile.Read(ref _cts);
            if (cts != null && !cts.IsCancellationRequested)
            {
                try
                {
                    _logger.LogInfo("Cancelling active operation for application shutdown.");
                    cts.Cancel();
                }
                catch
                {
                }
            }
        }

        public Action<string>? ShowErrorDetailsHandler { get; set; }

        public void ShowErrorDetails()
        {
            if (!HasDetailedError || string.IsNullOrEmpty(DetailedError)) return;

            if (ShowErrorDetailsHandler != null)
            {
                ShowErrorDetailsHandler(DetailedError);
            }
            else
            {
                DefaultShowErrorDetails(DetailedError);
            }
        }

        private void DefaultShowErrorDetails(string errorDetails)
        {
#if NETFRAMEWORK || WINDOWS
            errorDetails = GlobalExceptionHandler.SanitizeExceptionMessage(errorDetails);
            try
            {
                var previouslyFocused = System.Windows.Input.Keyboard.FocusedElement;
                var window = new ErrorDetailsWindow(errorDetails);
                var owner = App.ResolveLoadedOwnerWindow(window);
                if (owner != null)
                {
                    window.Owner = owner;
                }
                else
                {
                    window.WindowStartupLocation = System.Windows.WindowStartupLocation.CenterScreen;
                }
                window.ShowDialog();

                if (previouslyFocused != null)
                {
                    System.Windows.Input.Keyboard.Focus(previouslyFocused);
                }
                else if (owner != null)
                {
                    System.Windows.Input.Keyboard.Focus(owner);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to display error details window.", ex);
                var fallbackOwner = App.ResolveLoadedOwnerWindow();
                if (fallbackOwner != null)
                {
                    System.Windows.MessageBox.Show(fallbackOwner, errorDetails, "Error Details", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                }
                else
                {
                    System.Windows.MessageBox.Show(errorDetails, "Error Details", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                }
            }
#endif
        }

        public void OpenLogFile()
        {
            try
            {
                string logPath = _logger.LogFilePath;
                if (File.Exists(logPath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = logPath,
                        UseShellExecute = true
                    });
                }
                else
                {
                    string? directory = Path.GetDirectoryName(logPath);
                    if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = directory,
                            UseShellExecute = true
                        });
                    }
                    else
                    {
                        StatusMessage = "Log file does not exist yet.";
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to open log file.", ex);
                StatusMessage = $"Unable to open log file: {ex.Message}";
            }
        }

        public void Disconnect()
        {
            if (IsBusy)
            {
                return;
            }

            CancelSelectionScopeInspection();

            if (IsConnected)
            {
                _suppressDisconnectFieldEvaluation = true;
                try
                {
                    IsConnected = false;
                    ClearPassword();
                    TargetCollation = string.Empty;
                    Databases.Clear();
                    _collationDescriptionsByName.Clear();
                    SupportedCollations.Clear();
                    SelectedDatabase = null;
                    _selectedDatabaseEvaluated = false;
                    _targetCollationEvaluated = false;
                    ValidateSelectedDatabase();
                    ValidateTargetCollation();
                }
                finally
                {
                    _suppressDisconnectFieldEvaluation = false;
                }
                SetStatus("Disconnected from server. Database operations panel locked.");
                _logger.LogInfo("Disconnected from server.");
            }
        }

        public Task ConnectAsync()
        {
            if (IsBusy)
            {
                return Task.CompletedTask;
            }

            if (IsConnected)
            {
                Disconnect();
                return Task.CompletedTask;
            }

            return TrackActiveOperationAsync(ConnectCoreAsync);
        }

        private async Task ConnectCoreAsync()
        {
            IsCancelling = false;
            IsInDestructivePhase = false;
            IsBusy = true;
            var cts = ReplaceCancellationTokenSource();
            var token = cts.Token;

            string serverName = ServerName;
            string authType = SelectedAuthenticationType;
            string username = Username;
            string password = Password;
            bool trustServerCert = TrustServerCertificate;

            SetStatus("Connecting to server...");
            _logger.LogInfo($"Attempting to connect to server: {serverName} using {authType}");

            try
            {
                _databaseService.SetConnectionString(serverName, authType, username, password, trustServerCert);
                var initData = await _databaseService.GetServerInitializationDataAsync(token).ConfigureAwait(false);

                RunOnUiContext(() =>
                {
                    if (_hasCustomBackupDirectory && !string.IsNullOrWhiteSpace(BackupDirectory))
                    {
                        _logger.LogInfo($"Preserving custom backup directory: {BackupDirectory}");
                    }
                    else if (!string.IsNullOrWhiteSpace(initData.DefaultBackupDirectory))
                    {
                        if (SetProperty(ref _backupDirectory, initData.DefaultBackupDirectory, nameof(BackupDirectory)))
                        {
                            InvalidateRequerySuggested();
                        }
                        _logger.LogInfo($"Auto-populated backup directory from target SQL Server instance: {initData.DefaultBackupDirectory}");
                    }
                    else
                    {
                        if (SetProperty(ref _backupDirectory, string.Empty, nameof(BackupDirectory)))
                        {
                            InvalidateRequerySuggested();
                        }
                        _logger.LogWarning("Could not retrieve default backup path from server. Leaving backup directory blank for explicit server path entry.");
                    }

                    Databases.ReplaceRange(initData.Databases);
                    _logger.LogInfo($"Fetched {Databases.Count} databases.");

                    _collationDescriptionsByName.Clear();
                    if (initData.CollationDescriptions != null)
                    {
                        foreach (var kvp in initData.CollationDescriptions)
                        {
                            if (!string.IsNullOrWhiteSpace(kvp.Key))
                            {
                                _collationDescriptionsByName[kvp.Key.Trim()] = kvp.Value ?? string.Empty;
                            }
                        }
                    }

                    if (initData.CollationCatalog != null)
                    {
                        foreach (var item in initData.CollationCatalog)
                        {
                            if (item != null && !string.IsNullOrWhiteSpace(item.Name))
                            {
                                _collationDescriptionsByName[item.Name.Trim()] = item.Description ?? string.Empty;
                            }
                        }
                    }

                    var collationNames = (initData.SupportedCollations != null && initData.SupportedCollations.Count > 0)
                        ? initData.SupportedCollations
                        : (initData.CollationCatalog != null
                            ? initData.CollationCatalog
                                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Name))
                                .Select(c => c.Name)
                                .ToList()
                            : new List<string>());

                    SupportedCollations.ReplaceRange(collationNames);
                    if (_databaseService is DatabaseService concreteDbService && SupportedCollations.Count > 0)
                    {
                        concreteDbService.CacheSupportedCollations(SupportedCollations);
                    }
                    _logger.LogInfo($"Fetched {SupportedCollations.Count} supported collations.");

                    IsConnected = true;
                    SetStatus("Connected to server. Database operations panel unlocked.");
                });
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo("Connect operation was cancelled by user.");
                RunOnUiContext(() =>
                {
                    IsConnected = false;
                    SetStatus("Operation cancelled by user.");
                });
            }
            catch (Exception ex)
            {
                _logger.LogError("Connection failed.", ex);
                var (statusText, toolTipText, detailedError) = (ex.Message?.Contains("database", StringComparison.OrdinalIgnoreCase) == true || ex.Message?.Contains("catalog", StringComparison.OrdinalIgnoreCase) == true)
                    ? ErrorFormattingHelper.FormatLoadDatabasesError(ex)
                    : ErrorFormattingHelper.FormatConnectionError(ex);
                RunOnUiContext(() =>
                {
                    IsConnected = false;
                    SetStatus(statusText, toolTipText, detailedError);
                });
            }
            finally
            {
                ReleaseCancellationTokenSource(cts);
                IsInDestructivePhase = false;
                RunOnUiContext(() =>
                {
                    IsCancelling = false;
                    IsBusy = false;
                });
            }
        }

        public Task RefreshDatabasesAsync()
        {
            if (!IsConnected || IsBusy)
            {
                return Task.CompletedTask;
            }

            return TrackActiveOperationAsync(RefreshDatabasesCoreAsync);
        }

        private async Task RefreshDatabasesCoreAsync()
        {
            IsCancelling = false;
            IsInDestructivePhase = false;
            IsBusy = true;
            var cts = ReplaceCancellationTokenSource();
            var token = cts.Token;

            StatusMessage = "Refreshing database catalog...";
            _logger.LogInfo("Refreshing database catalog...");

            try
            {
                bool loaded = await LoadDatabasesAsync(token).ConfigureAwait(false);
                if (loaded)
                {
                    RunOnUiContext(() => SetStatus($"Database catalog refreshed ({Databases.Count} databases found)."));
                }
            }
            catch (OperationCanceledException)
            {
                RunOnUiContext(() => SetStatus("Operation cancelled by user."));
            }
            finally
            {
                ReleaseCancellationTokenSource(cts);
                IsInDestructivePhase = false;
                RunOnUiContext(() =>
                {
                    IsCancelling = false;
                    IsBusy = false;
                });
            }
        }

        public async Task<bool> LoadDatabasesAsync(CancellationToken cancellationToken = default)
        {
            CaptureUiSyncContextIfNeeded();
            string? previousSelectedName = SelectedDatabase?.Name;
            bool wasEvaluated = _selectedDatabaseEvaluated;
            try
            {
                var dbs = await _databaseService.GetDatabasesAsync(cancellationToken).ConfigureAwait(false);
                RunOnUiContext(() =>
                {
                    Databases.ReplaceRange(dbs);
                    if (!string.IsNullOrWhiteSpace(previousSelectedName))
                    {
                        SelectedDatabase = Databases.FirstOrDefault(db =>
                            db != null && string.Equals(db.Name, previousSelectedName, StringComparison.OrdinalIgnoreCase));
                    }
                    else
                    {
                        SelectedDatabase = null;
                        if (!IsConnected && !wasEvaluated)
                        {
                            _selectedDatabaseEvaluated = false;
                            ValidateSelectedDatabase();
                        }
                    }
                    _logger.LogInfo($"Fetched {Databases.Count} databases.");
                });
                return true;
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo("Load databases operation was cancelled by user.");
                RunOnUiContext(() => SetStatus("Operation cancelled by user."));
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to load databases.", ex);
                var (statusText, toolTipText, detailedError) = ErrorFormattingHelper.FormatLoadDatabasesError(ex);
                RunOnUiContext(() =>
                {
                    Databases.Clear();
                    SelectedDatabase = null;
                    SetStatus(statusText, toolTipText, detailedError);
                });
                return false;
            }
        }

        public async Task InspectSelectedDatabaseScopeAsync(CancellationToken cancellationToken = default)
        {
            CaptureUiSyncContextIfNeeded();
            var targetDatabase = SelectedDatabase;
            if (targetDatabase == null || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (_databaseService is DatabaseService concreteService && !concreteService.HasConnectionString)
            {
                return;
            }

            string databaseName = targetDatabase.Name;
            string targetCollation = TargetCollation;

            try
            {
                var (userColumnCount, retainedCount) = await _databaseService.GetColumnCollationScopeAsync(
                    databaseName,
                    targetCollation,
                    cancellationToken).ConfigureAwait(false);

                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                RunOnUiContext(() =>
                {
                    if (cancellationToken.IsCancellationRequested || !ReferenceEquals(SelectedDatabase, targetDatabase))
                    {
                        return;
                    }

                    targetDatabase.UserCharacterColumnCount = userColumnCount;
                    targetDatabase.RetainedColumnCount = retainedCount;
                });
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo($"Column scope inspection cancelled for database: {databaseName}");
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInfo($"Column scope inspection cancelled for database: {databaseName}");
            }
            catch (Exception ex)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                _logger.LogWarning($"Unable to inspect column scope for database '{databaseName}': {ex.Message}");
                RunOnUiContext(() =>
                {
                    if (cancellationToken.IsCancellationRequested || !ReferenceEquals(SelectedDatabase, targetDatabase))
                    {
                        return;
                    }

                    if (targetDatabase.UserCharacterColumnCount != 0)
                    {
                        targetDatabase.UserCharacterColumnCount = 0;
                    }
                    targetDatabase.RetainedColumnCount = 0;
                    targetDatabase.UserCharacterColumns = "Unknown";
                });
            }
        }

        public Func<string, string, bool>? ConfirmCollationChangeHandler { get; set; }
        public Func<string, string, int, string, bool>? ConfirmCollationChangeWithScopeHandler { get; set; }
        public Func<bool>? ConfirmCloseWhileBusyHandler { get; set; }
        public string? LastConfirmationMessage { get; private set; }
        public string? LastCloseConfirmationMessage { get; private set; }

        public static string BuildConfirmationMessage(string databaseName, string targetCollation, int retainedColumnCount)
        {
            int normalizedCount = Math.Max(0, retainedColumnCount);
            string columnLabel = normalizedCount == 1 ? "column" : "columns";
            string verb = normalizedCount == 1 ? "differs" : "differ";

            return $"Are you sure you want to change the database default collation of '{databaseName}' to '{targetCollation}'?\n\n" +
                   $"Scope: This operation changes only the database default collation and leaves existing user columns unchanged. " +
                   $"{normalizedCount} existing character {columnLabel} in user tables {verb} from '{targetCollation}' and will retain prior collations.\n\n" +
                   $"WARNING: This process will close all active database connections and force the database into SINGLE_USER mode.";
        }

        public static string BuildCloseWhileBusyMessage(string? databaseName)
        {
            string targetLabel = !string.IsNullOrWhiteSpace(databaseName)
                ? $" on database '{databaseName}'"
                : string.Empty;

            return $"A critical database collation or rollback operation{targetLabel} is currently in progress (SINGLE_USER mode).\n\n" +
                   $"Closing the application now may interrupt recovery and leave the database in SINGLE_USER mode.\n\n" +
                   $"Are you sure you want to force close the application?";
        }

        public static string BuildCompletionStatusMessage(string targetCollation, int retainedColumnCount)
        {
            int normalizedCount = Math.Max(0, retainedColumnCount);
            string columnLabel = normalizedCount == 1 ? "column" : "columns";
            return $"Database default collation updated to '{targetCollation}'. {normalizedCount} existing user {columnLabel} kept prior collations.";
        }

        internal Func<string, string, bool>? ConfirmationDialogPresenter { get; set; }

        private bool DefaultConfirmCollationChange(string databaseName, string targetCollation)
            => DefaultConfirmCollationChange(databaseName, targetCollation, SelectedDatabase?.RetainedColumnCount ?? 0);

        internal bool DefaultConfirmCollationChange(string databaseName, string targetCollation, int retainedColumnCount)
        {
            string message = BuildConfirmationMessage(databaseName, targetCollation, retainedColumnCount);
            LastConfirmationMessage = message;
            return ShowYesNoWarningMessageBox(
                message,
                "Confirm Collation Change",
                headlessFallbackResult: true,
                errorLogMessage: $"Failed to display confirmation dialog for database '{databaseName}'. Aborting collation change to fail closed.");
        }

        internal bool DefaultConfirmCloseWhileBusy(string message)
        {
            LastCloseConfirmationMessage = message;
            return ShowYesNoWarningMessageBox(
                message,
                "Database Operation in Progress",
                headlessFallbackResult: false,
                errorLogMessage: "Failed to display window close confirmation dialog. Blocking window close to fail closed.");
        }

        private bool ShowYesNoWarningMessageBox(string message, string title, bool headlessFallbackResult, string errorLogMessage)
        {
            try
            {
                if (ConfirmationDialogPresenter != null)
                {
                    return ConfirmationDialogPresenter(message, title);
                }

#if NETFRAMEWORK || WINDOWS
                var owner = App.ResolveLoadedOwnerWindow();
                var result = owner != null
                    ? System.Windows.MessageBox.Show(
                        owner,
                        message,
                        title,
                        System.Windows.MessageBoxButton.YesNo,
                        System.Windows.MessageBoxImage.Warning,
                        System.Windows.MessageBoxResult.No)
                    : System.Windows.MessageBox.Show(
                        message,
                        title,
                        System.Windows.MessageBoxButton.YesNo,
                        System.Windows.MessageBoxImage.Warning,
                        System.Windows.MessageBoxResult.No);
                return result == System.Windows.MessageBoxResult.Yes;
#else
                return headlessFallbackResult;
#endif
            }
            catch (Exception ex)
            {
                _logger.LogError(errorLogMessage, ex);
                return false;
            }
        }

        public bool CanCloseWindow()
        {
            if (!IsBusy && !HasActiveOperation)
            {
                return true;
            }

            if (IsInDestructivePhase)
            {
                string message = BuildCloseWhileBusyMessage(SelectedDatabase?.Name);
                LastCloseConfirmationMessage = message;

                bool confirmed = ConfirmCloseWhileBusyHandler != null
                    ? ConfirmCloseWhileBusyHandler()
                    : DefaultConfirmCloseWhileBusy(message);

                if (!confirmed)
                {
                    _logger.LogWarning("Window close blocked while destructive database operation or rollback is in progress.");
                    return false;
                }

                _logger.LogWarning("User confirmed forcing window close during destructive database operation.");
                Cancel();
                if (RequestCloseWindow != null)
                {
                    _ = CompleteDeferredCloseAsync();
                }
                return true;
            }

            Cancel();
            if (RequestCloseWindow != null)
            {
                _ = CompleteDeferredCloseAsync();
            }
            return true;
        }

        private bool CanRunPreflightCheck()
        {
            return IsConnected && !IsBusy && SelectedDatabase != null;
        }

        private bool CanProcessCollationChange()
        {
            if (!IsConnected || IsBusy || SelectedDatabase == null || !IsTargetCollationValid || string.IsNullOrWhiteSpace(BackupDirectory))
            {
                return false;
            }

            return true;
        }

        public Task RunPreflightCheckAsync()
        {
            if (IsBusy || SelectedDatabase == null)
            {
                return Task.CompletedTask;
            }

            return TrackActiveOperationAsync(RunPreflightCheckCoreAsync);
        }

        private async Task RunPreflightCheckCoreAsync()
        {
            var selectedDatabase = SelectedDatabase;
            if (selectedDatabase == null) return;

            IsCancelling = false;
            IsInDestructivePhase = false;
            IsBusy = true;
            var cts = ReplaceCancellationTokenSource();
            var token = cts.Token;

            string dbName = selectedDatabase.Name;
            string backupDirectory = BackupDirectory;
            string targetCollation = TargetCollation;

            _logger.LogInfo($"Running standalone pre-flight check for database: {dbName}");
            ProgressPercent = 0;
            IsIndeterminateProgress = true;
            SetStatus($"Running pre-flight checks for '{dbName}'...");

            try
            {
                token.ThrowIfCancellationRequested();
                ClearPreflightReport();

                var report = await _databaseService.PreflightCheckAsync(dbName, backupDirectory, targetCollation, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();

                if (report.HasBlockingConditions)
                {
                    string summary = report.GetDiagnosticSummary().TrimEnd();
                    _logger.LogWarning($"Pre-flight check found blocking conditions for {dbName}:\n{summary}");
                    string singleLine = $"Pre-flight check blocked for '{dbName}': {report.GetSingleLineFailureSummary().TrimEnd('.')}.";
                    RunOnUiContext(() =>
                    {
                        if (!report.HasValidationErrors && SelectedDatabase != null)
                        {
                            SelectedDatabase.UserCharacterColumnCount = report.UserCharacterColumnCount;
                            SelectedDatabase.RetainedColumnCount = report.RetainedColumnCount;
                        }

                        CurrentPreflightReport = report;
                        SetStatus(singleLine, singleLine, summary);
                    });
                }
                else
                {
                    _logger.LogInfo($"Pre-flight check passed for {dbName}.");
                    RunOnUiContext(() =>
                    {
                        if (!report.HasValidationErrors && SelectedDatabase != null)
                        {
                            SelectedDatabase.UserCharacterColumnCount = report.UserCharacterColumnCount;
                            SelectedDatabase.RetainedColumnCount = report.RetainedColumnCount;
                        }

                        CurrentPreflightReport = report;
                        SetStatus($"Pre-flight check passed for '{dbName}'. Ready for collation change.");
                    });
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo("Pre-flight check was cancelled by user.");
                RunOnUiContext(() => SetStatus("Operation cancelled by user."));
            }
            catch (Exception ex)
            {
                _logger.LogError($"Pre-flight check failed for {dbName}.", ex);
                string summary = PreflightReport.NormalizeSingleLine(ErrorFormattingHelper.GetSafeErrorMessage(ex), PreflightReport.MaxRenderedDetailLength);
                string detailed = ErrorFormattingHelper.GetDetailedErrorText(ex);
                string status = $"Pre-flight check error: {summary}";
                RunOnUiContext(() => SetStatus(status, status, detailed));
            }
            finally
            {
                ReleaseCancellationTokenSource(cts);
                IsInDestructivePhase = false;
                RunOnUiContext(() =>
                {
                    ProgressPercent = 0;
                    IsIndeterminateProgress = true;
                    IsCancelling = false;
                    IsBusy = false;
                });
            }
        }

        public Task ProcessCollationChangeAsync()
        {
            if (IsBusy || SelectedDatabase == null)
            {
                return Task.CompletedTask;
            }

            return TrackActiveOperationAsync(ProcessCollationChangeCoreAsync);
        }

        private async Task ProcessCollationChangeCoreAsync()
        {
            var selectedDatabase = SelectedDatabase;
            if (selectedDatabase == null) return;

            IsCancelling = false;
            IsInDestructivePhase = false;
            IsBusy = true;
            var cts = ReplaceCancellationTokenSource();
            var token = cts.Token;

            string dbName = selectedDatabase.Name;
            string backupDirectory = BackupDirectory;
            string targetCollation = TargetCollation;

            _logger.LogInfo($"Starting collation change process for database: {dbName} to {targetCollation}");
            string? backupFile = null;

            ProgressPercent = 0;
            IsIndeterminateProgress = true;
            SetStatus("Running pre-flight checks...");

            try
            {
                token.ThrowIfCancellationRequested();

                // 1. Pre-flight (validates collation against server catalog, user permissions & column scope before SINGLE_USER confirmation)
                StatusMessage = "Running pre-flight checks...";
                ClearPreflightReport();
                var preflightReport = await _databaseService.PreflightCheckAsync(dbName, backupDirectory, targetCollation, token).ConfigureAwait(false);
                RunOnUiContext(() =>
                {
                    if (!preflightReport.HasValidationErrors)
                    {
                        selectedDatabase.UserCharacterColumnCount = preflightReport.UserCharacterColumnCount;
                        selectedDatabase.RetainedColumnCount = preflightReport.RetainedColumnCount;
                    }

                    CurrentPreflightReport = preflightReport;
                });

                if (preflightReport.HasBlockingConditions)
                {
                    string summary = preflightReport.GetDiagnosticSummary().TrimEnd();
                    _logger.LogWarning($"Pre-flight validation failed for {dbName}:\n{summary}");
                    throw new PreflightValidationException(preflightReport.GetSingleLineFailureSummary(), preflightReport, summary);
                }

                int retainedColumns = preflightReport.RetainedColumnCount;
                _logger.LogInfo(
                    $"Pre-flight check passed for '{dbName}': {preflightReport.UserCharacterColumnCount} character column(s) in user tables; " +
                    $"{retainedColumns} user column(s) differ from target collation '{targetCollation}' and will retain prior collations.\n" +
                    preflightReport.GetDiagnosticSummary().TrimEnd());

                token.ThrowIfCancellationRequested();

                // 2. Confirm SINGLE_USER transition & column scope once after pre-flight checks pass
                string confirmationMessage = BuildConfirmationMessage(dbName, targetCollation, retainedColumns);
                LastConfirmationMessage = confirmationMessage;

                bool confirmed = await InvokeOnUiContextAsync(
                    () => ConfirmCollationChangeWithScopeHandler != null
                        ? ConfirmCollationChangeWithScopeHandler(dbName, targetCollation, retainedColumns, confirmationMessage)
                        : (ConfirmCollationChangeHandler != null
                            ? ConfirmCollationChangeHandler(dbName, targetCollation)
                            : DefaultConfirmCollationChange(dbName, targetCollation, retainedColumns)),
                    token).ConfigureAwait(false);

                if (!confirmed)
                {
                    _logger.LogInfo($"Collation change process cancelled by user for database: {dbName} ({retainedColumns} user column(s) would retain prior collations).");
                    RunOnUiContext(() => SetStatus("Collation change operation cancelled."));
                    return;
                }

                token.ThrowIfCancellationRequested();

                // 3. Automated Backup
                RunOnUiContext(() =>
                {
                    if (!IsCancelling && !token.IsCancellationRequested)
                    {
                        StatusMessage = "Starting automated backup...";
                    }
                });
                var backupProgress = CreateUiProgress<int>(percent =>
                {
                    if (IsCancelling || token.IsCancellationRequested)
                    {
                        return;
                    }
                    ProgressPercent = percent;
                    IsIndeterminateProgress = false;
                    StatusMessage = $"Backing up database... {percent}%";
                });
                backupFile = await _databaseService.BackupDatabaseAsync(dbName, backupDirectory, backupProgress, token).ConfigureAwait(false);

                token.ThrowIfCancellationRequested();

                // 4. Execution Phase (SINGLE_USER, ALTER DATABASE COLLATE, and consolidated rollback if needed)
                RunOnUiContext(() =>
                {
                    StatusMessage = "Altering database collation... This may take a while.";
                    ProgressPercent = 0;
                    IsIndeterminateProgress = true;
                });

                var restoreProgress = CreateUiProgress<int>(percent =>
                {
                    ProgressPercent = percent;
                    IsIndeterminateProgress = false;
                    StatusMessage = $"Restoring database... {percent}%";
                });

                CollationAlterationResult alterResult;
                IsInDestructivePhase = true;
                try
                {
                    alterResult = await _databaseService.AlterCollationWithRollbackAsync(
                        dbName,
                        targetCollation,
                        backupFile,
                        restoreProgress,
                        token).ConfigureAwait(false);
                }
                finally
                {
                    IsInDestructivePhase = false;
                }

                if (alterResult.Succeeded)
                {
                    string completionStatus = BuildCompletionStatusMessage(targetCollation, retainedColumns);
                    _logger.LogInfo(
                        $"Collation change process completed successfully for {dbName}: database default collation updated to '{targetCollation}'; " +
                        $"{retainedColumns} existing user column(s) kept prior collations.");

                    RunOnUiContext(() =>
                    {
                        SetStatus(completionStatus);
                        // Update in-memory model directly without calling LoadDatabasesAsync()
                        selectedDatabase.Collation = targetCollation;
                    });
                }
                else if (alterResult.WasCancelled)
                {
                    _logger.LogInfo("Process collation change was cancelled by user.");

                    if (!alterResult.SingleUserStarted && !string.IsNullOrEmpty(backupFile))
                    {
                        _logger.LogInfo($"Skipping database restore because collation alteration had not started. Unused backup file retained at: {backupFile}");
                    }

                    if (alterResult.RollbackException != null || !alterResult.MultiUserRestored)
                    {
                        _lastOperationRecoveryFailed = true;
                    }

                    if (alterResult.RollbackException != null)
                    {
                        _logger.LogError("Rollback/Restore failed after cancellation.", alterResult.RollbackException);
                        var cancelEx = alterResult.PrimaryException ?? new OperationCanceledException("Operation was cancelled.", token);
                        var (statusText, toolTipText, detailedError) = ErrorFormattingHelper.FormatProcessError(
                            cancelEx,
                            alterResult.RollbackAttempted ? backupFile : null,
                            alterResult.RollbackException);
                        RunOnUiContext(() => SetStatus(statusText, toolTipText, detailedError));
                    }
                    else
                    {
                        RunOnUiContext(() => SetStatus("Operation cancelled by user."));
                    }
                }
                else
                {
                    var primaryEx = alterResult.PrimaryException ?? new InvalidOperationException("Collation alteration failed.");
                    _logger.LogError("Process collation change failed.", primaryEx);

                    if (alterResult.RollbackException != null ||
                        !alterResult.MultiUserRestored ||
                        ErrorFormattingHelper.IsSingleUserLockState(primaryEx))
                    {
                        _lastOperationRecoveryFailed = true;
                    }

                    if (alterResult.RollbackAttempted)
                    {
                        if (alterResult.RollbackException != null)
                        {
                            _logger.LogError("Rollback/Restore failed.", alterResult.RollbackException);
                        }

                        var (statusText, toolTipText, detailedError) = ErrorFormattingHelper.FormatProcessError(
                            primaryEx,
                            backupFile,
                            alterResult.RollbackException);
                        RunOnUiContext(() => SetStatus(statusText, toolTipText, detailedError));
                    }
                    else
                    {
                        if (!alterResult.SingleUserStarted && !string.IsNullOrEmpty(backupFile))
                        {
                            _logger.LogInfo($"Skipping database restore because collation alteration had not started. Unused backup file retained at: {backupFile}");
                        }

                        var (statusText, toolTipText, detailedError) = ErrorFormattingHelper.FormatProcessError(
                            primaryEx,
                            null,
                            alterResult.RollbackException);
                        RunOnUiContext(() => SetStatus(statusText, toolTipText, detailedError));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo("Process collation change was cancelled by user.");
                if (!string.IsNullOrEmpty(backupFile))
                {
                    _logger.LogInfo($"Skipping database restore because collation alteration had not started. Unused backup file retained at: {backupFile}");
                }
                RunOnUiContext(() => SetStatus("Operation cancelled by user."));
            }
            catch (PreflightValidationException preflightEx)
            {
                var (statusText, toolTipText, detailedError) = ErrorFormattingHelper.FormatProcessError(preflightEx, null);
                RunOnUiContext(() => SetStatus(statusText, toolTipText, detailedError));
            }
            catch (Exception ex)
            {
                _logger.LogError("Process collation change failed.", ex);

                if (ErrorFormattingHelper.IsSingleUserLockState(ex))
                {
                    _lastOperationRecoveryFailed = true;
                }

                if (!string.IsNullOrEmpty(backupFile))
                {
                    _logger.LogInfo($"Skipping database restore because collation alteration had not started. Unused backup file retained at: {backupFile}");
                }
                var (statusText, toolTipText, detailedError) = ErrorFormattingHelper.FormatProcessError(ex, null);
                RunOnUiContext(() => SetStatus(statusText, toolTipText, detailedError));
            }
            finally
            {
                ReleaseCancellationTokenSource(cts);
                IsInDestructivePhase = false;
                RunOnUiContext(() =>
                {
                    ProgressPercent = 0;
                    IsIndeterminateProgress = true;
                    IsCancelling = false;
                    IsBusy = false;
                });
            }
        }

        #endregion

        public void Dispose()
        {
            MarkWindowClosed();
            ActiveInstances.TryRemove(_instanceId, out _);
            UpdateSelectedDatabaseSubscription(null);
            CancelSelectionScopeInspection();

            if (Volatile.Read(ref _operationGate) == 1 || IsBusy)
            {
                _disposeLoggerAfterOperation = true;
                Cancel();
                return;
            }

            var cts = Interlocked.Exchange(ref _cts, null);
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch
                {
                }

                try
                {
                    cts.Dispose();
                }
                catch
                {
                }
            }

            if (_ownsLogger)
            {
                _logger?.Dispose();
            }
        }
    }
}
