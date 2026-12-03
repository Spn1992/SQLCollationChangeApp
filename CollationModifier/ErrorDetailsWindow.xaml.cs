using CollationModifier.Services;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation.Peers;

namespace CollationModifier
{
    public partial class ErrorDetailsWindow : Window
    {
        private sealed class RemediationStepViewItem
        {
            public string StepNumber { get; init; } = string.Empty;
            public string Description { get; init; } = string.Empty;
        }

        private ErrorRemediationDetails _remediationDetails = ErrorFormattingHelper.ParseErrorDetails(null);

        public ErrorDetailsWindow()
        {
            InitializeComponent();
        }

        public ErrorDetailsWindow(string errorDetails) : this()
        {
            ApplyErrorDetails(errorDetails);
        }

        private void ApplyErrorDetails(string? errorDetails)
        {
            string sanitizedInput = GlobalExceptionHandler.SanitizeExceptionMessage(errorDetails);
            _remediationDetails = ErrorFormattingHelper.ParseErrorDetails(errorDetails);

            txtErrorSummary.Text = _remediationDetails.Summary;
            txtErrorMetadata.Text = _remediationDetails.SeverityAndProvider;

            if (!string.IsNullOrWhiteSpace(_remediationDetails.StateBadge))
            {
                lblErrorStateBadge.Text = _remediationDetails.StateBadge;
                bdrStateBadge.Visibility = Visibility.Visible;
            }
            else
            {
                bdrStateBadge.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(_remediationDetails.MaskingNotice))
            {
                txtMaskingNotice.Text = _remediationDetails.MaskingNotice;
                txtMaskingNotice.Visibility = Visibility.Visible;
            }
            else
            {
                txtMaskingNotice.Visibility = Visibility.Collapsed;
            }

            var stepItems = new List<RemediationStepViewItem>(_remediationDetails.RemediationSteps.Count);
            for (int i = 0; i < _remediationDetails.RemediationSteps.Count; i++)
            {
                stepItems.Add(new RemediationStepViewItem
                {
                    StepNumber = (i + 1).ToString(),
                    Description = _remediationDetails.RemediationSteps[i]
                });
            }
            lstRemediationSteps.ItemsSource = stepItems;

            txtErrorDetails.Text = string.IsNullOrWhiteSpace(_remediationDetails.TechnicalTrace)
                ? sanitizedInput
                : _remediationDetails.TechnicalTrace;
            expTechnicalTrace.IsExpanded = false;
            UpdateTraceClipboardHint();
        }

        private void ExpTechnicalTrace_Changed(object sender, RoutedEventArgs e)
        {
            UpdateTraceClipboardHint();
        }

        private void UpdateTraceClipboardHint()
        {
            if (lblTraceClipboardHint == null || expTechnicalTrace == null)
            {
                return;
            }

            lblTraceClipboardHint.Text = expTechnicalTrace.IsExpanded
                ? "Included in clipboard while expanded"
                : "Excluded from clipboard while collapsed";
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                bool includeTechnicalTrace = expTechnicalTrace.IsExpanded;
                string clipboardPayload = ErrorFormattingHelper.BuildClipboardText(
                    _remediationDetails,
                    includeTechnicalTrace,
                    txtErrorDetails.Text);

                Clipboard.SetText(GlobalExceptionHandler.SanitizeExceptionMessage(clipboardPayload));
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
