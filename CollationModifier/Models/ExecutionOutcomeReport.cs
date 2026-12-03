using System;

namespace CollationModifier.Models
{
    public enum ExecutionOutcomeState
    {
        RollbackInProgress,
        Completed,
        Cancelled,
        Failed,
        SingleUserLocked,
        MultiUserRestored
    }

    internal interface IRollbackStateObserver
    {
        void OnRollbackStarted();
    }

    internal sealed class RollbackAwareProgress : IProgress<int>, IRollbackStateObserver
    {
        private readonly Action? _onRollbackStarted;
        private readonly Action<int>? _onProgress;
        private bool _rollbackNotified;

        public RollbackAwareProgress(Action? onRollbackStarted, Action<int>? onProgress)
        {
            _onRollbackStarted = onRollbackStarted;
            _onProgress = onProgress;
        }

        public void OnRollbackStarted()
        {
            if (_rollbackNotified)
            {
                return;
            }

            _rollbackNotified = true;
            _onRollbackStarted?.Invoke();
        }

        public void Report(int value)
        {
            OnRollbackStarted();
            _onProgress?.Invoke(value);
        }
    }

    public class ExecutionOutcomeReport
    {
        public string DatabaseName { get; set; } = string.Empty;

        public string TargetCollation { get; set; } = string.Empty;

        public int RetainedColumnCount { get; set; }

        public ExecutionOutcomeState State { get; set; }

        public string StatusBadgeText { get; set; } = string.Empty;

        public string SummaryMessage { get; set; } = string.Empty;

        public bool IsSuccess =>
            State == ExecutionOutcomeState.Completed ||
            State == ExecutionOutcomeState.MultiUserRestored;

        public bool IsError =>
            State == ExecutionOutcomeState.Failed ||
            State == ExecutionOutcomeState.SingleUserLocked;

        public bool IsNeutral =>
            State == ExecutionOutcomeState.RollbackInProgress ||
            State == ExecutionOutcomeState.Cancelled;

        public bool IsRollbackInProgress => State == ExecutionOutcomeState.RollbackInProgress;

        public bool IsSingleUserLocked => State == ExecutionOutcomeState.SingleUserLocked;

        public bool CanRestoreMultiUser => State == ExecutionOutcomeState.SingleUserLocked;

        public string AutomationStatusName =>
            string.IsNullOrWhiteSpace(StatusBadgeText)
                ? "Execution outcome"
                : $"Execution outcome: {StatusBadgeText}";

        public static ExecutionOutcomeReport CreateRollbackInProgress(
            string databaseName,
            string targetCollation,
            int retainedColumnCount,
            string? detail = null)
        {
            int normalizedCount = Math.Max(0, retainedColumnCount);
            string summary = !string.IsNullOrWhiteSpace(detail)
                ? detail!
                : $"Automatic rollback and MULTI_USER recovery are in progress for database '{databaseName}'. Cancellation is disabled until database recovery completes safely.";

            return new ExecutionOutcomeReport
            {
                DatabaseName = databaseName ?? string.Empty,
                TargetCollation = targetCollation ?? string.Empty,
                RetainedColumnCount = normalizedCount,
                State = ExecutionOutcomeState.RollbackInProgress,
                StatusBadgeText = "ROLLBACK IN PROGRESS",
                SummaryMessage = summary
            };
        }

        public static ExecutionOutcomeReport CreateCompleted(
            string databaseName,
            string targetCollation,
            int retainedColumnCount)
        {
            int normalizedCount = Math.Max(0, retainedColumnCount);
            string columnLabel = normalizedCount == 1 ? "column" : "columns";

            return new ExecutionOutcomeReport
            {
                DatabaseName = databaseName ?? string.Empty,
                TargetCollation = targetCollation ?? string.Empty,
                RetainedColumnCount = normalizedCount,
                State = ExecutionOutcomeState.Completed,
                StatusBadgeText = "COMPLETED",
                SummaryMessage = $"Database '{databaseName}' default collation was updated to '{targetCollation}', and MULTI_USER access is active. {normalizedCount} existing user character {columnLabel} kept prior collations."
            };
        }

