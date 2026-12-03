using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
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
        private bool _wasBusy;
        private IInputElement? _preBusyFocusedElement;
        private int _busyFocusVersion;

        public MainWindow()
            : this((Application.Current as App)?.Logger)
        {
        }

        public MainWindow(LoggerService? logger)
        {
            InitializeComponent();
            (DataContext as IDisposable)?.Dispose();
            DataContextChanged += MainWindow_DataContextChanged;
            DataContext = new MainViewModel(logger: logger);
            Closing += MainWindow_Closing;
            Closed += MainWindow_Closed;
        }

        private void MainWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_subscribedViewModel != null)
            {
                DetachViewModelHandlers(_subscribedViewModel);
                _subscribedViewModel = null;
            }

            if (e.OldValue is MainViewModel oldViewModel)
            {
                DetachViewModelHandlers(oldViewModel);
            }

            _wasBusy = false;
            _preBusyFocusedElement = null;
            _busyFocusVersion++;

            if (e.NewValue is MainViewModel viewModel)
            {
                _subscribedViewModel = viewModel;
                _wasBusy = viewModel.IsBusy;
                AttachViewModelHandlers(viewModel);
                SyncPasswordBoxFromViewModel(viewModel);
                if (viewModel.IsBusy)
                {
                    FocusActiveCancelButton(viewModel, _busyFocusVersion);
                }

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
            viewModel.ErrorsChanged += ViewModel_ErrorsChanged;
        }

        private void DetachViewModelHandlers(MainViewModel viewModel)
        {
            viewModel.CloseBannerFocusRequested -= ViewModel_CloseBannerFocusRequested;
            viewModel.RequestCloseWindow -= ViewModel_RequestCloseWindow;
            viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            viewModel.ErrorsChanged -= ViewModel_ErrorsChanged;
        }

        private void ViewModel_ErrorsChanged(object? sender, DataErrorsChangedEventArgs e)
        {
            if (sender is not MainViewModel viewModel || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            {
                return;
            }

            TextBlock? errorElement = e.PropertyName switch
            {
                nameof(MainViewModel.ServerName) => viewModel.HasServerNameError ? ServerNameErrorText : null,
                nameof(MainViewModel.Username) => viewModel.HasUsernameError ? UsernameErrorText : null,
                nameof(MainViewModel.SelectedDatabase) => viewModel.HasSelectedDatabaseError ? SelectDatabaseErrorText : null,
                nameof(MainViewModel.TargetCollation) => (viewModel.HasTargetCollationValidationError || viewModel.HasTargetCollationError) ? lblTargetCollationValidation : null,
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

            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(MainViewModel.IsBusy))
            {
                HandleBusyFocusTransition(viewModel);
            }

            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(MainViewModel.CurrentPreflightReport))
            {
                QueuePreflightLiveRegionAnnouncement(viewModel);
            }

            if (viewModel.IsCloseConfirmationVisible &&
                (e.PropertyName == nameof(MainViewModel.IsCloseConfirmationVisible) ||
                 e.PropertyName == nameof(MainViewModel.IsPendingSafeExit) ||
                 e.PropertyName == nameof(MainViewModel.CloseBannerMessage)))
            {
                RaiseCloseBannerLiveRegionChanged();
            }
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

        private void HandleBusyFocusTransition(MainViewModel viewModel)
        {
            if (viewModel.IsBusy == _wasBusy)
            {
                return;
            }

            _wasBusy = viewModel.IsBusy;
            int transitionVersion = ++_busyFocusVersion;

            if (viewModel.IsBusy)
            {
                IInputElement? currentFocus = Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(this);
                if (currentFocus != null &&
                    !ReferenceEquals(currentFocus, btnCancel) &&
                    !ReferenceEquals(currentFocus, btnCancelConnect))
                {
                    _preBusyFocusedElement = currentFocus;
                }

                FocusActiveCancelButton(viewModel, transitionVersion);
            }
            else
            {
                IInputElement? savedFocus = _preBusyFocusedElement;
                _preBusyFocusedElement = null;

                TryRestorePostBusyFocus(viewModel, savedFocus);

                Dispatcher.BeginInvoke(
                    DispatcherPriority.ContextIdle,
                    new Action(() =>
                    {
                        if (_busyFocusVersion != transitionVersion || !ReferenceEquals(DataContext, viewModel) || viewModel.IsBusy)
                        {
                            return;
                        }

                        TryRestorePostBusyFocus(viewModel, savedFocus);
                    }));
            }
        }

        private void FocusActiveCancelButton(MainViewModel viewModel, int transitionVersion)
        {
            Button? cancelTarget = ResolveBusyCancelTarget(viewModel);
            TryMoveKeyboardFocus(cancelTarget);

            Dispatcher.BeginInvoke(
                DispatcherPriority.ContextIdle,
                new Action(() =>
                {
                    if (_busyFocusVersion != transitionVersion || !ReferenceEquals(DataContext, viewModel) || !viewModel.IsBusy)
                    {
                        return;
                    }

                    TryMoveKeyboardFocus(ResolveBusyCancelTarget(viewModel));
                }));
        }

        private Button? ResolveBusyCancelTarget(MainViewModel viewModel)
        {
            return viewModel.IsConnecting ? btnCancelConnect : btnCancel;
        }

        private bool TryRestorePostBusyFocus(MainViewModel viewModel, IInputElement? savedFocus)
        {
            if (TryMoveKeyboardFocus(savedFocus))
            {
                return true;
            }

            if (viewModel.IsConnected)
            {
                return TryMoveKeyboardFocus(btnRunPreflightCheck)
                    || TryMoveKeyboardFocus(btnProcessCollationChange)
                    || TryMoveKeyboardFocus(SelectDatabaseInput)
                    || TryMoveKeyboardFocus(btnConnect);
            }

            return TryMoveKeyboardFocus(btnConnect)
                || TryMoveKeyboardFocus(ServerNameInput);
        }

        private bool TryMoveKeyboardFocus(IInputElement? element)
        {
            if (element == null)
            {
                return false;
            }

            if (element is UIElement uiElement)
            {
                if (!uiElement.IsVisible || !uiElement.IsEnabled || !uiElement.Focusable)
                {
                    return false;
                }

                FocusManager.SetFocusedElement(this, uiElement);
                bool focused = uiElement.Focus();
                IInputElement? keyboardFocused = Keyboard.Focus(uiElement);
                return focused || ReferenceEquals(keyboardFocused, uiElement) || uiElement.IsKeyboardFocusWithin;
            }

            FocusManager.SetFocusedElement(this, element);
            return ReferenceEquals(Keyboard.Focus(element), element);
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
            if (!btnKeepRunning.Focus())
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() =>
                    {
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

            _preBusyFocusedElement = null;
            _busyFocusVersion++;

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
