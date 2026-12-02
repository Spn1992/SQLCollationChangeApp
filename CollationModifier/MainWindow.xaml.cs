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
        private MainViewModel? _subscribedViewModel;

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

            if (e.NewValue is MainViewModel viewModel)
            {
                _subscribedViewModel = viewModel;
                AttachViewModelHandlers(viewModel);
                SyncPasswordBoxFromViewModel(viewModel);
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

            if (viewModel.IsCloseConfirmationVisible &&
                (e.PropertyName == nameof(MainViewModel.IsCloseConfirmationVisible) ||
                 e.PropertyName == nameof(MainViewModel.IsPendingSafeExit) ||
                 e.PropertyName == nameof(MainViewModel.CloseBannerMessage)))
            {
                RaiseCloseBannerLiveRegionChanged();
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
                }
            }
        }
    }
}
