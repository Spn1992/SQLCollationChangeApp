using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CollationModifier.Services;
using CollationModifier.ViewModels;

namespace CollationModifier
{
    public partial class MainWindow : Window
    {
        private bool _isSyncingPassword;
        private bool _isSyncingCollationInput;
        private TextBox? _editableCollationTextBox;
        private INotifyPropertyChanged? _subscribedViewModel;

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
                _subscribedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
                _subscribedViewModel = null;
            }

            if (e.NewValue is MainViewModel viewModel)
            {
                _subscribedViewModel = viewModel;
                _subscribedViewModel.PropertyChanged += ViewModel_PropertyChanged;
                SyncPasswordBoxFromViewModel(viewModel);
            }
        }

        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            if (_editableCollationTextBox != null)
            {
                _editableCollationTextBox.TextChanged -= EditableCollationTextBox_TextChanged;
                _editableCollationTextBox = null;
            }

            if (_subscribedViewModel != null)
            {
                _subscribedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
                _subscribedViewModel = null;
            }

            (DataContext as IDisposable)?.Dispose();
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is MainViewModel viewModel &&
                (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(MainViewModel.Password)))
            {
                SyncPasswordBoxFromViewModel(viewModel);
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
