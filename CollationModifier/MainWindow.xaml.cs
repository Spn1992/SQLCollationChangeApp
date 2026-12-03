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
        private INotifyDataErrorInfo? _subscribedErrorInfo;
        private IInputElement? _preBusyFocusedElement;
        private bool _wasConnectedBeforeBusy;
        private bool _wasBusy;
        private bool _wasAuthContentVisible = true;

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
            Loaded += MainWindow_Loaded;
            SizeChanged += MainWindow_SizeChanged;
            Closing += MainWindow_Closing;
            Closed += MainWindow_Closed;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            double currentWidth = ActualWidth > 0 ? ActualWidth : Width;
            double currentHeight = ActualHeight > 0 ? ActualHeight : Height;
            ApplyAdaptiveLayout(currentWidth, currentHeight);
        }

        private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ApplyAdaptiveLayout(e.NewSize.Width, e.NewSize.Height);
        }

        public void ApplyAdaptiveLayout(double width, double height)
        {
            if (DataContext is not MainViewModel viewModel)
            {
                return;
            }

            IInputElement? focusedBeforeLayout = Keyboard.FocusedElement;
            bool focusWasInsideAuthInputs = AuthenticationScrollViewer != null && AuthenticationScrollViewer.IsKeyboardFocusWithin;

            viewModel.UpdateViewportWidth(width);
            _wasAuthContentVisible = viewModel.IsAuthenticationContentVisible;

            bool isNarrow = width > 0 ? width < MainViewModel.AdaptiveLayoutBreakpoint : viewModel.IsNarrowLayout;
            if (isNarrow)
            {
                if (PrimaryContentRowDefinition != null)
                {
                    PrimaryContentRowDefinition.Height = GridLength.Auto;
                }
                if (StackedOperationsRowDefinition != null)
                {
                    StackedOperationsRowDefinition.Height = new GridLength(1, GridUnitType.Star);
                }
                if (AuthColumnDefinition != null)
                {
                    AuthColumnDefinition.MinWidth = 0;
                    AuthColumnDefinition.MaxWidth = double.PositiveInfinity;
                    AuthColumnDefinition.Width = new GridLength(1, GridUnitType.Star);
                }
                if (OperationsColumnDefinition != null)
                {
                    OperationsColumnDefinition.MinWidth = 0;
                    OperationsColumnDefinition.Width = new GridLength(0);
                }
                if (AuthenticationPanelBorder != null)
                {
                    Grid.SetRow(AuthenticationPanelBorder, 0);
                    Grid.SetColumn(AuthenticationPanelBorder, 0);
                    Grid.SetColumnSpan(AuthenticationPanelBorder, 2);
                    AuthenticationPanelBorder.BorderThickness = new Thickness(0, 0, 0, 1);
                }
                if (AuthenticationHeaderLabel != null)
                {
                    AuthenticationHeaderLabel.Margin = new Thickness(0, 0, 8, 0);
                }
                UpdateNarrowAuthenticationChrome(viewModel, height);

                if (DashboardPanelBorder != null)
                {
                    Grid.SetRow(DashboardPanelBorder, 1);
                    Grid.SetColumn(DashboardPanelBorder, 0);
                    Grid.SetColumnSpan(DashboardPanelBorder, 2);
                    DashboardPanelBorder.Padding = new Thickness(16);
                }
            }
            else
            {
                if (PrimaryContentRowDefinition != null)
                {
                    PrimaryContentRowDefinition.Height = new GridLength(1, GridUnitType.Star);
                }
                if (StackedOperationsRowDefinition != null)
                {
                    StackedOperationsRowDefinition.Height = new GridLength(0);
                }
                if (AuthColumnDefinition != null)
                {
                    AuthColumnDefinition.Width = new GridLength(2, GridUnitType.Star);
                    AuthColumnDefinition.MinWidth = 240;
                    AuthColumnDefinition.MaxWidth = 350;
                }
                if (OperationsColumnDefinition != null)
                {
                    OperationsColumnDefinition.Width = new GridLength(3, GridUnitType.Star);
                    OperationsColumnDefinition.MinWidth = 340;
                }
                if (AuthenticationPanelBorder != null)
                {
                    Grid.SetRow(AuthenticationPanelBorder, 0);
                    Grid.SetColumn(AuthenticationPanelBorder, 0);
                    Grid.SetColumnSpan(AuthenticationPanelBorder, 1);
                    AuthenticationPanelBorder.BorderThickness = new Thickness(0, 0, 1, 0);
                    AuthenticationPanelBorder.Padding = new Thickness(24);
                }
                if (AuthenticationHeaderLabel != null)
                {
                    AuthenticationHeaderLabel.Margin = new Thickness(0, 0, 0, 12);
                }
                if (ConnectionHeaderBar != null)
                {
                    ConnectionHeaderBar.Margin = new Thickness(0);
                }
                if (AuthenticationScrollViewer != null)
                {
                    AuthenticationScrollViewer.MaxHeight = double.PositiveInfinity;
                }
                if (DashboardPanelBorder != null)
                {
                    Grid.SetRow(DashboardPanelBorder, 0);
                    Grid.SetColumn(DashboardPanelBorder, 1);
                    Grid.SetColumnSpan(DashboardPanelBorder, 1);
                    DashboardPanelBorder.Padding = new Thickness(32);
                }
            }

            if (focusWasInsideAuthInputs && !viewModel.IsAuthenticationContentVisible)
            {
                FocusControl(btnToggleAuthPanel);
            }
            else if (focusedBeforeLayout is UIElement focusedElement &&
                     !ReferenceEquals(focusedElement, this) &&
                     IsControlFocusable(focusedElement) &&
                     !ReferenceEquals(Keyboard.FocusedElement, focusedElement))
            {
                FocusControl(focusedElement);
            }
        }

        private void UpdateNarrowAuthenticationChrome(MainViewModel viewModel, double viewportHeight = 0)
        {
            if (!viewModel.IsNarrowLayout)
            {
                return;
            }

            if (AuthenticationPanelBorder != null)
            {
                AuthenticationPanelBorder.Padding = viewModel.IsAuthenticationExpanded
                    ? new Thickness(16, 12, 16, 16)
                    : new Thickness(16, 10, 16, 10);
            }

            if (ConnectionHeaderBar != null)
            {
                ConnectionHeaderBar.Margin = viewModel.IsAuthenticationExpanded
                    ? new Thickness(0, 0, 0, 12)
                    : new Thickness(0);
            }

            if (AuthenticationScrollViewer != null)
            {
                double effectiveHeight = viewportHeight > 0 ? viewportHeight : (ActualHeight > 0 ? ActualHeight : Height);
                double maxAuthHeight = effectiveHeight > 0
                    ? Math.Max(160.0, Math.Min(260.0, effectiveHeight * 0.42))
                    : 220.0;
                AuthenticationScrollViewer.MaxHeight = maxAuthHeight;
            }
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
                _subscribedErrorInfo.ErrorsChanged += ViewModel_ErrorsChanged;
                _wasBusy = viewModel.IsBusy;
                _wasAuthContentVisible = viewModel.IsAuthenticationContentVisible;
                AttachViewModelHandlers(viewModel);
                SyncPasswordBoxFromViewModel(viewModel);
                if (IsLoaded)
                {
                    ApplyAdaptiveLayout(ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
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
        }

        private void DetachViewModelHandlers(MainViewModel viewModel)
        {
            viewModel.CloseBannerFocusRequested -= ViewModel_CloseBannerFocusRequested;
            viewModel.RequestCloseWindow -= ViewModel_RequestCloseWindow;
            viewModel.PropertyChanged -= ViewModel_PropertyChanged;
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
                nameof(MainViewModel.TargetCollation) => viewModel.HasTargetCollationError ? TargetCollationErrorText : null,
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

            if (e.PropertyName == nameof(MainViewModel.IsAuthenticationExpanded) ||
                e.PropertyName == nameof(MainViewModel.IsAuthenticationContentVisible))
            {
                HandleAuthenticationVisibilityChanged(viewModel);
            }

            if (e.PropertyName == nameof(MainViewModel.IsConnected))
            {
                HandleConnectionStateFocusTransition(viewModel);
            }

            if (e.PropertyName == nameof(MainViewModel.IsBusy))
            {
                HandleBusyFocusTransition(viewModel);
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

        private void HandleAuthenticationVisibilityChanged(MainViewModel viewModel)
        {
            UpdateNarrowAuthenticationChrome(viewModel);

            bool isNowVisible = viewModel.IsAuthenticationContentVisible;
            if (_wasAuthContentVisible && !isNowVisible)
            {
                bool focusWasInCollapsedAuth = AuthenticationScrollViewer != null && AuthenticationScrollViewer.IsKeyboardFocusWithin;
                if (focusWasInCollapsedAuth && !viewModel.IsBusy)
                {
                    FocusControl(viewModel.IsConnected ? (UIElement?)SelectDatabaseInput ?? btnToggleAuthPanel : btnToggleAuthPanel);
                }
            }

            _wasAuthContentVisible = isNowVisible;
        }

        private void HandleConnectionStateFocusTransition(MainViewModel viewModel)
        {
            if (viewModel.IsConnected || viewModel.IsBusy)
            {
                return;
            }

            var focused = Keyboard.FocusedElement as UIElement;
            bool focusLostFromDisconnect = ReferenceEquals(focused, btnCompactDisconnect) ||
                                           (OperationsScrollViewer != null && OperationsScrollViewer.IsKeyboardFocusWithin);
            if (!focusLostFromDisconnect)
            {
                return;
            }

            if (viewModel.IsNarrowLayout && !viewModel.IsAuthenticationExpanded)
            {
                FocusControl(btnToggleAuthPanel);
            }
            else
            {
                FocusControl(IsControlFocusable(btnConnect) ? btnConnect : ServerNameInput);
            }
        }

        private void HandleBusyFocusTransition(MainViewModel viewModel)
        {
            if (viewModel.IsBusy && !_wasBusy)
            {
                _wasBusy = true;
                _wasConnectedBeforeBusy = viewModel.IsConnected;

                IInputElement? currentFocused = Keyboard.FocusedElement;
                if (currentFocused != null &&
                    !ReferenceEquals(currentFocused, this) &&
                    !ReferenceEquals(currentFocused, btnCancel) &&
                    !ReferenceEquals(currentFocused, btnCancelConnect))
                {
                    _preBusyFocusedElement = currentFocused;
                }

                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() =>
                    {
                        if (!ReferenceEquals(DataContext, viewModel) || !viewModel.IsBusy || viewModel.IsCloseConfirmationVisible)
                        {
                            return;
                        }

                        var focusedNow = Keyboard.FocusedElement as UIElement;
                        bool needsHandoff = focusedNow == null ||
                                            ReferenceEquals(focusedNow, this) ||
                                            !IsControlFocusable(focusedNow);
                        if (!needsHandoff)
                        {
                            return;
                        }

                        Button? cancelTarget = viewModel.IsConnecting ? btnCancelConnect : btnCancel;
                        FocusControl(cancelTarget);
                    }));
            }
            else if (!viewModel.IsBusy && _wasBusy)
            {
                _wasBusy = false;
                bool connectedBeforeBusy = _wasConnectedBeforeBusy;
                IInputElement? savedPreBusyElement = _preBusyFocusedElement;
                _preBusyFocusedElement = null;

                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() =>
                    {
                        if (!ReferenceEquals(DataContext, viewModel) || viewModel.IsBusy || viewModel.IsCloseConfirmationVisible)
                        {
                            return;
                        }

                        var focusedNow = Keyboard.FocusedElement as UIElement;
                        if (focusedNow != null &&
                            !ReferenceEquals(focusedNow, this) &&
                            !ReferenceEquals(focusedNow, btnCancel) &&
                            !ReferenceEquals(focusedNow, btnCancelConnect) &&
                            IsControlFocusable(focusedNow))
                        {
                            return;
                        }

                        if (!connectedBeforeBusy && viewModel.IsConnected)
                        {
                            if (IsControlFocusable(SelectDatabaseInput))
                            {
                                FocusControl(SelectDatabaseInput);
                            }
                            else if (viewModel.IsNarrowLayout && !viewModel.IsAuthenticationExpanded)
                            {
                                FocusControl(btnToggleAuthPanel);
                            }
                            else
                            {
                                FocusControl(btnConnect);
                            }
                            return;
                        }

                        if (savedPreBusyElement is UIElement preBusyUi && IsControlFocusable(preBusyUi))
                        {
                            FocusControl(preBusyUi);
                            return;
                        }

                        if (viewModel.IsConnected)
                        {
                            FocusControl(IsControlFocusable(btnRunPreflightCheck) ? btnRunPreflightCheck : SelectDatabaseInput);
                        }
                        else if (viewModel.IsNarrowLayout && !viewModel.IsAuthenticationExpanded)
                        {
                            FocusControl(btnToggleAuthPanel);
                        }
                        else
                        {
                            FocusControl(IsControlFocusable(btnConnect) ? btnConnect : ServerNameInput);
                        }
                    }));
            }
        }

        private static bool IsControlFocusable(UIElement? element)
        {
            return element != null && element.IsVisible && element.IsEnabled && element.Focusable;
        }

        private void FocusControl(UIElement? target)
        {
            if (target == null)
            {
                return;
            }

            UpdateLayout();
            if (!target.IsVisible || !target.IsEnabled)
            {
                return;
            }

            if (!target.Focus())
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() =>
                    {
                        if (target.IsVisible && target.IsEnabled)
                        {
                            target.Focus();
                            Keyboard.Focus(target);
                        }
                    }));
            }
            else
            {
                Keyboard.Focus(target);
            }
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
            Loaded -= MainWindow_Loaded;
            SizeChanged -= MainWindow_SizeChanged;

            if (_editableCollationTextBox != null)
            {
                _editableCollationTextBox.TextChanged -= EditableCollationTextBox_TextChanged;
                _editableCollationTextBox = null;
            }

            if (_subscribedErrorInfo != null)
            {
                _subscribedErrorInfo.ErrorsChanged -= ViewModel_ErrorsChanged;
                _subscribedErrorInfo = null;
            }

            if (_subscribedViewModel != null)
            {
                DetachViewModelHandlers(_subscribedViewModel);
                _subscribedViewModel = null;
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
