using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using CollationModifier.Services;

namespace CollationModifier
{
    public partial class ErrorDetailsWindow : Window
    {
        private readonly Action? _openLogAction;

        internal bool HasOpenLogAction => _openLogAction != null;

        public ErrorDetailsWindow()
        {
            InitializeComponent();
        }

        public ErrorDetailsWindow(string errorDetails) : this(errorDetails, null)
        {
        }

        public ErrorDetailsWindow(string errorDetails, Action? openLogAction) : this()
        {
            txtErrorDetails.Text = GlobalExceptionHandler.SanitizeExceptionMessage(errorDetails);
            _openLogAction = openLogAction;
        }

        public void OpenLogFile()
        {
            if (_openLogAction != null)
            {
                _openLogAction();
                return;
            }

            string logPath = LoggerService.GetDefaultLogFilePath();
            if (File.Exists(logPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = logPath,
                    UseShellExecute = true
                });
                return;
            }

            string? directory = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = directory,
                    UseShellExecute = true
                });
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

        private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                OpenLogFile();
            }
            catch (Exception ex)
            {
                string errorMessage = $"Could not open log file: {GlobalExceptionHandler.SanitizeExceptionMessage(ex.Message)}";
                if (IsLoaded)
                {
                    MessageBox.Show(this, errorMessage, "Log File Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    MessageBox.Show(errorMessage, "Log File Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
