using System;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Threading;
using CollationModifier.Services;

namespace CollationModifier
{
    public partial class ErrorDetailsWindow : Window
    {
        public static readonly TimeSpan CopyConfirmationDisplayDuration = TimeSpan.FromSeconds(3);

        private DispatcherTimer? _copyStatusTimer;

        public ErrorDetailsWindow()
        {
            InitializeComponent();
            Closed += ErrorDetailsWindow_Closed;
        }

        public ErrorDetailsWindow(string errorDetails) : this()
        {
            txtErrorDetails.Text = GlobalExceptionHandler.SanitizeExceptionMessage(errorDetails);
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(GlobalExceptionHandler.SanitizeExceptionMessage(txtErrorDetails.Text));
                ShowCopiedConfirmationWithAutoDismiss();
            }
            catch (Exception ex)
            {
                string errorMessage = $"Could not copy to clipboard: {GlobalExceptionHandler.SanitizeExceptionMessage(ex.Message)}";
                if (IsLoaded)
                {
                    MessageBox.Show(this, errorMessage, "Clipboard Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    MessageBox.Show(errorMessage, "Clipboard Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        private void ShowCopiedConfirmationWithAutoDismiss()
        {
            lblCopiedStatus.Visibility = Visibility.Visible;
            var peer = UIElementAutomationPeer.FromElement(lblCopiedStatus) ?? UIElementAutomationPeer.CreatePeerForElement(lblCopiedStatus);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

            if (_copyStatusTimer == null)
            {
                _copyStatusTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
                {
                    Interval = CopyConfirmationDisplayDuration
                };
                _copyStatusTimer.Tick += CopyStatusTimer_Tick;
            }
            else
            {
                _copyStatusTimer.Stop();
                _copyStatusTimer.Interval = CopyConfirmationDisplayDuration;
            }

            _copyStatusTimer.Start();
        }

        private void CopyStatusTimer_Tick(object? sender, EventArgs e)
        {
            _copyStatusTimer?.Stop();
            if (lblCopiedStatus != null)
            {
                lblCopiedStatus.Visibility = Visibility.Collapsed;
            }
        }

        private void ErrorDetailsWindow_Closed(object? sender, EventArgs e)
        {
            if (_copyStatusTimer != null)
            {
                _copyStatusTimer.Stop();
                _copyStatusTimer.Tick -= CopyStatusTimer_Tick;
                _copyStatusTimer = null;
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
