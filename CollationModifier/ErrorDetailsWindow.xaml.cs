using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation.Peers;
using CollationModifier.Services;

namespace CollationModifier
{
    public partial class ErrorDetailsWindow : Window
    {
        private ErrorDetailsContent _content = new ErrorDetailsContent("An unexpected error occurred.");

        public ErrorDetailsContent ErrorContent => _content;

        public ErrorDetailsWindow()
        {
            InitializeComponent();
            ApplyErrorContent(_content);
        }

        public ErrorDetailsWindow(string errorDetails)
            : this(ErrorFormattingHelper.ParseOrCreateErrorContent(errorDetails))
        {
        }

        public ErrorDetailsWindow(ErrorDetailsContent content)
        {
            InitializeComponent();
            ApplyErrorContent(content ?? new ErrorDetailsContent("An unexpected error occurred."));
        }

        private void ApplyErrorContent(ErrorDetailsContent content)
        {
            _content = content;
            txtErrorSummary.Text = GlobalExceptionHandler.SanitizeExceptionMessage(content.Summary);

            if (content.HasRecoverySteps)
            {
                var numberedSteps = new List<string>(content.RecoverySteps.Count);
                for (int i = 0; i < content.RecoverySteps.Count; i++)
                {
                    numberedSteps.Add($"{i + 1}. {GlobalExceptionHandler.SanitizeExceptionMessage(content.RecoverySteps[i])}");
                }
                lstRecoverySteps.ItemsSource = numberedSteps;
                recoveryStepsCard.Visibility = Visibility.Visible;
            }
            else
            {
                lstRecoverySteps.ItemsSource = null;
                recoveryStepsCard.Visibility = Visibility.Collapsed;
            }

            if (content.HasTechnicalDetails)
            {
                txtErrorDetails.Text = GlobalExceptionHandler.SanitizeExceptionMessage(content.TechnicalDetails);
                expTechnicalDetails.IsExpanded = false;
                expTechnicalDetails.Visibility = Visibility.Visible;
            }
            else
            {
                txtErrorDetails.Text = string.Empty;
                expTechnicalDetails.IsExpanded = false;
                expTechnicalDetails.Visibility = Visibility.Collapsed;
            }
        }

        public string GetClipboardText()
        {
            bool includeTechnicalDetails = _content.HasTechnicalDetails &&
                expTechnicalDetails.Visibility == Visibility.Visible &&
                expTechnicalDetails.IsExpanded;
            return GlobalExceptionHandler.SanitizeExceptionMessage(
                ErrorFormattingHelper.BuildClipboardText(_content, includeTechnicalDetails));
        }

        private void ExpTechnicalDetails_Changed(object sender, RoutedEventArgs e)
        {
            if (lblCopiedStatus != null)
            {
                lblCopiedStatus.Visibility = Visibility.Collapsed;
            }
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string clipboardPayload = GlobalExceptionHandler.SanitizeExceptionMessage(GetClipboardText());
                Clipboard.SetText(clipboardPayload);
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
