using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using CollationModifier.Services;
using CollationModifier.ViewModels;

namespace CollationModifier
{
    public partial class MainWindow : Window
    {
        private bool _isSyncingPassword;
        private MainViewModel? _attachedViewModel;
        private INotifyDataErrorInfo? _subscribedErrorInfo;
        private TextBox? _editableCollationTextBox;
        private bool _preserveEditableStateOnReset;
        private bool _isRestoringEditableState;
        private string _pendingPreservedText = string.Empty;
        private int _pendingSelectionStart;
        private int _pendingSelectionLength;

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
            AttachViewModel(DataContext as MainViewModel);
            Closing += MainWindow_Closing;
            Closed += MainWindow_Closed;
        }

        private void MainWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            AttachViewModel(e.NewValue as MainViewModel);
        }

        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            DetachEditableCollationTextBox();
            AttachViewModel(null);
            (DataContext as IDisposable)?.Dispose();
        }

        private void AttachViewModel(MainViewModel? viewModel)
        {
            if (ReferenceEquals(_attachedViewModel, viewModel))
            {
                return;
            }

            if (_attachedViewModel != null)
            {
                _attachedViewModel.UpdatingFilteredCollations -= OnViewModelUpdatingFilteredCollations;
                _attachedViewModel.UpdatedFilteredCollations -= OnViewModelUpdatedFilteredCollations;
                _attachedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            }

            if (_subscribedErrorInfo != null)
            {
                _subscribedErrorInfo.ErrorsChanged -= ViewModel_ErrorsChanged;
                _subscribedErrorInfo = null;
            }

            _attachedViewModel = viewModel;

            if (_attachedViewModel != null)
            {
                _attachedViewModel.UpdatingFilteredCollations += OnViewModelUpdatingFilteredCollations;
                _attachedViewModel.UpdatedFilteredCollations += OnViewModelUpdatedFilteredCollations;
                _attachedViewModel.PropertyChanged += ViewModel_PropertyChanged;
                _subscribedErrorInfo = _attachedViewModel;
                _subscribedErrorInfo.ErrorsChanged += ViewModel_ErrorsChanged;
                SyncPasswordBoxFromViewModel(_attachedViewModel);
                if (_attachedViewModel.CurrentPreflightReport != null)
                {
                    QueuePreflightLiveRegionAnnouncement(_attachedViewModel);
                }
            }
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

            if (_editableCollationTextBox != null &&
                TargetCollationInput != null &&
                (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(MainViewModel.CollationValidationMessage)))
            {
                AutomationProperties.SetHelpText(
                    _editableCollationTextBox,
                    AutomationProperties.GetHelpText(TargetCollationInput));
            }

            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(MainViewModel.CurrentPreflightReport))
            {
                if (viewModel.CurrentPreflightReport != null)
                {
                    QueuePreflightLiveRegionAnnouncement(viewModel);
                }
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
            if (DataContext is MainViewModel viewModel && viewModel.IsBusy && !viewModel.CanCloseWindow())
            {
                e.Cancel = true;
            }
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
                    AttachEditableCollationTextBox(textBox);
                }
            }
        }

        private void AttachEditableCollationTextBox(TextBox textBox)
        {
            if (ReferenceEquals(_editableCollationTextBox, textBox))
            {
                return;
            }

            DetachEditableCollationTextBox();
            _editableCollationTextBox = textBox;
            _editableCollationTextBox.TextChanged += EditableCollationTextBox_TextChanged;
        }

        private void DetachEditableCollationTextBox()
        {
            if (_editableCollationTextBox != null)
            {
                _editableCollationTextBox.TextChanged -= EditableCollationTextBox_TextChanged;
                _editableCollationTextBox = null;
            }
        }

        private void EditableCollationTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isRestoringEditableState || sender is not TextBox textBox || !textBox.IsKeyboardFocusWithin)
            {
                return;
            }

            var (clampedStart, clampedLength) = MainViewModel.ClampEditableSelection(
                textBox.Text,
                textBox.SelectionStart,
                textBox.SelectionLength);

            _pendingPreservedText = textBox.Text ?? string.Empty;
            _pendingSelectionStart = clampedStart;
            _pendingSelectionLength = clampedLength;

            if (_attachedViewModel != null && TargetCollationInput != null)
            {
                string trimmed = _pendingPreservedText.Trim();
                if (trimmed.Length > 0 && _attachedViewModel.FilteredCollations.Count > 0)
                {
                    bool isSingleExactMatch = _attachedViewModel.FilteredCollations.Count == 1 &&
                        string.Equals(_attachedViewModel.FilteredCollations[0], trimmed, StringComparison.OrdinalIgnoreCase);
                    if (!isSingleExactMatch && !TargetCollationInput.IsDropDownOpen)
                    {
                        TargetCollationInput.IsDropDownOpen = true;
                        RestoreEditableTextBoxState(textBox, TargetCollationInput, _pendingPreservedText, _pendingSelectionStart, _pendingSelectionLength);
                    }
                }
            }
        }

        private void OnViewModelUpdatingFilteredCollations(object? sender, EventArgs e)
        {
            if (_isRestoringEditableState || _editableCollationTextBox == null || !_editableCollationTextBox.IsKeyboardFocusWithin)
            {
                return;
            }

            string currentText = _editableCollationTextBox.Text ?? string.Empty;
            var (clampedStart, clampedLength) = MainViewModel.ClampEditableSelection(
                currentText,
                _editableCollationTextBox.SelectionStart,
                _editableCollationTextBox.SelectionLength);

            _pendingPreservedText = currentText;
            _pendingSelectionStart = clampedStart;
            _pendingSelectionLength = clampedLength;
            _preserveEditableStateOnReset = true;
        }

        private void OnViewModelUpdatedFilteredCollations(object? sender, EventArgs e)
        {
            if (!_preserveEditableStateOnReset || _editableCollationTextBox == null || TargetCollationInput == null)
            {
                return;
            }

            _preserveEditableStateOnReset = false;
            RestoreEditableTextBoxState(
                _editableCollationTextBox,
                TargetCollationInput,
                _pendingPreservedText,
                _pendingSelectionStart,
                _pendingSelectionLength);
        }

        private void RestoreEditableTextBoxState(
            TextBox textBox,
            ComboBox comboBox,
            string desiredText,
            int desiredSelectionStart,
            int desiredSelectionLength)
        {
            _isRestoringEditableState = true;
            try
            {
                if (!string.Equals(comboBox.Text, desiredText, StringComparison.Ordinal))
                {
                    comboBox.Text = desiredText;
                }

                if (!string.Equals(textBox.Text, desiredText, StringComparison.Ordinal))
                {
                    textBox.Text = desiredText;
                }

                var (clampedStart, clampedLength) = MainViewModel.ClampEditableSelection(
                    desiredText,
                    desiredSelectionStart,
                    desiredSelectionLength);

                if (textBox.SelectionStart != clampedStart || textBox.SelectionLength != clampedLength)
                {
                    textBox.Select(clampedStart, clampedLength);
                }
            }
            finally
            {
                _isRestoringEditableState = false;
            }
        }

        private void TargetCollationInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isRestoringEditableState || _preserveEditableStateOnReset || TargetCollationInput == null)
            {
                return;
            }

            if (TargetCollationInput.SelectedItem is string selectedCollation && !string.IsNullOrEmpty(selectedCollation))
            {
                if (_attachedViewModel != null &&
                    !string.Equals(_attachedViewModel.TargetCollation, selectedCollation, StringComparison.Ordinal))
                {
                    _attachedViewModel.TargetCollation = selectedCollation;
                }

                if (_editableCollationTextBox != null && _editableCollationTextBox.IsKeyboardFocusWithin)
                {
                    RestoreEditableTextBoxState(
                        _editableCollationTextBox,
                        TargetCollationInput,
                        selectedCollation,
                        selectedCollation.Length,
                        0);
                }
            }
        }
    }
}
