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
        private IInputElement? _preCloseBannerFocusedElement;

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

            _preCloseBannerFocusedElement = null;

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

            if (e.PropertyName == nameof(MainViewModel.IsPendingSafeExit) &&
                viewModel.IsPendingSafeExit &&
                viewModel.IsCloseConfirmationVisible)
            {
                FocusCloseProtectionBanner();
            }

            if (viewModel.IsCloseConfirmationVisible &&
                (e.PropertyName == nameof(MainViewModel.IsCloseConfirmationVisible) ||
                 e.PropertyName == nameof(MainViewModel.IsPendingSafeExit) ||
                 e.PropertyName == nameof(MainViewModel.CloseBannerMessage)))
            {
                RaiseCloseBannerLiveRegionChanged();
            }
            else if (e.PropertyName == nameof(MainViewModel.IsCloseConfirmationVisible) &&
                     !viewModel.IsCloseConfirmationVisible)
            {
                RestoreFocusAfterCloseBannerDismissed();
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

            bool wasBannerVisible = viewModel.IsCloseConfirmationVisible;
            IInputElement? previouslyFocused = Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(this);
            if (!wasBannerVisible)
            {
                CapturePreCloseBannerFocus(previouslyFocused);
            }

            if (!viewModel.TryRequestClose())
            {
                e.Cancel = true;
                RaiseCloseBannerLiveRegionChanged();
                if (viewModel.IsPendingSafeExit)
                {
                    FocusCloseProtectionBanner();
                }
                else
                {
                    FocusKeepRunningButton();
                }
            }
            else
            {
                _preCloseBannerFocusedElement = null;
            }
        }

        private void ViewModel_CloseBannerFocusRequested(object? sender, EventArgs e)
        {
            if (_preCloseBannerFocusedElement == null)
            {
                CapturePreCloseBannerFocus(Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(this));
            }

            RaiseCloseBannerLiveRegionChanged();
            FocusKeepRunningButton();
        }

        private void CapturePreCloseBannerFocus(IInputElement? focusedElement)
        {
            if (focusedElement != null &&
                !ReferenceEquals(focusedElement, this) &&
                !IsElementInsideCloseBanner(focusedElement))
            {
                _preCloseBannerFocusedElement = focusedElement;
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
                        if (DataContext is MainViewModel vm &&
                            vm.IsCloseConfirmationVisible &&
                            !vm.IsPendingSafeExit &&
                            btnKeepRunning != null)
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

        private void FocusCloseProtectionBanner()
        {
            if (CloseProtectionBanner == null)
            {
                return;
            }

            UpdateLayout();
            if (!CloseProtectionBanner.Focus())
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() =>
                    {
                        if (DataContext is MainViewModel vm &&
                            vm.IsCloseConfirmationVisible &&
                            vm.IsPendingSafeExit &&
                            CloseProtectionBanner != null)
                        {
                            CloseProtectionBanner.Focus();
                            Keyboard.Focus(CloseProtectionBanner);
                        }
                    }));
            }
            else
            {
                Keyboard.Focus(CloseProtectionBanner);
            }
        }

        private void RestoreFocusAfterCloseBannerDismissed()
        {
            IInputElement? savedTarget = _preCloseBannerFocusedElement;
            _preCloseBannerFocusedElement = null;

            UpdateLayout();

            IInputElement targetToFocus = CanReceiveKeyboardFocus(savedTarget)
                ? savedTarget!
                : ResolveCloseBannerFallbackFocusTarget();

            FocusElement(targetToFocus);
        }

        private IInputElement ResolveCloseBannerFallbackFocusTarget()
        {
            UIElement?[] candidates =
            {
                btnCancel,
                btnCancelConnect,
                btnProcessCollationChange,
                btnRunPreflightCheck,
                SelectDatabaseInput,
                btnRefreshDatabases,
                btnErrorDetails,
                btnConnect,
                ServerNameInput,
                btnOpenLog
            };

            foreach (UIElement? candidate in candidates)
            {
                if (CanReceiveKeyboardFocus(candidate))
                {
                    return candidate!;
                }
            }

            return this;
        }

        private bool CanReceiveKeyboardFocus(IInputElement? element)
        {
            if (element == null || IsElementInsideCloseBanner(element))
            {
                return false;
            }

            if (ReferenceEquals(element, this))
            {
                return IsVisible && IsEnabled;
            }

            if (element is UIElement uiElement)
            {
                return uiElement.Focusable && uiElement.IsEnabled && uiElement.IsVisible;
            }

            if (element is ContentElement contentElement)
            {
                return contentElement.Focusable && contentElement.IsEnabled;
            }

            return false;
        }

        private bool IsElementInsideCloseBanner(IInputElement? element)
        {
            if (element == null || CloseProtectionBanner == null)
            {
                return false;
            }

            if (ReferenceEquals(element, CloseProtectionBanner))
            {
                return true;
            }

            DependencyObject? current = element as DependencyObject;
            while (current != null)
            {
                if (ReferenceEquals(current, CloseProtectionBanner))
                {
                    return true;
                }

                current = LogicalTreeHelper.GetParent(current)
                    ?? (current is Visual || current is System.Windows.Media.Media3D.Visual3D
                        ? VisualTreeHelper.GetParent(current)
                        : null);
            }

            return false;
        }

        private void FocusElement(IInputElement target)
        {
            bool focused = target is UIElement uiElement
                ? uiElement.Focus()
                : (target is ContentElement contentElement && contentElement.Focus());

            if (!focused && !ReferenceEquals(target, this))
            {
                Dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() =>
                    {
                        if (DataContext is MainViewModel vm && vm.IsCloseConfirmationVisible)
                        {
                            return;
                        }

                        UpdateLayout();
                        IInputElement effectiveTarget = CanReceiveKeyboardFocus(target)
                            ? target
                            : ResolveCloseBannerFallbackFocusTarget();

                        if (effectiveTarget is UIElement deferredUi)
                        {
                            deferredUi.Focus();
                        }
                        else if (effectiveTarget is ContentElement deferredContent)
                        {
                            deferredContent.Focus();
                        }

                        Keyboard.Focus(effectiveTarget);
                    }));
            }
            else
            {
                Keyboard.Focus(target);
            }
        }

        private async void MainWindow_Closed(object? sender, EventArgs e)
        {
            if (_editableCollationTextBox != null)
            {
                _editableCollationTextBox.TextChanged -= EditableCollationTextBox_TextChanged;
                _editableCollationTextBox = null;
            }

            _preCloseBannerFocusedElement = null;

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
