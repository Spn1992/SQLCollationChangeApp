using CollationModifier.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CollationModifier.Services
{
    public interface IDatabaseService
    {
        void SetConnectionString(string server, string authType, string username, string password, bool trustServerCertificate = false);
        Task<List<DatabaseInfo>> GetDatabasesAsync(CancellationToken cancellationToken = default);
        Task<(List<DatabaseInfo> Databases, (int UserCharacterColumnCount, int RetainedColumnCount)? SelectedDatabaseScope)> GetDatabasesWithScopeAsync(
            string? selectedDatabaseName,
            string targetCollation = "",
            CancellationToken cancellationToken = default);
        Task<List<string>> GetSupportedCollationsAsync(CancellationToken cancellationToken = default);
        Task<ServerInitializationData> GetServerInitializationDataAsync(CancellationToken cancellationToken = default);
        Task<(int UserCharacterColumnCount, int RetainedColumnCount)> GetColumnCollationScopeAsync(string databaseName, string targetCollation = "", CancellationToken cancellationToken = default);
        Task<PreflightReport> PreflightCheckAsync(string databaseName, string backupDirectory = "", string targetCollation = "", CancellationToken cancellationToken = default);
        Task<string> BackupDatabaseAsync(string databaseName, string backupDirectory, IProgress<int>? progress = null, CancellationToken cancellationToken = default);
        Task RestoreDatabaseAsync(string databaseName, string backupFile, IProgress<int>? progress = null, CancellationToken cancellationToken = default);
        Task AlterCollationAsync(string databaseName, string newCollation, CancellationToken cancellationToken = default);
        Task<CollationAlterationResult> AlterCollationWithRollbackAsync(
            string databaseName,
            string newCollation,
            string? backupFile,
            IProgress<int>? restoreProgress = null,
            CancellationToken cancellationToken = default);
        Task TrySetMultiUserAsync(string databaseName, CancellationToken cancellationToken = default);
    }
}
