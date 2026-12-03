using System;
using System.Windows;
using System.Windows.Automation.Peers;
using CollationModifier.Services;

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

        internal static bool TryCopySanitizedDetails(string? rawDetails, Action<string> clipboardSetter, out string errorMessage)
        {
            if (clipboardSetter == null)
            {
                throw new ArgumentNullException(nameof(clipboardSetter));
            }

            try
            {
                string sanitized = GlobalExceptionHandler.SanitizeExceptionMessage(rawDetails ?? string.Empty);
                clipboardSetter(sanitized);
                errorMessage = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = $"Could not copy to clipboard: {GlobalExceptionHandler.SanitizeExceptionMessage(ex.Message)}";
                return false;
            }
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            lblCopiedStatus.Visibility = Visibility.Collapsed;

            if (TryCopySanitizedDetails(txtErrorDetails.Text, Clipboard.SetText, out string errorMessage))
            {
                lblCopiedStatus.Visibility = Visibility.Visible;
                var peer = UIElementAutomationPeer.FromElement(lblCopiedStatus) ?? UIElementAutomationPeer.CreatePeerForElement(lblCopiedStatus);
                peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
            else
            {
                lblCopiedStatus.Visibility = Visibility.Collapsed;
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