        public static ExecutionOutcomeReport CreateCancelled(
            string databaseName,
            string targetCollation,
            int retainedColumnCount,
            bool rollbackRestoredBackup)
        {
            int normalizedCount = Math.Max(0, retainedColumnCount);
            string summary = rollbackRestoredBackup
                ? $"Collation change to '{targetCollation}' on '{databaseName}' was cancelled. Automatic backup restore completed and MULTI_USER access is active."
                : $"Collation change to '{targetCollation}' on '{databaseName}' was cancelled before modifying database collation. MULTI_USER access remains active.";

            return new ExecutionOutcomeReport
            {
                DatabaseName = databaseName ?? string.Empty,
                TargetCollation = targetCollation ?? string.Empty,
                RetainedColumnCount = normalizedCount,
                State = ExecutionOutcomeState.Cancelled,
                StatusBadgeText = "CANCELLED",
                SummaryMessage = summary
            };
        }

        public static ExecutionOutcomeReport CreateFailed(
            string databaseName,
            string targetCollation,
            int retainedColumnCount,
            string failureSummary,
            bool rollbackRestoredBackup)
        {
            int normalizedCount = Math.Max(0, retainedColumnCount);
            string cleanedFailure = string.IsNullOrWhiteSpace(failureSummary)
                ? "An unexpected error occurred"
                : failureSummary.Trim().TrimEnd('.');
            string recoveryNote = rollbackRestoredBackup
                ? "Automatic backup restore completed and MULTI_USER access is active."
                : "Database MULTI_USER access remains active.";

            return new ExecutionOutcomeReport
            {
                DatabaseName = databaseName ?? string.Empty,
                TargetCollation = targetCollation ?? string.Empty,
                RetainedColumnCount = normalizedCount,
                State = ExecutionOutcomeState.Failed,
                StatusBadgeText = "FAILED",
                SummaryMessage = $"Collation change to '{targetCollation}' failed for '{databaseName}': {cleanedFailure}. {recoveryNote}"
            };
        }

        public static ExecutionOutcomeReport CreateSingleUserLocked(
            string databaseName,
            string targetCollation,
            int retainedColumnCount,
            string failureSummary)
        {
            int normalizedCount = Math.Max(0, retainedColumnCount);
            string cleanedFailure = string.IsNullOrWhiteSpace(failureSummary)
                ? "Automatic rollback and emergency MULTI_USER recovery failed"
                : failureSummary.Trim().TrimEnd('.');

            return new ExecutionOutcomeReport
            {
                DatabaseName = databaseName ?? string.Empty,
                TargetCollation = targetCollation ?? string.Empty,
                RetainedColumnCount = normalizedCount,
                State = ExecutionOutcomeState.SingleUserLocked,
                StatusBadgeText = "SINGLE_USER LOCKED",
                SummaryMessage = $"WARNING: Database '{databaseName}' remains locked in SINGLE_USER mode ({cleanedFailure}). External client connections are currently blocked. Click 'Restore Multi-User Access' below to unlock '{databaseName}' and restore MULTI_USER connectivity."
            };
        }

        public static ExecutionOutcomeReport CreateMultiUserRestored(
            string databaseName,
            string targetCollation,
            int retainedColumnCount)
        {
            int normalizedCount = Math.Max(0, retainedColumnCount);

            return new ExecutionOutcomeReport
            {
                DatabaseName = databaseName ?? string.Empty,
                TargetCollation = targetCollation ?? string.Empty,
                RetainedColumnCount = normalizedCount,
                State = ExecutionOutcomeState.MultiUserRestored,
                StatusBadgeText = "MULTI_USER RESTORED",
                SummaryMessage = $"MULTI_USER access has been restored for database '{databaseName}'. External client connections are permitted again."
            };
        }
    }
}
