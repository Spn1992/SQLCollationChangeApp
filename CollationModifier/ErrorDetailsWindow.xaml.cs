using System;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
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

        private void TxtErrorDetails_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            UpdateCloseDefaultState(isTextFocused: true);
        }

        private void TxtErrorDetails_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            UpdateCloseDefaultState(isTextFocused: txtErrorDetails.IsKeyboardFocusWithin);
        }

        private void TxtErrorDetails_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            UpdateCloseDefaultState(isTextFocused: e.NewValue is true);
        }

        public void UpdateCloseDefaultState(bool isTextFocused)
        {
            if (btnClose != null)
            {
                btnClose.IsDefault = !isTextFocused;
            }
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(GlobalExceptionHandler.SanitizeExceptionMessage(txtErrorDetails.Text));
                lblCopiedStatus.Visibility = Visibility.Visible;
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

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
