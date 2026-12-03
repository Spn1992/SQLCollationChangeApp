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
            txtErrorDetails.GotKeyboardFocus += TxtErrorDetails_KeyboardFocusChanged;
            txtErrorDetails.LostKeyboardFocus += TxtErrorDetails_KeyboardFocusChanged;
            txtErrorDetails.IsKeyboardFocusWithinChanged += TxtErrorDetails_IsKeyboardFocusWithinChanged;
            UpdateCloseButtonDefaultState(txtErrorDetails.IsKeyboardFocused || txtErrorDetails.IsKeyboardFocusWithin);
        }

        public ErrorDetailsWindow(string errorDetails) : this()
        {
            txtErrorDetails.Text = GlobalExceptionHandler.SanitizeExceptionMessage(errorDetails);
        }

        private void TxtErrorDetails_KeyboardFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
        {
            UpdateCloseButtonDefaultState(txtErrorDetails.IsKeyboardFocused || txtErrorDetails.IsKeyboardFocusWithin);
        }

        private void TxtErrorDetails_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            UpdateCloseButtonDefaultState(txtErrorDetails.IsKeyboardFocused || txtErrorDetails.IsKeyboardFocusWithin);
        }

        internal void UpdateCloseButtonDefaultState(bool isErrorDetailsFocused)
        {
            if (btnClose != null)
            {
                btnClose.IsDefault = !isErrorDetailsFocused;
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
