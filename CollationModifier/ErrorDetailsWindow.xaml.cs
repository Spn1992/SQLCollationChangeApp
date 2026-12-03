using System;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Threading;
using CollationModifier.Services;

namespace CollationModifier
{
    public partial class ErrorDetailsWindow : Window
    {
        internal static readonly TimeSpan CopiedStatusDisplayDuration = TimeSpan.FromSeconds(3);
        private readonly DispatcherTimer _copiedStatusTimer;

        public ErrorDetailsWindow()
        {
            InitializeComponent();
            _copiedStatusTimer = new DispatcherTimer
            {
                Interval = CopiedStatusDisplayDuration
            };
            _copiedStatusTimer.Tick += CopiedStatusTimer_Tick;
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
                lblCopiedStatus.Visibility = Visibility.Visible;
                _copiedStatusTimer.Stop();
                _copiedStatusTimer.Start();
                var peer = UIElementAutomationPeer.FromElement(lblCopiedStatus) ?? UIElementAutomationPeer.CreatePeerForElement(lblCopiedStatus);
                peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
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

        private void CopiedStatusTimer_Tick(object? sender, EventArgs e)
        {
            _copiedStatusTimer.Stop();
            lblCopiedStatus.Visibility = Visibility.Collapsed;
        }

        private void ErrorDetailsWindow_Closed(object? sender, EventArgs e)
        {
            _copiedStatusTimer.Stop();
            _copiedStatusTimer.Tick -= CopiedStatusTimer_Tick;
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
