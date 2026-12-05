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
        private IInputElement? _elementFocusedBeforeCloseBanner;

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
            PreviewKeyDown += MainWindow_PreviewKeyDown;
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

            if (e.NewValue is MainViewModel viewModel)
            {
                _subscribedViewModel = viewModel;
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
        }

        private void DetachViewModelHandlers(MainViewModel viewModel)
        {
            viewModel.CloseBannerFocusRequested -= ViewModel_CloseBannerFocusRequested;
            viewModel.RequestCloseWindow -= ViewModel_RequestCloseWindow;
            viewModel.PropertyChanged -= ViewModel_PropertyChanged;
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

            if (e.PropertyName == nameof(MainViewModel.IsCloseConfirmationVisible))
            {
                if (viewModel.IsCloseConfirmationVisible)
                {
                    RaiseCloseBannerLiveRegionChanged();
                }
                else if (!viewModel.IsPendingSafeExit)
                {
                    RestoreFocusAfterCloseBanner();
                }
            }
            else if (viewModel.IsCloseConfirmationVisible &&
                (e.PropertyName == nameof(MainViewModel.IsPendingSafeExit) ||
                 e.PropertyName == nameof(MainViewModel.IsCancelling) ||
                 e.PropertyName == nameof(MainViewModel.CloseBannerMessage) ||
                 e.PropertyName == nameof(MainViewModel.CloseBannerBadgeText)))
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

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (DataContext is not MainViewModel viewModel || !viewModel.CanInteractWithCloseBanner)
            {
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (viewModel.KeepRunningCommand.CanExecute(null))
                {
                    viewModel.KeepRunningCommand.Execute(null);
                    e.Handled = true;
                }
                return;
            }

            if (e.Key == Key.Tab && CloseProtectionBanner != null && CloseProtectionBanner.IsVisible && !CloseProtectionBanner.IsKeyboardFocusWithin)
            {
                CapturePriorFocusBeforeCloseBanner();
                bool shiftPressed = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                var targetButton = shiftPressed && btnCancelAndExitSafely != null && btnCancelAndExitSafely.IsVisible && btnCancelAndExitSafely.IsEnabled
                    ? btnCancelAndExitSafely
                    : btnKeepRunning;
                if (targetButton != null && targetButton.IsVisible && targetButton.IsEnabled)
                {
                    targetButton.Focus();
                    Keyboard.Focus(targetButton);
                    e.Handled = true;
                }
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

            CapturePriorFocusBeforeCloseBanner();
            if (!viewModel.TryRequestClose())
            {
                e.Cancel = true;
                RaiseCloseBannerLiveRegionChanged();
                if (viewModel.CanInteractWithCloseBanner)
                {
                    FocusKeepRunningButton();
                }
            }
            else
            {
                _elementFocusedBeforeCloseBanner = null;
            }
        }

        private void ViewModel_CloseBannerFocusRequested(object? sender, EventArgs e)
        {
            RaiseCloseBannerLiveRegionChanged();
            if (DataContext is MainViewModel viewModel && viewModel.CanInteractWithCloseBanner)
            {
                FocusKeepRunningButton();
            }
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

        private void CapturePriorFocusBeforeCloseBanner()
        {
            var focusedElement = Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(this);
            if (focusedElement != null && !IsElementInsideCloseBanner(focusedElement as DependencyObject))
            {
                _elementFocusedBeforeCloseBanner = focusedElement;
            }
        }

        private bool IsElementInsideCloseBanner(DependencyObject? element)
        {
            if (CloseProtectionBanner == null || element == null)
            {
                return false;
            }

            DependencyObject? current = element;
            while (current != null)
            {
                if (ReferenceEquals(current, CloseProtectionBanner))
                {
                    return true;
                }

                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }

            return false;
        }

        private void FocusKeepRunningButton()
        {
            if (btnKeepRunning == null)
            {
                return;
            }

            CapturePriorFocusBeforeCloseBanner();
            UpdateLayout();
            if (!btnKeepRunning.Focus())
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() =>
                    {
                        if (DataContext is MainViewModel vm && vm.CanInteractWithCloseBanner && btnKeepRunning.IsVisible && btnKeepRunning.IsEnabled)
                        {
                            btnKeepRunning.Focus();
                            Keyboard.Focus(btnKeepRunning);
                        }
                    }));
            }
            else
            {
                Keyboard.Focus(btnKeepRunning);
            }
        }

        private void RestoreFocusAfterCloseBanner()
        {
            var target = _elementFocusedBeforeCloseBanner;
            _elementFocusedBeforeCloseBanner = null;

            if (!IsLoaded || !IsVisible)
            {
                return;
            }

            UpdateLayout();
            if (TryFocusInputElement(target) || TryFocusFallbackControl())
            {
                return;
            }

            Dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                new Action(() =>
                {
                    if (!IsLoaded || !IsVisible)
                    {
                        return;
                    }

                    if (!TryFocusInputElement(target))
                    {
                        TryFocusFallbackControl();
                    }
                }));
        }

        private static bool TryFocusInputElement(IInputElement? target)
        {
            if (target is UIElement uiElement && uiElement.IsVisible && uiElement.IsEnabled && uiElement.Focusable)
            {
                bool focused = uiElement.Focus();
                Keyboard.Focus(uiElement);
                return focused || uiElement.IsKeyboardFocused;
            }

            if (target is ContentElement contentElement && contentElement.IsEnabled && contentElement.Focusable)
            {
                bool focused = contentElement.Focus();
                Keyboard.Focus(contentElement);
                return focused || contentElement.IsKeyboardFocused;
            }

            return false;
        }

        private bool TryFocusFallbackControl()
        {
            UIElement?[] candidates =
            {
                btnCancel,
                btnRunPreflightCheck,
                btnProcessCollationChange,
                SelectDatabaseInput,
                btnConnect,
                btnOpenLog
            };

            foreach (var candidate in candidates)
            {
                if (candidate != null && candidate.IsVisible && candidate.IsEnabled && candidate.Focusable)
                {
                    bool focused = candidate.Focus();
                    Keyboard.Focus(candidate);
                    return focused || candidate.IsKeyboardFocused;
                }
            }

            return false;
        }

        private async void MainWindow_Closed(object? sender, EventArgs e)
        {
            PreviewKeyDown -= MainWindow_PreviewKeyDown;
            if (_editableCollationTextBox != null)
            {
                _editableCollationTextBox.TextChanged -= EditableCollationTextBox_TextChanged;
                _editableCollationTextBox = null;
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
