using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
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
        private INotifyPropertyChanged? _subscribedViewModel;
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
                _subscribedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
                _subscribedViewModel = null;
            }

            _wasBusy = false;
            _preBusyFocusedElement = null;
            _busyFocusVersion++;

            if (e.NewValue is MainViewModel viewModel)
            {
                _subscribedViewModel = viewModel;
                _wasBusy = viewModel.IsBusy;
                _subscribedViewModel.PropertyChanged += ViewModel_PropertyChanged;
                SyncPasswordBoxFromViewModel(viewModel);
                if (viewModel.IsBusy)
                {
                    FocusActiveCancelButton(viewModel, _busyFocusVersion);
                }
            }
        }

        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            if (_subscribedViewModel != null)
            {
                _subscribedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
                _subscribedViewModel = null;
            }

            _preBusyFocusedElement = null;
            _busyFocusVersion++;

            (DataContext as IDisposable)?.Dispose();
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is MainViewModel viewModel)
            {
                if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(MainViewModel.Password))
                {
                    SyncPasswordBoxFromViewModel(viewModel);
                }

                if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(MainViewModel.IsBusy))
                {
                    HandleBusyFocusTransition(viewModel);
                }
            }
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
                }
            }
        }
    }
}
