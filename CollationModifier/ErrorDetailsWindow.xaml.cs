using CollationModifier.Services;
using System;
using System.Windows;
using System.Windows.Automation.Peers;

namespace CollationModifier
{
    public partial class ErrorDetailsWindow : Window
    {
        public ErrorDetailsWindow()
        {
            InitializeComponent();
        }

        public ErrorDetailsWindow(string errorDetails) : this()
        {
            txtErrorDetails.Text = GlobalExceptionHandler.SanitizeExceptionMessage(errorDetails);
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            lblCopiedStatus.Visibility = Visibility.Collapsed;
            try
            {
                Clipboard.SetText(GlobalExceptionHandler.SanitizeExceptionMessage(txtErrorDetails.Text));
                lblCopiedStatus.Visibility = Visibility.Visible;
                var peer = UIElementAutomationPeer.FromElement(lblCopiedStatus) ?? UIElementAutomationPeer.CreatePeerForElement(lblCopiedStatus);
                peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
            catch (Exception ex)
            {
                lblCopiedStatus.Visibility = Visibility.Collapsed;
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

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
