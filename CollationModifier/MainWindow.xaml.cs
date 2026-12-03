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
        private DependencyPropertyDescriptor? _targetCollationTemplateDescriptor;
        private bool _isClosed;
        private bool _hasCachedTargetCollationAutomationProperties;
        private string? _cachedTargetCollationName;
        private UIElement? _cachedTargetCollationLabeledBy;
        private string? _cachedTargetCollationHelpText;

        public MainWindow()
            : this((Application.Current as App)?.Logger)
        {
        }

        public MainWindow(LoggerService? logger)
        {
            InitializeComponent();
            CacheTargetCollationInputAutomationProperties();
            RegisterTargetCollationTemplateObserver();
            (DataContext as IDisposable)?.Dispose();
            DataContextChanged += MainWindow_DataContextChanged;
            DataContext = new MainViewModel(logger: logger);
            AttachViewModel(DataContext as MainViewModel);
            Closing += MainWindow_Closing;
            Closed += MainWindow_Closed;
        }

        private void RegisterTargetCollationTemplateObserver()
        {
            if (TargetCollationInput != null)
            {
                _targetCollationTemplateDescriptor = DependencyPropertyDescriptor.FromProperty(Control.TemplateProperty, typeof(ComboBox));
                _targetCollationTemplateDescriptor?.AddValueChanged(TargetCollationInput, TargetCollationInput_TemplateChanged);
            }
        }

        private void MainWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue is MainViewModel oldViewModel && !ReferenceEquals(oldViewModel, _subscribedViewModel))
            {
                DetachViewModelHandlers(oldViewModel);
            }

            AttachViewModel(e.NewValue as MainViewModel);
        }

        private void AttachViewModel(MainViewModel? viewModel)
        {
            if (ReferenceEquals(_subscribedViewModel, viewModel))
            {
                return;
            }

            if (_subscribedViewModel != null)
            {
                DetachViewModelHandlers(_subscribedViewModel);
                _subscribedViewModel = null;
            }

            if (viewModel != null)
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

            bool isAllProperties = string.IsNullOrEmpty(e.PropertyName);

            if (isAllProperties || e.PropertyName == nameof(MainViewModel.Password))
            {
                if (Dispatcher.CheckAccess())
                {
                    SyncPasswordBoxFromViewModel(viewModel);
                }
                else
                {
                    Dispatcher.BeginInvoke(new Action(() => SyncPasswordBoxFromViewModel(viewModel)));
                }
            }

            if (isAllProperties || e.PropertyName == nameof(MainViewModel.StatusMessage))
            {
                if (Dispatcher.CheckAccess())
                {
                    RaiseStatusLiveRegionChanged();
                }
                else
                {
                    Dispatcher.BeginInvoke(new Action(RaiseStatusLiveRegionChanged));
                }
            }

            if (isAllProperties || e.PropertyName == nameof(MainViewModel.CurrentPreflightReport))
            {
                QueuePreflightLiveRegionAnnouncement(viewModel);
            }

            if (viewModel.IsCloseConfirmationVisible &&
                (isAllProperties ||
                 e.PropertyName == nameof(MainViewModel.IsCloseConfirmationVisible) ||
                 e.PropertyName == nameof(MainViewModel.IsPendingSafeExit) ||
                 e.PropertyName == nameof(MainViewModel.CloseBannerMessage)))
            {
                if (Dispatcher.CheckAccess())
                {
                    RaiseCloseBannerLiveRegionChanged();
                }
                else
                {
                    Dispatcher.BeginInvoke(new Action(RaiseCloseBannerLiveRegionChanged));
                }
            }
        }

        private void QueuePreflightLiveRegionAnnouncement(MainViewModel viewModel)
        {
            if (_isClosed || viewModel.CurrentPreflightReport == null)
            {
                return;
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_isClosed ||
                    !ReferenceEquals(DataContext, viewModel) ||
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
            if (_isClosed || _isSyncingPassword || PasswordBoxInput == null)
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

        private void RaiseStatusLiveRegionChanged()
        {
            if (_isClosed || !IsLoaded || StatusTextBlock == null)
            {
                return;
            }

            var peer = UIElementAutomationPeer.FromElement(StatusTextBlock)
                ?? UIElementAutomationPeer.CreatePeerForElement(StatusTextBlock);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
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
            if (_isClosed)
            {
                return;
            }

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
            _isClosed = true;
            Closing -= MainWindow_Closing;
            Closed -= MainWindow_Closed;
            DataContextChanged -= MainWindow_DataContextChanged;

            if (_editableCollationTextBox != null)
            {
                _editableCollationTextBox.TextChanged -= EditableCollationTextBox_TextChanged;
                _editableCollationTextBox = null;
            }

            if (_targetCollationTemplateDescriptor != null && TargetCollationInput != null)
            {
                _targetCollationTemplateDescriptor.RemoveValueChanged(TargetCollationInput, TargetCollationInput_TemplateChanged);
                _targetCollationTemplateDescriptor = null;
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

        private void TargetCollationInput_TemplateChanged(object? sender, EventArgs e)
        {
            SyncTargetCollationInputAutomationProperties();
        }

        private void TargetCollationInput_Loaded(object sender, RoutedEventArgs e)
        {
            SyncTargetCollationInputAutomationProperties();
        }

        private void CacheTargetCollationInputAutomationProperties()
        {
            if (TargetCollationInput == null)
            {
                return;
            }

            string name = AutomationProperties.GetName(TargetCollationInput);
            UIElement? labeledBy = AutomationProperties.GetLabeledBy(TargetCollationInput);
            string helpText = AutomationProperties.GetHelpText(TargetCollationInput);

            if (!_hasCachedTargetCollationAutomationProperties)
            {
                _cachedTargetCollationName = name;
                _cachedTargetCollationLabeledBy = labeledBy ?? TargetCollationLabel;
                _cachedTargetCollationHelpText = helpText;
                _hasCachedTargetCollationAutomationProperties = true;
            }
            else
            {
                if (!string.IsNullOrEmpty(name))
                {
                    _cachedTargetCollationName = name;
                }
                if (labeledBy != null)
                {
                    _cachedTargetCollationLabeledBy = labeledBy;
                }
                if (!string.IsNullOrEmpty(helpText))
                {
                    _cachedTargetCollationHelpText = helpText;
                }
            }
        }

        private void SyncTargetCollationInputAutomationProperties()
        {
            if (TargetCollationInput == null)
            {
                return;
            }

            CacheTargetCollationInputAutomationProperties();

            TargetCollationInput?.ApplyTemplate();
            if (TargetCollationInput?.Template != null)
            {
                var textBox = TargetCollationInput.Template.FindName("PART_EditableTextBox", TargetCollationInput) as TextBox;
                if (textBox != null)
                {
                    AutomationProperties.SetName(textBox, _cachedTargetCollationName ?? string.Empty);
                    AutomationProperties.SetLabeledBy(textBox, _cachedTargetCollationLabeledBy);
                    AutomationProperties.SetHelpText(textBox, _cachedTargetCollationHelpText ?? string.Empty);
                    AutomationProperties.SetIsRequiredForForm(textBox, AutomationProperties.GetIsRequiredForForm(TargetCollationInput));

                    TargetCollationInput.ClearValue(AutomationProperties.NameProperty);
                    TargetCollationInput.ClearValue(AutomationProperties.LabeledByProperty);
                    TargetCollationInput.ClearValue(AutomationProperties.HelpTextProperty);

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

    public class RawViewTextBlock : TextBlock
    {
        public RawViewTextBlock()
        {
            SetResourceReference(StyleProperty, typeof(TextBlock));
        }

        protected override AutomationPeer OnCreateAutomationPeer()
        {
            return new RawViewTextBlockAutomationPeer(this);
        }

        private sealed class RawViewTextBlockAutomationPeer : TextBlockAutomationPeer
        {
            public RawViewTextBlockAutomationPeer(RawViewTextBlock owner)
                : base(owner)
            {
            }

            protected override bool IsControlElementCore() => false;

            protected override bool IsContentElementCore() => false;
        }
    }
}

namespace CollationModifier.Controls
{
    public class TextBlock : CollationModifier.RawViewTextBlock
    {
    }
}
