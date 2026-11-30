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
        private MainViewModel? _subscribedViewModel;

        public MainWindow()
            : this((Application.Current as App)?.Logger)
        {
        }

        public MainWindow(LoggerService? logger)
        {
            InitializeComponent();
            DataContextChanged += OnMainWindowDataContextChanged;
            Loaded += OnMainWindowLoaded;

            var viewModel = new MainViewModel(logger: logger);
            DataContext = viewModel;
            AttachViewModel(viewModel);

            Closed += (s, e) =>
            {
                DetachViewModel();
                (DataContext as IDisposable)?.Dispose();
            };
        }

        private void OnMainWindowDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            AttachViewModel(e.NewValue as MainViewModel);
        }

        private void OnMainWindowLoaded(object sender, RoutedEventArgs e)
        {
            EnsureNonNullKeyboardFocus();
        }

        private void AttachViewModel(MainViewModel? viewModel)
        {
            if (ReferenceEquals(_subscribedViewModel, viewModel))
            {
                return;
            }

            DetachViewModel();
            _subscribedViewModel = viewModel;
            if (_subscribedViewModel != null)
            {
                _subscribedViewModel.FocusRequested += OnViewModelFocusRequested;
                _subscribedViewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
        }

        private void DetachViewModel()
        {
            if (_subscribedViewModel != null)
            {
                _subscribedViewModel.FocusRequested -= OnViewModelFocusRequested;
                _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
                _subscribedViewModel = null;
            }
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is MainViewModel vm &&
                e.PropertyName == nameof(MainViewModel.IsBusy) &&
                !vm.IsBusy)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (Keyboard.FocusedElement == null ||
                        ReferenceEquals(Keyboard.FocusedElement, btnCancel) ||
                        ReferenceEquals(Keyboard.FocusedElement, btnCancelConnect) ||
                        (Keyboard.FocusedElement is UIElement focusedElement && (!focusedElement.IsVisible || !focusedElement.IsEnabled)))
                    {
                        MoveFocusToControl(vm.IsConnected ? (Control)SelectDatabaseInput : btnConnect);
                    }
                }));
            }
        }

        private void OnViewModelFocusRequested(FocusTarget target)
        {
            if (Dispatcher.CheckAccess())
            {
                ApplyFocusTarget(target);
            }
            else
            {
                Dispatcher.Invoke(() => ApplyFocusTarget(target));
            }
        }

        public void ApplyFocusTarget(FocusTarget target)
        {
            Control targetControl = target switch
            {
                FocusTarget.CancelConnectButton => btnCancelConnect,
                FocusTarget.SelectDatabaseInput => SelectDatabaseInput,
                _ => btnConnect
            };

            MoveFocusToControl(targetControl);
        }

        public void EnsureNonNullKeyboardFocus()
        {
            if (Keyboard.FocusedElement is UIElement current && current.IsVisible && current.IsEnabled)
            {
                return;
            }

            if (btnErrorDetails.IsVisible && btnErrorDetails.IsEnabled)
            {
                MoveFocusToControl(btnErrorDetails);
            }
            else if ((DataContext as MainViewModel)?.IsConnecting == true)
            {
                MoveFocusToControl(btnCancelConnect);
            }
            else if ((DataContext as MainViewModel)?.IsConnected == true)
            {
                MoveFocusToControl(SelectDatabaseInput);
            }
            else if (ServerNameInput.IsVisible && ServerNameInput.IsEnabled)
            {
                MoveFocusToControl(ServerNameInput);
            }
            else
            {
                MoveFocusToControl(btnConnect);
            }
        }

        private void MoveFocusToControl(Control? control)
        {
            if (control == null)
            {
                return;
            }

            CommandManager.InvalidateRequerySuggested();
            UpdateLayout();

            if (control.IsVisible && control.IsEnabled)
            {
                control.Focus();
                Keyboard.Focus(control);
            }

            if (!ReferenceEquals(Keyboard.FocusedElement, control))
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    CommandManager.InvalidateRequerySuggested();
                    UpdateLayout();
                    if (control.IsVisible && control.IsEnabled)
                    {
                        control.Focus();
                        Keyboard.Focus(control);
                    }
                }));
            }
        }

        private void PasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (this.DataContext is ViewModels.MainViewModel viewModel)
            {
                viewModel.Password = ((System.Windows.Controls.PasswordBox)sender).Password;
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
