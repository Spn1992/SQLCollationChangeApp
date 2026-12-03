using System;
using System.Collections.Generic;
using CollationModifier.Services;

namespace CollationModifier.ViewModels
{
    public enum OperationPhase
    {
        Idle = 0,
        Connecting,
        RefreshingCatalog,
        RunningPreflight,
        AwaitingConfirmation,
        BackingUp,
        AlteringCollation,
        RestoringBackup,
        Completed,
        Failed,
        Cancelled,
        UtilityNotice
    }

    public enum OperationCardTone
    {
        None = 0,
        Recovery,
        Confirmation,
        Info,
        Error
    }

    /// <summary>
    /// Coordinates operation phase transitions, cancellation eligibility, status bar text,
    /// and the inline workspace OperationStatusCard across net8.0 and net8.0-windows targets.
    /// </summary>
    public class OperationFeedbackController : ViewModelBase
    {
        private OperationPhase _phase = OperationPhase.Idle;
        private OperationCardTone _cardTone = OperationCardTone.None;
        private string _statusMessage = "Ready";
        private string? _statusToolTip;
        private string? _detailedError;
        private bool _isOperationCardVisible;
        private string _operationCardTitle = string.Empty;
        private string _operationCardBadgeText = string.Empty;
        private string _operationCardMessage = string.Empty;
        private bool _isOperationCardProgressVisible;

        public OperationPhase Phase
        {
            get => _phase;
            private set
            {
                if (SetProperty(ref _phase, value))
                {
                    OnPropertyChanged(nameof(IsRestoring));
                    OnPropertyChanged(nameof(IsAwaitingConfirmation));
                }
            }
        }

        public OperationCardTone CardTone
        {
            get => _cardTone;
            private set
            {
                if (SetProperty(ref _cardTone, value))
                {
                    NotifyCardToneFlagsChanged();
                }
            }
        }

        public bool IsRestoring => Phase == OperationPhase.RestoringBackup;

        public bool IsAwaitingConfirmation => Phase == OperationPhase.AwaitingConfirmation;

        public bool IsRecoveryCard => IsOperationCardVisible && CardTone == OperationCardTone.Recovery;

        public bool IsConfirmationCard => IsOperationCardVisible && CardTone == OperationCardTone.Confirmation;

        public bool IsUtilityCard => IsOperationCardVisible && CardTone == OperationCardTone.Info;

        public bool IsErrorCard => IsOperationCardVisible && CardTone == OperationCardTone.Error;

        public string StatusMessage
        {
            get => _statusMessage;
            set
            {
                if (SetProperty(ref _statusMessage, value))
                {
                    OnPropertyChanged(nameof(EffectiveStatusToolTip));
                }
            }
        }

        public string? StatusToolTip
        {
            get => _statusToolTip;
            set
            {
                if (SetProperty(ref _statusToolTip, value))
                {
                    OnPropertyChanged(nameof(EffectiveStatusToolTip));
                }
            }
        }

        public string? EffectiveStatusToolTip => !string.IsNullOrEmpty(StatusToolTip) ? StatusToolTip : StatusMessage;

        public string? DetailedError
        {
            get => _detailedError;
            set
            {
                if (SetProperty(ref _detailedError, value))
                {
                    OnPropertyChanged(nameof(HasDetailedError));
                }
            }
        }

        public bool HasDetailedError => !string.IsNullOrEmpty(DetailedError);

        public bool IsOperationCardVisible
        {
            get => _isOperationCardVisible;
            private set
            {
                if (SetProperty(ref _isOperationCardVisible, value))
                {
                    NotifyCardToneFlagsChanged();
                    OnPropertyChanged(nameof(OperationCardAccessibleSummary));
                }
            }
        }

        public string OperationCardTitle
        {
            get => _operationCardTitle;
            private set
            {
                if (SetProperty(ref _operationCardTitle, value))
                {
                    OnPropertyChanged(nameof(OperationCardAccessibleSummary));
                }
            }
        }

        public string OperationCardBadgeText
        {
            get => _operationCardBadgeText;
            private set
            {
                if (SetProperty(ref _operationCardBadgeText, value))
                {
                    OnPropertyChanged(nameof(HasOperationCardBadge));
                    OnPropertyChanged(nameof(OperationCardAccessibleSummary));
                }
            }
        }

        public bool HasOperationCardBadge => !string.IsNullOrWhiteSpace(OperationCardBadgeText);

        public string OperationCardMessage
        {
            get => _operationCardMessage;
            private set
            {
                if (SetProperty(ref _operationCardMessage, value))
                {
                    OnPropertyChanged(nameof(OperationCardAccessibleSummary));
                }
            }
        }

        public bool IsOperationCardProgressVisible
        {
            get => _isOperationCardProgressVisible;
            private set => SetProperty(ref _isOperationCardProgressVisible, value);
        }

