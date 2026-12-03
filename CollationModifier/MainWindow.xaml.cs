using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CollationModifier.Services;
using CollationModifier.ViewModels;

namespace CollationModifier
{
    public partial class MainWindow : Window
    {
        private bool _isSyncingPassword;
        private bool _isSyncingCollationInput;
        private TextBox? _editableCollationTextBox;
        private MainViewModel? _subscribedViewModel;
        private INotifyDataErrorInfo? _subscribedErrorInfo;

        private bool _wasBusy;
        private bool _wasConnected;
        private bool _wasConnectedWhenBusyStarted;
        private UIElement? _initiatingOperationControl;
        private UIElement? _lastInteractiveControl;

        internal UIElement? LastCoordinatedFocusTarget { get; private set; }

        public MainWindow()
            : this((Application.Current as App)?.Logger)
        {
        }

        public MainWindow(LoggerService? logger)
        {
            InitializeComponent();
            (DataContext as IDisposable)?.Dispose();
            AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(MainWindow_GotKeyboardFocus), handledEventsToo: true);
            DataContextChanged += MainWindow_DataContextChanged;
            DataContext = new MainViewModel(logger: logger);
            Closing += MainWindow_Closing;
            Closed += MainWindow_Closed;
        }

        private void MainWindow_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            var normalized = NormalizeTrackedInteractiveControl(e.NewFocus as DependencyObject);
            if (normalized != null)
            {
                _lastInteractiveControl = normalized;
            }
        }

        private UIElement? NormalizeTrackedInteractiveControl(DependencyObject? focusedElement)
        {
            if (focusedElement == null || ReferenceEquals(focusedElement, this))
            {
                return null;
            }

            if (_editableCollationTextBox != null && ReferenceEquals(focusedElement, _editableCollationTextBox))
            {
                return TargetCollationInput;
            }

            DependencyObject? current = focusedElement;
            while (current != null && !ReferenceEquals(current, this))
            {
                if (ReferenceEquals(current, btnCancel) ||
                    ReferenceEquals(current, btnCancelConnect) ||
                    ReferenceEquals(current, btnKeepRunning) ||
                    ReferenceEquals(current, btnCancelAndExitSafely))
                {
                    return null;
                }

                if (current is ComboBox comboBox)
                {
                    return comboBox;
                }

                if (current is Button || current is TextBox || current is PasswordBox || current is CheckBox)
                {
                    return current as UIElement;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return null;
        }

        private void MainWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_subscribedViewModel != null)
            {
                DetachViewModelHandlers(_subscribedViewModel);
                _subscribedViewModel = null;
            }

            if (_subscribedErrorInfo != null)
            {
                _subscribedErrorInfo.ErrorsChanged -= ViewModel_ErrorsChanged;
                _subscribedErrorInfo = null;
            }

            if (e.OldValue is MainViewModel oldViewModel)
            {
                DetachViewModelHandlers(oldViewModel);
            }

            if (e.NewValue is MainViewModel viewModel)
            {
                _subscribedViewModel = viewModel;
                _subscribedErrorInfo = viewModel;
                _wasBusy = viewModel.IsBusy;
                _wasConnected = viewModel.IsConnected;
                _wasConnectedWhenBusyStarted = viewModel.IsConnected;
                _initiatingOperationControl = null;

                AttachViewModelHandlers(viewModel);
                SyncPasswordBoxFromViewModel(viewModel);
                if (viewModel.CurrentPreflightReport != null)
                {
                    QueuePreflightLiveRegionAnnouncement(viewModel);
                }
            }
        }

        private void AttachViewModelHandlers(MainViewModel viewModel)
        {
            DetachViewModelHandlers(viewModel);
            viewModel.CloseBannerFocusRequested += ViewModel_CloseBannerFocusRequested;
            viewModel.RequestCloseWindow += ViewModel_RequestCloseWindow;
            viewModel.PropertyChanged += ViewModel_PropertyChanged;
            ((INotifyDataErrorInfo)viewModel).ErrorsChanged += ViewModel_ErrorsChanged;
        }

        private void DetachViewModelHandlers(MainViewModel viewModel)
        {
            viewModel.CloseBannerFocusRequested -= ViewModel_CloseBannerFocusRequested;
            viewModel.RequestCloseWindow -= ViewModel_RequestCloseWindow;
            viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            ((INotifyDataErrorInfo)viewModel).ErrorsChanged -= ViewModel_ErrorsChanged;
        }

        private void ViewModel_ErrorsChanged(object? sender, DataErrorsChangedEventArgs e)
        {
            if (sender is not MainViewModel viewModel || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            {
                return;
            }

            TextBlock? errorElement = e.PropertyName switch
            {
                nameof(MainViewModel.ServerName) => viewModel.HasServerNameError ? FindName("ServerNameErrorText") as TextBlock : null,
                nameof(MainViewModel.Username) => viewModel.HasUsernameError ? FindName("UsernameErrorText") as TextBlock : null,
                nameof(MainViewModel.SelectedDatabase) => viewModel.HasSelectedDatabaseError ? FindName("SelectDatabaseErrorText") as TextBlock : null,
                nameof(MainViewModel.TargetCollation) => viewModel.HasTargetCollationError
                    ? (FindName("TargetCollationErrorText") as TextBlock ?? lblTargetCollationValidation)
                    : null,
                _ => null
            };

            if (errorElement != null)
            {
                var peer = UIElementAutomationPeer.FromElement(errorElement) ?? UIElementAutomationPeer.CreatePeerForElement(errorElement);
                peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is not MainViewModel viewModel)
            {
                return;
            }

            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(MainViewModel.Password))
            {
                SyncPasswordBoxFromViewModel(viewModel);
            }

            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(MainViewModel.CurrentPreflightReport))
            {
                if (viewModel.CurrentPreflightReport != null)
                {
                    QueuePreflightLiveRegionAnnouncement(viewModel);
                }
            }

            if (viewModel.IsCloseConfirmationVisible &&
                (e.PropertyName == nameof(MainViewModel.IsCloseConfirmationVisible) ||
                 e.PropertyName == nameof(MainViewModel.IsPendingSafeExit) ||
                 e.PropertyName == nameof(MainViewModel.CloseBannerMessage)))
            {
                RaiseCloseBannerLiveRegionChanged();
            }

            CoordinateFocusTransitions(viewModel, e.PropertyName);
        }

        private void CoordinateFocusTransitions(MainViewModel viewModel, string? propertyName)
        {
            if (propertyName == nameof(MainViewModel.StatusMessage) &&
                viewModel.IsBusy &&
                _wasConnectedWhenBusyStarted &&
                _initiatingOperationControl == null)
            {
                _initiatingOperationControl = InferDashboardInitiatingControlFromStatus(viewModel.StatusMessage);
                return;
            }

            bool isBusyChanged = string.IsNullOrEmpty(propertyName) ||
                                 propertyName == nameof(MainViewModel.IsBusy) ||
                                 propertyName == nameof(MainViewModel.IsConnecting);
            bool isConnectedChanged = string.IsNullOrEmpty(propertyName) ||
                                      propertyName == nameof(MainViewModel.IsConnected);

            if (!isBusyChanged && !isConnectedChanged)
            {
                return;
            }

            bool currentBusy = viewModel.IsBusy;
            bool currentConnected = viewModel.IsConnected;

            // 1. Transition into busy state (ConnectAsync, RefreshDatabasesAsync, RunPreflightCheckAsync, ProcessCollationChangeAsync)
            if (!_wasBusy && currentBusy)
            {
                _wasBusy = true;
                _wasConnectedWhenBusyStarted = currentConnected;

                var activeControl = NormalizeTrackedInteractiveControl(Keyboard.FocusedElement as DependencyObject)
                    ?? NormalizeTrackedInteractiveControl(FocusManager.GetFocusedElement(this) as DependencyObject)
                    ?? _lastInteractiveControl;

                if (!currentConnected)
                {
                    // ConnectAsync started -> remember initiating auth control (fallback btnConnect) and focus btnCancelConnect
                    _initiatingOperationControl = IsAuthenticationControl(activeControl) ? activeControl : btnConnect;
                    FocusControl(btnCancelConnect);
                }
                else
                {
                    // Busy dashboard task started -> remember initiating dashboard control and focus btnCancel
                    _initiatingOperationControl = IsDashboardControl(activeControl)
                        ? activeControl
                        : InferDashboardInitiatingControlFromStatus(viewModel.StatusMessage);

                    if (!viewModel.IsCloseConfirmationVisible)
                    {
                        FocusControl(btnCancel);
                    }
                }

                _wasConnected = currentConnected;
                return;
            }

            // 2. Transition out of busy state (ConnectAsync or dashboard task completed/cancelled/failed)
            if (_wasBusy && !currentBusy)
            {
                _wasBusy = false;
                var savedInitiator = _initiatingOperationControl;
                _initiatingOperationControl = null;

                if (!_wasConnectedWhenBusyStarted)
                {
                    // ConnectAsync finished
                    if (currentConnected)
                    {
                        FocusControl(SelectDatabaseInput);
                    }
                    else
                    {
                        FocusControl(savedInitiator ?? btnConnect);
                    }
                }
                else
                {
                    // Dashboard task finished (RefreshDatabasesAsync, RunPreflightCheckAsync, ProcessCollationChangeAsync)
                    if (!currentConnected)
                    {
                        FocusControl(btnConnect);
                    }
                    else
                    {
                        var restoreTarget = savedInitiator ?? InferDashboardInitiatingControlFromStatus(viewModel.StatusMessage) ?? SelectDatabaseInput;
                        if (restoreTarget != null && restoreTarget.IsEnabled)
                        {
                            FocusControl(restoreTarget);
                        }
                        else
                        {
                            FocusControl(SelectDatabaseInput);
                        }
                    }
                }

                _wasConnected = currentConnected;
                return;
            }

            // 3. Synchronous Disconnect() transition while not busy
            if (!currentBusy && _wasConnected && !currentConnected)
            {
                _wasConnected = false;
                _initiatingOperationControl = null;
                FocusControl(btnConnect);
                return;
            }

            // 4. Direct IsConnected=true transition while not busy
            if (!currentBusy && !_wasConnected && currentConnected)
            {
                _wasConnected = true;
                FocusControl(SelectDatabaseInput);
                return;
            }

            _wasConnected = currentConnected;
        }

        private bool IsAuthenticationControl(UIElement? control)
        {
            return ReferenceEquals(control, btnConnect) ||
                   ReferenceEquals(control, ServerNameInput) ||
                   ReferenceEquals(control, AuthTypeInput) ||
                   ReferenceEquals(control, UsernameInput) ||
                   ReferenceEquals(control, PasswordBoxInput);
        }

        private bool IsDashboardControl(UIElement? control)
        {
            return ReferenceEquals(control, btnRefreshDatabases) ||
                   ReferenceEquals(control, btnRunPreflightCheck) ||
                   ReferenceEquals(control, btnProcessCollationChange) ||
                   ReferenceEquals(control, SelectDatabaseInput) ||
                   ReferenceEquals(control, TargetCollationInput) ||
                   ReferenceEquals(control, BackupDirectory);
        }

        private UIElement? InferDashboardInitiatingControlFromStatus(string? statusMessage)
        {
            if (string.IsNullOrWhiteSpace(statusMessage))
            {
                return null;
            }

            if (statusMessage.StartsWith("Refreshing database catalog", StringComparison.Ordinal) ||
                statusMessage.StartsWith("Database catalog refreshed", StringComparison.Ordinal) ||
                statusMessage.Contains("load databases", StringComparison.OrdinalIgnoreCase))
            {
                return btnRefreshDatabases;
            }

            if (statusMessage.StartsWith("Running pre-flight checks for '", StringComparison.Ordinal) ||
                statusMessage.StartsWith("Pre-flight check ", StringComparison.Ordinal))
            {
                return btnRunPreflightCheck;
            }

            if (statusMessage.StartsWith("Running pre-flight checks...", StringComparison.Ordinal) ||
                statusMessage.StartsWith("Starting automated backup", StringComparison.Ordinal) ||
                statusMessage.StartsWith("Backing up database", StringComparison.Ordinal) ||
                statusMessage.StartsWith("Altering database collation", StringComparison.Ordinal) ||
                statusMessage.StartsWith("Restoring database", StringComparison.Ordinal) ||
                statusMessage.StartsWith("Database default collation updated", StringComparison.Ordinal) ||
                statusMessage.StartsWith("Collation change ", StringComparison.Ordinal))
            {
                return btnProcessCollationChange;
            }

            return null;
        }

        internal void FocusControl(UIElement? target)
        {
            if (target == null)
            {
                return;
            }

            LastCoordinatedFocusTarget = target;
            _lastInteractiveControl = NormalizeTrackedInteractiveControl(target) ?? _lastInteractiveControl;

            if (IsLoaded)
            {
                UpdateLayout();
            }

            UIElement elementToFocus = ResolveFocusableTargetElement(target);
            FocusManager.SetFocusedElement(this, elementToFocus);
            bool focusedImmediately = elementToFocus.Focus();
            if (focusedImmediately)
            {
                Keyboard.Focus(elementToFocus);
            }
            else if (IsLoaded)
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() =>
                    {
                        UpdateLayout();
                        UIElement deferredElement = ResolveFocusableTargetElement(target);
                        FocusManager.SetFocusedElement(this, deferredElement);
                        deferredElement.Focus();
                        Keyboard.Focus(deferredElement);
                    }));
            }
        }

        private static UIElement ResolveFocusableTargetElement(UIElement target)
        {
            if (target is ComboBox comboBox && comboBox.IsEditable)
            {
                comboBox.ApplyTemplate();
                if (comboBox.Template?.FindName("PART_EditableTextBox", comboBox) is TextBox editableTextBox &&
                    editableTextBox.IsEnabled)
                {
                    return editableTextBox;
                }
            }

            return target;
        }

        private void QueuePreflightLiveRegionAnnouncement(MainViewModel viewModel)
        {
            if (viewModel.CurrentPreflightReport == null)
            {
                return;
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!ReferenceEquals(DataContext, viewModel) ||
                    viewModel.CurrentPreflightReport == null ||
                    !IsVisible ||
                    PreflightReadinessCard == null ||
                    !PreflightReadinessCard.IsVisible)
                {
                    return;
                }

                RaiseLiveRegionChanged(PreflightStatusBadge);
                RaiseLiveRegionChanged(PreflightSummaryText);
            }));
        }

        private static void RaiseLiveRegionChanged(UIElement? element)
        {
            if (element == null || !element.IsVisible)
            {
                return;
            }

            var peer = UIElementAutomationPeer.FromElement(element) ?? UIElementAutomationPeer.CreatePeerForElement(element);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        private void SyncPasswordBoxFromViewModel(MainViewModel viewModel)
        {
            if (_isSyncingPassword || PasswordBoxInput == null)
            {
                return;
            }

            string targetPassword = viewModel.Password ?? string.Empty;
            if (PasswordBoxInput.Password == targetPassword)
            {
                return;
            }

            try
            {
                _isSyncingPassword = true;
                PasswordBoxInput.Password = targetPassword;
            }
            finally
            {
                _isSyncingPassword = false;
            }
        }

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            if (DataContext is not MainViewModel viewModel)
            {
                return;
            }

            if (viewModel.ConfirmCloseWhileBusyHandler != null)
            {
                if (viewModel.IsBusy && !viewModel.CanCloseWindow())
                {
                    e.Cancel = true;
                }
                return;
            }

            if (!viewModel.TryRequestClose())
            {
                e.Cancel = true;
                RaiseCloseBannerLiveRegionChanged();
                if (!viewModel.IsPendingSafeExit)
                {
                    FocusKeepRunningButton();
                }
            }
        }

        private void ViewModel_CloseBannerFocusRequested(object? sender, EventArgs e)
        {
            RaiseCloseBannerLiveRegionChanged();
            FocusKeepRunningButton();
        }

        private void RaiseCloseBannerLiveRegionChanged()
        {
            if (CloseProtectionBanner != null)
            {
                var bannerPeer = UIElementAutomationPeer.FromElement(CloseProtectionBanner)
                    ?? UIElementAutomationPeer.CreatePeerForElement(CloseProtectionBanner);
                bannerPeer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }

            if (CloseBannerMessageTextBlock != null)
            {
                var messagePeer = UIElementAutomationPeer.FromElement(CloseBannerMessageTextBlock)
                    ?? UIElementAutomationPeer.CreatePeerForElement(CloseBannerMessageTextBlock);
                messagePeer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }

        private void ViewModel_RequestCloseWindow(object? sender, EventArgs e)
        {
            if (Dispatcher.CheckAccess())
            {
                Close();
            }
            else
            {
                Dispatcher.Invoke(Close);
            }
        }

        private void FocusKeepRunningButton()
        {
            if (btnKeepRunning == null)
            {
                return;
            }

            UpdateLayout();
            FocusManager.SetFocusedElement(this, btnKeepRunning);
            if (!btnKeepRunning.Focus())
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() =>
                    {
                        FocusManager.SetFocusedElement(this, btnKeepRunning);
                        btnKeepRunning.Focus();
                        Keyboard.Focus(btnKeepRunning);
                    }));
            }
            else
            {
                Keyboard.Focus(btnKeepRunning);
            }
        }

        private async void MainWindow_Closed(object? sender, EventArgs e)
        {
            if (_subscribedViewModel != null)
            {
                DetachViewModelHandlers(_subscribedViewModel);
                _subscribedViewModel = null;
            }

            if (_subscribedErrorInfo != null)
            {
                _subscribedErrorInfo.ErrorsChanged -= ViewModel_ErrorsChanged;
                _subscribedErrorInfo = null;
            }

            if (DataContext is MainViewModel viewModel)
            {
                DetachViewModelHandlers(viewModel);
                try
                {
                    await viewModel.WaitForActiveOperationAsync();
                }
                catch
                {
                    // Rollback errors are already captured by MainViewModel
                }
            }

            (DataContext as IDisposable)?.Dispose();
        }

        private void PasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_isSyncingPassword)
            {
                return;
            }

            if (this.DataContext is ViewModels.MainViewModel viewModel &&
                sender is System.Windows.Controls.PasswordBox passwordBox)
            {
                try
                {
                    _isSyncingPassword = true;
                    if (viewModel.Password != passwordBox.Password)
                    {
                        viewModel.Password = passwordBox.Password;
                    }
                }
                finally
                {
                    _isSyncingPassword = false;
                }
            }
        }

        private void TargetCollationInput_Loaded(object sender, RoutedEventArgs e)
        {
            TargetCollationInput?.ApplyTemplate();
            if (TargetCollationInput?.Template != null)
            {
                var textBox = TargetCollationInput.Template.FindName("PART_EditableTextBox", TargetCollationInput) as TextBox;
                if (textBox != null)
                {
                    AutomationProperties.SetName(textBox, AutomationProperties.GetName(TargetCollationInput));
                    AutomationProperties.SetLabeledBy(textBox, AutomationProperties.GetLabeledBy(TargetCollationInput));
                    AutomationProperties.SetHelpText(textBox, AutomationProperties.GetHelpText(TargetCollationInput));
                    AutomationProperties.SetIsRequiredForForm(textBox, AutomationProperties.GetIsRequiredForForm(TargetCollationInput));

                    if (!ReferenceEquals(_editableCollationTextBox, textBox))
                    {
                        if (_editableCollationTextBox != null)
                        {
                            _editableCollationTextBox.TextChanged -= EditableCollationTextBox_TextChanged;
                        }

                        _editableCollationTextBox = textBox;
                        _editableCollationTextBox.TextChanged += EditableCollationTextBox_TextChanged;
                    }
                }
            }
        }

        private void EditableCollationTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isSyncingCollationInput || TargetCollationInput == null || sender is not TextBox textBox || !textBox.IsKeyboardFocused)
            {
                return;
            }

            try
            {
                _isSyncingCollationInput = true;
                int caretIndex = textBox.CaretIndex;
                int selectionLength = textBox.SelectionLength;
                string currentText = textBox.Text ?? string.Empty;

                if (TargetCollationInput.SelectedItem is Models.CollationInfo selectedItem &&
                    !string.Equals(selectedItem.Name, currentText, StringComparison.OrdinalIgnoreCase))
                {
                    TargetCollationInput.SelectedIndex = -1;
                    if (!string.Equals(textBox.Text, currentText, StringComparison.Ordinal))
                    {
                        textBox.Text = currentText;
                    }
                }

                if (!string.IsNullOrWhiteSpace(currentText) &&
                    DataContext is MainViewModel viewModel &&
                    viewModel.FilteredCollations.Count > 0 &&
                    !TargetCollationInput.IsDropDownOpen)
                {
                    bool isExactSingleSelection = viewModel.FilteredCollations.Count == 1 &&
                        string.Equals(viewModel.FilteredCollations[0].Name, currentText.Trim(), StringComparison.OrdinalIgnoreCase);
                    if (!isExactSingleSelection)
                    {
                        TargetCollationInput.IsDropDownOpen = true;
                        string updatedText = textBox.Text ?? string.Empty;
                        textBox.Select(
                            Math.Min(caretIndex, updatedText.Length),
                            Math.Min(selectionLength, Math.Max(0, updatedText.Length - caretIndex)));
                    }
                }
            }
            finally
            {
                _isSyncingCollationInput = false;
            }
        }
    }
}