        public string OperationCardAccessibleSummary
        {
            get
            {
                if (!IsOperationCardVisible)
                {
                    return string.Empty;
                }

                var parts = new List<string>(3);
                if (!string.IsNullOrWhiteSpace(OperationCardTitle))
                {
                    parts.Add(OperationCardTitle.Trim());
                }

                if (!string.IsNullOrWhiteSpace(OperationCardBadgeText))
                {
                    parts.Add($"({OperationCardBadgeText.Trim()})");
                }

                if (!string.IsNullOrWhiteSpace(OperationCardMessage))
                {
                    parts.Add(OperationCardMessage.Trim());
                }

                return string.Join(" ", parts);
            }
        }

        public bool CanCancelOperation(bool isBusy, bool isCancelling, bool isPendingSafeExit = false)
        {
            return isBusy && !isCancelling && !isPendingSafeExit && !IsRestoring && !IsAwaitingConfirmation;
        }

        public bool ShouldShowCancelButton(bool isBusy)
        {
            return isBusy && !IsRestoring && !IsAwaitingConfirmation;
        }

        public bool ShouldShowFooterProgress(bool isBusy)
        {
            return isBusy && !IsAwaitingConfirmation;
        }

        public bool CanAcceptCancelRequest()
        {
            return !IsRestoring && !IsAwaitingConfirmation;
        }

        public void SetStatus(string message, string? toolTip = null, string? detailedError = null)
        {
            StatusMessage = message;
            StatusToolTip = toolTip;
            DetailedError = detailedError;
        }

        public void BeginOperation(OperationPhase phase, string statusMessage)
        {
            ClearCard();
            Phase = phase;
            SetStatus(statusMessage, null, null);
        }

        public void EnterAwaitingConfirmation(string databaseName, string targetCollation, int retainedColumnCount)
        {
            int normalizedCount = Math.Max(0, retainedColumnCount);
            string columnLabel = normalizedCount == 1 ? "column" : "columns";
            string waitStatus = $"Awaiting confirmation to update default collation on '{databaseName}'...";
            string waitMessage =
                $"Execution is paused while awaiting operator approval to change the default collation of '{databaseName}' to '{targetCollation}'. " +
                $"{normalizedCount} existing user {columnLabel} will retain prior collations.";

            Phase = OperationPhase.AwaitingConfirmation;
            SetStatus(waitStatus, waitStatus, null);
            ShowCard(
                OperationCardTone.Confirmation,
                title: "Awaiting operator confirmation",
                badgeText: "Paused for confirmation",
                message: waitMessage,
                showProgress: false);
        }

        public void BeginBackup(string databaseName)
        {
            ClearCard();
            Phase = OperationPhase.BackingUp;
            SetStatus("Starting automated backup...", $"Starting automated backup for '{databaseName}'...", null);
        }

        public void ReportBackupProgress(int percent)
        {
            int clamped = Math.Clamp(percent, 0, 100);
            if (Phase != OperationPhase.BackingUp)
            {
                Phase = OperationPhase.BackingUp;
            }

            StatusMessage = $"Backing up database... {clamped}%";
            StatusToolTip = StatusMessage;
        }

        public void BeginAlteration(string databaseName)
        {
            ClearCard();
            Phase = OperationPhase.AlteringCollation;
            SetStatus(
                "Altering database collation... This may take a while.",
                $"Altering default collation on '{databaseName}' in SINGLE_USER mode...",
                null);
        }

        public void BeginRestore(string databaseName, string? backupFile)
        {
            string contextMessage = !string.IsNullOrWhiteSpace(backupFile)
                ? $"Alteration did not complete on '{databaseName}'. Restoring backup {backupFile} to MULTI_USER mode."
                : $"Alteration did not complete on '{databaseName}'. Restoring database backup to MULTI_USER mode.";

            Phase = OperationPhase.RestoringBackup;
            SetStatus(
                "Restoring database from backup...",
                $"Restoring database from backup... {contextMessage}",
                null);
            ShowCard(
                OperationCardTone.Recovery,
                title: "Restoring database from backup...",
                badgeText: "Mandatory restore (cannot cancel)",
                message: contextMessage,
                showProgress: true);
        }

        public void ReportRestoreProgress(string databaseName, string? backupFile, int percent)
        {
            if (Phase != OperationPhase.RestoringBackup || !IsOperationCardVisible)
            {
                BeginRestore(databaseName, backupFile);
            }

            if (percent > 0)
            {
                int clamped = Math.Clamp(percent, 0, 100);
                OperationCardTitle = $"Restoring database from backup... ({clamped}%)";
                StatusMessage = $"Restoring database... {clamped}%";
                StatusToolTip = $"{OperationCardTitle} {OperationCardMessage}";
            }
        }

        public void CompleteOperation(string statusMessage)
        {
            ClearCard();
            Phase = OperationPhase.Completed;
            SetStatus(statusMessage, null, null);
        }

        public void CompleteCancellation(string statusMessage = "Operation cancelled by user.")
        {
            ClearCard();
            Phase = OperationPhase.Cancelled;
            SetStatus(statusMessage, null, null);
        }

        public void FailOperation(
            string statusMessage,
            string? toolTip = null,
            string? detailedError = null,
            string? cardTitle = null,
            string? cardBadge = null,
            bool showInlineCard = true)
        {
            Phase = OperationPhase.Failed;
            SetStatus(statusMessage, toolTip ?? statusMessage, detailedError);

            if (showInlineCard)
            {
                ShowCard(
                    OperationCardTone.Error,
                    title: string.IsNullOrWhiteSpace(cardTitle) ? "Operation failed" : cardTitle!,
                    badgeText: string.IsNullOrWhiteSpace(cardBadge) ? "Action required" : cardBadge!,
                    message: statusMessage,
                    showProgress: false);
            }
            else
            {
                ClearCard();
            }
        }

        public void ReportLogOpened(string logFilePath, string logFileName)
        {
            string displayName = string.IsNullOrWhiteSpace(logFileName) ? logFilePath : logFileName;
            string status = $"Opened log file '{displayName}'.";
            Phase = OperationPhase.UtilityNotice;
            SetStatus(status, logFilePath, null);
            ShowCard(
                OperationCardTone.Info,
                title: "Execution log file opened",
                badgeText: "Log utility",
                message: $"Opened execution log file: {logFilePath}",
                showProgress: false);
        }

        public void ReportLogDirectoryFallback(string logDirectoryPath, string expectedLogFileName)
        {
            string fileClause = string.IsNullOrWhiteSpace(expectedLogFileName)
                ? "Today's log file has not been created yet."
                : $"Today's log file '{expectedLogFileName}' has not been created yet.";
            string status = $"{fileClause} Opened log folder '{logDirectoryPath}'.";

            Phase = OperationPhase.UtilityNotice;
            SetStatus(status, status, null);
            ShowCard(
                OperationCardTone.Info,
                title: "Opened log folder (today's log file not created yet)",
                badgeText: "Folder fallback",
                message: $"{fileClause} Opened log directory: {logDirectoryPath}",
                showProgress: false);
        }

        public void ReportMissingLog(string? expectedLogFilePath)
        {
            const string missingStatus = "No log file exists yet.";
            string detail = string.IsNullOrWhiteSpace(expectedLogFilePath)
                ? "No log file exists yet. Log files are created lazily when the first diagnostic entry is written."
                : $"No log file exists yet. Expected daily log path: {expectedLogFilePath}";

            Phase = OperationPhase.UtilityNotice;
            SetStatus(missingStatus, detail, null);
            ShowCard(
                OperationCardTone.Info,
                title: missingStatus,
                badgeText: "Log utility",
                message: detail,
                showProgress: false);
        }

        public void ReportLogOpenFailure(Exception ex)
        {
            string safeMessage = GlobalExceptionHandler.SanitizeExceptionMessage(ex.Message);
            string status = $"Unable to open log file: {safeMessage}";
            FailOperation(
                status,
                status,
                ErrorFormattingHelper.GetDetailedErrorText(ex),
                cardTitle: "Unable to open execution log",
                cardBadge: "Log error",
                showInlineCard: true);
        }

        public void ResetOnInputEdit(Action? clearAdditionalState = null)
        {
            ClearCard();
            Phase = OperationPhase.Idle;
            DetailedError = null;
            StatusToolTip = null;
            StatusMessage = "Ready";
            clearAdditionalState?.Invoke();
        }

        public void ClearCard()
        {
            IsOperationCardProgressVisible = false;
            OperationCardTitle = string.Empty;
            OperationCardBadgeText = string.Empty;
            OperationCardMessage = string.Empty;
            CardTone = OperationCardTone.None;
            IsOperationCardVisible = false;
        }

        private void ShowCard(
            OperationCardTone tone,
            string title,
            string badgeText,
            string message,
            bool showProgress)
        {
            CardTone = tone;
            OperationCardTitle = title;
            OperationCardBadgeText = badgeText;
            OperationCardMessage = message;
            IsOperationCardProgressVisible = showProgress;
            IsOperationCardVisible = true;
        }

        private void NotifyCardToneFlagsChanged()
        {
            OnPropertyChanged(nameof(IsRecoveryCard));
            OnPropertyChanged(nameof(IsConfirmationCard));
            OnPropertyChanged(nameof(IsUtilityCard));
            OnPropertyChanged(nameof(IsErrorCard));
        }
    }
}
