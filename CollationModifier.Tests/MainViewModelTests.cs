using CollationModifier.Collections;
using CollationModifier.Exceptions;
using CollationModifier.Models;
using CollationModifier.Services;
using CollationModifier.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace CollationModifier.Tests
{
    public sealed class CountingPreflightReport : PreflightReport
    {
        public int SummaryCallCount { get; private set; }

        public override string GetDiagnosticSummary()
        {
            SummaryCallCount++;
            return base.GetDiagnosticSummary();
        }
    }

    public class MockDatabaseService : IDatabaseService
    {
        public List<DatabaseInfo> DatabasesToReturn { get; set; } = new();
        public List<string>? CollationsToReturn { get; set; } = null;
        public Dictionary<string, string>? CollationDescriptionsToReturn { get; set; } = null;
        public List<CollationInfo>? CollationCatalogToReturn { get; set; } = null;
        public string? CurrentCollationToReturn { get; set; } = null;
        public PreflightReport PreflightReportToReturn { get; set; } = new PreflightReport();
        public bool ThrowOnGetDatabases { get; set; } = false;
        public int GetDatabasesCount { get; private set; }
        public int GetCollationsCount { get; private set; }
        public int AlterCollationCount { get; private set; }
        public int AlterCollationWithRollbackCount { get; private set; }
        public int BackupCount { get; private set; }
        public int RestoreCount { get; private set; }
        public int TrySetMultiUserCount { get; private set; }
        public int PreflightCheckCount { get; private set; }
        public string? LastPreflightDatabase { get; private set; }
        public string? LastPreflightBackupDirectory { get; private set; }
        public string? LastPreflightTargetCollation { get; private set; }
        public CancellationToken LastRestoreCancellationToken { get; private set; }
        public bool IsMultiUser { get; set; } = true;
        public string? LastAlteredDatabase { get; private set; }
        public string? LastTargetCollation { get; private set; }
        public bool ShouldFailOpenBeforeSingleUser { get; set; } = false;
        public Exception? OpenBeforeSingleUserExceptionToThrow { get; set; }
        public bool ShouldAlterCollationThrow { get; set; } = false;
        public bool ShouldTrySetMultiUserFail { get; set; } = false;
        public Exception? TrySetMultiUserExceptionToThrow { get; set; }
        public Exception? AlterCollationExceptionToThrow { get; set; }
        public Exception? RestoreExceptionToThrow { get; set; }
        public Func<CancellationToken, Task>? OnPreflightCheck { get; set; }
        public Func<CancellationToken, Task>? OnBackupDatabase { get; set; }
        public Func<CancellationToken, Task>? OnRestoreDatabase { get; set; }
        public Func<CancellationToken, Task>? OnAlterCollation { get; set; }
        public Func<CancellationToken, Task>? OnGetDatabases { get; set; }
        public Action<IProgress<int>?>? BackupProgressSimulator { get; set; }
        public Action<IProgress<int>?>? RestoreProgressSimulator { get; set; }
        public bool AllowBackupCompletionWhenCancelled { get; set; } = false;
        public Func<CancellationToken, Task<bool>>? OnTestConnection { get; set; }

        public string? LastServer { get; private set; }
        public string? LastAuthType { get; private set; }
        public string? LastUsername { get; private set; }
        public string? LastPassword { get; private set; }
        public bool? LastTrustServerCertificate { get; private set; }

        public void SetConnectionString(string server, string authType, string username, string password, bool trustServerCertificate = false)
        {
            LastServer = server;
            LastAuthType = authType;
            LastUsername = username;
            LastPassword = password;
            LastTrustServerCertificate = trustServerCertificate;
        }

        public int GetServerInitializationDataCount { get; set; }
        public string? DefaultBackupDirectoryToReturn { get; set; } = @"C:\SQLBackups";
        public bool BackupDirectoryExistsOnServer { get; set; } = true;
        public Func<CancellationToken, Task>? OnGetServerInitializationData { get; set; }
        public Exception? GetServerInitializationDataExceptionToThrow { get; set; }

        public virtual async Task<ServerInitializationData> GetServerInitializationDataAsync(CancellationToken cancellationToken = default)
        {
            GetServerInitializationDataCount++;
            if (OnGetServerInitializationData != null)
            {
                await OnGetServerInitializationData(cancellationToken);
            }
            if (OnTestConnection != null)
            {
                await OnTestConnection(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (GetServerInitializationDataExceptionToThrow != null)
            {
                throw GetServerInitializationDataExceptionToThrow;
            }
            if (ThrowOnGetDatabases)
            {
                throw new InvalidOperationException("Failed to reach database catalog.");
            }
            var dbs = await GetDatabasesAsync(cancellationToken);
            var collations = await GetSupportedCollationsAsync(cancellationToken);
            var backupDir = DefaultBackupDirectoryToReturn;

            var initData = new ServerInitializationData
            {
                DefaultBackupDirectory = backupDir,
                Databases = new List<DatabaseInfo>(dbs),
                SupportedCollations = new List<string>(collations)
            };

            if (CollationDescriptionsToReturn != null)
            {
                foreach (var kvp in CollationDescriptionsToReturn)
                {
                    initData.CollationDescriptions[kvp.Key] = kvp.Value;
                }
            }

            if (CollationCatalogToReturn != null)
            {
                initData.CollationCatalog = new List<CollationInfo>(CollationCatalogToReturn);
                foreach (var item in CollationCatalogToReturn)
                {
                    if (!string.IsNullOrWhiteSpace(item.Name) && !initData.CollationDescriptions.ContainsKey(item.Name))
                    {
                        initData.CollationDescriptions[item.Name] = item.Description;
                    }
                }
            }
            else if (CollationDescriptionsToReturn != null)
            {
                foreach (var name in collations)
                {
                    CollationDescriptionsToReturn.TryGetValue(name, out string? desc);
                    initData.CollationCatalog.Add(new CollationInfo
                    {
                        Name = name,
                        Description = desc ?? string.Empty
                    });
                }
            }

            return initData;
        }

        public async Task<List<DatabaseInfo>> GetDatabasesAsync(CancellationToken cancellationToken = default)
        {
            if (OnGetDatabases != null)
            {
                await OnGetDatabases(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            GetDatabasesCount++;
            if (ThrowOnGetDatabases)
            {
                throw new InvalidOperationException("Failed to reach database catalog.");
            }
            return DatabasesToReturn;
        }

        public Task<List<string>> GetSupportedCollationsAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GetCollationsCount++;
            return Task.FromResult(CollationsToReturn ?? new List<string> { "SQL_Latin1_General_CP1_CI_AS", "Latin1_General_100_CI_AS" });
        }

        public Task TrySetMultiUserAsync(string databaseName, CancellationToken cancellationToken = default)
        {
            TrySetMultiUserCount++;
            if (TrySetMultiUserExceptionToThrow != null)
            {
                IsMultiUser = false;
                throw TrySetMultiUserExceptionToThrow;
            }
            if (ShouldTrySetMultiUserFail)
            {
                IsMultiUser = false;
                throw new InvalidOperationException("Connection reset failed during emergency MULTI_USER command.");
            }
            IsMultiUser = true;
            return Task.CompletedTask;
        }

        public int GetColumnCollationScopeCount { get; private set; }
        public (int UserCharacterColumnCount, int RetainedColumnCount)? ColumnScopeToReturn { get; set; }
        public List<(string DatabaseName, string TargetCollation)> ScopeInspectedCalls { get; } = new();
        public Func<string, string, CancellationToken, Task<(int UserCharacterColumnCount, int RetainedColumnCount)>>? OnGetColumnCollationScope { get; set; }

        public async Task<(int UserCharacterColumnCount, int RetainedColumnCount)> GetColumnCollationScopeAsync(
            string databaseName,
            string targetCollation = "",
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GetColumnCollationScopeCount++;
            ScopeInspectedCalls.Add((databaseName, targetCollation));

            if (OnGetColumnCollationScope != null)
            {
                return await OnGetColumnCollationScope(databaseName, targetCollation, cancellationToken);
            }

            if (ColumnScopeToReturn.HasValue)
            {
                return ColumnScopeToReturn.Value;
            }

            var currentDb = DatabasesToReturn.FirstOrDefault(d => string.Equals(d.Name, databaseName, StringComparison.OrdinalIgnoreCase));
            int total = currentDb?.UserCharacterColumnCount ?? PreflightReportToReturn.UserCharacterColumnCount;
            int retained = 0;
            if (!string.IsNullOrWhiteSpace(targetCollation))
            {
                if (currentDb != null && !string.Equals(currentDb.Collation, targetCollation, StringComparison.OrdinalIgnoreCase))
                {
                    retained = currentDb.RetainedColumnCount > 0 ? currentDb.RetainedColumnCount : total;
                }
                else
                {
                    retained = PreflightReportToReturn.RetainedColumnCount;
                }
            }
            return (total, retained);
        }

        public async Task<PreflightReport> PreflightCheckAsync(string databaseName, string backupDirectory = "", string targetCollation = "", CancellationToken cancellationToken = default)
        {
            if (OnPreflightCheck != null)
            {
                await OnPreflightCheck(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            PreflightCheckCount++;
            LastPreflightDatabase = databaseName;
            LastPreflightBackupDirectory = backupDirectory;
            LastPreflightTargetCollation = targetCollation;
            PreflightReportToReturn.DatabaseName = databaseName;
            PreflightReportToReturn.TargetCollation = targetCollation;
            PreflightReportToReturn.BackupDirectory = string.IsNullOrWhiteSpace(backupDirectory)
                ? (DefaultBackupDirectoryToReturn ?? @"C:\SQLBackups")
                : backupDirectory.Trim();
            if (!string.IsNullOrEmpty(targetCollation))
            {
                try
                {
                    DatabaseService.ValidateCollationFormat(targetCollation);
                }
                catch (Exception ex)
                {
                    if (!PreflightReportToReturn.ValidationErrors.Contains(ex.Message))
                    {
                        PreflightReportToReturn.ValidationErrors.Add(ex.Message);
                    }
                }

                var currentDb = DatabasesToReturn.FirstOrDefault(d => string.Equals(d.Name, databaseName, StringComparison.OrdinalIgnoreCase));
                var currentCollation = CurrentCollationToReturn ?? currentDb?.Collation;
                if (!string.IsNullOrEmpty(currentCollation))
                {
                    DatabaseService.EvaluateCollation(databaseName, currentCollation, targetCollation, PreflightReportToReturn);
                }

                if (currentDb != null && PreflightReportToReturn.UserCharacterColumnCount == 0 && currentDb.UserCharacterColumnCount > 0)
                {
                    PreflightReportToReturn.UserCharacterColumnCount = currentDb.UserCharacterColumnCount;
                    if (PreflightReportToReturn.RetainedColumnCount == 0 &&
                        !string.Equals(currentCollation, targetCollation, StringComparison.OrdinalIgnoreCase))
                    {
                        PreflightReportToReturn.RetainedColumnCount = currentDb.RetainedColumnCount > 0
                            ? currentDb.RetainedColumnCount
                            : currentDb.UserCharacterColumnCount;
                    }
                }
            }

            if (!BackupDirectoryExistsOnServer)
            {
                DatabaseService.EvaluateBackupDirectoryExistence(
                    PreflightReportToReturn.BackupDirectory,
                    directoryExists: false,
                    fileExists: false,
                    PreflightReportToReturn,
                    LastServer);
            }

            if (PreflightReportToReturn.IsValid)
            {
                PreflightReportToReturn.PermissionsVerified = true;
                PreflightReportToReturn.ActiveSessionsVerified = true;
                PreflightReportToReturn.SchemaDependenciesVerified = true;
                if (string.IsNullOrWhiteSpace(PreflightReportToReturn.TargetCollation))
                {
                    PreflightReportToReturn.TargetCollation = "SQL_Latin1_General_CP1_CI_AS";
                }
                PreflightReportToReturn.CollationVerified = true;
                PreflightReportToReturn.BackupDirectoryVerified = true;
            }
            return PreflightReportToReturn;
        }

        public async Task<string> BackupDatabaseAsync(string databaseName, string backupDirectory, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
        {
            if (OnBackupDatabase != null)
            {
                await OnBackupDatabase(cancellationToken);
            }
            if (!AllowBackupCompletionWhenCancelled)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            BackupProgressSimulator?.Invoke(progress);
            BackupCount++;
            return "/tmp/mock.bak";
        }

        public async Task RestoreDatabaseAsync(string databaseName, string backupFile, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
        {
            LastRestoreCancellationToken = cancellationToken;
            if (OnRestoreDatabase != null)
            {
                await OnRestoreDatabase(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            RestoreCount++;
            IsMultiUser = true;
            RestoreProgressSimulator?.Invoke(progress);
            if (RestoreExceptionToThrow != null)
            {
                try
                {
                    await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                }
                catch (Exception resetEx)
                {
                    throw new AggregateException($"Restore failed for database '{databaseName}' and emergency MULTI_USER reset also failed. Database may remain in SINGLE_USER mode.", RestoreExceptionToThrow, resetEx);
                }
                throw RestoreExceptionToThrow;
            }
        }

        public async Task AlterCollationAsync(string databaseName, string newCollation, CancellationToken cancellationToken = default)
        {
            if (OnAlterCollation != null)
            {
                await OnAlterCollation(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            AlterCollationCount++;
            LastAlteredDatabase = databaseName;
            LastTargetCollation = newCollation;
            if (ShouldAlterCollationThrow)
            {
                var primaryEx = AlterCollationExceptionToThrow ?? new InvalidOperationException("Table constraint violation during collation alter.");
                try
                {
                    await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                }
                catch (Exception resetEx)
                {
                    throw new AggregateException(
                        $"Failed to alter collation for database '{databaseName}' ({primaryEx.Message}) and emergency MULTI_USER reset failed: {resetEx.Message}",
                        primaryEx, resetEx);
                }
                throw primaryEx;
            }
            if (AlterCollationExceptionToThrow != null)
            {
                throw AlterCollationExceptionToThrow;
            }
        }

        public async Task<CollationAlterationResult> AlterCollationWithRollbackAsync(
            string databaseName,
            string newCollation,
            string? backupFile,
            IProgress<int>? restoreProgress = null,
            CancellationToken cancellationToken = default)
        {
            AlterCollationWithRollbackCount++;
            DatabaseService.ValidateCollationFormat(newCollation);

            bool singleUserStarted = false;
            try
            {
                if (ShouldFailOpenBeforeSingleUser || OpenBeforeSingleUserExceptionToThrow != null)
                {
                    throw OpenBeforeSingleUserExceptionToThrow ?? new InvalidOperationException("Failed to open SQL connection before SINGLE_USER.");
                }

                cancellationToken.ThrowIfCancellationRequested();

                singleUserStarted = true;
                IsMultiUser = false;

                if (OnAlterCollation != null)
                {
                    await OnAlterCollation(cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();

                AlterCollationCount++;
                LastAlteredDatabase = databaseName;
                LastTargetCollation = newCollation;

                if (ShouldAlterCollationThrow)
                {
                    throw AlterCollationExceptionToThrow ?? new InvalidOperationException("Table constraint violation during collation alter.");
                }

                if (AlterCollationExceptionToThrow != null)
                {
                    throw AlterCollationExceptionToThrow;
                }

                IsMultiUser = true;
                return new CollationAlterationResult
                {
                    Succeeded = true,
                    WasCancelled = false,
                    SingleUserStarted = true,
                    RollbackAttempted = false,
                    RollbackSucceeded = false,
                    MultiUserRestored = true,
                    PrimaryException = null,
                    RollbackException = null
                };
            }
            catch (Exception ex)
            {
                bool wasCancelled = ex is OperationCanceledException ||
                                    (ex is SqlException && cancellationToken.IsCancellationRequested);
                Exception primaryEx = (ex is SqlException sqlEx && cancellationToken.IsCancellationRequested)
                    ? new OperationCanceledException($"Collation alteration cancelled for database: {databaseName}", sqlEx, cancellationToken)
                    : ex;

                if (!singleUserStarted)
                {
                    return new CollationAlterationResult
                    {
                        Succeeded = false,
                        WasCancelled = wasCancelled,
                        SingleUserStarted = false,
                        RollbackAttempted = false,
                        RollbackSucceeded = false,
                        MultiUserRestored = true,
                        PrimaryException = primaryEx,
                        RollbackException = null
                    };
                }

                if (!string.IsNullOrWhiteSpace(backupFile))
                {
                    LastRestoreCancellationToken = CancellationToken.None;
                    Exception? simulatedRestoreEx = RestoreExceptionToThrow;
                    if (OnRestoreDatabase != null)
                    {
                        try
                        {
                            await OnRestoreDatabase(CancellationToken.None);
                        }
                        catch (Exception hookRestoreEx)
                        {
                            simulatedRestoreEx = hookRestoreEx;
                        }
                    }

                    RestoreCount++;
                    RestoreProgressSimulator?.Invoke(restoreProgress);

                    if (simulatedRestoreEx != null)
                    {
                        try
                        {
                            await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                            return new CollationAlterationResult
                            {
                                Succeeded = false,
                                WasCancelled = wasCancelled,
                                SingleUserStarted = true,
                                RollbackAttempted = true,
                                RollbackSucceeded = false,
                                MultiUserRestored = true,
                                PrimaryException = primaryEx,
                                RollbackException = simulatedRestoreEx
                            };
                        }
                        catch (Exception resetEx)
                        {
                            IsMultiUser = false;
                            var aggEx = new AggregateException(
                                $"Failed to restore database '{databaseName}' ({simulatedRestoreEx.Message}) and emergency MULTI_USER reset failed: {resetEx.Message}",
                                simulatedRestoreEx,
                                resetEx);
                            return new CollationAlterationResult
                            {
                                Succeeded = false,
                                WasCancelled = wasCancelled,
                                SingleUserStarted = true,
                                RollbackAttempted = true,
                                RollbackSucceeded = false,
                                MultiUserRestored = false,
                                PrimaryException = primaryEx,
                                RollbackException = aggEx
                            };
                        }
                    }

                    try
                    {
                        await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                        return new CollationAlterationResult
                        {
                            Succeeded = false,
                            WasCancelled = wasCancelled,
                            SingleUserStarted = true,
                            RollbackAttempted = true,
                            RollbackSucceeded = true,
                            MultiUserRestored = true,
                            PrimaryException = primaryEx,
                            RollbackException = null
                        };
                    }
                    catch (Exception multiUserEx)
                    {
                        IsMultiUser = false;
                        var wrappedMultiUserEx = ErrorFormattingHelper.IsSingleUserLockState(multiUserEx)
                            ? multiUserEx
                            : new InvalidOperationException(
                                $"Emergency MULTI_USER reset failed after restoring database '{databaseName}': {multiUserEx.Message}",
                                multiUserEx);
                        return new CollationAlterationResult
                        {
                            Succeeded = false,
                            WasCancelled = wasCancelled,
                            SingleUserStarted = true,
                            RollbackAttempted = true,
                            RollbackSucceeded = false,
                            MultiUserRestored = false,
                            PrimaryException = primaryEx,
                            RollbackException = wrappedMultiUserEx
                        };
                    }
                }

                try
                {
                    await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                    return new CollationAlterationResult
                    {
                        Succeeded = false,
                        WasCancelled = wasCancelled,
                        SingleUserStarted = true,
                        RollbackAttempted = false,
                        RollbackSucceeded = false,
                        MultiUserRestored = true,
                        PrimaryException = primaryEx,
                        RollbackException = null
                    };
                }
                catch (Exception resetEx)
                {
                    IsMultiUser = false;
                    var wrappedResetEx = ErrorFormattingHelper.IsSingleUserLockState(resetEx)
                        ? resetEx
                        : new InvalidOperationException(
                            $"Emergency MULTI_USER reset failed for database '{databaseName}': {resetEx.Message}",
                            resetEx);
                    return new CollationAlterationResult
                    {
                        Succeeded = false,
                        WasCancelled = wasCancelled,
                        SingleUserStarted = true,
                        RollbackAttempted = false,
                        RollbackSucceeded = false,
                        MultiUserRestored = false,
                        PrimaryException = primaryEx,
                        RollbackException = wrappedResetEx
                    };
                }
            }
        }
    }

    public class FailingMockDatabaseService : MockDatabaseService
    {
        public override Task<ServerInitializationData> GetServerInitializationDataAsync(CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("Connection failed: Unable to connect to the specified SQL Server host. Please verify server name and credentials.");
        }
    }

    public sealed class RecordedSqlCommand
    {
        public string CommandText { get; }
        public int TimeoutSeconds { get; }
        public CancellationToken CancellationToken { get; }
        public bool CanBeCanceled { get; }
        public bool WasCancellationRequestedAtEntry { get; }
        public SqlParameter[] Parameters { get; }
        public SqlConnection? Connection { get; }

        public RecordedSqlCommand(
            string commandText,
            int timeoutSeconds,
            CancellationToken cancellationToken,
            SqlParameter[] parameters,
            SqlConnection? connection = null)
        {
            CommandText = commandText;
            TimeoutSeconds = timeoutSeconds;
            CancellationToken = cancellationToken;
            CanBeCanceled = cancellationToken.CanBeCanceled;
            WasCancellationRequestedAtEntry = cancellationToken.IsCancellationRequested;
            Parameters = parameters;
            Connection = connection;
        }
    }

    public class TestableDatabaseService : DatabaseService
    {
        private readonly object _openConnectionsLock = new object();
        private readonly HashSet<SqlConnection> _simulatedOpenConnections = new HashSet<SqlConnection>(ReferenceEqualityComparer.Instance);

        public int GetSupportedCollationsCallCount { get; private set; }
        public List<string> CollationsToReturn { get; set; } = new List<string>
        {
            "SQL_Latin1_General_CP1_CI_AS",
            "Latin1_General_100_CI_AS"
        };
        public bool ThrowOnGetSupportedCollations { get; set; } = false;

        public bool SimulateConnectionOpen { get; set; } = false;
        public ServerInitializationData? InitializationDataToReturn { get; set; }
        public bool SkipInternalCacheInInit { get; set; } = false;
        public Func<SqlConnection, CancellationToken, Task>? OnOpenConnection { get; set; }
        public Func<SqlCommand, CancellationToken, Task<int>>? OnExecuteCommand { get; set; }
        public Func<SqlCommand, CancellationToken, Task<System.Data.Common.DbDataReader>>? OnExecuteReader { get; set; }
        public PreflightReport? SimulatedPreflightReport { get; set; }
        public List<CancellationToken> RecordedOpenTokens { get; } = new List<CancellationToken>();
        public List<SqlConnection> OpenedConnections { get; } = new List<SqlConnection>();
        public List<string> OpenedConnectionStrings { get; } = new List<string>();
        public List<RecordedSqlCommand> ExecutedCommands { get; } = new List<RecordedSqlCommand>();
        public List<RecordedSqlCommand> ExecutedReaderCommands { get; } = new List<RecordedSqlCommand>();

        public TestableDatabaseService(LoggerService logger) : base(logger) { }

        public override Task<ServerInitializationData> GetServerInitializationDataAsync(CancellationToken cancellationToken = default)
        {
            if (InitializationDataToReturn != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!SkipInternalCacheInInit)
                {
                    CacheSupportedCollations(InitializationDataToReturn.SupportedCollations);
                }
                return Task.FromResult(InitializationDataToReturn);
            }

            return base.GetServerInitializationDataAsync(cancellationToken);
        }

        public void MarkConnectionOpen(SqlConnection connection)
        {
            if (connection == null) return;
            lock (_openConnectionsLock)
            {
                if (_simulatedOpenConnections.Add(connection))
                {
                    connection.Disposed += (_, _) => SimulateConnectionClosed(connection);
                }
            }
        }

        public void SimulateConnectionClosed(SqlConnection? connection)
        {
            if (connection == null) return;
            lock (_openConnectionsLock)
            {
                _simulatedOpenConnections.Remove(connection);
            }
        }

        protected internal override bool IsConnectionOpen(SqlConnection connection)
        {
            if (connection != null)
            {
                lock (_openConnectionsLock)
                {
                    if (_simulatedOpenConnections.Contains(connection))
                    {
                        return true;
                    }
                }
            }

            return base.IsConnectionOpen(connection);
        }

        public override Task<List<string>> GetSupportedCollationsAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GetSupportedCollationsCallCount++;
            if (ThrowOnGetSupportedCollations)
            {
                throw new InvalidOperationException("Failed to fetch supported collations from testable mock.");
            }
            return Task.FromResult(new List<string>(CollationsToReturn));
        }

        public override Task<PreflightReport> PreflightCheckAsync(
            string databaseName,
            string backupDirectory = "",
            string targetCollation = "",
            CancellationToken cancellationToken = default)
        {
            if (SimulatedPreflightReport != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(SimulatedPreflightReport);
            }

            return base.PreflightCheckAsync(databaseName, backupDirectory, targetCollation, cancellationToken);
        }

        public override Task<(int UserCharacterColumnCount, int RetainedColumnCount)> GetColumnCollationScopeAsync(
            string databaseName,
            string targetCollation = "",
            CancellationToken cancellationToken = default)
        {
            if (SimulatedPreflightReport != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult((SimulatedPreflightReport.UserCharacterColumnCount, SimulatedPreflightReport.RetainedColumnCount));
            }

            return base.GetColumnCollationScopeAsync(databaseName, targetCollation, cancellationToken);
        }

        protected internal override async Task OpenConnectionAsync(
            SqlConnection connection,
            CancellationToken cancellationToken = default)
        {
            RecordedOpenTokens.Add(cancellationToken);
            OpenedConnections.Add(connection);
            OpenedConnectionStrings.Add(connection.ConnectionString);

            if (OnOpenConnection != null)
            {
                await OnOpenConnection(connection, cancellationToken);
                MarkConnectionOpen(connection);
                return;
            }

            if (SimulateConnectionOpen || OnExecuteCommand != null || OnExecuteReader != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                MarkConnectionOpen(connection);
                return;
            }

            await base.OpenConnectionAsync(connection, cancellationToken);
        }

        protected internal override async Task<System.Data.Common.DbDataReader> ExecuteReaderAsync(
            SqlCommand command,
            CancellationToken cancellationToken = default)
        {
            var recordedParams = new SqlParameter[command.Parameters.Count];
            for (int i = 0; i < command.Parameters.Count; i++)
            {
                recordedParams[i] = command.Parameters[i];
            }

            ExecutedReaderCommands.Add(new RecordedSqlCommand(
                command.CommandText,
                command.CommandTimeout,
                cancellationToken,
                recordedParams,
                command.Connection));

            if (OnExecuteReader != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return await OnExecuteReader(command, cancellationToken);
            }

            return await base.ExecuteReaderAsync(command, cancellationToken);
        }

        public static System.Data.Common.DbDataReader CreatePreflightDataReader(
            IEnumerable<string>? permissions = null,
            string currentCollation = "SQL_Latin1_General_CP1_CI_AS",
            int userCharacterColumnCount = 8,
            int retainedColumnCount = 8,
            int fileExists = 1,
            int fileIsDirectory = 1,
            int parentDirectoryExists = 1)
        {
            var dataSet = new DataSet();

            var permTable = new DataTable("Permissions");
            permTable.Columns.Add("permission_name", typeof(string));
            foreach (var perm in permissions ?? new[] { "ALTER", "BACKUP DATABASE" })
            {
                permTable.Rows.Add(perm);
            }
            dataSet.Tables.Add(permTable);

            var sessionTable = new DataTable("ActiveSessions");
            sessionTable.Columns.Add("session_id", typeof(int));
            sessionTable.Columns.Add("login_name", typeof(string));
            sessionTable.Columns.Add("host_name", typeof(string));
            sessionTable.Columns.Add("program_name", typeof(string));
            sessionTable.Columns.Add("status", typeof(string));
            dataSet.Tables.Add(sessionTable);

            var schemaBoundTable = new DataTable("SchemaBound");
            schemaBoundTable.Columns.Add("schema_name", typeof(string));
            schemaBoundTable.Columns.Add("object_name", typeof(string));
            schemaBoundTable.Columns.Add("object_type", typeof(string));
            dataSet.Tables.Add(schemaBoundTable);

            var computedTable = new DataTable("ComputedColumns");
            computedTable.Columns.Add("schema_name", typeof(string));
            computedTable.Columns.Add("table_name", typeof(string));
            computedTable.Columns.Add("column_name", typeof(string));
            computedTable.Columns.Add("expression", typeof(string));
            dataSet.Tables.Add(computedTable);

            var fkTable = new DataTable("ForeignKeys");
            fkTable.Columns.Add("schema_name", typeof(string));
            fkTable.Columns.Add("constraint_name", typeof(string));
            fkTable.Columns.Add("parent_table", typeof(string));
            fkTable.Columns.Add("referenced_table", typeof(string));
            dataSet.Tables.Add(fkTable);

            var checkTable = new DataTable("CheckConstraints");
            checkTable.Columns.Add("schema_name", typeof(string));
            checkTable.Columns.Add("constraint_name", typeof(string));
            checkTable.Columns.Add("table_name", typeof(string));
            checkTable.Columns.Add("expression", typeof(string));
            dataSet.Tables.Add(checkTable);

            var collationTable = new DataTable("CurrentCollation");
            collationTable.Columns.Add("collation_name", typeof(string));
            collationTable.Rows.Add(currentCollation);
            dataSet.Tables.Add(collationTable);

            var columnAuditTable = new DataTable("ColumnAudit");
            columnAuditTable.Columns.Add("user_character_column_count", typeof(int));
            columnAuditTable.Columns.Add("retained_column_count", typeof(int));
            columnAuditTable.Rows.Add(userCharacterColumnCount, retainedColumnCount);
            dataSet.Tables.Add(columnAuditTable);

            var dirExistsTable = new DataTable("BackupDirectoryExists");
            dirExistsTable.Columns.Add("file_exists", typeof(int));
            dirExistsTable.Columns.Add("file_is_a_directory", typeof(int));
            dirExistsTable.Columns.Add("parent_directory_exists", typeof(int));
            dirExistsTable.Rows.Add(fileExists, fileIsDirectory, parentDirectoryExists);
            dataSet.Tables.Add(dirExistsTable);

            return dataSet.CreateDataReader();
        }

        protected internal override async Task<int> ExecuteNonQueryAsync(
            SqlConnection connection,
            string commandText,
            int timeoutSeconds = 3600,
            CancellationToken cancellationToken = default,
            params SqlParameter[] parameters)
        {
            ExecutedCommands.Add(new RecordedSqlCommand(
                commandText,
                timeoutSeconds,
                cancellationToken,
                parameters ?? Array.Empty<SqlParameter>(),
                connection));

            if (OnExecuteCommand != null)
            {
                NonQueryCommandExecutor = OnExecuteCommand;
            }
            else if (SimulateConnectionOpen)
            {
                NonQueryCommandExecutor = (_, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    return Task.FromResult(0);
                };
            }
            else
            {
                NonQueryCommandExecutor = null;
            }

            return await base.ExecuteNonQueryAsync(
                connection,
                commandText,
                timeoutSeconds,
                cancellationToken,
                parameters ?? Array.Empty<SqlParameter>());
        }

        public static SqlException CreateSimulatedSqlException(
            string message = "A severe error occurred on the current command.  The results, if any, should be discarded.")
        {
            var errorCollection = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true)!;
            foreach (var ctor in typeof(SqlException).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
            {
                var pars = ctor.GetParameters();
                if (pars.Length == 4 &&
                    pars[0].ParameterType == typeof(string) &&
                    pars[1].ParameterType == typeof(SqlErrorCollection) &&
                    pars[2].ParameterType == typeof(Exception) &&
                    pars[3].ParameterType == typeof(Guid))
                {
                    return (SqlException)ctor.Invoke(new object?[] { message, errorCollection, null, Guid.NewGuid() });
                }
            }

            throw new InvalidOperationException("Unable to construct simulated SqlException via reflection.");
        }

        public static void RaiseSimulatedInfoMessage(SqlConnection connection, string message)
        {
            var sqlEx = CreateSimulatedSqlException(message);
            SqlInfoMessageEventArgs? eventArgs = null;
            foreach (var ctor in typeof(SqlInfoMessageEventArgs).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
            {
                var pars = ctor.GetParameters();
                if (pars.Length == 1 && pars[0].ParameterType == typeof(SqlException))
                {
                    eventArgs = (SqlInfoMessageEventArgs)ctor.Invoke(new object?[] { sqlEx });
                    break;
                }
            }

            if (eventArgs == null)
            {
                throw new InvalidOperationException("Unable to construct simulated SqlInfoMessageEventArgs via reflection.");
            }

            var onInfoMessage = typeof(SqlConnection).GetMethod(
                "OnInfoMessage",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                null,
                new[] { typeof(SqlInfoMessageEventArgs) },
                null);

            if (onInfoMessage != null)
            {
                onInfoMessage.Invoke(connection, new object?[] { eventArgs });
                return;
            }

            foreach (var field in typeof(SqlConnection).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
            {
                if (typeof(SqlInfoMessageEventHandler).IsAssignableFrom(field.FieldType))
                {
                    var handler = field.GetValue(connection) as SqlInfoMessageEventHandler;
                    handler?.Invoke(connection, eventArgs);
                    return;
                }
            }

            throw new InvalidOperationException("Unable to locate SqlConnection InfoMessage dispatcher via reflection.");
        }
    }

    public class SynchronousSynchronizationContext : SynchronizationContext
    {
        private readonly List<Exception> _unhandledExceptions = new List<Exception>();
        private readonly object _lock = new object();

        public IReadOnlyList<Exception> UnhandledExceptions
        {
            get
            {
                lock (_lock)
                {
                    return _unhandledExceptions.ToArray();
                }
            }
        }

        public bool HasUnhandledExceptions
        {
            get
            {
                lock (_lock)
                {
                    return _unhandledExceptions.Count > 0;
                }
            }
        }

        public void ThrowIfUnhandledExceptions()
        {
            List<Exception> snapshot;
            lock (_lock)
            {
                if (_unhandledExceptions.Count == 0)
                {
                    return;
                }

                snapshot = new List<Exception>(_unhandledExceptions);
                _unhandledExceptions.Clear();
            }

            if (snapshot.Count == 1)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(snapshot[0]).Throw();
            }

            throw new AggregateException("Unhandled exception(s) occurred on SynchronizationContext.", snapshot);
        }

        public Exception CombineWithUnhandledExceptions(Exception primaryException)
        {
            List<Exception> snapshot;
            lock (_lock)
            {
                if (_unhandledExceptions.Count == 0)
                {
                    return primaryException;
                }

                snapshot = new List<Exception>(_unhandledExceptions.Count + 1) { primaryException };
                snapshot.AddRange(_unhandledExceptions);
                _unhandledExceptions.Clear();
            }

            return new AggregateException("Test failed with additional unhandled SynchronizationContext exception(s).", snapshot);
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            var prev = Current;
            try
            {
                SetSynchronizationContext(this);
                d(state);
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    _unhandledExceptions.Add(ex);
                }
            }
            finally
            {
                SetSynchronizationContext(prev);
            }
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            var prev = Current;
            try
            {
                SetSynchronizationContext(this);
                d(state);
            }
            finally
            {
                SetSynchronizationContext(prev);
            }
        }

        public override SynchronizationContext CreateCopy()
        {
            return this;
        }
    }

    public static class MainViewModelTestsRunner
    {
        private const string SuiteClassName = "MainViewModelTests";

        private sealed class EmergencyRecoveryTestDatabaseService : DatabaseService
        {
            public int TrySetMultiUserCallCount { get; private set; }
            public string? LastResetDatabaseName { get; private set; }
            public CancellationToken LastResetCancellationToken { get; private set; }
            public Exception? ResetExceptionToThrow { get; set; }
            public bool SimulateOpenSuccess { get; set; } = true;

            public EmergencyRecoveryTestDatabaseService(LoggerService logger) : base(logger)
            {
            }

            protected internal override Task OpenConnectionAsync(
                SqlConnection connection,
                CancellationToken cancellationToken = default)
            {
                if (SimulateOpenSuccess)
                {
                    return Task.CompletedTask;
                }

                return base.OpenConnectionAsync(connection, cancellationToken);
            }

            protected internal override async Task<int> ExecuteNonQueryAsync(
                SqlConnection connection,
                string commandText,
                int timeoutSeconds = 3600,
                CancellationToken cancellationToken = default,
                params SqlParameter[] parameters)
            {
                if (SimulateOpenSuccess)
                {
                    if (string.Equals(commandText, "USE [master];", StringComparison.Ordinal))
                    {
                        return 0;
                    }

                    await base.OpenConnectionAsync(connection, cancellationToken);
                    return 0;
                }

                return await base.ExecuteNonQueryAsync(connection, commandText, timeoutSeconds, cancellationToken, parameters);
            }

            public override Task TrySetMultiUserAsync(string databaseName, CancellationToken cancellationToken = default)
            {
                TrySetMultiUserCallCount++;
                LastResetDatabaseName = databaseName;
                LastResetCancellationToken = cancellationToken;

                if (ResetExceptionToThrow != null)
                {
                    throw ResetExceptionToThrow;
                }

                return Task.CompletedTask;
            }
        }

        internal static string ResolveCollationModifierFilePath(string fileName)
        {
            string resolvedPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "CollationModifier", fileName));
            if (!File.Exists(resolvedPath))
            {
                resolvedPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "CollationModifier", fileName));
            }
            if (!File.Exists(resolvedPath))
            {
                resolvedPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "CollationModifier", fileName));
            }
            if (!File.Exists(resolvedPath))
            {
                throw new InvalidOperationException($"Assertion failed: {fileName} file should exist at path {resolvedPath}");
            }
            return resolvedPath;
        }

        public static Task<int> RunAllTestsAsync() => RunTestsAsync();

        public static async Task<int> ExecuteAsyncTestAsync(string name, Func<Task> testAction)
        {
            var syncContext = new SynchronousSynchronizationContext();
            var prevContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(syncContext);
            try
            {
                await testAction();
                syncContext.ThrowIfUnhandledExceptions();
                Console.WriteLine($"  [PASS] {name}");
                return 0;
            }
            catch (Exception ex)
            {
                Exception failure = syncContext.CombineWithUnhandledExceptions(ex);
                string qualifiedName = name.Contains('.') ? name : $"{SuiteClassName}.{name}";
                Console.WriteLine($"  [FAIL] {qualifiedName} - {failure}");
                return 1;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevContext);
            }
        }

        public static int ExecuteSyncTest(string name, Action testAction)
        {
            var syncContext = new SynchronousSynchronizationContext();
            var prevContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(syncContext);
            try
            {
                testAction();
                syncContext.ThrowIfUnhandledExceptions();
                Console.WriteLine($"  [PASS] {name}");
                return 0;
            }
            catch (Exception ex)
            {
                Exception failure = syncContext.CombineWithUnhandledExceptions(ex);
                string qualifiedName = name.Contains('.') ? name : $"{SuiteClassName}.{name}";
                Console.WriteLine($"  [FAIL] {qualifiedName} - {failure}");
                return 1;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevContext);
            }
        }

        public static async Task<int> RunTestsAsync()
        {
            SynchronizationContext.SetSynchronizationContext(new SynchronousSynchronizationContext());
            int failed = 0;
            Console.WriteLine("\n=== Running MainViewModel & Pre-flight Validation Tests ===");

            RunSyncTest("MainViewModel_SetStatus_UpdatesProperties_AndClearsDetailedErrorOnDefaultNull", () =>
            {
                var mockService = new MockDatabaseService();
                var vm = new MainViewModel(mockService);

                vm.SetStatus("Initial message", "Initial tooltip", "Detailed stack trace");
                Assert(vm.StatusMessage == "Initial message", $"Expected StatusMessage 'Initial message', got '{vm.StatusMessage}'");
                Assert(vm.StatusToolTip == "Initial tooltip", $"Expected StatusToolTip 'Initial tooltip', got '{vm.StatusToolTip}'");
                Assert(vm.DetailedError == "Detailed stack trace", $"Expected DetailedError 'Detailed stack trace', got '{vm.DetailedError}'");
                Assert(vm.HasDetailedError == true, "Expected HasDetailedError to be true");
                Assert(vm.ShowErrorDetailsCommand.CanExecute(null) == true, "Expected ShowErrorDetailsCommand.CanExecute to be true");

                // Default null values must clear previous detailed error
                vm.SetStatus("Updated status");
                Assert(vm.StatusMessage == "Updated status", $"Expected StatusMessage 'Updated status', got '{vm.StatusMessage}'");
                Assert(vm.StatusToolTip == null, $"Expected StatusToolTip null, got '{vm.StatusToolTip}'");
                Assert(vm.DetailedError == null, $"Expected DetailedError null, got '{vm.DetailedError}'");
                Assert(vm.HasDetailedError == false, "Expected HasDetailedError to be false after default clear");
                Assert(vm.ShowErrorDetailsCommand.CanExecute(null) == false, "Expected ShowErrorDetailsCommand.CanExecute to be false after default clear");
            });

            RunSyncTest("MainViewModel_DetailedError_RaisesPropertyChanged_AndUpdatesCommandCanExecute", () =>
            {
                var mockService = new MockDatabaseService();
                var vm = new MainViewModel(mockService);

                var changedProperties = new List<string>();
                vm.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != null) changedProperties.Add(e.PropertyName);
                };

                // Setting DetailedError to text
                vm.DetailedError = "SqlException: Timeout expired";
                Assert(changedProperties.Contains(nameof(MainViewModel.DetailedError)), "Expected PropertyChanged for DetailedError");
                Assert(changedProperties.Contains(nameof(MainViewModel.HasDetailedError)), "Expected PropertyChanged for HasDetailedError");
                Assert(vm.HasDetailedError == true, "Expected HasDetailedError to be true");
                Assert(vm.ShowErrorDetailsCommand.CanExecute(null) == true, "Expected ShowErrorDetailsCommand to be enabled");

                changedProperties.Clear();

                // Setting DetailedError to empty string
                vm.DetailedError = string.Empty;
                Assert(changedProperties.Contains(nameof(MainViewModel.DetailedError)), "Expected PropertyChanged for DetailedError on empty string");
                Assert(changedProperties.Contains(nameof(MainViewModel.HasDetailedError)), "Expected PropertyChanged for HasDetailedError on empty string");
                Assert(vm.HasDetailedError == false, "Expected HasDetailedError to be false for empty string");
                Assert(vm.ShowErrorDetailsCommand.CanExecute(null) == false, "Expected ShowErrorDetailsCommand to be disabled for empty string");

                changedProperties.Clear();

                // Setting DetailedError to null
                vm.DetailedError = null;
                Assert(vm.HasDetailedError == false, "Expected HasDetailedError to be false for null");
                Assert(vm.ShowErrorDetailsCommand.CanExecute(null) == false, "Expected ShowErrorDetailsCommand to be disabled for null");
            });

            RunSyncTest("MainViewModel_ShowErrorDetails_InvokesCustomHandler_WhenDetailedErrorPresent", () =>
            {
                var mockService = new MockDatabaseService();
                var vm = new MainViewModel(mockService);

                string? receivedError = null;
                vm.ShowErrorDetailsHandler = error => receivedError = error;

                // When no detailed error, ShowErrorDetails should not invoke handler
                vm.ShowErrorDetails();
                Assert(receivedError == null, "Handler should not be invoked when HasDetailedError is false");

                // When detailed error is present, command execution invokes handler
                vm.DetailedError = "Critical failure details";
                vm.ShowErrorDetailsCommand.Execute(null);
                Assert(receivedError == "Critical failure details", $"Expected receivedError 'Critical failure details', got '{receivedError}'");
            });

            await RunAsyncTest("LoadCollationsAsync_FiresSingleCollectionChangedResetEvent", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    CollationsToReturn = new List<string>
                    {
                        "SQL_Latin1_General_CP1_CI_AS",
                        "Latin1_General_100_CI_AS",
                        "Japanese_CI_AS",
                        "French_CI_AS"
                    }
                };

                var vm = new MainViewModel(mockService);
                int collectionChangedCount = 0;
                NotifyCollectionChangedAction? lastAction = null;

                vm.SupportedCollations.CollectionChanged += (s, e) =>
                {
                    collectionChangedCount++;
                    lastAction = e.Action;
                };

                await vm.ConnectAsync();

                Assert(collectionChangedCount == 1, $"Expected collectionChangedCount 1, got {collectionChangedCount}");
                Assert(lastAction == NotifyCollectionChangedAction.Reset, $"Expected Reset action, got {lastAction}");
                Assert(vm.SupportedCollations.Count == 4, $"Expected 4 collations in collection, got {vm.SupportedCollations.Count}");
                Assert(vm.SupportedCollations[0] == "SQL_Latin1_General_CP1_CI_AS", "First collation mismatch");
                Assert(vm.SupportedCollations[3] == "French_CI_AS", "Fourth collation mismatch");
            });

            RunSyncTest("DatabaseInfo_RaisesPropertyChanged_WhenCollationChanges", () =>
            {
                var db = new DatabaseInfo
                {
                    Name = "TestDB",
                    Collation = "SQL_Latin1_General_CP1_CI_AS"
                };

                string? changedProperty = null;
                db.PropertyChanged += (sender, args) =>
                {
                    changedProperty = args.PropertyName;
                };

                db.Collation = "Latin1_General_100_CI_AS";

                Assert(nameof(DatabaseInfo.Collation) == changedProperty, $"Expected property name 'Collation', got '{changedProperty}'");
                Assert(db.Collation == "Latin1_General_100_CI_AS", $"Expected Collation 'Latin1_General_100_CI_AS', got '{db.Collation}'");
            });

            RunSyncTest("DatabaseService_EscapeIdentifier_EscapesRightBracketsCorrectly", () =>
            {
                var method = typeof(DatabaseService).GetMethod("EscapeIdentifier", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                Assert(method != null, "EscapeIdentifier method not found");
                string result = (string)method!.Invoke(null, new object[] { "Test]Db]Name" })!;
                Assert(result == "Test]]Db]]Name", $"Expected 'Test]]Db]]Name', got '{result}'");
            });

            await RunAsyncTest("DatabaseService_PreflightCheckAsync_HandlesConnectionErrorGracefully", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new DatabaseService(logger);
                dbService.SetConnectionString("invalid_server_xyz_12345", "Windows Authentication", "", "");

                var report = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "SQL_Latin1_General_CP1_CI_AS");

                Assert(report != null, "Report should not be null");
                Assert(report!.DatabaseName == "TestDB", "Report DatabaseName should match requested database");
                Assert(report.ValidationErrors.Count > 0, "PreflightReport should contain validation error when server connection fails");
                Assert(report.ValidationErrors[0].Contains("Database connection or pre-flight query error"), $"Expected error message to mention connection error, got '{report.ValidationErrors[0]}'");
            });

            RunSyncTest("DatabaseInfo_DatabaseSizeFormatting_Handles64BitIntegerSizes", () =>
            {
                long largeSizeMb = 3000000000L;
                var db = new DatabaseInfo
                {
                    Name = "LargeDB",
                    Size = $"{largeSizeMb} MB"
                };

                Assert(db.Size == "3000000000 MB", $"Expected '3000000000 MB', got '{db.Size}'");
            });

            RunSyncTest("ObservableRangeCollection_ReplaceRange_FiresSingleCollectionChangedResetEvent", () =>
            {
                var collection = new ObservableRangeCollection<DatabaseInfo>();
                int eventCount = 0;
                NotifyCollectionChangedAction? lastAction = null;

                collection.CollectionChanged += (sender, args) =>
                {
                    eventCount++;
                    lastAction = args.Action;
                };

                var items = new List<DatabaseInfo>
                {
                    new DatabaseInfo { Name = "DB1" },
                    new DatabaseInfo { Name = "DB2" },
                    new DatabaseInfo { Name = "DB3" }
                };

                collection.ReplaceRange(items);

                Assert(eventCount == 1, $"Expected eventCount 1, got {eventCount}");
                Assert(lastAction == NotifyCollectionChangedAction.Reset, $"Expected action Reset, got {lastAction}");
                Assert(collection.Count == 3, $"Expected count 3, got {collection.Count}");
            });

            await RunAsyncTest("LoadDatabasesAsync_FiresSingleCollectionChangedEvent", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "DB1", Collation = "Collation1" },
                        new DatabaseInfo { Name = "DB2", Collation = "Collation2" },
                        new DatabaseInfo { Name = "DB3", Collation = "Collation3" }
                    }
                };

                var vm = new MainViewModel(mockService);
                int collectionChangedCount = 0;
                vm.Databases.CollectionChanged += (s, e) =>
                {
                    collectionChangedCount++;
                };

                bool result = await vm.LoadDatabasesAsync();

                Assert(result == true, "Expected LoadDatabasesAsync to return true");
                Assert(collectionChangedCount == 1, $"Expected collectionChangedCount 1, got {collectionChangedCount}");
                Assert(vm.Databases.Count == 3, $"Expected 3 databases in collection, got {vm.Databases.Count}");
                Assert(mockService.GetDatabasesCount == 1, $"Expected GetDatabasesCount 1, got {mockService.GetDatabasesCount}");
            });

            await RunAsyncTest("LoadDatabasesAsync_WhenExceptionThrown_ClearsDatabasesAndReturnsFalse", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    ThrowOnGetDatabases = true
                };

                var vm = new MainViewModel(mockService);
                vm.Databases.Add(new DatabaseInfo { Name = "OldDB" });

                bool result = await vm.LoadDatabasesAsync();

                Assert(result == false, "Expected LoadDatabasesAsync to return false on exception");
                Assert(vm.Databases.Count == 0, $"Expected Databases to be cleared, but count was {vm.Databases.Count}");
                Assert(vm.StatusMessage.Contains("Failed to load databases"), $"Expected StatusMessage to contain error details, got '{vm.StatusMessage}'");
            });

            RunSyncTest("RefreshDatabasesCommand_GatedByIsConnectedAndIsNotBusy", () =>
            {
                var vm = new MainViewModel(new MockDatabaseService());
                Assert(vm.RefreshDatabasesCommand != null, "RefreshDatabasesCommand must be initialized");
                Assert(!vm.RefreshDatabasesCommand!.CanExecute(null), "RefreshDatabasesCommand must be disabled when disconnected");

                vm.IsConnected = true;
                Assert(vm.RefreshDatabasesCommand.CanExecute(null), "RefreshDatabasesCommand must be enabled when connected and not busy");

                vm.IsBusy = true;
                Assert(!vm.RefreshDatabasesCommand.CanExecute(null), "RefreshDatabasesCommand must be disabled when busy");

                vm.IsBusy = false;
                Assert(vm.RefreshDatabasesCommand.CanExecute(null), "RefreshDatabasesCommand must re-enable when no longer busy");

                vm.Disconnect();
                Assert(!vm.RefreshDatabasesCommand.CanExecute(null), "RefreshDatabasesCommand must be disabled after disconnecting");
            });

            await RunAsyncTest("RefreshDatabasesAsync_ReloadsInPlace_AndPreservesSelectedDatabaseCaseInsensitively", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "SalesDB", Collation = "SQL_Latin1_General_CP1_CI_AS", Size = "120 MB" },
                        new DatabaseInfo { Name = "InventoryDB", Collation = "SQL_Latin1_General_CP1_CI_AS", Size = "80 MB" }
                    },
                    DefaultBackupDirectoryToReturn = @"D:\SQLServer\Backups"
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();

                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = @"E:\CustomBackups\Nightly";
                vm.SetStatus("Stale error", "Stale tooltip", "Stale detailed error");

                var updatedSalesDb = new DatabaseInfo { Name = "salesdb", Collation = "Latin1_General_CI_AS", Size = "150 MB" };
                var newAnalyticsDb = new DatabaseInfo { Name = "AnalyticsDB", Collation = "SQL_Latin1_General_CP1_CI_AS", Size = "40 MB" };
                mockService.DatabasesToReturn = new List<DatabaseInfo> { newAnalyticsDb, updatedSalesDb };

                int resetCount = 0;
                vm.Databases.CollectionChanged += (s, e) =>
                {
                    if (e.Action == NotifyCollectionChangedAction.Reset)
                    {
                        resetCount++;
                    }
                };

                await vm.RefreshDatabasesAsync();

                Assert(vm.IsConnected, "IsConnected must remain true after RefreshDatabasesAsync");
                Assert(!vm.IsBusy, "IsBusy must reset to false after RefreshDatabasesAsync");
                Assert(resetCount == 1, $"Expected exactly 1 Reset notification during refresh, got {resetCount}");
                Assert(vm.Databases.Count == 2, $"Expected 2 databases after refresh, got {vm.Databases.Count}");
                Assert(ReferenceEquals(vm.SelectedDatabase, updatedSalesDb), "SelectedDatabase must rebind to the refreshed DatabaseInfo instance matching by case-insensitive Name");
                Assert(vm.SelectedDatabase?.Size == "150 MB", $"Expected refreshed Size '150 MB', got '{vm.SelectedDatabase?.Size}'");
                Assert(vm.BackupDirectory == @"E:\CustomBackups\Nightly", "RefreshDatabasesAsync must preserve custom BackupDirectory");
                Assert(vm.ProcessCommand.CanExecute(null), "ProcessCommand must remain enabled when SelectedDatabase and TargetCollation are preserved");
                Assert(!vm.HasDetailedError, "Successful RefreshDatabasesAsync must clear stale DetailedError via SetStatus");
                Assert(vm.StatusMessage.Contains("refreshed", StringComparison.OrdinalIgnoreCase), $"Expected StatusMessage to confirm catalog refresh, got '{vm.StatusMessage}'");
            });

            await RunAsyncTest("LoadDatabasesAsync_ClearsSelectedDatabaseAndDisablesProcessCommand_WhenDroppedOrFaulted", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "DroppedDB", Collation = "SQL_Latin1_General_CP1_CI_AS" },
                        new DatabaseInfo { Name = "RetainedDB", Collation = "SQL_Latin1_General_CP1_CI_AS" }
                    }
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                Assert(vm.ProcessCommand.CanExecute(null), "ProcessCommand should be enabled initially");

                // 1. Server drops DroppedDB
                mockService.DatabasesToReturn = new List<DatabaseInfo>
                {
                    new DatabaseInfo { Name = "RetainedDB", Collation = "SQL_Latin1_General_CP1_CI_AS" }
                };
                await vm.RefreshDatabasesAsync();

                Assert(vm.SelectedDatabase == null, "SelectedDatabase must be cleared when dropped on server");
                Assert(!vm.ProcessCommand.CanExecute(null), "ProcessCommand must be disabled when SelectedDatabase is cleared");

                // 2. Reselect RetainedDB, then simulate fault during refresh
                vm.SelectedDatabase = vm.Databases[0];
                Assert(vm.ProcessCommand.CanExecute(null), "ProcessCommand should re-enable after selecting RetainedDB");

                mockService.ThrowOnGetDatabases = true;
                await vm.RefreshDatabasesAsync();

                Assert(vm.Databases.Count == 0, "Databases should be cleared when GetDatabasesAsync faults");
                Assert(vm.SelectedDatabase == null, "SelectedDatabase must be cleared when GetDatabasesAsync faults");
                Assert(!vm.ProcessCommand.CanExecute(null), "ProcessCommand must be disabled when GetDatabasesAsync faults");
                Assert(vm.StatusMessage.Contains("Failed to load databases"), $"Expected error status on faulted refresh, got '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ConnectAsync_PreservesCustomBackupDirectoryOnReconnect_AndRepopulatesWhenCleared", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "DB1" } },
                    DefaultBackupDirectoryToReturn = @"D:\ServerDefault\Backups"
                };

                var vm = new MainViewModel(mockService);

                // Initial connect populates server default backup path
                await vm.ConnectAsync();
                Assert(vm.BackupDirectory == @"D:\ServerDefault\Backups", $"Expected server default path on initial connect, got '{vm.BackupDirectory}'");

                // User enters a custom backup path, then disconnects and reconnects
                vm.BackupDirectory = @"Z:\DBA\CustomBackups";
                vm.Disconnect();
                mockService.DefaultBackupDirectoryToReturn = @"E:\AnotherServerDefault\Backups";
                await vm.ConnectAsync();
                Assert(vm.BackupDirectory == @"Z:\DBA\CustomBackups", $"Expected custom BackupDirectory to be preserved on reconnect, got '{vm.BackupDirectory}'");

                // Clearing BackupDirectory to whitespace falls back to server default on reconnect
                vm.BackupDirectory = "   ";
                vm.Disconnect();
                await vm.ConnectAsync();
                Assert(vm.BackupDirectory == @"E:\AnotherServerDefault\Backups", $"Expected server default BackupDirectory when custom path was cleared, got '{vm.BackupDirectory}'");
            });

            await RunAsyncTest("ConnectAsync_WhenLoadDatabasesFails_DefersIsConnectedToFalseAndPreservesErrorStatus", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    ThrowOnGetDatabases = true
                };

                var vm = new MainViewModel(mockService);
                Assert(vm.IsConnected == false, "Expected IsConnected to be false initially");

                await vm.ConnectAsync();

                Assert(vm.IsConnected == false, "Expected IsConnected to remain false when database load fails");
                Assert(vm.StatusMessage.Contains("Failed to load databases"), $"Expected StatusMessage to retain database error, got '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ConnectAsync_WhenLoadDatabasesSucceeds_SetsIsConnectedToTrueAndStatusReady", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "DB1" } }
                };

                var vm = new MainViewModel(mockService);
                Assert(vm.IsConnected == false, "Expected IsConnected to be false initially");

                await vm.ConnectAsync();

                Assert(vm.IsConnected == true, "Expected IsConnected to be true when connection and database load succeed");
                Assert(vm.StatusMessage == "Connected to server. Database operations panel unlocked.", $"Expected StatusMessage to announce operations panel unlock, got '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_UpdatesCollationInMemory_WithoutCallingLoadDatabasesAsync", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "DB1", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                int getDatabasesCallCountAfterLoad = mockService.GetDatabasesCount;

                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS_KS_WS";

                string? propertyChangedName = null;
                vm.SelectedDatabase.PropertyChanged += (s, e) =>
                {
                    propertyChangedName = e.PropertyName;
                };

                await vm.ProcessCollationChangeAsync();

                Assert(vm.SelectedDatabase.Collation == "Latin1_General_100_CI_AS_KS_WS", "Collation did not update in memory");
                Assert(propertyChangedName == nameof(DatabaseInfo.Collation), $"Expected PropertyChanged event for Collation, got {propertyChangedName}");
                Assert(mockService.GetDatabasesCount == getDatabasesCallCountAfterLoad, "GetDatabasesAsync was unexpectedly called during collation change!");
                Assert(mockService.AlterCollationCount == 1, "AlterCollationCount expected to be 1");
                Assert(ReferenceEquals(initialDb, vm.SelectedDatabase), "SelectedDatabase reference changed unexpectedly");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_ClearsDetailedErrorAndStatusToolTip_OnSuccess", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "DB1", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();

                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS_KS_WS";

                // Seed prior error state and tooltip
                vm.SetStatus("Prior error message", "Prior error tooltip", "Prior detailed error diagnostics");
                Assert(vm.HasDetailedError == true, "Expected HasDetailedError to be true before collation change");
                Assert(vm.DetailedError == "Prior detailed error diagnostics", "Expected DetailedError to be populated before collation change");
                Assert(vm.StatusToolTip == "Prior error tooltip", "Expected StatusToolTip to be populated before collation change");
                Assert(vm.EffectiveStatusToolTip == "Prior error tooltip", "Expected EffectiveStatusToolTip to match StatusToolTip before collation change");

                var notifiedProperties = new List<string>();
                vm.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != null)
                    {
                        notifiedProperties.Add(e.PropertyName);
                    }
                };

                await vm.ProcessCollationChangeAsync();

                string expectedSuccessStatus = "Database default collation updated to 'Latin1_General_100_CI_AS_KS_WS'. 0 existing user columns kept prior collations.";
                Assert(vm.StatusMessage == expectedSuccessStatus, $"Expected StatusMessage '{expectedSuccessStatus}', got '{vm.StatusMessage}'");
                Assert(vm.DetailedError == null, $"Expected DetailedError to be null after successful collation change, got '{vm.DetailedError}'");
                Assert(vm.HasDetailedError == false, "Expected HasDetailedError to be false after successful collation change");
                Assert(vm.StatusToolTip == null, $"Expected StatusToolTip to be null after successful collation change, got '{vm.StatusToolTip}'");
                Assert(vm.EffectiveStatusToolTip == expectedSuccessStatus, $"Expected EffectiveStatusToolTip to fallback to StatusMessage, got '{vm.EffectiveStatusToolTip}'");
                Assert(notifiedProperties.Contains(nameof(MainViewModel.HasDetailedError)), "Expected PropertyChanged event for HasDetailedError");
                Assert(notifiedProperties.Contains(nameof(MainViewModel.EffectiveStatusToolTip)), "Expected PropertyChanged event for EffectiveStatusToolTip");
            });

            RunSyncTest("MainViewModel_IsConnected_DefaultsToFalse_AndNotifiesPropertyChanged", () =>
            {
                var vm = new MainViewModel(new MockDatabaseService());
                Assert(vm.IsConnected == false, "Expected IsConnected to default to false");

                var notifiedProperties = new List<string>();
                vm.PropertyChanged += (sender, args) =>
                {
                    if (args.PropertyName != null)
                    {
                        notifiedProperties.Add(args.PropertyName);
                    }
                };

                vm.IsConnected = true;

                Assert(vm.IsConnected == true, "Expected IsConnected to be true after setting");
                Assert(notifiedProperties.Contains(nameof(MainViewModel.IsConnected)), $"Expected PropertyChanged for 'IsConnected', got '{string.Join(", ", notifiedProperties)}'");
                Assert(notifiedProperties.Contains(nameof(MainViewModel.CanEditConnectionParameters)), $"Expected PropertyChanged for 'CanEditConnectionParameters', got '{string.Join(", ", notifiedProperties)}'");
                Assert(!notifiedProperties.Contains("CanEditConnection"), "Did not expect PropertyChanged for deleted 'CanEditConnection'");
            });

            await RunAsyncTest("ConnectAsync_UpdatesIsConnectedState_OnSuccessAndFailure", async () =>
            {
                var mockService = new MockDatabaseService();
                var vm = new MainViewModel(mockService);

                Assert(vm.IsConnected == false, "IsConnected should be false initially");

                await vm.ConnectAsync();
                Assert(vm.IsConnected == true, "IsConnected should be true after successful connect");

                // Test failure
                var failingService = new FailingMockDatabaseService();
                var failingVm = new MainViewModel(failingService);
                await failingVm.ConnectAsync();
                Assert(failingVm.IsConnected == false, "IsConnected should be false after failed connect");
            });

            RunSyncTest("CreateDefaultDatabaseService_InstantiatesDatabaseServiceDirectly", () =>
            {
                var vm = new MainViewModel();
                Assert(vm != null, "Expected MainViewModel to be instantiated using default constructor without reflection.");
            });

            await RunAsyncTest("LoadDatabasesAsync_PassesCancellationTokenToDatabaseService", async () =>
            {
                var mockService = new MockDatabaseService();
                var vm = new MainViewModel(mockService);
                using var cts = new CancellationTokenSource();
                var token = cts.Token;

                bool result = await vm.LoadDatabasesAsync(token);
                Assert(result == true, "Expected LoadDatabasesAsync with CancellationToken to return true");
                Assert(mockService.GetDatabasesCount == 1, "Expected GetDatabasesAsync to be called once");

                using var canceledCts = new CancellationTokenSource();
                canceledCts.Cancel();
                bool caughtCancellation = false;
                try
                {
                    await vm.LoadDatabasesAsync(canceledCts.Token);
                }
                catch (OperationCanceledException)
                {
                    caughtCancellation = true;
                }

                Assert(caughtCancellation, "Expected OperationCanceledException when LoadDatabasesAsync is called with a canceled token");
                Assert(mockService.GetDatabasesCount == 1, "Expected GetDatabasesCount to remain 1 after cancellation prior to database query");
                Assert(vm.StatusMessage == "Operation cancelled by user.", "Expected StatusMessage to be 'Operation cancelled by user.'");
            });

            await RunAsyncTest("RefreshDatabasesAsync_WhenCancelledViaCancelCommand_CatchesCancellationAndKeepsSelectionIntact", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "PrimaryDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var refreshStarted = new TaskCompletionSource<bool>();
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];

                mockService.OnGetDatabases = async token =>
                {
                    refreshStarted.SetResult(true);
                    var tcs = new TaskCompletionSource<bool>();
                    using var reg = token.Register(() => tcs.TrySetCanceled(token));
                    await tcs.Task;
                };

                var refreshTask = vm.RefreshDatabasesAsync();
                await refreshStarted.Task;

                Assert(vm.IsBusy, "IsBusy must be true while RefreshDatabasesAsync is in progress");
                Assert(!vm.IsConnecting, "IsConnecting must remain false while refreshing an active connection");
                Assert(!vm.RefreshDatabasesCommand.CanExecute(null), "RefreshDatabasesCommand must be disabled while refresh is in progress");
                Assert(vm.CancelCommand.CanExecute(null), "CancelCommand must be enabled while refresh is in progress");

                vm.CancelCommand.Execute(null);
                await refreshTask;

                Assert(!vm.IsBusy, "IsBusy must reset to false after cancelling refresh");
                Assert(vm.IsConnected, "IsConnected must remain true after cancelling refresh");
                Assert(vm.Databases.Count == 1 && ReferenceEquals(vm.Databases[0], initialDb), "Existing Databases collection must remain intact when refresh is cancelled");
                Assert(ReferenceEquals(vm.SelectedDatabase, initialDb), "SelectedDatabase must remain intact when refresh is cancelled");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Expected cancellation StatusMessage, got '{vm.StatusMessage}'");
            });

            RunSyncTest("MainWindowXaml_RefreshDatabasesButton_LayoutAndAccessibility_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);

                var selectDbCombo = doc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "ComboBox" &&
                    e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "SelectDatabaseInput"));
                Assert(selectDbCombo != null, "MainWindow.xaml must declare SelectDatabaseInput ComboBox");

                var btnRefresh = doc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Button" &&
                    e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "btnRefreshDatabases"));
                Assert(btnRefresh != null, "MainWindow.xaml must declare btnRefreshDatabases Button");

                var parentGrid = selectDbCombo!.Parent;
                Assert(parentGrid != null && parentGrid.Name.LocalName == "Grid", "SelectDatabaseInput must be placed inside a Grid");
                Assert(ReferenceEquals(parentGrid, btnRefresh!.Parent), "SelectDatabaseInput and btnRefreshDatabases must share the same two-column Grid");

                var colDefs = parentGrid!.Elements()
                    .Where(e => e.Name.LocalName == "Grid.ColumnDefinitions")
                    .SelectMany(e => e.Elements().Where(c => c.Name.LocalName == "ColumnDefinition"))
                    .ToList();
                Assert(colDefs.Count == 2, $"Database selector Grid must define 2 columns, got {colDefs.Count}");
                Assert(colDefs[0].Attribute("Width")?.Value == "*", $"First column must be Width='*', got '{colDefs[0].Attribute("Width")?.Value}'");
                Assert(colDefs[1].Attribute("Width")?.Value == "Auto", $"Second column must be Width='Auto', got '{colDefs[1].Attribute("Width")?.Value}'");

                Assert((selectDbCombo.Attribute("Grid.Column")?.Value ?? "0") == "0", "SelectDatabaseInput must be in Grid.Column='0'");
                Assert(btnRefresh.Attribute("Grid.Column")?.Value == "1", "btnRefreshDatabases must be in Grid.Column='1'");

                var refreshContent = btnRefresh.Attribute("Content")?.Value;
                var refreshCommand = btnRefresh.Attribute("Command")?.Value;
                var refreshStyle = btnRefresh.Attribute("Style")?.Value;
                var refreshMinHeight = btnRefresh.Attribute("MinHeight")?.Value;
                var refreshAutomationName = btnRefresh.Attributes().FirstOrDefault(a =>
                    (a.Name.LocalName == "Name" && a.Name.NamespaceName.Contains("AutomationProperties")) ||
                    a.Name.ToString().Contains("AutomationProperties.Name"))?.Value;
                var refreshHelpText = btnRefresh.Attributes().FirstOrDefault(a =>
                    (a.Name.LocalName == "HelpText" && a.Name.NamespaceName.Contains("AutomationProperties")) ||
                    a.Name.ToString().Contains("AutomationProperties.HelpText"))?.Value;

                Assert(refreshContent == "Refresh", $"btnRefreshDatabases Content must be 'Refresh', got '{refreshContent}'");
                Assert(refreshCommand == "{Binding RefreshDatabasesCommand}", $"btnRefreshDatabases Command must bind to RefreshDatabasesCommand, got '{refreshCommand}'");
                Assert(refreshStyle == "{StaticResource SecondaryButton}", $"btnRefreshDatabases Style must use SecondaryButton, got '{refreshStyle}'");
                Assert(refreshMinHeight == "24", $"btnRefreshDatabases MinHeight must be '24', got '{refreshMinHeight}'");
                Assert(refreshAutomationName == "Refresh", $"btnRefreshDatabases AutomationProperties.Name must match visible Content 'Refresh' per WCAG 2.2 SC 2.5.3, got '{refreshAutomationName}'");
                Assert(refreshAutomationName == refreshContent, "btnRefreshDatabases AutomationProperties.Name must equal Content");
                Assert(!string.IsNullOrWhiteSpace(refreshHelpText), "btnRefreshDatabases must declare non-empty AutomationProperties.HelpText");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_HaltsBeforeBackup_WhenActiveSessionsExist", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "ActiveDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    PreflightReportToReturn = new PreflightReport
                    {
                        ActiveSessions = new List<ActiveSessionInfo>
                        {
                            new ActiveSessionInfo { SessionId = 55, LoginName = "app_user", HostName = "WORKSTATION1", ProgramName = "AppClient", Status = "running" }
                        }
                    }
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS_KS_WS";

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 0, "Backup should NOT have been performed when active sessions exist!");
                Assert(mockService.AlterCollationCount == 0, "Alter Collation should NOT have been performed when active sessions exist!");
                Assert(vm.StatusMessage.Contains("Process failed before backup"), $"Expected status message to indicate failure before backup, got: '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_HaltsBeforeBackup_WhenSchemaDependenciesExist", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "SchemaDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    PreflightReportToReturn = new PreflightReport
                    {
                        SchemaDependencies = new List<SchemaDependencyInfo>
                        {
                            new SchemaDependencyInfo { ObjectName = "vw_Orders", ObjectType = "Schema-Bound Object", SchemaName = "dbo", Details = "Definition is schema-bound (VIEW)." },
                            new SchemaDependencyInfo { ObjectName = "tbl_Users.FullAddress", ObjectType = "Computed Column", SchemaName = "dbo", Details = "Computed column expression: [Street] + [City]" }
                        }
                    }
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS_KS_WS";

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 0, "Backup should NOT have been performed when schema dependencies exist!");
                Assert(mockService.AlterCollationCount == 0, "Alter Collation should NOT have been performed when schema dependencies exist!");
                Assert(vm.StatusMessage.Contains("Process failed before backup"), $"Expected status message to indicate failure before backup, got: '{vm.StatusMessage}'");
            });

            RunSyncTest("PreflightReport_GetDiagnosticSummary_FormatsDetailsCorrectly", () =>
            {
                var report = new PreflightReport
                {
                    DatabaseName = "TestDiagDB",
                    ActiveSessions = new List<ActiveSessionInfo>
                    {
                        new ActiveSessionInfo { SessionId = 60, LoginName = "db_admin", HostName = "SERVER1", ProgramName = "SSMS", Status = "sleeping" }
                    },
                    SchemaDependencies = new List<SchemaDependencyInfo>
                    {
                        new SchemaDependencyInfo { ObjectName = "FK_Orders_Users", ObjectType = "Foreign Key Constraint", SchemaName = "dbo", Details = "Table 'Orders' references 'Users'." }
                    }
                };

                string summary = report.GetDiagnosticSummary();
                Assert(summary.Contains("FAILED (Blocking items found)"), "Summary should indicate failure");
                Assert(summary.Contains("Session ID: 60"), "Summary should include session ID");
                Assert(summary.Contains("FK_Orders_Users"), "Summary should include foreign key constraint name");
            });

            RunSyncTest("DatabaseService_EvaluatePermissions_Fails_WhenBackupDatabasePermissionMissing", () =>
            {
                var report = new PreflightReport { DatabaseName = "TestDB" };
                DatabaseService.EvaluatePermissions(new[] { "ALTER" }, report);

                Assert(report.HasMissingPermissions, "Report should have missing permissions when BACKUP DATABASE is missing.");
                Assert(report.HasBlockingConditions, "Report should have blocking conditions when BACKUP DATABASE is missing.");
                Assert(report.MissingPermissions.Count == 1, $"Expected 1 missing permission, got {report.MissingPermissions.Count}");
                Assert(report.MissingPermissions[0].Contains("BACKUP DATABASE"), "Missing permission should mention BACKUP DATABASE.");
                Assert(report.MissingPermissions[0].Contains("User lacks required database backup privileges"), "Missing permission should state lack of database backup privileges.");

                string summary = report.GetDiagnosticSummary();
                Assert(summary.Contains("FAILED (Blocking items found)"), "Diagnostic summary should indicate failure.");
                Assert(summary.Contains("User lacks required database backup privileges"), "Diagnostic summary must state user lacks required database backup privileges.");
            });

            RunSyncTest("DatabaseService_EvaluatePermissions_Fails_WhenAlterPermissionMissing", () =>
            {
                var report = new PreflightReport { DatabaseName = "TestDB" };
                DatabaseService.EvaluatePermissions(new[] { "BACKUP DATABASE" }, report);

                Assert(report.HasMissingPermissions, "Report should have missing permissions when ALTER is missing.");
                Assert(report.HasBlockingConditions, "Report should have blocking conditions when ALTER is missing.");
                Assert(report.MissingPermissions.Count == 1, $"Expected 1 missing permission, got {report.MissingPermissions.Count}");
                Assert(report.MissingPermissions[0].Contains("ALTER"), "Missing permission should mention ALTER.");
            });

            RunSyncTest("DatabaseService_EvaluatePermissions_Fails_WhenBothPermissionsMissing", () =>
            {
                var report = new PreflightReport { DatabaseName = "TestDB" };
                DatabaseService.EvaluatePermissions(Array.Empty<string>(), report);

                Assert(report.HasMissingPermissions, "Report should have missing permissions when both are missing.");
                Assert(report.HasBlockingConditions, "Report should have blocking conditions.");
                Assert(report.MissingPermissions.Count == 2, $"Expected 2 missing permissions, got {report.MissingPermissions.Count}");
                Assert(report.MissingPermissions.Any(p => p.Contains("ALTER")), "Should report missing ALTER permission.");
                Assert(report.MissingPermissions.Any(p => p.Contains("BACKUP DATABASE") && p.Contains("User lacks required database backup privileges")), "Should report missing BACKUP DATABASE permission.");
            });

            RunSyncTest("DatabaseService_EvaluatePermissions_Succeeds_WhenBothPermissionsPresent", () =>
            {
                var report = new PreflightReport { DatabaseName = "TestDB" };
                DatabaseService.EvaluatePermissions(new[] { "ALTER", "BACKUP DATABASE", "BACKUP LOG" }, report);

                Assert(!report.HasMissingPermissions, "Report should have no missing permissions when both ALTER and BACKUP DATABASE are granted.");
                Assert(report.MissingPermissions.Count == 0, "MissingPermissions should be empty.");
                Assert(!report.HasBlockingConditions, "Report should have no blocking conditions.");
                Assert(report.IsValid, "Report should be valid.");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_HaltsBeforeBackup_WhenBackupDatabasePermissionMissing", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "NoBackupPermDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var preflightReport = new PreflightReport { DatabaseName = "NoBackupPermDb" };
                DatabaseService.EvaluatePermissions(new[] { "ALTER" }, preflightReport);

                Assert(preflightReport.HasBlockingConditions, "PreflightReport should have blocking conditions when BACKUP DATABASE permission is missing.");
                Assert(preflightReport.HasMissingPermissions, "PreflightReport should flag missing permissions.");
                Assert(preflightReport.MissingPermissions.Any(p => p.Contains("BACKUP DATABASE") && p.Contains("User lacks required database backup privileges")), "Missing permissions must describe missing BACKUP DATABASE privilege.");

                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    PreflightReportToReturn = preflightReport
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS_KS_WS";

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 0, "Backup must NOT execute when user lacks BACKUP DATABASE permission!");
                Assert(mockService.AlterCollationCount == 0, "Alter Collation must NOT execute when preflight fails!");
                Assert(vm.StatusMessage.Contains("Pre-flight validation failed"), $"Expected status message to indicate preflight failure, got: '{vm.StatusMessage}'");
                Assert(vm.DetailedError != null && vm.DetailedError.Contains("User lacks required database backup privileges"), $"DetailedError should state user lacks required database backup privileges, got: '{vm.DetailedError}'");
            });

            await RunAsyncTest("ConnectAsync_DisablesConnectionParameters_And_UpdatesButtonText_WhenConnected", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "DB1" } }
                };

                var vm = new MainViewModel(mockService);

                Assert(!vm.IsConnected, "Initial IsConnected should be false");
                Assert(vm.ConnectButtonText == "Connect", $"Expected button text 'Connect', got '{vm.ConnectButtonText}'");
                Assert(vm.CanEditConnectionParameters, "CanEditConnectionParameters should be true initially");

                vm.SelectedAuthenticationType = "SQL Server Authentication";
                Assert(vm.CanEditSqlCredentials, "CanEditSqlCredentials should be true for SQL Auth when disconnected");

                await vm.ConnectAsync();

                Assert(vm.IsConnected, "IsConnected should be true after successful connection");
                Assert(vm.ConnectButtonText == "Disconnect", $"Expected button text 'Disconnect', got '{vm.ConnectButtonText}'");
                Assert(!vm.CanEditConnectionParameters, "CanEditConnectionParameters should be false after connecting");
                Assert(!vm.CanEditSqlCredentials, "CanEditSqlCredentials should be false after connecting");
            });

            await RunAsyncTest("Disconnect_ResetsConnectionState_ClearsDatabases_And_EnablesConnectionParameters", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "DB1" },
                        new DatabaseInfo { Name = "DB2" }
                    }
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();

                Assert(vm.IsConnected, "IsConnected should be true after connecting");
                Assert(vm.Databases.Count == 2, $"Expected 2 databases, got {vm.Databases.Count}");
                vm.SelectedDatabase = vm.Databases[0];

                await vm.ConnectAsync();

                Assert(!vm.IsConnected, "IsConnected should be false after disconnect");
                Assert(vm.Databases.Count == 0, "Databases should be cleared after disconnect");
                Assert(vm.SelectedDatabase == null, "SelectedDatabase should be null after disconnect");
                Assert(vm.ConnectButtonText == "Connect", $"Expected button text 'Connect', got '{vm.ConnectButtonText}'");
                Assert(vm.CanEditConnectionParameters, "CanEditConnectionParameters should be true after disconnect");
                Assert(vm.StatusMessage == "Disconnected from server. Database operations panel locked.", $"Expected 'Disconnected from server. Database operations panel locked.', got '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ToggleConnectionCommand_DisconnectsWhenConnected_AndConnectsWhenDisconnected", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "ToggleDB" } }
                };

                var vm = new MainViewModel(mockService);

                // Execute command to Connect
                if (vm.ConnectCommand.CanExecute(null))
                {
                    vm.ConnectCommand.Execute(null);
                }
                // Allow async Task execution to finish
                await Task.Delay(50);

                Assert(vm.IsConnected, "IsConnected should be true after executing ConnectCommand");

                // Execute command to Disconnect
                if (vm.ConnectCommand.CanExecute(null))
                {
                    vm.ConnectCommand.Execute(null);
                }
                await Task.Delay(50);

                Assert(!vm.IsConnected, "IsConnected should be false after executing ConnectCommand second time");
            });

            RunSyncTest("CanEditConnectionParameters_ReturnsFalse_WhenBusyOrConnected", () =>
            {
                var vm = new MainViewModel(new MockDatabaseService());

                // Disconnected and Not Busy -> Can Edit
                vm.IsBusy = false;
                vm.IsConnected = false;
                Assert(vm.CanEditConnectionParameters, "Should be editable when not busy and not connected");

                // Busy and Disconnected -> Cannot Edit
                vm.IsBusy = true;
                vm.IsConnected = false;
                Assert(!vm.CanEditConnectionParameters, "Should not be editable when busy");

                // Not Busy and Connected -> Cannot Edit
                vm.IsBusy = false;
                vm.IsConnected = true;
                Assert(!vm.CanEditConnectionParameters, "Should not be editable when connected");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_DisplaysExplicitWarning_WhenMultiUserResetFails", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "LockDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    ShouldAlterCollationThrow = true,
                    ShouldTrySetMultiUserFail = true
                };

                var vm = new MainViewModel(mockService);
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.TrySetMultiUserCount == 1, $"Expected at most 1 MULTI_USER attempt during emergency recovery, got {mockService.TrySetMultiUserCount}!");
                Assert(vm.StatusMessage.Contains("WARNING: Database remains locked in SINGLE_USER mode."), $"Status message should include explicit SINGLE_USER lock warning, got: '{vm.StatusMessage}'");
                Assert(vm.StatusMessage.Contains("Table constraint violation"), $"Status message should include primary error details, got: '{vm.StatusMessage}'");
                Assert(vm.StatusMessage.Contains("Connection reset failed"), $"Status message should include secondary reset failure details, got: '{vm.StatusMessage}'");
                Assert(vm.HasDetailedError == true, "HasDetailedError should be true when emergency reset fails");
                Assert(!string.IsNullOrEmpty(vm.DetailedError), "DetailedError should be populated when emergency reset fails");
                Assert(vm.DetailedError.Contains("WARNING: Database remains locked in SINGLE_USER mode."), $"DetailedError should contain lock warning, got: '{vm.DetailedError}'");
                Assert(vm.StatusToolTip == vm.StatusMessage, $"StatusToolTip should match StatusMessage, got: '{vm.StatusToolTip}'");
                Assert(vm.ShowErrorDetailsCommand.CanExecute(null) == true, "ShowErrorDetailsCommand should be executable when HasDetailedError is true");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_ConfirmsMultiUserRestored_WhenEmergencyResetSucceeds", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "RecoverDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    ShouldAlterCollationThrow = true,
                    ShouldTrySetMultiUserFail = false
                };

                var vm = new MainViewModel(mockService);
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.TrySetMultiUserCount == 1, $"Expected at most 1 MULTI_USER attempt during recovery, got {mockService.TrySetMultiUserCount}!");
                Assert(!mockService.LastRestoreCancellationToken.IsCancellationRequested, "RestoreDatabaseAsync must receive an uncancelled token during error recovery!");
                Assert(mockService.IsMultiUser, "Database should be restored to MULTI_USER mode!");
                Assert(vm.StatusMessage.Contains("Database restored to MULTI_USER mode successfully"), $"Status message should confirm MULTI_USER restoration, got: '{vm.StatusMessage}'");
                Assert(vm.StatusMessage.Contains("Table constraint violation"), $"Status message should include primary error details, got: '{vm.StatusMessage}'");
                Assert(vm.HasDetailedError == true, "HasDetailedError should be true after successful auto-restore");
                Assert(!string.IsNullOrEmpty(vm.DetailedError), "DetailedError should be populated after successful auto-restore");
                Assert(vm.DetailedError.Contains("Table constraint violation"), $"DetailedError should contain primary error details, got: '{vm.DetailedError}'");
                Assert(vm.DetailedError.Contains("Database was restored to MULTI_USER mode successfully from backup"), $"DetailedError should contain restore confirmation, got: '{vm.DetailedError}'");
                Assert(vm.StatusToolTip == vm.StatusMessage, $"StatusToolTip should match StatusMessage, got: '{vm.StatusToolTip}'");
                Assert(vm.ShowErrorDetailsCommand.CanExecute(null) == true, "ShowErrorDetailsCommand should be executable when HasDetailedError is true");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_AutoRestoreSuccess_PopulatesTooltipAndLockWarning_WhenLockStateDetected", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "LockWarningDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    ShouldAlterCollationThrow = true,
                    ShouldTrySetMultiUserFail = true
                };

                var vm = new MainViewModel(mockService);
                string? capturedErrorDetails = null;
                vm.ShowErrorDetailsHandler = details => capturedErrorDetails = details;

                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                await vm.ProcessCollationChangeAsync();

                Assert(vm.StatusMessage.Contains("WARNING: Database remains locked in SINGLE_USER mode."), $"Status message should include single-user lock warning, got: '{vm.StatusMessage}'");
                Assert(vm.StatusToolTip == vm.StatusMessage, $"StatusToolTip should match StatusMessage, got: '{vm.StatusToolTip}'");
                Assert(vm.HasDetailedError == true, "HasDetailedError must be true after successful auto-restore with lock warning");
                Assert(!string.IsNullOrEmpty(vm.DetailedError), "DetailedError must be populated");
                Assert(vm.DetailedError.Contains("WARNING: Database remains locked in SINGLE_USER mode."), "DetailedError must contain single-user lock warning");
                Assert(vm.DetailedError.Contains("Table constraint violation"), "DetailedError must contain primary error text");
                Assert(vm.ShowErrorDetailsCommand.CanExecute(null) == true, "ShowErrorDetailsCommand must be executable");

                vm.ShowErrorDetailsCommand.Execute(null);
                Assert(capturedErrorDetails == vm.DetailedError, "ShowErrorDetailsHandler should receive the formatted DetailedError text");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_AutoRestoreSuccess_EnablesShowErrorDetailsCommand_AndPassesDiagnostics", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "DetailsDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    ShouldAlterCollationThrow = true,
                    ShouldTrySetMultiUserFail = false
                };

                var vm = new MainViewModel(mockService);
                string? capturedDetails = null;
                vm.ShowErrorDetailsHandler = details => capturedDetails = details;

                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                await vm.ProcessCollationChangeAsync();

                Assert(vm.HasDetailedError == true, "HasDetailedError must be true");
                Assert(vm.StatusToolTip != null, "StatusToolTip must be populated");
                Assert(vm.StatusToolTip == vm.StatusMessage, "StatusToolTip must match StatusMessage");
                Assert(vm.ShowErrorDetailsCommand.CanExecute(null) == true, "ShowErrorDetailsCommand must be enabled");

                vm.ShowErrorDetailsCommand.Execute(null);
                Assert(capturedDetails != null && capturedDetails.Contains("Database was restored to MULTI_USER mode successfully"),
                    "ShowErrorDetailsHandler should be called with full diagnostic information");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_RollsBackWithUncancelledToken_WhenCancelledAfterBackup", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "CancelRollbackDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };

                var vm = new MainViewModel(mockService);
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                // Simulate cancellation during AlterCollation (which occurs after backup has completed)
                mockService.OnAlterCollation = async token =>
                {
                    mockService.IsMultiUser = false; // Simulate database put in SINGLE_USER mode
                    vm.Cancel();
                    token.ThrowIfCancellationRequested();
                    await Task.CompletedTask;
                };

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 1, "Backup should have completed prior to cancellation.");
                Assert(mockService.RestoreCount == 1, "RestoreDatabaseAsync should be invoked when cancelled after backup.");
                Assert(!mockService.LastRestoreCancellationToken.IsCancellationRequested, "RestoreDatabaseAsync must receive an uncancelled token (CancellationToken.None).");
                Assert(mockService.IsMultiUser, "Database must be restored to MULTI_USER mode.");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Status message should indicate cancellation by user, got: '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_SkipsRollback_WhenCancelledBeforeBackup", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "CancelBeforeBackupDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };

                var vm = new MainViewModel(mockService);
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                // Simulate cancellation before or during backup
                mockService.OnBackupDatabase = async token =>
                {
                    vm.Cancel();
                    token.ThrowIfCancellationRequested();
                    await Task.CompletedTask;
                };

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.RestoreCount == 0, "RestoreDatabaseAsync should NOT be invoked if cancelled before backup completes.");
                Assert(mockService.TrySetMultiUserCount == 0, "TrySetMultiUserAsync should NOT be invoked if cancelled before alteration starts.");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Status message should indicate cancellation by user, got: '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_SkipsMultiUserReset_WhenCancelledDuringPreflight", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "CancelDuringPreflightDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    ShouldTrySetMultiUserFail = true
                };

                var vm = new MainViewModel(mockService);
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                mockService.OnPreflightCheck = async token =>
                {
                    vm.Cancel();
                    token.ThrowIfCancellationRequested();
                    await Task.CompletedTask;
                };

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 0, "BackupDatabaseAsync should NOT be invoked when cancelled during pre-flight.");
                Assert(mockService.RestoreCount == 0, "RestoreDatabaseAsync should NOT be invoked when cancelled during pre-flight.");
                Assert(mockService.AlterCollationCount == 0, "AlterCollationAsync should NOT be invoked when cancelled during pre-flight.");
                Assert(mockService.TrySetMultiUserCount == 0, "TrySetMultiUserAsync should NOT be invoked when cancelled during pre-flight.");
                Assert(!vm.HasDetailedError, "HasDetailedError should be false when pre-alter cancellation skips TrySetMultiUserAsync.");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Status message should indicate cancellation by user, got: '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_SkipsMultiUserReset_WhenCancelledAfterBackupBeforeAlter", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "CancelAfterBackupBeforeAlterDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    ShouldTrySetMultiUserFail = true
                };

                var vm = new MainViewModel(mockService);
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                // Cancel after BackupDatabaseAsync passes its token check so backup completes,
                // triggering cancellation right before AlterCollationAsync starts.
                mockService.BackupProgressSimulator = _ => vm.Cancel();

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 1, "BackupDatabaseAsync should have completed before post-backup cancellation check.");
                Assert(mockService.RestoreCount == 0, "RestoreDatabaseAsync should NOT be invoked when cancelled before alteration/SINGLE_USER starts.");
                Assert(mockService.AlterCollationCount == 0, "AlterCollationAsync should NOT have started.");
                Assert(mockService.TrySetMultiUserCount == 0, "TrySetMultiUserAsync should NOT be invoked when cancelled before AlterCollationAsync starts.");
                Assert(mockService.IsMultiUser, "Database must remain in MULTI_USER mode after restore.");
                Assert(!vm.HasDetailedError, "HasDetailedError should be false when restore succeeds and unnecessary TrySetMultiUserAsync is skipped.");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Status message should indicate cancellation by user, got: '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_SurfacesRestoreFailure_WhenRestoreThrowsDuringCancellation", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "CancelRestoreFailDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    RestoreExceptionToThrow = new InvalidOperationException("Restore disk I/O error occurred."),
                    ShouldTrySetMultiUserFail = false
                };

                var vm = new MainViewModel(mockService);
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                mockService.OnAlterCollation = async token =>
                {
                    vm.Cancel();
                    token.ThrowIfCancellationRequested();
                    await Task.CompletedTask;
                };

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 1, "Backup should have completed prior to cancellation.");
                Assert(mockService.RestoreCount == 1, "RestoreDatabaseAsync should have been called.");
                Assert(mockService.TrySetMultiUserCount == 1, $"Expected 1 MULTI_USER attempt during cancellation restore failure, got {mockService.TrySetMultiUserCount}.");
                Assert(vm.StatusMessage.Contains("CRITICAL: Auto-restore also failed"), $"Expected auto-restore failure message in StatusMessage, got: '{vm.StatusMessage}'");
                Assert(vm.StatusMessage.Contains("Restore disk I/O error occurred"), $"Expected restore error details in StatusMessage, got: '{vm.StatusMessage}'");
                Assert(vm.StatusToolTip != null && vm.StatusToolTip.Contains("CRITICAL: Auto-restore also failed"), "StatusToolTip should contain restore error diagnostics.");
                Assert(vm.HasDetailedError, "HasDetailedError should be true to activate error details dialog.");
                Assert(vm.DetailedError != null && vm.DetailedError.Contains("Restore disk I/O error occurred"), "DetailedError should contain restore error details.");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_SurfacesSingleUserLockWarning_WhenResetThrowsDuringCancellation", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "CancelResetFailDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    RestoreExceptionToThrow = null,
                    ShouldTrySetMultiUserFail = true
                };

                var vm = new MainViewModel(mockService);
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                mockService.OnAlterCollation = async token =>
                {
                    vm.Cancel();
                    token.ThrowIfCancellationRequested();
                    await Task.CompletedTask;
                };

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 1, "Backup should have completed prior to cancellation.");
                Assert(mockService.RestoreCount == 1, "RestoreDatabaseAsync should have succeeded.");
                Assert(mockService.TrySetMultiUserCount == 1, $"Expected 1 MULTI_USER attempt during cancellation reset failure, got {mockService.TrySetMultiUserCount}.");
                Assert(vm.StatusMessage.Contains("WARNING: Database remains locked in SINGLE_USER mode."), $"Expected SINGLE_USER lock warning in StatusMessage, got: '{vm.StatusMessage}'");
                Assert(vm.StatusMessage.Contains("Connection reset failed"), $"Expected reset failure details in StatusMessage, got: '{vm.StatusMessage}'");
                Assert(vm.HasDetailedError, "HasDetailedError should be true when single-user reset fails during cancellation.");
                Assert(vm.DetailedError != null && vm.DetailedError.Contains("Connection reset failed"), "DetailedError should contain reset failure details.");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_SurfacesAggregatedErrors_WhenBothRestoreAndResetFailDuringCancellation", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "CancelBothFailDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    RestoreExceptionToThrow = new InvalidOperationException("Restore disk I/O error occurred."),
                    ShouldTrySetMultiUserFail = true
                };

                var vm = new MainViewModel(mockService);
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                mockService.OnAlterCollation = async token =>
                {
                    vm.Cancel();
                    token.ThrowIfCancellationRequested();
                    await Task.CompletedTask;
                };

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 1, "Backup should have completed prior to cancellation.");
                Assert(mockService.RestoreCount == 1, "RestoreDatabaseAsync should have been attempted.");
                Assert(mockService.TrySetMultiUserCount == 1, $"Expected 1 MULTI_USER attempt when both restore and reset fail, got {mockService.TrySetMultiUserCount}.");
                Assert(vm.StatusMessage.Contains("CRITICAL: Auto-restore also failed"), $"Expected auto-restore failure message in StatusMessage, got: '{vm.StatusMessage}'");
                Assert(vm.StatusMessage.Contains("WARNING: Database remains locked in SINGLE_USER mode."), $"Expected lock warning in StatusMessage, got: '{vm.StatusMessage}'");
                Assert(vm.HasDetailedError, "HasDetailedError should be true when both restore and reset fail.");
                Assert(vm.DetailedError != null && vm.DetailedError.Contains("Restore disk I/O error occurred"), "DetailedError should contain restore error details.");
                Assert(vm.DetailedError != null && vm.DetailedError.Contains("Connection reset failed"), "DetailedError should contain reset error details.");
            });

            await RunAsyncTest("DatabaseService_TrySetMultiUserAsync_ExecutesWithoutCancellation_WhenTokenIsCancelled", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new DatabaseService(logger);
                dbService.SetConnectionString("invalid_server_xyz_12345", "Windows Authentication", "", "");

                using var cts = new CancellationTokenSource();
                cts.Cancel();

                bool wasCanceled = false;
                bool wasOtherException = false;
                try
                {
                    await dbService.TrySetMultiUserAsync("TestDB", cts.Token);
                }
                catch (OperationCanceledException)
                {
                    wasCanceled = true;
                }
                catch (Exception)
                {
                    wasOtherException = true;
                }

                Assert(!wasCanceled, "TrySetMultiUserAsync must not throw OperationCanceledException when called with cancelled token.");
                Assert(wasOtherException, "TrySetMultiUserAsync should attempt connection execution without checking cancellation state.");
            });

            await RunAsyncTest("DatabaseService_TrySetMultiUserAsync_ThrowsException_WhenConnectionFails", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new DatabaseService(logger);
                dbService.SetConnectionString("invalid_server_xyz_12345", "Windows Authentication", "", "");

                bool exceptionThrown = false;
                try
                {
                    await dbService.TrySetMultiUserAsync("TestDB");
                }
                catch (Exception)
                {
                    exceptionThrown = true;
                }

                Assert(exceptionThrown, "TrySetMultiUserAsync must throw an exception when reset command fails (no swallowed exceptions).");
            });

            await RunAsyncTest("DatabaseService_AlterCollationAsync_RaisesAggregateException_WhenResetAlsoFails", async () =>
            {
                using var logger = new LoggerService();
                TestableDatabaseService? dbService = null;
                dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    OnExecuteCommand = (cmd, _) =>
                    {
                        if (cmd.CommandText.Contains("COLLATE"))
                        {
                            dbService!.SimulateConnectionClosed(cmd.Connection);
                            throw new InvalidOperationException("Primary collation error after SINGLE_USER.");
                        }
                        if (cmd.CommandText.Contains("SET MULTI_USER"))
                        {
                            throw new InvalidOperationException("Emergency MULTI_USER reset error.");
                        }
                        return Task.FromResult(0);
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                AggregateException? caughtAggEx = null;
                try
                {
                    await dbService.AlterCollationAsync("TestDB", "Latin1_General_100_CI_AS");
                }
                catch (AggregateException aggEx)
                {
                    caughtAggEx = aggEx;
                }

                Assert(caughtAggEx != null, "AlterCollationAsync must raise an AggregateException when both primary collation and emergency reset fail.");
                Assert(caughtAggEx!.InnerExceptions.Count == 2, $"AggregateException should contain 2 inner exceptions (primary and reset failure), got {caughtAggEx.InnerExceptions.Count}.");
                Assert(caughtAggEx.Message.Contains("emergency MULTI_USER reset failed"), $"AggregateException message should mention emergency reset failure, got: '{caughtAggEx.Message}'");
            });

            await RunAsyncTest("DatabaseService_RestoreDatabaseAsync_RaisesAggregateException_WhenResetAlsoFails", async () =>
            {
                using var logger = new LoggerService();
                TestableDatabaseService? dbService = null;
                dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    OnExecuteCommand = (cmd, _) =>
                    {
                        if (cmd.CommandText.Contains("RESTORE DATABASE"))
                        {
                            dbService!.SimulateConnectionClosed(cmd.Connection);
                            throw new InvalidOperationException("Primary restore error after SINGLE_USER.");
                        }
                        if (cmd.CommandText.Contains("SET MULTI_USER"))
                        {
                            throw new InvalidOperationException("Emergency MULTI_USER reset error.");
                        }
                        return Task.FromResult(0);
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                AggregateException? caughtAggEx = null;
                try
                {
                    await dbService.RestoreDatabaseAsync("TestDB", "/tmp/nonexistent.bak");
                }
                catch (AggregateException aggEx)
                {
                    caughtAggEx = aggEx;
                }

                Assert(caughtAggEx != null, "RestoreDatabaseAsync must raise an AggregateException when both restore and emergency reset fail.");
                Assert(caughtAggEx!.InnerExceptions.Count == 2, $"AggregateException should contain 2 inner exceptions (primary and reset failure), got {caughtAggEx.InnerExceptions.Count}.");
                Assert(caughtAggEx.Message.Contains("emergency MULTI_USER reset failed"), $"AggregateException message should mention emergency reset failure, got: '{caughtAggEx.Message}'");
                Assert(caughtAggEx.Message.Contains("Failed to restore database 'TestDB'"), $"AggregateException message should mention restore database failure, got: '{caughtAggEx.Message}'");
            });

            await RunAsyncTest("DatabaseService_RestoreDatabaseAsync_PreservesStackTrace_WhenEmergencyResetSucceeds", async () =>
            {
                string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"restore_recovery_test_{Guid.NewGuid():N}.log");
                try
                {
                    using var logger = new LoggerService(logPath);
                    var dbService = new EmergencyRecoveryTestDatabaseService(logger);

                    Exception? caughtEx = null;
                    try
                    {
                        await dbService.RestoreDatabaseAsync("TestDB", "/tmp/nonexistent.bak");
                    }
                    catch (Exception ex)
                    {
                        caughtEx = ex;
                    }

                    Assert(caughtEx != null, "RestoreDatabaseAsync must rethrow primary exception when emergency reset succeeds.");
                    Assert(!(caughtEx is AggregateException), $"Expected unwrapped primary exception when reset succeeds, got {caughtEx!.GetType().Name}.");
                    Assert(dbService.TrySetMultiUserCallCount == 1, $"Expected TrySetMultiUserAsync to be called once, got {dbService.TrySetMultiUserCallCount}.");
                    Assert(dbService.LastResetDatabaseName == "TestDB", $"Expected reset database name 'TestDB', got '{dbService.LastResetDatabaseName}'.");
                    Assert(dbService.LastResetCancellationToken == CancellationToken.None, "Emergency MULTI_USER reset must use CancellationToken.None.");
                    Assert(!string.IsNullOrWhiteSpace(caughtEx.StackTrace), "Rethrown exception must retain a non-empty stack trace.");

                    string stackTrace = caughtEx.StackTrace!;
                    int originIdx = stackTrace.IndexOf("SqlConnection", StringComparison.Ordinal);
                    int helperIdx = stackTrace.IndexOf("ExecuteEmergencyMultiUserResetAsync", StringComparison.Ordinal);
                    Assert(originIdx >= 0, $"Rethrown exception stack trace must preserve original throw site frames, got:\n{stackTrace}");
                    Assert(stackTrace.Contains(nameof(DatabaseService.RestoreDatabaseAsync)), $"Rethrown exception stack trace must preserve RestoreDatabaseAsync frame, got:\n{stackTrace}");
                    Assert(helperIdx < 0 || originIdx < helperIdx, $"Original throw frame must precede recovery helper rethrow frame in stack trace, got:\n{stackTrace}");

                    using var cancelledCts = new CancellationTokenSource();
                    cancelledCts.Cancel();
                    bool restoreCanceled = false;
                    try
                    {
                        await dbService.RestoreDatabaseAsync("TestDB", "/tmp/nonexistent.bak", null, cancelledCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        restoreCanceled = true;
                    }

                    Assert(restoreCanceled, "RestoreDatabaseAsync must rethrow OperationCanceledException when cancelled.");
                    Assert(dbService.TrySetMultiUserCallCount == 2, $"Expected TrySetMultiUserAsync to run on cancelled restore as well, got {dbService.TrySetMultiUserCallCount}.");
                    Assert(dbService.LastResetCancellationToken == CancellationToken.None, "Emergency MULTI_USER reset must use CancellationToken.None even when caller token is cancelled.");

                    logger.Flush();

                    string logContent = System.IO.File.ReadAllText(logPath);
                    Assert(logContent.Contains("Restore failed for database: TestDB from /tmp/nonexistent.bak"), $"Expected primary restore error log entry, got:\n{logContent}");
                }
                finally
                {
                    if (System.IO.File.Exists(logPath))
                    {
                        System.IO.File.Delete(logPath);
                    }
                }
            });

            await RunAsyncTest("DatabaseService_AlterCollationAsync_PreservesStackTrace_WhenEmergencyResetSucceeds_AndSkipsResetOnFormatError", async () =>
            {
                string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"alter_recovery_test_{Guid.NewGuid():N}.log");
                try
                {
                    using var logger = new LoggerService(logPath);
                    var dbService = new EmergencyRecoveryTestDatabaseService(logger);

                    // 1. Invalid collation format must throw ArgumentException before try without invoking emergency reset
                    bool threwArgumentEx = false;
                    try
                    {
                        await dbService.AlterCollationAsync("TestDB", "Invalid-Collation;DROP");
                    }
                    catch (ArgumentException)
                    {
                        threwArgumentEx = true;
                    }
                    Assert(threwArgumentEx, "AlterCollationAsync must throw ArgumentException for invalid collation format.");
                    Assert(dbService.TrySetMultiUserCallCount == 0, "Invalid collation format must not trigger TrySetMultiUserAsync.");

                    // 2. SQL failure with successful emergency reset must preserve original exception and stack trace
                    Exception? caughtEx = null;
                    try
                    {
                        await dbService.AlterCollationAsync("TestDB", "Latin1_General_100_CI_AS");
                    }
                    catch (Exception ex)
                    {
                        caughtEx = ex;
                    }

                    Assert(caughtEx != null, "AlterCollationAsync must rethrow primary exception when emergency reset succeeds.");
                    Assert(!(caughtEx is AggregateException), $"Expected unwrapped primary exception when reset succeeds, got {caughtEx!.GetType().Name}.");
                    Assert(dbService.TrySetMultiUserCallCount == 1, $"Expected TrySetMultiUserAsync to be called once, got {dbService.TrySetMultiUserCallCount}.");
                    Assert(dbService.LastResetDatabaseName == "TestDB", $"Expected reset database name 'TestDB', got '{dbService.LastResetDatabaseName}'.");
                    Assert(dbService.LastResetCancellationToken == CancellationToken.None, "Emergency MULTI_USER reset must use CancellationToken.None.");
                    Assert(!string.IsNullOrWhiteSpace(caughtEx.StackTrace), "Rethrown exception must retain a non-empty stack trace.");

                    string stackTrace = caughtEx.StackTrace!;
                    int originIdx = stackTrace.IndexOf("SqlConnection", StringComparison.Ordinal);
                    int helperIdx = stackTrace.IndexOf("ExecuteEmergencyMultiUserResetAsync", StringComparison.Ordinal);
                    Assert(originIdx >= 0, $"Rethrown exception stack trace must preserve original throw site frames, got:\n{stackTrace}");
                    Assert(stackTrace.Contains(nameof(DatabaseService.AlterCollationAsync)), $"Rethrown exception stack trace must preserve AlterCollationAsync frame, got:\n{stackTrace}");
                    Assert(helperIdx < 0 || originIdx < helperIdx, $"Original throw frame must precede recovery helper rethrow frame in stack trace, got:\n{stackTrace}");

                    // 3. Cancellation logs cancellation info instead of error while still running emergency MULTI_USER reset
                    using (var cancelledCts = new CancellationTokenSource())
                    {
                        cancelledCts.Cancel();
                        bool alterCanceled = false;
                        try
                        {
                            await dbService.AlterCollationAsync("TestDB", "Latin1_General_100_CI_AS", cancelledCts.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            alterCanceled = true;
                        }

                        Assert(alterCanceled, "AlterCollationAsync must rethrow OperationCanceledException when cancelled.");
                        Assert(dbService.TrySetMultiUserCallCount == 2, $"Expected TrySetMultiUserAsync to run on cancelled alter as well, got {dbService.TrySetMultiUserCallCount}.");
                        Assert(dbService.LastResetCancellationToken == CancellationToken.None, "Emergency MULTI_USER reset must use CancellationToken.None when AlterCollationAsync is cancelled.");
                    }

                    // 4. Double failure formats AggregateException and logs consistently with ErrorFormattingHelper lock detection
                    var simulatedResetEx = new InvalidOperationException("Simulated reset failure");
                    dbService.ResetExceptionToThrow = simulatedResetEx;

                    AggregateException? alterAggEx = null;
                    try
                    {
                        await dbService.AlterCollationAsync("TestDB", "Latin1_General_100_CI_AS");
                    }
                    catch (AggregateException aggEx)
                    {
                        alterAggEx = aggEx;
                    }

                    Assert(alterAggEx != null, "Expected AggregateException when AlterCollationAsync and reset both fail.");
                    Assert(alterAggEx!.InnerExceptions.Count == 2 && ReferenceEquals(alterAggEx.InnerExceptions[1], simulatedResetEx), "Expected primary and simulated reset exceptions as inner exceptions.");
                    Assert(alterAggEx.Message.Contains("Failed to alter collation for database 'TestDB'") && alterAggEx.Message.Contains("and emergency MULTI_USER reset failed: Simulated reset failure"),
                        $"Unexpected AlterCollationAsync AggregateException message: '{alterAggEx.Message}'");
                    Assert(ErrorFormattingHelper.IsSingleUserLockState(alterAggEx), "ErrorFormattingHelper.IsSingleUserLockState must detect AlterCollationAsync AggregateException.");

                    AggregateException? restoreAggEx = null;
                    try
                    {
                        await dbService.RestoreDatabaseAsync("TestDB", "/tmp/nonexistent.bak");
                    }
                    catch (AggregateException aggEx)
                    {
                        restoreAggEx = aggEx;
                    }

                    Assert(restoreAggEx != null, "Expected AggregateException when RestoreDatabaseAsync and reset both fail.");
                    Assert(restoreAggEx!.InnerExceptions.Count == 2 && ReferenceEquals(restoreAggEx.InnerExceptions[1], simulatedResetEx), "Expected primary and simulated reset exceptions as inner exceptions.");
                    Assert(restoreAggEx.Message.Contains("Failed to restore database 'TestDB'") && restoreAggEx.Message.Contains("and emergency MULTI_USER reset failed: Simulated reset failure"),
                        $"Unexpected RestoreDatabaseAsync AggregateException message: '{restoreAggEx.Message}'");
                    Assert(ErrorFormattingHelper.IsSingleUserLockState(restoreAggEx), "ErrorFormattingHelper.IsSingleUserLockState must detect RestoreDatabaseAsync AggregateException.");

                    logger.Flush();
                    string logContent = System.IO.File.ReadAllText(logPath);
                    Assert(logContent.Contains("Failed to alter collation for database: TestDB"), $"Expected primary collation error log entry, got:\n{logContent}");
                    Assert(logContent.Contains("Collation alteration cancelled for database: TestDB"), $"Expected collation cancellation info log entry, got:\n{logContent}");
                    Assert(logContent.Contains("Emergency MULTI_USER reset failed following collation error on TestDB"), $"Expected collation reset failure log entry, got:\n{logContent}");
                    Assert(logContent.Contains("Emergency MULTI_USER reset failed following restore error on TestDB"), $"Expected restore reset failure log entry, got:\n{logContent}");
                }
                finally
                {
                    if (System.IO.File.Exists(logPath))
                    {
                        System.IO.File.Delete(logPath);
                    }
                }
            });

            await RunAsyncTest("ConnectAsync_PopulatesSupportedCollations_OnSuccessfulConnection", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "TestDB" } },
                    CollationsToReturn = new List<string> { "SQL_Latin1_General_CP1_CI_AS", "Latin1_General_BIN" }
                };
                var vm = new MainViewModel(mockService);

                await vm.ConnectAsync();

                Assert(vm.IsConnected, "IsConnected should be true after successful connect");
                Assert(mockService.GetCollationsCount > 0, $"Expected GetSupportedCollationsAsync to be invoked, count was {mockService.GetCollationsCount}");
                Assert(vm.SupportedCollations.Count == 2, $"Expected 2 supported collations in VM, got {vm.SupportedCollations.Count}");
            });

            await RunAsyncTest("TargetCollation_KeyboardTextSearchAndSelection_UpdatesTargetCollationCorrectly", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "TestDB" } },
                    CollationsToReturn = new List<string> { "SQL_Latin1_General_CP1_CI_AS", "Latin1_General_100_CI_AS_SC", "Japanese_CI_AS" }
                };
                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];

                var propertyChangedList = new List<string>();
                vm.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != null) propertyChangedList.Add(e.PropertyName);
                };

                // Simulate keyboard typing prefix search
                string prefixTyped = "Latin1_General";
                var matchedCollation = vm.SupportedCollations.FirstOrDefault(c => c.StartsWith(prefixTyped, StringComparison.OrdinalIgnoreCase));
                Assert(matchedCollation == "Latin1_General_100_CI_AS_SC", $"Expected matched collation to be 'Latin1_General_100_CI_AS_SC', got '{matchedCollation}'");

                // Update TargetCollation via text entry / dropdown selection
                vm.TargetCollation = matchedCollation!;
                Assert(vm.TargetCollation == "Latin1_General_100_CI_AS_SC", "TargetCollation should reflect selected item");
                Assert(propertyChangedList.Contains(nameof(MainViewModel.TargetCollation)), "TargetCollation change should fire PropertyChanged");
                Assert(vm.ProcessCommand.CanExecute(null), "ProcessCommand should be executable when valid database and collation are set");

                // Manual text entry
                vm.TargetCollation = "Custom_Collation_CI_AS";
                Assert(vm.TargetCollation == "Custom_Collation_CI_AS", "TargetCollation should allow direct manual text input");
            });

            await RunAsyncTest("TargetCollation_LargeCollationDataset_LoadsAndFiltersEfficiently", async () =>
            {
                // Generate 3,885 collation records simulating full SQL Server catalog
                var largeCatalog = new List<string>(3885);
                for (int i = 0; i < 3885; i++)
                {
                    largeCatalog.Add($"SQL_Collation_{i:D4}_CP1_CI_AS");
                }

                var mockService = new MockDatabaseService
                {
                    CollationsToReturn = largeCatalog
                };
                var vm = new MainViewModel(mockService);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                await vm.ConnectAsync();
                sw.Stop();

                Assert(vm.SupportedCollations.Count == 3885, $"Expected 3,885 collations loaded, got {vm.SupportedCollations.Count}");
                Assert(sw.ElapsedMilliseconds < 1000, $"Loading 3885 collations took too long: {sw.ElapsedMilliseconds} ms");

                // Simulate rapid keyboard text search filtering across 3885 items
                string searchPrefix = "SQL_Collation_2500";
                var searchResult = vm.SupportedCollations.FirstOrDefault(c => c.StartsWith(searchPrefix, StringComparison.OrdinalIgnoreCase));
                Assert(searchResult == "SQL_Collation_2500_CP1_CI_AS", $"Expected SQL_Collation_2500_CP1_CI_AS, got '{searchResult}'");

                vm.TargetCollation = searchResult!;
                Assert(vm.TargetCollation == "SQL_Collation_2500_CP1_CI_AS", "TargetCollation selection must be retained");
            });

            await RunAsyncTest("TargetCollation_EmptyCollationList_HandlesGracefully", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    CollationsToReturn = new List<string>()
                };
                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();

                Assert(vm.SupportedCollations.Count == 0, $"Expected 0 collations, got {vm.SupportedCollations.Count}");

                // Even with empty list, user can input target collation text without crash
                vm.TargetCollation = "Latin1_General_CI_AS";
                Assert(vm.TargetCollation == "Latin1_General_CI_AS", "TargetCollation should accept text even when collation catalog is empty");
            });

            await RunAsyncTest("PreflightCheckAsync_ValidatesTargetCollationFormat_AndRejectsInvalidFormat", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new DatabaseService(logger);

                var report = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "Invalid;Collation!DropTable");

                Assert(report.HasBlockingConditions, "Report should have blocking conditions for invalid collation format.");
                Assert(report.ValidationErrors.Any(e => e.Contains("Invalid target collation format")), "ValidationErrors should report invalid collation format error.");
                Assert(!report.ValidationErrors.Any(e => e.Contains("Database connection or pre-flight query error")), "Should short-circuit and not attempt database connection when collation format is invalid.");
            });

            await RunAsyncTest("PreflightCheckAsync_RejectsCollationWithSpaces_AndShortCircuitsWithoutConnectionError", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new DatabaseService(logger);

                var report = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "SQL Latin1 General");

                Assert(report.HasBlockingConditions, "Report should have blocking conditions when collation contains spaces.");
                Assert(report.ValidationErrors.Count == 1, $"Expected exactly 1 validation error, got {report.ValidationErrors.Count}");
                Assert(report.ValidationErrors[0].Contains("Invalid target collation format"), "Validation error must state invalid target collation format.");
                Assert(report.ValidationErrors[0].Contains("only alphanumeric characters and underscores"), "Validation error must state exact formatting requirements.");
            });

            await RunAsyncTest("PreflightCheckAsync_ValidatesTargetCollationFormat_AndAcceptsValidFormat", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new DatabaseService(logger);

                var report = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "SQL_Latin1_General_CP1_CI_AS");

                Assert(!report.ValidationErrors.Any(e => e.Contains("Invalid target collation format")), "ValidationErrors should not report format error for valid collation format.");
            });

            await RunAsyncTest("PreflightCheckAsync_ValidatesCollationsAgainstCache_WithoutIssuingNewQueries", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger);

                Assert(dbService.GetSupportedCollationsCallCount == 0, "Collation query count should initially be 0");

                var report1 = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "SQL_Latin1_General_CP1_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 1, $"Expected 1 collation query to populate cache, got {dbService.GetSupportedCollationsCallCount}");
                Assert(!report1.ValidationErrors.Any(e => e.Contains("is not supported by SQL Server")), "Expected valid collation in cache to not generate error");

                // Second check with another valid collation from cache - should not issue new query
                var report2 = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "Latin1_General_100_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 1, $"Expected zero additional queries when cache is populated, got {dbService.GetSupportedCollationsCallCount}");
                Assert(!report2.ValidationErrors.Any(e => e.Contains("is not supported by SQL Server")), "Expected valid collation in cache to not generate error");

                // Case-insensitive lookup check
                var report3 = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "sql_latin1_general_cp1_ci_as");
                Assert(dbService.GetSupportedCollationsCallCount == 1, $"Expected zero additional queries for case-insensitive check, got {dbService.GetSupportedCollationsCallCount}");
                Assert(!report3.ValidationErrors.Any(e => e.Contains("is not supported by SQL Server")), "Expected case-insensitive collation to be recognized");
            });

            await RunAsyncTest("PreflightCheckAsync_RejectsUnsupportedCollation_UsingCachedData", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger);

                var report = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "NonExistentCollation_XYZ");

                Assert(dbService.GetSupportedCollationsCallCount == 1, "Expected collation fetch to populate cache");
                Assert(report.ValidationErrors.Any(e => e.Contains("Target collation 'NonExistentCollation_XYZ' is not supported by SQL Server.")),
                    "Expected unsupported collation to be reported in validation errors.");

                // Re-check another unsupported collation uses cache without new query
                var report2 = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "Another_Unknown_Collation");
                Assert(dbService.GetSupportedCollationsCallCount == 1, "Expected no new queries for second collation check");
                Assert(report2.ValidationErrors.Any(e => e.Contains("Target collation 'Another_Unknown_Collation' is not supported by SQL Server.")),
                    "Expected second unsupported collation to also be rejected from cache.");
            });

            await RunAsyncTest("SetConnectionString_ClearsCollationCache_WhenCredentialsChange", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger);
                dbService.SetConnectionString("ServerA", "Windows Authentication", "", "");

                var report1 = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "SQL_Latin1_General_CP1_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 1, "Expected 1 collation fetch for initial connection");

                // Same connection string should not invalidate cache
                dbService.SetConnectionString("ServerA", "Windows Authentication", "", "");
                var report2 = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "SQL_Latin1_General_CP1_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 1, "Expected cache to be preserved when connection string unchanged");

                // Changed server/credentials must invalidate cache
                dbService.SetConnectionString("ServerB", "Windows Authentication", "", "");
                var report3 = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "SQL_Latin1_General_CP1_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 2, $"Expected cache to be re-populated after connection string changed, got {dbService.GetSupportedCollationsCallCount}");
            });

            await RunAsyncTest("PreflightCheckAsync_WhenCachePopulationFails_LogsWarningAndDoesNotBlockExecution", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger)
                {
                    ThrowOnGetSupportedCollations = true
                };

                var report = await dbService.PreflightCheckAsync("TestDB", @"C:\SQLBackups", "SQL_Latin1_General_CP1_CI_AS");

                Assert(report != null, "Report should not be null when collation cache population fails");
                Assert(dbService.GetSupportedCollationsCallCount == 1, "Expected attempt to fetch collations");
                Assert(!report!.ValidationErrors.Any(e => e.Contains("is not supported by SQL Server")),
                    "Collation should not be falsely reported as unsupported when catalog fetch failed");
            });

            RunSyncTest("DatabaseService_ValidateCollationFormat_ValidatesAlphanumericAndUnderscoresOnly", () =>
            {
                // Valid collations
                DatabaseService.ValidateCollationFormat("SQL_Latin1_General_CP1_CI_AS");
                DatabaseService.ValidateCollationFormat("Latin1_General_100_CI_AS");
                DatabaseService.ValidateCollationFormat("Japanese_CI_AS");
                DatabaseService.ValidateCollationFormat("Collation_123");
                Assert(DatabaseService.IsValidCollationName("SQL_Latin1_General_CP1_CI_AS"), "IsValidCollationName should be true for valid format.");

                // Invalid collations with spaces, symbols, punctuation, or empty/null
                string[] invalidInputs = new[]
                {
                    "SQL Latin1",
                    "Latin1-General",
                    "Collation;DROP TABLE",
                    "Collation#1",
                    "Collation' OR 1=1--",
                    "   ",
                    "",
                    null
                };

                foreach (var invalid in invalidInputs)
                {
                    Assert(!DatabaseService.IsValidCollationName(invalid), $"IsValidCollationName should be false for: '{invalid}'");
                    bool threw = false;
                    try
                    {
                        DatabaseService.ValidateCollationFormat(invalid);
                    }
                    catch (ArgumentException ex)
                    {
                        threw = true;
                        Assert(ex.Message.Contains("only alphanumeric characters and underscores"), $"Exception message should guide user on allowed characters, got: {ex.Message}");
                    }
                    Assert(threw, $"ValidateCollationFormat must throw ArgumentException for invalid collation: '{invalid}'");
                }
            });

            await RunAsyncTest("DatabaseService_AlterCollationAsync_SharesValidationLogic_AndThrowsArgumentException", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new DatabaseService(logger);

                bool threw = false;
                try
                {
                    await dbService.AlterCollationAsync("TestDB", "Invalid Collation Name!");
                }
                catch (ArgumentException ex)
                {
                    threw = true;
                    Assert(ex.Message.Contains("Invalid target collation format"), $"Expected format error message, got: {ex.Message}");
                    Assert(ex.Message.Contains("only alphanumeric characters and underscores"), $"Expected requirement details, got: {ex.Message}");
                }
                Assert(threw, "AlterCollationAsync must throw ArgumentException on invalid collation format using shared validation logic.");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_HaltsBeforeBackup_WhenTargetCollationFormatIsInvalid", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "CollationDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Invalid Collation Name with Spaces!";

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 0, "Automated database backup must NOT be executed when collation format is invalid!");
                Assert(mockService.AlterCollationCount == 0, "AlterCollationAsync must NOT be executed when collation format is invalid!");
                Assert(vm.StatusMessage.Contains("Process failed before backup"), $"Expected status message to indicate failure before backup, got: '{vm.StatusMessage}'");
                Assert(vm.StatusMessage.Contains("Invalid target collation format"), $"Expected status message to mention collation format error, got: '{vm.StatusMessage}'");
            });

            RunSyncTest("MainViewModel_HasSelectedDatabase_EvaluatesToFalseInitially_AndUpdatesToTrueOnSelection", () =>
            {
                var vm = new MainViewModel(new MockDatabaseService());

                Assert(!vm.HasSelectedDatabase, "Expected HasSelectedDatabase to be false initially.");

                var db = new DatabaseInfo { Name = "TestDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(db);

                Assert(!vm.HasSelectedDatabase, "Expected HasSelectedDatabase to be false before database selection.");

                vm.SelectedDatabase = db;
                Assert(vm.HasSelectedDatabase, "Expected HasSelectedDatabase to be true after selecting a database.");

                vm.SelectedDatabase = null;
                Assert(!vm.HasSelectedDatabase, "Expected HasSelectedDatabase to be false after clearing selection.");
            });

            RunSyncTest("MainViewModel_MetadataEmptyStateText_ProvidesContextSensitiveGuidance", () =>
            {
                var vm = new MainViewModel(new MockDatabaseService());

                // 1. When Databases is empty (Databases.Count == 0)
                Assert(!vm.HasDatabases, "Expected HasDatabases to be false when list is empty.");
                Assert(!vm.HasSelectedDatabase, "Expected HasSelectedDatabase to be false.");
                Assert(vm.MetadataEmptyStateText.Contains("No candidate databases found"), $"Expected empty state text to mention no candidate databases, got: '{vm.MetadataEmptyStateText}'");

                // 2. When Databases is populated but no database selected
                var db = new DatabaseInfo { Name = "DB1", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(db);
                Assert(vm.HasDatabases, "Expected HasDatabases to be true when list has items.");
                Assert(!vm.HasSelectedDatabase, "Expected HasSelectedDatabase to be false.");
                Assert(vm.MetadataEmptyStateText.Contains("Select a database"), $"Expected empty state text to request database selection, got: '{vm.MetadataEmptyStateText}'");

                // 3. When a database is selected
                vm.SelectedDatabase = db;
                Assert(vm.HasSelectedDatabase, "Expected HasSelectedDatabase to be true.");
                Assert(string.IsNullOrEmpty(vm.MetadataEmptyStateText), $"Expected empty state text to be empty when database selected, got: '{vm.MetadataEmptyStateText}'");
            });

            RunSyncTest("MainViewModel_RaisesPropertyChanged_ForEmptyStateProperties", () =>
            {
                var vm = new MainViewModel(new MockDatabaseService());
                var changedProperties = new List<string>();

                vm.PropertyChanged += (sender, args) =>
                {
                    if (args.PropertyName != null)
                    {
                        changedProperties.Add(args.PropertyName);
                    }
                };

                var db = new DatabaseInfo { Name = "NotifyDB" };
                vm.Databases.Add(db);

                Assert(changedProperties.Contains(nameof(MainViewModel.HasDatabases)), "Expected PropertyChanged for HasDatabases on collection change.");
                Assert(changedProperties.Contains(nameof(MainViewModel.MetadataEmptyStateText)), "Expected PropertyChanged for MetadataEmptyStateText on collection change.");

                changedProperties.Clear();
                vm.SelectedDatabase = db;

                Assert(changedProperties.Contains(nameof(MainViewModel.HasSelectedDatabase)), "Expected PropertyChanged for HasSelectedDatabase on selection.");
                Assert(changedProperties.Contains(nameof(MainViewModel.MetadataEmptyStateText)), "Expected PropertyChanged for MetadataEmptyStateText on selection.");
            });

            RunSyncTest("AppXaml_FocusVisualStyle_ImplicitStyles_Configured", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                string content = System.IO.File.ReadAllText(appXamlPath);

                Assert(content.Contains("x:Key=\"FocusVisualStyle\""), "App.xaml should define FocusVisualStyle");
                Assert(content.Contains("x:Key=\"FocusBorderBrush\" Color=\"#0284C7\""), "App.xaml should define FocusBorderBrush with #0284C7");
                Assert(content.Contains("<Style TargetType=\"Button\">"), "App.xaml should define implicit TargetType=\"Button\" style");
                Assert(content.Contains("<Setter Property=\"FocusVisualStyle\" Value=\"{StaticResource FocusVisualStyle}\" />"), "App.xaml should apply FocusVisualStyle across implicit control styles");
                Assert(!content.Contains("<Setter Property=\"BorderThickness\" Value=\"2\" />"), "App.xaml should not contain layout-shifting BorderThickness=2 trigger setters");
                Assert(content.Contains("x:Key=\"StatusSuccessBrush\" Color=\"#047857\""), "App.xaml should define StatusSuccessBrush with #047857");
                Assert(content.Contains("#047857"), "App.xaml should define PrimaryButton background with #047857");
                Assert(content.Contains("#1D4ED8"), "App.xaml should define SecondaryButton background with #1D4ED8");
                Assert(!content.Contains("#10B981"), "App.xaml should not contain non-compliant color #10B981");
                Assert(!content.Contains("#3B82F6"), "App.xaml should not contain non-compliant color #3B82F6");
            });

            RunSyncTest("AppXaml_ComboBoxStyle_EditableFocusIndicatorAndAdorner_Configured", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                string appXamlContent = System.IO.File.ReadAllText(appXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(appXamlContent);

                var comboBoxStyle = doc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Style" &&
                    e.Attribute("TargetType")?.Value == "ComboBox" &&
                    e.Attributes().All(a => a.Name.LocalName != "Key"));
                Assert(comboBoxStyle != null, "App.xaml must define an implicit <Style TargetType=\"ComboBox\">");

                var setters = comboBoxStyle!.Elements().Where(e => e.Name.LocalName == "Setter").ToList();
                Assert(setters.Any(s => s.Attribute("Property")?.Value == "BorderThickness" && s.Attribute("Value")?.Value == "1"),
                    "ComboBox style must keep BorderThickness=\"1\" to prevent layout shift");
                Assert(setters.Any(s => s.Attribute("Property")?.Value == "FocusVisualStyle" && s.Attribute("Value")?.Value == "{StaticResource FocusVisualStyle}"),
                    "ComboBox style must keep default FocusVisualStyle=\"{StaticResource FocusVisualStyle}\" for non-editable ComboBox controls");
                Assert(setters.Any(s => s.Attribute("Property")?.Value == "local:App.TrackEditableFocus" && s.Attribute("Value")?.Value == "True"),
                    "ComboBox style must bind shared attached property local:App.TrackEditableFocus=\"True\"");

                var triggersElement = comboBoxStyle.Elements().FirstOrDefault(e => e.Name.LocalName == "Style.Triggers");
                Assert(triggersElement != null, "ComboBox style must declare Style.Triggers");
                var triggers = triggersElement!.Elements().Where(e => e.Name.LocalName == "Trigger").ToList();

                var keyboardFocusedTrigger = triggers.FirstOrDefault(t =>
                    t.Attribute("Property")?.Value == "IsKeyboardFocused" &&
                    t.Attribute("Value")?.Value == "True");
                Assert(keyboardFocusedTrigger != null, "ComboBox style must retain Trigger for IsKeyboardFocused=\"True\"");
                Assert(keyboardFocusedTrigger!.Elements().Any(s =>
                    s.Name.LocalName == "Setter" &&
                    s.Attribute("Property")?.Value == "BorderBrush" &&
                    s.Attribute("Value")?.Value == "{StaticResource FocusBorderBrush}"),
                    "IsKeyboardFocused=\"True\" trigger must set BorderBrush to {StaticResource FocusBorderBrush}");

                var keyboardFocusWithinTrigger = triggers.FirstOrDefault(t =>
                    t.Attribute("Property")?.Value == "IsKeyboardFocusWithin" &&
                    t.Attribute("Value")?.Value == "True");
                Assert(keyboardFocusWithinTrigger != null, "ComboBox style must declare Trigger for IsKeyboardFocusWithin=\"True\"");
                Assert(keyboardFocusWithinTrigger!.Elements().Any(s =>
                    s.Name.LocalName == "Setter" &&
                    s.Attribute("Property")?.Value == "BorderBrush" &&
                    s.Attribute("Value")?.Value == "{StaticResource FocusBorderBrush}"),
                    "IsKeyboardFocusWithin=\"True\" trigger must set BorderBrush to {StaticResource FocusBorderBrush}");

                var editableTrigger = triggers.FirstOrDefault(t =>
                    t.Attribute("Property")?.Value == "IsEditable" &&
                    t.Attribute("Value")?.Value == "True");
                Assert(editableTrigger != null, "ComboBox style must declare Trigger for IsEditable=\"True\"");
                Assert(editableTrigger!.Elements().Any(s =>
                    s.Name.LocalName == "Setter" &&
                    s.Attribute("Property")?.Value == "FocusVisualStyle" &&
                    s.Attribute("Value")?.Value == "{x:Null}"),
                    "IsEditable=\"True\" trigger must set FocusVisualStyle to {x:Null} to prevent duplicate outer adorners");

                Assert(!triggers.SelectMany(t => t.Elements()).Any(s => s.Attribute("Property")?.Value == "BorderThickness"),
                    "ComboBox triggers must not modify BorderThickness");

                string appXamlCsPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(appXamlPath)!, "App.xaml.cs"));
                Assert(System.IO.File.Exists(appXamlCsPath), $"App.xaml.cs file should exist at path {appXamlCsPath}");
                string appCsContent = System.IO.File.ReadAllText(appXamlCsPath);

                Assert(appCsContent.Contains("TrackEditableFocusProperty"), "App.xaml.cs must register TrackEditableFocusProperty");
                Assert(appCsContent.Contains("IsEditable"), "App.xaml.cs must guard editable focus tracking on ComboBox.IsEditable");
                Assert(appCsContent.Contains("IsKeyboardFocusWithinChanged"), "App.xaml.cs must subscribe to IsKeyboardFocusWithinChanged");
                Assert(appCsContent.Contains("IsEnabledChanged"), "App.xaml.cs must subscribe to IsEnabledChanged");
                Assert(appCsContent.Contains("Loaded +="), "App.xaml.cs must subscribe to Loaded");
                Assert(appCsContent.Contains("Unloaded +="), "App.xaml.cs must subscribe to Unloaded");
                Assert(appCsContent.Contains(": Adorner"), "App.xaml.cs must define a custom Adorner around the outer ComboBox");
                Assert(appCsContent.Contains("AdornerLayer.GetAdornerLayer"), "App.xaml.cs must manage the focus indicator in AdornerLayer");
                Assert(appCsContent.Contains("\"FocusVisualStyle\""), "App.xaml.cs must resolve FocusVisualStyle resource for the adorner");
                Assert(appCsContent.Contains("IsHitTestVisible = false"), "Editable ComboBox focus adorner must be non-interactive (IsHitTestVisible = false)");
                Assert(appCsContent.Contains("Focusable = false"), "Editable ComboBox focus adorner must not be focusable (Focusable = false)");

                // Verify WCAG 2.2 SC 1.4.11 non-text contrast (>= 3.0:1) for #0284C7 against #F8FAFC and #FFFFFF
                double fR = 2.0 / 255.0, fG = 132.0 / 255.0, fB = 199.0 / 255.0;
                double fRLin = fR <= 0.04045 ? fR / 12.92 : Math.Pow((fR + 0.055) / 1.055, 2.4);
                double fGLin = fG <= 0.04045 ? fG / 12.92 : Math.Pow((fG + 0.055) / 1.055, 2.4);
                double fBLin = fB <= 0.04045 ? fB / 12.92 : Math.Pow((fB + 0.055) / 1.055, 2.4);
                double focusLum = 0.2126 * fRLin + 0.7152 * fGLin + 0.0722 * fBLin;

                double bgR = 248.0 / 255.0, bgG = 250.0 / 255.0, bgB = 252.0 / 255.0;
                double bgRLin = bgR <= 0.04045 ? bgR / 12.92 : Math.Pow((bgR + 0.055) / 1.055, 2.4);
                double bgGLin = bgG <= 0.04045 ? bgG / 12.92 : Math.Pow((bgG + 0.055) / 1.055, 2.4);
                double bgBLin = bgB <= 0.04045 ? bgB / 12.92 : Math.Pow((bgB + 0.055) / 1.055, 2.4);
                double slateBgLum = 0.2126 * bgRLin + 0.7152 * bgGLin + 0.0722 * bgBLin;

                double contrastOnSlate = (slateBgLum + 0.05) / (focusLum + 0.05);
                double contrastOnWhite = (1.0 + 0.05) / (focusLum + 0.05);
                Assert(contrastOnSlate >= 3.0, $"Focus ring contrast {contrastOnSlate:F2}:1 on #F8FAFC must meet WCAG 2.2 SC 1.4.11 (>= 3:1)");
                Assert(contrastOnWhite >= 3.0, $"Focus ring contrast {contrastOnWhite:F2}:1 on #FFFFFF must meet WCAG 2.2 SC 1.4.11 (>= 3:1)");
            });

            RunSyncTest("ErrorDetailsWindowXaml_CopyStatus_UsesAccessibleStatusSuccessBrush", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                string appContent = System.IO.File.ReadAllText(appXamlPath);
                Assert(appContent.Contains("x:Key=\"StatusSuccessBrush\" Color=\"#047857\""), "App.xaml should define StatusSuccessBrush with #047857");

                string errorDetailsXamlPath = ResolveCollationModifierFilePath("ErrorDetailsWindow.xaml");

                string errorDetailsContent = System.IO.File.ReadAllText(errorDetailsXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(errorDetailsContent);
                var textBlocks = doc.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToList();
                var copiedStatusTb = textBlocks.FirstOrDefault(tb =>
                    tb.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "lblCopiedStatus"));

                Assert(copiedStatusTb != null, "ErrorDetailsWindow.xaml must contain lblCopiedStatus TextBlock");
                Assert(copiedStatusTb!.Attribute("Foreground")?.Value == "{StaticResource StatusSuccessBrush}",
                    "lblCopiedStatus should bind Foreground to {StaticResource StatusSuccessBrush}");
                Assert(!errorDetailsContent.Contains("#16A34A"),
                    "ErrorDetailsWindow.xaml must not contain non-compliant hardcoded color #16A34A");

                // Verify relative luminance and contrast ratio calculation for #047857 vs #F8FAFC window background (WCAG 2.2 SC 1.4.3 >= 4.5:1)
                double sR1 = 4.0 / 255.0;
                double sG1 = 120.0 / 255.0;
                double sB1 = 87.0 / 255.0;
                double rLin1 = sR1 <= 0.04045 ? sR1 / 12.92 : Math.Pow((sR1 + 0.055) / 1.055, 2.4);
                double gLin1 = sG1 <= 0.04045 ? sG1 / 12.92 : Math.Pow((sG1 + 0.055) / 1.055, 2.4);
                double bLin1 = sB1 <= 0.04045 ? sB1 / 12.92 : Math.Pow((sB1 + 0.055) / 1.055, 2.4);
                double lumFg = 0.2126 * rLin1 + 0.7152 * gLin1 + 0.0722 * bLin1;

                double sR2 = 248.0 / 255.0;
                double sG2 = 250.0 / 255.0;
                double sB2 = 252.0 / 255.0;
                double rLin2 = sR2 <= 0.04045 ? sR2 / 12.92 : Math.Pow((sR2 + 0.055) / 1.055, 2.4);
                double gLin2 = sG2 <= 0.04045 ? sG2 / 12.92 : Math.Pow((sG2 + 0.055) / 1.055, 2.4);
                double bLin2 = sB2 <= 0.04045 ? sB2 / 12.92 : Math.Pow((sB2 + 0.055) / 1.055, 2.4);
                double lumBg = 0.2126 * rLin2 + 0.7152 * gLin2 + 0.0722 * bLin2;

                double contrastRatio = (lumBg + 0.05) / (lumFg + 0.05);
                Assert(contrastRatio >= 4.5, $"Contrast ratio {contrastRatio:F2}:1 against window background #F8FAFC must meet or exceed 4.5:1 under WCAG 2.2 1.4.3");
            });

            RunSyncTest("AppXaml_InputRestingBorderBrush_HighContrastConfiguration", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                string content = System.IO.File.ReadAllText(appXamlPath);

                Assert(content.Contains("x:Key=\"InputRestingBorderBrush\" Color=\"#64748B\""), "App.xaml should define InputRestingBorderBrush with #64748B");
                Assert(content.Contains("<Setter Property=\"BorderBrush\" Value=\"{StaticResource InputRestingBorderBrush}\" />"), "App.xaml should set BorderBrush to InputRestingBorderBrush");
                Assert(!content.Contains("<Setter Property=\"BorderBrush\" Value=\"#CBD5E1\" />"), "App.xaml must not contain low-contrast #CBD5E1 resting border brush");

                // Verify relative luminance and contrast ratio calculation for #64748B vs #FFFFFF
                double sR = 100.0 / 255.0;
                double sG = 116.0 / 255.0;
                double sB = 139.0 / 255.0;
                double rLin = sR <= 0.04045 ? sR / 12.92 : Math.Pow((sR + 0.055) / 1.055, 2.4);
                double gLin = sG <= 0.04045 ? sG / 12.92 : Math.Pow((sG + 0.055) / 1.055, 2.4);
                double bLin = sB <= 0.04045 ? sB / 12.92 : Math.Pow((sB + 0.055) / 1.055, 2.4);
                double lum = 0.2126 * rLin + 0.7152 * gLin + 0.0722 * bLin;
                double contrastAgainstWhite = (1.0 + 0.05) / (lum + 0.05);
                Assert(contrastAgainstWhite >= 3.0, $"Contrast ratio {contrastAgainstWhite} against white background must exceed 3:1 under WCAG 2.2 1.4.11");
            });

            RunSyncTest("AppXaml_ProgressBarStyle_TemplatePartsHaloAndContrast_Configured", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                var appDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(appXamlPath));
                var mainDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(mainWindowXamlPath));
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";

                var progressBarStyle = appDoc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Style" &&
                    e.Attribute("TargetType")?.Value == "ProgressBar" &&
                    e.Attributes().All(a => a.Name.LocalName != "Key"));
                Assert(progressBarStyle != null, "App.xaml must define an implicit <Style TargetType=\"ProgressBar\">");

                var setters = progressBarStyle!.Elements().Where(e => e.Name.LocalName == "Setter").ToList();
                Assert(setters.Any(s => s.Attribute("Property")?.Value == "Background" && s.Attribute("Value")?.Value == "{StaticResource CardBackgroundBrush}"),
                    "ProgressBar style must set Background to {StaticResource CardBackgroundBrush}");
                Assert(setters.Any(s => s.Attribute("Property")?.Value == "BorderBrush" && s.Attribute("Value")?.Value == "{StaticResource InputRestingBorderBrush}"),
                    "ProgressBar style must set BorderBrush to {StaticResource InputRestingBorderBrush}");
                Assert(setters.Any(s => s.Attribute("Property")?.Value == "BorderThickness" && s.Attribute("Value")?.Value == "1"),
                    "ProgressBar style must set BorderThickness to 1");
                Assert(setters.Any(s => s.Attribute("Property")?.Value == "Foreground" && s.Attribute("Value")?.Value == "{StaticResource SecondaryButtonBackgroundBrush}"),
                    "ProgressBar style must set Foreground to {StaticResource SecondaryButtonBackgroundBrush}");

                var controlTemplate = progressBarStyle.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "ControlTemplate" &&
                    e.Attribute("TargetType")?.Value == "ProgressBar");
                Assert(controlTemplate != null, "ProgressBar style must define a custom <ControlTemplate TargetType=\"ProgressBar\">");

                var templateRoot = controlTemplate!.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Grid" &&
                    e.Attribute(xNs + "Name")?.Value == "TemplateRoot");
                Assert(templateRoot != null, "ProgressBar ControlTemplate must declare Grid x:Name=\"TemplateRoot\"");

                var haloBorder = templateRoot!.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Border" &&
                    e.Attribute("Background")?.Value == "{TemplateBinding Background}" &&
                    e.Attribute("BorderBrush")?.Value == "{TemplateBinding BorderBrush}" &&
                    e.Attribute("BorderThickness")?.Value == "{TemplateBinding BorderThickness}" &&
                    e.Attribute("Padding")?.Value == "1");
                Assert(haloBorder != null, "ProgressBar ControlTemplate must wrap track and indicator in a Border with Padding=\"1\" for a 1-DIP halo per WCAG 2.2 Technique G209");

                var partTrack = haloBorder!.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Rectangle" &&
                    e.Attribute(xNs + "Name")?.Value == "PART_Track");
                Assert(partTrack != null, "ProgressBar halo Border must contain Rectangle x:Name=\"PART_Track\"");

                var partIndicator = haloBorder.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Grid" &&
                    e.Attribute(xNs + "Name")?.Value == "PART_Indicator");
                Assert(partIndicator != null, "ProgressBar halo Border must contain Grid x:Name=\"PART_Indicator\"");
                Assert(string.Equals(partIndicator!.Attribute("ClipToBounds")?.Value, "True", StringComparison.OrdinalIgnoreCase),
                    "PART_Indicator must set ClipToBounds=\"True\"");
                Assert(partIndicator.Attribute("HorizontalAlignment")?.Value == "Left",
                    "PART_Indicator must set HorizontalAlignment=\"Left\"");
                Assert(partTrack!.Parent == partIndicator.Parent,
                    "PART_Track and PART_Indicator must share the same inner container inside the Padding=\"1\" Border");

                var indicatorRect = partIndicator.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Rectangle" &&
                    e.Attribute(xNs + "Name")?.Value == "Indicator");
                Assert(indicatorRect != null && indicatorRect.Attribute("Fill")?.Value == "{TemplateBinding Foreground}",
                    "PART_Indicator must contain Rectangle x:Name=\"Indicator\" with Fill=\"{TemplateBinding Foreground}\"");

                var animationRect = partIndicator.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Rectangle" &&
                    e.Attribute(xNs + "Name")?.Value == "Animation");
                Assert(animationRect != null && animationRect.Attribute("Fill")?.Value == "{TemplateBinding Foreground}",
                    "PART_Indicator must contain Rectangle x:Name=\"Animation\" with Fill=\"{TemplateBinding Foreground}\"");

                var verticalTrigger = controlTemplate.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Trigger" &&
                    e.Attribute("Property")?.Value == "Orientation" &&
                    e.Attribute("Value")?.Value == "Vertical");
                Assert(verticalTrigger != null, "ProgressBar ControlTemplate must declare Orientation=\"Vertical\" trigger");
                var rotateTransform = verticalTrigger!.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "RotateTransform" &&
                    e.Attribute("Angle")?.Value == "-90");
                Assert(rotateTransform != null, "Vertical ProgressBar trigger must apply RotateTransform Angle=\"-90\" to TemplateRoot");

                // Verify 10-DIP status ProgressBar geometry: 1-DIP border + 1-DIP halo inset on top and bottom leaves 6-DIP indicator
                int statusHeight = 10;
                int borderThickness = int.Parse(setters.First(s => s.Attribute("Property")?.Value == "BorderThickness").Attribute("Value")!.Value);
                int haloPadding = int.Parse(haloBorder.Attribute("Padding")!.Value);
                int innerIndicatorHeight = statusHeight - (2 * borderThickness) - (2 * haloPadding);
                Assert(innerIndicatorHeight == 6, $"Expected 6-DIP indicator height inside 10-DIP ProgressBar, got {innerIndicatorHeight}");

                // Resolve brush colors from App.xaml and status bar background from MainWindow.xaml to verify WCAG 2.2 SC 1.4.11 (>= 3:1)
                string GetBrushHex(string key) => appDoc.Descendants()
                    .First(e => e.Name.LocalName == "SolidColorBrush" && e.Attribute(xNs + "Key")?.Value == key)
                    .Attribute("Color")!.Value;

                static double RelativeLuminance(string hex)
                {
                    string clean = hex.TrimStart('#');
                    if (clean.Length == 8) clean = clean.Substring(2);
                    double r = Convert.ToInt32(clean.Substring(0, 2), 16) / 255.0;
                    double g = Convert.ToInt32(clean.Substring(2, 2), 16) / 255.0;
                    double b = Convert.ToInt32(clean.Substring(4, 2), 16) / 255.0;
                    double rLin = r <= 0.04045 ? r / 12.92 : Math.Pow((r + 0.055) / 1.055, 2.4);
                    double gLin = g <= 0.04045 ? g / 12.92 : Math.Pow((g + 0.055) / 1.055, 2.4);
                    double bLin = b <= 0.04045 ? b / 12.92 : Math.Pow((b + 0.055) / 1.055, 2.4);
                    return 0.2126 * rLin + 0.7152 * gLin + 0.0722 * bLin;
                }

                static double ContrastRatio(string hexA, string hexB)
                {
                    double lumA = RelativeLuminance(hexA);
                    double lumB = RelativeLuminance(hexB);
                    double lighter = Math.Max(lumA, lumB);
                    double darker = Math.Min(lumA, lumB);
                    return (lighter + 0.05) / (darker + 0.05);
                }

                string trackHaloHex = GetBrushHex("CardBackgroundBrush");
                string borderHex = GetBrushHex("InputRestingBorderBrush");
                string fillHex = GetBrushHex("SecondaryButtonBackgroundBrush");
                var statusProgressBar = mainDoc.Descendants().First(e => e.Name.LocalName == "ProgressBar");
                var statusBarBorder = statusProgressBar.Ancestors().First(e => e.Name.LocalName == "Border" && e.Attribute("Background") != null);
                string statusBarBgHex = statusBarBorder.Attribute("Background")!.Value;

                double borderVsStatusBar = ContrastRatio(borderHex, statusBarBgHex);
                double borderVsHalo = ContrastRatio(borderHex, trackHaloHex);
                double fillVsHaloTrack = ContrastRatio(fillHex, trackHaloHex);

                Assert(borderVsStatusBar >= 3.0, $"ProgressBar border ({borderHex}) vs status bar ({statusBarBgHex}) contrast {borderVsStatusBar:F2}:1 must be >= 3:1");
                Assert(borderVsHalo >= 3.0, $"ProgressBar border ({borderHex}) vs 1-DIP halo ({trackHaloHex}) contrast {borderVsHalo:F2}:1 must be >= 3:1");
                Assert(fillVsHaloTrack >= 3.0, $"ProgressBar fill ({fillHex}) vs track/halo ({trackHaloHex}) contrast {fillVsHaloTrack:F2}:1 must be >= 3:1");
            });

            RunSyncTest("AppXaml_DisabledInputStyleTriggers_Configured", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                string content = System.IO.File.ReadAllText(appXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var styles = doc.Descendants().Where(e => e.Name.LocalName == "Style").ToList();

                string[] inputTargetTypes = new[] { "TextBox", "PasswordBox", "ComboBox" };
                foreach (string targetType in inputTargetTypes)
                {
                    var style = styles.FirstOrDefault(s => s.Attribute("TargetType")?.Value == targetType);
                    Assert(style != null, $"App.xaml should define style for TargetType='{targetType}'");

                    var triggersContainer = style!.Elements().FirstOrDefault(e => e.Name.LocalName == "Style.Triggers");
                    Assert(triggersContainer != null, $"Style for '{targetType}' should contain <Style.Triggers>");

                    var disabledTrigger = triggersContainer!.Elements().FirstOrDefault(e =>
                        e.Name.LocalName == "Trigger" &&
                        e.Attribute("Property")?.Value == "IsEnabled" &&
                        e.Attribute("Value")?.Value == "False");
                    Assert(disabledTrigger != null, $"Style for '{targetType}' must configure <Trigger Property=\"IsEnabled\" Value=\"False\">");

                    var bgSetter = disabledTrigger!.Elements().FirstOrDefault(e =>
                        e.Name.LocalName == "Setter" &&
                        e.Attribute("Property")?.Value == "Background" &&
                        e.Attribute("Value")?.Value == "{StaticResource DisabledBackgroundBrush}");
                    Assert(bgSetter != null, $"Style for '{targetType}' disabled trigger must set Background to {{StaticResource DisabledBackgroundBrush}}");

                    var fgSetter = disabledTrigger!.Elements().FirstOrDefault(e =>
                        e.Name.LocalName == "Setter" &&
                        e.Attribute("Property")?.Value == "Foreground" &&
                        e.Attribute("Value")?.Value == "{StaticResource DisabledForegroundBrush}");
                    Assert(fgSetter != null, $"Style for '{targetType}' disabled trigger must set Foreground to {{StaticResource DisabledForegroundBrush}}");

                    var borderSetter = disabledTrigger!.Elements().FirstOrDefault(e =>
                        e.Name.LocalName == "Setter" &&
                        e.Attribute("Property")?.Value == "BorderBrush" &&
                        e.Attribute("Value")?.Value == "{StaticResource DisabledBackgroundBrush}");
                    Assert(borderSetter != null, $"Style for '{targetType}' disabled trigger must set BorderBrush to {{StaticResource DisabledBackgroundBrush}}");
                }
            });

            RunSyncTest("MainWindowXaml_MetadataValues_AutomationProperties_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var textBlocks = doc.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToList();

                // 1. Database Default Collation
                var collationValueTb = textBlocks.FirstOrDefault(tb =>
                    tb.Attribute("AutomationProperties.Name")?.Value.Contains("SelectedDatabase.Collation") == true);
                Assert(collationValueTb != null, "Collation value TextBlock should have AutomationProperties.Name bound to SelectedDatabase.Collation");
                string collationNameAttr = collationValueTb!.Attribute("AutomationProperties.Name")!.Value;
                Assert(collationNameAttr.Contains("StringFormat='Database Default Collation: {0}'"), "Collation value TextBlock should format with 'Database Default Collation: {0}'");
                Assert(collationNameAttr.Contains("FallbackValue='Database Default Collation: -'"), "Collation value TextBlock should have FallbackValue='Database Default Collation: -'");
                Assert(collationNameAttr.Contains("TargetNullValue='Database Default Collation: -'"), "Collation value TextBlock should have TargetNullValue='Database Default Collation: -'");
                string collationLabeledBy = collationValueTb.Attribute("AutomationProperties.LabeledBy")?.Value ?? "";
                Assert(collationLabeledBy.Contains("ElementName=DatabaseDefaultCollationLabel"), "Collation value TextBlock should bind LabeledBy to DatabaseDefaultCollationLabel");

                // 1b. User Character Columns
                var userColumnsValueTb = textBlocks.FirstOrDefault(tb =>
                    tb.Attribute("AutomationProperties.Name")?.Value.Contains("SelectedDatabase.UserCharacterColumns") == true);
                Assert(userColumnsValueTb != null, "User Character Columns value TextBlock should have AutomationProperties.Name bound to SelectedDatabase.UserCharacterColumns");
                string userColumnsNameAttr = userColumnsValueTb!.Attribute("AutomationProperties.Name")!.Value;
                Assert(userColumnsNameAttr.Contains("StringFormat='User Character Columns: {0}'"), "User Character Columns value TextBlock should format with 'User Character Columns: {0}'");
                Assert(userColumnsNameAttr.Contains("FallbackValue='User Character Columns: -'"), "User Character Columns value TextBlock should have FallbackValue='User Character Columns: -'");
                Assert(userColumnsNameAttr.Contains("TargetNullValue='User Character Columns: -'"), "User Character Columns value TextBlock should have TargetNullValue='User Character Columns: -'");
                string userColumnsLabeledBy = userColumnsValueTb.Attribute("AutomationProperties.LabeledBy")?.Value ?? "";
                Assert(userColumnsLabeledBy.Contains("ElementName=UserCharacterColumnsLabel"), "User Character Columns value TextBlock should bind LabeledBy to UserCharacterColumnsLabel");

                // 2. Compatibility Level
                var compatValueTb = textBlocks.FirstOrDefault(tb =>
                    tb.Attribute("AutomationProperties.Name")?.Value.Contains("SelectedDatabase.CompatibilityLevel") == true);
                Assert(compatValueTb != null, "Compatibility Level value TextBlock should have AutomationProperties.Name bound to SelectedDatabase.CompatibilityLevel");
                string compatNameAttr = compatValueTb!.Attribute("AutomationProperties.Name")!.Value;
                Assert(compatNameAttr.Contains("StringFormat='Compatibility Level: {0}'"), "Compatibility Level value TextBlock should format with 'Compatibility Level: {0}'");
                Assert(compatNameAttr.Contains("FallbackValue='Compatibility Level: -'"), "Compatibility Level value TextBlock should have FallbackValue='Compatibility Level: -'");
                Assert(compatNameAttr.Contains("TargetNullValue='Compatibility Level: -'"), "Compatibility Level value TextBlock should have TargetNullValue='Compatibility Level: -'");
                string compatLabeledBy = compatValueTb.Attribute("AutomationProperties.LabeledBy")?.Value ?? "";
                Assert(compatLabeledBy.Contains("ElementName=CompatibilityLevelLabel"), "Compatibility Level value TextBlock should retain LabeledBy binding to CompatibilityLevelLabel");

                // 3. Owner
                var ownerValueTb = textBlocks.FirstOrDefault(tb =>
                    tb.Attribute("AutomationProperties.Name")?.Value.Contains("SelectedDatabase.Owner") == true);
                Assert(ownerValueTb != null, "Owner value TextBlock should have AutomationProperties.Name bound to SelectedDatabase.Owner");
                string ownerNameAttr = ownerValueTb!.Attribute("AutomationProperties.Name")!.Value;
                Assert(ownerNameAttr.Contains("StringFormat='Owner: {0}'"), "Owner value TextBlock should format with 'Owner: {0}'");
                Assert(ownerNameAttr.Contains("FallbackValue='Owner: -'"), "Owner value TextBlock should have FallbackValue='Owner: -'");
                Assert(ownerNameAttr.Contains("TargetNullValue='Owner: -'"), "Owner value TextBlock should have TargetNullValue='Owner: -'");
                string ownerLabeledBy = ownerValueTb.Attribute("AutomationProperties.LabeledBy")?.Value ?? "";
                Assert(ownerLabeledBy.Contains("ElementName=OwnerLabel"), "Owner value TextBlock should retain LabeledBy binding to OwnerLabel");

                // 4. Size
                var sizeValueTb = textBlocks.FirstOrDefault(tb =>
                    tb.Attribute("AutomationProperties.Name")?.Value.Contains("SelectedDatabase.Size") == true);
                Assert(sizeValueTb != null, "Size value TextBlock should have AutomationProperties.Name bound to SelectedDatabase.Size");
                string sizeNameAttr = sizeValueTb!.Attribute("AutomationProperties.Name")!.Value;
                Assert(sizeNameAttr.Contains("StringFormat='Size: {0}'"), "Size value TextBlock should format with 'Size: {0}'");
                Assert(sizeNameAttr.Contains("FallbackValue='Size: -'"), "Size value TextBlock should have FallbackValue='Size: -'");
                Assert(sizeNameAttr.Contains("TargetNullValue='Size: -'"), "Size value TextBlock should have TargetNullValue='Size: -'");
                string sizeLabeledBy = sizeValueTb.Attribute("AutomationProperties.LabeledBy")?.Value ?? "";
                Assert(sizeLabeledBy.Contains("ElementName=SizeLabel"), "Size value TextBlock should retain LabeledBy binding to SizeLabel");
            });

            RunSyncTest("MainWindowXaml_MetadataEmptyState_BindingsTriggersAndContrast_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                var xName = System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");
                var mainDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(mainWindowXamlPath));
                var appDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(appXamlPath));

                // 1. MetadataPropertyGrid wraps the 4 metadata rows and toggles Visibility via HasSelectedDatabase
                var metadataPropertyGrid = mainDoc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Grid" && e.Attribute(xName)?.Value == "MetadataPropertyGrid");
                Assert(metadataPropertyGrid != null, "MainWindow.xaml must define Grid x:Name='MetadataPropertyGrid'");

                var propGridStyle = metadataPropertyGrid!.Elements().FirstOrDefault(e => e.Name.LocalName == "Grid.Style")
                    ?.Elements().FirstOrDefault(e => e.Name.LocalName == "Style" && e.Attribute("TargetType")?.Value == "Grid");
                Assert(propGridStyle != null, "MetadataPropertyGrid must define an inline Style with TargetType='Grid'");

                var propGridDefaultVisibility = propGridStyle!.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Visibility");
                Assert(propGridDefaultVisibility?.Attribute("Value")?.Value == "Collapsed",
                    "MetadataPropertyGrid must default Visibility to Collapsed when no database is selected");

                var propGridTrigger = propGridStyle.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "DataTrigger" &&
                    e.Attribute("Binding")?.Value == "{Binding HasSelectedDatabase}" &&
                    e.Attribute("Value")?.Value == "True");
                Assert(propGridTrigger != null, "MetadataPropertyGrid must define a DataTrigger for {Binding HasSelectedDatabase} == True");
                var propGridTriggerSetter = propGridTrigger!.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Visibility");
                Assert(propGridTriggerSetter?.Attribute("Value")?.Value == "Visible",
                    "MetadataPropertyGrid DataTrigger must set Visibility to Visible when HasSelectedDatabase is True");

                var propGridTextBlocks = metadataPropertyGrid.Elements().Where(e => e.Name.LocalName == "TextBlock").ToList();
                Assert(propGridTextBlocks.Count == 10, $"MetadataPropertyGrid should contain all 10 label and value TextBlocks, got {propGridTextBlocks.Count}");

                // 2. MetadataEmptyStateContainer sits beside MetadataPropertyGrid inside the metadata Border Grid
                var metadataEmptyStateContainer = mainDoc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "StackPanel" && e.Attribute(xName)?.Value == "MetadataEmptyStateContainer");
                Assert(metadataEmptyStateContainer != null, "MainWindow.xaml must define StackPanel x:Name='MetadataEmptyStateContainer'");
                Assert(metadataEmptyStateContainer!.Parent == metadataPropertyGrid.Parent,
                    "MetadataEmptyStateContainer and MetadataPropertyGrid must share the same parent Grid inside the metadata Border");
                Assert(metadataEmptyStateContainer.Attribute("Margin")?.Value == "12",
                    "MetadataEmptyStateContainer must specify valid Margin='12' on StackPanel");
                Assert(metadataEmptyStateContainer.Attribute("Padding") == null,
                    "MetadataEmptyStateContainer StackPanel must not specify invalid Padding attribute");
                Assert(metadataEmptyStateContainer.Attribute("HorizontalAlignment")?.Value == "Center",
                    "MetadataEmptyStateContainer must specify HorizontalAlignment='Center'");
                Assert(metadataEmptyStateContainer.Attribute("VerticalAlignment")?.Value == "Center",
                    "MetadataEmptyStateContainer must specify VerticalAlignment='Center'");

                var emptyContainerStyle = metadataEmptyStateContainer.Elements().FirstOrDefault(e => e.Name.LocalName == "StackPanel.Style")
                    ?.Elements().FirstOrDefault(e => e.Name.LocalName == "Style" && e.Attribute("TargetType")?.Value == "StackPanel");
                Assert(emptyContainerStyle != null, "MetadataEmptyStateContainer must define an inline Style with TargetType='StackPanel'");

                var emptyContainerDefaultVisibility = emptyContainerStyle!.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Visibility");
                Assert(emptyContainerDefaultVisibility?.Attribute("Value")?.Value == "Visible",
                    "MetadataEmptyStateContainer must default Visibility to Visible when no database is selected");

                var emptyContainerTrigger = emptyContainerStyle.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "DataTrigger" &&
                    e.Attribute("Binding")?.Value == "{Binding HasSelectedDatabase}" &&
                    e.Attribute("Value")?.Value == "True");
                Assert(emptyContainerTrigger != null, "MetadataEmptyStateContainer must define a DataTrigger for {Binding HasSelectedDatabase} == True");
                var emptyContainerTriggerSetter = emptyContainerTrigger!.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Visibility");
                Assert(emptyContainerTriggerSetter?.Attribute("Value")?.Value == "Collapsed",
                    "MetadataEmptyStateContainer DataTrigger must set Visibility to Collapsed when HasSelectedDatabase is True");

                // 3. lblMetadataEmptyState bindings, accessibility properties, and inherited #334155 high-contrast foreground
                var lblMetadataEmptyState = metadataEmptyStateContainer.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "TextBlock" && e.Attribute(xName)?.Value == "lblMetadataEmptyState");
                Assert(lblMetadataEmptyState != null, "MetadataEmptyStateContainer must contain TextBlock x:Name='lblMetadataEmptyState'");
                Assert(lblMetadataEmptyState!.Attribute("Text")?.Value == "{Binding MetadataEmptyStateText}",
                    "lblMetadataEmptyState Text must bind to {Binding MetadataEmptyStateText}");
                Assert(lblMetadataEmptyState.Attribute("FontSize")?.Value == "14",
                    "lblMetadataEmptyState must set FontSize='14'");
                Assert(lblMetadataEmptyState.Attribute("HorizontalAlignment")?.Value == "Center",
                    "lblMetadataEmptyState must set HorizontalAlignment='Center'");
                Assert(lblMetadataEmptyState.Attribute("TextWrapping")?.Value == "Wrap",
                    "lblMetadataEmptyState must set TextWrapping='Wrap'");
                Assert(lblMetadataEmptyState.Attribute("AutomationProperties.Name")?.Value == "{Binding MetadataEmptyStateText}",
                    "lblMetadataEmptyState AutomationProperties.Name must bind to {Binding MetadataEmptyStateText}");
                Assert(lblMetadataEmptyState.Attribute("AutomationProperties.HelpText")?.Value == "Metadata empty state guidance message.",
                    "lblMetadataEmptyState AutomationProperties.HelpText must equal 'Metadata empty state guidance message.'");
                Assert(lblMetadataEmptyState.Attribute("AutomationProperties.LiveSetting")?.Value == "Polite",
                    "lblMetadataEmptyState must configure AutomationProperties.LiveSetting='Polite' for WCAG 2.2 SC 4.1.3");
                Assert(lblMetadataEmptyState.Attribute("Foreground") == null,
                    "lblMetadataEmptyState must omit local Foreground so it inherits #334155 from App.xaml");
                Assert(lblMetadataEmptyState.Attribute("AutomationProperties.HeadingLevel") == null,
                    "lblMetadataEmptyState must omit AutomationProperties.HeadingLevel");

                // 4. Verify inherited Foreground (#334155) from App.xaml against metadata Border Background (White) meets WCAG 2.2 SC 1.4.3
                var metadataBorder = metadataPropertyGrid.Parent?.Parent;
                Assert(metadataBorder != null && metadataBorder.Name.LocalName == "Border",
                    "Metadata panel outer container should be a Border");
                Assert(metadataBorder!.Attribute("Background")?.Value == "White",
                    "Metadata Border Background should be White");

                var implicitTextBlockStyle = appDoc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Style" &&
                    e.Attribute("TargetType")?.Value == "TextBlock" &&
                    e.Attributes().All(a => a.Name.LocalName != "Key"));
                Assert(implicitTextBlockStyle != null, "App.xaml must define implicit TextBlock style");
                var fgSetter = implicitTextBlockStyle!.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Foreground");
                Assert(fgSetter?.Attribute("Value")?.Value == "#334155",
                    "App.xaml implicit TextBlock style must set Foreground='#334155'");

                double sR = 0x33 / 255.0;
                double sG = 0x41 / 255.0;
                double sB = 0x55 / 255.0;
                double rLin = sR <= 0.04045 ? sR / 12.92 : Math.Pow((sR + 0.055) / 1.055, 2.4);
                double gLin = sG <= 0.04045 ? sG / 12.92 : Math.Pow((sG + 0.055) / 1.055, 2.4);
                double bLin = sB <= 0.04045 ? sB / 12.92 : Math.Pow((sB + 0.055) / 1.055, 2.4);
                double lumFg = 0.2126 * rLin + 0.7152 * gLin + 0.0722 * bLin;
                double contrastAgainstWhite = (1.0 + 0.05) / (lumFg + 0.05);
                Assert(contrastAgainstWhite >= 4.5 && Math.Abs(contrastAgainstWhite - 10.35) < 0.1,
                    $"Expected inherited #334155 foreground contrast ~10.35:1 (>= 4.5:1) against White, got {contrastAgainstWhite:F2}:1");
            });

            RunSyncTest("MainViewModel_SelectedDatabase_MetadataAccessibleNames_EvaluatesCompositeStrings", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var textBlocks = doc.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToList();

                var collationTb = textBlocks.First(tb => tb.Attribute("AutomationProperties.Name")?.Value.Contains("SelectedDatabase.Collation") == true);
                var userColumnsTb = textBlocks.First(tb => tb.Attribute("AutomationProperties.Name")?.Value.Contains("SelectedDatabase.UserCharacterColumns") == true);
                var compatTb = textBlocks.First(tb => tb.Attribute("AutomationProperties.Name")?.Value.Contains("SelectedDatabase.CompatibilityLevel") == true);
                var ownerTb = textBlocks.First(tb => tb.Attribute("AutomationProperties.Name")?.Value.Contains("SelectedDatabase.Owner") == true);
                var sizeTb = textBlocks.First(tb => tb.Attribute("AutomationProperties.Name")?.Value.Contains("SelectedDatabase.Size") == true);

                // Helper to evaluate binding expression according to WPF binding rules
                string EvaluateMetadataAccessibleName(string bindingExpr, MainViewModel viewModel)
                {
                    string format = System.Text.RegularExpressions.Regex.Match(bindingExpr, @"StringFormat='([^']*)'").Groups[1].Value;
                    string fallback = System.Text.RegularExpressions.Regex.Match(bindingExpr, @"FallbackValue='([^']*)'").Groups[1].Value;
                    string targetNull = System.Text.RegularExpressions.Regex.Match(bindingExpr, @"TargetNullValue='([^']*)'").Groups[1].Value;
                    string propName = System.Text.RegularExpressions.Regex.Match(bindingExpr, @"SelectedDatabase\.(\w+)").Groups[1].Value;

                    if (viewModel.SelectedDatabase == null)
                    {
                        return fallback;
                    }

                    var prop = typeof(DatabaseInfo).GetProperty(propName);
                    var val = prop?.GetValue(viewModel.SelectedDatabase) as string;

                    if (string.IsNullOrEmpty(val))
                    {
                        return targetNull;
                    }

                    return string.Format(format, val);
                }

                var vm = new MainViewModel();

                // Case 1: SelectedDatabase is null -> returns FallbackValue
                Assert(vm.SelectedDatabase == null, "SelectedDatabase should be null initially");
                Assert(EvaluateMetadataAccessibleName(collationTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Database Default Collation: -",
                    "Expected fallback name 'Database Default Collation: -' when SelectedDatabase is null");
                Assert(EvaluateMetadataAccessibleName(userColumnsTb.Attribute("AutomationProperties.Name")!.Value, vm) == "User Character Columns: -",
                    "Expected fallback name 'User Character Columns: -' when SelectedDatabase is null");
                Assert(EvaluateMetadataAccessibleName(compatTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Compatibility Level: -",
                    "Expected fallback name 'Compatibility Level: -' when SelectedDatabase is null");
                Assert(EvaluateMetadataAccessibleName(ownerTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Owner: -",
                    "Expected fallback name 'Owner: -' when SelectedDatabase is null");
                Assert(EvaluateMetadataAccessibleName(sizeTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Size: -",
                    "Expected fallback name 'Size: -' when SelectedDatabase is null");

                // Case 2: SelectedDatabase has dynamic values -> returns formatted composite string
                var db = new DatabaseInfo
                {
                    Name = "ProductionDB",
                    Collation = "SQL_Latin1_General_CP1_CI_AS",
                    UserCharacterColumnCount = 42,
                    CompatibilityLevel = "150",
                    Owner = "domain\\dbadmin",
                    Size = "5120 MB"
                };
                vm.SelectedDatabase = db;

                Assert(EvaluateMetadataAccessibleName(collationTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Database Default Collation: SQL_Latin1_General_CP1_CI_AS",
                    "Expected composite accessible name with dynamic database default collation");
                Assert(EvaluateMetadataAccessibleName(userColumnsTb.Attribute("AutomationProperties.Name")!.Value, vm) == "User Character Columns: 42",
                    "Expected composite accessible name with dynamic user character column count");
                Assert(EvaluateMetadataAccessibleName(compatTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Compatibility Level: 150",
                    "Expected composite accessible name with dynamic compatibility level");
                Assert(EvaluateMetadataAccessibleName(ownerTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Owner: domain\\dbadmin",
                    "Expected composite accessible name with dynamic owner");
                Assert(EvaluateMetadataAccessibleName(sizeTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Size: 5120 MB",
                    "Expected composite accessible name with dynamic size");

                // Case 3: SelectedDatabase has null/empty properties -> returns TargetNullValue
                var emptyDb = new DatabaseInfo
                {
                    Name = "EmptyDB",
                    Collation = "",
                    UserCharacterColumns = "",
                    CompatibilityLevel = "",
                    Owner = "",
                    Size = ""
                };
                vm.SelectedDatabase = emptyDb;

                Assert(EvaluateMetadataAccessibleName(collationTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Database Default Collation: -",
                    "Expected TargetNullValue 'Database Default Collation: -' when collation is empty");
                Assert(EvaluateMetadataAccessibleName(userColumnsTb.Attribute("AutomationProperties.Name")!.Value, vm) == "User Character Columns: -",
                    "Expected TargetNullValue 'User Character Columns: -' when UserCharacterColumns is empty");
                Assert(EvaluateMetadataAccessibleName(compatTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Compatibility Level: -",
                    "Expected TargetNullValue 'Compatibility Level: -' when compatibility level is empty");
                Assert(EvaluateMetadataAccessibleName(ownerTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Owner: -",
                    "Expected TargetNullValue 'Owner: -' when owner is empty");
                Assert(EvaluateMetadataAccessibleName(sizeTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Size: -",
                    "Expected TargetNullValue 'Size: -' when size is empty");

                // Case 4: Switching back to null database returns fallback
                vm.SelectedDatabase = null;
                Assert(EvaluateMetadataAccessibleName(collationTb.Attribute("AutomationProperties.Name")!.Value, vm) == "Database Default Collation: -",
                    "Expected fallback name after resetting SelectedDatabase to null");
                Assert(EvaluateMetadataAccessibleName(userColumnsTb.Attribute("AutomationProperties.Name")!.Value, vm) == "User Character Columns: -",
                    "Expected fallback name for User Character Columns after resetting SelectedDatabase to null");
            });

            RunSyncTest("MainWindowXaml_StatusBarTextBlock_ConfiguredWithPoliteLiveSetting", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);

                Assert(content.Contains("Text=\"{Binding StatusMessage}\""), "MainWindow.xaml should contain status message binding");
                Assert(content.Contains("ToolTip=\"{Binding EffectiveStatusToolTip}\"") || content.Contains("ToolTip=\"{Binding StatusToolTip}\""), "MainWindow.xaml status TextBlock should have ToolTip binding");
                Assert(content.Contains("AutomationProperties.LiveSetting=\"Polite\""), "MainWindow.xaml status TextBlock should have AutomationProperties.LiveSetting=\"Polite\"");

                var doc = System.Xml.Linq.XDocument.Parse(content);
                var xNameAttr = System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");
                var statusTextBlock = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "TextBlock" && (e.Attribute(xNameAttr)?.Value == "StatusTextBlock" || e.Attribute("Name")?.Value == "StatusTextBlock"));
                Assert(statusTextBlock != null, "MainWindow.xaml should define StatusTextBlock TextBlock");
                var tooltipValue = statusTextBlock!.Attribute("ToolTip")?.Value;
                Assert(tooltipValue == "{Binding EffectiveStatusToolTip}" || tooltipValue == "{Binding StatusToolTip}", "StatusTextBlock must configure ToolTip binding");
            });

            RunSyncTest("MainWindowXaml_StatusBar_UsesConstrainedGridWithTextTrimming", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);

                int statusBarIndex = content.IndexOf("<!-- Status Bar at the bottom -->");
                Assert(statusBarIndex >= 0, "MainWindow.xaml should contain status bar section");
                string statusBarSection = content.Substring(statusBarIndex);

                Assert(statusBarSection.Contains("<Grid.ColumnDefinitions>"), "Status bar should contain Grid.ColumnDefinitions");
                Assert(statusBarSection.Contains("Width=\"*\""), "Status bar Grid should define star width column");
                Assert(statusBarSection.Contains("Width=\"Auto\""), "Status bar Grid should define Auto width column");
                Assert(statusBarSection.Contains("TextTrimming=\"CharacterEllipsis\""), "StatusTextBlock should have TextTrimming=\"CharacterEllipsis\"");
                Assert(statusBarSection.Contains("ToolTip=\"{Binding EffectiveStatusToolTip}\""), "StatusTextBlock should bind ToolTip to EffectiveStatusToolTip");
                Assert(statusBarSection.Contains("Grid.Column=\"0\""), "StatusTextBlock should be placed in Grid.Column 0");
                Assert(statusBarSection.Contains("Grid.Column=\"1\""), "ProgressBar should be placed in Grid.Column 1");
            });

            RunSyncTest("MainWindowXaml_StatusBarProgressBar_InheritsImplicitStyleIndeterminateAndHighContrastTriggers", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                var mainDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(mainWindowXamlPath));
                var appDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(appXamlPath));
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";

                // 1. Verify status ProgressBar in MainWindow.xaml inherits the implicit App.xaml style without local overrides
                var statusProgressBar = mainDoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "ProgressBar");
                Assert(statusProgressBar != null, "MainWindow.xaml must contain status ProgressBar");
                Assert(statusProgressBar!.Attribute("Value")?.Value == "{Binding ProgressPercent}",
                    "Status ProgressBar must keep Value=\"{Binding ProgressPercent}\"");
                Assert(statusProgressBar.Attribute("IsIndeterminate")?.Value == "{Binding IsIndeterminateProgress}",
                    "Status ProgressBar must keep IsIndeterminate=\"{Binding IsIndeterminateProgress}\"");
                Assert(statusProgressBar.Attribute("Visibility")?.Value == "{Binding IsBusy, Converter={StaticResource BooleanToVisibilityConverter}}",
                    "Status ProgressBar must keep Visibility bound to IsBusy");
                Assert(statusProgressBar.Attribute("AutomationProperties.Name")?.Value == "Operation Progress",
                    "Status ProgressBar must keep AutomationProperties.Name=\"Operation Progress\"");
                foreach (string localOverride in new[] { "Style", "Template", "Foreground", "Background", "BorderBrush" })
                {
                    Assert(statusProgressBar.Attribute(localOverride) == null,
                        $"Status ProgressBar must not set local {localOverride} attribute so implicit App.xaml ProgressBar style applies");
                }

                // 2. Verify Determinate and Indeterminate VisualStates and repeating Animation Storyboard in App.xaml
                var progressBarStyle = appDoc.Descendants().First(e =>
                    e.Name.LocalName == "Style" &&
                    e.Attribute("TargetType")?.Value == "ProgressBar" &&
                    e.Attributes().All(a => a.Name.LocalName != "Key"));
                var controlTemplate = progressBarStyle.Descendants().First(e => e.Name.LocalName == "ControlTemplate");

                var commonStatesGroup = controlTemplate.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "VisualStateGroup" &&
                    e.Attribute(xNs + "Name")?.Value == "CommonStates");
                Assert(commonStatesGroup != null, "ProgressBar ControlTemplate must declare VisualStateGroup x:Name=\"CommonStates\"");

                var determinateState = commonStatesGroup!.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "VisualState" &&
                    e.Attribute(xNs + "Name")?.Value == "Determinate");
                Assert(determinateState != null, "CommonStates must declare VisualState x:Name=\"Determinate\"");

                var indeterminateState = commonStatesGroup.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "VisualState" &&
                    e.Attribute(xNs + "Name")?.Value == "Indeterminate");
                Assert(indeterminateState != null, "CommonStates must declare VisualState x:Name=\"Indeterminate\"");

                var storyboard = indeterminateState!.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Storyboard" &&
                    e.Attribute("RepeatBehavior")?.Value == "Forever");
                Assert(storyboard != null, "Indeterminate VisualState must declare Storyboard RepeatBehavior=\"Forever\"");
                Assert(storyboard!.Elements().Any(e =>
                    e.Name.LocalName == "DoubleAnimationUsingKeyFrames" &&
                    e.Attribute("Storyboard.TargetName")?.Value == "Animation" &&
                    (e.Attribute("Storyboard.TargetProperty")?.Value.Contains("ScaleX") ?? false)),
                    "Indeterminate Storyboard must animate ScaleX on Animation element");
                Assert(storyboard.Elements().Any(e =>
                    e.Name.LocalName == "PointAnimationUsingKeyFrames" &&
                    e.Attribute("Storyboard.TargetName")?.Value == "Animation" &&
                    (e.Attribute("Storyboard.TargetProperty")?.Value.Contains("RenderTransformOrigin") ?? false)),
                    "Indeterminate Storyboard must animate RenderTransformOrigin on Animation element");

                var indeterminateTemplateTrigger = controlTemplate.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Trigger" &&
                    e.Attribute("Property")?.Value == "IsIndeterminate" &&
                    string.Equals(e.Attribute("Value")?.Value, "True", StringComparison.OrdinalIgnoreCase));
                Assert(indeterminateTemplateTrigger != null, "ProgressBar ControlTemplate must declare Trigger for IsIndeterminate=\"True\"");
                Assert(indeterminateTemplateTrigger!.Elements().Any(s =>
                    s.Name.LocalName == "Setter" &&
                    s.Attribute("TargetName")?.Value == "Indicator" &&
                    s.Attribute("Property")?.Value == "Visibility" &&
                    s.Attribute("Value")?.Value == "Collapsed"),
                    "IsIndeterminate=\"True\" trigger must collapse Indicator");

                // 3. Verify Style.Triggers for IsEnabled="False" and SystemParameters.HighContrast DataTrigger
                var styleTriggers = progressBarStyle.Elements().FirstOrDefault(e => e.Name.LocalName == "Style.Triggers");
                Assert(styleTriggers != null, "ProgressBar style must declare <Style.Triggers>");

                var disabledTrigger = styleTriggers!.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Trigger" &&
                    e.Attribute("Property")?.Value == "IsEnabled" &&
                    e.Attribute("Value")?.Value == "False");
                Assert(disabledTrigger != null, "ProgressBar Style.Triggers must declare <Trigger Property=\"IsEnabled\" Value=\"False\">");
                var disabledSetters = disabledTrigger!.Elements().Where(e => e.Name.LocalName == "Setter").ToList();
                Assert(disabledSetters.Any(s => s.Attribute("Property")?.Value == "Background" && s.Attribute("Value")?.Value == "{StaticResource DisabledBackgroundBrush}"),
                    "ProgressBar disabled trigger must map Background to {StaticResource DisabledBackgroundBrush}");
                Assert(disabledSetters.Any(s => s.Attribute("Property")?.Value == "BorderBrush" &&
                    (s.Attribute("Value")?.Value == "{StaticResource DisabledForegroundBrush}" || s.Attribute("Value")?.Value == "{StaticResource DisabledBackgroundBrush}")),
                    "ProgressBar disabled trigger must map BorderBrush to a disabled brush resource");
                Assert(disabledSetters.Any(s => s.Attribute("Property")?.Value == "Foreground" && s.Attribute("Value")?.Value == "{StaticResource DisabledForegroundBrush}"),
                    "ProgressBar disabled trigger must map Foreground to {StaticResource DisabledForegroundBrush}");

                var highContrastTrigger = styleTriggers.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "DataTrigger" &&
                    (e.Attribute("Binding")?.Value.Contains("SystemParameters.HighContrast") ?? false) &&
                    string.Equals(e.Attribute("Value")?.Value, "True", StringComparison.OrdinalIgnoreCase));
                Assert(highContrastTrigger != null, "ProgressBar Style.Triggers must declare a DataTrigger on SystemParameters.HighContrast == True");

                var hcSetters = highContrastTrigger!.Elements().Where(e => e.Name.LocalName == "Setter").ToList();
                Assert(hcSetters.Any(s =>
                    s.Attribute("Property")?.Value == "Background" &&
                    (s.Attribute("Value")?.Value.Contains("DynamicResource") ?? false) &&
                    (s.Attribute("Value")?.Value.Contains("SystemColors.WindowBrushKey") ?? false)),
                    "HighContrast DataTrigger must map Background to {DynamicResource {x:Static SystemColors.WindowBrushKey}}");
                Assert(hcSetters.Any(s =>
                    s.Attribute("Property")?.Value == "BorderBrush" &&
                    (s.Attribute("Value")?.Value.Contains("DynamicResource") ?? false) &&
                    (s.Attribute("Value")?.Value.Contains("SystemColors.WindowTextBrushKey") ?? false)),
                    "HighContrast DataTrigger must map BorderBrush to {DynamicResource {x:Static SystemColors.WindowTextBrushKey}}");
                Assert(hcSetters.Any(s =>
                    s.Attribute("Property")?.Value == "Foreground" &&
                    (s.Attribute("Value")?.Value.Contains("DynamicResource") ?? false) &&
                    (s.Attribute("Value")?.Value.Contains("SystemColors.HighlightBrushKey") ?? false)),
                    "HighContrast DataTrigger must map Foreground to {DynamicResource {x:Static SystemColors.HighlightBrushKey}}");
            });

            RunSyncTest("MainViewModel_EffectiveStatusToolTip_FallsBackToStatusMessage", () =>
            {
                var mockService = new MockDatabaseService();
                var vm = new MainViewModel(mockService);

                // Initial state: StatusToolTip is null, StatusMessage is "Ready"
                Assert(vm.StatusToolTip == null, "Initial StatusToolTip should be null");
                Assert(vm.StatusMessage == "Ready", "Initial StatusMessage should be 'Ready'");
                Assert(vm.EffectiveStatusToolTip == "Ready", $"Expected EffectiveStatusToolTip to fall back to 'Ready', got '{vm.EffectiveStatusToolTip}'");

                var changedProperties = new List<string>();
                vm.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != null) changedProperties.Add(e.PropertyName);
                };

                // Changing StatusMessage should raise PropertyChanged for EffectiveStatusToolTip when StatusToolTip is null
                changedProperties.Clear();
                vm.StatusMessage = "Processing database collation...";
                Assert(vm.EffectiveStatusToolTip == "Processing database collation...", $"Expected EffectiveStatusToolTip to update to new StatusMessage, got '{vm.EffectiveStatusToolTip}'");
                Assert(changedProperties.Contains(nameof(MainViewModel.StatusMessage)), "StatusMessage property change should be notified");
                Assert(changedProperties.Contains(nameof(MainViewModel.EffectiveStatusToolTip)), "EffectiveStatusToolTip property change should be notified when StatusMessage changes");

                // Setting StatusToolTip should override StatusMessage in EffectiveStatusToolTip
                changedProperties.Clear();
                vm.StatusToolTip = "Detailed progress tooltip text";
                Assert(vm.EffectiveStatusToolTip == "Detailed progress tooltip text", $"Expected EffectiveStatusToolTip to return StatusToolTip, got '{vm.EffectiveStatusToolTip}'");
                Assert(changedProperties.Contains(nameof(MainViewModel.StatusToolTip)), "StatusToolTip property change should be notified");
                Assert(changedProperties.Contains(nameof(MainViewModel.EffectiveStatusToolTip)), "EffectiveStatusToolTip property change should be notified when StatusToolTip changes");

                // Resetting StatusToolTip to null should fall back to StatusMessage again
                changedProperties.Clear();
                vm.StatusToolTip = null;
                Assert(vm.EffectiveStatusToolTip == "Processing database collation...", $"Expected EffectiveStatusToolTip to fall back to StatusMessage after nulling tooltip, got '{vm.EffectiveStatusToolTip}'");
                Assert(changedProperties.Contains(nameof(MainViewModel.EffectiveStatusToolTip)), "EffectiveStatusToolTip property change should be notified when StatusToolTip cleared");

                // Setting empty StatusToolTip should also fall back to StatusMessage
                vm.StatusToolTip = string.Empty;
                Assert(vm.EffectiveStatusToolTip == "Processing database collation...", $"Expected EffectiveStatusToolTip to fall back to StatusMessage when tooltip is empty string, got '{vm.EffectiveStatusToolTip}'");

                // SetStatus helper method should also update EffectiveStatusToolTip
                vm.SetStatus("Final status", "Explicit tooltip");
                Assert(vm.EffectiveStatusToolTip == "Explicit tooltip", $"Expected EffectiveStatusToolTip 'Explicit tooltip', got '{vm.EffectiveStatusToolTip}'");

                vm.SetStatus("Another status");
                Assert(vm.EffectiveStatusToolTip == "Another status", $"Expected EffectiveStatusToolTip 'Another status', got '{vm.EffectiveStatusToolTip}'");
            });

            RunSyncTest("AppXaml_ButtonControlTemplates_IncorporateFocusVisualBorderAndTrigger", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                string content = System.IO.File.ReadAllText(appXamlPath);

                Assert(content.Contains("<ControlTemplate.Triggers>"), "Button ControlTemplate should contain triggers");
                Assert(content.Contains("<Trigger Property=\"IsKeyboardFocused\" Value=\"True\">"), "Button ControlTemplate should have IsKeyboardFocused trigger");
                Assert(content.Contains("Property=\"BorderBrush\" Value=\"{StaticResource FocusBorderBrush}\""), "Button ControlTemplate trigger should set BorderBrush to FocusBorderBrush");
                Assert(content.Contains("x:Key=\"PrimaryButton\""), "App.xaml should define PrimaryButton style");
                Assert(content.Contains("x:Key=\"SecondaryButton\""), "App.xaml should define SecondaryButton style");
            });

            RunSyncTest("IDatabaseService_Declares_GetServerInitializationDataAsync", () =>
            {
                var method = typeof(IDatabaseService).GetMethod("GetServerInitializationDataAsync", new[] { typeof(CancellationToken) });
                Assert(method != null, "IDatabaseService must declare GetServerInitializationDataAsync(CancellationToken).");
                Assert(method!.ReturnType == typeof(Task<ServerInitializationData>), "GetServerInitializationDataAsync must return Task<ServerInitializationData>.");

                var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
                Assert(typeof(IDatabaseService).GetMethods(flags).All(m => m.Name != "TestConnectionAsync"),
                    "IDatabaseService must not declare TestConnectionAsync.");
                Assert(typeof(IDatabaseService).GetMethods(flags).All(m => m.Name != "GetDefaultBackupDirectoryAsync"),
                    "IDatabaseService must not declare GetDefaultBackupDirectoryAsync.");
                Assert(typeof(DatabaseService).GetMethods(flags).All(m => m.Name != "TestConnectionAsync"),
                    "DatabaseService must not declare TestConnectionAsync.");
                Assert(typeof(DatabaseService).GetMethods(flags).All(m => m.Name != "GetDefaultBackupDirectoryAsync"),
                    "DatabaseService must not declare GetDefaultBackupDirectoryAsync.");
                Assert(typeof(DatabaseService).GetMethods(flags).All(m => m.Name != "EvaluateColumnCollations"),
                    "DatabaseService must not declare unused EvaluateColumnCollations.");
            });

            RunSyncTest("DatabaseService_EvaluateColumnCollationCounts_ClampsNegativeAndRetainedCounts_AndHandlesBlankTargets", () =>
            {
                bool threwOnNullReport = false;
                try
                {
                    DatabaseService.EvaluateColumnCollationCounts(5, 2, "Latin1_General_100_CI_AS", null!);
                }
                catch (ArgumentNullException ex) when (ex.ParamName == "report")
                {
                    threwOnNullReport = true;
                }
                Assert(threwOnNullReport, "EvaluateColumnCollationCounts must throw ArgumentNullException when report is null.");

                var report = new PreflightReport { DatabaseName = "ScopeCountsDB" };

                // Negative total and negative retained counts clamp to zero; target collation trims whitespace
                DatabaseService.EvaluateColumnCollationCounts(-10, -4, "  Latin1_General_100_CI_AS  ", report);
                Assert(report.TargetCollation == "Latin1_General_100_CI_AS",
                    $"Expected trimmed TargetCollation 'Latin1_General_100_CI_AS', got '{report.TargetCollation}'.");
                Assert(report.UserCharacterColumnCount == 0,
                    $"Expected negative total count to clamp to 0, got {report.UserCharacterColumnCount}.");
                Assert(report.RetainedColumnCount == 0,
                    $"Expected negative retained count to clamp to 0, got {report.RetainedColumnCount}.");

                // Positive total with negative retained clamps retained to zero
                DatabaseService.EvaluateColumnCollationCounts(18, -3, "Latin1_General_100_CI_AS", report);
                Assert(report.UserCharacterColumnCount == 18,
                    $"Expected UserCharacterColumnCount 18, got {report.UserCharacterColumnCount}.");
                Assert(report.RetainedColumnCount == 0,
                    $"Expected negative retained count to clamp to 0 when total is positive, got {report.RetainedColumnCount}.");

                // Retained count exceeding total count clamps to normalized total count
                DatabaseService.EvaluateColumnCollationCounts(12, 29, "Latin1_General_100_CI_AS", report);
                Assert(report.UserCharacterColumnCount == 12,
                    $"Expected UserCharacterColumnCount 12, got {report.UserCharacterColumnCount}.");
                Assert(report.RetainedColumnCount == 12,
                    $"Expected RetainedColumnCount clamped to total (12), got {report.RetainedColumnCount}.");

                // Valid in-range counts are preserved
                DatabaseService.EvaluateColumnCollationCounts(25, 9, "SQL_Latin1_General_CP1_CS_AS", report);
                Assert(report.TargetCollation == "SQL_Latin1_General_CP1_CS_AS",
                    $"Expected TargetCollation 'SQL_Latin1_General_CP1_CS_AS', got '{report.TargetCollation}'.");
                Assert(report.UserCharacterColumnCount == 25,
                    $"Expected UserCharacterColumnCount 25, got {report.UserCharacterColumnCount}.");
                Assert(report.RetainedColumnCount == 9,
                    $"Expected RetainedColumnCount 9, got {report.RetainedColumnCount}.");

                // Blank, whitespace, and null target collations reset RetainedColumnCount to 0 and normalize TargetCollation to empty
                DatabaseService.EvaluateColumnCollationCounts(25, 14, "", report);
                Assert(report.TargetCollation == string.Empty,
                    $"Expected empty TargetCollation for empty input, got '{report.TargetCollation}'.");
                Assert(report.UserCharacterColumnCount == 25,
                    $"Expected UserCharacterColumnCount 25 for empty target, got {report.UserCharacterColumnCount}.");
                Assert(report.RetainedColumnCount == 0,
                    $"Expected RetainedColumnCount 0 for empty target, got {report.RetainedColumnCount}.");

                DatabaseService.EvaluateColumnCollationCounts(19, 11, "   \t  ", report);
                Assert(report.TargetCollation == string.Empty,
                    $"Expected empty TargetCollation for whitespace input, got '{report.TargetCollation}'.");
                Assert(report.UserCharacterColumnCount == 19,
                    $"Expected UserCharacterColumnCount 19 for whitespace target, got {report.UserCharacterColumnCount}.");
                Assert(report.RetainedColumnCount == 0,
                    $"Expected RetainedColumnCount 0 for whitespace target, got {report.RetainedColumnCount}.");

                DatabaseService.EvaluateColumnCollationCounts(-5, 8, null, report);
                Assert(report.TargetCollation == string.Empty,
                    $"Expected empty TargetCollation for null input, got '{report.TargetCollation}'.");
                Assert(report.UserCharacterColumnCount == 0,
                    $"Expected negative total count to clamp to 0 for null target, got {report.UserCharacterColumnCount}.");
                Assert(report.RetainedColumnCount == 0,
                    $"Expected RetainedColumnCount 0 for null target, got {report.RetainedColumnCount}.");
            });

            RunSyncTest("ServerInitializationData_DoesNotExposeObsoletePropertyShims", () =>
            {
                var backupDirectoryProp = typeof(ServerInitializationData).GetProperty("BackupDirectory");
                Assert(backupDirectoryProp == null, "ServerInitializationData must not expose obsolete BackupDirectory property shim.");

                var collationsProp = typeof(ServerInitializationData).GetProperty("Collations");
                Assert(collationsProp == null, "ServerInitializationData must not expose obsolete Collations property shim.");

                var defaultBackupDirProp = typeof(ServerInitializationData).GetProperty("DefaultBackupDirectory");
                Assert(defaultBackupDirProp != null, "ServerInitializationData must expose canonical DefaultBackupDirectory property.");
                Assert(defaultBackupDirProp!.PropertyType == typeof(string), "DefaultBackupDirectory must be of type string.");

                var supportedCollationsProp = typeof(ServerInitializationData).GetProperty("SupportedCollations");
                Assert(supportedCollationsProp != null, "ServerInitializationData must expose canonical SupportedCollations property.");
                Assert(supportedCollationsProp!.PropertyType == typeof(List<string>), "SupportedCollations must be of type List<string>.");

                var databasesProp = typeof(ServerInitializationData).GetProperty("Databases");
                Assert(databasesProp != null, "ServerInitializationData must expose canonical Databases property.");
                Assert(databasesProp!.PropertyType == typeof(List<DatabaseInfo>), "Databases must be of type List<DatabaseInfo>.");
            });

            RunSyncTest("IDatabaseService_DoesNotExposeObsoleteBackupRestoreShims", () =>
            {
                var backupShim = typeof(IDatabaseService).GetMethod(
                    "BackupDatabaseAsync",
                    new[] { typeof(string), typeof(string), typeof(CancellationToken) });
                Assert(backupShim == null, "IDatabaseService must not expose obsolete three-parameter BackupDatabaseAsync shim.");

                var restoreShim = typeof(IDatabaseService).GetMethod(
                    "RestoreDatabaseAsync",
                    new[] { typeof(string), typeof(string), typeof(CancellationToken) });
                Assert(restoreShim == null, "IDatabaseService must not expose obsolete three-parameter RestoreDatabaseAsync shim.");

                var canonicalBackup = typeof(IDatabaseService).GetMethod(
                    "BackupDatabaseAsync",
                    new[] { typeof(string), typeof(string), typeof(IProgress<int>), typeof(CancellationToken) });
                Assert(canonicalBackup != null, "IDatabaseService must expose canonical four-parameter BackupDatabaseAsync method.");
                Assert(canonicalBackup!.ReturnType == typeof(Task<string>), "Canonical BackupDatabaseAsync must return Task<string>.");

                var canonicalRestore = typeof(IDatabaseService).GetMethod(
                    "RestoreDatabaseAsync",
                    new[] { typeof(string), typeof(string), typeof(IProgress<int>), typeof(CancellationToken) });
                Assert(canonicalRestore != null, "IDatabaseService must expose canonical four-parameter RestoreDatabaseAsync method.");
                Assert(canonicalRestore!.ReturnType == typeof(Task), "Canonical RestoreDatabaseAsync must return Task.");
            });

            RunSyncTest("DatabaseService_DoesNotExposeObsoleteBackupRestoreShims", () =>
            {
                var backupShim = typeof(DatabaseService).GetMethod(
                    "BackupDatabaseAsync",
                    new[] { typeof(string), typeof(string), typeof(CancellationToken) });
                Assert(backupShim == null, "DatabaseService must not expose obsolete three-parameter BackupDatabaseAsync shim.");

                var restoreShim = typeof(DatabaseService).GetMethod(
                    "RestoreDatabaseAsync",
                    new[] { typeof(string), typeof(string), typeof(CancellationToken) });
                Assert(restoreShim == null, "DatabaseService must not expose obsolete three-parameter RestoreDatabaseAsync shim.");

                var canonicalBackup = typeof(DatabaseService).GetMethod(
                    "BackupDatabaseAsync",
                    new[] { typeof(string), typeof(string), typeof(IProgress<int>), typeof(CancellationToken) });
                Assert(canonicalBackup != null, "DatabaseService must expose canonical four-parameter BackupDatabaseAsync method.");
                Assert(canonicalBackup!.ReturnType == typeof(Task<string>), "Canonical BackupDatabaseAsync must return Task<string>.");

                var canonicalRestore = typeof(DatabaseService).GetMethod(
                    "RestoreDatabaseAsync",
                    new[] { typeof(string), typeof(string), typeof(IProgress<int>), typeof(CancellationToken) });
                Assert(canonicalRestore != null, "DatabaseService must expose canonical four-parameter RestoreDatabaseAsync method.");
                Assert(canonicalRestore!.ReturnType == typeof(Task), "Canonical RestoreDatabaseAsync must return Task.");
            });

            await RunAsyncTest("DatabaseService_GetServerInitializationDataAsync_ThrowsOperationCanceledException_WhenTokenCancelled", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new DatabaseService(logger);
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                using var cts = new CancellationTokenSource();
                cts.Cancel();

                bool wasAbortedWithCancellation = false;
                try
                {
                    await dbService.GetServerInitializationDataAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    wasAbortedWithCancellation = true;
                }
                catch (Exception ex) when (ex.InnerException is OperationCanceledException)
                {
                    wasAbortedWithCancellation = true;
                }

                Assert(wasAbortedWithCancellation, "GetServerInitializationDataAsync must abort with OperationCanceledException when cancellation token is cancelled.");
            });

            RunSyncTest("DatabaseService_DefaultBackupDirectoryQuery_ContainsExpectedFallbackSteps", () =>
            {
                var field = typeof(DatabaseService).GetField("DefaultBackupDirectoryQuery", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                Assert(field != null, "DefaultBackupDirectoryQuery constant not found on DatabaseService.");
                var query = field!.GetValue(null) as string;
                Assert(!string.IsNullOrEmpty(query), "DefaultBackupDirectoryQuery should not be null or empty.");

                Assert(query!.Contains("SERVERPROPERTY('InstanceDefaultBackupPath')"),
                    "DefaultBackupDirectoryQuery should attempt InstanceDefaultBackupPath first.");
                Assert(query.Contains(@"Software\Microsoft\MSSQLServer\MSSQLServer"),
                    "DefaultBackupDirectoryQuery should attempt registry lookup at Software\\Microsoft\\MSSQLServer\\MSSQLServer.");
                Assert(query.Contains(@"Software\Microsoft\MSSQLServer\MSSQLServer\MSSQLServer"),
                    "DefaultBackupDirectoryQuery should attempt secondary registry lookup at Software\\Microsoft\\MSSQLServer\\MSSQLServer\\MSSQLServer.");
                Assert(query.Contains("SERVERPROPERTY('InstanceDefaultDataPath')"),
                    "DefaultBackupDirectoryQuery should fall back to InstanceDefaultDataPath.");
                Assert(query.Contains("SELECT ISNULL(@path, '') AS DefaultBackupPath;"),
                    "DefaultBackupDirectoryQuery should return DefaultBackupPath column with fallback to empty string.");
            });

            await RunAsyncTest("ConnectAsync_CallsGetServerInitializationDataAsync_InSingleStep", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "CatalogDB" } },
                    CollationsToReturn = new List<string> { "Latin1_General_CI_AS" },
                    DefaultBackupDirectoryToReturn = "C:\\Backups"
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();

                Assert(mockService.GetServerInitializationDataCount == 1, $"Expected GetServerInitializationDataAsync to be called once, got {mockService.GetServerInitializationDataCount}");
                Assert(vm.IsConnected, "Expected IsConnected to be true after single-step initialization");
            });

            await RunAsyncTest("ConnectAsync_PopulatesDatabasesCollationsAndBackupDirectory_Atomically", async () =>
            {
                var expectedDb = new DatabaseInfo { Name = "ProductionDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { expectedDb },
                    CollationsToReturn = new List<string> { "SQL_Latin1_General_CP1_CI_AS", "Latin1_General_BIN" },
                    DefaultBackupDirectoryToReturn = "D:\\SQLServer\\Backups"
                };

                var vm = new MainViewModel(mockService);

                Assert(vm.Databases.Count == 0, "Databases should be empty initially");
                Assert(vm.SupportedCollations.Count == 0, "SupportedCollations should be empty initially");
                Assert(vm.BackupDirectory != "D:\\SQLServer\\Backups", "BackupDirectory should not be target server path initially");

                await vm.ConnectAsync();

                Assert(vm.IsConnected, "IsConnected should be true");
                Assert(vm.StatusMessage == "Connected to server. Database operations panel unlocked.", $"Expected StatusMessage to announce operations panel unlock, got '{vm.StatusMessage}'");
                Assert(vm.BackupDirectory == "D:\\SQLServer\\Backups", $"Expected BackupDirectory 'D:\\SQLServer\\Backups', got '{vm.BackupDirectory}'");
                Assert(vm.Databases.Count == 1 && vm.Databases[0].Name == "ProductionDB", "Databases should contain ProductionDB");
                Assert(vm.SupportedCollations.Count == 2 && vm.SupportedCollations.Contains("Latin1_General_BIN"), "SupportedCollations should contain expected collations");
            });

            await RunAsyncTest("ConnectAsync_WhenCancelled_AbortsAndPreservesState", async () =>
            {
                using var cts = new CancellationTokenSource();
                var mockService = new MockDatabaseService
                {
                    OnGetServerInitializationData = async token =>
                    {
                        await Task.Delay(1, token);
                        throw new OperationCanceledException();
                    }
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();

                Assert(!vm.IsConnected, "IsConnected should remain false when ConnectAsync is cancelled");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Expected cancellation status message, got '{vm.StatusMessage}'");
                Assert(vm.Databases.Count == 0, "Databases should remain empty on cancellation");
            });

            RunSyncTest("DatabaseService_AttachProgressHandler_MethodExistsAndHandlesNullProgress", () =>
            {
                var method = typeof(DatabaseService).GetMethod("AttachProgressHandler", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                Assert(method != null, "AttachProgressHandler method not found in DatabaseService");

                var parameters = method!.GetParameters();
                Assert(parameters.Length == 2, $"Expected 2 parameters, found {parameters.Length}");
                Assert(parameters[0].ParameterType.Name == "SqlConnection", "First parameter should be SqlConnection");
                Assert(parameters[1].ParameterType == typeof(IProgress<int>), "Second parameter should be IProgress<int>");

                var conn = (IDisposable?)Activator.CreateInstance(parameters[0].ParameterType);
                try
                {
                    // Invoking AttachProgressHandler with null progress must safely do nothing without raising an exception
                    method.Invoke(null, new object?[] { conn, null });
                }
                finally
                {
                    conn?.Dispose();
                }
            });

            RunSyncTest("DatabaseService_ProgressRegex_MatchesValidFormat", () =>
            {
                var regex = new System.Text.RegularExpressions.Regex(@"(\d+)\s*percent\s+processed", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                var match1 = regex.Match("10 percent processed.");
                Assert(match1.Success && match1.Groups[1].Value == "10", "Failed to parse '10 percent processed.'");

                var match2 = regex.Match("50 PERCENT PROCESSED");
                Assert(match2.Success && match2.Groups[1].Value == "50", "Failed to parse '50 PERCENT PROCESSED'");

                var match3 = regex.Match("100 percent processed");
                Assert(match3.Success && match3.Groups[1].Value == "100", "Failed to parse '100 percent processed'");

                Assert(!regex.Match("Non matching info string").Success, "Non-matching string incorrectly matched");
            });

            RunSyncTest("DatabaseService_ProgressParsing_ExtractsPercentageCorrectly", () =>
            {
                int? ParsePercent(string? message)
                {
                    if (string.IsNullOrEmpty(message))
                    {
                        return null;
                    }
                    var match = System.Text.RegularExpressions.Regex.Match(message, @"(\d+)\s*percent\s+processed", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (match.Success && int.TryParse(match.Groups[1].Value, out int percent))
                    {
                        return percent;
                    }
                    return null;
                }

                // Standard percentage messages
                Assert(ParsePercent("10 percent processed.") == 10, "Failed to parse '10 percent processed.'");
                Assert(ParsePercent("50 PERCENT PROCESSED") == 50, "Failed to parse '50 PERCENT PROCESSED'");
                Assert(ParsePercent("100 percent processed") == 100, "Failed to parse '100 percent processed'");
                Assert(ParsePercent("0 percent processed.") == 0, "Failed to parse '0 percent processed.'");
                Assert(ParsePercent("25  percent   processed.") == 25, "Failed to parse message with extra whitespace");
                Assert(ParsePercent("Backup operation: 75 percent processed.") == 75, "Failed to parse prefixed message");

                // Invalid formats
                Assert(ParsePercent("Non matching info string") == null, "Invalid format without percentage should return null");
                Assert(ParsePercent("Processed 100 percent.") == null, "Reverse phrase should not match");
                Assert(ParsePercent("percent processed") == null, "Missing number should return null");
                Assert(ParsePercent("abc percent processed") == null, "Non-numeric token should return null");
                Assert(ParsePercent("100 percent done") == null, "Different phrase should return null");

                // Empty strings and null
                Assert(ParsePercent("") == null, "Empty string should return null");
                Assert(ParsePercent(null) == null, "Null string should return null");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_ReportsBackupProgressPercentagesAndUpdatesUI", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "ProgressDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    BackupProgressSimulator = progress =>
                    {
                        progress?.Report(30);
                        progress?.Report(70);
                        progress?.Report(100);
                    }
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                var reportedPercents = new List<int>();
                bool wasDeterminateDuringProgress = false;
                string? statusFor100Percent = null;

                vm.PropertyChanged += (sender, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.ProgressPercent))
                    {
                        reportedPercents.Add(vm.ProgressPercent);
                        if (!vm.IsIndeterminateProgress)
                        {
                            wasDeterminateDuringProgress = true;
                        }
                    }
                    if (args.PropertyName == nameof(MainViewModel.StatusMessage) && vm.StatusMessage.Contains("100%"))
                    {
                        statusFor100Percent = vm.StatusMessage;
                    }
                };

                await vm.ProcessCollationChangeAsync();

                Assert(reportedPercents.Contains(30) && reportedPercents.Contains(70) && reportedPercents.Contains(100), $"Expected reported percents to contain 30, 70, 100, got [{string.Join(", ", reportedPercents)}]");
                Assert(wasDeterminateDuringProgress, "Expected IsIndeterminateProgress to be false during progress reporting");
                Assert(statusFor100Percent != null && statusFor100Percent.Contains("100%"), $"Expected status message during progress to contain 100%, got '{statusFor100Percent}'");
                Assert(vm.ProgressPercent == 0, $"Expected ProgressPercent to reset to 0 after process completes, got {vm.ProgressPercent}");
                Assert(vm.IsIndeterminateProgress == true, "Expected IsIndeterminateProgress to reset to true after process completes");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_ReportsRestoreProgressPercentagesOnFailure", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "RestoreDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    ShouldAlterCollationThrow = true,
                    RestoreProgressSimulator = progress =>
                    {
                        progress?.Report(50);
                    }
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                int restoreReportedPercent = -1;
                vm.PropertyChanged += (sender, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.ProgressPercent) && vm.ProgressPercent == 50)
                    {
                        restoreReportedPercent = vm.ProgressPercent;
                    }
                };

                await vm.ProcessCollationChangeAsync();

                Assert(restoreReportedPercent == 50, $"Expected restore progress percent to report 50, got {restoreReportedPercent}");
                Assert(vm.ProgressPercent == 0, "Expected ProgressPercent to reset to 0 after restore completes");
                Assert(vm.IsIndeterminateProgress == true, "Expected IsIndeterminateProgress to reset to true after restore completes");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_ReportsRestoreProgressPercentagesOnCancellation", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "CancelProgressRestoreDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    RestoreProgressSimulator = progress =>
                    {
                        progress?.Report(75);
                    }
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                mockService.OnAlterCollation = async token =>
                {
                    vm.Cancel();
                    token.ThrowIfCancellationRequested();
                    await Task.CompletedTask;
                };

                int restoreReportedPercent = -1;
                string? restoreReportedStatus = null;
                vm.PropertyChanged += (sender, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.ProgressPercent) && vm.ProgressPercent == 75)
                    {
                        restoreReportedPercent = vm.ProgressPercent;
                    }
                    if (args.PropertyName == nameof(MainViewModel.StatusMessage) && vm.StatusMessage == "Restoring database... 75%")
                    {
                        restoreReportedStatus = vm.StatusMessage;
                    }
                };

                await vm.ProcessCollationChangeAsync();

                Assert(restoreReportedPercent == 75, $"Expected restore progress percent to report 75, got {restoreReportedPercent}");
                Assert(restoreReportedStatus == "Restoring database... 75%", $"Expected restore status message 'Restoring database... 75%', got '{restoreReportedStatus}'");
                Assert(vm.ProgressPercent == 0, "Expected ProgressPercent to reset to 0 after cancellation rollback completes");
                Assert(vm.IsIndeterminateProgress == true, "Expected IsIndeterminateProgress to reset to true after cancellation rollback completes");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Expected final StatusMessage 'Operation cancelled by user.', got '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_ResetsProgressAndEnablesIndeterminate_DuringAlterCollation", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "AlterProgressDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                int capturedProgressPercent = -1;
                bool? capturedIsIndeterminate = null;
                string? capturedStatusMessage = null;

                MainViewModel? vm = null;
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                    BackupProgressSimulator = progress =>
                    {
                        // Simulate backup finishing at 100%, which turns off indeterminate mode
                        progress?.Report(100);
                    },
                    OnAlterCollation = async ct =>
                    {
                        capturedProgressPercent = vm!.ProgressPercent;
                        capturedIsIndeterminate = vm.IsIndeterminateProgress;
                        capturedStatusMessage = vm.StatusMessage;
                        await Task.CompletedTask;
                    }
                };

                vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                await vm.ProcessCollationChangeAsync();

                Assert(capturedProgressPercent == 0, $"Expected ProgressPercent to be 0 during AlterCollationAsync, but was {capturedProgressPercent}");
                Assert(capturedIsIndeterminate == true, $"Expected IsIndeterminateProgress to be true during AlterCollationAsync, but was {capturedIsIndeterminate}");
                Assert(capturedStatusMessage != null && capturedStatusMessage.Contains("Altering database collation"), $"Expected status message during AlterCollationAsync to indicate collation alteration, got '{capturedStatusMessage}'");
                Assert(vm.ProgressPercent == 0, $"Expected ProgressPercent to reset to 0 after completion, got {vm.ProgressPercent}");
                Assert(vm.IsIndeterminateProgress == true, $"Expected IsIndeterminateProgress to reset to true after completion, got {vm.IsIndeterminateProgress}");
            });

            RunSyncTest("ErrorFormattingHelper_IsSingleUserLockState_Detection", () =>
            {
                Assert(!ErrorFormattingHelper.IsSingleUserLockState(null), "Null exception should not be detected as lock state.");
                Assert(!ErrorFormattingHelper.IsSingleUserLockState(new Exception("Generic network timeout")), "Unrelated message should not be detected as lock state.");

                Assert(ErrorFormattingHelper.IsSingleUserLockState(new Exception("Database locked in SINGLE_USER mode")), "SINGLE_USER keyword should be detected.");
                Assert(ErrorFormattingHelper.IsSingleUserLockState(new Exception("Connection reset failed")), "'reset failed' should be detected.");
                Assert(ErrorFormattingHelper.IsSingleUserLockState(new Exception("emergency MULTI_USER reset")), "'emergency MULTI_USER reset' should be detected.");

                var innerAggEx = new AggregateException("Aggregate failure", new InvalidOperationException("Failed command"), new Exception("Connection reset failed"));
                Assert(ErrorFormattingHelper.IsSingleUserLockState(innerAggEx), "AggregateException containing lock state error should be detected.");

                var nestedAggEx = new AggregateException(new Exception("Root"), new AggregateException(new Exception("Nested SINGLE_USER lock")));
                Assert(ErrorFormattingHelper.IsSingleUserLockState(nestedAggEx), "Nested AggregateException containing lock state error should be detected.");
            });

            RunSyncTest("ErrorFormattingHelper_FormatProcessError_IncludesLockWarning", () =>
            {
                var primaryEx = new Exception("Table schema alter failed");
                var restoreEx = new Exception("Connection reset failed during emergency MULTI_USER reset");

                var (status, toolTip, detailed) = ErrorFormattingHelper.FormatProcessError(primaryEx, "C:\\backup.bak", restoreEx);

                Assert(status.Contains("WARNING: Database remains locked in SINGLE_USER mode."), "Status text should contain SINGLE_USER lock warning.");
                Assert(toolTip.Contains("WARNING: Database remains locked in SINGLE_USER mode."), "ToolTip text should contain SINGLE_USER lock warning.");
                Assert(detailed.Contains("WARNING: Database remains locked in SINGLE_USER mode."), "Detailed text should contain SINGLE_USER lock warning.");
            });

            RunSyncTest("ErrorFormattingHelper_FormatProcessError_PreservesActiveBranchesWithoutRestoreAttempted", () =>
            {
                var method = typeof(ErrorFormattingHelper).GetMethod(nameof(ErrorFormattingHelper.FormatProcessError));
                Assert(method != null, "FormatProcessError method should exist.");
                var parameters = method!.GetParameters();
                Assert(parameters.Length == 3, $"FormatProcessError should have 3 parameters after removing restoreAttempted, got {parameters.Length}.");
                Assert(!parameters.Any(p => p.Name == "restoreAttempted"), "FormatProcessError must not declare dead restoreAttempted parameter.");

                // 1. Pre-backup failure (including cancellation before backup when TrySetMultiUserAsync fails)
                var cancelEx = new OperationCanceledException("The operation was canceled.");
                var resetEx = new Exception("Emergency MULTI_USER reset failed");
                var (preBackupStatus, preBackupToolTip, preBackupDetailed) = ErrorFormattingHelper.FormatProcessError(cancelEx, null, resetEx);
                Assert(preBackupStatus == "Process failed before backup: The operation was canceled.. WARNING: Database remains locked in SINGLE_USER mode.",
                    $"Unexpected pre-backup cancellation recovery status: '{preBackupStatus}'");
                Assert(preBackupToolTip == preBackupStatus, "Pre-backup tooltip should match status.");
                Assert(preBackupDetailed.Contains("Process failed before backup: The operation was canceled.") &&
                       preBackupDetailed.Contains("WARNING: Database remains locked in SINGLE_USER mode."),
                    $"Unexpected pre-backup detailed text: '{preBackupDetailed}'");

                // 2. Restore success when backupFile != null, restoreEx == null, and not locked
                var alterEx = new Exception("Alter collation syntax error");
                var (restoredStatus, restoredToolTip, restoredDetailed) = ErrorFormattingHelper.FormatProcessError(alterEx, "C:\\backup.bak");
                Assert(restoredStatus == "Process failed: Alter collation syntax error. Database restored to MULTI_USER mode successfully.",
                    $"Unexpected restore success status: '{restoredStatus}'");
                Assert(restoredToolTip == restoredStatus, "Restore success tooltip should match status.");
                Assert(restoredDetailed.Contains("Database was restored to MULTI_USER mode successfully from backup: C:\\backup.bak"),
                    $"Unexpected restore success detailed text: '{restoredDetailed}'");

                // 3. SINGLE_USER lock warning selected over restore message when backupFile != null and restoreEx == null
                var lockedPrimaryEx = new Exception("Failed while database remained in SINGLE_USER mode");
                var (lockedStatus, lockedToolTip, lockedDetailed) = ErrorFormattingHelper.FormatProcessError(lockedPrimaryEx, "C:\\backup.bak", restoreEx: null);
                Assert(lockedStatus == "Process failed: Failed while database remained in SINGLE_USER mode. WARNING: Database remains locked in SINGLE_USER mode.",
                    $"Expected SINGLE_USER lock warning status over restore message, got: '{lockedStatus}'");
                Assert(lockedToolTip == lockedStatus, "Locked tooltip should match status.");
                Assert(lockedDetailed.Contains("WARNING: Database remains locked in SINGLE_USER mode.") &&
                       !lockedDetailed.Contains("Database was restored to MULTI_USER mode successfully"),
                    $"Expected SINGLE_USER lock warning in detailed text without restore success message, got: '{lockedDetailed}'");
            });

            RunSyncTest("CancelCommand_ExposesICommand_AndCanExecuteEvaluatesTrueOnlyWhenIsBusyIsTrue", () =>
            {
                var vm = new MainViewModel();
                Assert(vm.CancelCommand != null, "MainViewModel.CancelCommand must not be null.");
                Assert(vm.CancelCommand is System.Windows.Input.ICommand, "MainViewModel.CancelCommand must implement ICommand.");

                Assert(!vm.IsBusy, "IsBusy should initially be false.");
                Assert(!vm.CancelCommand.CanExecute(null), "CancelCommand.CanExecute must be false when IsBusy is false.");

                vm.IsBusy = true;
                Assert(vm.CancelCommand.CanExecute(null), "CancelCommand.CanExecute must be true when IsBusy is true.");

                vm.IsBusy = false;
                Assert(!vm.CancelCommand.CanExecute(null), "CancelCommand.CanExecute must be false when IsBusy is reset to false.");
            });

            RunSyncTest("CancelCommand_WhenNotBusy_ExecutesSafelyWithoutThrowing", () =>
            {
                var vm = new MainViewModel();
                vm.Cancel();
                vm.CancelCommand.Execute(null);
                Assert(!vm.IsBusy, "IsBusy should remain false.");
            });

            await RunAsyncTest("CancelCommand_WhenClickedDuringConnectionAttempt_CancelsCancellationTokenSourceAndResetsState", async () =>
            {
                var connectionStarted = new TaskCompletionSource<bool>();
                var mockService = new MockDatabaseService
                {
                    OnTestConnection = async (token) =>
                    {
                        connectionStarted.SetResult(true);
                        var tcs = new TaskCompletionSource<bool>();
                        using var reg = token.Register(() => tcs.TrySetCanceled());
                        return await tcs.Task;
                    }
                };
                var vm = new MainViewModel(mockService);

                var connectTask = vm.ConnectAsync();
                await connectionStarted.Task;

                Assert(vm.IsBusy, "MainViewModel should be busy during connection attempt.");
                Assert(vm.CancelCommand.CanExecute(null), "CancelCommand CanExecute should be true when IsBusy is true.");

                vm.CancelCommand.Execute(null);

                await connectTask;

                Assert(!vm.IsBusy, "MainViewModel IsBusy should reset to false after cancellation.");
                Assert(!vm.IsConnected, "MainViewModel IsConnected should be false after cancellation.");
                Assert(vm.CanEditConnectionParameters, "CanEditConnectionParameters should be true after cancellation.");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Expected 'Operation cancelled by user.' status, got: '{vm.StatusMessage}'");
            });

            await RunAsyncTest("CancelCommand_WhenClickedDuringCollationChange_CancelsOperationAndRunsMultiUserRecoveryAndResetsState", async () =>
            {
                var alterStarted = new TaskCompletionSource<bool>();
                var mockService = new MockDatabaseService
                {
                    OnAlterCollation = async (token) =>
                    {
                        alterStarted.SetResult(true);
                        var tcs = new TaskCompletionSource<bool>();
                        using var reg = token.Register(() => tcs.TrySetCanceled());
                        await tcs.Task;
                    }
                };
                var vm = new MainViewModel(mockService);
                var testDb = new DatabaseInfo { Name = "CancelDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(testDb);
                vm.SelectedDatabase = testDb;
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = "/tmp/backups";

                var processTask = vm.ProcessCollationChangeAsync();
                await alterStarted.Task;

                Assert(vm.IsBusy, "MainViewModel should be busy during collation change.");
                Assert(vm.CancelCommand.CanExecute(null), "CancelCommand CanExecute should be true when IsBusy is true.");

                vm.CancelCommand.Execute(null);

                await processTask;

                Assert(!vm.IsBusy, "MainViewModel IsBusy should reset to false after cancellation.");
                Assert(mockService.TrySetMultiUserCount > 0, "TrySetMultiUserAsync must be called during cancellation recovery.");
                Assert(mockService.TrySetMultiUserCount == 1, $"Expected TrySetMultiUserCount to be 1 during alteration cancellation, got {mockService.TrySetMultiUserCount}.");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Expected 'Operation cancelled by user.' status, got: '{vm.StatusMessage}'");
                Assert(vm.ProgressPercent == 0, "ProgressPercent should reset to 0 after cancellation.");
            });

            RunSyncTest("AppXaml_ComboBox_VirtualizationSetters_Configured", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                string content = System.IO.File.ReadAllText(appXamlPath);

                Assert(content.Contains("<Style TargetType=\"ComboBox\">"), "App.xaml should define implicit ComboBox style");
                Assert(content.Contains("<Setter Property=\"VirtualizingPanel.IsVirtualizing\" Value=\"True\" />"), "App.xaml ComboBox style should enable VirtualizingPanel.IsVirtualizing");
                Assert(content.Contains("<Setter Property=\"VirtualizingPanel.VirtualizationMode\" Value=\"Recycling\" />"), "App.xaml ComboBox style should configure VirtualizingPanel.VirtualizationMode to Recycling");
                Assert(content.Contains("<Setter Property=\"ScrollViewer.CanContentScroll\" Value=\"True\" />"), "App.xaml ComboBox style should enable ScrollViewer.CanContentScroll");
                Assert(content.Contains("<VirtualizingStackPanel />"), "App.xaml ComboBox style should set ItemsPanel to a VirtualizingStackPanel template");
            });

            RunSyncTest("AppXaml_ComboBoxStyle_Virtualization_Configured", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                string content = System.IO.File.ReadAllText(appXamlPath);

                Assert(content.Contains("<Style TargetType=\"ComboBox\">"), "App.xaml should define implicit TargetType=\"ComboBox\" style");
                Assert(content.Contains("<Setter Property=\"VirtualizingPanel.IsVirtualizing\" Value=\"True\" />"), "App.xaml ComboBox style should set VirtualizingPanel.IsVirtualizing to True");
                Assert(content.Contains("<Setter Property=\"VirtualizingPanel.VirtualizationMode\" Value=\"Recycling\" />"), "App.xaml ComboBox style should set VirtualizingPanel.VirtualizationMode to Recycling");
                Assert(content.Contains("<Setter Property=\"ScrollViewer.CanContentScroll\" Value=\"True\" />"), "App.xaml ComboBox style should set ScrollViewer.CanContentScroll to True");
                Assert(content.Contains("<VirtualizingStackPanel />"), "App.xaml ComboBox style should set ItemsPanel to a VirtualizingStackPanel template");
            });

            RunSyncTest("MainWindowXaml_TargetCollationInput_VirtualizationProperties_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);

                Assert(content.Contains("x:Name=\"TargetCollationInput\""), "MainWindow.xaml should define TargetCollationInput ComboBox");
                Assert(content.Contains("VirtualizingPanel.IsVirtualizing=\"True\""), "TargetCollationInput must have VirtualizingPanel.IsVirtualizing='True'");
                Assert(content.Contains("VirtualizingPanel.VirtualizationMode=\"Recycling\""), "TargetCollationInput must have VirtualizingPanel.VirtualizationMode='Recycling'");
                Assert(content.Contains("ScrollViewer.CanContentScroll=\"True\""), "TargetCollationInput must have ScrollViewer.CanContentScroll='True'");
                Assert(content.Contains("<ComboBox.ItemsPanel>"), "TargetCollationInput must specify ComboBox.ItemsPanel");
                Assert(content.Contains("<ItemsPanelTemplate>"), "TargetCollationInput must include ItemsPanelTemplate");
                Assert(content.Contains("<VirtualizingStackPanel />"), "TargetCollationInput ItemsPanel must contain VirtualizingStackPanel");
            });

            RunSyncTest("MainWindowXaml_TargetCollationInput_Virtualization_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);

                Assert(content.Contains("x:Name=\"TargetCollationInput\""), "MainWindow.xaml should define TargetCollationInput ComboBox");
                Assert(content.Contains("VirtualizingPanel.IsVirtualizing=\"True\""), "TargetCollationInput should explicitly set VirtualizingPanel.IsVirtualizing=\"True\"");
                Assert(content.Contains("VirtualizingPanel.VirtualizationMode=\"Recycling\""), "TargetCollationInput should explicitly set VirtualizingPanel.VirtualizationMode=\"Recycling\"");
                Assert(content.Contains("ScrollViewer.CanContentScroll=\"True\""), "TargetCollationInput should explicitly set ScrollViewer.CanContentScroll=\"True\"");
            });

            RunSyncTest("MainWindowXaml_TargetCollationInput_AutomationPropertiesForwarding_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string xamlContent = System.IO.File.ReadAllText(mainWindowXamlPath);
                Assert(xamlContent.Contains("x:Name=\"TargetCollationInput\""), "MainWindow.xaml should define TargetCollationInput ComboBox");
                Assert(xamlContent.Contains("Loaded=\"TargetCollationInput_Loaded\""), "TargetCollationInput must declare Loaded=\"TargetCollationInput_Loaded\"");

                var doc = System.Xml.Linq.XDocument.Parse(xamlContent);
                var comboBox = doc.Descendants().FirstOrDefault(e =>
                    e.Attribute(System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == "TargetCollationInput" ||
                    e.Attribute("Name")?.Value == "TargetCollationInput");
                Assert(comboBox != null, "TargetCollationInput ComboBox element should exist in MainWindow.xaml");
                Assert(comboBox!.Attribute("Loaded")?.Value == "TargetCollationInput_Loaded", "TargetCollationInput must declare Loaded='TargetCollationInput_Loaded'");

                string mainWindowCsPath = ResolveCollationModifierFilePath("MainWindow.xaml.cs");

                string csContent = System.IO.File.ReadAllText(mainWindowCsPath);
                Assert(csContent.Contains("TargetCollationInput_Loaded"), "MainWindow.xaml.cs should implement TargetCollationInput_Loaded method");
                Assert(csContent.Contains("PART_EditableTextBox"), "TargetCollationInput_Loaded should locate PART_EditableTextBox");
                Assert(csContent.Contains("Template.FindName") || csContent.Contains("Template?.FindName"), "TargetCollationInput_Loaded should use Template.FindName");
                Assert(csContent.Contains("AutomationProperties.SetName"), "TargetCollationInput_Loaded should forward AutomationProperties.Name");
                Assert(csContent.Contains("AutomationProperties.SetLabeledBy"), "TargetCollationInput_Loaded should forward AutomationProperties.LabeledBy");
                Assert(csContent.Contains("AutomationProperties.SetHelpText"), "TargetCollationInput_Loaded should forward AutomationProperties.HelpText");
            });

            RunSyncTest("DatabaseService_IsValidCollationName_AcceptsValidCollations", () =>
            {
                var validCollations = new[]
                {
                    "SQL_Latin1_General_CP1_CI_AS",
                    "Latin1_General_CI_AS",
                    "Latin1_General_100_BIN2",
                    "Japanese_CI_AS",
                    "French_CI_AS",
                    "utf8_general_ci",
                    "Collation_123_ABC",
                    "ValidCollation",
                    "A",
                    "a_b_c_123"
                };

                foreach (var collation in validCollations)
                {
                    Assert(DatabaseService.IsValidCollationName(collation), $"Expected '{collation}' to be recognized as a valid collation name.");
                }
            });

            RunSyncTest("DatabaseService_IsValidCollationName_RejectsNullEmptyAndWhitespace", () =>
            {
                string?[] emptyOrWhitespace = new string?[]
                {
                    null,
                    "",
                    " ",
                    "   ",
                    "\t",
                    "\r\n",
                    "\n"
                };

                foreach (var input in emptyOrWhitespace)
                {
                    Assert(!DatabaseService.IsValidCollationName(input), $"Expected '{input ?? "<null>"}' to be rejected as an invalid collation name.");
                }
            });

            RunSyncTest("DatabaseService_IsValidCollationName_RejectsInvalidCharacters", () =>
            {
                var invalidCollations = new[]
                {
                    "Invalid;Collation",
                    "Collation with spaces",
                    "SQL-Latin1-General",
                    "Collation'OR'1'='1",
                    "Collation;DROP TABLE Students--",
                    "Collation/Path",
                    "Collation[0]",
                    "@Collation",
                    "Collation!",
                    "Collation#",
                    "Collation$",
                    "Collation%",
                    "Collation^",
                    "Collation&",
                    "Collation*",
                    "Collation("
                };

                foreach (var collation in invalidCollations)
                {
                    Assert(!DatabaseService.IsValidCollationName(collation), $"Expected '{collation}' containing invalid characters to be rejected.");
                }
            });

            await RunAsyncTest("DatabaseService_AlterCollationAsync_RejectsInvalidCollationFormat", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new DatabaseService(logger);

                bool threw = false;
                try
                {
                    await dbService.AlterCollationAsync("TestDB", "Invalid;Collation!DropTable");
                }
                catch (ArgumentException ex) when (ex.Message.Contains("Invalid collation name format"))
                {
                    threw = true;
                }
                Assert(threw, "AlterCollationAsync should throw ArgumentException for invalid collation format.");
            });

            RunSyncTest("AppXaml_HeadingLevelStyles_DeclaredAndConfigured", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                string content = System.IO.File.ReadAllText(appXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var styles = doc.Descendants().Where(e => e.Name.LocalName == "Style").ToList();

                // 1. HeadingLevel1 reusable style
                var heading1Style = styles.FirstOrDefault(s => s.Attribute(System.Xml.Linq.XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == "HeadingLevel1");
                Assert(heading1Style != null, "App.xaml should declare reusable HeadingLevel1 style");
                var heading1Setter = heading1Style!.Elements().FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "AutomationProperties.HeadingLevel");
                Assert(heading1Setter != null, "HeadingLevel1 style should set AutomationProperties.HeadingLevel");
                Assert(heading1Setter!.Attribute("Value")?.Value == "Level1", "HeadingLevel1 style should set AutomationProperties.HeadingLevel to Level1");

                // 2. HeadingLevel2 reusable style
                var heading2Style = styles.FirstOrDefault(s => s.Attribute(System.Xml.Linq.XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == "HeadingLevel2");
                Assert(heading2Style != null, "App.xaml should declare reusable HeadingLevel2 style");
                var heading2Setter = heading2Style!.Elements().FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "AutomationProperties.HeadingLevel");
                Assert(heading2Setter != null, "HeadingLevel2 style should set AutomationProperties.HeadingLevel");
                Assert(heading2Setter!.Attribute("Value")?.Value == "Level2", "HeadingLevel2 style should set AutomationProperties.HeadingLevel to Level2");

                // 3. CardHeader style
                var cardHeaderStyle = styles.FirstOrDefault(s => s.Attribute(System.Xml.Linq.XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == "CardHeader");
                Assert(cardHeaderStyle != null, "App.xaml should define CardHeader style");
                var cardHeaderSetter = cardHeaderStyle!.Elements().FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "AutomationProperties.HeadingLevel");
                Assert(cardHeaderSetter != null, "CardHeader style must assign AutomationProperties.HeadingLevel");
                Assert(cardHeaderSetter!.Attribute("Value")?.Value == "Level2", "CardHeader style must assign AutomationProperties.HeadingLevel with value Level2");

                // 4. HeadingLevel3 and CardSubheader styles
                var heading3Style = styles.FirstOrDefault(s => s.Attribute(System.Xml.Linq.XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == "HeadingLevel3");
                Assert(heading3Style != null, "App.xaml should declare reusable HeadingLevel3 style");
                var heading3Setter = heading3Style!.Elements().FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "AutomationProperties.HeadingLevel");
                Assert(heading3Setter != null && heading3Setter.Attribute("Value")?.Value == "Level3",
                    "HeadingLevel3 style should set AutomationProperties.HeadingLevel to Level3");

                var cardSubheaderStyle = styles.FirstOrDefault(s => s.Attribute(System.Xml.Linq.XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == "CardSubheader");
                Assert(cardSubheaderStyle != null, "App.xaml should define CardSubheader style");
                Assert(cardSubheaderStyle!.Attribute("TargetType")?.Value == "TextBlock", "CardSubheader style should target TextBlock");
                Assert(cardSubheaderStyle.Attribute("BasedOn")?.Value == "{StaticResource HeadingLevel3}", "CardSubheader style should inherit from HeadingLevel3");
                var cardSubheaderHeadingSetter = cardSubheaderStyle.Elements().FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "AutomationProperties.HeadingLevel");
                Assert(cardSubheaderHeadingSetter != null && cardSubheaderHeadingSetter.Attribute("Value")?.Value == "Level3",
                    "CardSubheader style must set AutomationProperties.HeadingLevel to Level3");
            });

            RunSyncTest("AppXaml_CardContainerGroupBoxAndReadOnlyChecklistListBox_Configured", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");
                string content = System.IO.File.ReadAllText(appXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
                var styles = doc.Descendants().Where(e => e.Name.LocalName == "Style").ToList();

                var groupBoxStyle = styles.FirstOrDefault(s => s.Attribute(xNs + "Key")?.Value == "CardContainerGroupBox");
                Assert(groupBoxStyle != null, "App.xaml must declare CardContainerGroupBox style.");
                Assert(groupBoxStyle!.Attribute("TargetType")?.Value == "GroupBox",
                    "CardContainerGroupBox must target GroupBox so WPF exposes GroupBoxAutomationPeer.");
                Assert(groupBoxStyle.Elements().Any(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Focusable" && e.Attribute("Value")?.Value == "False"),
                    "CardContainerGroupBox must set Focusable='False'.");
                Assert(groupBoxStyle.Elements().Any(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "IsTabStop" && e.Attribute("Value")?.Value == "False"),
                    "CardContainerGroupBox must set IsTabStop='False'.");
                var groupBoxTemplate = groupBoxStyle.Descendants().FirstOrDefault(e => e.Name.LocalName == "ControlTemplate" && e.Attribute("TargetType")?.Value == "GroupBox");
                Assert(groupBoxTemplate != null, "CardContainerGroupBox must define a flat ControlTemplate for GroupBox.");
                Assert(groupBoxTemplate!.Descendants().Any(e => e.Name.LocalName == "Border" && e.Attribute("CornerRadius")?.Value == "8"),
                    "CardContainerGroupBox template must preserve flat rounded card Border with CornerRadius='8'.");
                Assert(groupBoxTemplate.Descendants().Any(e => e.Name.LocalName == "ContentPresenter"),
                    "CardContainerGroupBox template must include ContentPresenter.");

                var listBoxStyle = styles.FirstOrDefault(s => s.Attribute(xNs + "Key")?.Value == "ReadOnlyChecklistListBox");
                Assert(listBoxStyle != null, "App.xaml must declare ReadOnlyChecklistListBox style.");
                Assert(listBoxStyle!.Attribute("TargetType")?.Value == "ListBox",
                    "ReadOnlyChecklistListBox must target ListBox so WPF exposes ListBoxAutomationPeer.");
                Assert(listBoxStyle.Elements().Any(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Focusable" && e.Attribute("Value")?.Value == "False"),
                    "ReadOnlyChecklistListBox must set Focusable='False'.");
                Assert(listBoxStyle.Elements().Any(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "IsTabStop" && e.Attribute("Value")?.Value == "False"),
                    "ReadOnlyChecklistListBox must set IsTabStop='False'.");
                Assert(listBoxStyle.Elements().Any(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "KeyboardNavigation.TabNavigation" && e.Attribute("Value")?.Value == "None"),
                    "ReadOnlyChecklistListBox must set KeyboardNavigation.TabNavigation='None'.");
                var listBoxTemplate = listBoxStyle.Descendants().FirstOrDefault(e => e.Name.LocalName == "ControlTemplate" && e.Attribute("TargetType")?.Value == "ListBox");
                Assert(listBoxTemplate != null && listBoxTemplate.Descendants().Any(e => e.Name.LocalName == "ItemsPresenter") &&
                       !listBoxTemplate.Descendants().Any(e => e.Name.LocalName == "ScrollViewer"),
                    "ReadOnlyChecklistListBox template must use a flat ItemsPresenter without nested ScrollViewer.");

                var itemStyle = listBoxStyle.Descendants().FirstOrDefault(e => e.Name.LocalName == "Style" && e.Attribute("TargetType")?.Value == "ListBoxItem");
                Assert(itemStyle != null, "ReadOnlyChecklistListBox must configure ListBoxItem ItemContainerStyle.");
                Assert(itemStyle!.Elements().Any(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Focusable" && e.Attribute("Value")?.Value == "False"),
                    "ReadOnlyChecklistListBox item container style must set Focusable='False'.");
                Assert(itemStyle.Elements().Any(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "IsTabStop" && e.Attribute("Value")?.Value == "False"),
                    "ReadOnlyChecklistListBox item container style must set IsTabStop='False'.");
                Assert(itemStyle.Elements().Any(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "AutomationProperties.Name"),
                    "ReadOnlyChecklistListBox item container style must bind clean AutomationProperties.Name.");
            });

            RunSyncTest("MainWindowXaml_PreflightReadinessCard_GroupBoxGridSequenceSubheadersAndLists_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";

                var card = doc.Descendants().FirstOrDefault(e => e.Attribute(xNs + "Name")?.Value == "PreflightReadinessCard");
                Assert(card != null && card.Name.LocalName == "GroupBox",
                    "PreflightReadinessCard must be a GroupBox exposing GroupBoxAutomationPeer rather than a peerless Border.");
                Assert(card!.Attribute("Style")?.Value == "{StaticResource CardContainerGroupBox}",
                    "PreflightReadinessCard must apply CardContainerGroupBox style.");
                Assert(card.Attribute("AutomationProperties.LabeledBy")?.Value == "{Binding ElementName=PreflightCardTitle}",
                    "PreflightReadinessCard must set AutomationProperties.LabeledBy to PreflightCardTitle per ARIA13.");
                Assert(card.Attribute("AutomationProperties.HeadingLevel") == null,
                    "PreflightReadinessCard GroupBox container must not duplicate HeadingLevel on the group wrapper.");

                var cardStack = card.Elements().FirstOrDefault(e => e.Name.LocalName == "StackPanel");
                Assert(cardStack != null, "PreflightReadinessCard must contain a StackPanel layout root.");
                Assert(!cardStack!.Elements().Any(e => e.Name.LocalName == "DockPanel"),
                    "PreflightReadinessCard header must not use a right-docked DockPanel.");

                var headerGrid = cardStack.Elements().FirstOrDefault(e => e.Name.LocalName == "Grid");
                Assert(headerGrid != null, "PreflightReadinessCard header must use a two-column Grid.");
                var colDefs = headerGrid!.Descendants().Where(e => e.Name.LocalName == "ColumnDefinition").ToList();
                Assert(colDefs.Count == 2 && colDefs[0].Attribute("Width")?.Value == "*" && colDefs[1].Attribute("Width")?.Value == "Auto",
                    "PreflightReadinessCard header Grid must define '*' and 'Auto' columns.");

                var headerElements = headerGrid.Elements().Where(e => e.Name.LocalName != "Grid.ColumnDefinitions").ToList();
                Assert(headerElements.Count == 2, $"Expected 2 header child elements in Grid, found {headerElements.Count}.");
                Assert(headerElements[0].Attribute(xNs + "Name")?.Value == "PreflightCardTitle" &&
                       headerElements[0].Attribute("Grid.Column")?.Value == "0" &&
                       headerElements[0].Attribute("AutomationProperties.HeadingLevel")?.Value == "Level2",
                    "PreflightCardTitle must precede PreflightStatusPill in Grid.Column='0' with HeadingLevel='Level2' per WCAG 1.3.2 / G57.");
                Assert(headerElements[1].Attribute(xNs + "Name")?.Value == "PreflightStatusPill" &&
                       headerElements[1].Attribute("Grid.Column")?.Value == "1",
                    "PreflightStatusPill must follow PreflightCardTitle in Grid.Column='1'.");

                var blockerHeaderNames = new[]
                {
                    "ActiveSessionsHeader",
                    "SchemaDependenciesHeader",
                    "MissingPermissionsHeader",
                    "ValidationErrorsHeader"
                };
                foreach (var headerName in blockerHeaderNames)
                {
                    var headerTb = card.Descendants().FirstOrDefault(e => e.Name.LocalName == "TextBlock" && e.Attribute(xNs + "Name")?.Value == headerName);
                    Assert(headerTb != null, $"PreflightReadinessCard must declare TextBlock '{headerName}'.");
                    Assert(headerTb!.Attribute("Style")?.Value == "{StaticResource CardSubheader}",
                        $"Blocker header '{headerName}' must apply CardSubheader style.");
                    Assert(headerTb.Attribute("AutomationProperties.HeadingLevel")?.Value == "Level3",
                        $"Blocker header '{headerName}' must expose AutomationProperties.HeadingLevel='Level3'.");
                }

                Assert(!card.Descendants().Any(e => e.Name.LocalName == "ItemsControl"),
                    "PreflightReadinessCard must convert all ItemsControl lists to ReadOnlyChecklistListBox ListBox controls.");

                var expectedLists = new (string ListName, string ExpectedItemAutoName)[]
                {
                    ("PassedChecksList", "{Binding Path=.}"),
                    ("ActiveSessionsList", "{Binding DisplaySummary}"),
                    ("SchemaDependenciesList", "{Binding DisplaySummary}"),
                    ("MissingPermissionsList", "{Binding Path=.}"),
                    ("ValidationErrorsList", "{Binding Path=.}")
                };
                foreach (var (listName, expectedItemAutoName) in expectedLists)
                {
                    var listBox = card.Descendants().FirstOrDefault(e => e.Name.LocalName == "ListBox" && e.Attribute(xNs + "Name")?.Value == listName);
                    Assert(listBox != null, $"PreflightReadinessCard must declare ListBox '{listName}'.");
                    Assert(listBox!.Attribute("Style")?.Value == "{StaticResource ReadOnlyChecklistListBox}",
                        $"ListBox '{listName}' must use ReadOnlyChecklistListBox style.");
                    Assert(listBox.Attribute("Focusable")?.Value == "False" && listBox.Attribute("IsTabStop")?.Value == "False",
                        $"ListBox '{listName}' must set Focusable='False' and IsTabStop='False'.");

                    var itemTb = listBox.Descendants().FirstOrDefault(e => e.Name.LocalName == "TextBlock");
                    Assert(itemTb != null, $"ListBox '{listName}' DataTemplate must contain a TextBlock.");
                    string? itemAutoName = itemTb!.Attribute("AutomationProperties.Name")?.Value;
                    Assert(itemAutoName == expectedItemAutoName && itemAutoName?.Contains("•") == false,
                        $"ListBox '{listName}' item TextBlock must bind clean bullet-free AutomationProperties.Name='{expectedItemAutoName}', got '{itemAutoName}'.");
                }
            });

            await RunAsyncTest("MainWindowCodeBehind_CurrentPreflightReport_DispatchesPoliteLiveRegionChangedWithGuards", async () =>
            {
                string mainWindowCsPath = ResolveCollationModifierFilePath("MainWindow.xaml.cs");
                string csCode = System.IO.File.ReadAllText(mainWindowCsPath);

                Assert(csCode.Contains("using System.Windows.Automation.Peers;", StringComparison.Ordinal),
                    "MainWindow.xaml.cs must import System.Windows.Automation.Peers.");
                Assert(csCode.Contains("using System.Windows.Threading;", StringComparison.Ordinal),
                    "MainWindow.xaml.cs must import System.Windows.Threading.");
                Assert(csCode.Contains("nameof(MainViewModel.CurrentPreflightReport)", StringComparison.Ordinal),
                    "ViewModel_PropertyChanged must observe nameof(MainViewModel.CurrentPreflightReport).");
                Assert(csCode.Contains("viewModel.CurrentPreflightReport != null", StringComparison.Ordinal),
                    "MainWindow.xaml.cs must skip LiveRegionChanged when CurrentPreflightReport is reset to null and guard inside Dispatcher callback.");
                Assert(csCode.Contains("Dispatcher.BeginInvoke(DispatcherPriority.Background", StringComparison.Ordinal),
                    "MainWindow.xaml.cs must queue LiveRegionChanged announcements at DispatcherPriority.Background.");
                Assert(csCode.Contains(".IsVisible", StringComparison.Ordinal),
                    "Dispatcher callback must verify IsVisible before raising LiveRegionChanged.");
                Assert(csCode.Contains("UIElementAutomationPeer.FromElement", StringComparison.Ordinal) &&
                       csCode.Contains("UIElementAutomationPeer.CreatePeerForElement", StringComparison.Ordinal) &&
                       csCode.Contains("RaiseAutomationEvent(AutomationEvents.LiveRegionChanged)", StringComparison.Ordinal),
                    "MainWindow.xaml.cs must resolve or create UIElementAutomationPeer and raise AutomationEvents.LiveRegionChanged.");

                int badgeRaiseIdx = csCode.IndexOf("RaiseLiveRegionChanged(PreflightStatusBadge);", StringComparison.Ordinal);
                int summaryRaiseIdx = csCode.IndexOf("RaiseLiveRegionChanged(PreflightSummaryText);", StringComparison.Ordinal);
                Assert(badgeRaiseIdx >= 0 && summaryRaiseIdx > badgeRaiseIdx,
                    "MainWindow.xaml.cs must announce PreflightStatusBadge before PreflightSummaryText.");

                // Verify MainViewModel PropertyChanged notifications distinguish non-null report arrival vs null reset
                var db = new DatabaseInfo { Name = "LiveAnnounceDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db },
                    PreflightReportToReturn = new PreflightReport
                    {
                        DatabaseName = "LiveAnnounceDB",
                        MissingPermissions = new List<string> { "ALTER permission missing." }
                    }
                };
                using var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                var observedReportTransitions = new List<bool>();
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.CurrentPreflightReport))
                    {
                        observedReportTransitions.Add(vm.CurrentPreflightReport != null);
                    }
                };

                await vm.RunPreflightCheckAsync();
                Assert(observedReportTransitions.Count == 1 && observedReportTransitions[0],
                    "RunPreflightCheckAsync from clean state must notify CurrentPreflightReport once with non-null report.");
                Assert(vm.CurrentPreflightReport!.StatusBadgeText == "BLOCKED" &&
                       vm.CurrentPreflightReport.SummaryMessage.Contains("LiveAnnounceDB", StringComparison.Ordinal),
                    "Arriving CurrentPreflightReport must expose StatusBadgeText and SummaryMessage for live announcements.");

                vm.TargetCollation = "Latin1_General_100_BIN2";
                Assert(observedReportTransitions.Count == 2 && !observedReportTransitions[1] && vm.CurrentPreflightReport == null,
                    "Changing TargetCollation must reset CurrentPreflightReport to null (which MainWindow.xaml.cs skips announcing).");
            });

            RunSyncTest("MainWindowXaml_HeadingLevels_ConfiguredCorrectly", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var labels = doc.Descendants().Where(e => e.Name.LocalName == "Label").ToList();
                var textBlocks = doc.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToList();

                // 1. Primary section header: Database Operations -> Level 1
                var dbOpsHeader = labels.FirstOrDefault(l => l.Attribute("Content")?.Value == "Database Operations");
                Assert(dbOpsHeader != null, "MainWindow.xaml should contain 'Database Operations' Label");
                Assert(dbOpsHeader!.Attribute("AutomationProperties.HeadingLevel")?.Value == "Level1",
                    "Database Operations section header must expose AutomationProperties.HeadingLevel='Level1'");

                // 2. Secondary section headers: Authentication & Target Configuration -> Level 2
                var authHeader = labels.FirstOrDefault(l => l.Attribute("Content")?.Value == "Authentication");
                Assert(authHeader != null, "MainWindow.xaml should contain 'Authentication' Label");
                Assert(authHeader!.Attribute("AutomationProperties.HeadingLevel")?.Value == "Level2" ||
                       authHeader!.Attribute("Style")?.Value.Contains("CardHeader") == true,
                    "Authentication section header must expose AutomationProperties.HeadingLevel Level2 directly or via CardHeader style");

                var targetConfigHeader = labels.FirstOrDefault(l => l.Attribute("Content")?.Value == "Target Configuration");
                Assert(targetConfigHeader != null, "MainWindow.xaml should contain 'Target Configuration' Label");
                Assert(targetConfigHeader!.Attribute("AutomationProperties.HeadingLevel")?.Value == "Level2" ||
                       targetConfigHeader!.Attribute("Style")?.Value.Contains("CardHeader") == true,
                    "Target Configuration section header must expose AutomationProperties.HeadingLevel Level2 directly or via CardHeader style");

                // 3. Input field labels must NOT have heading levels attached
                var xNameAttr = System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");
                var inputLabelNames = new[] { "ServerNameLabel", "AuthTypeLabel", "UsernameLabel", "PasswordLabel", "SelectDatabaseLabel", "TargetCollationLabel", "BackupDirectoryLabel" };
                foreach (var labelName in inputLabelNames)
                {
                    var inputLabelElement = labels.FirstOrDefault(l => l.Attribute(xNameAttr)?.Value == labelName)
                        ?? textBlocks.FirstOrDefault(tb => tb.Attribute(xNameAttr)?.Value == labelName);
                    Assert(inputLabelElement != null, $"MainWindow.xaml should declare input field label '{labelName}'.");
                    Assert(inputLabelElement!.Attribute("AutomationProperties.HeadingLevel") == null,
                        $"Input field label '{labelName}' must NOT have AutomationProperties.HeadingLevel specified.");
                }
            });

            RunSyncTest("ErrorDetailsWindowXaml_DialogHeader_ExposesHeadingLevel1", () =>
            {
                string errorDetailsXamlPath = ResolveCollationModifierFilePath("ErrorDetailsWindow.xaml");

                string content = System.IO.File.ReadAllText(errorDetailsXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var textBlocks = doc.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToList();

                var headerTb = textBlocks.FirstOrDefault(tb => tb.Attribute("Text")?.Value.Contains("An error occurred during operation") == true);
                Assert(headerTb != null, "ErrorDetailsWindow.xaml must contain operation error header TextBlock");
                Assert(headerTb!.Attribute("AutomationProperties.HeadingLevel")?.Value == "Level1",
                    "ErrorDetailsWindow.xaml header TextBlock must expose AutomationProperties.HeadingLevel='Level1'");
            });

            RunSyncTest("AppXaml_SuccessForegroundBrush_HighContrastConfiguration", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                string content = System.IO.File.ReadAllText(appXamlPath);
                Assert(content.Contains("x:Key=\"SuccessForegroundBrush\" Color=\"#15803D\""),
                    "App.xaml should define SuccessForegroundBrush with #15803D");

                // Verify relative luminance and contrast ratio calculation under WCAG 2.2 1.4.3
                // Success color: #15803D (R=21, G=128, B=61)
                double sR = 21.0 / 255.0;
                double sG = 128.0 / 255.0;
                double sB = 61.0 / 255.0;
                double rLin = sR <= 0.04045 ? sR / 12.92 : Math.Pow((sR + 0.055) / 1.055, 2.4);
                double gLin = sG <= 0.04045 ? sG / 12.92 : Math.Pow((sG + 0.055) / 1.055, 2.4);
                double bLin = sB <= 0.04045 ? sB / 12.92 : Math.Pow((sB + 0.055) / 1.055, 2.4);
                double textLum = 0.2126 * rLin + 0.7152 * gLin + 0.0722 * bLin;

                // Window background: #F8FAFC (R=248, G=250, B=252)
                double bgR = 248.0 / 255.0;
                double bgG = 250.0 / 255.0;
                double bgB = 252.0 / 255.0;
                double bgRLin = bgR <= 0.04045 ? bgR / 12.92 : Math.Pow((bgR + 0.055) / 1.055, 2.4);
                double bgGLin = bgG <= 0.04045 ? bgG / 12.92 : Math.Pow((bgG + 0.055) / 1.055, 2.4);
                double bgBLin = bgB <= 0.04045 ? bgB / 12.92 : Math.Pow((bgB + 0.055) / 1.055, 2.4);
                double bgLum = 0.2126 * bgRLin + 0.7152 * bgGLin + 0.0722 * bgBLin;

                double contrastAgainstWindowBg = (bgLum + 0.05) / (textLum + 0.05);
                Assert(contrastAgainstWindowBg >= 4.5,
                    $"Contrast ratio {contrastAgainstWindowBg:F2}:1 against #F8FAFC window background must exceed 4.5:1 under WCAG 2.2 1.4.3");

                double contrastAgainstWhite = (1.0 + 0.05) / (textLum + 0.05);
                Assert(contrastAgainstWhite >= 4.5,
                    $"Contrast ratio {contrastAgainstWhite:F2}:1 against white background must exceed 4.5:1 under WCAG 2.2 1.4.3");
            });

            RunSyncTest("DisconnectedOverlay_SharedBrushes_NoContainerOpacity_AndHighContrast", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");

                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string appContent = System.IO.File.ReadAllText(appXamlPath);
                var appDoc = System.Xml.Linq.XDocument.Parse(appContent);
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";

                var brushes = appDoc.Descendants().Where(e => e.Name.LocalName == "SolidColorBrush").ToList();
                var overlayBgBrush = brushes.FirstOrDefault(b => b.Attribute(xNs + "Key")?.Value == "OverlayBackgroundBrush");
                var overlayFgBrush = brushes.FirstOrDefault(b => b.Attribute(xNs + "Key")?.Value == "OverlayForegroundBrush");

                Assert(overlayBgBrush != null && string.Equals(overlayBgBrush.Attribute("Color")?.Value, "#E6F8FAFC", StringComparison.OrdinalIgnoreCase),
                    "App.xaml should define OverlayBackgroundBrush with Color=\"#E6F8FAFC\"");
                Assert(overlayFgBrush != null && string.Equals(overlayFgBrush.Attribute("Color")?.Value, "#334155", StringComparison.OrdinalIgnoreCase),
                    "App.xaml should define OverlayForegroundBrush with Color=\"#334155\"");

                string mainWindowContent = System.IO.File.ReadAllText(mainWindowXamlPath);
                var mainDoc = System.Xml.Linq.XDocument.Parse(mainWindowContent);

                var overlayTextBlock = mainDoc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "TextBlock" && e.Attribute(xNs + "Name")?.Value == "lblDisconnectedOverlay");
                Assert(overlayTextBlock != null, "MainWindow.xaml must contain lblDisconnectedOverlay TextBlock");
                Assert(overlayTextBlock!.Attribute("Foreground")?.Value == "{StaticResource OverlayForegroundBrush}",
                    "lblDisconnectedOverlay must bind Foreground to {StaticResource OverlayForegroundBrush}");
                Assert(overlayTextBlock.Attribute("Opacity") == null,
                    "lblDisconnectedOverlay must not set local Opacity");

                var overlayBorder = overlayTextBlock.Parent;
                Assert(overlayBorder != null && overlayBorder.Name.LocalName == "Border",
                    "lblDisconnectedOverlay must be wrapped in the disconnected overlay Border");
                Assert(overlayBorder!.Attribute("Background")?.Value == "{StaticResource OverlayBackgroundBrush}",
                    "Disconnected overlay Border must bind Background to {StaticResource OverlayBackgroundBrush}");
                Assert(overlayBorder.Attribute("Opacity") == null,
                    "Disconnected overlay Border must not set Opacity so child text renders at full opacity");
                Assert(overlayBorder.Attribute("Panel.ZIndex")?.Value == "5",
                    "Disconnected overlay Border must preserve Panel.ZIndex=\"5\"");

                // Verify WCAG 2.2 SC 1.4.3 / G18 alpha-composited contrast ratios (> 4.5:1)
                static double ToLinear(double channelByte)
                {
                    double s = channelByte / 255.0;
                    return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
                }

                static double RelativeLuminance(double r, double g, double b) =>
                    0.2126 * ToLinear(r) + 0.7152 * ToLinear(g) + 0.0722 * ToLinear(b);

                static double ContrastRatio(double lum1, double lum2)
                {
                    double lighter = Math.Max(lum1, lum2);
                    double darker = Math.Min(lum1, lum2);
                    return (lighter + 0.05) / (darker + 0.05);
                }

                // OverlayForegroundBrush #334155 (opaque: R=51, G=65, B=85)
                double fgLum = RelativeLuminance(0x33, 0x41, 0x55);

                // OverlayBackgroundBrush #E6F8FAFC (A=230/255, R=248, G=250, B=252)
                double alpha = 0xE6 / 255.0;
                (string Name, double R, double G, double B)[] underlyingSurfaces = new[]
                {
                    ("DashboardPanel #F8FAFC", (double)0xF8, (double)0xFA, (double)0xFC),
                    ("MetadataCard #FFFFFF", (double)0xFF, (double)0xFF, (double)0xFF),
                    ("UnderlyingLabel #334155", (double)0x33, (double)0x41, (double)0x55)
                };

                foreach (var surface in underlyingSurfaces)
                {
                    double compR = Math.Round(alpha * 0xF8 + (1.0 - alpha) * surface.R);
                    double compG = Math.Round(alpha * 0xFA + (1.0 - alpha) * surface.G);
                    double compB = Math.Round(alpha * 0xFC + (1.0 - alpha) * surface.B);
                    double bgLum = RelativeLuminance(compR, compG, compB);
                    double ratio = ContrastRatio(bgLum, fgLum);

                    Assert(ratio >= 4.5,
                        $"Composited contrast ratio {ratio:F2}:1 over {surface.Name} must exceed 4.5:1 under WCAG 2.2 SC 1.4.3");
                    Assert(ratio >= 8.4,
                        $"Composited contrast ratio {ratio:F2}:1 over {surface.Name} should reach expected >= 8.41:1 contrast");
                }
            });

            RunSyncTest("ErrorDetailsWindowXaml_TxtErrorDetails_NoLocalBorderBrushOverride", () =>
            {
                string errorDetailsXamlPath = ResolveCollationModifierFilePath("ErrorDetailsWindow.xaml");

                string content = System.IO.File.ReadAllText(errorDetailsXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var textBoxes = doc.Descendants().Where(e => e.Name.LocalName == "TextBox").ToList();

                var errorDetailsTb = textBoxes.FirstOrDefault(tb =>
                    tb.Attribute(System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == "txtErrorDetails" ||
                    tb.Attribute("Name")?.Value == "txtErrorDetails");
                Assert(errorDetailsTb != null, "ErrorDetailsWindow.xaml must contain txtErrorDetails TextBox");
                Assert(errorDetailsTb!.Attribute("BorderBrush") == null,
                    "txtErrorDetails must not contain a local BorderBrush override so it inherits InputRestingBorderBrush from App.xaml");
                Assert(!content.Contains("BorderBrush=\"#CBD5E1\""),
                    "ErrorDetailsWindow.xaml must not contain low-contrast #CBD5E1 border brush");

                // Verify relative luminance and contrast ratio calculation for #64748B vs #F8FAFC
                double sR = 100.0 / 255.0;
                double sG = 116.0 / 255.0;
                double sB = 139.0 / 255.0;
                double rLin = sR <= 0.04045 ? sR / 12.92 : Math.Pow((sR + 0.055) / 1.055, 2.4);
                double gLin = sG <= 0.04045 ? sG / 12.92 : Math.Pow((sG + 0.055) / 1.055, 2.4);
                double bLin = sB <= 0.04045 ? sB / 12.92 : Math.Pow((sB + 0.055) / 1.055, 2.4);
                double lum = 0.2126 * rLin + 0.7152 * gLin + 0.0722 * bLin;

                double bgR = 248.0 / 255.0;
                double bgG = 250.0 / 255.0;
                double bgB = 252.0 / 255.0;
                double bgRLin = bgR <= 0.04045 ? bgR / 12.92 : Math.Pow((bgR + 0.055) / 1.055, 2.4);
                double bgGLin = bgG <= 0.04045 ? bgG / 12.92 : Math.Pow((bgG + 0.055) / 1.055, 2.4);
                double bgBLin = bgB <= 0.04045 ? bgB / 12.92 : Math.Pow((bgB + 0.055) / 1.055, 2.4);
                double bgLum = 0.2126 * bgRLin + 0.7152 * bgGLin + 0.0722 * bgBLin;

                double contrast = (bgLum + 0.05) / (lum + 0.05);
                Assert(contrast >= 3.0, $"Contrast ratio {contrast:F2} against background must exceed 3:1 under WCAG 2.2 1.4.11");
            });

            RunSyncTest("ErrorDetailsWindowXaml_CopiedStatusLabel_UsesSuccessForegroundBrush", () =>
            {
                string errorDetailsXamlPath = ResolveCollationModifierFilePath("ErrorDetailsWindow.xaml");

                string content = System.IO.File.ReadAllText(errorDetailsXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var textBlocks = doc.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToList();

                var copiedLabel = textBlocks.FirstOrDefault(tb => tb.Attribute(System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == "lblCopiedStatus");
                Assert(copiedLabel != null, "ErrorDetailsWindow.xaml must contain 'lblCopiedStatus' TextBlock");
                var fg = copiedLabel!.Attribute("Foreground")?.Value;
                Assert(fg == "{StaticResource StatusSuccessBrush}" || fg == "{StaticResource SuccessForegroundBrush}",
                    "lblCopiedStatus TextBlock must bind Foreground to an accessible success brush");
                Assert(!content.Contains("#16A34A"),
                    "ErrorDetailsWindow.xaml must not contain low-contrast hardcoded #16A34A foreground color");
            });

            RunSyncTest("MainWindowXaml_StatusBarBorder_PlacedAfterMainContentGridInVisualTree", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);

                int mainContentIndex = content.IndexOf("<!-- Main Content Area -->");
                int statusBarIndex = content.IndexOf("<!-- Status Bar at the bottom -->");

                Assert(mainContentIndex >= 0, "MainWindow.xaml should contain '<!-- Main Content Area -->'");
                Assert(statusBarIndex >= 0, "MainWindow.xaml should contain '<!-- Status Bar at the bottom -->'");
                Assert(mainContentIndex < statusBarIndex, "Main Content Area must precede Status Bar in visual tree declaration order for WCAG 2.2 SC 2.4.3 Focus Order compliance");

                int serverNameInputIndex = content.IndexOf("x:Name=\"ServerNameInput\"");
                int btnOpenLogIndex = content.IndexOf("x:Name=\"btnOpenLog\"");
                int btnErrorDetailsIndex = content.IndexOf("x:Name=\"btnErrorDetails\"");

                Assert(serverNameInputIndex >= 0, "MainWindow.xaml should contain ServerNameInput");
                Assert(btnOpenLogIndex >= 0, "MainWindow.xaml should contain btnOpenLog");
                Assert(btnErrorDetailsIndex >= 0, "MainWindow.xaml should contain btnErrorDetails");
                Assert(serverNameInputIndex < btnOpenLogIndex, "ServerNameInput must precede btnOpenLog in visual tree for logical tab order");
                Assert(serverNameInputIndex < btnErrorDetailsIndex, "ServerNameInput must precede btnErrorDetails in visual tree for logical tab order");

                // Verify three-row root Grid (Window Header, Main Content, Status Bar) and fluid status bar MinHeight="32" and z-index attributes
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var rootGrid = doc.Root!.Elements().FirstOrDefault(e => e.Name.LocalName == "Grid");
                Assert(rootGrid != null, "MainWindow.xaml must contain root Grid");
                var rootRows = rootGrid!.Elements().FirstOrDefault(e => e.Name.LocalName == "Grid.RowDefinitions")
                    ?.Elements().Where(e => e.Name.LocalName == "RowDefinition").ToList();
                Assert(rootRows != null && rootRows.Count == 3, "Root Grid must define 3 RowDefinitions for window header, main content, and status bar");
                Assert(rootRows![0].Attribute("Height")?.Value == "Auto", "Root Grid row 0 (Window Header) must use Height=\"Auto\"");
                Assert(rootRows[1].Attribute("Height")?.Value == "*", "Root Grid row 1 (Main Content) must use Height=\"*\"");
                Assert(rootRows[2].Attribute("Height")?.Value == "Auto", "Root Grid row 2 (Status Bar) must use Height=\"Auto\"");

                int statusBarBorderStart = content.IndexOf("<Border Background=\"#E2E8F0\"", statusBarIndex);
                Assert(statusBarBorderStart >= 0, "Status bar Border element should exist after the status bar comment");
                int statusBarBorderEnd = content.IndexOf(">", statusBarBorderStart);
                string statusBarBorderTag = content.Substring(statusBarBorderStart, statusBarBorderEnd - statusBarBorderStart + 1);

                Assert(statusBarBorderTag.Contains("Grid.Row=\"2\""), "Status bar Border should be placed in Grid.Row=\"2\"");
                Assert(statusBarBorderTag.Contains("MinHeight=\"32\""), "Status bar Border should set MinHeight=\"32\"");
                Assert(!statusBarBorderTag.Contains("Height=\"30\""), "Status bar Border must not use fixed Height=\"30\"");
                Assert(statusBarBorderTag.Contains("Grid.ZIndex=\"10\""), "Status bar Border should preserve Grid.ZIndex=\"10\"");
            });

            RunSyncTest("MainWindowXaml_OverlayAndOperationsPanel_LiveSetting_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);

                Assert(content.Contains("x:Name=\"lblDisconnectedOverlay\""), "MainWindow.xaml should define lblDisconnectedOverlay TextBlock");
                Assert(content.Contains("AutomationProperties.Name=\"Please connect to a server to continue.\""), "lblDisconnectedOverlay should configure AutomationProperties.Name");
                Assert(content.Contains("AutomationProperties.LiveSetting=\"Polite\""), "MainWindow.xaml should configure AutomationProperties.LiveSetting=\"Polite\"");
                Assert(content.Contains("AutomationProperties.Name=\"Database Operations\""), "Operations container should configure AutomationProperties.Name=\"Database Operations\"");

                // Verify <Window.Resources> precedes <Grid> so StaticResource resolves BooleanToVisibilityConverter on net48
                int windowResourcesIndex = content.IndexOf("<Window.Resources>");
                int rootGridIndex = content.IndexOf("<Grid>");
                Assert(windowResourcesIndex >= 0, "MainWindow.xaml must declare <Window.Resources>");
                Assert(rootGridIndex >= 0, "MainWindow.xaml must declare root <Grid>");
                Assert(windowResourcesIndex < rootGridIndex, "<Window.Resources> must precede <Grid> in MainWindow.xaml");

                var doc = System.Xml.Linq.XDocument.Parse(content);
                var rootElements = doc.Root!.Elements().ToList();
                var windowResourcesElements = rootElements.Where(e => e.Name.LocalName == "Window.Resources").ToList();
                Assert(windowResourcesElements.Count == 1, "MainWindow.xaml should declare exactly one <Window.Resources> block");
                var rootGridElement = rootElements.FirstOrDefault(e => e.Name.LocalName == "Grid");
                Assert(rootGridElement != null, "MainWindow.xaml root must contain <Grid>");
                Assert(rootElements.IndexOf(windowResourcesElements[0]) < rootElements.IndexOf(rootGridElement!),
                    "<Window.Resources> element must precede <Grid> element in Window children");
                Assert(windowResourcesElements[0].Elements().Any(e =>
                    e.Name.LocalName == "BooleanToVisibilityConverter" &&
                    e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == "BooleanToVisibilityConverter")),
                    "<Window.Resources> must define BooleanToVisibilityConverter with x:Key='BooleanToVisibilityConverter'");

                // Verify OperationsScrollViewer and Database Operations StackPanel bind Visibility to IsConnected via BooleanToVisibilityConverter while preserving IsEnabled
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
                var operationsScrollViewer = doc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "ScrollViewer" &&
                    e.Attribute(xNs + "Name")?.Value == "OperationsScrollViewer");
                Assert(operationsScrollViewer != null, "MainWindow.xaml must contain OperationsScrollViewer");
                string? scrollViewerVisibility = operationsScrollViewer!.Attribute("Visibility")?.Value;
                Assert(scrollViewerVisibility == "{Binding IsConnected, Converter={StaticResource BooleanToVisibilityConverter}}",
                    $"OperationsScrollViewer must bind Visibility to IsConnected via BooleanToVisibilityConverter, got '{scrollViewerVisibility}'");

                var operationsPanel = doc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "StackPanel" &&
                    e.Attribute("AutomationProperties.Name")?.Value == "Database Operations");
                Assert(operationsPanel != null, "MainWindow.xaml must contain Database Operations StackPanel");
                Assert(operationsPanel!.Attribute("IsEnabled")?.Value == "{Binding IsConnected}",
                    "Database Operations StackPanel must preserve IsEnabled=\"{Binding IsConnected}\"");
                string? opsVisibility = operationsPanel.Attribute("Visibility")?.Value;
                Assert(opsVisibility == "{Binding IsConnected, Converter={StaticResource BooleanToVisibilityConverter}}",
                    $"Database Operations StackPanel must bind Visibility to IsConnected via BooleanToVisibilityConverter, got '{opsVisibility}'");

                // Verify TargetCollationInput_Loaded calls ApplyTemplate before checking Template and calling Template.FindName
                string mainWindowCsPath = ResolveCollationModifierFilePath("MainWindow.xaml.cs");

                string csContent = System.IO.File.ReadAllText(mainWindowCsPath);
                int loadedMethodIndex = csContent.IndexOf("TargetCollationInput_Loaded");
                Assert(loadedMethodIndex >= 0, "MainWindow.xaml.cs must define TargetCollationInput_Loaded");
                string loadedMethodBody = csContent.Substring(loadedMethodIndex);
                int applyTemplateIndex = loadedMethodBody.IndexOf("TargetCollationInput?.ApplyTemplate()");
                if (applyTemplateIndex < 0)
                {
                    applyTemplateIndex = loadedMethodBody.IndexOf(".ApplyTemplate()");
                }
                int templateCheckIndex = loadedMethodBody.IndexOf("Template != null");
                int findNameIndex = loadedMethodBody.IndexOf("Template.FindName");
                if (findNameIndex < 0)
                {
                    findNameIndex = loadedMethodBody.IndexOf("Template?.FindName");
                }
                Assert(applyTemplateIndex >= 0, "TargetCollationInput_Loaded must call ApplyTemplate() on TargetCollationInput");
                Assert(templateCheckIndex >= 0 && applyTemplateIndex < templateCheckIndex,
                    "TargetCollationInput_Loaded must call ApplyTemplate() before checking Template");
                Assert(findNameIndex >= 0 && applyTemplateIndex < findNameIndex,
                    "TargetCollationInput_Loaded must call ApplyTemplate() before calling Template.FindName");
            });

            RunSyncTest("MainWindowXaml_DashboardOperationsPanel_WrappedInScrollViewer", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);

                // 1. Find operations StackPanel
                var stackPanels = doc.Descendants().Where(e => e.Name.LocalName == "StackPanel").ToList();
                var operationsPanel = stackPanels.FirstOrDefault(sp =>
                    sp.Attribute("AutomationProperties.Name")?.Value == "Database Operations");
                Assert(operationsPanel != null, "MainWindow.xaml should contain operations StackPanel with AutomationProperties.Name='Database Operations'");

                // 2. Parent of operations StackPanel must be a ScrollViewer
                var parentScrollViewer = operationsPanel!.Parent;
                Assert(parentScrollViewer != null, "Operations StackPanel should have a parent");
                Assert(parentScrollViewer!.Name.LocalName == "ScrollViewer",
                    $"Operations StackPanel should be directly enclosed in a ScrollViewer, but found {parentScrollViewer.Name.LocalName}");

                // 3. ScrollViewer should configure vertical auto and horizontal disabled scrolling
                Assert(parentScrollViewer.Attribute("VerticalScrollBarVisibility")?.Value == "Auto",
                    "Dashboard ScrollViewer should specify VerticalScrollBarVisibility='Auto'");
                Assert(parentScrollViewer.Attribute("HorizontalScrollBarVisibility")?.Value == "Disabled",
                    "Dashboard ScrollViewer should specify HorizontalScrollBarVisibility='Disabled'");

                // 4. ScrollViewer parent should be the dashboard Grid
                var dashboardGrid = parentScrollViewer.Parent;
                Assert(dashboardGrid != null, "Dashboard ScrollViewer should have a parent Grid");
                Assert(dashboardGrid!.Name.LocalName == "Grid",
                    $"Dashboard ScrollViewer parent should be Grid, but found {dashboardGrid.Name.LocalName}");

                // 5. The disconnected overlay Border should be a sibling element within the same Grid
                var overlayBorder = dashboardGrid.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "Border" &&
                                         e.Descendants().Any(d => d.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "lblDisconnectedOverlay")));
                Assert(overlayBorder != null, "Disconnected overlay Border should be a sibling inside the dashboard Grid");
            });

            RunSyncTest("MainViewModel_IsConnected_TransitionsAnnounceOperationsPanelState", () =>
            {
                var vm = new MainViewModel();
                Assert(!vm.IsConnected, "IsConnected should default to false.");

                vm.IsConnected = true;
                Assert(vm.StatusMessage == "Connected to server. Database operations panel unlocked.",
                    $"Expected 'Connected to server. Database operations panel unlocked.', got '{vm.StatusMessage}'");

                vm.IsConnected = false;
                Assert(vm.StatusMessage == "Disconnected from server. Database operations panel locked.",
                    $"Expected 'Disconnected from server. Database operations panel locked.', got '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ConnectAsync_AnnouncesOperationsPanelUnlocked_OnSuccessfulConnection", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "LiveRegionDB" } },
                    CollationsToReturn = new List<string> { "Latin1_General_CI_AS" }
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();

                Assert(vm.IsConnected, "IsConnected should be true after successful connect.");
                Assert(vm.StatusMessage == "Connected to server. Database operations panel unlocked.",
                    $"Expected StatusMessage to announce operations panel unlock, got '{vm.StatusMessage}'");
            });

            await RunAsyncTest("Disconnect_AnnouncesOperationsPanelLocked_OnDisconnection", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "LiveRegionDB" } }
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                Assert(vm.IsConnected, "IsConnected should be true before disconnect.");

                vm.Disconnect();

                Assert(!vm.IsConnected, "IsConnected should be false after disconnect.");
                Assert(vm.StatusMessage == "Disconnected from server. Database operations panel locked.",
                    $"Expected StatusMessage to announce operations panel lock, got '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ConnectAsync_WhenAuthenticationChangedWhileDisconnected_AnnouncesOperationsPanelUnlocked", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "AuthDB" } }
                };

                var vm = new MainViewModel(mockService);
                Assert(!vm.IsConnected, "ViewModel should be disconnected initially.");

                vm.SelectedAuthenticationType = "SQL Server Authentication";
                Assert(vm.StatusMessage == "SQL Server Authentication selected. Username and Password fields enabled.",
                    $"Expected authentication change message, got '{vm.StatusMessage}'");

                await vm.ConnectAsync();

                Assert(vm.IsConnected, "IsConnected should be true after successful connection.");
                Assert(vm.StatusMessage == "Connected to server. Database operations panel unlocked.",
                    $"Expected subsequent connection transition to announce operations panel unlock, got '{vm.StatusMessage}'");
            });

            RunSyncTest("DatabaseService_EvaluateCollation_Fails_WhenCollationsMatchIdentically", () =>
            {
                var report = new PreflightReport { DatabaseName = "TestDB" };
                DatabaseService.EvaluateCollation("TestDB", "SQL_Latin1_General_CP1_CI_AS", "SQL_Latin1_General_CP1_CI_AS", report);

                Assert(report.HasValidationErrors, "Report should have validation errors when target collation matches current collation.");
                Assert(report.HasBlockingConditions, "Report should have blocking conditions when target collation matches current collation.");
                Assert(!report.IsValid, "Report should not be valid when collations match.");
                Assert(report.ValidationErrors.Count == 1, $"Expected 1 validation error, got {report.ValidationErrors.Count}");
                Assert(report.ValidationErrors[0].Contains("already uses collation 'SQL_Latin1_General_CP1_CI_AS'"), "Validation error must state database already uses collation.");
                Assert(report.ValidationErrors[0].Contains("Target collation 'SQL_Latin1_General_CP1_CI_AS' is identical to the current database collation."), "Validation error must state target collation is identical to current collation.");
            });

            RunSyncTest("DatabaseService_EvaluateCollation_Fails_WhenCollationsMatchCaseInsensitively", () =>
            {
                var report = new PreflightReport { DatabaseName = "TestDB" };
                DatabaseService.EvaluateCollation("TestDB", "SQL_Latin1_General_CP1_CI_AS", "sql_latin1_general_cp1_ci_as", report);

                Assert(report.HasValidationErrors, "Report should have validation errors for case-insensitive match.");
                Assert(report.HasBlockingConditions, "Report should have blocking conditions for case-insensitive match.");
                Assert(!report.IsValid, "Report should not be valid for case-insensitive match.");
                Assert(report.ValidationErrors.Count == 1, $"Expected 1 validation error, got {report.ValidationErrors.Count}");
                Assert(report.ValidationErrors[0].Contains("already uses collation 'SQL_Latin1_General_CP1_CI_AS'"), "Validation error must state database already uses current collation.");
                Assert(report.ValidationErrors[0].Contains("Target collation 'sql_latin1_general_cp1_ci_as' is identical to the current database collation."), "Validation error must state target collation is identical.");
            });

            RunSyncTest("DatabaseService_EvaluateCollation_Succeeds_WhenCollationsDiffer", () =>
            {
                var report = new PreflightReport { DatabaseName = "TestDB" };
                DatabaseService.EvaluateCollation("TestDB", "SQL_Latin1_General_CP1_CI_AS", "Latin1_General_100_CI_AS", report);

                Assert(!report.HasValidationErrors, "Report should NOT have validation errors when collations differ.");
                Assert(!report.HasBlockingConditions, "Report should NOT have blocking conditions when collations differ.");
                Assert(report.IsValid, "Report should be valid when collations differ.");
                Assert(report.ValidationErrors.Count == 0, $"Expected 0 validation errors, got {report.ValidationErrors.Count}");
            });

            RunSyncTest("DatabaseService_EvaluateCollation_HandlesNullOrWhitespaceGracefully", () =>
            {
                var report = new PreflightReport { DatabaseName = "TestDB" };
                DatabaseService.EvaluateCollation("TestDB", null, "SQL_Latin1_General_CP1_CI_AS", report);
                DatabaseService.EvaluateCollation("TestDB", "SQL_Latin1_General_CP1_CI_AS", null, report);
                DatabaseService.EvaluateCollation("TestDB", "   ", "SQL_Latin1_General_CP1_CI_AS", report);
                DatabaseService.EvaluateCollation("TestDB", "SQL_Latin1_General_CP1_CI_AS", "   ", report);
                DatabaseService.EvaluateCollation("TestDB", null, null, report);

                Assert(!report.HasValidationErrors, "Report should NOT have validation errors for null or whitespace inputs.");
                Assert(!report.HasBlockingConditions, "Report should NOT have blocking conditions for null or whitespace inputs.");
                Assert(report.IsValid, "Report should be valid.");
            });

            RunSyncTest("PreflightReport_GetDiagnosticSummary_DisplaysIdenticalCollationDiagnostic", () =>
            {
                var report = new PreflightReport { DatabaseName = "DiagDB" };
                DatabaseService.EvaluateCollation("DiagDB", "SQL_Latin1_General_CP1_CI_AS", "SQL_Latin1_General_CP1_CI_AS", report);

                string summary = report.GetDiagnosticSummary();
                Assert(summary.Contains("FAILED (Blocking items found)"), "Diagnostic summary should indicate failure.");
                Assert(summary.Contains("[Validation Errors (1)]"), "Diagnostic summary should include Validation Errors header.");
                Assert(summary.Contains("Database 'DiagDB' already uses collation 'SQL_Latin1_General_CP1_CI_AS'"), "Diagnostic summary must state database already uses collation.");
                Assert(summary.Contains("Target collation 'SQL_Latin1_General_CP1_CI_AS' is identical to the current database collation."), "Diagnostic summary must state target collation is identical.");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_HaltsBeforeBackup_WhenTargetCollationMatchesCurrentCollation", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "IdenticalDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "SQL_Latin1_General_CP1_CI_AS";

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 0, "Backup must NOT be performed when target collation matches current collation!");
                Assert(mockService.AlterCollationCount == 0, "Alter Collation must NOT be performed when target collation matches current collation!");
                Assert(mockService.IsMultiUser, "Database must remain in multi-user mode.");
                Assert(vm.StatusMessage.Contains("Process failed before backup"), $"Expected status message to indicate failure before backup, got: '{vm.StatusMessage}'");
                Assert(vm.StatusMessage.Contains("already uses collation 'SQL_Latin1_General_CP1_CI_AS'"), $"Status message should include collation diagnostic, got: '{vm.StatusMessage}'");
                Assert(vm.HasDetailedError, "HasDetailedError must be true to allow user inspection.");
                Assert(vm.DetailedError != null && vm.DetailedError.Contains("Pre-flight Validation Report for Database 'IdenticalDb'"), $"DetailedError should contain preflight report, got: '{vm.DetailedError}'");
                Assert(vm.DetailedError != null && vm.DetailedError.Contains("already uses collation 'SQL_Latin1_General_CP1_CI_AS'"), $"DetailedError should describe identical collation, got: '{vm.DetailedError}'");
                Assert(vm.DetailedError != null && vm.DetailedError.Contains("Target collation 'SQL_Latin1_General_CP1_CI_AS' is identical to the current database collation."), $"DetailedError should state collation is identical, got: '{vm.DetailedError}'");
                Assert(vm.ShowErrorDetailsCommand.CanExecute(null), "ShowErrorDetailsCommand should be executable.");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_HaltsBeforeBackup_WhenTargetCollationMatchesCaseInsensitively", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "CaseDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "sql_latin1_general_cp1_ci_as";

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 0, "Backup must NOT execute when target collation matches case-insensitively!");
                Assert(mockService.AlterCollationCount == 0, "AlterCollation must NOT execute when target collation matches case-insensitively!");
                Assert(vm.StatusMessage.Contains("Process failed before backup"), $"Expected failure before backup status, got: '{vm.StatusMessage}'");
                Assert(vm.HasDetailedError, "HasDetailedError should be true.");
                Assert(vm.DetailedError != null && vm.DetailedError.Contains("already uses collation 'SQL_Latin1_General_CP1_CI_AS'"), $"DetailedError should state database already uses collation, got: '{vm.DetailedError}'");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_ProceedsNormally_WhenTargetCollationDiffers", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "DistinctDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };

                var vm = new MainViewModel(mockService);
                vm.ConfirmCollationChangeHandler = (db, col) => true;
                await vm.LoadDatabasesAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                await vm.ProcessCollationChangeAsync();

                Assert(mockService.BackupCount == 1, "Backup SHOULD execute when target collation differs!");
                Assert(mockService.AlterCollationCount == 1, "AlterCollation SHOULD execute when target collation differs!");
                Assert(vm.StatusMessage == "Database default collation updated to 'Latin1_General_100_CI_AS'. 0 existing user columns kept prior collations.",
                    $"Expected scope-disclosing success message, got: '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ProcessCommand_CanExecute_ReturnsFalse_WhenTargetCollationMatchesCurrentCollation_CaseInsensitivelyAndWithWhitespace", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "PredicateTestDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];

                // Identical collation
                vm.TargetCollation = "SQL_Latin1_General_CP1_CI_AS";
                Assert(!vm.ProcessCommand.CanExecute(null), "ProcessCommand.CanExecute should be false when target collation matches current collation identically.");

                // Case-insensitive match
                vm.TargetCollation = "sql_latin1_general_cp1_ci_as";
                Assert(!vm.ProcessCommand.CanExecute(null), "ProcessCommand.CanExecute should be false when target collation matches current collation case-insensitively.");

                // Match with leading and trailing whitespace
                vm.TargetCollation = "  sql_latin1_general_cp1_ci_as  ";
                Assert(!vm.ProcessCommand.CanExecute(null), "ProcessCommand.CanExecute should be false when target collation matches current collation with whitespace.");

                // Match when database collation also has whitespace
                var dbWithWhitespace = new DatabaseInfo { Name = "WhitespaceDb", Collation = "  SQL_Latin1_General_CP1_CI_AS  " };
                vm.SelectedDatabase = dbWithWhitespace;
                vm.TargetCollation = "SQL_Latin1_General_CP1_CI_AS";
                Assert(!vm.ProcessCommand.CanExecute(null), "ProcessCommand.CanExecute should be false when database collation has padding whitespace and target matches.");
            });

            await RunAsyncTest("ProcessCommand_CanExecute_ReturnsTrue_WhenCollationsDiffer_OrWhenDatabaseCollationIsNullOrWhitespace", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "DistinctDb", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];

                // Collations differ
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                Assert(vm.ProcessCommand.CanExecute(null), "ProcessCommand.CanExecute should be true when target collation differs from current collation.");

                // Database collation is null
                var dbWithNullCollation = new DatabaseInfo { Name = "NullCollationDb", Collation = null! };
                vm.SelectedDatabase = dbWithNullCollation;
                vm.TargetCollation = "SQL_Latin1_General_CP1_CI_AS";
                Assert(vm.ProcessCommand.CanExecute(null), "ProcessCommand.CanExecute should be true when database collation is null (permits preflight verification).");

                // Database collation is empty
                var dbWithEmptyCollation = new DatabaseInfo { Name = "EmptyCollationDb", Collation = string.Empty };
                vm.SelectedDatabase = dbWithEmptyCollation;
                vm.TargetCollation = "SQL_Latin1_General_CP1_CI_AS";
                Assert(vm.ProcessCommand.CanExecute(null), "ProcessCommand.CanExecute should be true when database collation is empty.");

                // Database collation is whitespace
                var dbWithWhitespaceCollation = new DatabaseInfo { Name = "WhitespaceCollationDb", Collation = "   " };
                vm.SelectedDatabase = dbWithWhitespaceCollation;
                vm.TargetCollation = "SQL_Latin1_General_CP1_CI_AS";
                Assert(vm.ProcessCommand.CanExecute(null), "ProcessCommand.CanExecute should be true when database collation is whitespace.");
            });

            RunSyncTest("MainWindowXaml_TargetConfiguration_StackedVertically_AndFullWidthBackupDirectory", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);

                // 1. Verify there is no ColumnDefinition with Width="200"
                var colDefs = doc.Descendants().Where(e => e.Name.LocalName == "ColumnDefinition").ToList();
                Assert(!colDefs.Any(c => c.Attribute("Width")?.Value == "200"),
                    "MainWindow.xaml should not contain a 200 DIP ColumnDefinition constraining backup directory.");

                // 2. Find Target Configuration label
                var labels = doc.Descendants().Where(e => e.Name.LocalName == "Label").ToList();
                var targetConfigLabel = labels.FirstOrDefault(l => l.Attribute("Content")?.Value == "Target Configuration");
                Assert(targetConfigLabel != null, "MainWindow.xaml should contain 'Target Configuration' Label");

                // 3. The container immediately following Target Configuration label must be a StackPanel
                var targetConfigParent = targetConfigLabel!.Parent;
                Assert(targetConfigParent != null, "Target Configuration Label should have a parent");

                var siblings = targetConfigParent!.Elements().ToList();
                int labelIndex = siblings.IndexOf(targetConfigLabel);
                var targetConfigContainer = siblings[labelIndex + 1];
                Assert(targetConfigContainer.Name.LocalName == "StackPanel",
                    "Target Configuration fields container must be a vertical StackPanel, not a two-column Grid");

                // 4. Verify vertical stacking and margins of the inner StackPanels
                var innerPanels = targetConfigContainer.Elements().Where(e => e.Name.LocalName == "StackPanel").ToList();
                Assert(innerPanels.Count == 2, "Target Configuration StackPanel should contain 2 stacked row panels");

                var targetCollationPanel = innerPanels[0];
                var backupDirPanel = innerPanels[1];

                // Target collation row has bottom margin to separate rows cleanly
                Assert(targetCollationPanel.Attribute("Margin")?.Value == "0,0,0,16",
                    "Target collation container must specify bottom margin (Margin=\"0,0,0,16\") to cleanly separate rows");
                Assert(targetCollationPanel.Attribute("Grid.Column") == null,
                    "Target collation container should not specify Grid.Column");

                // Backup directory row
                Assert(backupDirPanel.Attribute("Grid.Column") == null,
                    "Backup directory container should not specify Grid.Column");

                // 5. Verify Backup Directory TextBox attributes, bindings, tooltips, and automation properties
                var textBoxes = backupDirPanel.Elements().Where(e => e.Name.LocalName == "TextBox").ToList();
                Assert(textBoxes.Count == 1, "Backup directory container must contain a TextBox");
                var backupTextBox = textBoxes[0];

                Assert(backupTextBox.Attribute("Text")?.Value == "{Binding BackupDirectory, UpdateSourceTrigger=PropertyChanged}",
                    "Backup directory TextBox must bind to BackupDirectory");
                Assert(backupTextBox.Attribute("IsEnabled")?.Value == "{Binding IsNotBusy}",
                    "Backup directory TextBox must bind IsEnabled to IsNotBusy");
                Assert(backupTextBox.Attribute("AutomationProperties.LabeledBy")?.Value == "{Binding ElementName=BackupDirectoryLabel}",
                    "Backup directory TextBox must preserve AutomationProperties.LabeledBy");
                Assert(backupTextBox.Attribute("AutomationProperties.Name")?.Value == "Backup Directory (Server Host)",
                    "Backup directory TextBox must preserve AutomationProperties.Name");
                Assert(backupTextBox.Attribute("AutomationProperties.HelpText")?.Value == "Path is evaluated on the SQL Server host filesystem, not the local client.",
                    "Backup directory TextBox must preserve AutomationProperties.HelpText");
                Assert(backupTextBox.Attribute("ToolTip")?.Value == "Path is evaluated on the SQL Server host filesystem, not the local client.",
                    "Backup directory TextBox must preserve ToolTip");
                Assert(backupTextBox.Attribute("Width") == null,
                    "Backup directory TextBox must not have a fixed Width attribute so it spans full width");
            });

            RunSyncTest("MainViewModel_LongBackupPath_PreservesFullPath", () =>
            {
                var vm = new MainViewModel();
                string longPath = @"C:\Program Files\Microsoft SQL Server\MSSQL16.MSSQLSERVER\MSSQL\Backup\DefaultInstanceSubfolder";
                Assert(longPath.Length > 60, "Test path should exceed 60 characters");
                vm.BackupDirectory = longPath;
                Assert(vm.BackupDirectory == longPath, "MainViewModel should preserve long backup path without truncation");
            });

            RunSyncTest("MainViewModel_IsConnecting_PropertyEvaluationAndNotifications", () =>
            {
                var vm = new MainViewModel(new MockDatabaseService());
                Assert(!vm.IsConnecting, "IsConnecting should default to false.");

                var notifiedProperties = new List<string>();
                vm.PropertyChanged += (sender, args) =>
                {
                    if (args.PropertyName != null)
                    {
                        notifiedProperties.Add(args.PropertyName);
                    }
                };

                // Transition to busy while disconnected -> IsConnecting becomes true
                vm.IsBusy = true;
                Assert(vm.IsConnecting, "IsConnecting should be true when IsBusy is true and IsConnected is false.");
                Assert(notifiedProperties.Contains(nameof(MainViewModel.IsConnecting)),
                    $"Expected PropertyChanged for 'IsConnecting' when IsBusy becomes true, got: {string.Join(", ", notifiedProperties)}");

                // Transition to connected while busy -> IsConnecting becomes false
                notifiedProperties.Clear();
                vm.IsConnected = true;
                Assert(!vm.IsConnecting, "IsConnecting should be false when IsConnected is true.");
                Assert(notifiedProperties.Contains(nameof(MainViewModel.IsConnecting)),
                    $"Expected PropertyChanged for 'IsConnecting' when IsConnected becomes true, got: {string.Join(", ", notifiedProperties)}");

                // Transition busy back to false -> IsConnecting remains false
                notifiedProperties.Clear();
                vm.IsBusy = false;
                Assert(!vm.IsConnecting, "IsConnecting should remain false when IsBusy is false.");
                Assert(notifiedProperties.Contains(nameof(MainViewModel.IsConnecting)),
                    $"Expected PropertyChanged for 'IsConnecting' when IsBusy becomes false, got: {string.Join(", ", notifiedProperties)}");

                // Transition connected back to false
                notifiedProperties.Clear();
                vm.IsConnected = false;
                Assert(!vm.IsConnecting, "IsConnecting should be false when IsBusy is false and IsConnected is false.");
                Assert(notifiedProperties.Contains(nameof(MainViewModel.IsConnecting)),
                    $"Expected PropertyChanged for 'IsConnecting' when IsConnected becomes false, got: {string.Join(", ", notifiedProperties)}");
            });

            await RunAsyncTest("ConnectAsync_UpdatesIsConnectingState_DuringAndAfterConnection", async () =>
            {
                var connectionStarted = new TaskCompletionSource<bool>();
                var releaseConnection = new TaskCompletionSource<bool>();
                var mockService = new MockDatabaseService
                {
                    OnTestConnection = async (token) =>
                    {
                        connectionStarted.SetResult(true);
                        await releaseConnection.Task;
                        return true;
                    },
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "TestDB" } }
                };

                var vm = new MainViewModel(mockService);
                Assert(!vm.IsConnecting, "IsConnecting should be false before connect.");

                var connectTask = vm.ConnectAsync();
                await connectionStarted.Task;

                Assert(vm.IsConnecting, "IsConnecting should be true while ConnectAsync is executing.");
                Assert(vm.IsBusy, "IsBusy should be true while ConnectAsync is executing.");
                Assert(!vm.IsConnected, "IsConnected should be false while ConnectAsync is executing.");

                releaseConnection.SetResult(true);
                await connectTask;

                Assert(!vm.IsConnecting, "IsConnecting should be false after successful connection.");
                Assert(vm.IsConnected, "IsConnected should be true after successful connection.");
                Assert(!vm.IsBusy, "IsBusy should be false after successful connection.");

                // Test cancellation during connection attempt
                var cancelStarted = new TaskCompletionSource<bool>();
                var cancelMockService = new MockDatabaseService
                {
                    OnTestConnection = async (token) =>
                    {
                        cancelStarted.SetResult(true);
                        var tcs = new TaskCompletionSource<bool>();
                        using var reg = token.Register(() => tcs.TrySetCanceled());
                        return await tcs.Task;
                    }
                };

                var cancelVm = new MainViewModel(cancelMockService);
                var cancelConnectTask = cancelVm.ConnectAsync();
                await cancelStarted.Task;

                Assert(cancelVm.IsConnecting, "IsConnecting should be true during connection attempt prior to cancel.");
                cancelVm.CancelCommand.Execute(null);
                await cancelConnectTask;

                Assert(!cancelVm.IsConnecting, "IsConnecting should be false after cancellation.");
                Assert(!cancelVm.IsConnected, "IsConnected should be false after cancellation.");
                Assert(!cancelVm.IsBusy, "IsBusy should be false after cancellation.");
            });

            RunSyncTest("MainWindowXaml_ConnectionPanel_CancelButton_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);

                var buttons = doc.Descendants().Where(e => e.Name.LocalName == "Button").ToList();
                var btnCancelConnect = buttons.FirstOrDefault(b => b.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "btnCancelConnect"));

                Assert(btnCancelConnect != null, "MainWindow.xaml must declare btnCancelConnect button.");

                var parent = btnCancelConnect!.Parent;
                Assert(parent != null && parent.Name.LocalName == "WrapPanel", "btnCancelConnect must be wrapped inside a WrapPanel.");
                Assert(parent!.Attribute("Orientation")?.Value == "Horizontal", "Containing WrapPanel for connection controls must have Orientation=\"Horizontal\".");

                var siblingButtons = parent.Elements().Where(e => e.Name.LocalName == "Button").ToList();
                Assert(siblingButtons.Any(b => b.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "btnConnect")),
                    "Containing WrapPanel must contain both btnConnect and btnCancelConnect.");

                var commandAttr = btnCancelConnect.Attribute("Command")?.Value;
                Assert(commandAttr != null && commandAttr.Contains("CancelCommand"),
                    $"btnCancelConnect must bind Command to CancelCommand, got '{commandAttr}'");

                var visibilityAttr = btnCancelConnect.Attribute("Visibility")?.Value;
                Assert(visibilityAttr != null && visibilityAttr.Contains("IsConnecting"),
                    $"btnCancelConnect must bind Visibility to IsConnecting, got '{visibilityAttr}'");
                Assert(visibilityAttr.Contains("BooleanToVisibilityConverter"),
                    $"btnCancelConnect Visibility binding must use BooleanToVisibilityConverter, got '{visibilityAttr}'");

                var automationName = btnCancelConnect.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name" && a.Name.NamespaceName.Contains("AutomationProperties") || a.Name.ToString().Contains("AutomationProperties.Name"))?.Value;
                Assert(automationName == "Cancel Connection",
                    $"btnCancelConnect must set AutomationProperties.Name to 'Cancel Connection', got '{automationName}'");
            });

            static string? StripWpfAccessKey(string? text)
            {
                if (string.IsNullOrEmpty(text)) return text;
                var sb = new System.Text.StringBuilder(text.Length);
                bool consumedMnemonic = false;
                for (int i = 0; i < text.Length; i++)
                {
                    if (text[i] == '_')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '_')
                        {
                            sb.Append('_');
                            i++;
                        }
                        else if (!consumedMnemonic && i + 1 < text.Length)
                        {
                            consumedMnemonic = true;
                        }
                        else
                        {
                            sb.Append('_');
                        }
                    }
                    else
                    {
                        sb.Append(text[i]);
                    }
                }
                return sb.ToString();
            }

            static char? ExtractWpfAccessKey(string? text)
            {
                if (string.IsNullOrEmpty(text)) return null;
                for (int i = 0; i < text.Length; i++)
                {
                    if (text[i] == '_')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '_')
                        {
                            i++;
                        }
                        else if (i + 1 < text.Length)
                        {
                            return char.ToUpperInvariant(text[i + 1]);
                        }
                    }
                }
                return null;
            }

            RunSyncTest("ErrorDetailsWindowXaml_ActionButtons_AutomationProperties_Configured", () =>
            {
                string errorDetailsXamlPath = ResolveCollationModifierFilePath("ErrorDetailsWindow.xaml");

                string content = System.IO.File.ReadAllText(errorDetailsXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var buttons = doc.Descendants().Where(e => e.Name.LocalName == "Button").ToList();

                // 1. btnCopy
                var btnCopy = buttons.FirstOrDefault(b => b.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "btnCopy"));
                Assert(btnCopy != null, "ErrorDetailsWindow.xaml must declare btnCopy Button.");
                var copyContent = btnCopy!.Attribute("Content")?.Value;
                var copyVisibleLabel = StripWpfAccessKey(copyContent);
                var copyAutomationName = btnCopy.Attributes().FirstOrDefault(a => (a.Name.LocalName == "Name" && a.Name.NamespaceName.Contains("AutomationProperties")) || a.Name.ToString().Contains("AutomationProperties.Name"))?.Value;
                var copyHelpText = btnCopy.Attributes().FirstOrDefault(a => (a.Name.LocalName == "HelpText" && a.Name.NamespaceName.Contains("AutomationProperties")) || a.Name.ToString().Contains("AutomationProperties.HelpText"))?.Value;

                Assert(copyVisibleLabel == "Copy Details", $"btnCopy visible Content should be 'Copy Details', got '{copyContent}'");
                Assert(copyAutomationName == "Copy Details", $"btnCopy AutomationProperties.Name must match visible Content 'Copy Details' per WCAG 2.2 SC 2.5.3 (G211), got '{copyAutomationName}'");
                Assert(copyAutomationName == copyVisibleLabel, "btnCopy AutomationProperties.Name must match its visible label without mnemonic underscores.");
                Assert(!string.IsNullOrWhiteSpace(copyHelpText), "btnCopy must declare valid AutomationProperties.HelpText");
                Assert(copyHelpText == "Copy error details to clipboard", $"btnCopy AutomationProperties.HelpText should be 'Copy error details to clipboard', got '{copyHelpText}'");

                // 2. btnClose
                var btnClose = buttons.FirstOrDefault(b => b.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "btnClose"));
                Assert(btnClose != null, "ErrorDetailsWindow.xaml must declare btnClose Button.");
                var closeContent = btnClose!.Attribute("Content")?.Value;
                var closeVisibleLabel = StripWpfAccessKey(closeContent);
                var closeAutomationName = btnClose.Attributes().FirstOrDefault(a => (a.Name.LocalName == "Name" && a.Name.NamespaceName.Contains("AutomationProperties")) || a.Name.ToString().Contains("AutomationProperties.Name"))?.Value;
                var closeHelpText = btnClose.Attributes().FirstOrDefault(a => (a.Name.LocalName == "HelpText" && a.Name.NamespaceName.Contains("AutomationProperties")) || a.Name.ToString().Contains("AutomationProperties.HelpText"))?.Value;

                Assert(closeVisibleLabel == "Close", $"btnClose visible Content should be 'Close', got '{closeContent}'");
                Assert(closeAutomationName == "Close", $"btnClose AutomationProperties.Name must match visible Content 'Close' per WCAG 2.2 SC 2.5.3 (G211), got '{closeAutomationName}'");
                Assert(closeAutomationName == closeVisibleLabel, "btnClose AutomationProperties.Name must match its visible label without mnemonic underscores.");
                Assert(!string.IsNullOrWhiteSpace(closeHelpText), "btnClose must declare valid AutomationProperties.HelpText");
                Assert(closeHelpText == "Close error details dialog", $"btnClose AutomationProperties.HelpText should be 'Close error details dialog', got '{closeHelpText}'");
            });

            RunSyncTest("MainWindowXaml_ErrorDetailsButton_AutomationProperties_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var buttons = doc.Descendants().Where(e => e.Name.LocalName == "Button").ToList();

                var btnErrorDetails = buttons.FirstOrDefault(b => b.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "btnErrorDetails"));
                Assert(btnErrorDetails != null, "MainWindow.xaml must declare btnErrorDetails Button.");

                var errorDetailsContent = btnErrorDetails!.Attribute("Content")?.Value;
                var errorDetailsVisibleLabel = StripWpfAccessKey(errorDetailsContent);
                var errorDetailsAutomationName = btnErrorDetails.Attributes().FirstOrDefault(a => (a.Name.LocalName == "Name" && a.Name.NamespaceName.Contains("AutomationProperties")) || a.Name.ToString().Contains("AutomationProperties.Name"))?.Value;
                var errorDetailsHelpText = btnErrorDetails.Attributes().FirstOrDefault(a => (a.Name.LocalName == "HelpText" && a.Name.NamespaceName.Contains("AutomationProperties")) || a.Name.ToString().Contains("AutomationProperties.HelpText"))?.Value;

                Assert(errorDetailsVisibleLabel == "Details...", $"btnErrorDetails visible Content should be 'Details...', got '{errorDetailsContent}'");
                Assert(errorDetailsAutomationName == "Details...", $"btnErrorDetails AutomationProperties.Name must match visible Content 'Details...' per WCAG 2.2 SC 2.5.3 (G211), got '{errorDetailsAutomationName}'");
                Assert(errorDetailsAutomationName == errorDetailsVisibleLabel, "btnErrorDetails AutomationProperties.Name must match its visible label without mnemonic underscores.");
                Assert(!string.IsNullOrWhiteSpace(errorDetailsHelpText), "btnErrorDetails must declare valid AutomationProperties.HelpText");
                Assert(errorDetailsHelpText == "View detailed error information", $"btnErrorDetails AutomationProperties.HelpText should be 'View detailed error information', got '{errorDetailsHelpText}'");
            });

            RunSyncTest("MainWindowXaml_ConnectionPanel_ConnectButton_DefaultConfigured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);

                var buttons = doc.Descendants().Where(e => e.Name.LocalName == "Button").ToList();
                var btnConnect = buttons.FirstOrDefault(b => b.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "btnConnect"));

                Assert(btnConnect != null, "MainWindow.xaml must declare btnConnect button.");

                var isDefaultAttr = btnConnect!.Attribute("IsDefault")?.Value;
                Assert(isDefaultAttr != null, "btnConnect must declare IsDefault attribute.");
                Assert(isDefaultAttr.Contains("CanEditConnectionParameters"),
                    $"btnConnect IsDefault attribute must bind to CanEditConnectionParameters, got '{isDefaultAttr}'");
            });

            RunSyncTest("ResolveCollationModifierFilePath_ResolvesExistingFiles_AndThrowsForMissingFile", () =>
            {
                string[] existingFiles = new[]
                {
                    "App.xaml",
                    "App.xaml.cs",
                    "MainWindow.xaml",
                    "MainWindow.xaml.cs",
                    "ErrorDetailsWindow.xaml"
                };

                foreach (string fileName in existingFiles)
                {
                    string resolvedPath = MainViewModelTestsRunner.ResolveCollationModifierFilePath(fileName);
                    Assert(!string.IsNullOrWhiteSpace(resolvedPath), $"Resolved path for {fileName} should not be empty.");
                    Assert(Path.IsPathRooted(resolvedPath), $"Resolved path for {fileName} should be rooted: {resolvedPath}");
                    Assert(resolvedPath == Path.GetFullPath(resolvedPath), $"Resolved path for {fileName} should be normalized: {resolvedPath}");
                    Assert(File.Exists(resolvedPath), $"Resolved file {fileName} should exist on disk at {resolvedPath}");
                    Assert(string.Equals(Path.GetFileName(resolvedPath), fileName, StringComparison.Ordinal), $"Resolved file name should match {fileName}, got {Path.GetFileName(resolvedPath)}");
                }

                string missingFileName = $"MissingFile_{Guid.NewGuid():N}.xaml";
                string expectedLastCandidate = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "CollationModifier", missingFileName));
                InvalidOperationException? caughtException = null;
                try
                {
                    MainViewModelTestsRunner.ResolveCollationModifierFilePath(missingFileName);
                }
                catch (InvalidOperationException ex)
                {
                    caughtException = ex;
                }

                Assert(caughtException != null, "ResolveCollationModifierFilePath must throw InvalidOperationException when target file does not exist.");
                Assert(caughtException!.Message == $"Assertion failed: {missingFileName} file should exist at path {expectedLastCandidate}",
                    $"Unexpected exception message: '{caughtException.Message}'");
            });

            RunSyncTest("CollationModifierCsproj_MultiTargetsNet80AndNet80Windows_WithEnableWindowsTargeting", () =>
            {
                string csprojPath = ResolveCollationModifierFilePath("CollationModifier.csproj");
                Assert(System.IO.File.Exists(csprojPath), $"CollationModifier.csproj should exist at {csprojPath}");

                string content = System.IO.File.ReadAllText(csprojPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);

                var targetFrameworks = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "TargetFrameworks");
                Assert(targetFrameworks != null, "CollationModifier.csproj must declare <TargetFrameworks>.");
                var tfms = targetFrameworks!.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                Assert(tfms.Contains("net8.0"), "TargetFrameworks must include net8.0.");
                Assert(tfms.Contains("net8.0-windows"), "TargetFrameworks must include net8.0-windows.");
                Assert(!content.Contains(">net48<"), "CollationModifier.csproj must not target legacy net48.");

                var enableWindowsTargeting = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "EnableWindowsTargeting");
                Assert(enableWindowsTargeting != null && string.Equals(enableWindowsTargeting.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase),
                    "CollationModifier.csproj must set <EnableWindowsTargeting>true</EnableWindowsTargeting>.");
            });

            RunSyncTest("CollationModifierCsproj_GuardsUseWpfOutputTypeAndXamlExclusions_ForWpfTempProject", () =>
            {
                string csprojPath = ResolveCollationModifierFilePath("CollationModifier.csproj");
                Assert(System.IO.File.Exists(csprojPath), $"CollationModifier.csproj should exist at {csprojPath}");

                var doc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(csprojPath));

                var wpfTempProp = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "_WpfTempProject");
                Assert(wpfTempProp != null, "CollationModifier.csproj must define <_WpfTempProject> for two-pass WPF markup compilation.");
                Assert(wpfTempProp!.Attribute("Condition")?.Value.Contains("_wpftmp.csproj") == true,
                    "_WpfTempProject condition must detect _wpftmp.csproj temporary markup projects.");

                var useWpf = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "UseWPF");
                Assert(useWpf != null && useWpf.Value.Trim() == "true", "CollationModifier.csproj must configure <UseWPF>true</UseWPF>.");
                string useWpfCond = useWpf!.Attribute("Condition")?.Value ?? string.Empty;
                Assert(useWpfCond.Contains("net8.0-windows") && useWpfCond.Contains("_WpfTempProject"),
                    $"UseWPF condition must check net8.0-windows and _WpfTempProject, got '{useWpfCond}'");

                var outputTypes = doc.Descendants().Where(e => e.Name.LocalName == "OutputType").ToList();
                var winExeOutput = outputTypes.FirstOrDefault(e => e.Value.Trim() == "WinExe");
                var libraryOutput = outputTypes.FirstOrDefault(e => e.Value.Trim() == "Library");
                Assert(winExeOutput != null && (winExeOutput.Attribute("Condition")?.Value.Contains("_WpfTempProject") == true),
                    "WinExe OutputType must account for net8.0-windows and _WpfTempProject.");
                Assert(libraryOutput != null && (libraryOutput.Attribute("Condition")?.Value.Contains("_WpfTempProject") == true),
                    "Library OutputType must exclude net8.0-windows and _WpfTempProject.");

                var exclusionGroup = doc.Descendants()
                    .Where(e => e.Name.LocalName == "ItemGroup" && e.Attribute("Condition") != null)
                    .FirstOrDefault(g => g.Elements().Any(c => c.Name.LocalName == "Page" && c.Attribute("Remove") != null));
                Assert(exclusionGroup != null, "CollationModifier.csproj must guard XAML/code-behind removals in a conditional ItemGroup.");
                string exclusionCond = exclusionGroup!.Attribute("Condition")!.Value;
                Assert(exclusionCond.Contains("net8.0-windows") && exclusionCond.Contains("_WpfTempProject"),
                    $"XAML exclusion ItemGroup condition must check net8.0-windows and _WpfTempProject, got '{exclusionCond}'");
            });

            RunSyncTest("MainWindowXaml_WindowResources_DeclaredBeforeDataContextAndStaticResourceLookups", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                Assert(System.IO.File.Exists(mainWindowXamlPath), $"MainWindow.xaml should exist at {mainWindowXamlPath}");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var rootChildren = doc.Root!.Elements().ToList();

                int resourcesElemIndex = rootChildren.FindIndex(e => e.Name.LocalName == "Window.Resources");
                int dataContextElemIndex = rootChildren.FindIndex(e => e.Name.LocalName == "Window.DataContext");
                int gridElemIndex = rootChildren.FindIndex(e => e.Name.LocalName == "Grid");

                Assert(resourcesElemIndex >= 0, "MainWindow.xaml must declare <Window.Resources>.");
                Assert(dataContextElemIndex < 0, "MainWindow.xaml must omit declarative <Window.DataContext> so DataContext is injected once in code-behind.");
                Assert(gridElemIndex >= 0, "MainWindow.xaml must declare root <Grid>.");
                Assert(resourcesElemIndex < gridElemIndex, "<Window.Resources> must appear before <Grid>.");

                var converterElem = rootChildren[resourcesElemIndex].Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "BooleanToVisibilityConverter");
                Assert(converterElem != null, "<Window.Resources> must declare BooleanToVisibilityConverter.");

                int resourcesTextIndex = content.IndexOf("<Window.Resources>", StringComparison.Ordinal);
                int firstStaticResourceLookup = content.IndexOf("StaticResource BooleanToVisibilityConverter", StringComparison.Ordinal);
                Assert(firstStaticResourceLookup > resourcesTextIndex,
                    "Window.Resources must precede all StaticResource BooleanToVisibilityConverter lookups.");
            });

            RunSyncTest("MainWindowXaml_ProcessCollationChangeButton_ReplacesDescribedByWithHelpTextWarningBinding", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                Assert(System.IO.File.Exists(mainWindowXamlPath), $"MainWindow.xaml should exist at {mainWindowXamlPath}");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                Assert(!content.Contains("AutomationProperties.DescribedBy"),
                    "MainWindow.xaml must not contain invalid AutomationProperties.DescribedBy.");

                var doc = System.Xml.Linq.XDocument.Parse(content);
                var processButton = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "Button" && StripWpfAccessKey(e.Attribute("Content")?.Value) == "Process Collation Change");
                Assert(processButton != null, "MainWindow.xaml must declare the 'Process Collation Change' Button.");

                string? helpTextAttr = processButton!.Attribute("AutomationProperties.HelpText")?.Value;
                Assert(!string.IsNullOrWhiteSpace(helpTextAttr),
                    "Process Collation Change Button must set AutomationProperties.HelpText.");
                Assert(helpTextAttr!.Contains("Binding") && helpTextAttr.Contains("ElementName=lblWarning") && helpTextAttr.Contains("Text"),
                    $"Process Collation Change Button HelpText must bind to lblWarning Text, got '{helpTextAttr}'");

                var lblWarning = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "TextBlock" &&
                        e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "lblWarning"));
                Assert(lblWarning != null, "MainWindow.xaml must preserve lblWarning TextBlock.");
                Assert(lblWarning!.Attribute("Text")?.Value.Contains("SINGLE_USER") == true,
                    "lblWarning TextBlock must preserve SINGLE_USER warning text.");
            });

            RunSyncTest("MainWindowXaml_OperationsScrollViewer_FocusIsolationVisibilityAndDeduplicatedControls", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                Assert(System.IO.File.Exists(mainWindowXamlPath), $"MainWindow.xaml should exist at {mainWindowXamlPath}");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
                // 1. Verify Window omits unused xmlns:viewmodels and declarative Window.DataContext (injected once in code-behind)
                Assert(doc.Root!.GetNamespaceOfPrefix("viewmodels") == null,
                    "MainWindow.xaml root Window must not declare unused xmlns:viewmodels namespace.");
                var dataContextElem = doc.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "Window.DataContext");
                Assert(dataContextElem == null, "MainWindow.xaml must omit declarative <Window.DataContext> so code-behind injects a single logger-backed MainViewModel.");

                // 2. Verify OperationsScrollViewer focus isolation, IsEnabled, Visibility, and proper XML closure
                var operationsScrollViewer = doc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "ScrollViewer" && e.Attribute(xNs + "Name")?.Value == "OperationsScrollViewer");
                Assert(operationsScrollViewer != null, "MainWindow.xaml must declare OperationsScrollViewer.");
                Assert(operationsScrollViewer!.Attribute("Focusable")?.Value == "False",
                    "OperationsScrollViewer must set Focusable=\"False\" so the scroll container cannot capture keyboard focus when disconnected.");
                Assert(operationsScrollViewer.Attribute("IsEnabled")?.Value == "{Binding IsConnected}",
                    "OperationsScrollViewer must bind IsEnabled=\"{Binding IsConnected}\".");
                Assert(operationsScrollViewer.Attribute("Visibility")?.Value == "{Binding IsConnected, Converter={StaticResource BooleanToVisibilityConverter}}",
                    "OperationsScrollViewer must bind Visibility to IsConnected via BooleanToVisibilityConverter.");

                var operationsStackPanel = operationsScrollViewer.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "StackPanel" && e.Attribute("AutomationProperties.Name")?.Value == "Database Operations");
                Assert(operationsStackPanel != null, "OperationsScrollViewer must wrap the Database Operations StackPanel.");
                Assert(operationsStackPanel!.Attribute("IsEnabled")?.Value == "{Binding IsConnected}",
                    "Database Operations StackPanel must bind IsEnabled=\"{Binding IsConnected}\".");
                Assert(operationsStackPanel.Attribute("Visibility")?.Value == "{Binding IsConnected, Converter={StaticResource BooleanToVisibilityConverter}}",
                    "Database Operations StackPanel must bind Visibility to IsConnected via BooleanToVisibilityConverter.");

                // 3. Verify deduplicated action buttons
                var processButtons = doc.Descendants()
                    .Where(e => e.Name.LocalName == "Button" && StripWpfAccessKey(e.Attribute("Content")?.Value) == "Process Collation Change")
                    .ToList();
                Assert(processButtons.Count == 1, $"Expected exactly 1 'Process Collation Change' Button, found {processButtons.Count}.");

                var cancelButtons = doc.Descendants()
                    .Where(e => e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == "btnCancel")
                    .ToList();
                Assert(cancelButtons.Count == 1, $"Expected exactly 1 'btnCancel' Button, found {cancelButtons.Count}.");
                Assert(cancelButtons[0].Attribute("MinHeight")?.Value == "36",
                    "btnCancel must preserve MinHeight=\"36\".");
            });

            RunSyncTest("MainWindowCodeBehind_DisposesInitialDataContextBeforeOverwriting_AndReleasesOwnedLogger", () =>
            {
                string mainWindowCsPath = ResolveCollationModifierFilePath("MainWindow.xaml.cs");
                Assert(System.IO.File.Exists(mainWindowCsPath), $"MainWindow.xaml.cs should exist at {mainWindowCsPath}");

                string csContent = System.IO.File.ReadAllText(mainWindowCsPath);
                int ctorStart = csContent.IndexOf("public MainWindow(LoggerService? logger)", StringComparison.Ordinal);
                Assert(ctorStart >= 0, "MainWindow.xaml.cs must declare public MainWindow(LoggerService? logger).");

                int ctorBodyOpen = csContent.IndexOf('{', ctorStart);
                int ctorBodyClose = csContent.IndexOf('}', ctorBodyOpen);
                Assert(ctorBodyOpen >= 0 && ctorBodyClose > ctorBodyOpen, "MainWindow constructor body must be well-formed.");
                string ctorBody = csContent.Substring(ctorBodyOpen, ctorBodyClose - ctorBodyOpen + 1);

                int initIndex = ctorBody.IndexOf("InitializeComponent();", StringComparison.Ordinal);
                int disposeInitialIndex = ctorBody.IndexOf("(DataContext as IDisposable)?.Dispose();", StringComparison.Ordinal);
                int assignNewVmIndex = ctorBody.IndexOf("DataContext = new MainViewModel(logger: logger);", StringComparison.Ordinal);
                int closedHookIndex = ctorBody.IndexOf("Closed +=", StringComparison.Ordinal);

                Assert(initIndex >= 0, "MainWindow constructor must call InitializeComponent().");
                Assert(disposeInitialIndex > initIndex,
                    "MainWindow constructor must dispose initial XAML DataContext after InitializeComponent().");
                Assert(assignNewVmIndex > disposeInitialIndex,
                    "MainWindow constructor must dispose initial XAML DataContext before overwriting DataContext with new MainViewModel(logger: logger).");
                Assert(closedHookIndex > assignNewVmIndex,
                    "MainWindow constructor must retain Closed handler disposing final DataContext.");

                // Exercise runtime disposal lifecycle matching InitializeComponent() -> overwrite -> Closed
                var loggerField = typeof(MainViewModel).GetField("_logger", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert(loggerField != null, "MainViewModel should define private _logger field.");

                object? dataContext = new MainViewModel();
                var ownedLogger = loggerField!.GetValue(dataContext) as LoggerService;
                Assert(ownedLogger != null && !ownedLogger.IsDisposed,
                    "Initial XAML-created MainViewModel must own an active LoggerService prior to disposal.");

                (dataContext as IDisposable)?.Dispose();
                Assert(ownedLogger!.IsDisposed,
                    "Disposing initial XAML-created DataContext before overwriting must dispose its owned LoggerService.");

                using var sharedAppLogger = new LoggerService();
                dataContext = new MainViewModel(logger: sharedAppLogger);
                Assert(!sharedAppLogger.IsDisposed, "Shared App LoggerService must remain active on replacement MainViewModel.");

                (dataContext as IDisposable)?.Dispose();
                Assert(!sharedAppLogger.IsDisposed,
                    "Disposing replacement MainViewModel on Window.Closed must not prematurely dispose injected shared LoggerService.");
            });

            RunSyncTest("MainViewModel_PreprocessorGuards_IncludeWindowsForRequeryAndModalDialogs", () =>
            {
                string vmPath = ResolveCollationModifierFilePath(Path.Combine("ViewModels", "MainViewModel.cs"));
                Assert(System.IO.File.Exists(vmPath), $"MainViewModel.cs should exist at {vmPath}");

                string code = System.IO.File.ReadAllText(vmPath);
                var ifLines = code.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                    .Select(l => l.Trim())
                    .Where(l => l.StartsWith("#if ", StringComparison.Ordinal))
                    .ToList();

                Assert(ifLines.Count == 3, $"Expected 3 #if guards in MainViewModel.cs, found {ifLines.Count}");
                Assert(ifLines.All(l => l == "#if NETFRAMEWORK || WINDOWS"),
                    $"All #if guards in MainViewModel.cs must be '#if NETFRAMEWORK || WINDOWS', got: {string.Join(", ", ifLines)}");
                Assert(code.Contains("StringComparison.OrdinalIgnoreCase"),
                    "MainViewModel.cs must preserve String.Contains(..., StringComparison.OrdinalIgnoreCase).");
            });

            RunSyncTest("RelayCommand_CanExecuteChanged_IncludesWindowsInPreprocessorGuards", () =>
            {
                string rcPath = ResolveCollationModifierFilePath(Path.Combine("ViewModels", "RelayCommand.cs"));
                Assert(System.IO.File.Exists(rcPath), $"RelayCommand.cs should exist at {rcPath}");

                string code = System.IO.File.ReadAllText(rcPath);
                var ifLines = code.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                    .Select(l => l.Trim())
                    .Where(l => l.StartsWith("#if ", StringComparison.Ordinal))
                    .ToList();

                Assert(ifLines.Count == 2, $"Expected 2 #if guards in RelayCommand.cs, found {ifLines.Count}");
                Assert(ifLines.All(l => l == "#if NETFRAMEWORK || WINDOWS"),
                    $"All #if guards in RelayCommand.cs must be '#if NETFRAMEWORK || WINDOWS', got: {string.Join(", ", ifLines)}");
            });

            RunSyncTest("CompiledTargets_VerifyNet80HeadlessIsolation_AndNet80WindowsWpfArtifacts", () =>
            {
                // 1. Verify the assembly loaded by CollationModifier.Tests (net8.0) has no WPF dependencies
                var headlessAsm = typeof(MainViewModel).Assembly;
                var referencedNames = headlessAsm.GetReferencedAssemblies().Select(a => a.Name).ToList();
                Assert(!referencedNames.Contains("PresentationCore"),
                    "Headless net8.0 CollationModifier assembly must not reference PresentationCore.");
                Assert(!referencedNames.Contains("PresentationFramework"),
                    "Headless net8.0 CollationModifier assembly must not reference PresentationFramework.");
                Assert(headlessAsm.GetType("CollationModifier.MainWindow") == null,
                    "Headless net8.0 CollationModifier assembly must exclude MainWindow WPF view.");

                // 2. When net8.0-windows output is built on disk, inspect its PE/CLI metadata without loading PresentationCore
                string collationModifierDir = Path.GetDirectoryName(ResolveCollationModifierFilePath("CollationModifier.csproj"))!;
                string winDebugDll = Path.Combine(collationModifierDir, "bin", "Debug", "net8.0-windows", "CollationModifier.dll");
                string winReleaseDll = Path.Combine(collationModifierDir, "bin", "Release", "net8.0-windows", "CollationModifier.dll");
                string? winDllPath = System.IO.File.Exists(winDebugDll) ? winDebugDll : (System.IO.File.Exists(winReleaseDll) ? winReleaseDll : null);

                if (winDllPath != null)
                {
                    using var stream = System.IO.File.OpenRead(winDllPath);
                    using var peReader = new System.Reflection.PortableExecutable.PEReader(stream);
                    var metadataReader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(peReader);

                    var definedTypes = metadataReader.TypeDefinitions
                        .Select(h =>
                        {
                            var td = metadataReader.GetTypeDefinition(h);
                            string ns = metadataReader.GetString(td.Namespace);
                            string name = metadataReader.GetString(td.Name);
                            return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
                        })
                        .ToHashSet(StringComparer.Ordinal);

                    Assert(definedTypes.Contains("CollationModifier.App"), "net8.0-windows assembly must contain CollationModifier.App.");
                    Assert(definedTypes.Contains("CollationModifier.MainWindow"), "net8.0-windows assembly must contain CollationModifier.MainWindow.");
                    Assert(definedTypes.Contains("CollationModifier.ErrorDetailsWindow"), "net8.0-windows assembly must contain CollationModifier.ErrorDetailsWindow.");

                    var manifestResources = metadataReader.ManifestResources
                        .Select(h => metadataReader.GetString(metadataReader.GetManifestResource(h).Name))
                        .ToList();
                    Assert(manifestResources.Contains("CollationModifier.g.resources"),
                        "net8.0-windows assembly must embed compiled BAML resources in CollationModifier.g.resources.");

                    var memberRefs = metadataReader.MemberReferences
                        .Select(h => metadataReader.GetString(metadataReader.GetMemberReference(h).Name))
                        .ToHashSet(StringComparer.Ordinal);
                    Assert(memberRefs.Contains("InvalidateRequerySuggested"),
                        "net8.0-windows assembly must compile CommandManager.InvalidateRequerySuggested calls under WINDOWS symbol.");
                    Assert(memberRefs.Contains("add_RequerySuggested") && memberRefs.Contains("remove_RequerySuggested"),
                        "net8.0-windows assembly must compile CommandManager.RequerySuggested event subscriptions under WINDOWS symbol.");
                    Assert(memberRefs.Contains("ShowDialog") && memberRefs.Contains("Show"),
                        "net8.0-windows assembly must compile WPF ShowDialog and MessageBox.Show handlers under WINDOWS symbol.");
                }
            });

            RunSyncTest("MainWindowXaml_ValidXmlNamespacesOperationsScrollViewerAndUniqueElementNames", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                Assert(System.IO.File.Exists(mainWindowXamlPath), $"MainWindow.xaml should exist at {mainWindowXamlPath}");

                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                var root = doc.Root;
                Assert(root != null && root.Name.LocalName == "Window", "MainWindow.xaml root element must be Window.");

                var viewmodelsNsAttr = root!.Attributes()
                    .FirstOrDefault(a => a.IsNamespaceDeclaration && a.Name.LocalName == "viewmodels");
                Assert(viewmodelsNsAttr == null,
                    "Window must not declare unused xmlns:viewmodels namespace.");

                Assert(!root.Elements().Any(e => e.Name.LocalName == "Window.DataContext"),
                    "MainWindow.xaml must omit declarative Window.DataContext so code-behind injects a single logger-backed MainViewModel.");
                Assert(!root.Descendants().Any(e => e.Name.LocalName == "MainViewModel"),
                    "MainWindow.xaml must not instantiate MainViewModel declaratively in XAML.");

                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
                var namedElements = doc.Descendants()
                    .Select(e => e.Attribute(xNs + "Name")?.Value)
                    .Where(name => !string.IsNullOrEmpty(name))
                    .ToList();
                var duplicateNames = namedElements
                    .GroupBy(n => n, StringComparer.Ordinal)
                    .Where(g => g.Count() > 1)
                    .Select(g => g.Key)
                    .ToList();
                Assert(duplicateNames.Count == 0,
                    $"MainWindow.xaml must not contain duplicate x:Name values, found: {string.Join(", ", duplicateNames)}");

                var scrollViewer = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "ScrollViewer" && e.Attribute(xNs + "Name")?.Value == "OperationsScrollViewer");
                Assert(scrollViewer != null, "MainWindow.xaml must contain a closed ScrollViewer named OperationsScrollViewer.");
                Assert(scrollViewer!.Attribute("VerticalScrollBarVisibility")?.Value == "Auto",
                    "OperationsScrollViewer must set VerticalScrollBarVisibility='Auto'.");
                Assert(scrollViewer.Attribute("HorizontalScrollBarVisibility")?.Value == "Disabled",
                    "OperationsScrollViewer must set HorizontalScrollBarVisibility='Disabled'.");
                Assert(scrollViewer.Attribute("Visibility")?.Value == "{Binding IsConnected, Converter={StaticResource BooleanToVisibilityConverter}}",
                    "OperationsScrollViewer must bind Visibility to IsConnected via BooleanToVisibilityConverter.");

                var opsStackPanel = scrollViewer.Elements().FirstOrDefault(e => e.Name.LocalName == "StackPanel");
                Assert(opsStackPanel != null && opsStackPanel.Attribute("AutomationProperties.Name")?.Value == "Database Operations",
                    "OperationsScrollViewer must wrap the Database Operations StackPanel.");
                Assert(!scrollViewer.Descendants().Any(e => e.Attribute(xNs + "Name")?.Value == "StatusTextBlock"),
                    "OperationsScrollViewer must close before the bottom status bar.");
            });

            RunSyncTest("MainWindowXaml_HeadingHierarchyAndDocumentOrder_FollowsWcagG141", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                var doc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(mainWindowXamlPath));
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";

                var windowHeader = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "Label" && e.Attribute(xNs + "Name")?.Value == "WindowHeaderLabel");
                Assert(windowHeader != null, "MainWindow.xaml must declare WindowHeaderLabel at the top of the window.");
                Assert(windowHeader!.Attribute("Content")?.Value == "Collation Modifier Utility",
                    "WindowHeaderLabel must display 'Collation Modifier Utility'.");
                Assert(windowHeader.Attribute("Style")?.Value == "{StaticResource CardHeaderLevel1}",
                    "WindowHeaderLabel must use CardHeaderLevel1 style.");
                Assert(windowHeader.Attribute("AutomationProperties.HeadingLevel")?.Value == "Level1",
                    "WindowHeaderLabel must set AutomationProperties.HeadingLevel='Level1'.");

                var headingLabels = doc.Descendants()
                    .Where(e => e.Name.LocalName == "Label" && e.Attribute("AutomationProperties.HeadingLevel") != null)
                    .Select(e => (
                        Content: e.Attribute("Content")?.Value ?? "",
                        Level: e.Attribute("AutomationProperties.HeadingLevel")!.Value,
                        Style: e.Attribute("Style")?.Value ?? ""
                    ))
                    .ToList();

                Assert(headingLabels.Count == 5,
                    $"Expected 5 section heading Labels in MainWindow.xaml, found {headingLabels.Count}: {string.Join(", ", headingLabels.Select(h => $"{h.Content} ({h.Level})"))}");

                Assert(headingLabels[0].Content == "Collation Modifier Utility" && headingLabels[0].Level == "Level1",
                    "First heading in document order must be Level1 'Collation Modifier Utility' before Authentication.");
                Assert(headingLabels[1].Content == "Authentication" && headingLabels[1].Level == "Level2" && headingLabels[1].Style == "{StaticResource CardHeader}",
                    "Second heading in document order must be Level2 'Authentication' with CardHeader style.");
                Assert(headingLabels[2].Content == "Database Operations" && headingLabels[2].Level == "Level1" && headingLabels[2].Style == "{StaticResource CardHeaderLevel1}",
                    "Third heading in document order must be Level1 'Database Operations' with CardHeaderLevel1 style.");
                Assert(headingLabels[3].Content == "Target Configuration" && headingLabels[3].Level == "Level2" && headingLabels[3].Style == "{StaticResource CardHeader}",
                    "Fourth heading in document order must be Level2 'Target Configuration' with CardHeader style.");
                Assert(headingLabels[4].Content == "Pre-flight Readiness" && headingLabels[4].Level == "Level2" && headingLabels[4].Style == "{StaticResource CardHeader}",
                    "Fifth heading in document order must be Level2 'Pre-flight Readiness' with CardHeader style.");

                int prevRank = 0;
                foreach (var h in headingLabels)
                {
                    int rank = int.Parse(h.Level.Replace("Level", "", StringComparison.Ordinal));
                    if (prevRank == 0)
                    {
                        Assert(rank == 1, $"First heading must be Level1 per WCAG G141, got Level{rank}");
                    }
                    else
                    {
                        Assert(rank <= prevRank + 1, $"Heading '{h.Content}' skipped from Level{prevRank} to Level{rank}");
                    }
                    prevRank = rank;
                }
            });

            RunSyncTest("MainWindowXaml_DeduplicatedActionRowAndPreflightReadinessCard_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                string content = System.IO.File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(content);
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";

                var buttons = doc.Descendants().Where(e => e.Name.LocalName == "Button").ToList();

                var preflightButtons = buttons.Where(b => b.Attribute(xNs + "Name")?.Value == "btnRunPreflightCheck" || b.Attribute("Content")?.Value == "Run Pre-flight Check").ToList();
                Assert(preflightButtons.Count == 1, $"Expected exactly 1 'Run Pre-flight Check' button, found {preflightButtons.Count}");
                Assert(preflightButtons[0].Attribute("Command")?.Value == "{Binding RunPreflightCheckCommand}",
                    "btnRunPreflightCheck must bind Command to RunPreflightCheckCommand.");
                Assert(preflightButtons[0].Attribute("Style")?.Value == "{StaticResource SecondaryButton}",
                    "btnRunPreflightCheck must use SecondaryButton style.");

                var processButtons = buttons.Where(b => b.Attribute("Content")?.Value == "Process Collation Change" || b.Attribute("Command")?.Value == "{Binding ProcessCommand}").ToList();
                Assert(processButtons.Count == 1, $"Expected exactly 1 'Process Collation Change' button (no duplicate action row), found {processButtons.Count}");
                Assert(processButtons[0].Attribute(xNs + "Name")?.Value == "btnProcessCollationChange",
                    "Process Collation Change button must have x:Name='btnProcessCollationChange'.");
                Assert(processButtons[0].Attribute("Style")?.Value == "{StaticResource PrimaryButton}",
                    "btnProcessCollationChange must use PrimaryButton style.");

                var opCancelButtons = buttons.Where(b => b.Attribute(xNs + "Name")?.Value == "btnCancel").ToList();
                Assert(opCancelButtons.Count == 1, $"Expected exactly 1 operation btnCancel button, found {opCancelButtons.Count}");
                Assert(opCancelButtons[0].Attribute("Command")?.Value == "{Binding CancelCommand}",
                    "btnCancel must bind Command to CancelCommand.");

                var actionPanel = preflightButtons[0].Parent;
                Assert(actionPanel != null && actionPanel.Name.LocalName == "WrapPanel" && actionPanel.Attribute("Orientation")?.Value == "Horizontal",
                    "Action buttons must share a single horizontal WrapPanel.");
                var actionRowButtonNames = actionPanel!.Elements()
                    .Where(e => e.Name.LocalName == "Button")
                    .Select(e => e.Attribute(xNs + "Name")?.Value)
                    .ToList();
                Assert(actionRowButtonNames.SequenceEqual(new[] { "btnRunPreflightCheck", "btnProcessCollationChange", "btnCancel" }),
                    $"Action row button order must be [btnRunPreflightCheck, btnProcessCollationChange, btnCancel], got [{string.Join(", ", actionRowButtonNames)}]");

                var preflightCard = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "GroupBox" && e.Attribute(xNs + "Name")?.Value == "PreflightReadinessCard");
                Assert(preflightCard != null, "MainWindow.xaml must include PreflightReadinessCard GroupBox.");
                Assert(preflightCard!.Attribute("Visibility")?.Value == "{Binding HasPreflightReport, Converter={StaticResource BooleanToVisibilityConverter}}",
                    "PreflightReadinessCard Visibility must bind to HasPreflightReport.");
                Assert(preflightCard.Attribute("Background")?.Value == "{StaticResource CardBackgroundBrush}",
                    "PreflightReadinessCard must use shared CardBackgroundBrush.");
                Assert(preflightCard.Attribute("BorderBrush")?.Value == "{StaticResource InputRestingBorderBrush}",
                    "PreflightReadinessCard must use shared InputRestingBorderBrush.");

                string cardXml = preflightCard.ToString();
                foreach (var expectedToken in new[]
                {
                    "StatusSuccessBrush",
                    "StatusErrorBrush",
                    "CardPrimaryTextBrush",
                    "CardSecondaryTextBrush",
                    "CurrentPreflightReport.SummaryMessage",
                    "CurrentPreflightReport.PassedChecks",
                    "CurrentPreflightReport.ActiveSessions",
                    "CurrentPreflightReport.SchemaDependencies",
                    "CurrentPreflightReport.MissingPermissions",
                    "CurrentPreflightReport.ValidationErrors"
                })
                {
                    Assert(cardXml.Contains(expectedToken, StringComparison.Ordinal),
                        $"PreflightReadinessCard must reference '{expectedToken}'.");
                }
            });

            RunSyncTest("MainWindowCodeBehind_Constructor_DisposesInitialXamlDataContextBeforeOverwrite", () =>
            {
                string codeBehindPath = ResolveCollationModifierFilePath("MainWindow.xaml.cs");
                Assert(System.IO.File.Exists(codeBehindPath), $"MainWindow.xaml.cs should exist at {codeBehindPath}");

                string code = System.IO.File.ReadAllText(codeBehindPath);
                int ctorIdx = code.IndexOf("public MainWindow(LoggerService? logger)", StringComparison.Ordinal);
                Assert(ctorIdx >= 0, "MainWindow.xaml.cs must define MainWindow(LoggerService? logger) constructor.");

                int initIdx = code.IndexOf("InitializeComponent();", ctorIdx, StringComparison.Ordinal);
                int disposeInitialIdx = code.IndexOf("(DataContext as IDisposable)?.Dispose();", initIdx + 1, StringComparison.Ordinal);
                int overwriteIdx = code.IndexOf("DataContext = new MainViewModel(logger: logger);", ctorIdx, StringComparison.Ordinal);
                int closedDisposeIdx = code.IndexOf("Closed +=", overwriteIdx + 1, StringComparison.Ordinal);

                Assert(initIdx > ctorIdx, "Constructor must call InitializeComponent().");
                Assert(disposeInitialIdx > initIdx && disposeInitialIdx < overwriteIdx,
                    "Constructor must dispose the XAML-instantiated DataContext after InitializeComponent() and before overwriting DataContext.");
                Assert(closedDisposeIdx > overwriteIdx,
                    "Constructor must also register Closed disposal handler for the runtime DataContext.");
            });

            await RunAsyncTest("RunPreflightCheckCommand_StandaloneExecutionAndInvalidation_UpdatesPreflightReadinessState", async () =>
            {
                var db1 = new DatabaseInfo { Name = "SalesDb", Collation = "SQL_Latin1_General_CP1_CI_AS", UserCharacterColumnCount = 12 };
                var db2 = new DatabaseInfo { Name = "ArchiveDb", Collation = "SQL_Latin1_General_CP1_CI_AS", UserCharacterColumnCount = 4 };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db1, db2 }
                };

                using var vm = new MainViewModel(mockService);
                Assert(!vm.RunPreflightCheckCommand.CanExecute(null), "RunPreflightCheckCommand must be disabled before connecting.");

                await vm.ConnectAsync();
                Assert(!vm.RunPreflightCheckCommand.CanExecute(null), "RunPreflightCheckCommand must be disabled when SelectedDatabase is null.");

                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "";
                Assert(vm.RunPreflightCheckCommand.CanExecute(null), "RunPreflightCheckCommand must be enabled once connected with a SelectedDatabase (even before entering TargetCollation).");

                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = "/var/opt/mssql/backup";
                Assert(vm.RunPreflightCheckCommand.CanExecute(null), "RunPreflightCheckCommand must remain enabled when TargetCollation and BackupDirectory are set.");

                await vm.RunPreflightCheckAsync();
                Assert(mockService.PreflightCheckCount == 1, $"Expected PreflightCheckCount == 1, got {mockService.PreflightCheckCount}");
                Assert(mockService.BackupCount == 0 && mockService.AlterCollationCount == 0,
                    "Standalone RunPreflightCheckAsync must be strictly read-only with zero backups or collation alterations.");
                Assert(mockService.LastPreflightDatabase == "SalesDb", $"Expected LastPreflightDatabase 'SalesDb', got '{mockService.LastPreflightDatabase}'");
                Assert(mockService.LastPreflightBackupDirectory == "/var/opt/mssql/backup", $"Expected LastPreflightBackupDirectory '/var/opt/mssql/backup', got '{mockService.LastPreflightBackupDirectory}'");
                Assert(mockService.LastPreflightTargetCollation == "Latin1_General_100_CI_AS", $"Expected LastPreflightTargetCollation 'Latin1_General_100_CI_AS', got '{mockService.LastPreflightTargetCollation}'");
                Assert(vm.HasPreflightReport && vm.CurrentPreflightReport != null && vm.CurrentPreflightReport.IsValid && vm.CurrentPreflightReport.PassedChecks.Count == 5,
                    "Passed pre-flight check must expose CurrentPreflightReport with HasPreflightReport == true and dynamic PassedChecks.");
                Assert(vm.CurrentPreflightReport!.PassedChecks.Any(c => c.Contains("Latin1_General_100_CI_AS", StringComparison.Ordinal)),
                    "Dynamic PassedChecks must name the verified target collation.");
                Assert(vm.CurrentPreflightReport.PassedChecks.Any(c => c.Contains("/var/opt/mssql/backup", StringComparison.Ordinal)),
                    "Dynamic PassedChecks must name the verified server backup directory.");

                // Changing TargetCollation invalidates stale pre-flight report
                vm.TargetCollation = "Latin1_General_100_BIN2";
                Assert(!vm.HasPreflightReport && vm.CurrentPreflightReport == null,
                    "Changing TargetCollation must clear stale CurrentPreflightReport.");

                // Re-run with blocking active session and verify inline report
                mockService.PreflightReportToReturn = new PreflightReport { DatabaseName = "SalesDb" };
                mockService.PreflightReportToReturn.ActiveSessions.Add(new ActiveSessionInfo { SessionId = 61, LoginName = "app_worker", HostName = "web01", Status = "running" });
                await vm.RunPreflightCheckAsync();
                Assert(vm.HasPreflightReport && vm.CurrentPreflightReport != null && vm.CurrentPreflightReport.HasBlockingConditions,
                    "Blocked pre-flight check must populate CurrentPreflightReport with HasBlockingConditions == true.");

                // Changing BackupDirectory, SelectedDatabase, or disconnecting clears report
                vm.BackupDirectory = "/var/opt/mssql/backup2";
                Assert(!vm.HasPreflightReport, "Changing BackupDirectory must clear CurrentPreflightReport.");

                mockService.PreflightReportToReturn = new PreflightReport { DatabaseName = "SalesDb" };
                await vm.RunPreflightCheckAsync();
                Assert(vm.HasPreflightReport, "Pre-flight report should repopulate.");
                vm.SelectedDatabase = vm.Databases[1];
                Assert(!vm.HasPreflightReport, "Changing SelectedDatabase must clear CurrentPreflightReport.");
            });

            await RunAsyncTest("DatabaseService_ExecuteNonQueryAsync_ForwardsCancellationToken_ToSqlCommand", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new DatabaseService(logger);
                using var connection = new SqlConnection();

                // Uncancelled token reaches SqlCommand connection check (InvalidOperationException on closed connection)
                bool threwInvalidOpWhenUncancelled = false;
                try
                {
                    await dbService.ExecuteNonQueryAsync(connection, "SELECT 1;", 3600, CancellationToken.None);
                }
                catch (InvalidOperationException)
                {
                    threwInvalidOpWhenUncancelled = true;
                }
                Assert(threwInvalidOpWhenUncancelled, "Uncancelled ExecuteNonQueryAsync on closed SqlConnection should reach SqlCommand execution.");

                // Cancelled token is forwarded to SqlCommand.ExecuteNonQueryAsync(CancellationToken), throwing OperationCanceledException immediately
                using var cts = new CancellationTokenSource();
                cts.Cancel();

                OperationCanceledException? caughtOce = null;
                try
                {
                    await dbService.ExecuteNonQueryAsync(connection, "SELECT 1;", 3600, cts.Token);
                }
                catch (OperationCanceledException oce)
                {
                    caughtOce = oce;
                }

                Assert(caughtOce != null, "ExecuteNonQueryAsync must forward cancelled token to SqlCommand.ExecuteNonQueryAsync(CancellationToken) and throw OperationCanceledException.");
            });

            await RunAsyncTest("DatabaseService_ExecuteNonQueryAsync_TranslatesSqlExceptionToOperationCanceledException_WhenTokenCancelled", async () =>
            {
                using var logger = new LoggerService();
                var simulatedSqlEx = TestableDatabaseService.CreateSimulatedSqlException("Operation cancelled by user.");

                // 1. Active cancellation + SqlException -> OperationCanceledException with InnerException attached
                var dbServiceCancelled = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true
                };
                using var cts = new CancellationTokenSource();
                dbServiceCancelled.OnExecuteCommand = (_, ct) =>
                {
                    cts.Cancel();
                    Assert(ct.IsCancellationRequested, "CancellationToken passed to command should reflect cancellation.");
                    throw simulatedSqlEx;
                };

                using var conn1 = new SqlConnection();
                OperationCanceledException? caughtCanceled = null;
                try
                {
                    await dbServiceCancelled.ExecuteNonQueryAsync(conn1, "BACKUP DATABASE [TestDB] TO DISK = @BackupFile;", 3600, cts.Token, new SqlParameter("@BackupFile", "/tmp/test.bak"));
                }
                catch (OperationCanceledException oce)
                {
                    caughtCanceled = oce;
                }

                Assert(caughtCanceled != null, "SqlException raised after cancellation must surface as OperationCanceledException.");
                Assert(ReferenceEquals(caughtCanceled!.InnerException, simulatedSqlEx), "OperationCanceledException must attach the original SqlException as InnerException.");
                Assert(caughtCanceled.CancellationToken == cts.Token, "OperationCanceledException must carry the cancelled token.");

                // 2. Non-cancelled token + SqlException -> rethrows original SqlException unwrapped
                var dbServiceUncancelled = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    OnExecuteCommand = (_, _) => throw simulatedSqlEx
                };

                using var conn2 = new SqlConnection();
                SqlException? caughtSqlEx = null;
                try
                {
                    await dbServiceUncancelled.ExecuteNonQueryAsync(conn2, "ALTER DATABASE [TestDB] COLLATE Latin1_General_100_CI_AS;", 3600, CancellationToken.None);
                }
                catch (SqlException sqlEx)
                {
                    caughtSqlEx = sqlEx;
                }

                Assert(ReferenceEquals(caughtSqlEx, simulatedSqlEx), "SqlException when token is NOT cancelled must propagate as SqlException.");
            });

            await RunAsyncTest("DatabaseService_SetDatabaseUserModeAsync_ForwardsTokenForSingleUser_AndEnforcesNoneForMultiUser", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true
                };

                using var connection = new SqlConnection();
                using var singleUserCts = new CancellationTokenSource();

                await dbService.SetDatabaseUserModeAsync(connection, "UserModeDB", "SINGLE_USER", singleUserCts.Token);
                Assert(dbService.ExecutedCommands.Count == 1, "Expected 1 command for SINGLE_USER.");
                Assert(dbService.ExecutedCommands[0].CommandText.Contains("SET SINGLE_USER WITH ROLLBACK IMMEDIATE"), "Expected SINGLE_USER statement.");
                Assert(dbService.ExecutedCommands[0].CancellationToken == singleUserCts.Token, "SINGLE_USER must forward caller CancellationToken.");
                Assert(dbService.ExecutedCommands[0].CanBeCanceled, "SINGLE_USER token must be cancelable.");

                await dbService.SetDatabaseUserModeAsync(connection, "UserModeDB", "MULTI_USER", CancellationToken.None);
                Assert(dbService.ExecutedCommands.Count == 2, "Expected 2nd command for MULTI_USER.");
                Assert(dbService.ExecutedCommands[1].CommandText.Contains("SET MULTI_USER"), "Expected MULTI_USER statement.");
                Assert(dbService.ExecutedCommands[1].CancellationToken == CancellationToken.None, "MULTI_USER recovery must use CancellationToken.None.");
                Assert(!dbService.ExecutedCommands[1].CanBeCanceled, "MULTI_USER recovery token must not be cancelable.");
            });

            await RunAsyncTest("DatabaseService_WorkflowMethods_ForwardCancellationTokens_AndKeepMultiUserUncancelable", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                // 1. BackupDatabaseAsync
                using var backupCts = new CancellationTokenSource();
                string backupPath = await dbService.BackupDatabaseAsync("WorkflowDB", "/tmp", null, backupCts.Token);
                Assert(!string.IsNullOrEmpty(backupPath), "BackupDatabaseAsync should return backup file path.");
                Assert(dbService.RecordedOpenTokens.Last() == backupCts.Token, "BackupDatabaseAsync must pass cancellationToken to OpenConnectionAsync.");
                Assert(dbService.ExecutedCommands.Count == 1, $"Expected 1 backup command, got {dbService.ExecutedCommands.Count}.");
                Assert(dbService.ExecutedCommands[0].CommandText.Contains("BACKUP DATABASE [WorkflowDB]"), "Expected BACKUP DATABASE command.");
                Assert(dbService.ExecutedCommands[0].CancellationToken == backupCts.Token, "BackupDatabaseAsync must forward cancellationToken to BACKUP DATABASE.");

                // 2. RestoreDatabaseAsync
                dbService.ExecutedCommands.Clear();
                dbService.RecordedOpenTokens.Clear();
                using var restoreCts = new CancellationTokenSource();
                await dbService.RestoreDatabaseAsync("WorkflowDB", backupPath, null, restoreCts.Token);
                Assert(dbService.RecordedOpenTokens.Single() == restoreCts.Token, "RestoreDatabaseAsync must pass cancellationToken to OpenConnectionAsync.");
                Assert(dbService.ExecutedCommands.Count == 4, $"Expected 4 restore commands, got {dbService.ExecutedCommands.Count}.");
                Assert(dbService.ExecutedCommands[0].CommandText == "USE [master];" && dbService.ExecutedCommands[0].CancellationToken == restoreCts.Token,
                    "RestoreDatabaseAsync must forward cancellationToken to USE [master].");
                Assert(dbService.ExecutedCommands[1].CommandText.Contains("SET SINGLE_USER") && dbService.ExecutedCommands[1].CancellationToken == restoreCts.Token,
                    "RestoreDatabaseAsync must forward cancellationToken to SINGLE_USER.");
                Assert(dbService.ExecutedCommands[2].CommandText.Contains("RESTORE DATABASE [WorkflowDB]") && dbService.ExecutedCommands[2].CancellationToken == restoreCts.Token,
                    "RestoreDatabaseAsync must forward cancellationToken to RESTORE DATABASE.");
                Assert(dbService.ExecutedCommands[3].CommandText.Contains("SET MULTI_USER") && dbService.ExecutedCommands[3].CancellationToken == CancellationToken.None,
                    "RestoreDatabaseAsync must execute MULTI_USER with CancellationToken.None.");

                // 3. AlterCollationAsync
                dbService.ExecutedCommands.Clear();
                dbService.RecordedOpenTokens.Clear();
                using var alterCts = new CancellationTokenSource();
                await dbService.AlterCollationAsync("WorkflowDB", "Latin1_General_100_CI_AS", alterCts.Token);
                Assert(dbService.RecordedOpenTokens.Single() == alterCts.Token, "AlterCollationAsync must pass cancellationToken to OpenConnectionAsync.");
                Assert(dbService.ExecutedCommands.Count == 3, $"Expected 3 alter commands, got {dbService.ExecutedCommands.Count}.");
                Assert(dbService.ExecutedCommands[0].CommandText.Contains("SET SINGLE_USER") && dbService.ExecutedCommands[0].CancellationToken == alterCts.Token,
                    "AlterCollationAsync must forward cancellationToken to SINGLE_USER.");
                Assert(dbService.ExecutedCommands[1].CommandText.Contains("ALTER DATABASE [WorkflowDB] COLLATE Latin1_General_100_CI_AS") && dbService.ExecutedCommands[1].CancellationToken == alterCts.Token,
                    "AlterCollationAsync must forward cancellationToken to ALTER DATABASE COLLATE.");
                Assert(dbService.ExecutedCommands[2].CommandText.Contains("SET MULTI_USER") && dbService.ExecutedCommands[2].CancellationToken == CancellationToken.None,
                    "AlterCollationAsync must execute MULTI_USER with CancellationToken.None.");

                // 4. TrySetMultiUserAsync ignores cancelled token
                dbService.ExecutedCommands.Clear();
                dbService.RecordedOpenTokens.Clear();
                using var cancelledCts = new CancellationTokenSource();
                cancelledCts.Cancel();
                await dbService.TrySetMultiUserAsync("WorkflowDB", cancelledCts.Token);
                Assert(dbService.RecordedOpenTokens.Single() == CancellationToken.None, "TrySetMultiUserAsync must open connection with CancellationToken.None.");
                Assert(dbService.ExecutedCommands.Count == 1, "TrySetMultiUserAsync must execute MULTI_USER command.");
                Assert(dbService.ExecutedCommands[0].CommandText.Contains("SET MULTI_USER") && dbService.ExecutedCommands[0].CancellationToken == CancellationToken.None,
                    "TrySetMultiUserAsync must execute MULTI_USER with CancellationToken.None.");
            });

            await RunAsyncTest("TestableDatabaseService_CancelsSimulated30SecondCommands_InUnder100Milliseconds", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                // Warm up paths so JIT overhead does not skew timing measurement
                await dbService.BackupDatabaseAsync("WarmupDB", "/tmp", null, CancellationToken.None);
                await dbService.RestoreDatabaseAsync("WarmupDB", "/tmp/warmup.bak", null, CancellationToken.None);
                await dbService.AlterCollationAsync("WarmupDB", "Latin1_General_100_CI_AS", CancellationToken.None);

                // 1. Cancel 30-second BackupDatabaseAsync after 50ms -> total latency < 100ms
                dbService.OnExecuteCommand = async (cmd, ct) =>
                {
                    if (cmd.CommandText.Contains("BACKUP DATABASE"))
                    {
                        await Task.Delay(TimeSpan.FromSeconds(30), ct);
                    }
                    return 0;
                };

                using (var cts = new CancellationTokenSource())
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    cts.CancelAfter(50);
                    bool backupCanceled = false;
                    try
                    {
                        await dbService.BackupDatabaseAsync("SlowBackupDB", "/tmp", null, cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        backupCanceled = true;
                    }
                    sw.Stop();

                    Assert(backupCanceled, "Simulated 30-second backup must throw OperationCanceledException when cancelled.");
                    Assert(sw.ElapsedMilliseconds < 100, $"Backup cancellation after 50ms must complete in under 100ms, took {sw.ElapsedMilliseconds}ms.");
                }

                // 2. Cancel 30-second AlterCollationAsync after 50ms -> total latency < 100ms and emergency MULTI_USER runs
                dbService.ExecutedCommands.Clear();
                dbService.OnExecuteCommand = async (cmd, ct) =>
                {
                    if (cmd.CommandText.Contains("COLLATE"))
                    {
                        await Task.Delay(TimeSpan.FromSeconds(30), ct);
                    }
                    return 0;
                };

                using (var cts = new CancellationTokenSource())
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    cts.CancelAfter(50);
                    bool alterCanceled = false;
                    try
                    {
                        await dbService.AlterCollationAsync("SlowAlterDB", "Latin1_General_100_CI_AS", cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        alterCanceled = true;
                    }
                    sw.Stop();

                    Assert(alterCanceled, "Simulated 30-second AlterCollationAsync must throw OperationCanceledException when cancelled.");
                    Assert(sw.ElapsedMilliseconds < 100, $"AlterCollation cancellation after 50ms must complete in under 100ms, took {sw.ElapsedMilliseconds}ms.");
                    Assert(dbService.ExecutedCommands.Any(c => c.CommandText.Contains("SET MULTI_USER") && c.CancellationToken == CancellationToken.None),
                        "Emergency MULTI_USER reset must execute with CancellationToken.None on AlterCollation cancellation.");
                }

                // 3. Cancel 30-second RestoreDatabaseAsync after 50ms -> total latency < 100ms
                dbService.ExecutedCommands.Clear();
                dbService.OnExecuteCommand = async (cmd, ct) =>
                {
                    if (cmd.CommandText.Contains("RESTORE DATABASE"))
                    {
                        await Task.Delay(TimeSpan.FromSeconds(30), ct);
                    }
                    return 0;
                };

                using (var cts = new CancellationTokenSource())
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    cts.CancelAfter(50);
                    bool restoreCanceled = false;
                    try
                    {
                        await dbService.RestoreDatabaseAsync("SlowRestoreDB", "/tmp/slow.bak", null, cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        restoreCanceled = true;
                    }
                    sw.Stop();

                    Assert(restoreCanceled, "Simulated 30-second RestoreDatabaseAsync must throw OperationCanceledException when cancelled.");
                    Assert(sw.ElapsedMilliseconds < 100, $"RestoreDatabase cancellation after 50ms must complete in under 100ms, took {sw.ElapsedMilliseconds}ms.");
                }
            });

            await RunAsyncTest("ProcessCollationChangeAsync_WithTestableDatabaseService_CancelsSlowBackup_WithoutRestore_AndUnlocksUI", async () =>
            {
                using var logger = new LoggerService();
                var backupStarted = new TaskCompletionSource<bool>();
                var dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    SimulatedPreflightReport = new PreflightReport { DatabaseName = "SlowBackupCancelDB" },
                    OnExecuteCommand = async (cmd, ct) =>
                    {
                        if (cmd.CommandText.Contains("BACKUP DATABASE"))
                        {
                            backupStarted.TrySetResult(true);
                            await Task.Delay(TimeSpan.FromSeconds(30), ct);
                        }
                        return 0;
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                var vm = new MainViewModel(dbService)
                {
                    ConfirmCollationChangeHandler = (_, _) => true
                };
                var dbInfo = new DatabaseInfo { Name = "SlowBackupCancelDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(dbInfo);
                vm.SelectedDatabase = dbInfo;
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = "/tmp";

                var processTask = vm.ProcessCollationChangeAsync();
                await backupStarted.Task;

                Assert(vm.IsBusy, "MainViewModel should hold IsBusy while backup is running.");

                var cancelSw = System.Diagnostics.Stopwatch.StartNew();
                vm.Cancel();
                await processTask;
                cancelSw.Stop();

                Assert(cancelSw.ElapsedMilliseconds < 100, $"Cancelling slow backup should unlock workflow in under 100ms, took {cancelSw.ElapsedMilliseconds}ms.");
                Assert(!vm.IsBusy, "MainViewModel.IsBusy must unlock immediately after backup cancellation.");
                Assert(!dbService.ExecutedCommands.Any(c => c.CommandText.Contains("RESTORE DATABASE")),
                    "RestoreDatabaseAsync must NOT run when backup was cancelled before completing.");
                Assert(vm.StatusMessage == "Operation cancelled by user.",
                    $"Expected StatusMessage 'Operation cancelled by user.', got '{vm.StatusMessage}'.");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_WithTestableDatabaseService_AttentionSqlExceptionDuringAlterCollation_RecoversAndSetsCancelledStatus", async () =>
            {
                using var logger = new LoggerService();
                var alterStarted = new TaskCompletionSource<bool>();
                var attentionSqlEx = TestableDatabaseService.CreateSimulatedSqlException(
                    "A severe error occurred on the current command.  The results, if any, should be discarded.");

                TestableDatabaseService? dbService = null;
                dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    SimulatedPreflightReport = new PreflightReport { DatabaseName = "AttentionCancelDB" },
                    OnExecuteCommand = async (cmd, ct) =>
                    {
                        if (cmd.CommandText.Contains("COLLATE"))
                        {
                            alterStarted.TrySetResult(true);
                            try
                            {
                                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                            }
                            catch (OperationCanceledException)
                            {
                                // Simulate SqlClient closing the cancelled session and raising an attention SqlException
                                dbService!.SimulateConnectionClosed(cmd.Connection);
                                throw attentionSqlEx;
                            }
                        }
                        return 0;
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                var vm = new MainViewModel(dbService)
                {
                    ConfirmCollationChangeHandler = (_, _) => true
                };
                var dbInfo = new DatabaseInfo { Name = "AttentionCancelDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(dbInfo);
                vm.SelectedDatabase = dbInfo;
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = "/tmp";

                var processTask = vm.ProcessCollationChangeAsync();
                await alterStarted.Task;

                vm.Cancel();
                await processTask;

                Assert(!vm.IsBusy, "MainViewModel.IsBusy must reset to false after attention-cancelled collation change.");
                Assert(!vm.HasDetailedError, $"Attention cancellation should not record an error when rollback succeeds, got DetailedError: '{vm.DetailedError}'");
                Assert(vm.StatusMessage == "Operation cancelled by user.",
                    $"Expected StatusMessage 'Operation cancelled by user.', got '{vm.StatusMessage}'.");
                Assert(dbInfo.Collation == "SQL_Latin1_General_CP1_CI_AS",
                    "In-memory database collation must remain unchanged when alteration is cancelled.");

                var restoreCommands = dbService.ExecutedCommands.Where(c => c.CommandText.Contains("RESTORE DATABASE")).ToList();
                Assert(restoreCommands.Count == 1, $"Expected 1 backup rollback RESTORE DATABASE command, got {restoreCommands.Count}.");
                Assert(restoreCommands[0].CancellationToken == CancellationToken.None,
                    "Rollback RESTORE DATABASE command must execute with CancellationToken.None.");

                var multiUserCommands = dbService.ExecutedCommands.Where(c => c.CommandText.Contains("SET MULTI_USER")).ToList();
                Assert(multiUserCommands.Count == 1, $"Expected exactly 1 MULTI_USER command during single-owner recovery, got {multiUserCommands.Count}.");
                Assert(multiUserCommands.All(c => c.CancellationToken == CancellationToken.None),
                    "All MULTI_USER commands must execute with CancellationToken.None.");
                Assert(dbService.RecordedOpenTokens.Count == 3,
                    $"Expected 3 connection opens (1 backup + 1 primary alter + 1 recovery connection after session closed), got {dbService.RecordedOpenTokens.Count}.");
                Assert(dbService.RecordedOpenTokens[2] == CancellationToken.None,
                    "Single recovery connection open must use CancellationToken.None.");
            });

            RunSyncTest("DatabaseService_BuildPreflightBatchedQuery_UsesTopWindowCountAndLeftTrimInSingleBatch", () =>
            {
                string sql = DatabaseService.BuildPreflightBatchedQuery("EnterpriseDB");
                int sampleCap = DatabaseService.MaxPreflightSampleRows;

                Assert(sql.Contains("USE [EnterpriseDB];"), "Batched preflight query must switch to escaped database context.");

                string[] catalogViews =
                {
                    "FROM sys.dm_exec_sessions",
                    "FROM sys.sql_modules",
                    "FROM sys.computed_columns",
                    "FROM sys.foreign_keys",
                    "FROM sys.check_constraints"
                };

                foreach (string viewClause in catalogViews)
                {
                    Assert(sql.Contains(viewClause, StringComparison.Ordinal), $"Preflight query must inspect '{viewClause}'.");
                }

                int topCount = CountOccurrences(sql, $"SELECT TOP ({sampleCap})");
                Assert(topCount == 5, $"Expected all 5 session/dependency queries to be capped with SELECT TOP ({sampleCap}), found {topCount}.");

                int windowTotalCount = CountOccurrences(sql, "COUNT(*) OVER () AS total_count");
                Assert(windowTotalCount == 5, $"Expected all 5 session/dependency queries to project COUNT(*) OVER () AS total_count, found {windowTotalCount}.");

                Assert(sql.Contains("LEFT(ISNULL(c.definition", StringComparison.Ordinal), "Computed column definition must be trimmed with LEFT(...) in SQL.");
                Assert(sql.Contains("LEFT(ISNULL(chk.definition", StringComparison.Ordinal), "Check constraint definition must be trimmed with LEFT(...) in SQL.");
                Assert(!sql.Contains("ISNULL(c.definition, '') AS expression", StringComparison.Ordinal), "Unbounded c.definition projection must be removed.");
                Assert(!sql.Contains("ISNULL(chk.definition, '') AS expression", StringComparison.Ordinal), "Unbounded chk.definition projection must be removed.");
            });

            await RunAsyncTest("DatabaseService_PopulatePreflightReportFromReaderAsync_RecordsExactTotalsAndCapsSamples", async () =>
            {
                using var dataSet = new System.Data.DataSet();

                // 1. Permissions
                var permTable = new System.Data.DataTable();
                permTable.Columns.Add("permission_name", typeof(string));
                permTable.Rows.Add("ALTER");
                permTable.Rows.Add("BACKUP DATABASE");
                dataSet.Tables.Add(permTable);

                // 2. Active sessions (30 rows returned, total_count = 140)
                var sessionsTable = new System.Data.DataTable();
                sessionsTable.Columns.Add("session_id", typeof(short));
                sessionsTable.Columns.Add("login_name", typeof(string));
                sessionsTable.Columns.Add("host_name", typeof(string));
                sessionsTable.Columns.Add("program_name", typeof(string));
                sessionsTable.Columns.Add("status", typeof(string));
                sessionsTable.Columns.Add("total_count", typeof(int));
                for (short i = 1; i <= 30; i++)
                {
                    sessionsTable.Rows.Add((short)(50 + i), $"app_user_{i}", $"host_{i}", "AppWorker", "running", 140);
                }
                dataSet.Tables.Add(sessionsTable);

                // 3a. Schema-bound modules (10 sample rows, total_count = 2500)
                var modulesTable = new System.Data.DataTable();
                modulesTable.Columns.Add("schema_name", typeof(string));
                modulesTable.Columns.Add("object_name", typeof(string));
                modulesTable.Columns.Add("object_type", typeof(string));
                modulesTable.Columns.Add("total_count", typeof(int));
                for (int i = 1; i <= 10; i++)
                {
                    modulesTable.Rows.Add("dbo", $"vw_Bound_{i}", "VIEW", 2500);
                }
                dataSet.Tables.Add(modulesTable);

                // 3b. Computed columns (10 sample rows, total_count = 2500)
                var computedTable = new System.Data.DataTable();
                computedTable.Columns.Add("schema_name", typeof(string));
                computedTable.Columns.Add("table_name", typeof(string));
                computedTable.Columns.Add("column_name", typeof(string));
                computedTable.Columns.Add("expression", typeof(string));
                computedTable.Columns.Add("total_count", typeof(int));
                for (int i = 1; i <= 10; i++)
                {
                    computedTable.Rows.Add("dbo", $"Orders_{i}", "NormalizedCode", "([Code]+'X')", 2500);
                }
                dataSet.Tables.Add(computedTable);

                // 3c. Foreign keys (10 sample rows, total_count = 2500)
                var fkTable = new System.Data.DataTable();
                fkTable.Columns.Add("schema_name", typeof(string));
                fkTable.Columns.Add("constraint_name", typeof(string));
                fkTable.Columns.Add("parent_table", typeof(string));
                fkTable.Columns.Add("referenced_table", typeof(string));
                fkTable.Columns.Add("total_count", typeof(int));
                for (int i = 1; i <= 10; i++)
                {
                    fkTable.Rows.Add("dbo", $"FK_Orders_Customers_{i}", "Orders", "Customers", 2500);
                }
                dataSet.Tables.Add(fkTable);

                // 3d. Check constraints (10 sample rows, total_count = 2500)
                var chkTable = new System.Data.DataTable();
                chkTable.Columns.Add("schema_name", typeof(string));
                chkTable.Columns.Add("constraint_name", typeof(string));
                chkTable.Columns.Add("table_name", typeof(string));
                chkTable.Columns.Add("expression", typeof(string));
                chkTable.Columns.Add("total_count", typeof(int));
                for (int i = 1; i <= 10; i++)
                {
                    chkTable.Rows.Add("dbo", $"CK_Orders_Status_{i}", "Orders", "([Status]<>'')", 2500);
                }
                dataSet.Tables.Add(chkTable);

                // 4. Current collation
                var collationTable = new System.Data.DataTable();
                collationTable.Columns.Add("collation_name", typeof(string));
                collationTable.Rows.Add("SQL_Latin1_General_CP1_CI_AS");
                dataSet.Tables.Add(collationTable);

                // 5. Column collation audit
                var columnScopeTable = new System.Data.DataTable();
                columnScopeTable.Columns.Add("user_character_column_count", typeof(int));
                columnScopeTable.Columns.Add("retained_column_count", typeof(int));
                columnScopeTable.Rows.Add(42, 18);
                dataSet.Tables.Add(columnScopeTable);

                var report = new PreflightReport { DatabaseName = "EnterpriseDB" };
                using var reader = dataSet.CreateDataReader();
                await DatabaseService.PopulatePreflightReportFromReaderAsync(reader, "EnterpriseDB", "Latin1_General_100_CI_AS", report);

                Assert(report.TotalActiveSessionCount == 140, $"Expected TotalActiveSessionCount 140, got {report.TotalActiveSessionCount}.");
                Assert(report.ActiveSessions.Count == DatabaseService.MaxPreflightSampleRows,
                    $"Expected sampled ActiveSessions capped at {DatabaseService.MaxPreflightSampleRows}, got {report.ActiveSessions.Count}.");
                Assert(report.TotalSchemaDependencyCount == 10000,
                    $"Expected TotalSchemaDependencyCount 10000 across all 4 dependency categories, got {report.TotalSchemaDependencyCount}.");
                Assert(report.SchemaDependencies.Count == DatabaseService.MaxPreflightSampleRows,
                    $"Expected sampled SchemaDependencies capped at {DatabaseService.MaxPreflightSampleRows}, got {report.SchemaDependencies.Count}.");
                Assert(report.UserCharacterColumnCount == 42 && report.RetainedColumnCount == 18,
                    "Expected column collation scope counts to be populated from result set 5.");
            });

            RunSyncTest("PreflightReport_GetDiagnosticSummary_CapsRenderedItemsPrintsOmittedCountsAndPreservesInMemoryTotals", () =>
            {
                var inMemoryReport = new PreflightReport { DatabaseName = "InMemoryDB" };
                inMemoryReport.ActiveSessions.Add(new ActiveSessionInfo { SessionId = 55, LoginName = "sa", HostName = "db01", ProgramName = "SSMS", Status = "sleeping" });
                inMemoryReport.SchemaDependencies.Add(new SchemaDependencyInfo { SchemaName = "dbo", ObjectName = "vw_Test", ObjectType = "Schema-Bound Object", Details = "Bound view" });
                Assert(inMemoryReport.TotalActiveSessionCount == 1, "TotalActiveSessionCount must default to ActiveSessions.Count when not explicitly set.");
                Assert(inMemoryReport.TotalSchemaDependencyCount == 1, "TotalSchemaDependencyCount must default to SchemaDependencies.Count when not explicitly set.");

                var cappedReport = new PreflightReport
                {
                    DatabaseName = "LargeSchemaDB",
                    TotalSchemaDependencyCount = 10000
                };
                for (int i = 1; i <= 60; i++)
                {
                    cappedReport.ActiveSessions.Add(new ActiveSessionInfo
                    {
                        SessionId = 100 + i,
                        LoginName = $"user_{i}",
                        HostName = $"host_{i}",
                        ProgramName = "AppService",
                        Status = "running"
                    });
                }
                for (int i = 1; i <= 80; i++)
                {
                    cappedReport.SchemaDependencies.Add(new SchemaDependencyInfo
                    {
                        SchemaName = "dbo",
                        ObjectName = $"CK_Table_{i}",
                        ObjectType = "Check Constraint",
                        Details = new string('x', 500)
                    });
                }

                Assert(cappedReport.TotalActiveSessionCount == 60, "TotalActiveSessionCount must stay >= ActiveSessions.Count.");
                Assert(cappedReport.TotalSchemaDependencyCount == 10000, "TotalSchemaDependencyCount must preserve exact SQL total.");

                string summary = cappedReport.GetDiagnosticSummary();
                Assert(summary.Contains("[Active User Sessions (60)]"), "Summary header must report exact total active sessions.");
                Assert(summary.Contains("... (35 additional active session(s) omitted)"), "Summary must report omitted active session count.");
                Assert(summary.Contains("[Schema Dependencies (10000)]"), "Summary header must report exact total schema dependencies.");
                Assert(summary.Contains("... (9975 additional schema dependency item(s) omitted)"), "Summary must report omitted schema dependency count.");

                int renderedSessionLines = summary.Split('\n').Count(l => l.TrimStart().StartsWith("- Session ID:", StringComparison.Ordinal));
                int renderedDependencyLines = summary.Split('\n').Count(l => l.TrimStart().StartsWith("- [Check Constraint]", StringComparison.Ordinal));
                Assert(renderedSessionLines == PreflightReport.MaxDiagnosticItemsPerSection,
                    $"Expected {PreflightReport.MaxDiagnosticItemsPerSection} rendered session lines, got {renderedSessionLines}.");
                Assert(renderedDependencyLines == PreflightReport.MaxDiagnosticItemsPerSection,
                    $"Expected {PreflightReport.MaxDiagnosticItemsPerSection} rendered dependency lines, got {renderedDependencyLines}.");
            });

            RunSyncTest("ErrorFormattingHelper_PreflightValidationException_SkipsLockScanAndProducesSingleLineStatusAndSingleReportCopy", () =>
            {
                var report = new PreflightReport
                {
                    DatabaseName = "LockKeywordDB",
                    TotalActiveSessionCount = 2,
                    TotalSchemaDependencyCount = 10000
                };
                report.ActiveSessions.Add(new ActiveSessionInfo { SessionId = 61, LoginName = "svc", HostName = "app01", ProgramName = "SINGLE_USER_Monitor", Status = "running" });
                report.SchemaDependencies.Add(new SchemaDependencyInfo
                {
                    SchemaName = "dbo",
                    ObjectName = "CK_LockNote",
                    ObjectType = "Check Constraint",
                    Details = "Expression mentions SINGLE_USER and emergency MULTI_USER reset failed"
                });
                report.ValidationErrors.Add("Invalid target collation format: 'Bad!'\r\nSecond line detail");

                var preflightEx = new PreflightValidationException(report);
                Assert(!preflightEx.Message.Contains("Pre-flight Validation Report for Database", StringComparison.Ordinal),
                    "PreflightValidationException constructor must not embed full GetDiagnosticSummary() into Exception.Message.");
                Assert(!ErrorFormattingHelper.IsSingleUserLockState(preflightEx),
                    "IsSingleUserLockState must skip PreflightValidationException even if report details mention SINGLE_USER.");

                var (statusText, toolTipText, detailedError) = ErrorFormattingHelper.FormatProcessError(preflightEx, backupFile: null);

                Assert(!statusText.Contains('\r') && !statusText.Contains('\n'),
                    $"StatusText must be single-line, got: '{statusText}'");
                Assert(!toolTipText.Contains('\r') && !toolTipText.Contains('\n'),
                    $"ToolTipText must be single-line, got: '{toolTipText}'");
                Assert(!statusText.Contains("WARNING: Database remains locked in SINGLE_USER mode", StringComparison.Ordinal),
                    "Preflight failure must never falsely claim the database is locked in SINGLE_USER mode.");
                Assert(statusText.Contains("2 active sessions", StringComparison.Ordinal) &&
                       statusText.Contains("10000 schema dependencies", StringComparison.Ordinal) &&
                       statusText.Contains("1 validation error", StringComparison.Ordinal),
                    $"StatusText must summarize blocking counts, got: '{statusText}'");
                Assert(statusText.Contains("Invalid target collation format: 'Bad!' Second line detail", StringComparison.Ordinal),
                    $"StatusText must include normalized single-line first validation error, got: '{statusText}'");

                int reportOccurrences = CountOccurrences(detailedError, "Pre-flight Validation Report for Database");
                Assert(reportOccurrences == 1, $"DetailedError must contain the diagnostic report once, found {reportOccurrences} copies.");
            });

            await RunAsyncTest("ProcessCollationChange_TenThousandDependencies_SingleLineStatusSingleLogAndBoundedAllocations", async () =>
            {
                CountingPreflightReport BuildLargeSampledReport()
                {
                    var r = new CountingPreflightReport
                    {
                        DatabaseName = "TenKDepsDB",
                        TargetCollation = "Latin1_General_100_CI_AS",
                        UserCharacterColumnCount = 1200,
                        RetainedColumnCount = 850,
                        TotalActiveSessionCount = 3,
                        TotalSchemaDependencyCount = 10000
                    };

                    for (int i = 1; i <= 3; i++)
                    {
                        r.ActiveSessions.Add(new ActiveSessionInfo
                        {
                            SessionId = 70 + i,
                            LoginName = $"svc_api_{i}",
                            HostName = $"web-{i}",
                            ProgramName = "OrderService",
                            Status = "sleeping"
                        });
                    }

                    string trimmedExpr = new string('A', DatabaseService.MaxPreflightDefinitionLength) + "...";
                    for (int i = 1; i <= DatabaseService.MaxPreflightSampleRows; i++)
                    {
                        r.SchemaDependencies.Add(new SchemaDependencyInfo
                        {
                            SchemaName = "dbo",
                            ObjectName = $"Orders.ComputedCol_{i}",
                            ObjectType = "Computed Column",
                            Details = $"Computed column expression: {trimmedExpr}"
                        });
                    }

                    return r;
                }

                // Warm up JIT on this code path before measuring thread allocations
                string warmupLogPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"preflight_warmup_{Guid.NewGuid():N}.log");
                try
                {
                    using var warmupLogger = new LoggerService(warmupLogPath);
                    var warmupMock = new MockDatabaseService { PreflightReportToReturn = BuildLargeSampledReport() };
                    using var warmupVm = new MainViewModel(warmupMock, warmupLogger);
                    var warmupDb = new DatabaseInfo { Name = "TenKDepsDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                    warmupVm.Databases.Add(warmupDb);
                    warmupVm.SelectedDatabase = warmupDb;
                    warmupVm.IsConnected = true;
                    warmupVm.TargetCollation = "Latin1_General_100_CI_AS";
                    warmupVm.BackupDirectory = "/tmp";
                    await warmupVm.ProcessCollationChangeAsync();
                }
                finally
                {
                    if (System.IO.File.Exists(warmupLogPath))
                    {
                        System.IO.File.Delete(warmupLogPath);
                    }
                }

                string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"preflight_10k_{Guid.NewGuid():N}.log");
                try
                {
                    CountingPreflightReport measuredReport = BuildLargeSampledReport();
                    long allocatedBytes;
                    string statusMessage;
                    string? effectiveToolTip;
                    string? detailedError;

                    using (var logger = new LoggerService(logPath))
                    {
                        var mockService = new MockDatabaseService { PreflightReportToReturn = measuredReport };
                        using var vm = new MainViewModel(mockService, logger);
                        var db = new DatabaseInfo { Name = "TenKDepsDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                        vm.Databases.Add(db);
                        vm.SelectedDatabase = db;
                        vm.IsConnected = true;
                        vm.TargetCollation = "Latin1_General_100_CI_AS";
                        vm.BackupDirectory = "/tmp";

                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();

                        long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
                        await vm.ProcessCollationChangeAsync();
                        long afterBytes = GC.GetAllocatedBytesForCurrentThread();
                        allocatedBytes = afterBytes - beforeBytes;

                        statusMessage = vm.StatusMessage;
                        effectiveToolTip = vm.EffectiveStatusToolTip;
                        detailedError = vm.DetailedError;
                    }

                    Console.WriteLine($"  [Perf] ProcessCollationChangeAsync preflight failure at 10,000 dependencies allocated {allocatedBytes:N0} bytes.");

                    Assert(measuredReport.SummaryCallCount == 1,
                        $"Expected GetDiagnosticSummary() to be called exactly once on preflight failure, got {measuredReport.SummaryCallCount}.");
                    Assert(!statusMessage.Contains('\r') && !statusMessage.Contains('\n'),
                        $"StatusMessage must stay on 1 line, got: '{statusMessage}'");
                    Assert(!string.IsNullOrEmpty(effectiveToolTip) && !effectiveToolTip!.Contains('\r') && !effectiveToolTip.Contains('\n'),
                        $"EffectiveStatusToolTip must stay on 1 line, got: '{effectiveToolTip}'");
                    Assert(statusMessage.Contains("Process failed before backup", StringComparison.Ordinal) &&
                           statusMessage.Contains("Pre-flight validation failed for database 'TenKDepsDB'", StringComparison.Ordinal) &&
                           statusMessage.Contains("3 active sessions, 10000 schema dependencies", StringComparison.Ordinal),
                        $"StatusMessage must summarize blocking counts on 1 line, got: '{statusMessage}'");

                    Assert(!string.IsNullOrEmpty(detailedError), "DetailedError must be populated on preflight failure.");
                    Assert(CountOccurrences(detailedError!, "Pre-flight Validation Report for Database") == 1,
                        "DetailedError must contain exactly 1 bounded diagnostic report copy.");
                    Assert(detailedError!.Contains("[Schema Dependencies (10000)]", StringComparison.Ordinal) &&
                           detailedError.Contains("... (9975 additional schema dependency item(s) omitted)", StringComparison.Ordinal),
                        "DetailedError must report total schema dependencies (10000) and omitted count (9975).");

                    string logContent = System.IO.File.ReadAllText(logPath);
                    Assert(CountOccurrences(logContent, "[WARN]") == 1,
                        $"Expected exactly 1 [WARN] entry in LoggerService for preflight failure, found {CountOccurrences(logContent, "[WARN]")}.");
                    Assert(CountOccurrences(logContent, "[ERROR]") == 0,
                        $"Expected 0 duplicate [ERROR] entries in LoggerService for preflight failure, found {CountOccurrences(logContent, "[ERROR]")}.");
                    Assert(CountOccurrences(logContent, "Pre-flight Validation Report for Database") == 1,
                        "LoggerService must record 1 bounded diagnostic report copy instead of 2 copies.");

                    Assert(allocatedBytes < 262_144,
                        $"Preflight failure allocations at 10,000 schema dependencies must stay below 256 KB (262,144 bytes), but allocated {allocatedBytes:N0} bytes.");
                }
                finally
                {
                    if (System.IO.File.Exists(logPath))
                    {
                        System.IO.File.Delete(logPath);
                    }
                }
            });

            RunSyncTest("SetConnectionString_Signature_ExposesOptionalTrustServerCertificateDefaultingToFalse", () =>
            {
                var obsoleteInterfaceOverload = typeof(IDatabaseService).GetMethod(
                    "SetConnectionString",
                    new[] { typeof(string), typeof(string), typeof(string), typeof(string) });
                Assert(obsoleteInterfaceOverload == null,
                    "IDatabaseService must not expose obsolete four-parameter SetConnectionString overload.");

                var obsoleteServiceOverload = typeof(DatabaseService).GetMethod(
                    "SetConnectionString",
                    new[] { typeof(string), typeof(string), typeof(string), typeof(string) });
                Assert(obsoleteServiceOverload == null,
                    "DatabaseService must not expose obsolete four-parameter SetConnectionString overload.");

                var interfaceMethod = typeof(IDatabaseService).GetMethod(
                    "SetConnectionString",
                    new[] { typeof(string), typeof(string), typeof(string), typeof(string), typeof(bool) });
                Assert(interfaceMethod != null,
                    "IDatabaseService must expose canonical five-parameter SetConnectionString method.");
                var interfaceTrustParam = interfaceMethod!.GetParameters()[4];
                Assert(interfaceTrustParam.Name == "trustServerCertificate",
                    $"Expected parameter name 'trustServerCertificate', got '{interfaceTrustParam.Name}'.");
                Assert(interfaceTrustParam.IsOptional && interfaceTrustParam.HasDefaultValue && interfaceTrustParam.DefaultValue is bool ifaceDefault && !ifaceDefault,
                    "IDatabaseService.SetConnectionString trustServerCertificate parameter must be optional and default to false.");

                var serviceMethod = typeof(DatabaseService).GetMethod(
                    "SetConnectionString",
                    new[] { typeof(string), typeof(string), typeof(string), typeof(string), typeof(bool) });
                Assert(serviceMethod != null,
                    "DatabaseService must expose canonical five-parameter SetConnectionString method.");
                var serviceTrustParam = serviceMethod!.GetParameters()[4];
                Assert(serviceTrustParam.Name == "trustServerCertificate",
                    $"Expected parameter name 'trustServerCertificate', got '{serviceTrustParam.Name}'.");
                Assert(serviceTrustParam.IsOptional && serviceTrustParam.HasDefaultValue && serviceTrustParam.DefaultValue is bool svcDefault && !svcDefault,
                    "DatabaseService.SetConnectionString trustServerCertificate parameter must be optional and default to false.");
            });

            await RunAsyncTest("DatabaseService_SetConnectionString_EnforcesMandatoryEncryptionAndCertificateValidationByDefault", async () =>
            {
                using var logger = new LoggerService();
                var connectionStringField = typeof(DatabaseService).GetField(
                    "_connectionString",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                Assert(connectionStringField != null, "DatabaseService must store _connectionString field.");

                string? capturedLiveConnString = null;
                var dbService = new TestableDatabaseService(logger)
                {
                    OnOpenConnection = (conn, _) =>
                    {
                        capturedLiveConnString = conn.ConnectionString;
                        throw new InvalidOperationException("Simulated connection probe stop.");
                    }
                };

                // 1. Default call with Windows Authentication enforces Encrypt=Mandatory and TrustServerCertificate=False
                dbService.SetConnectionString("sql-prod.corp.internal", "Windows Authentication", "", "");
                string winConnStr = (string)connectionStringField!.GetValue(dbService)!;
                var winBuilder = new SqlConnectionStringBuilder(winConnStr);
                Assert(winBuilder.DataSource == "sql-prod.corp.internal", $"Expected DataSource 'sql-prod.corp.internal', got '{winBuilder.DataSource}'.");
                Assert(winBuilder.InitialCatalog == "master", $"Expected InitialCatalog 'master', got '{winBuilder.InitialCatalog}'.");
                Assert(winBuilder.IntegratedSecurity, "Expected IntegratedSecurity=true for Windows Authentication.");
                Assert(winBuilder.Encrypt == SqlConnectionEncryptOption.Mandatory,
                    $"Expected Encrypt=Mandatory by default, got '{winBuilder.Encrypt}'.");
                Assert(!winBuilder.TrustServerCertificate,
                    "Expected TrustServerCertificate=False by default.");
                Assert(winConnStr.Contains("Encrypt=True", StringComparison.OrdinalIgnoreCase) &&
                       winConnStr.Contains("Trust Server Certificate=False", StringComparison.OrdinalIgnoreCase),
                    $"Expected serialized connection string to enforce encryption and disable TrustServerCertificate, got '{winConnStr}'.");

                try
                {
                    await dbService.GetDatabasesAsync();
                }
                catch (InvalidOperationException)
                {
                }
                Assert(!string.IsNullOrEmpty(capturedLiveConnString), "Expected SqlConnection to be passed to OpenConnectionAsync.");
                var liveBuilder = new SqlConnectionStringBuilder(capturedLiveConnString!);
                Assert(liveBuilder.Encrypt == SqlConnectionEncryptOption.Mandatory,
                    $"Expected live SqlConnection Encrypt=Mandatory, got '{liveBuilder.Encrypt}'.");
                Assert(!liveBuilder.TrustServerCertificate,
                    "Expected live SqlConnection TrustServerCertificate=False by default.");

                // 2. Default call with SQL Server Authentication also enforces Encrypt=Mandatory and TrustServerCertificate=False
                dbService.SetConnectionString("sql-prod.corp.internal", "SQL Server Authentication", "sqladmin", "S3cret!Pass");
                string sqlAuthConnStr = (string)connectionStringField.GetValue(dbService)!;
                var sqlAuthBuilder = new SqlConnectionStringBuilder(sqlAuthConnStr);
                Assert(!sqlAuthBuilder.IntegratedSecurity, "Expected IntegratedSecurity=false for SQL Server Authentication.");
                Assert(sqlAuthBuilder.UserID == "sqladmin", $"Expected UserID 'sqladmin', got '{sqlAuthBuilder.UserID}'.");
                Assert(sqlAuthBuilder.Password == "S3cret!Pass", "Expected Password to match supplied SQL credentials.");
                Assert(sqlAuthBuilder.Encrypt == SqlConnectionEncryptOption.Mandatory,
                    $"Expected Encrypt=Mandatory for SQL Server Authentication, got '{sqlAuthBuilder.Encrypt}'.");
                Assert(!sqlAuthBuilder.TrustServerCertificate,
                    "Expected TrustServerCertificate=False by default for SQL Server Authentication.");

                // 3. Explicit opt-in trustServerCertificate: true keeps Encrypt=Mandatory while setting TrustServerCertificate=True
                dbService.SetConnectionString("sql-dev.local", "Windows Authentication", "", "", trustServerCertificate: true);
                string optInConnStr = (string)connectionStringField.GetValue(dbService)!;
                var optInBuilder = new SqlConnectionStringBuilder(optInConnStr);
                Assert(optInBuilder.Encrypt == SqlConnectionEncryptOption.Mandatory,
                    $"Expected Encrypt=Mandatory when trustServerCertificate=true, got '{optInBuilder.Encrypt}'.");
                Assert(optInBuilder.TrustServerCertificate,
                    "Expected TrustServerCertificate=True when explicitly opted in.");
            });

            await RunAsyncTest("SetConnectionString_ClearsCollationCache_WhenTrustServerCertificateChanges", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger);
                dbService.SetConnectionString("ServerA", "Windows Authentication", "", "");

                await dbService.PreflightCheckAsync("TestDB", "", "SQL_Latin1_General_CP1_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 1, "Expected 1 collation fetch for initial connection.");

                // Re-applying identical default (false) preserves cache
                dbService.SetConnectionString("ServerA", "Windows Authentication", "", "", trustServerCertificate: false);
                await dbService.PreflightCheckAsync("TestDB", "", "SQL_Latin1_General_CP1_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 1, "Expected cache to be preserved when trustServerCertificate remains false.");

                // Toggling trustServerCertificate to true changes _connectionString and invalidates cache
                dbService.SetConnectionString("ServerA", "Windows Authentication", "", "", trustServerCertificate: true);
                await dbService.PreflightCheckAsync("TestDB", "", "SQL_Latin1_General_CP1_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 2,
                    $"Expected collation cache to be invalidated when trustServerCertificate changed, got {dbService.GetSupportedCollationsCallCount}.");
            });

            await RunAsyncTest("MainViewModel_ConnectAsync_UsesStrictCertificateValidationByDefault", async () =>
            {
                var mockDb = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "SampleDB", Collation = "SQL_Latin1_General_CP1_CI_AS" }
                    }
                };
                using var vm = new MainViewModel(mockDb)
                {
                    ServerName = "sql-strict.corp.internal"
                };

                await vm.ConnectAsync();

                Assert(vm.IsConnected, "Expected MainViewModel to connect successfully with mock service.");
                Assert(mockDb.LastServer == "sql-strict.corp.internal",
                    $"Expected LastServer 'sql-strict.corp.internal', got '{mockDb.LastServer}'.");
                Assert(mockDb.LastTrustServerCertificate.HasValue && mockDb.LastTrustServerCertificate.Value == false,
                    $"Expected MainViewModel.ConnectAsync to pass trustServerCertificate=false by default, got '{mockDb.LastTrustServerCertificate}'.");
            });

            RunSyncTest("DefaultConfirmCollationChange_RoutesThroughBuildConfirmationMessage_SetsLastConfirmationMessage_AndHonorsPresenter", () =>
            {
                var vm = new MainViewModel();
                string? capturedMessage = null;
                string? capturedTitle = null;
                bool presenterResult = false;

                vm.ConfirmationDialogPresenter = (msg, title) =>
                {
                    capturedMessage = msg;
                    capturedTitle = title;
                    return presenterResult;
                };

                // 1. Plural retained columns + user declines ("No")
                bool confirmedNo = vm.DefaultConfirmCollationChange("SalesInventory", "Latin1_General_100_CI_AS", 42);
                string expectedPlural = MainViewModel.BuildConfirmationMessage("SalesInventory", "Latin1_General_100_CI_AS", 42);
                Assert(!confirmedNo, "DefaultConfirmCollationChange must return false when presenter returns false (No).");
                Assert(capturedTitle == "Confirm Collation Change", $"Expected dialog title 'Confirm Collation Change', got '{capturedTitle}'.");
                Assert(capturedMessage == expectedPlural, "DefaultConfirmCollationChange must pass BuildConfirmationMessage output to presenter.");
                Assert(vm.LastConfirmationMessage == expectedPlural, "DefaultConfirmCollationChange must store BuildConfirmationMessage output in LastConfirmationMessage.");
                Assert(capturedMessage!.Contains("42 existing character columns in user tables differ from 'Latin1_General_100_CI_AS' and will retain prior collations."),
                    "Confirmation message must disclose exact retained column count and scope.");

                // 2. Singular retained column + user accepts ("Yes")
                presenterResult = true;
                bool confirmedYes = vm.DefaultConfirmCollationChange("HR_Core", "SQL_Latin1_General_CP1_CS_AS", 1);
                string expectedSingular = MainViewModel.BuildConfirmationMessage("HR_Core", "SQL_Latin1_General_CP1_CS_AS", 1);
                Assert(confirmedYes, "DefaultConfirmCollationChange must return true when presenter returns true (Yes).");
                Assert(capturedMessage == expectedSingular, "DefaultConfirmCollationChange must format singular retained column scope.");
                Assert(vm.LastConfirmationMessage == expectedSingular, "LastConfirmationMessage must update for singular retained column prompt.");
                Assert(capturedMessage!.Contains("1 existing character column in user tables differs from 'SQL_Latin1_General_CP1_CS_AS'"),
                    "Confirmation message must use singular grammar when retainedColumnCount is 1.");

                // 3. Headless net8.0 fallback (presenter == null) still populates LastConfirmationMessage and returns true
                vm.ConfirmationDialogPresenter = null;
                bool headlessDefault = vm.DefaultConfirmCollationChange("HeadlessDB", "Latin1_General_100_CI_AS", 7);
                string expectedHeadless = MainViewModel.BuildConfirmationMessage("HeadlessDB", "Latin1_General_100_CI_AS", 7);
                Assert(headlessDefault, "Headless #else branch must preserve true return value when ConfirmationDialogPresenter is null.");
                Assert(vm.LastConfirmationMessage == expectedHeadless, "Headless DefaultConfirmCollationChange must still populate LastConfirmationMessage.");
            });

            await RunAsyncTest("DefaultConfirmCollationChange_LogsError_AndFailsClosed_BeforeBackupOrSingleUser_WhenPresenterThrows", async () =>
            {
                string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"confirm_fail_closed_{Guid.NewGuid():N}.log");
                try
                {
                    using (var logger = new LoggerService(logPath))
                    {
                        var initialDb = new DatabaseInfo
                        {
                            Name = "SalesInventory",
                            Collation = "SQL_Latin1_General_CP1_CI_AS",
                            UserCharacterColumnCount = 42,
                            RetainedColumnCount = 42
                        };
                        var mockService = new MockDatabaseService
                        {
                            DatabasesToReturn = new List<DatabaseInfo> { initialDb },
                            PreflightReportToReturn = new PreflightReport
                            {
                                UserCharacterColumnCount = 42,
                                RetainedColumnCount = 42
                            }
                        };

                        using var vm = new MainViewModel(mockService, logger)
                        {
                            ConfirmationDialogPresenter = (_, _) => throw new InvalidOperationException("Simulated modal owner handle failure")
                        };

                        // 1. Direct call fails closed and logs exception
                        bool directConfirmed = vm.DefaultConfirmCollationChange("SalesInventory", "Latin1_General_100_CI_AS", 42);
                        Assert(!directConfirmed, "DefaultConfirmCollationChange must fail closed (return false) when dialog presentation throws.");
                        Assert(vm.LastConfirmationMessage == MainViewModel.BuildConfirmationMessage("SalesInventory", "Latin1_General_100_CI_AS", 42),
                            "LastConfirmationMessage must still be recorded before dialog presentation throws.");

                        string closePrompt = MainViewModel.BuildCloseWhileBusyMessage("SalesInventory");
                        bool closeConfirmed = vm.DefaultConfirmCloseWhileBusy(closePrompt);
                        Assert(!closeConfirmed, "DefaultConfirmCloseWhileBusy must also fail closed (return false) when dialog presentation throws.");
                        Assert(vm.LastCloseConfirmationMessage == closePrompt,
                            "LastCloseConfirmationMessage must be recorded before dialog presentation throws.");

                        // 2. ProcessCollationChangeAsync with default handlers aborts before BackupDatabaseAsync or AlterCollationAsync
                        await vm.LoadDatabasesAsync();
                        vm.SelectedDatabase = vm.Databases[0];
                        vm.TargetCollation = "Latin1_General_100_CI_AS";
                        vm.BackupDirectory = "/tmp";

                        await vm.ProcessCollationChangeAsync();

                        Assert(mockService.PreflightCheckCount == 1, "PreflightCheckAsync should run before confirmation.");
                        Assert(mockService.BackupCount == 0, "BackupDatabaseAsync must NOT execute when confirmation dialog throws and fails closed.");
                        Assert(mockService.AlterCollationCount == 0, "AlterCollationAsync must NOT execute or lock database in SINGLE_USER mode when confirmation fails closed.");
                        Assert(mockService.IsMultiUser, "Database must remain in MULTI_USER mode when confirmation fails closed.");
                        Assert(vm.SelectedDatabase.Collation == "SQL_Latin1_General_CP1_CI_AS", "SelectedDatabase.Collation must remain unchanged.");
                        Assert(vm.StatusMessage == "Collation change operation cancelled.",
                            $"Expected cancellation status when confirmation fails closed, got '{vm.StatusMessage}'.");
                        Assert(!vm.IsBusy, "IsBusy must reset to false after confirmation failure.");

                        logger.Flush();
                    }

                    string logContent = System.IO.File.ReadAllText(logPath);
                    Assert(logContent.Contains("[ERROR]") && logContent.Contains("Failed to display confirmation dialog for database 'SalesInventory'"),
                        "LoggerService must record an [ERROR] entry when confirmation dialog presentation throws.");
                    Assert(logContent.Contains("Failed to display window close confirmation dialog"),
                        "LoggerService must record an [ERROR] entry when close confirmation dialog presentation throws.");
                    Assert(logContent.Contains("Simulated modal owner handle failure"),
                        "Logged confirmation error must include the thrown exception message.");
                }
                finally
                {
                    if (System.IO.File.Exists(logPath))
                    {
                        System.IO.File.Delete(logPath);
                    }
                }
            });

            RunSyncTest("WpfModalDialogs_SourceVerification_ScopeFailClosedLoadedOwnerAndNoDefaults", () =>
            {
                string vmCode = System.IO.File.ReadAllText(ResolveCollationModifierFilePath(System.IO.Path.Combine("ViewModels", "MainViewModel.cs")));
                string mainWindowCs = System.IO.File.ReadAllText(ResolveCollationModifierFilePath("MainWindow.xaml.cs"));
                string errorDetailsCs = System.IO.File.ReadAllText(ResolveCollationModifierFilePath("ErrorDetailsWindow.xaml.cs"));

                // 1. MainWindow.xaml.cs relies on default confirmation handler
                Assert(!mainWindowCs.Contains("ConfirmCollationChangeHandler") && !mainWindowCs.Contains("ConfirmCollationChangeWithScopeHandler"),
                    "MainWindow.xaml.cs uses MainViewModel default confirmation handler.");

                // 2. DefaultConfirmCollationChange routes through BuildConfirmationMessage, sets LastConfirmationMessage, binds owner with fallback, defaults to No, and fails closed
                int confirmIdx = vmCode.IndexOf("internal bool DefaultConfirmCollationChange(string databaseName, string targetCollation, int retainedColumnCount)", StringComparison.Ordinal);
                Assert(confirmIdx >= 0, "MainViewModel.cs must declare DefaultConfirmCollationChange(string, string, int).");
                int nextMemberIdx = vmCode.IndexOf("public bool CanCloseWindow()", confirmIdx, StringComparison.Ordinal);
                string confirmBody = nextMemberIdx > confirmIdx ? vmCode.Substring(confirmIdx, nextMemberIdx - confirmIdx) : vmCode.Substring(confirmIdx);

                Assert(confirmBody.Contains("BuildConfirmationMessage(databaseName, targetCollation, retainedColumnCount)"),
                    "DefaultConfirmCollationChange must call BuildConfirmationMessage with retainedColumnCount.");
                Assert(confirmBody.Contains("LastConfirmationMessage = message;"),
                    "DefaultConfirmCollationChange must set LastConfirmationMessage.");
                Assert(confirmBody.Contains("App.ResolveLoadedOwnerWindow()"),
                    "DefaultConfirmCollationChange must resolve loaded owner window via App.ResolveLoadedOwnerWindow().");
                Assert(confirmBody.Contains("System.Windows.MessageBoxResult.No"),
                    "DefaultConfirmCollationChange must default focus to MessageBoxResult.No.");
                Assert(confirmBody.Contains("_logger.LogError") && confirmBody.Contains("return false;"),
                    "DefaultConfirmCollationChange catch block must log via _logger.LogError and return false.");

                int catchIdx = confirmBody.IndexOf("catch", StringComparison.Ordinal);
                Assert(catchIdx >= 0, "DefaultConfirmCollationChange must contain a catch block.");
                string catchSlice = confirmBody.Substring(catchIdx);
                Assert(!catchSlice.Contains("return true;"),
                    "DefaultConfirmCollationChange catch block must never fail open with return true.");

                // 3. DefaultShowErrorDetails resolves loaded owner (excluding new ErrorDetailsWindow) and binds fallback MessageBox owner safely
                int errorIdx = vmCode.IndexOf("private void DefaultShowErrorDetails(string errorDetails)", StringComparison.Ordinal);
                Assert(errorIdx >= 0, "MainViewModel.cs must declare DefaultShowErrorDetails.");
                int openLogIdx = vmCode.IndexOf("public void OpenLogFile()", errorIdx, StringComparison.Ordinal);
                string errorBody = openLogIdx > errorIdx ? vmCode.Substring(errorIdx, openLogIdx - errorIdx) : vmCode.Substring(errorIdx);

                Assert(errorBody.Contains("App.ResolveLoadedOwnerWindow(window)"),
                    "DefaultShowErrorDetails must resolve a loaded owner window excluding the newly created ErrorDetailsWindow.");
                Assert(errorBody.Contains("if (owner != null)") && errorBody.Contains("window.Owner = owner;"),
                    "DefaultShowErrorDetails must guard window.Owner assignment on resolved loaded owner != null.");
                Assert(errorBody.Contains("var fallbackOwner = App.ResolveLoadedOwnerWindow();") &&
                       errorBody.Contains("MessageBox.Show(fallbackOwner, errorDetails") &&
                       errorBody.Contains("MessageBox.Show(errorDetails"),
                    "DefaultShowErrorDetails catch block must pass fallbackOwner when loaded and fall back to ownerless MessageBox.Show.");

                // 4. ErrorDetailsWindow.xaml.cs passes 'this' as owner when IsLoaded is true and falls back when unloaded
                Assert(errorDetailsCs.Contains("if (IsLoaded)") &&
                       errorDetailsCs.Contains("MessageBox.Show(this,") &&
                       errorDetailsCs.Contains("MessageBox.Show(errorMessage,"),
                    "ErrorDetailsWindow.BtnCopy_Click must pass 'this' when IsLoaded is true and fall back to ownerless MessageBox.Show otherwise.");
            });

            RunSyncTest("RunPreflightCheckCommand_CanExecute_EnabledWhenConnectedIdleAndDatabaseSelected", () =>
            {
                var mockService = new MockDatabaseService();
                var vm = new MainViewModel(mockService);
                var db = new DatabaseInfo { Name = "AuditDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(db);

                // Disconnected -> disabled
                Assert(!vm.RunPreflightCheckCommand.CanExecute(null), "RunPreflightCheckCommand should be disabled when disconnected.");

                // Connected, idle, no database selected -> disabled
                vm.IsConnected = true;
                Assert(!vm.RunPreflightCheckCommand.CanExecute(null), "RunPreflightCheckCommand should be disabled when no database is selected.");

                // Connected, idle, database selected, empty TargetCollation -> enabled
                vm.SelectedDatabase = db;
                vm.TargetCollation = string.Empty;
                Assert(vm.RunPreflightCheckCommand.CanExecute(null), "RunPreflightCheckCommand must be enabled when connected, idle, and a database is selected (even with empty TargetCollation).");
                Assert(!vm.ProcessCommand.CanExecute(null), "ProcessCommand must still require TargetCollation.");

                // Busy -> disabled
                vm.IsBusy = true;
                Assert(!vm.RunPreflightCheckCommand.CanExecute(null), "RunPreflightCheckCommand must be disabled while IsBusy is true.");

                // Back to idle -> enabled
                vm.IsBusy = false;
                Assert(vm.RunPreflightCheckCommand.CanExecute(null), "RunPreflightCheckCommand must re-enable when IsBusy returns to false.");
            });

            await RunAsyncTest("RunPreflightCheckAsync_PassedCheck_UpdatesCurrentPreflightReport_WithZeroBackupsOrAlterations", async () =>
            {
                var db = new DatabaseInfo { Name = "ReadyDB", Collation = "SQL_Latin1_General_CP1_CI_AS", UserCharacterColumnCount = 6 };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db },
                    PreflightReportToReturn = new PreflightReport
                    {
                        DatabaseName = "ReadyDB",
                        UserCharacterColumnCount = 6,
                        RetainedColumnCount = 6
                    }
                };

                var vm = new MainViewModel(mockService);
                bool confirmPrompted = false;
                vm.ConfirmCollationChangeHandler = (d, c) =>
                {
                    confirmPrompted = true;
                    return true;
                };
                vm.ConfirmCollationChangeWithScopeHandler = (d, c, r, m) =>
                {
                    confirmPrompted = true;
                    return true;
                };

                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.BackupDirectory = @"C:\SQLBackups";
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                await vm.RunPreflightCheckAsync();

                Assert(mockService.PreflightCheckCount == 1, $"Expected PreflightCheckAsync to be called once, got {mockService.PreflightCheckCount}");
                Assert(mockService.BackupCount == 0, "Standalone pre-flight check must NOT call BackupDatabaseAsync.");
                Assert(mockService.AlterCollationCount == 0, "Standalone pre-flight check must NOT call AlterCollationAsync.");
                Assert(mockService.RestoreCount == 0, "Standalone pre-flight check must NOT call RestoreDatabaseAsync.");
                Assert(!confirmPrompted, "Standalone pre-flight check must NOT invoke confirmation handlers.");
                Assert(vm.CurrentPreflightReport != null, "CurrentPreflightReport must be populated.");
                Assert(vm.HasPreflightReport, "HasPreflightReport must be true.");
                Assert(vm.CurrentPreflightReport!.IsValid, "CurrentPreflightReport.IsValid must be true.");
                Assert(vm.PreflightStatusText == "PASSED", $"Expected PreflightStatusText 'PASSED', got '{vm.PreflightStatusText}'");
                Assert(vm.CurrentPreflightReport.StatusBadgeText == "PASSED", $"Expected StatusBadgeText 'PASSED', got '{vm.CurrentPreflightReport.StatusBadgeText}'");
                Assert(vm.CurrentPreflightReport.PassedChecks.Count >= 4, "PassedChecks should list verified readiness items.");
                Assert(!vm.HasDetailedError, "HasDetailedError must be false when pre-flight check passes.");
                Assert(vm.StatusMessage == "Pre-flight check passed for 'ReadyDB'. Ready for collation change.",
                    $"Unexpected StatusMessage: '{vm.StatusMessage}'");
            });

            await RunAsyncTest("RunPreflightCheckAsync_BlockedCheck_PopulatesCategorizedBlockers_AndPlainLanguageDetailsWithoutStackTrace", async () =>
            {
                var db = new DatabaseInfo { Name = "BlockedAuditDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var blockedReport = new PreflightReport
                {
                    DatabaseName = "BlockedAuditDB",
                    ActiveSessions = new List<ActiveSessionInfo>
                    {
                        new ActiveSessionInfo { SessionId = 71, LoginName = "etl_worker", HostName = "ETL01", ProgramName = "SqlJob", Status = "running" }
                    },
                    SchemaDependencies = new List<SchemaDependencyInfo>
                    {
                        new SchemaDependencyInfo { SchemaName = "dbo", ObjectName = "vw_Summary", ObjectType = "Schema-Bound Object", Details = "Definition is schema-bound (VIEW)." }
                    },
                    MissingPermissions = new List<string> { "User does not have BACKUP DATABASE permission on the database." },
                    ValidationErrors = new List<string> { "Target collation 'Unknown_Col' is not supported by SQL Server." }
                };

                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db },
                    PreflightReportToReturn = blockedReport
                };

                var vm = new MainViewModel(mockService);
                string? capturedDetails = null;
                vm.ShowErrorDetailsHandler = details => capturedDetails = details;

                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];

                await vm.RunPreflightCheckAsync();

                Assert(mockService.BackupCount == 0, "Blocked standalone pre-flight check must NOT call BackupDatabaseAsync.");
                Assert(mockService.AlterCollationCount == 0, "Blocked standalone pre-flight check must NOT call AlterCollationAsync.");
                Assert(vm.CurrentPreflightReport != null && vm.CurrentPreflightReport.HasBlockingConditions, "CurrentPreflightReport must indicate blocking conditions.");
                Assert(vm.PreflightStatusText == "BLOCKED", $"Expected PreflightStatusText 'BLOCKED', got '{vm.PreflightStatusText}'");
                Assert(vm.CurrentPreflightReport!.ActiveSessions[0].DisplaySummary.Contains("Session ID: 71"), "ActiveSessionInfo.DisplaySummary must format session details.");
                Assert(vm.CurrentPreflightReport.SchemaDependencies[0].DisplaySummary.Contains("[Schema-Bound Object] dbo.vw_Summary"), "SchemaDependencyInfo.DisplaySummary must format schema object details.");
                Assert(vm.HasDetailedError, "HasDetailedError must be true after blocked pre-flight check.");
                Assert(vm.ShowErrorDetailsCommand.CanExecute(null), "ShowErrorDetailsCommand must be executable after blocked pre-flight check.");

                vm.ShowErrorDetailsCommand.Execute(null);
                Assert(capturedDetails != null, "Details handler must receive diagnostic report text.");
                Assert(capturedDetails!.Contains("Pre-flight Validation Report for Database 'BlockedAuditDB'"), "Details must contain PreflightReport header.");
                Assert(capturedDetails.Contains("[Active User Sessions (1)]"), "Details must contain Active User Sessions group.");
                Assert(capturedDetails.Contains("[Schema Dependencies (1)]"), "Details must contain Schema Dependencies group.");
                Assert(capturedDetails.Contains("[Missing Permissions (1)]"), "Details must contain Missing Permissions group.");
                Assert(capturedDetails.Contains("[Validation Errors (1)]"), "Details must contain Validation Errors group.");
                Assert(!capturedDetails.Contains("Error Type:"), $"Details must NOT contain 'Error Type:', got:\n{capturedDetails}");
                Assert(!capturedDetails.Contains("Stack Trace:"), $"Details must NOT contain 'Stack Trace:', got:\n{capturedDetails}");
                Assert(!capturedDetails.Contains("PreflightValidationException"), $"Details must NOT contain exception class name, got:\n{capturedDetails}");
            });

            await RunAsyncTest("RunPreflightCheckAsync_SupportsCancellation_WithoutBackupOrMultiUserReset", async () =>
            {
                var preflightStarted = new TaskCompletionSource<bool>();
                var db = new DatabaseInfo { Name = "CancelPreflightDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db },
                    OnPreflightCheck = async token =>
                    {
                        preflightStarted.SetResult(true);
                        var tcs = new TaskCompletionSource<bool>();
                        using var reg = token.Register(() => tcs.TrySetCanceled());
                        await tcs.Task;
                    }
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];

                var checkTask = vm.RunPreflightCheckAsync();
                await preflightStarted.Task;

                Assert(vm.IsBusy, "ViewModel should be busy during standalone pre-flight check.");
                Assert(vm.CancelCommand.CanExecute(null), "CancelCommand should be enabled during standalone pre-flight check.");

                vm.CancelCommand.Execute(null);
                await checkTask;

                Assert(!vm.IsBusy, "ViewModel IsBusy must reset to false after cancellation.");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Expected 'Operation cancelled by user.', got '{vm.StatusMessage}'");
                Assert(vm.CurrentPreflightReport == null, "CurrentPreflightReport should remain null when check is cancelled.");
                Assert(mockService.BackupCount == 0, "BackupDatabaseAsync must NOT be called.");
                Assert(mockService.RestoreCount == 0, "RestoreDatabaseAsync must NOT be called.");
                Assert(mockService.TrySetMultiUserCount == 0, "TrySetMultiUserAsync must NOT be called during read-only pre-flight cancellation.");

                // Also verify DatabaseService.PreflightCheckAsync propagates pre-cancelled CancellationToken
                using var logger = new LoggerService();
                var realService = new DatabaseService(logger);
                using var cancelledCts = new CancellationTokenSource();
                cancelledCts.Cancel();
                bool threwCanceled = false;
                try
                {
                    await realService.PreflightCheckAsync("CancelPreflightDB", "", "", cancelledCts.Token);
                }
                catch (OperationCanceledException)
                {
                    threwCanceled = true;
                }
                Assert(threwCanceled, "DatabaseService.PreflightCheckAsync must throw OperationCanceledException when token is cancelled.");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_WhenBlocked_SkipsConfirmationHandler_AndShowsInlineBlockersWithoutStackTrace", async () =>
            {
                var db = new DatabaseInfo { Name = "BlockedProcessDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db },
                    PreflightReportToReturn = new PreflightReport
                    {
                        DatabaseName = "BlockedProcessDB",
                        ActiveSessions = new List<ActiveSessionInfo>
                        {
                            new ActiveSessionInfo { SessionId = 88, LoginName = "svc_api", HostName = "API02", ProgramName = "WebApp", Status = "sleeping" }
                        }
                    }
                };

                var vm = new MainViewModel(mockService);
                int confirmCallCount = 0;
                vm.ConfirmCollationChangeHandler = (dbName, col) =>
                {
                    confirmCallCount++;
                    return true;
                };
                string? capturedDetails = null;
                vm.ShowErrorDetailsHandler = details => capturedDetails = details;

                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                await vm.ProcessCollationChangeAsync();

                Assert(confirmCallCount == 0, $"ConfirmCollationChangeHandler must NOT be called when pre-flight has blocking conditions (called {confirmCallCount} times).");
                Assert(mockService.BackupCount == 0, "BackupDatabaseAsync must NOT be called when blocked.");
                Assert(mockService.AlterCollationCount == 0, "AlterCollationAsync must NOT be called when blocked.");
                Assert(vm.CurrentPreflightReport != null && vm.CurrentPreflightReport.HasBlockingConditions, "CurrentPreflightReport must contain blocking report for inline card.");
                Assert(vm.PreflightStatusText == "BLOCKED", $"Expected PreflightStatusText 'BLOCKED', got '{vm.PreflightStatusText}'");

                vm.ShowErrorDetailsCommand.Execute(null);
                Assert(capturedDetails != null && capturedDetails.Contains("Pre-flight Validation Report for Database 'BlockedProcessDB'"),
                    $"Expected PreflightReport diagnostic text in Details..., got:\n{capturedDetails}");
                Assert(!capturedDetails!.Contains("Error Type:"), $"Details... must NOT contain 'Error Type:', got:\n{capturedDetails}");
                Assert(!capturedDetails.Contains("Stack Trace:"), $"Details... must NOT contain 'Stack Trace:', got:\n{capturedDetails}");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_WhenValid_SetsInlineCardPassed_PromptsConfirmationOnce_BeforeBackupAndAlter", async () =>
            {
                var db = new DatabaseInfo { Name = "ValidOrderDB", Collation = "SQL_Latin1_General_CP1_CI_AS", UserCharacterColumnCount = 4 };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db },
                    PreflightReportToReturn = new PreflightReport
                    {
                        DatabaseName = "ValidOrderDB",
                        UserCharacterColumnCount = 4,
                        RetainedColumnCount = 4
                    }
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                // 1. User declines SINGLE_USER confirmation after pre-flight passes
                int declineConfirmCalls = 0;
                string? statusDuringDeclinePrompt = null;
                vm.ConfirmCollationChangeHandler = (dbName, col) =>
                {
                    declineConfirmCalls++;
                    statusDuringDeclinePrompt = vm.PreflightStatusText;
                    Assert(vm.CurrentPreflightReport != null && vm.CurrentPreflightReport.IsValid,
                        "CurrentPreflightReport must already be set to valid/PASSED before SINGLE_USER confirmation is requested.");
                    Assert(mockService.BackupCount == 0 && mockService.AlterCollationCount == 0,
                        "No backup or collation change may run before SINGLE_USER confirmation.");
                    return false;
                };

                await vm.ProcessCollationChangeAsync();

                Assert(declineConfirmCalls == 1, $"Expected confirmation prompt once, got {declineConfirmCalls}");
                Assert(statusDuringDeclinePrompt == "PASSED", $"Expected inline status 'PASSED' during prompt, got '{statusDuringDeclinePrompt}'");
                Assert(mockService.BackupCount == 0, "Backup must not run when user declines confirmation.");
                Assert(mockService.AlterCollationCount == 0, "AlterCollation must not run when user declines confirmation.");
                Assert(vm.StatusMessage == "Collation change operation cancelled.", $"Expected cancellation status, got '{vm.StatusMessage}'");
                Assert(vm.PreflightStatusText == "PASSED", "PASSED readiness card should remain visible when user declines SINGLE_USER prompt.");

                // 2. User accepts SINGLE_USER confirmation -> backup and collation change proceed with single prompt
                int acceptConfirmCalls = 0;
                vm.ConfirmCollationChangeHandler = (dbName, col) =>
                {
                    acceptConfirmCalls++;
                    Assert(vm.CurrentPreflightReport != null && vm.CurrentPreflightReport.IsValid && vm.PreflightStatusText == "PASSED",
                        "Inline card must be PASSED when confirmation prompt is displayed.");
                    Assert(mockService.BackupCount == 0 && mockService.AlterCollationCount == 0,
                        "Backup and alteration must occur strictly after confirmation.");
                    return true;
                };

                await vm.ProcessCollationChangeAsync();

                Assert(acceptConfirmCalls == 1, $"Expected confirmation prompt exactly once on valid run, got {acceptConfirmCalls}");
                Assert(mockService.BackupCount == 1, "BackupDatabaseAsync must run once after confirmation.");
                Assert(mockService.AlterCollationCount == 1, "AlterCollationAsync must run once after confirmation.");
                string expectedSuccess = MainViewModel.BuildCompletionStatusMessage("Latin1_General_100_CI_AS", 4);
                Assert(vm.StatusMessage == expectedSuccess, $"Expected success message '{expectedSuccess}', got '{vm.StatusMessage}'");
            });

            await RunAsyncTest("CurrentPreflightReport_ClearsImmediately_WhenInputsOrConnectionStateChange", async () =>
            {
                var db1 = new DatabaseInfo { Name = "DB_One", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var db2 = new DatabaseInfo { Name = "DB_Two", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db1, db2 },
                    PreflightReportToReturn = new PreflightReport { DatabaseName = "DB_One" }
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = @"C:\BackupsA";

                var notifiedProps = new List<string>();
                vm.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != null) notifiedProps.Add(e.PropertyName);
                };

                // 1. Changing SelectedDatabase clears CurrentPreflightReport
                await vm.RunPreflightCheckAsync();
                Assert(vm.CurrentPreflightReport != null && vm.HasPreflightReport, "Precondition: report populated.");
                notifiedProps.Clear();
                vm.SelectedDatabase = vm.Databases[1];
                Assert(vm.CurrentPreflightReport == null && !vm.HasPreflightReport && vm.PreflightStatusText == string.Empty,
                    "Changing SelectedDatabase must clear CurrentPreflightReport immediately.");
                Assert(notifiedProps.Contains(nameof(MainViewModel.CurrentPreflightReport)) && notifiedProps.Contains(nameof(MainViewModel.HasPreflightReport)),
                    "Clearing CurrentPreflightReport must raise PropertyChanged notifications.");

                // 2. Changing TargetCollation clears CurrentPreflightReport
                await vm.RunPreflightCheckAsync();
                Assert(vm.CurrentPreflightReport != null, "Precondition: report populated before TargetCollation change.");
                vm.TargetCollation = "Japanese_CI_AS";
                Assert(vm.CurrentPreflightReport == null && !vm.HasPreflightReport,
                    "Changing TargetCollation must clear CurrentPreflightReport immediately.");

                // 3. Changing BackupDirectory clears CurrentPreflightReport
                await vm.RunPreflightCheckAsync();
                Assert(vm.CurrentPreflightReport != null, "Precondition: report populated before BackupDirectory change.");
                vm.BackupDirectory = @"D:\BackupsB";
                Assert(vm.CurrentPreflightReport == null && !vm.HasPreflightReport,
                    "Changing BackupDirectory must clear CurrentPreflightReport immediately.");

                // 4. Changing IsConnected (Disconnect) clears CurrentPreflightReport
                await vm.RunPreflightCheckAsync();
                Assert(vm.CurrentPreflightReport != null, "Precondition: report populated before Disconnect.");
                vm.IsConnected = false;
                Assert(vm.CurrentPreflightReport == null && !vm.HasPreflightReport,
                    "Changing IsConnected must clear CurrentPreflightReport immediately.");
            });

            RunSyncTest("ErrorFormattingHelper_GetDetailedErrorText_OmitsExceptionTypeAndStackTraceForPreflightBlockers", () =>
            {
                var report = new PreflightReport
                {
                    DatabaseName = "PlainTextDB",
                    MissingPermissions = new List<string> { "User does not have ALTER permission on the database." }
                };

                Exception caughtPreflightEx;
                try
                {
                    throw new CollationModifier.Exceptions.PreflightValidationException(report);
                }
                catch (Exception ex)
                {
                    caughtPreflightEx = ex;
                }

                Assert(!string.IsNullOrWhiteSpace(caughtPreflightEx.StackTrace), "Thrown exception should have a real CLR stack trace.");

                string formatted = ErrorFormattingHelper.GetDetailedErrorText(caughtPreflightEx);
                Assert(formatted == report.GetDiagnosticSummary().TrimEnd(),
                    $"Expected exact plain-language PreflightReport summary, got:\n{formatted}");
                Assert(!formatted.Contains("Error Type:"), "Preflight formatted error must NOT contain 'Error Type:'.");
                Assert(!formatted.Contains("Stack Trace:"), "Preflight formatted error must NOT contain 'Stack Trace:'.");
                Assert(!formatted.Contains("PreflightValidationException"), "Preflight formatted error must NOT contain exception type name.");

                // Non-preflight exceptions still include full diagnostic metadata
                Exception caughtRuntimeEx;
                try
                {
                    throw new InvalidOperationException("Unexpected I/O failure");
                }
                catch (Exception ex)
                {
                    caughtRuntimeEx = ex;
                }

                string runtimeFormatted = ErrorFormattingHelper.GetDetailedErrorText(caughtRuntimeEx);
                Assert(runtimeFormatted.Contains("Error Type: System.InvalidOperationException"), "Standard runtime exception should retain Error Type.");
                Assert(runtimeFormatted.Contains("Stack Trace:"), "Standard runtime exception should retain Stack Trace.");
            });

            RunSyncTest("MainWindowXaml_PreflightButtonAndInlineCard_WcagAccessibilityAndScrollViewer_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                Assert(System.IO.File.Exists(mainWindowXamlPath), $"MainWindow.xaml should exist at {mainWindowXamlPath}");

                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");
                Assert(System.IO.File.Exists(appXamlPath), $"App.xaml should exist at {appXamlPath}");

                string mainContent = System.IO.File.ReadAllText(mainWindowXamlPath);
                string appContent = System.IO.File.ReadAllText(appXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(mainContent);
                var xName = System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");

                // 1. Verify Operations panel is wrapped in OperationsScrollViewer
                var scrollViewer = doc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "ScrollViewer" && e.Attribute(xName)?.Value == "OperationsScrollViewer");
                Assert(scrollViewer != null, "MainWindow.xaml must wrap Database Operations in OperationsScrollViewer.");
                var opsStack = scrollViewer!.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "StackPanel" && e.Attribute("AutomationProperties.Name")?.Value == "Database Operations");
                Assert(opsStack != null, "OperationsScrollViewer must wrap the 'Database Operations' StackPanel.");

                // 2. Verify single action bar with btnRunPreflightCheck, btnProcessCollationChange, and single btnCancel (>= 36 DIP)
                var cancelButtons = doc.Descendants().Where(e => e.Name.LocalName == "Button" && e.Attribute(xName)?.Value == "btnCancel").ToList();
                Assert(cancelButtons.Count == 1, $"Expected exactly 1 btnCancel in MainWindow.xaml, found {cancelButtons.Count}.");

                var btnPreflight = doc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Button" && e.Attribute(xName)?.Value == "btnRunPreflightCheck");
                Assert(btnPreflight != null, "MainWindow.xaml must declare btnRunPreflightCheck Button.");
                Assert(btnPreflight!.Attribute("Content")?.Value == "Run Pre-flight Check", "Button Content must be 'Run Pre-flight Check'.");
                Assert(btnPreflight.Attribute("Command")?.Value == "{Binding RunPreflightCheckCommand}", "Button must bind Command to RunPreflightCheckCommand.");
                Assert(btnPreflight.Attribute("Style")?.Value == "{StaticResource SecondaryButton}", "Button must use SecondaryButton style.");
                Assert(btnPreflight.Attribute("AutomationProperties.Name")?.Value == "Run Pre-flight Check", "Button must set AutomationProperties.Name='Run Pre-flight Check'.");
                double minHeight = double.TryParse(btnPreflight.Attribute("MinHeight")?.Value, out var mh) ? mh : 0;
                Assert(minHeight >= 36.0, $"btnRunPreflightCheck MinHeight ({minHeight}) must be at least 36 DIP.");

                // 3. Verify Inline Pre-flight Readiness Card and WCAG 2.2 attributes
                var card = scrollViewer.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "GroupBox" && e.Attribute(xName)?.Value == "PreflightReadinessCard");
                Assert(card != null, "OperationsScrollViewer must contain PreflightReadinessCard GroupBox.");
                Assert(card!.Attribute("Style")?.Value == "{StaticResource CardContainerGroupBox}",
                    "PreflightReadinessCard must use CardContainerGroupBox style.");
                Assert(card.Attribute("AutomationProperties.LabeledBy")?.Value == "{Binding ElementName=PreflightCardTitle}",
                    "PreflightReadinessCard must set AutomationProperties.LabeledBy to PreflightCardTitle.");
                var cardTitle = card.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Label" && e.Attribute(xName)?.Value == "PreflightCardTitle");
                Assert(cardTitle != null && cardTitle.Attribute("AutomationProperties.HeadingLevel")?.Value == "Level2",
                    "PreflightCardTitle inside PreflightReadinessCard must set AutomationProperties.HeadingLevel='Level2'.");
                Assert(card.Attribute("AutomationProperties.LiveSetting")?.Value == "Polite",
                    "PreflightReadinessCard must set AutomationProperties.LiveSetting='Polite'.");
                Assert(card.Attribute("BorderBrush")?.Value == "{StaticResource InputRestingBorderBrush}",
                    "PreflightReadinessCard must use InputRestingBorderBrush (#64748B, >= 3.0:1 border contrast).");
                Assert(card.Attribute("Visibility")?.Value.Contains("HasPreflightReport") == true,
                    "PreflightReadinessCard Visibility must bind to HasPreflightReport.");

                // 4. Verify StatusBadgeText, SummaryMessage, PassedChecks, and grouped blocker list bindings
                string cardXml = card.ToString();
                Assert(cardXml.Contains("CurrentPreflightReport.StatusBadgeText"), "Card must bind StatusBadgeText.");
                Assert(cardXml.Contains("PASSED") && cardXml.Contains("BLOCKED"), "Inline readiness card must configure PASSED and BLOCKED status announcements.");
                Assert(cardXml.Contains("CurrentPreflightReport.SummaryMessage"), "Card must bind SummaryMessage.");
                Assert(cardXml.Contains("CurrentPreflightReport.PassedChecks"), "Card must bind PassedChecks.");
                Assert(cardXml.Contains("CurrentPreflightReport.ActiveSessions"), "Card must bind ActiveSessions blocker group.");
                Assert(cardXml.Contains("CurrentPreflightReport.SchemaDependencies"), "Card must bind SchemaDependencies blocker group.");
                Assert(cardXml.Contains("CurrentPreflightReport.MissingPermissions"), "Card must bind MissingPermissions blocker group.");
                Assert(cardXml.Contains("CurrentPreflightReport.ValidationErrors"), "Card must bind ValidationErrors blocker group.");

                // 5. Verify StatusSuccessBrush (#047857) and StatusErrorBrush (#B91C1C) in App.xaml meet >= 4.5:1 contrast
                Assert(appContent.Contains("x:Key=\"StatusSuccessBrush\" Color=\"#047857\""),
                    "App.xaml must declare StatusSuccessBrush with #047857.");
                Assert(appContent.Contains("x:Key=\"StatusErrorBrush\" Color=\"#B91C1C\""),
                    "App.xaml must declare StatusErrorBrush with #B91C1C.");
                double errR = 185.0 / 255.0, errG = 28.0 / 255.0, errB = 28.0 / 255.0;
                double errRLin = errR <= 0.04045 ? errR / 12.92 : Math.Pow((errR + 0.055) / 1.055, 2.4);
                double errGLin = errG <= 0.04045 ? errG / 12.92 : Math.Pow((errG + 0.055) / 1.055, 2.4);
                double errBLin = errB <= 0.04045 ? errB / 12.92 : Math.Pow((errB + 0.055) / 1.055, 2.4);
                double errLum = 0.2126 * errRLin + 0.7152 * errGLin + 0.0722 * errBLin;
                double errContrastWhite = (1.0 + 0.05) / (errLum + 0.05);
                Assert(errContrastWhite >= 4.5, $"StatusErrorBrush contrast {errContrastWhite:F2}:1 against white must be >= 4.5:1.");
            });

            RunSyncTest("DatabaseInfo_UserCharacterColumns_DefaultsToUnknown_AndUpdatesToZeroWhenZeroColumnCountAssigned", () =>
            {
                var db = new DatabaseInfo { Name = "UninspectedDB" };
                Assert(db.UserCharacterColumnCount == 0, $"Expected default UserCharacterColumnCount 0, got {db.UserCharacterColumnCount}");
                Assert(db.UserCharacterColumns == "Unknown", $"Expected default UserCharacterColumns 'Unknown' before inspection, got '{db.UserCharacterColumns}'");

                var notifiedProperties = new List<string>();
                db.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName != null)
                    {
                        notifiedProperties.Add(e.PropertyName);
                    }
                };

                db.UserCharacterColumnCount = 0;
                Assert(db.UserCharacterColumns == "0", $"Expected UserCharacterColumns '0' after assigning UserCharacterColumnCount = 0, got '{db.UserCharacterColumns}'");
                Assert(notifiedProperties.Contains(nameof(DatabaseInfo.UserCharacterColumns)), "Expected PropertyChanged notification for UserCharacterColumns when transitioning from 'Unknown' to '0'");

                db.UserCharacterColumns = "Unknown";
                db.UserCharacterColumnCount = -5;
                Assert(db.UserCharacterColumnCount == 0, "Negative column counts must normalize to 0");
                Assert(db.UserCharacterColumns == "0", $"Expected normalized 0 to update UserCharacterColumns from 'Unknown' to '0', got '{db.UserCharacterColumns}'");
            });

            await RunAsyncTest("RefreshDatabasesAsync_WhenCancelled_ResetsIsCancellingSoSubsequentOperationCanCancel", async () =>
            {
                var initialDb = new DatabaseInfo { Name = "CatalogDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var refreshStarted = new TaskCompletionSource<bool>();
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { initialDb }
                };
                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];

                mockService.OnGetDatabases = async token =>
                {
                    refreshStarted.TrySetResult(true);
                    var tcs = new TaskCompletionSource<bool>();
                    using var reg = token.Register(() => tcs.TrySetCanceled(token));
                    await tcs.Task;
                };

                var refreshTask = vm.RefreshDatabasesAsync();
                await refreshStarted.Task;

                Assert(vm.CancelCommand.CanExecute(null), "CancelCommand must be enabled during in-flight catalog refresh");
                vm.CancelCommand.Execute(null);
                Assert(vm.IsCancelling || !vm.IsBusy, "CancelCommand must initiate cancellation");

                await refreshTask;

                Assert(!vm.IsCancelling, "RefreshDatabasesAsync must reset IsCancelling to false on completion");
                Assert(!vm.IsBusy, "RefreshDatabasesAsync must reset IsBusy to false on completion");

                // Start a subsequent slow preflight operation and verify CancelCommand is active again
                var preflightStarted = new TaskCompletionSource<bool>();
                mockService.OnPreflightCheck = async token =>
                {
                    preflightStarted.TrySetResult(true);
                    var tcs = new TaskCompletionSource<bool>();
                    using var reg = token.Register(() => tcs.TrySetCanceled(token));
                    await tcs.Task;
                };

                var preflightTask = vm.RunPreflightCheckAsync();
                await preflightStarted.Task;

                Assert(vm.IsBusy, "Subsequent operation should set IsBusy = true");
                Assert(!vm.IsCancelling, "IsCancelling must remain false at start of subsequent operation");
                Assert(vm.CancelCommand.CanExecute(null), "CancelCommand must be enabled on the next busy task after cancelling RefreshDatabasesAsync");

                vm.CancelCommand.Execute(null);
                await preflightTask;

                Assert(!vm.IsCancelling, "Subsequent cancelled operation must also reset IsCancelling to false");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Expected cancellation status, got '{vm.StatusMessage}'");
            });

            await RunAsyncTest("ConnectCommand_DisablesSubmissionWhenServerOrSqlUsernameIsBlank_WhileKeepingDisconnectEnabled", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "DB1" } }
                };
                var vm = new MainViewModel(mockService);

                // Default: localhost + Windows Authentication -> enabled
                Assert(vm.ConnectCommand.CanExecute(null), "ConnectCommand should be enabled for default 'localhost' with Windows Authentication");

                // Blank/whitespace ServerName -> disabled
                vm.ServerName = "";
                Assert(!vm.ConnectCommand.CanExecute(null), "ConnectCommand must be disabled when ServerName is empty");
                vm.ServerName = "   ";
                Assert(!vm.ConnectCommand.CanExecute(null), "ConnectCommand must be disabled when ServerName is whitespace");

                vm.ServerName = "sql-prod-01";
                Assert(vm.ConnectCommand.CanExecute(null), "ConnectCommand should re-enable when ServerName is populated under Windows Authentication");

                // SQL Server Authentication with blank/whitespace Username -> disabled
                vm.SelectedAuthenticationType = "SQL Server Authentication";
                Assert(!vm.ConnectCommand.CanExecute(null), "ConnectCommand must be disabled when SQL Server Authentication has empty Username");
                vm.Username = "   ";
                Assert(!vm.ConnectCommand.CanExecute(null), "ConnectCommand must be disabled when SQL Server Authentication has whitespace Username");

                vm.Username = "sa";
                Assert(vm.ConnectCommand.CanExecute(null), "ConnectCommand should enable when SQL Server Authentication has non-blank ServerName and Username");

                // Connected state -> Disconnect remains enabled even if fields were cleared
                await vm.ConnectAsync();
                Assert(vm.IsConnected, "Expected IsConnected to be true");
                Assert(vm.ConnectCommand.CanExecute(null), "ConnectCommand (Disconnect) must remain enabled while connected and idle");
            });

            await RunAsyncTest("SessionInputs_SwitchingToWindowsAuthAndDisconnecting_ClearCredentialsTargetCollationAndSyncPasswordBox", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "SessionDB" } }
                };
                var vm = new MainViewModel(mockService);

                var passwordNotifications = 0;
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainViewModel.Password))
                    {
                        passwordNotifications++;
                    }
                };

                // 1. Enter SQL credentials, then switch to Windows Authentication
                vm.SelectedAuthenticationType = "SQL Server Authentication";
                vm.Username = "sql_admin";
                vm.Password = "S3cr3tP@ss!";
                passwordNotifications = 0;

                vm.SelectedAuthenticationType = "Windows Authentication";
                Assert(vm.Username == string.Empty, $"Switching to Windows Authentication must clear Username, got '{vm.Username}'");
                Assert(vm.Password == string.Empty, $"Switching to Windows Authentication must clear Password, got '{vm.Password}'");
                Assert(passwordNotifications >= 1, "Switching to Windows Authentication must notify PropertyChanged(Password) so PasswordBoxInput clears");

                // 2. Connect with SQL credentials and set TargetCollation, then Disconnect
                vm.SelectedAuthenticationType = "SQL Server Authentication";
                vm.Username = "sql_admin";
                vm.Password = "SessionP@ssword!";
                await vm.ConnectAsync();
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                passwordNotifications = 0;

                vm.Disconnect();
                Assert(!vm.IsConnected, "Expected IsConnected to be false after Disconnect");
                Assert(vm.Password == string.Empty, $"Disconnect must clear stored Password, got '{vm.Password}'");
                Assert(vm.TargetCollation == string.Empty, $"Disconnect must clear TargetCollation, got '{vm.TargetCollation}'");
                Assert(vm.Username == "sql_admin", $"Disconnect should retain Username for convenient reconnect, got '{vm.Username}'");
                Assert(passwordNotifications >= 1, "Disconnect must notify PropertyChanged(Password) so PasswordBoxInput clears");

                // 3. Verify MainWindow.xaml.cs synchronizes PasswordBoxInput with recursion guard
                string mainWindowCsPath = ResolveCollationModifierFilePath("MainWindow.xaml.cs");
                string csCode = System.IO.File.ReadAllText(mainWindowCsPath);
                Assert(csCode.Contains("_isSyncingPassword"), "MainWindow.xaml.cs must guard PasswordBoxInput synchronization with _isSyncingPassword");
                Assert(csCode.Contains("PasswordBoxInput.Password ="), "MainWindow.xaml.cs must synchronize PasswordBoxInput.Password from MainViewModel.Password");
                Assert(csCode.Contains("nameof(MainViewModel.Password)"), "MainWindow.xaml.cs must listen for MainViewModel.Password PropertyChanged notifications");
            });

            RunSyncTest("CanCloseWindow_WhenIdle_AllowsImmediateCloseWithoutPromptOrCancellation", () =>
            {
                var mockService = new MockDatabaseService();
                using var logger = new LoggerService();
                var vm = new MainViewModel(mockService, logger);
                bool promptInvoked = false;
                vm.ConfirmCloseWhileBusyHandler = () =>
                {
                    promptInvoked = true;
                    return false;
                };

                Assert(!vm.IsBusy, "Idle MainViewModel should have IsBusy == false.");
                Assert(!vm.IsInDestructivePhase, "Idle MainViewModel should have IsInDestructivePhase == false.");

                bool canClose = vm.CanCloseWindow();

                Assert(canClose, "CanCloseWindow() must return true when MainViewModel is idle.");
                Assert(!promptInvoked, "ConfirmCloseWhileBusyHandler must not be invoked when MainViewModel is idle.");
                Assert(!vm.IsCancelling, "IsCancelling must remain false when closing an idle window.");
                Assert(vm.StatusMessage == "Ready", $"Expected idle StatusMessage 'Ready', got '{vm.StatusMessage}'.");

                // Closed disposal behavior remains intact after idle close
                vm.Dispose();
            });

            await RunAsyncTest("CanCloseWindow_DuringAlterCollation_BlocksByDefaultAndWhenDeclined_ThenResetsAfterCompletion", async () =>
            {
                using var logger = new LoggerService();
                var alterStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseAlter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                var dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    SimulatedPreflightReport = new PreflightReport { DatabaseName = "CloseGuardAlterDB" },
                    OnExecuteCommand = async (cmd, ct) =>
                    {
                        if (cmd.CommandText.Contains("COLLATE"))
                        {
                            alterStarted.TrySetResult(true);
                            await releaseAlter.Task;
                            ct.ThrowIfCancellationRequested();
                        }
                        return 0;
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                var vm = new MainViewModel(dbService, logger)
                {
                    ConfirmCollationChangeHandler = (_, _) => true
                };
                var destructivePhaseTransitions = new List<bool>();
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.IsInDestructivePhase))
                    {
                        destructivePhaseTransitions.Add(vm.IsInDestructivePhase);
                    }
                };

                var dbInfo = new DatabaseInfo { Name = "CloseGuardAlterDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(dbInfo);
                vm.SelectedDatabase = dbInfo;
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = "/tmp";

                var processTask = vm.ProcessCollationChangeAsync();
                await alterStarted.Task;

                Assert(vm.IsBusy, "IsBusy must be true during AlterCollationAsync.");
                Assert(vm.IsInDestructivePhase, "IsInDestructivePhase must be true during AlterCollationAsync.");

                // 1. Default ConfirmCloseWhileBusyHandler (null -> defaults to No / false) blocks closure
                bool defaultCanClose = vm.CanCloseWindow();
                Assert(!defaultCanClose, "CanCloseWindow() must block closure by default during AlterCollationAsync.");
                Assert(!vm.IsCancelling, "Declining close during AlterCollationAsync must NOT cancel the active operation.");
                Assert(vm.LastCloseConfirmationMessage != null &&
                       vm.LastCloseConfirmationMessage.Contains("CloseGuardAlterDB") &&
                       vm.LastCloseConfirmationMessage.Contains("SINGLE_USER"),
                    $"Close confirmation message must warn about SINGLE_USER mode and database name, got '{vm.LastCloseConfirmationMessage}'.");

                // 2. Custom ConfirmCloseWhileBusyHandler returning false also blocks closure without cancelling
                int promptCount = 0;
                vm.ConfirmCloseWhileBusyHandler = () =>
                {
                    promptCount++;
                    return false;
                };
                bool declinedCanClose = vm.CanCloseWindow();
                Assert(!declinedCanClose, "CanCloseWindow() must return false when ConfirmCloseWhileBusyHandler returns false.");
                Assert(promptCount == 1, $"Expected ConfirmCloseWhileBusyHandler to be called once, got {promptCount}.");
                Assert(!vm.IsCancelling, "Operation must remain active after user declines force close.");

                // 3. Complete AlterCollationAsync -> IsInDestructivePhase resets in finally and window closes freely
                releaseAlter.TrySetResult(true);
                await processTask;

                Assert(!vm.IsInDestructivePhase, "IsInDestructivePhase must reset to false after AlterCollationAsync finishes.");
                Assert(!vm.IsBusy, "IsBusy must reset to false after ProcessCollationChangeAsync finishes.");
                Assert(destructivePhaseTransitions.SequenceEqual(new[] { true, false }),
                    $"Expected IsInDestructivePhase transitions [true, false], got [{string.Join(", ", destructivePhaseTransitions)}].");
                Assert(dbInfo.Collation == "Latin1_General_100_CI_AS", "Collation should update after uncancelled completion.");
                Assert(vm.CanCloseWindow(), "CanCloseWindow() must return true once operation completes.");
                Assert(promptCount == 1, "ConfirmCloseWhileBusyHandler must not be invoked again when idle.");
            });

            await RunAsyncTest("CanCloseWindow_DuringAlterCollation_WhenConfirmed_CancelsOperationAndAllowsClosure", async () =>
            {
                using var logger = new LoggerService();
                var alterStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                CancellationToken capturedAlterToken = default;
                var dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    SimulatedPreflightReport = new PreflightReport { DatabaseName = "ForceCloseAlterDB" },
                    OnExecuteCommand = async (cmd, ct) =>
                    {
                        if (cmd.CommandText.Contains("COLLATE"))
                        {
                            capturedAlterToken = ct;
                            alterStarted.TrySetResult(true);
                            await Task.Delay(TimeSpan.FromSeconds(30), ct);
                        }
                        return 0;
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                int confirmCalls = 0;
                bool sawIsCancellingTrue = false;
                var vm = new MainViewModel(dbService, logger)
                {
                    ConfirmCollationChangeHandler = (_, _) => true,
                    ConfirmCloseWhileBusyHandler = () =>
                    {
                        confirmCalls++;
                        return true;
                    }
                };
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.IsCancelling) && vm.IsCancelling)
                    {
                        sawIsCancellingTrue = true;
                    }
                };

                var dbInfo = new DatabaseInfo { Name = "ForceCloseAlterDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(dbInfo);
                vm.SelectedDatabase = dbInfo;
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = "/tmp";

                var processTask = vm.ProcessCollationChangeAsync();
                await alterStarted.Task;

                Assert(vm.IsInDestructivePhase, "IsInDestructivePhase must be true while AlterCollationAsync is active.");

                bool canClose = vm.CanCloseWindow();
                Assert(canClose, "CanCloseWindow() must return true when user explicitly confirms force close.");
                Assert(confirmCalls == 1, $"Expected ConfirmCloseWhileBusyHandler to be called once, got {confirmCalls}.");
                Assert(sawIsCancellingTrue && capturedAlterToken.IsCancellationRequested,
                    "Confirming force close during AlterCollationAsync must trigger Cancel() and cancel the active token.");

                await processTask;

                Assert(!vm.IsInDestructivePhase, "IsInDestructivePhase must reset to false in finally after cancellation recovery.");
                Assert(!vm.IsCancelling, "IsCancelling must reset to false in finally.");
                Assert(!vm.IsBusy, "IsBusy must reset to false in finally.");
            });

            await RunAsyncTest("CanCloseWindow_DuringCancellationRollback_BlocksClosureDuringRestoreAndTrySetMultiUser_EvenWhenIsCancellingIsTrue", async () =>
            {
                using var logger = new LoggerService();
                var alterStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var restoreStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseRestore = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var emergencyMultiUserStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseEmergencyMultiUser = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                int multiUserCallIndex = 0;

                var dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    SimulatedPreflightReport = new PreflightReport { DatabaseName = "RollbackCloseGuardDB" },
                    OnExecuteCommand = async (cmd, ct) =>
                    {
                        if (cmd.CommandText.Contains("COLLATE"))
                        {
                            alterStarted.TrySetResult(true);
                            await Task.Delay(TimeSpan.FromSeconds(30), ct);
                        }
                        else if (cmd.CommandText.Contains("RESTORE DATABASE"))
                        {
                            restoreStarted.TrySetResult(true);
                            await releaseRestore.Task;
                        }
                        else if (cmd.CommandText.Contains("SET MULTI_USER"))
                        {
                            int currentCall = Interlocked.Increment(ref multiUserCallIndex);
                            if (currentCall == 1)
                            {
                                emergencyMultiUserStarted.TrySetResult(true);
                                await releaseEmergencyMultiUser.Task;
                            }
                        }
                        return 0;
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                int closePromptCount = 0;
                var vm = new MainViewModel(dbService, logger)
                {
                    ConfirmCollationChangeHandler = (_, _) => true,
                    ConfirmCloseWhileBusyHandler = () =>
                    {
                        closePromptCount++;
                        return false;
                    }
                };

                var dbInfo = new DatabaseInfo { Name = "RollbackCloseGuardDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(dbInfo);
                vm.SelectedDatabase = dbInfo;
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = "/tmp";

                var processTask = vm.ProcessCollationChangeAsync();
                await alterStarted.Task;

                // User clicks in-app Cancel button -> IsCancelling becomes true and rollback starts with CancellationToken.None
                Assert(vm.CancelCommand.CanExecute(null), "In-app CancelCommand must be executable while AlterCollationAsync is active.");
                vm.CancelCommand.Execute(null);

                await restoreStarted.Task;

                Assert(vm.IsBusy, "IsBusy must remain true during cancellation RestoreDatabaseAsync.");
                Assert(vm.IsCancelling, "IsCancelling must be true during cancellation RestoreDatabaseAsync.");
                Assert(vm.IsInDestructivePhase, "IsInDestructivePhase must be true during cancellation RestoreDatabaseAsync.");

                bool canCloseDuringRestore = vm.CanCloseWindow();
                Assert(!canCloseDuringRestore, "CanCloseWindow() must block closure while RestoreDatabaseAsync is running even when IsCancelling is true.");
                Assert(closePromptCount == 1, $"Expected close confirmation prompt during RestoreDatabaseAsync, got {closePromptCount}.");

                // Also verify default null handler blocks while IsCancelling is true during RestoreDatabaseAsync
                vm.ConfirmCloseWhileBusyHandler = null;
                Assert(!vm.CanCloseWindow(), "Default close guard must block during RestoreDatabaseAsync when IsCancelling is true.");

                // Restore custom handler and advance to MainViewModel's TrySetMultiUserAsync
                vm.ConfirmCloseWhileBusyHandler = () =>
                {
                    closePromptCount++;
                    return false;
                };
                releaseRestore.TrySetResult(true);
                await emergencyMultiUserStarted.Task;

                Assert(vm.IsBusy, "IsBusy must remain true during TrySetMultiUserAsync.");
                Assert(vm.IsCancelling, "IsCancelling must remain true during TrySetMultiUserAsync.");
                Assert(vm.IsInDestructivePhase, "IsInDestructivePhase must be true during TrySetMultiUserAsync.");

                bool canCloseDuringMultiUser = vm.CanCloseWindow();
                Assert(!canCloseDuringMultiUser, "CanCloseWindow() must block closure while TrySetMultiUserAsync is running even when IsCancelling is true.");
                Assert(closePromptCount == 2, $"Expected close confirmation prompt during TrySetMultiUserAsync, got {closePromptCount}.");

                releaseEmergencyMultiUser.TrySetResult(true);
                await processTask;

                Assert(multiUserCallIndex == 1, $"Expected exactly 1 SET MULTI_USER command during consolidated rollback, got {multiUserCallIndex}.");
                Assert(!vm.IsInDestructivePhase, "IsInDestructivePhase must reset to false after TrySetMultiUserAsync finishes.");
                Assert(!vm.IsCancelling, "IsCancelling must reset to false after cancellation recovery finishes.");
                Assert(!vm.IsBusy, "IsBusy must reset to false after cancellation recovery finishes.");
                Assert(vm.StatusMessage == "Operation cancelled by user.",
                    $"Expected StatusMessage 'Operation cancelled by user.', got '{vm.StatusMessage}'.");
                Assert(vm.CanCloseWindow(), "Window must close freely after rollback recovery finishes.");
            });

            await RunAsyncTest("CanCloseWindow_DuringFailureRollbackRestore_BlocksClosureAndResetsFlagEvenWhenRestoreFails", async () =>
            {
                using var logger = new LoggerService();
                var restoreStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseRestoreWithFailure = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                var dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    SimulatedPreflightReport = new PreflightReport { DatabaseName = "ErrorRollbackGuardDB" },
                    OnExecuteCommand = async (cmd, _) =>
                    {
                        if (cmd.CommandText.Contains("COLLATE"))
                        {
                            throw new InvalidOperationException("Simulated collation failure triggering RestoreDatabaseRollbackAsync.");
                        }
                        if (cmd.CommandText.Contains("RESTORE DATABASE"))
                        {
                            restoreStarted.TrySetResult(true);
                            await releaseRestoreWithFailure.Task;
                            throw new InvalidOperationException("Simulated restore disk failure.");
                        }
                        return 0;
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                var vm = new MainViewModel(dbService, logger)
                {
                    ConfirmCollationChangeHandler = (_, _) => true
                };

                var dbInfo = new DatabaseInfo { Name = "ErrorRollbackGuardDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(dbInfo);
                vm.SelectedDatabase = dbInfo;
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = "/tmp";

                var processTask = vm.ProcessCollationChangeAsync();
                await restoreStarted.Task;

                Assert(vm.IsBusy && !vm.IsCancelling, "ViewModel should be busy (not cancelling) during error rollback restore.");
                Assert(vm.IsInDestructivePhase, "IsInDestructivePhase must be true inside RestoreDatabaseRollbackAsync.");
                Assert(!vm.CanCloseWindow(), "CanCloseWindow() must block closure during RestoreDatabaseRollbackAsync.");

                releaseRestoreWithFailure.TrySetResult(true);
                await processTask;

                Assert(!vm.IsInDestructivePhase, "IsInDestructivePhase must reset to false in finally even when RestoreDatabaseRollbackAsync throws.");
                Assert(!vm.IsBusy, "IsBusy must reset to false after error rollback completes.");
                Assert(vm.HasDetailedError, "Expected detailed error when both AlterCollationAsync and RestoreDatabaseRollbackAsync fail.");
                Assert(vm.CanCloseWindow(), "Window must close freely after error rollback finishes.");
            });

            await RunAsyncTest("CanCloseWindow_DuringPreAlterationWorkflows_RoutesThroughCancelWithoutDestructiveModal", async () =>
            {
                using var logger = new LoggerService();

                // 1. ConnectAsync
                var connectStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
                var connectMock = new MockDatabaseService
                {
                    OnGetServerInitializationData = async token =>
                    {
                        connectStarted.TrySetResult(token);
                        await Task.Delay(TimeSpan.FromSeconds(30), token);
                    }
                };
                bool sawConnectCancelling = false;
                var connectVm = new MainViewModel(connectMock, logger)
                {
                    ServerName = "localhost",
                    ConfirmCloseWhileBusyHandler = () => throw new InvalidOperationException("Destructive modal must NOT run during ConnectAsync.")
                };
                connectVm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.IsCancelling) && connectVm.IsCancelling)
                    {
                        sawConnectCancelling = true;
                    }
                };
                var connectTask = connectVm.ConnectAsync();
                var connectToken = await connectStarted.Task;

                Assert(connectVm.IsBusy && !connectVm.IsInDestructivePhase, "ConnectAsync must be busy and non-destructive.");
                Assert(connectVm.CanCloseWindow(), "CanCloseWindow() must allow closing during ConnectAsync.");
                Assert(sawConnectCancelling && connectToken.IsCancellationRequested, "CanCloseWindow() must route ConnectAsync through Cancel().");
                await connectTask;
                Assert(!connectVm.IsBusy && !connectVm.IsCancelling, "ConnectAsync must reset IsBusy and IsCancelling after close cancellation.");

                // 2. RefreshDatabasesAsync
                var refreshStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
                var refreshMock = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "PreAlterDB", Collation = "SQL_Latin1_General_CP1_CI_AS" }
                    }
                };
                bool sawRefreshCancelling = false;
                var refreshVm = new MainViewModel(refreshMock, logger)
                {
                    ServerName = "localhost",
                    ConfirmCloseWhileBusyHandler = () => throw new InvalidOperationException("Destructive modal must NOT run during RefreshDatabasesAsync.")
                };
                refreshVm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.IsCancelling) && refreshVm.IsCancelling)
                    {
                        sawRefreshCancelling = true;
                    }
                };
                await refreshVm.ConnectAsync();
                refreshMock.OnGetDatabases = async token =>
                {
                    refreshStarted.TrySetResult(token);
                    await Task.Delay(TimeSpan.FromSeconds(30), token);
                };
                var refreshTask = refreshVm.RefreshDatabasesAsync();
                var refreshToken = await refreshStarted.Task;

                Assert(refreshVm.IsBusy && !refreshVm.IsInDestructivePhase, "RefreshDatabasesAsync must be busy and non-destructive.");
                Assert(refreshVm.CanCloseWindow(), "CanCloseWindow() must allow closing during RefreshDatabasesAsync.");
                Assert(sawRefreshCancelling && refreshToken.IsCancellationRequested, "CanCloseWindow() must route RefreshDatabasesAsync through Cancel().");
                await refreshTask;
                Assert(!refreshVm.IsBusy && !refreshVm.IsCancelling, "RefreshDatabasesAsync must reset IsBusy and IsCancelling.");

                // 3. Standalone RunPreflightCheckAsync
                var preflightStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
                var preflightMock = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "StandalonePreflightDB", Collation = "SQL_Latin1_General_CP1_CI_AS" }
                    }
                };
                bool sawPreflightCancelling = false;
                var preflightVm = new MainViewModel(preflightMock, logger)
                {
                    ServerName = "localhost",
                    ConfirmCloseWhileBusyHandler = () => throw new InvalidOperationException("Destructive modal must NOT run during RunPreflightCheckAsync.")
                };
                preflightVm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.IsCancelling) && preflightVm.IsCancelling)
                    {
                        sawPreflightCancelling = true;
                    }
                };
                await preflightVm.ConnectAsync();
                preflightVm.SelectedDatabase = preflightVm.Databases[0];
                preflightVm.TargetCollation = "Latin1_General_100_CI_AS";
                preflightMock.OnPreflightCheck = async token =>
                {
                    preflightStarted.TrySetResult(token);
                    await Task.Delay(TimeSpan.FromSeconds(30), token);
                };
                var standalonePreflightTask = preflightVm.RunPreflightCheckAsync();
                var preflightToken = await preflightStarted.Task;

                Assert(preflightVm.IsBusy && !preflightVm.IsInDestructivePhase, "RunPreflightCheckAsync must be busy and non-destructive.");
                Assert(preflightVm.CanCloseWindow(), "CanCloseWindow() must allow closing during RunPreflightCheckAsync.");
                Assert(sawPreflightCancelling && preflightToken.IsCancellationRequested, "CanCloseWindow() must route RunPreflightCheckAsync through Cancel().");
                await standalonePreflightTask;
                Assert(!preflightVm.IsBusy && !preflightVm.IsCancelling, "RunPreflightCheckAsync must reset IsBusy and IsCancelling.");

                // 4. ProcessCollationChangeAsync pre-flight & automated backup before AlterCollationAsync
                var backupStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
                var backupDbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    SimulatedPreflightReport = new PreflightReport { DatabaseName = "PreAlterBackupDB" },
                    OnExecuteCommand = async (cmd, ct) =>
                    {
                        if (cmd.CommandText.Contains("BACKUP DATABASE"))
                        {
                            backupStarted.TrySetResult(ct);
                            await Task.Delay(TimeSpan.FromSeconds(30), ct);
                        }
                        return 0;
                    }
                };
                backupDbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                bool sawBackupCancelling = false;
                var backupVm = new MainViewModel(backupDbService, logger)
                {
                    ConfirmCollationChangeHandler = (_, _) => true,
                    ConfirmCloseWhileBusyHandler = () => throw new InvalidOperationException("Destructive modal must NOT run during pre-alteration backup.")
                };
                backupVm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.IsCancelling) && backupVm.IsCancelling)
                    {
                        sawBackupCancelling = true;
                    }
                };
                var backupDbInfo = new DatabaseInfo { Name = "PreAlterBackupDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                backupVm.Databases.Add(backupDbInfo);
                backupVm.SelectedDatabase = backupDbInfo;
                backupVm.TargetCollation = "Latin1_General_100_CI_AS";
                backupVm.BackupDirectory = "/tmp";

                var backupProcessTask = backupVm.ProcessCollationChangeAsync();
                var backupToken = await backupStarted.Task;

                Assert(backupVm.IsBusy && !backupVm.IsInDestructivePhase, "Pre-alteration backup must be busy and non-destructive.");
                Assert(backupVm.CanCloseWindow(), "CanCloseWindow() must allow closing during pre-alteration backup without prompting.");
                Assert(sawBackupCancelling && backupToken.IsCancellationRequested, "CanCloseWindow() must route pre-alteration backup through Cancel().");
                await backupProcessTask;

                Assert(!backupVm.IsBusy && !backupVm.IsCancelling && !backupVm.IsInDestructivePhase,
                    "ProcessCollationChangeAsync must reset all state flags after pre-alteration close cancellation.");
                Assert(!backupDbService.ExecutedCommands.Any(c => c.CommandText.Contains("RESTORE DATABASE")),
                    "Pre-alteration backup cancellation via window close must not run RESTORE DATABASE.");
            });

            RunSyncTest("MainWindow_CloseGuardWiring_AttachesClosingInCodeBehindBeforeClosed_WithoutXamlAttribute", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                Assert(System.IO.File.Exists(mainWindowXamlPath), $"MainWindow.xaml must exist at {mainWindowXamlPath}");

                string mainWindowCodeBehindPath = ResolveCollationModifierFilePath("MainWindow.xaml.cs");
                Assert(System.IO.File.Exists(mainWindowCodeBehindPath), $"MainWindow.xaml.cs must exist at {mainWindowCodeBehindPath}");

                var xamlDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(mainWindowXamlPath));
                Assert(xamlDoc.Root != null && xamlDoc.Root.Name.LocalName == "Window", "MainWindow.xaml root element must be <Window>.");
                Assert(xamlDoc.Root!.Attribute("Closing") == null, "MainWindow.xaml <Window> must NOT declare a Closing attribute.");

                string codeBehind = System.IO.File.ReadAllText(mainWindowCodeBehindPath);
                int closingIndex = codeBehind.IndexOf("Closing +=", StringComparison.Ordinal);
                int closedIndex = codeBehind.IndexOf("Closed +=", StringComparison.Ordinal);

                Assert(closingIndex >= 0, "MainWindow.xaml.cs must subscribe to Closing += in code-behind.");
                Assert(closedIndex >= 0, "MainWindow.xaml.cs must preserve Closed += subscription for ViewModel disposal.");
                Assert(closingIndex < closedIndex, "MainWindow.xaml.cs must attach Closing handler before Closed handler.");
                Assert(codeBehind.Contains("viewModel.IsBusy", StringComparison.Ordinal) &&
                       codeBehind.Contains("viewModel.CanCloseWindow()", StringComparison.Ordinal) &&
                       codeBehind.Contains("e.Cancel = true;", StringComparison.Ordinal),
                    "MainWindow.xaml.cs Closing handler must set e.Cancel = true when viewModel.IsBusy is true and CanCloseWindow() rejects closure.");
                Assert(codeBehind.Contains("(DataContext as IDisposable)?.Dispose()", StringComparison.Ordinal),
                    "MainWindow.xaml.cs must preserve Closed disposal behavior.");
            });

            RunSyncTest("DatabaseService_DatabaseCatalogQuery_QueriesOnlySysDatabasesAndMasterFiles_WithoutColumnScans", () =>
            {
                string query = DatabaseService.DatabaseCatalogQuery;
                Assert(!string.IsNullOrWhiteSpace(query), "DatabaseCatalogQuery must not be empty.");
                Assert(!query.Contains("#CollationModifierColCounts", StringComparison.OrdinalIgnoreCase),
                    "DatabaseCatalogQuery must not create or drop #CollationModifierColCounts.");
                Assert(!query.Contains("@colCountSql", StringComparison.OrdinalIgnoreCase),
                    "DatabaseCatalogQuery must not build dynamic @colCountSql across databases.");
                Assert(!query.Contains("sp_executesql", StringComparison.OrdinalIgnoreCase),
                    "DatabaseCatalogQuery must not execute sp_executesql across catalog databases.");
                Assert(!query.Contains("sys.columns", StringComparison.OrdinalIgnoreCase),
                    "DatabaseCatalogQuery must not scan sys.columns.");
                Assert(!query.Contains("sys.tables", StringComparison.OrdinalIgnoreCase),
                    "DatabaseCatalogQuery must not join sys.tables.");

                Assert(query.Contains("sys.databases", StringComparison.OrdinalIgnoreCase),
                    "DatabaseCatalogQuery must query sys.databases.");
                Assert(query.Contains("sys.master_files", StringComparison.OrdinalIgnoreCase),
                    "DatabaseCatalogQuery must query sys.master_files for size_mb.");
                Assert(query.Contains("database_id > 4", StringComparison.OrdinalIgnoreCase),
                    "DatabaseCatalogQuery must filter user databases with database_id > 4.");

                // Verify MapDatabaseInfo supports 5-field catalog rows (Unknown until selected) and 6-field test records
                var fiveFieldTable = new DataTable();
                fiveFieldTable.Columns.Add("name", typeof(string));
                fiveFieldTable.Columns.Add("collation_name", typeof(string));
                fiveFieldTable.Columns.Add("compatibility_level", typeof(byte));
                fiveFieldTable.Columns.Add("owner", typeof(string));
                fiveFieldTable.Columns.Add("size_mb", typeof(long));
                fiveFieldTable.Rows.Add("CatalogOnlyDB", "SQL_Latin1_General_CP1_CI_AS", (byte)160, "sa", 512L);
                using (var reader5 = fiveFieldTable.CreateDataReader())
                {
                    Assert(reader5.Read(), "Expected 5-field row.");
                    var mapped5 = DatabaseService.MapDatabaseInfo(reader5);
                    Assert(mapped5.Name == "CatalogOnlyDB", $"Expected Name 'CatalogOnlyDB', got '{mapped5.Name}'");
                    Assert(mapped5.UserCharacterColumnCount == 0, $"Expected 0 uninspected column count, got {mapped5.UserCharacterColumnCount}");
                    Assert(mapped5.UserCharacterColumns == "Unknown", $"Expected 'Unknown' before selection inspection on 5-field row, got '{mapped5.UserCharacterColumns}'");
                }
            });

            await RunAsyncTest("ConnectAsync_AndRefreshDatabasesAsync_ExecuteZeroColumnScopeQueries_UntilDatabaseSelected", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "TenantDB_001", Collation = "SQL_Latin1_General_CP1_CI_AS" },
                        new DatabaseInfo { Name = "TenantDB_002", Collation = "SQL_Latin1_General_CP1_CI_AS" },
                        new DatabaseInfo { Name = "TenantDB_003", Collation = "SQL_Latin1_General_CP1_CI_AS" }
                    }
                };

                using var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();

                Assert(vm.IsConnected, "Expected IsConnected to be true after ConnectAsync.");
                Assert(vm.Databases.Count == 3, $"Expected 3 databases loaded, got {vm.Databases.Count}.");
                Assert(vm.SupportedCollations.Count > 0, "Expected SupportedCollations to be populated.");
                Assert(vm.SelectedDatabase == null, "Expected SelectedDatabase to remain null immediately after ConnectAsync.");
                Assert(mockService.GetColumnCollationScopeCount == 0,
                    $"ConnectAsync must execute zero column scope queries, got {mockService.GetColumnCollationScopeCount}.");

                await vm.RefreshDatabasesAsync();

                Assert(vm.Databases.Count == 3, $"Expected 3 databases after RefreshDatabasesAsync, got {vm.Databases.Count}.");
                Assert(mockService.GetColumnCollationScopeCount == 0,
                    $"RefreshDatabasesAsync with no selection must execute zero column scope queries, got {mockService.GetColumnCollationScopeCount}.");
            });

            await RunAsyncTest("SelectedDatabase_WhenSelected_TriggersInspectSelectedDatabaseScopeAsync_WithoutSettingIsBusy", async () =>
            {
                var db1 = new DatabaseInfo { Name = "OrdersDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var db2 = new DatabaseInfo { Name = "EmptyTablesDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db1, db2 },
                    OnGetColumnCollationScope = (dbName, targetCollation, ct) =>
                    {
                        ct.ThrowIfCancellationRequested();
                        if (dbName == "OrdersDB")
                        {
                            return Task.FromResult((48, string.IsNullOrEmpty(targetCollation) ? 0 : 31));
                        }
                        return Task.FromResult((0, 0));
                    }
                };

                using var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();

                bool isBusyToggledDuringSelection = false;
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainViewModel.IsBusy) && vm.IsBusy)
                    {
                        isBusyToggledDuringSelection = true;
                    }
                };

                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.SelectedDatabase = vm.Databases[0];

                Assert(!isBusyToggledDuringSelection && !vm.IsBusy,
                    "Background selection scope inspection must not toggle MainViewModel.IsBusy.");
                Assert(mockService.GetColumnCollationScopeCount == 1,
                    $"Expected exactly 1 column scope query on selecting OrdersDB, got {mockService.GetColumnCollationScopeCount}.");
                Assert(mockService.ScopeInspectedCalls[0].DatabaseName == "OrdersDB" &&
                       mockService.ScopeInspectedCalls[0].TargetCollation == "Latin1_General_100_CI_AS",
                    "Expected OrdersDB and active TargetCollation to be passed to GetColumnCollationScopeAsync.");
                Assert(vm.SelectedDatabase!.UserCharacterColumnCount == 48,
                    $"Expected UserCharacterColumnCount 48, got {vm.SelectedDatabase.UserCharacterColumnCount}.");
                Assert(vm.SelectedDatabase.UserCharacterColumns == "48",
                    $"Expected UserCharacterColumns '48', got '{vm.SelectedDatabase.UserCharacterColumns}'.");
                Assert(vm.SelectedDatabase.RetainedColumnCount == 31,
                    $"Expected RetainedColumnCount 31, got {vm.SelectedDatabase.RetainedColumnCount}.");
                Assert(vm.Databases[1].UserCharacterColumns == "Unknown",
                    "Unselected database must remain uninspected ('Unknown').");

                // Switch to database with 0 character columns -> displays "0", not "Unknown"
                vm.SelectedDatabase = vm.Databases[1];
                Assert(!isBusyToggledDuringSelection && !vm.IsBusy,
                    "Switching SelectedDatabase must not toggle IsBusy.");
                Assert(vm.SelectedDatabase!.UserCharacterColumnCount == 0,
                    $"Expected UserCharacterColumnCount 0, got {vm.SelectedDatabase.UserCharacterColumnCount}.");
                Assert(vm.SelectedDatabase.UserCharacterColumns == "0",
                    $"Expected UserCharacterColumns '0' for database with zero character columns, got '{vm.SelectedDatabase.UserCharacterColumns}'.");
                Assert(vm.SelectedDatabase.RetainedColumnCount == 0,
                    $"Expected RetainedColumnCount 0, got {vm.SelectedDatabase.RetainedColumnCount}.");
            });

            await RunAsyncTest("SelectedDatabase_RapidSwitchingAndClearing_CancelsPreviousToken_AndPreventsStaleOverwrite", async () =>
            {
                var db1 = new DatabaseInfo { Name = "SlowCatalogDB_A", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var db2 = new DatabaseInfo { Name = "FastCatalogDB_B", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var db3 = new DatabaseInfo { Name = "ClearableDB_C", Collation = "SQL_Latin1_General_CP1_CI_AS" };

                var db1Tcs = new TaskCompletionSource<(int, int)>();
                var db2Tcs = new TaskCompletionSource<(int, int)>();
                var db3Tcs = new TaskCompletionSource<(int, int)>();
                CancellationToken capturedDb1Token = default;
                CancellationToken capturedDb2Token = default;
                CancellationToken capturedDb3Token = default;

                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db1, db2, db3 },
                    OnGetColumnCollationScope = (dbName, _, ct) =>
                    {
                        if (dbName == "SlowCatalogDB_A")
                        {
                            capturedDb1Token = ct;
                            return db1Tcs.Task;
                        }
                        if (dbName == "FastCatalogDB_B")
                        {
                            capturedDb2Token = ct;
                            return db2Tcs.Task;
                        }
                        capturedDb3Token = ct;
                        return db3Tcs.Task;
                    }
                };

                using var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                // Select DB1 -> starts in-flight scope query
                vm.SelectedDatabase = db1;
                Assert(capturedDb1Token.CanBeCanceled && !capturedDb1Token.IsCancellationRequested,
                    "DB1 selection must pass an active cancelable token.");

                // Rapidly switch to DB2 before DB1 completes -> cancels DB1 token immediately
                vm.SelectedDatabase = db2;
                Assert(capturedDb1Token.IsCancellationRequested,
                    "Switching SelectedDatabase from DB1 to DB2 must cancel DB1's CancellationToken.");
                Assert(capturedDb2Token.CanBeCanceled && !capturedDb2Token.IsCancellationRequested,
                    "DB2 selection must receive a fresh uncancelled CancellationToken.");

                // Even if DB1's underlying task resolves late with stale counts instead of throwing OperationCanceledException,
                // neither DB1 nor DB2 may be overwritten by superseded results.
                db2Tcs.SetResult((19, 7));
                db1Tcs.SetResult((999, 888));
                await Task.Yield();

                Assert(ReferenceEquals(vm.SelectedDatabase, db2), "SelectedDatabase must remain DB2.");
                Assert(db2.UserCharacterColumnCount == 19 && db2.UserCharacterColumns == "19" && db2.RetainedColumnCount == 7,
                    $"Expected DB2 counts (19, '19', 7), got ({db2.UserCharacterColumnCount}, '{db2.UserCharacterColumns}', {db2.RetainedColumnCount}).");
                Assert(db1.UserCharacterColumnCount == 0 && db1.UserCharacterColumns == "Unknown",
                    $"Cancelled DB1 inspection must not overwrite DB1 with stale result, got ({db1.UserCharacterColumnCount}, '{db1.UserCharacterColumns}').");

                // Select DB3 then clear selection -> cancels DB3 token immediately
                vm.SelectedDatabase = db3;
                Assert(capturedDb3Token.CanBeCanceled && !capturedDb3Token.IsCancellationRequested,
                    "DB3 selection must pass an active cancelable token.");

                vm.SelectedDatabase = null;
                Assert(capturedDb3Token.IsCancellationRequested,
                    "Clearing SelectedDatabase to null must cancel the in-flight CancellationToken.");
                db3Tcs.TrySetCanceled(capturedDb3Token);
                await Task.Yield();
            });

            await RunAsyncTest("SelectedDatabase_WhenOfflineOrRestricted_SetsUserCharacterColumnsToUnknown_WithoutBlockingWorkspace", async () =>
            {
                var offlineDb = new DatabaseInfo { Name = "OfflineArchiveDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var onlineDb = new DatabaseInfo { Name = "ActiveSalesDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };

                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { offlineDb, onlineDb },
                    OnGetColumnCollationScope = (dbName, _, ct) =>
                    {
                        ct.ThrowIfCancellationRequested();
                        if (dbName == "OfflineArchiveDB")
                        {
                            throw new InvalidOperationException("Database 'OfflineArchiveDB' cannot be opened because it is offline.");
                        }
                        return Task.FromResult((15, 5));
                    }
                };

                using var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();

                vm.SelectedDatabase = offlineDb;

                Assert(!vm.IsBusy, "Offline database inspection failure must not leave IsBusy true.");
                Assert(!vm.HasDetailedError, $"Offline database inspection failure must not set blocking DetailedError, got '{vm.DetailedError}'.");
                Assert(offlineDb.UserCharacterColumnCount == 0, $"Expected UserCharacterColumnCount 0, got {offlineDb.UserCharacterColumnCount}.");
                Assert(offlineDb.RetainedColumnCount == 0, $"Expected RetainedColumnCount 0, got {offlineDb.RetainedColumnCount}.");
                Assert(offlineDb.UserCharacterColumns == "Unknown",
                    $"Expected UserCharacterColumns 'Unknown' for offline/restricted database, got '{offlineDb.UserCharacterColumns}'.");
                Assert(vm.RefreshDatabasesCommand.CanExecute(null),
                    "Workspace actions like RefreshDatabasesCommand must remain enabled after offline scope failure.");

                // Switching to an online accessible database still updates normally
                vm.SelectedDatabase = onlineDb;
                Assert(onlineDb.UserCharacterColumns == "15" && onlineDb.UserCharacterColumnCount == 15,
                    $"Expected OnlineDB UserCharacterColumns '15', got '{onlineDb.UserCharacterColumns}'.");
            });

            await RunAsyncTest("Disconnect_AndDispose_CancelAndDisposeActiveSelectionCancellationTokenSource", async () =>
            {
                var db = new DatabaseInfo { Name = "LongInspectDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var pendingDisconnectTcs = new TaskCompletionSource<(int, int)>();
                var pendingDisposeTcs = new TaskCompletionSource<(int, int)>();
                CancellationToken disconnectToken = default;
                CancellationToken disposeToken = default;
                int callIndex = 0;

                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db },
                    OnGetColumnCollationScope = (_, _, ct) =>
                    {
                        callIndex++;
                        if (callIndex == 1)
                        {
                            disconnectToken = ct;
                            return pendingDisconnectTcs.Task;
                        }
                        disposeToken = ct;
                        return pendingDisposeTcs.Task;
                    }
                };

                var selectionCtsField = typeof(MainViewModel).GetField(
                    "_selectionScopeCts",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert(selectionCtsField != null, "MainViewModel should define private _selectionScopeCts field.");

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = db;

                Assert(selectionCtsField!.GetValue(vm) != null, "Expected active _selectionScopeCts while inspection is in-flight.");
                Assert(!disconnectToken.IsCancellationRequested, "Expected active token before Disconnect.");

                vm.Disconnect();

                Assert(disconnectToken.IsCancellationRequested, "Disconnect must cancel active selection CancellationTokenSource.");
                Assert(selectionCtsField.GetValue(vm) == null, "Disconnect must clear and dispose _selectionScopeCts.");
                pendingDisconnectTcs.TrySetCanceled(disconnectToken);
                await Task.Yield();

                // Reconnect, select again, and verify Dispose cancels and disposes _selectionScopeCts
                var dbReconnect = new DatabaseInfo { Name = "LongInspectDB_2", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                mockService.DatabasesToReturn = new List<DatabaseInfo> { dbReconnect };
                await vm.ConnectAsync();
                vm.SelectedDatabase = dbReconnect;

                Assert(selectionCtsField.GetValue(vm) != null, "Expected active _selectionScopeCts on second selection.");
                Assert(!disposeToken.IsCancellationRequested, "Expected active token before Dispose.");

                vm.Dispose();

                Assert(disposeToken.IsCancellationRequested, "Dispose must cancel active selection CancellationTokenSource.");
                Assert(selectionCtsField.GetValue(vm) == null, "Dispose must clear and dispose _selectionScopeCts.");
                pendingDisposeTcs.TrySetCanceled(disposeToken);
                await Task.Yield();
            });

            await RunAsyncTest("DatabaseService_GetColumnCollationScopeAsync_ForwardsTokenAndTranslatesAttentionSqlException", async () =>
            {
                using var logger = new LoggerService();
                var attentionSqlEx = TestableDatabaseService.CreateSimulatedSqlException("Operation cancelled by user.");
                using var cts = new CancellationTokenSource();

                var dbService = new TestableDatabaseService(logger)
                {
                    OnOpenConnection = (_, ct) =>
                    {
                        cts.Cancel();
                        if (ct.IsCancellationRequested)
                        {
                            throw attentionSqlEx;
                        }
                        return Task.CompletedTask;
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                bool caughtOperationCanceled = false;
                try
                {
                    await dbService.GetColumnCollationScopeAsync("ScopedDB", "Latin1_General_100_CI_AS", cts.Token);
                }
                catch (OperationCanceledException)
                {
                    caughtOperationCanceled = true;
                }

                Assert(caughtOperationCanceled,
                    "GetColumnCollationScopeAsync must translate attention SqlException to OperationCanceledException when token is cancelled.");
                Assert(dbService.RecordedOpenTokens.Count == 1 && dbService.RecordedOpenTokens[0] == cts.Token,
                    "GetColumnCollationScopeAsync must forward CancellationToken to OpenConnectionAsync.");
            });

            await RunAsyncTest("PreflightValidation_RefreshesTotalAndRetainedColumnCounts_BeforeConfirmationPrompt", async () =>
            {
                var db = new DatabaseInfo { Name = "SchemaDriftDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { db },
                    ColumnScopeToReturn = (10, 0),
                    PreflightReportToReturn = new PreflightReport
                    {
                        DatabaseName = "SchemaDriftDB",
                        UserCharacterColumnCount = 24,
                        RetainedColumnCount = 17
                    }
                };

                int confirmedRetainedCount = -1;
                string confirmedPrompt = string.Empty;
                int observedUserColumnsAtPrompt = -1;

                using var vm = new MainViewModel(mockService)
                {
                    BackupDirectory = "/tmp"
                };
                vm.ConfirmCollationChangeWithScopeHandler = (_, _, retained, message) =>
                {
                    confirmedRetainedCount = retained;
                    confirmedPrompt = message;
                    observedUserColumnsAtPrompt = vm.SelectedDatabase!.UserCharacterColumnCount;
                    return false; // Cancel at prompt after verifying preflight refreshed counts
                };

                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];
                Assert(vm.SelectedDatabase!.UserCharacterColumnCount == 10 && vm.SelectedDatabase.RetainedColumnCount == 0,
                    "Initial selection without TargetCollation should record 10 total and 0 retained columns.");

                vm.TargetCollation = "Latin1_General_100_CI_AS";
                await vm.ProcessCollationChangeAsync();

                Assert(mockService.PreflightCheckCount == 1, "ProcessCollationChangeAsync must run PreflightCheckAsync.");
                Assert(observedUserColumnsAtPrompt == 24,
                    $"PreflightCheckAsync must refresh UserCharacterColumnCount before confirmation prompt, got {observedUserColumnsAtPrompt}.");
                Assert(vm.SelectedDatabase.UserCharacterColumns == "24",
                    $"Expected UserCharacterColumns '24' after preflight refresh, got '{vm.SelectedDatabase.UserCharacterColumns}'.");
                Assert(confirmedRetainedCount == 17 && vm.SelectedDatabase.RetainedColumnCount == 17,
                    $"PreflightCheckAsync must refresh RetainedColumnCount (17) before confirmation prompt, got {confirmedRetainedCount}.");
                Assert(confirmedPrompt.Contains("17 existing character columns", StringComparison.Ordinal),
                    $"Confirmation prompt must disclose refreshed retained column count, got: {confirmedPrompt}");
            });

            RunSyncTest("AppXaml_FluidControlStyles_SecondaryButtonSmall_ComboBoxItem_AndCardHeader_Configured", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");
                Assert(System.IO.File.Exists(appXamlPath), $"App.xaml should exist at {appXamlPath}");

                var doc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(appXamlPath));
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
                var styles = doc.Descendants().Where(e => e.Name.LocalName == "Style").ToList();

                // Requirement 1: SecondaryButtonSmall overrides MinHeight="24" instead of inheriting 36 from PrimaryButton
                var primaryBtnStyle = styles.FirstOrDefault(s => s.Attribute(xNs + "Key")?.Value == "PrimaryButton");
                Assert(primaryBtnStyle != null, "App.xaml must declare PrimaryButton style.");
                var primaryMinHeight = primaryBtnStyle!.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "MinHeight");
                Assert(primaryMinHeight?.Attribute("Value")?.Value == "36", "PrimaryButton must preserve MinHeight=\"36\".");

                var secondarySmallStyle = styles.FirstOrDefault(s => s.Attribute(xNs + "Key")?.Value == "SecondaryButtonSmall");
                Assert(secondarySmallStyle != null, "App.xaml must declare SecondaryButtonSmall style.");
                var smallMinHeight = secondarySmallStyle!.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "MinHeight");
                Assert(smallMinHeight?.Attribute("Value")?.Value == "24",
                    "SecondaryButtonSmall must override MinHeight=\"24\" so utility buttons are not forced to 36 DIP.");

                // Requirement 2: Implicit ComboBoxItem style sets MinHeight="24" and Padding="8,4" for WCAG 2.2 SC 2.5.8
                var comboBoxItemStyle = styles.FirstOrDefault(s =>
                    s.Attribute("TargetType")?.Value == "ComboBoxItem" &&
                    s.Attribute(xNs + "Key") == null);
                Assert(comboBoxItemStyle != null, "App.xaml must declare an implicit Style for ComboBoxItem.");
                var itemMinHeight = comboBoxItemStyle!.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "MinHeight");
                var itemPadding = comboBoxItemStyle.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Padding");
                Assert(itemMinHeight?.Attribute("Value")?.Value == "24",
                    "Implicit ComboBoxItem style must set MinHeight=\"24\" for WCAG 2.2 SC 2.5.8.");
                Assert(itemPadding?.Attribute("Value")?.Value == "8,4",
                    "Implicit ComboBoxItem style must set Padding=\"8,4\".");

                // Requirement 3: CardHeader sets Padding="0" and a wrapping ContentTemplate
                var cardHeaderStyle = styles.FirstOrDefault(s => s.Attribute(xNs + "Key")?.Value == "CardHeader");
                Assert(cardHeaderStyle != null, "App.xaml must declare CardHeader style.");
                var cardHeaderPadding = cardHeaderStyle!.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Padding");
                Assert(cardHeaderPadding?.Attribute("Value")?.Value == "0",
                    "CardHeader style must set Padding=\"0\" to align section headings with form controls.");

                var contentTemplateSetter = cardHeaderStyle.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "ContentTemplate");
                Assert(contentTemplateSetter != null, "CardHeader style must define a ContentTemplate Setter.");
                var templateTextBlock = contentTemplateSetter!.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "TextBlock");
                Assert(templateTextBlock != null && templateTextBlock.Attribute("TextWrapping")?.Value == "Wrap",
                    "CardHeader ContentTemplate must wrap heading text using a TextBlock with TextWrapping=\"Wrap\".");
            });

            RunSyncTest("MainWindowXaml_ProportionalTwoPaneGrid_ScrollableAuth_WrapPanels_AndFluidStatusBar_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                Assert(System.IO.File.Exists(mainWindowXamlPath), $"MainWindow.xaml should exist at {mainWindowXamlPath}");

                var doc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(mainWindowXamlPath));
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
                var window = doc.Root!;

                // Requirement 4: Window MinWidth="640" and MinHeight="420"
                Assert(window.Attribute("MinWidth")?.Value == "640", "MainWindow root Window must set MinWidth=\"640\".");
                Assert(window.Attribute("MinHeight")?.Value == "420", "MainWindow root Window must set MinHeight=\"420\".");

                // Requirement 9: Fluid root Grid with Window Header (row 0), Main Content Grid (row 1), and Status Bar Border (row 2)
                var rootGrid = window.Elements().FirstOrDefault(e => e.Name.LocalName == "Grid");
                Assert(rootGrid != null, "MainWindow must contain root Grid.");
                var rootChildren = rootGrid!.Elements().Where(e => e.Name.LocalName != "Grid.RowDefinitions").ToList();
                Assert(rootChildren.Count == 3, $"Root Grid should contain Window Header Border, Main Content Grid, and Status Bar Border, got {rootChildren.Count}.");
                var windowHeaderBorder = rootChildren[0];
                var mainContentGrid = rootChildren[1];
                var statusBarBorder = rootChildren[2];
                Assert(windowHeaderBorder.Name.LocalName == "Border" && windowHeaderBorder.Attribute("Grid.Row")?.Value == "0",
                    "Window Header Border must be first child in Grid.Row=\"0\".");
                Assert(mainContentGrid.Name.LocalName == "Grid" && mainContentGrid.Attribute("Grid.Row")?.Value == "1",
                    "Main Content Grid must be second child in Grid.Row=\"1\" before Status Bar Border.");
                Assert(mainContentGrid.Attribute("Margin") == null,
                    "Main Content Grid must not hardcode bottom Margin=\"0,0,0,30\" now that Status Bar occupies its own Auto row.");
                Assert(statusBarBorder.Name.LocalName == "Border" && statusBarBorder.Attribute("Grid.Row")?.Value == "2",
                    "Status Bar Border must be third child in Grid.Row=\"2\".");
                Assert(statusBarBorder.Attribute("MinHeight")?.Value == "32" && statusBarBorder.Attribute("Height") == null,
                    "Status Bar Border must set MinHeight=\"32\" without a fixed Height.");

                // Status bar buttons omit fixed Height so SecondaryButtonSmall MinHeight="24" + 2 DIP focus border never clip
                var btnOpenLog = statusBarBorder.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == "btnOpenLog");
                var btnErrorDetails = statusBarBorder.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == "btnErrorDetails");
                Assert(btnOpenLog != null && btnOpenLog.Attribute("Height") == null,
                    "btnOpenLog must omit fixed Height so scaled text and focus borders are unclipped.");
                Assert(btnErrorDetails != null && btnErrorDetails.Attribute("Height") == null,
                    "btnErrorDetails must omit fixed Height so scaled text and focus borders are unclipped.");

                // Requirement 5: Proportional 2* (MinWidth=240, MaxWidth=350) and 3* (MinWidth=340) columns
                var mainCols = mainContentGrid.Elements().FirstOrDefault(e => e.Name.LocalName == "Grid.ColumnDefinitions")
                    ?.Elements().Where(e => e.Name.LocalName == "ColumnDefinition").ToList();
                Assert(mainCols != null && mainCols.Count == 2, "Main Content Grid must declare 2 ColumnDefinitions.");
                Assert(mainCols![0].Attribute("Width")?.Value == "2*" &&
                       mainCols[0].Attribute("MinWidth")?.Value == "240" &&
                       mainCols[0].Attribute("MaxWidth")?.Value == "350",
                    "Left column must configure Width=\"2*\", MinWidth=\"240\", and MaxWidth=\"350\".");
                Assert(mainCols[1].Attribute("Width")?.Value == "3*" &&
                       mainCols[1].Attribute("MinWidth")?.Value == "340",
                    "Right column must configure Width=\"3*\" and MinWidth=\"340\".");

                // Requirement 6: Authentication StackPanel wrapped inside a ScrollViewer with VerticalScrollBarVisibility="Auto"
                var authBorder = mainContentGrid.Elements().FirstOrDefault(e => e.Name.LocalName == "Border" && e.Attribute("Grid.Column")?.Value == "0");
                Assert(authBorder != null, "Authentication Border must exist in Grid.Column=\"0\".");
                var authScrollViewer = authBorder!.Elements().FirstOrDefault(e => e.Name.LocalName == "ScrollViewer");
                Assert(authScrollViewer != null && authScrollViewer.Attribute("VerticalScrollBarVisibility")?.Value == "Auto",
                    "Authentication sidebar must wrap its StackPanel inside a ScrollViewer with VerticalScrollBarVisibility=\"Auto\".");
                Assert(authScrollViewer!.Elements().FirstOrDefault(e => e.Name.LocalName == "StackPanel") != null,
                    "Authentication ScrollViewer must contain the authentication StackPanel.");

                // Requirement 7: WrapPanel rows for both connection and dashboard action buttons
                var preflightButton = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == "btnRunPreflightCheck");
                var processButton = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "Button" &&
                                         (e.Attribute(xNs + "Name")?.Value == "btnProcessCollationChange" ||
                                          StripWpfAccessKey(e.Attribute("Content")?.Value) == "Process Collation Change"));
                var cancelOpButton = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == "btnCancel");
                Assert(processButton?.Parent != null && processButton.Parent.Name.LocalName == "WrapPanel",
                    "Process Collation Change button must be inside a WrapPanel.");
                Assert(preflightButton?.Parent == processButton.Parent && cancelOpButton?.Parent == processButton.Parent,
                    "Run Pre-flight Check, Process Collation Change, and btnCancel must share the same action WrapPanel.");

                // Requirement 8: Metadata label and value TextBlocks set TextWrapping="Wrap"
                var metadataGrid = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "Grid" && e.Attribute(xNs + "Name")?.Value == "MetadataPropertyGrid");
                Assert(metadataGrid != null, "MetadataPropertyGrid must exist in MainWindow.xaml.");
                var metadataTextBlocks = metadataGrid!.Elements().Where(e => e.Name.LocalName == "TextBlock").ToList();
                Assert(metadataTextBlocks.Count == 10, $"Expected 10 metadata TextBlocks, found {metadataTextBlocks.Count}.");
                Assert(metadataTextBlocks.All(tb => tb.Attribute("TextWrapping")?.Value == "Wrap"),
                    "Every metadata label and value TextBlock in MetadataPropertyGrid must set TextWrapping=\"Wrap\".");
            });

            RunSyncTest("ErrorDetailsWindowXaml_MinBounds_WrappingHeader_AndFluidFooterButtons_Configured", () =>
            {
                string errorDetailsXamlPath = ResolveCollationModifierFilePath("ErrorDetailsWindow.xaml");
                Assert(System.IO.File.Exists(errorDetailsXamlPath), $"ErrorDetailsWindow.xaml should exist at {errorDetailsXamlPath}");

                var doc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(errorDetailsXamlPath));
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
                var window = doc.Root!;

                // Requirement 10: MinWidth="420" and MinHeight="260", wrapping header, and fluid button bounds
                Assert(window.Attribute("MinWidth")?.Value == "420", "ErrorDetailsWindow must set MinWidth=\"420\".");
                Assert(window.Attribute("MinHeight")?.Value == "260", "ErrorDetailsWindow must set MinHeight=\"260\".");

                var headerTb = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "TextBlock" && e.Attribute("Grid.Row")?.Value == "0");
                Assert(headerTb != null && headerTb.Attribute("TextWrapping")?.Value == "Wrap",
                    "ErrorDetailsWindow header TextBlock must set TextWrapping=\"Wrap\".");

                var btnCopy = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == "btnCopy");
                var btnClose = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == "btnClose");
                var lblCopiedStatus = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "TextBlock" && e.Attribute(xNs + "Name")?.Value == "lblCopiedStatus");

                Assert(btnCopy != null && btnCopy.Attribute("Width") == null && btnCopy.Attribute("Height") == null,
                    "btnCopy must omit fixed Width and Height so it scales fluidly up to 200% text scale.");
                Assert(btnClose != null && btnClose.Attribute("Width") == null && btnClose.Attribute("Height") == null,
                    "btnClose must omit fixed Width and Height so it scales fluidly up to 200% text scale.");
                Assert(lblCopiedStatus != null && lblCopiedStatus.Attribute("TextWrapping")?.Value == "Wrap",
                    "lblCopiedStatus must set TextWrapping=\"Wrap\".");
                Assert(btnCopy!.Parent != null && btnCopy.Parent.Name.LocalName == "WrapPanel" &&
                       btnClose!.Parent == btnCopy.Parent && lblCopiedStatus!.Parent == btnCopy.Parent,
                    "ErrorDetailsWindow footer controls must share a fluid WrapPanel row to prevent overlap at 420x260 DIP.");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_CancelDuringCollateOnOpenSession_ReusesConnectionWithZeroNewConnectionsAndReportsRestoreProgress", async () =>
            {
                using var logger = new LoggerService();
                var alterStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                var dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    SimulatedPreflightReport = new PreflightReport { DatabaseName = "OpenSessionCancelDB" },
                    OnExecuteCommand = async (cmd, ct) =>
                    {
                        if (cmd.CommandText.Contains("COLLATE"))
                        {
                            alterStarted.TrySetResult(true);
                            await Task.Delay(TimeSpan.FromSeconds(30), ct);
                        }
                        else if (cmd.CommandText.Contains("RESTORE DATABASE"))
                        {
                            TestableDatabaseService.RaiseSimulatedInfoMessage(cmd.Connection!, "65 percent processed.");
                        }
                        return 0;
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                var vm = new MainViewModel(dbService, logger)
                {
                    ConfirmCollationChangeHandler = (_, _) => true
                };
                var dbInfo = new DatabaseInfo { Name = "OpenSessionCancelDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(dbInfo);
                vm.SelectedDatabase = dbInfo;
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = "/tmp";

                int observedRestorePercent = -1;
                string? observedRestoreStatus = null;
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MainViewModel.ProgressPercent) && vm.ProgressPercent == 65)
                    {
                        observedRestorePercent = vm.ProgressPercent;
                    }
                    if (args.PropertyName == nameof(MainViewModel.StatusMessage) && vm.StatusMessage == "Restoring database... 65%")
                    {
                        observedRestoreStatus = vm.StatusMessage;
                    }
                };

                var processTask = vm.ProcessCollationChangeAsync();
                await alterStarted.Task;

                vm.Cancel();
                await processTask;

                Assert(!vm.IsBusy, "IsBusy must be false after cancellation rollback completes.");
                Assert(!vm.HasDetailedError, $"Expected no detailed error after clean rollback, got: '{vm.DetailedError}'");
                Assert(vm.StatusMessage == "Operation cancelled by user.", $"Expected 'Operation cancelled by user.', got '{vm.StatusMessage}'.");
                Assert(observedRestorePercent == 65, $"Expected restore progress 65% from reused SqlConnection InfoMessage, got {observedRestorePercent}.");
                Assert(observedRestoreStatus == "Restoring database... 65%", $"Expected status 'Restoring database... 65%', got '{observedRestoreStatus}'.");

                // 1 connection for BackupDatabaseAsync + 1 connection for AlterCollationWithRollbackAsync = 2 total (0 recovery connections!)
                Assert(dbService.RecordedOpenTokens.Count == 2,
                    $"Expected 0 recovery connections (2 total opens: backup + primary alter), got {dbService.RecordedOpenTokens.Count}.");

                var restoreCommands = dbService.ExecutedCommands.Where(c => c.CommandText.Contains("RESTORE DATABASE")).ToList();
                var multiUserCommands = dbService.ExecutedCommands.Where(c => c.CommandText.Contains("SET MULTI_USER")).ToList();
                var alterCommand = dbService.ExecutedCommands.Single(c => c.CommandText.Contains("COLLATE"));
                var useMasterCommand = dbService.ExecutedCommands.Single(c => c.CommandText == "USE [master];");

                Assert(restoreCommands.Count == 1, $"Expected 1 RESTORE DATABASE command, got {restoreCommands.Count}.");
                Assert(multiUserCommands.Count == 1, $"Expected 1 SET MULTI_USER command, got {multiUserCommands.Count}.");
                Assert(restoreCommands[0].CancellationToken == CancellationToken.None, "Rollback RESTORE DATABASE must use CancellationToken.None.");
                Assert(multiUserCommands[0].CancellationToken == CancellationToken.None, "Rollback SET MULTI_USER must use CancellationToken.None.");
                Assert(ReferenceEquals(alterCommand.Connection, useMasterCommand.Connection) &&
                       ReferenceEquals(alterCommand.Connection, restoreCommands[0].Connection) &&
                       ReferenceEquals(alterCommand.Connection, multiUserCommands[0].Connection),
                    "Open-session cancellation rollback must execute USE [master], RESTORE DATABASE, and SET MULTI_USER on the same SqlConnection.");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_SqlErrorDuringCollateOnOpenSession_RestoresAndSetsMultiUserOnExistingSessionWithZeroNewConnections", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    SimulatedPreflightReport = new PreflightReport { DatabaseName = "OpenSessionErrorDB" },
                    OnExecuteCommand = (cmd, _) =>
                    {
                        if (cmd.CommandText.Contains("COLLATE"))
                        {
                            throw TestableDatabaseService.CreateSimulatedSqlException(
                                "The object 'CK_Orders_Code' is dependent on database collation. Password=SuperSecretPassword123;");
                        }
                        if (cmd.CommandText.Contains("RESTORE DATABASE"))
                        {
                            TestableDatabaseService.RaiseSimulatedInfoMessage(cmd.Connection!, "100 percent processed.");
                        }
                        return Task.FromResult(0);
                    }
                };
                dbService.SetConnectionString("localhost", "SQL Server Authentication", "sa", "SuperSecretPassword123", trustServerCertificate: true);

                var vm = new MainViewModel(dbService, logger)
                {
                    ConfirmCollationChangeHandler = (_, _) => true
                };
                var dbInfo = new DatabaseInfo { Name = "OpenSessionErrorDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(dbInfo);
                vm.SelectedDatabase = dbInfo;
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                vm.BackupDirectory = "/tmp";

                await vm.ProcessCollationChangeAsync();

                Assert(!vm.IsBusy, "IsBusy must reset to false after error rollback.");
                Assert(dbService.RecordedOpenTokens.Count == 2,
                    $"Expected 0 recovery connections on open-session SQL error (2 total: backup + alter), got {dbService.RecordedOpenTokens.Count}.");

                var restoreCommands = dbService.ExecutedCommands.Where(c => c.CommandText.Contains("RESTORE DATABASE")).ToList();
                var multiUserCommands = dbService.ExecutedCommands.Where(c => c.CommandText.Contains("SET MULTI_USER")).ToList();
                var alterCommand = dbService.ExecutedCommands.Single(c => c.CommandText.Contains("COLLATE"));

                Assert(restoreCommands.Count == 1, $"Expected 1 RESTORE DATABASE command, got {restoreCommands.Count}.");
                Assert(multiUserCommands.Count == 1, $"Expected 1 SET MULTI_USER command (skipping pre-restore MULTI_USER), got {multiUserCommands.Count}.");
                Assert(ReferenceEquals(alterCommand.Connection, restoreCommands[0].Connection) &&
                       ReferenceEquals(alterCommand.Connection, multiUserCommands[0].Connection),
                    "SQL error rollback must reuse the open primary SqlConnection.");

                Assert(vm.StatusMessage.Contains("Database restored to MULTI_USER mode successfully"),
                    $"Expected MULTI_USER restore confirmation in StatusMessage, got: '{vm.StatusMessage}'");
                Assert(!vm.StatusMessage.Contains("SuperSecretPassword123", StringComparison.Ordinal),
                    "StatusMessage must redact credentials via ErrorFormattingHelper.");
                Assert(vm.DetailedError != null && !vm.DetailedError.Contains("SuperSecretPassword123", StringComparison.Ordinal),
                    "DetailedError must redact credentials via ErrorFormattingHelper.");
            });

            await RunAsyncTest("AlterCollationWithRollbackAsync_RestoreFailsOnOpenSession_RunsEmergencyMultiUserOnSameOpenConnection", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    OnExecuteCommand = (cmd, _) =>
                    {
                        if (cmd.CommandText.Contains("COLLATE"))
                        {
                            throw new InvalidOperationException("Schema dependency blocked COLLATE.");
                        }
                        if (cmd.CommandText.Contains("RESTORE DATABASE"))
                        {
                            throw new InvalidOperationException("Backup file corrupted during RESTORE DATABASE.");
                        }
                        return Task.FromResult(0);
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                var result = await dbService.AlterCollationWithRollbackAsync(
                    "OpenRestoreFailDB",
                    "Latin1_General_100_CI_AS",
                    "/tmp/OpenRestoreFailDB.bak");

                Assert(!result.Succeeded, "Result.Succeeded must be false.");
                Assert(result.SingleUserStarted, "Result.SingleUserStarted must be true.");
                Assert(result.RollbackAttempted, "Result.RollbackAttempted must be true.");
                Assert(!result.RollbackSucceeded, "Result.RollbackSucceeded must be false when RESTORE DATABASE throws.");
                Assert(result.MultiUserRestored, "Result.MultiUserRestored must be true when emergency SET MULTI_USER succeeds on open connection.");
                Assert(result.RollbackException != null && result.RollbackException.Message.Contains("Backup file corrupted"),
                    "Result.RollbackException must preserve the restore failure.");
                Assert(dbService.RecordedOpenTokens.Count == 1,
                    $"Expected 0 new connections when RESTORE DATABASE fails on an open session, got {dbService.RecordedOpenTokens.Count - 1} extra.");

                var multiUserCommands = dbService.ExecutedCommands.Where(c => c.CommandText.Contains("SET MULTI_USER")).ToList();
                var alterCommand = dbService.ExecutedCommands.Single(c => c.CommandText.Contains("COLLATE"));
                Assert(multiUserCommands.Count == 1, $"Expected 1 emergency SET MULTI_USER command, got {multiUserCommands.Count}.");
                Assert(ReferenceEquals(alterCommand.Connection, multiUserCommands[0].Connection),
                    "Emergency SET MULTI_USER after restore failure must execute on the same open SqlConnection.");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_NetworkLossDuringCancelAndFailure_AttemptsAtMostOneRecoveryOpenAndShowsLockWarning", async () =>
            {
                // 1. Network loss during cancellation
                using (var logger = new LoggerService())
                {
                    var alterStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    int primaryOpens = 0;
                    int recoveryOpens = 0;

                    TestableDatabaseService? cancelDbService = null;
                    cancelDbService = new TestableDatabaseService(logger)
                    {
                        SimulatedPreflightReport = new PreflightReport { DatabaseName = "NetDropCancelDB" },
                        OnOpenConnection = (_, ct) =>
                        {
                            if (ct.CanBeCanceled)
                            {
                                primaryOpens++;
                                return Task.CompletedTask;
                            }

                            recoveryOpens++;
                            throw TestableDatabaseService.CreateSimulatedSqlException(
                                "A network-related or instance-specific error occurred while establishing a connection to SQL Server.");
                        },
                        OnExecuteCommand = async (cmd, ct) =>
                        {
                            if (cmd.CommandText.Contains("COLLATE"))
                            {
                                alterStarted.TrySetResult(true);
                                try
                                {
                                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                                }
                                catch (OperationCanceledException)
                                {
                                    cancelDbService!.SimulateConnectionClosed(cmd.Connection);
                                    throw;
                                }
                            }
                            return 0;
                        }
                    };
                    cancelDbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                    var cancelVm = new MainViewModel(cancelDbService, logger)
                    {
                        ConfirmCollationChangeHandler = (_, _) => true,
                        BackupDirectory = "/tmp"
                    };
                    var dbInfo = new DatabaseInfo { Name = "NetDropCancelDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                    cancelVm.Databases.Add(dbInfo);
                    cancelVm.SelectedDatabase = dbInfo;
                    cancelVm.TargetCollation = "Latin1_General_100_CI_AS";

                    var processTask = cancelVm.ProcessCollationChangeAsync();
                    await alterStarted.Task;
                    cancelVm.Cancel();
                    await processTask;

                    Assert(primaryOpens == 2, $"Expected 2 primary opens (backup + alter), got {primaryOpens}.");
                    Assert(recoveryOpens == 1, $"Expected at most 1 recovery OpenConnectionAsync on network loss during cancel, got {recoveryOpens}.");
                    Assert(!cancelVm.IsBusy, "MainViewModel.IsBusy must be false after single failed recovery connection attempt.");
                    Assert(cancelVm.StatusMessage.Contains("WARNING: Database remains locked in SINGLE_USER mode."),
                        $"Expected SINGLE_USER lock warning on network loss during cancel, got: '{cancelVm.StatusMessage}'");
                }

                // 2. Network loss during alteration failure
                using (var logger = new LoggerService())
                {
                    int recoveryOpens = 0;
                    TestableDatabaseService? errorDbService = null;
                    errorDbService = new TestableDatabaseService(logger)
                    {
                        SimulatedPreflightReport = new PreflightReport { DatabaseName = "NetDropErrorDB" },
                        OnOpenConnection = (_, ct) =>
                        {
                            if (!ct.CanBeCanceled)
                            {
                                recoveryOpens++;
                                throw TestableDatabaseService.CreateSimulatedSqlException(
                                    "TCP Provider: An existing connection was forcibly closed by the remote host.");
                            }
                            return Task.CompletedTask;
                        },
                        OnExecuteCommand = (cmd, _) =>
                        {
                            if (cmd.CommandText.Contains("COLLATE"))
                            {
                                errorDbService!.SimulateConnectionClosed(cmd.Connection);
                                throw TestableDatabaseService.CreateSimulatedSqlException(
                                    "Transport-level error has occurred when receiving results from the server.");
                            }
                            return Task.FromResult(0);
                        }
                    };
                    errorDbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                    var errorVm = new MainViewModel(errorDbService, logger)
                    {
                        ConfirmCollationChangeHandler = (_, _) => true,
                        BackupDirectory = "/tmp"
                    };
                    var dbInfo = new DatabaseInfo { Name = "NetDropErrorDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                    errorVm.Databases.Add(dbInfo);
                    errorVm.SelectedDatabase = dbInfo;
                    errorVm.TargetCollation = "Latin1_General_100_CI_AS";

                    await errorVm.ProcessCollationChangeAsync();

                    Assert(recoveryOpens == 1, $"Expected at most 1 recovery OpenConnectionAsync on network loss during error, got {recoveryOpens}.");
                    Assert(!errorVm.IsBusy, "MainViewModel.IsBusy must be false after single failed recovery connection attempt.");
                    Assert(errorVm.StatusMessage.Contains("WARNING: Database remains locked in SINGLE_USER mode."),
                        $"Expected SINGLE_USER lock warning on network loss during error, got: '{errorVm.StatusMessage}'");
                }
            });

            await RunAsyncTest("DatabaseService_OpenConnectionFailureBeforeSingleUser_SkipsRestoreAndSkipsMultiUserReset", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger)
                {
                    SimulatedPreflightReport = new PreflightReport { DatabaseName = "OpenFailBeforeSingleUserDB" },
                    OnOpenConnection = (_, _) =>
                    {
                        throw TestableDatabaseService.CreateSimulatedSqlException("Login failed or server unreachable before SINGLE_USER.");
                    }
                };
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

                // 1. AlterCollationWithRollbackAsync
                var result = await dbService.AlterCollationWithRollbackAsync(
                    "OpenFailBeforeSingleUserDB",
                    "Latin1_General_100_CI_AS",
                    "/tmp/OpenFailBeforeSingleUserDB.bak");

                Assert(!result.Succeeded, "AlterCollationWithRollbackAsync must report Succeeded == false when OpenConnectionAsync fails.");
                Assert(!result.SingleUserStarted, "SingleUserStarted must be false when OpenConnectionAsync fails.");
                Assert(!result.RollbackAttempted, "RollbackAttempted must be false when OpenConnectionAsync fails.");
                Assert(result.MultiUserRestored, "MultiUserRestored must remain true because database never left MULTI_USER.");
                Assert(dbService.RecordedOpenTokens.Count == 1, $"Expected 1 OpenConnectionAsync attempt (no recovery open), got {dbService.RecordedOpenTokens.Count}.");
                Assert(dbService.ExecutedCommands.Count == 0, $"Expected 0 SQL commands when OpenConnectionAsync fails, got {dbService.ExecutedCommands.Count}.");

                // 2. Standalone AlterCollationAsync
                dbService.RecordedOpenTokens.Clear();
                dbService.ExecutedCommands.Clear();
                Exception? standaloneAlterEx = null;
                try
                {
                    await dbService.AlterCollationAsync("OpenFailBeforeSingleUserDB", "Latin1_General_100_CI_AS");
                }
                catch (Exception ex)
                {
                    standaloneAlterEx = ex;
                }

                Assert(standaloneAlterEx is SqlException, $"Standalone AlterCollationAsync must rethrow primary open exception without AggregateException, got {standaloneAlterEx?.GetType().Name}.");
                Assert(dbService.RecordedOpenTokens.Count == 1, "Standalone AlterCollationAsync must skip TrySetMultiUserAsync when OpenConnectionAsync fails.");
                Assert(dbService.ExecutedCommands.Count == 0, "Standalone AlterCollationAsync must execute 0 commands when OpenConnectionAsync fails.");

                // 3. Standalone RestoreDatabaseAsync
                dbService.RecordedOpenTokens.Clear();
                dbService.ExecutedCommands.Clear();
                Exception? standaloneRestoreEx = null;
                try
                {
                    await dbService.RestoreDatabaseAsync("OpenFailBeforeSingleUserDB", "/tmp/OpenFailBeforeSingleUserDB.bak");
                }
                catch (Exception ex)
                {
                    standaloneRestoreEx = ex;
                }

                Assert(standaloneRestoreEx is SqlException, $"Standalone RestoreDatabaseAsync must rethrow primary open exception without AggregateException, got {standaloneRestoreEx?.GetType().Name}.");
                Assert(dbService.RecordedOpenTokens.Count == 1, "Standalone RestoreDatabaseAsync must skip TrySetMultiUserAsync when OpenConnectionAsync fails.");
                Assert(dbService.ExecutedCommands.Count == 0, "Standalone RestoreDatabaseAsync must execute 0 commands when OpenConnectionAsync fails.");

                // 4. Standalone AlterCollationAsync & RestoreDatabaseAsync reuse open connection for emergency MULTI_USER when SINGLE_USER did start
                var openReuseService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    OnExecuteCommand = (cmd, _) =>
                    {
                        if (cmd.CommandText.Contains("COLLATE") || cmd.CommandText.Contains("RESTORE DATABASE"))
                        {
                            throw new InvalidOperationException("Simulated command failure on open connection.");
                        }
                        return Task.FromResult(0);
                    }
                };
                openReuseService.SetConnectionString("localhost", "Windows Authentication", "", "");

                try { await openReuseService.AlterCollationAsync("ReuseOpenDB", "Latin1_General_100_CI_AS"); } catch (InvalidOperationException) { }
                Assert(openReuseService.RecordedOpenTokens.Count == 1, $"Standalone AlterCollationAsync must reuse open connection for emergency MULTI_USER, got {openReuseService.RecordedOpenTokens.Count} opens.");
                Assert(openReuseService.ExecutedCommands.Count(c => c.CommandText.Contains("SET MULTI_USER")) == 1, "Expected 1 emergency SET MULTI_USER on reused connection.");

                openReuseService.RecordedOpenTokens.Clear();
                openReuseService.ExecutedCommands.Clear();
                try { await openReuseService.RestoreDatabaseAsync("ReuseOpenDB", "/tmp/ReuseOpenDB.bak"); } catch (InvalidOperationException) { }
                Assert(openReuseService.RecordedOpenTokens.Count == 1, $"Standalone RestoreDatabaseAsync must reuse open connection for emergency MULTI_USER, got {openReuseService.RecordedOpenTokens.Count} opens.");
                Assert(openReuseService.ExecutedCommands.Count(c => c.CommandText.Contains("SET MULTI_USER")) == 1, "Expected 1 emergency SET MULTI_USER on reused connection.");
            });

            await RunAsyncTest("AlterCollationWithRollbackAsync_PreservesMandatoryEncryptAndTrustServerCertificateOnPrimaryAndRecoveryConnections", async () =>
            {
                using var logger = new LoggerService();
                TestableDatabaseService? dbService = null;
                dbService = new TestableDatabaseService(logger)
                {
                    SimulateConnectionOpen = true,
                    OnExecuteCommand = (cmd, _) =>
                    {
                        if (cmd.CommandText.Contains("COLLATE"))
                        {
                            dbService!.SimulateConnectionClosed(cmd.Connection);
                            throw new InvalidOperationException("Simulated session drop during COLLATE.");
                        }
                        return Task.FromResult(0);
                    }
                };
                dbService.SetConnectionString("sql-prod.internal", "SQL Server Authentication", "adminUser", "P@ssw0rd!", trustServerCertificate: true);

                var result = await dbService.AlterCollationWithRollbackAsync(
                    "TlsVerifyDB",
                    "Latin1_General_100_CI_AS",
                    "/tmp/TlsVerifyDB.bak");

                Assert(result.RollbackSucceeded && result.MultiUserRestored, "Expected recovery connection rollback to succeed.");
                Assert(dbService.OpenedConnectionStrings.Count == 2, $"Expected primary + 1 recovery SqlConnection, got {dbService.OpenedConnectionStrings.Count}.");
                Assert(!ReferenceEquals(dbService.OpenedConnections[0], dbService.OpenedConnections[1]),
                    "Recovery connection must be a distinct SqlConnection instance when primary session closed.");
                foreach (var connStr in dbService.OpenedConnectionStrings)
                {
                    var builder = new SqlConnectionStringBuilder(connStr);
                    Assert(builder.Encrypt == SqlConnectionEncryptOption.Mandatory,
                        $"Expected Encrypt=Mandatory on connection, got {builder.Encrypt}.");
                    Assert(builder.TrustServerCertificate == true,
                        $"Expected TrustServerCertificate=true on connection, got {builder.TrustServerCertificate}.");
                    Assert(builder.InitialCatalog == "master",
                        $"Expected InitialCatalog='master' on connection, got '{builder.InitialCatalog}'.");
                }

                dbService.OpenedConnections.Clear();
                dbService.OpenedConnectionStrings.Clear();
                dbService.SetConnectionString("sql-prod.internal", "Windows Authentication", "", "", trustServerCertificate: false);

                var defaultCertResult = await dbService.AlterCollationWithRollbackAsync(
                    "TlsVerifyDB",
                    "Latin1_General_100_CI_AS",
                    "/tmp/TlsVerifyDB.bak");

                Assert(defaultCertResult.RollbackSucceeded && defaultCertResult.MultiUserRestored, "Expected recovery connection rollback to succeed with TrustServerCertificate=false.");
                Assert(dbService.OpenedConnectionStrings.Count == 2, $"Expected primary + 1 recovery SqlConnection, got {dbService.OpenedConnectionStrings.Count}.");
                foreach (var connStr in dbService.OpenedConnectionStrings)
                {
                    var builder = new SqlConnectionStringBuilder(connStr);
                    Assert(builder.Encrypt == SqlConnectionEncryptOption.Mandatory,
                        $"Expected Encrypt=Mandatory on connection, got {builder.Encrypt}.");
                    Assert(builder.TrustServerCertificate == false,
                        $"Expected TrustServerCertificate=false on connection, got {builder.TrustServerCertificate}.");
                    Assert(builder.InitialCatalog == "master",
                        $"Expected InitialCatalog='master' on connection, got '{builder.InitialCatalog}'.");
                }
            });

            await RunAsyncTest("MainViewModel_BackupDirectory_StartsEmptyWithoutClientFallback_AndStaysEmptyWhenServerDefaultBlank", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "InventoryDB", Collation = "SQL_Latin1_General_CP1_CI_AS" }
                    },
                    DefaultBackupDirectoryToReturn = string.Empty
                };

                var vm = new MainViewModel(mockService);
                Assert(vm.BackupDirectory == string.Empty,
                    $"BackupDirectory must start empty rather than client MyDocuments fallback, got '{vm.BackupDirectory}'.");

                await vm.ConnectAsync();
                Assert(vm.BackupDirectory == string.Empty,
                    $"BackupDirectory must remain empty when SQL Server returns no default backup path, got '{vm.BackupDirectory}'.");

                // Connecting to a server with a valid default backup path populates it
                vm.Disconnect();
                mockService.DefaultBackupDirectoryToReturn = @"D:\SQLServer\Backups";
                await vm.ConnectAsync();
                Assert(vm.BackupDirectory == @"D:\SQLServer\Backups",
                    $"Expected server default backup path 'D:\\SQLServer\\Backups', got '{vm.BackupDirectory}'.");

                // Reconnecting (without custom user input) to a server that returns null/empty resets BackupDirectory to empty
                vm.Disconnect();
                mockService.DefaultBackupDirectoryToReturn = null;
                await vm.ConnectAsync();
                Assert(vm.BackupDirectory == string.Empty,
                    $"Reconnecting to a server with no default backup path must clear non-custom BackupDirectory to empty, got '{vm.BackupDirectory}'.");
            });

            await RunAsyncTest("MainViewModel_CanProcessCollationChange_RequiresNonEmptyBackupDirectory_WhileRunPreflightCheckRemainsEnabled", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "OrdersDB", Collation = "SQL_Latin1_General_CP1_CI_AS" }
                    },
                    DefaultBackupDirectoryToReturn = string.Empty
                };

                var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                Assert(!vm.ProcessCommand.CanExecute(null),
                    "ProcessCommand must be disabled when BackupDirectory is empty.");
                Assert(vm.RunPreflightCheckCommand.CanExecute(null),
                    "RunPreflightCheckCommand must remain enabled when BackupDirectory is empty so users can surface inline guidance.");

                vm.BackupDirectory = "   ";
                Assert(!vm.ProcessCommand.CanExecute(null),
                    "ProcessCommand must remain disabled when BackupDirectory contains only whitespace.");

                vm.BackupDirectory = @"E:\SQLBackups";
                Assert(vm.ProcessCommand.CanExecute(null),
                    "ProcessCommand must enable once BackupDirectory, SelectedDatabase, and TargetCollation are populated.");

                vm.BackupDirectory = string.Empty;
                Assert(!vm.ProcessCommand.CanExecute(null),
                    "ProcessCommand must disable immediately when BackupDirectory is cleared.");
                Assert(vm.RunPreflightCheckCommand.CanExecute(null),
                    "RunPreflightCheckCommand must stay enabled when BackupDirectory is cleared.");
            });

            await RunAsyncTest("DatabaseService_PreflightCheckAsync_UnconditionallyRejectsBlankInputs_WithoutOpeningSqlConnection", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger);
                dbService.SetConnectionString("sql-host-01", "Windows Authentication", "", "");

                // 1. Both inputs blank
                var bothBlankReport = await dbService.PreflightCheckAsync("TestDB", "   ", "");
                Assert(bothBlankReport.HasBlockingConditions, "Blank inputs must produce a blocked pre-flight report.");
                Assert(bothBlankReport.StatusBadgeText == "BLOCKED", $"Expected StatusBadgeText 'BLOCKED', got '{bothBlankReport.StatusBadgeText}'.");
                Assert(bothBlankReport.ValidationErrors.Count == 2, $"Expected 2 validation errors when both inputs are blank, got {bothBlankReport.ValidationErrors.Count}.");
                Assert(bothBlankReport.ValidationErrors.Any(e => e.Contains("Backup Directory (Server Host)", StringComparison.Ordinal)),
                    "Missing backup directory error must name 'Backup Directory (Server Host)'.");
                Assert(bothBlankReport.ValidationErrors.Any(e => e.Contains("New Collation Name", StringComparison.Ordinal)),
                    "Missing collation error must name 'New Collation Name'.");
                Assert(bothBlankReport.PassedChecks.Count == 0,
                    $"Short-circuited pre-flight report must have 0 PassedChecks, got {bothBlankReport.PassedChecks.Count}.");
                Assert(dbService.RecordedOpenTokens.Count == 0 && dbService.GetSupportedCollationsCallCount == 0,
                    "Both-blank pre-flight check must short-circuit without opening any SQL connection.");

                // 2. Only BackupDirectory blank
                var missingBackupDirReport = await dbService.PreflightCheckAsync("TestDB", "", "Latin1_General_100_CI_AS");
                Assert(missingBackupDirReport.HasBlockingConditions, "Blank BackupDirectory must block pre-flight check.");
                Assert(missingBackupDirReport.ValidationErrors.Count == 1 &&
                       missingBackupDirReport.ValidationErrors[0].Contains("Backup Directory (Server Host)", StringComparison.Ordinal),
                    "Missing BackupDirectory must report clear validation error.");
                Assert(dbService.RecordedOpenTokens.Count == 0,
                    "Blank BackupDirectory must short-circuit before opening batched pre-flight SQL connection.");

                // 3. Only TargetCollation blank
                var missingCollationReport = await dbService.PreflightCheckAsync("TestDB", @"D:\SQLBackups", "  ");
                Assert(missingCollationReport.HasBlockingConditions, "Blank TargetCollation must block pre-flight check.");
                Assert(missingCollationReport.ValidationErrors.Count == 1 &&
                       missingCollationReport.ValidationErrors[0].Contains("New Collation Name", StringComparison.Ordinal),
                    "Missing TargetCollation must report clear validation error.");
                Assert(dbService.RecordedOpenTokens.Count == 0,
                    "Blank TargetCollation must short-circuit before opening batched pre-flight SQL connection.");
            });

            RunSyncTest("DatabaseService_NormalizeBackupDirectoryForServerCheck_PreservesRootsAndTrimsTrailingSlashes", () =>
            {
                Assert(DatabaseService.NormalizeBackupDirectoryForServerCheck(@"C:\") == @"C:\", "Drive root C:\\ must be preserved.");
                Assert(DatabaseService.NormalizeBackupDirectoryForServerCheck(@"d:///") == @"d:\", "Drive root with slashes must normalize to d:\\.");
                Assert(DatabaseService.NormalizeBackupDirectoryForServerCheck("/") == "/", "Linux root / must be preserved.");
                Assert(DatabaseService.NormalizeBackupDirectoryForServerCheck("///") == "/", "Multiple Linux root slashes must normalize to /.");
                Assert(DatabaseService.NormalizeBackupDirectoryForServerCheck(@"D:\SQLBackups\") == @"D:\SQLBackups", "Windows folder trailing backslash must be trimmed.");
                Assert(DatabaseService.NormalizeBackupDirectoryForServerCheck("/var/opt/mssql/backup/") == "/var/opt/mssql/backup", "Linux folder trailing slash must be trimmed.");
                Assert(DatabaseService.NormalizeBackupDirectoryForServerCheck(@"\\fileserver\sqlbackups\") == @"\\fileserver\sqlbackups", "UNC path trailing backslash must be trimmed.");
            });

            await RunAsyncTest("DatabaseService_PreflightCheckAsync_VerifiesBackupDirectoryViaSingleBatchedQuery_AndPopulatesDynamicPassedChecks", async () =>
            {
                using var logger = new LoggerService();
                int nextFileExists = 1;
                int nextIsDirectory = 1;

                var dbService = new TestableDatabaseService(logger)
                {
                    OnExecuteReader = (_, _) => Task.FromResult(TestableDatabaseService.CreatePreflightDataReader(
                        permissions: new[] { "ALTER", "BACKUP DATABASE" },
                        currentCollation: "SQL_Latin1_General_CP1_CI_AS",
                        userCharacterColumnCount: 12,
                        retainedColumnCount: 12,
                        fileExists: nextFileExists,
                        fileIsDirectory: nextIsDirectory))
                };
                dbService.SetConnectionString("sql-prod-01", "Windows Authentication", "", "");

                // Unverified report starts with empty PassedChecks
                var unexecutedReport = new PreflightReport();
                Assert(unexecutedReport.PassedChecks.Count == 0,
                    $"Unexecuted PreflightReport must have 0 PassedChecks, got {unexecutedReport.PassedChecks.Count}.");

                // 1. Existing directory on SQL Server host -> PASSED in a single batched query
                var passedReport = await dbService.PreflightCheckAsync("CustomerDB", "/var/opt/mssql/backup/", "Latin1_General_100_CI_AS");
                Assert(dbService.ExecutedReaderCommands.Count == 1,
                    $"PreflightCheckAsync must execute exactly 1 batched reader query, got {dbService.ExecutedReaderCommands.Count}.");
                var recordedCmd = dbService.ExecutedReaderCommands[0];
                Assert(recordedCmd.CommandText.Contains("FROM sys.dm_os_file_exists(@BackupDirectory)", StringComparison.Ordinal),
                    "Batched pre-flight SQL must verify backup directory via sys.dm_os_file_exists(@BackupDirectory).");
                var backupParam = recordedCmd.Parameters.FirstOrDefault(p => p.ParameterName == "@BackupDirectory");
                Assert(backupParam != null && Equals(backupParam.Value, "/var/opt/mssql/backup"),
                    $"Expected normalized @BackupDirectory '/var/opt/mssql/backup', got '{backupParam?.Value}'.");

                Assert(passedReport.IsValid && passedReport.StatusBadgeText == "PASSED",
                    "Pre-flight check must pass when all database, collation, and server backup directory checks pass.");
                Assert(passedReport.PassedChecks.Count == 5,
                    $"Expected 5 dynamic PassedChecks, got {passedReport.PassedChecks.Count}.");
                Assert(passedReport.PassedChecks.Contains("Target collation 'Latin1_General_100_CI_AS' verified on SQL Server."),
                    "PassedChecks must dynamically name verified target collation.");
                Assert(passedReport.PassedChecks.Contains("Backup directory '/var/opt/mssql/backup/' verified on SQL Server host.") ||
                       passedReport.PassedChecks.Contains("Backup directory '/var/opt/mssql/backup' verified on SQL Server host."),
                    "PassedChecks must dynamically name verified server backup directory.");
                Assert(passedReport.GetDiagnosticSummary().Contains("[Passed Checks (5)]", StringComparison.Ordinal),
                    "GetDiagnosticSummary must list dynamic passed checks.");

                // 2. Non-existent directory on SQL Server host -> BLOCKED with explicit server host message
                nextFileExists = 0;
                nextIsDirectory = 0;
                var missingDirReport = await dbService.PreflightCheckAsync("CustomerDB", @"Z:\MissingServerFolder", "Latin1_General_100_CI_AS");
                Assert(dbService.ExecutedReaderCommands.Count == 2,
                    "Second pre-flight check must also execute as a single batched SQL query.");
                Assert(missingDirReport.HasBlockingConditions && missingDirReport.StatusBadgeText == "BLOCKED",
                    "Missing server backup directory must block pre-flight check.");
                Assert(missingDirReport.ValidationErrors.Any(e =>
                        e.Contains(@"Z:\MissingServerFolder", StringComparison.Ordinal) &&
                        e.Contains("does not exist on SQL Server host 'sql-prod-01'", StringComparison.Ordinal)),
                    $"Expected missing server directory error naming path and host, got: {string.Join(" | ", missingDirReport.ValidationErrors)}");
                Assert(!missingDirReport.PassedChecks.Any(c => c.Contains("Backup directory", StringComparison.Ordinal)),
                    "Missing backup directory must NOT appear in PassedChecks.");

                // 3. Path points to a file instead of a directory on SQL Server host -> BLOCKED
                nextFileExists = 1;
                nextIsDirectory = 0;
                var fileInsteadOfDirReport = await dbService.PreflightCheckAsync("CustomerDB", @"D:\Backups\existing.bak", "Latin1_General_100_CI_AS");
                Assert(fileInsteadOfDirReport.HasBlockingConditions,
                    "Backup directory pointing to a file on the SQL Server host must block pre-flight check.");
                Assert(fileInsteadOfDirReport.ValidationErrors.Any(e =>
                        e.Contains(@"D:\Backups\existing.bak", StringComparison.Ordinal) &&
                        e.Contains("points to a file rather than a directory on SQL Server host 'sql-prod-01'", StringComparison.Ordinal)),
                    $"Expected file-not-directory error naming path and host, got: {string.Join(" | ", fileInsteadOfDirReport.ValidationErrors)}");
            });

            await RunAsyncTest("ProcessCollationChangeAsync_WhenBackupDirectoryMissingOnServer_BlocksBeforeSingleUserConfirmationPrompt", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger)
                {
                    OnExecuteReader = (_, _) => Task.FromResult(TestableDatabaseService.CreatePreflightDataReader(
                        permissions: new[] { "ALTER", "BACKUP DATABASE" },
                        currentCollation: "SQL_Latin1_General_CP1_CI_AS",
                        userCharacterColumnCount: 5,
                        retainedColumnCount: 5,
                        fileExists: 0,
                        fileIsDirectory: 0))
                };
                dbService.SetConnectionString("sql-prod-02", "Windows Authentication", "", "");

                var vm = new MainViewModel(dbService);
                bool confirmationPromptShown = false;
                vm.ConfirmCollationChangeHandler = (_, _) =>
                {
                    confirmationPromptShown = true;
                    return true;
                };
                vm.ConfirmCollationChangeWithScopeHandler = (_, _, _, _) =>
                {
                    confirmationPromptShown = true;
                    return true;
                };

                var targetDb = new DatabaseInfo { Name = "BillingDB", Collation = "SQL_Latin1_General_CP1_CI_AS", Size = "200 MB" };
                vm.Databases.Add(targetDb);
                vm.SelectedDatabase = targetDb;
                vm.BackupDirectory = @"D:\NonExistentServerBackups";
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                await vm.ProcessCollationChangeAsync();

                Assert(!confirmationPromptShown,
                    "Missing server backup directory must block BEFORE showing the SINGLE_USER confirmation dialog.");
                Assert(dbService.ExecutedCommands.Count == 0,
                    "Missing server backup directory must block before executing BACKUP DATABASE or ALTER DATABASE.");
                Assert(vm.HasPreflightReport && vm.CurrentPreflightReport != null && vm.CurrentPreflightReport.HasBlockingConditions,
                    "ProcessCollationChangeAsync must surface the blocked pre-flight report inline.");
                Assert(vm.PreflightStatusText == "BLOCKED", $"Expected PreflightStatusText 'BLOCKED', got '{vm.PreflightStatusText}'.");
                Assert(vm.CurrentPreflightReport!.ValidationErrors.Any(e => e.Contains(@"D:\NonExistentServerBackups", StringComparison.Ordinal)),
                    "Inline pre-flight report must identify the missing server backup directory.");
            });

            RunSyncTest("MainWindowXaml_BackupDirectoryHint_DeclaresServerHostGuidanceAndPreservesAccessibilityInvariants", () =>
            {
                string xamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                var doc = System.Xml.Linq.XDocument.Load(xamlPath);
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";

                var hintTextBlock = doc.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "TextBlock" &&
                                         (string?)e.Attribute(xNs + "Name") == "BackupDirectoryHintText");
                Assert(hintTextBlock != null, "MainWindow.xaml must declare BackupDirectoryHintText helper TextBlock.");
                string? hintText = (string?)hintTextBlock!.Attribute("Text");
                Assert(hintText == "Evaluated on the SQL Server host filesystem, not this client machine.",
                    $"Unexpected BackupDirectoryHintText copy: '{hintText}'.");
                Assert((string?)hintTextBlock.Attribute("TextWrapping") == "Wrap",
                    "BackupDirectoryHintText must set TextWrapping='Wrap' for narrow viewports.");
                Assert(hintTextBlock.Attribute("Foreground") == null,
                    "BackupDirectoryHintText must inherit PrimaryTextBrush (#334155) rather than hardcoding a low-contrast gray.");
            });

            RunSyncTest("RelayCommand_Execute_ChecksPredicateBeforeRunning_AndRaisesImmediateCanExecuteChanged", () =>
            {
                bool allowExecute = false;
                int runCount = 0;
                var command = new RelayCommand(_ => runCount++, _ => allowExecute);

                int canExecuteChangedCount = 0;
                EventHandler handler = (_, _) => canExecuteChangedCount++;
                command.CanExecuteChanged += handler;

                Assert(!command.CanExecute(null), "Disabled RelayCommand must report CanExecute == false.");
                command.Execute(null);
                Assert(runCount == 0, "Calling Execute on a disabled RelayCommand must do nothing.");

                allowExecute = true;
                command.RaiseCanExecuteChanged();
                Assert(canExecuteChangedCount == 1, $"RaiseCanExecuteChanged must fire synchronously on net8.0, got {canExecuteChangedCount}.");
                Assert(command.CanExecute(null), "Enabled RelayCommand must report CanExecute == true.");

                command.Execute(null);
                Assert(runCount == 1, "Enabled RelayCommand must invoke execute delegate once.");

                command.CanExecuteChanged -= handler;
                command.RaiseCanExecuteChanged();
                Assert(canExecuteChangedCount == 1, "Unsubscribed CanExecuteChanged handler must not fire.");
            });

            await RunAsyncTest("AsyncRelayCommand_BlocksConcurrentReentrancy_TracksExecutionTask_AndFiresImmediateCanExecuteChanged", async () =>
            {
                bool allowExecute = false;
                int runCount = 0;
                var gate = new TaskCompletionSource<bool>();

                var asyncCommand = new AsyncRelayCommand(async _ =>
                {
                    runCount++;
                    await gate.Task;
                }, _ => allowExecute);

                int changedEvents = 0;
                bool sawActiveTaskDuringStartNotification = false;
                asyncCommand.CanExecuteChanged += (_, _) =>
                {
                    changedEvents++;
                    if (asyncCommand.IsExecuting && !asyncCommand.ExecutionTask.IsCompleted)
                    {
                        sawActiveTaskDuringStartNotification = true;
                    }
                };

                Assert(!asyncCommand.CanExecute(null), "Disabled AsyncRelayCommand must report CanExecute == false.");
                asyncCommand.Execute(null);
                await asyncCommand.ExecuteAsync(null);
                Assert(runCount == 0, "Calling Execute or ExecuteAsync when predicate is false must do nothing.");

                allowExecute = true;
                asyncCommand.RaiseCanExecuteChanged();
                Assert(changedEvents == 1, "RaiseCanExecuteChanged must fire synchronously.");
                Assert(asyncCommand.CanExecute(null), "Enabled idle AsyncRelayCommand must report CanExecute == true.");

                asyncCommand.Execute(null);
                Assert(asyncCommand.IsExecuting, "AsyncRelayCommand must mark IsExecuting == true while active.");
                Assert(sawActiveTaskDuringStartNotification, "AsyncRelayCommand must assign incomplete ExecutionTask before firing initial CanExecuteChanged.");
                Assert(asyncCommand.ExecutionTask != null && !asyncCommand.ExecutionTask.IsCompleted, "AsyncRelayCommand must expose active ExecutionTask.");
                Assert(!asyncCommand.CanExecute(null), "Active AsyncRelayCommand must report CanExecute == false.");
                Assert(changedEvents == 2, $"Starting AsyncRelayCommand must fire CanExecuteChanged immediately, got {changedEvents}.");

                // Concurrent re-entry attempts via Execute and ExecuteAsync must be ignored
                asyncCommand.Execute(null);
                await asyncCommand.ExecuteAsync(null);
                Assert(runCount == 1, $"Concurrent re-entry while active must be blocked, got runCount={runCount}.");

                gate.TrySetResult(true);
                await asyncCommand.ExecutionTask!;

                Assert(!asyncCommand.IsExecuting, "AsyncRelayCommand must clear IsExecuting on completion.");
                Assert(asyncCommand.CanExecute(null), "Completed AsyncRelayCommand must re-enable CanExecute.");
                Assert(changedEvents == 3, $"Completing AsyncRelayCommand must fire CanExecuteChanged immediately, got {changedEvents}.");

                // Verify faulted async execution resets IsExecuting and observes exception safely via ICommand.Execute
                bool shouldThrow = true;
                int faultableRuns = 0;
                var faultableCommand = new AsyncRelayCommand(async () =>
                {
                    faultableRuns++;
                    await Task.Yield();
                    if (shouldThrow)
                    {
                        throw new InvalidOperationException("Simulated command failure.");
                    }
                });

                faultableCommand.Execute(null);
                if (faultableCommand.ExecutionTask != null)
                {
                    try
                    {
                        await faultableCommand.ExecutionTask;
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
                // Give fault continuation a turn to run
                await Task.Yield();
                Assert(!faultableCommand.IsExecuting, "Faulted AsyncRelayCommand must reset IsExecuting to false.");
                Assert(faultableCommand.CanExecute(null), "Faulted AsyncRelayCommand must allow retry after completion.");

                shouldThrow = false;
                await faultableCommand.ExecuteAsync();
                Assert(faultableRuns == 2, "AsyncRelayCommand must execute cleanly after recovering from prior fault.");
            });

            RunSyncTest("MainViewModel_StateTransitions_FireImmediateCanExecuteChanged_OnHeadlessNet80", () =>
            {
                var vm = new MainViewModel(new MockDatabaseService());
                var db = new DatabaseInfo { Name = "ImmediateNotifyDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                vm.Databases.Add(db);

                int connectEvents = 0;
                int refreshEvents = 0;
                int preflightEvents = 0;
                int processEvents = 0;
                int cancelEvents = 0;
                int errorDetailsEvents = 0;
                int keepRunningEvents = 0;
                int safeExitEvents = 0;

                vm.ConnectCommand.CanExecuteChanged += (_, _) => connectEvents++;
                vm.RefreshDatabasesCommand.CanExecuteChanged += (_, _) => refreshEvents++;
                vm.RunPreflightCheckCommand.CanExecuteChanged += (_, _) => preflightEvents++;
                vm.ProcessCommand.CanExecuteChanged += (_, _) => processEvents++;
                vm.CancelCommand.CanExecuteChanged += (_, _) => cancelEvents++;
                vm.ShowErrorDetailsCommand.CanExecuteChanged += (_, _) => errorDetailsEvents++;
                vm.KeepRunningCommand.CanExecuteChanged += (_, _) => keepRunningEvents++;
                vm.CancelAndExitSafelyCommand.CanExecuteChanged += (_, _) => safeExitEvents++;

                void ResetCounts()
                {
                    connectEvents = 0;
                    refreshEvents = 0;
                    preflightEvents = 0;
                    processEvents = 0;
                    cancelEvents = 0;
                    errorDetailsEvents = 0;
                    keepRunningEvents = 0;
                    safeExitEvents = 0;
                }

                ResetCounts();
                vm.IsConnected = true;
                Assert(refreshEvents > 0 && preflightEvents > 0 && processEvents > 0,
                    "Updating IsConnected must fire CanExecuteChanged immediately on dependent commands.");

                ResetCounts();
                vm.SelectedDatabase = db;
                Assert(preflightEvents > 0 && processEvents > 0,
                    "Updating SelectedDatabase must fire CanExecuteChanged immediately.");

                ResetCounts();
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                Assert(processEvents > 0,
                    "Updating TargetCollation must fire CanExecuteChanged immediately.");

                ResetCounts();
                vm.IsBusy = true;
                Assert(connectEvents > 0 && refreshEvents > 0 && preflightEvents > 0 && processEvents > 0 && cancelEvents > 0,
                    "Updating IsBusy must fire CanExecuteChanged immediately.");

                ResetCounts();
                vm.IsCancelling = true;
                Assert(cancelEvents > 0,
                    "Updating IsCancelling must fire CanExecuteChanged immediately.");

                ResetCounts();
                vm.DetailedError = "Diagnostic stack trace";
                Assert(errorDetailsEvents > 0 && vm.ShowErrorDetailsCommand.CanExecute(null),
                    "Updating DetailedError/HasDetailedError must fire CanExecuteChanged immediately.");

                ResetCounts();
                vm.IsCloseConfirmationVisible = true;
                Assert(keepRunningEvents > 0 && safeExitEvents > 0 && vm.KeepRunningCommand.CanExecute(null) && vm.CancelAndExitSafelyCommand.CanExecute(null),
                    "Updating IsCloseConfirmationVisible must fire CanExecuteChanged immediately on banner commands.");
            });

            await RunAsyncTest("MainViewModel_AsyncEntryGuards_RejectDuplicateCallsWhileBusy_AndDisposeReplacedTokenSources", async () =>
            {
                var connectStarted = new TaskCompletionSource<bool>();
                var releaseConnect = new TaskCompletionSource<bool>();
                var dbInfo = new DatabaseInfo { Name = "GuardDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };

                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { dbInfo },
                    OnGetServerInitializationData = async ct =>
                    {
                        connectStarted.TrySetResult(true);
                        await releaseConnect.Task;
                        ct.ThrowIfCancellationRequested();
                    }
                };

                var vm = new MainViewModel(mockService);

                // Seed an earlier CancellationTokenSource into _cts to verify disposal before replacement
                var staleCts = new CancellationTokenSource();
                var ctsField = typeof(MainViewModel).GetField("_cts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                ctsField.SetValue(vm, staleCts);

                var connectTask = vm.ConnectAsync();
                await connectStarted.Task;

                bool staleCtsDisposed = false;
                try
                {
                    _ = staleCts.Token.WaitHandle;
                }
                catch (ObjectDisposedException)
                {
                    staleCtsDisposed = true;
                }
                Assert(staleCtsDisposed, "Earlier CancellationTokenSource must be disposed before replacement.");

                var activeCts = (CancellationTokenSource?)ctsField.GetValue(vm);
                Assert(activeCts != null, "Active operation must hold a non-null CancellationTokenSource.");

                // Attempt duplicate programmatic and command calls while IsBusy == true
                vm.ConnectCommand.Execute(null);
                await vm.ConnectAsync();
                await vm.RefreshDatabasesAsync();
                vm.SelectedDatabase = dbInfo;
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                await vm.RunPreflightCheckAsync();
                await vm.ProcessCollationChangeAsync();
                vm.Disconnect();

                Assert(ReferenceEquals(ctsField.GetValue(vm), activeCts),
                    "Duplicate calls while IsBusy must not overwrite or dispose the active CancellationTokenSource.");
                Assert(mockService.GetServerInitializationDataCount == 1,
                    $"Expected exactly 1 connection initialization call, got {mockService.GetServerInitializationDataCount}.");
                Assert(mockService.GetDatabasesCount == 0 && mockService.PreflightCheckCount == 0 && mockService.BackupCount == 0,
                    "Busy entry guards must reject RefreshDatabasesAsync, RunPreflightCheckAsync, and ProcessCollationChangeAsync.");

                releaseConnect.TrySetResult(true);
                await connectTask;
                Assert(vm.IsConnected && !vm.IsBusy, "Primary ConnectAsync must complete cleanly after duplicate calls were rejected.");
            });

            await RunAsyncTest("MainViewModel_TryRequestClose_InterceptsAllBusyWorkflows_AndKeepRunningDismissesBannerWithoutInterruption", async () =>
            {
                var dbInfo = new DatabaseInfo { Name = "CloseGuardDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                TaskCompletionSource<bool>? phaseEntered = null;
                TaskCompletionSource<bool>? phaseRelease = null;

                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { dbInfo }
                };

                var vm = new MainViewModel(mockService)
                {
                    ConfirmCollationChangeHandler = (_, _) => true
                };

                int focusRequestCount = 0;
                vm.CloseBannerFocusRequested += (_, _) => focusRequestCount++;

                Assert(vm.TryRequestClose(), "Idle MainViewModel must allow immediate window close.");
                Assert(!vm.IsCloseConfirmationVisible, "Idle close must keep banner hidden.");

                async Task VerifyCloseInterceptAndKeepRunningAsync(Func<Task> startWorkflow, string workflowName)
                {
                    int beforeFocus = focusRequestCount;
                    var task = startWorkflow();
                    await phaseEntered!.Task;

                    Assert(vm.IsBusy, $"{workflowName}: IsBusy must be true while workflow runs.");
                    Assert(!vm.TryRequestClose(), $"{workflowName}: TryRequestClose must return false and cancel closure.");
                    Assert(vm.IsCloseConfirmationVisible, $"{workflowName}: IsCloseConfirmationVisible must become true.");
                    Assert(focusRequestCount == beforeFocus + 1, $"{workflowName}: CloseBannerFocusRequested must fire for Keep Running default focus.");
                    Assert(vm.KeepRunningCommand.CanExecute(null) && vm.CancelAndExitSafelyCommand.CanExecute(null),
                        $"{workflowName}: Banner action commands must be enabled.");

                    vm.KeepRunningCommand.Execute(null);
                    Assert(!vm.IsCloseConfirmationVisible, $"{workflowName}: KeepRunningCommand must dismiss the inline banner.");
                    Assert(vm.IsBusy, $"{workflowName}: KeepRunningCommand must keep the active operation running.");

                    phaseRelease!.TrySetResult(true);
                    await task;
                    Assert(!vm.IsBusy, $"{workflowName}: Operation must finish cleanly after Keep Running.");
                }

                // 1. Connection workflow
                phaseEntered = new TaskCompletionSource<bool>();
                phaseRelease = new TaskCompletionSource<bool>();
                mockService.OnGetServerInitializationData = async _ => { phaseEntered.TrySetResult(true); await phaseRelease.Task; };
                await VerifyCloseInterceptAndKeepRunningAsync(() => vm.ConnectAsync(), "ConnectAsync");
                mockService.OnGetServerInitializationData = null;

                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                // 2. Refresh workflow
                phaseEntered = new TaskCompletionSource<bool>();
                phaseRelease = new TaskCompletionSource<bool>();
                mockService.OnGetDatabases = async _ => { phaseEntered.TrySetResult(true); await phaseRelease.Task; };
                await VerifyCloseInterceptAndKeepRunningAsync(() => vm.RefreshDatabasesAsync(), "RefreshDatabasesAsync");
                mockService.OnGetDatabases = null;

                // 3. Standalone Pre-flight workflow
                phaseEntered = new TaskCompletionSource<bool>();
                phaseRelease = new TaskCompletionSource<bool>();
                mockService.OnPreflightCheck = async _ => { phaseEntered.TrySetResult(true); await phaseRelease.Task; };
                await VerifyCloseInterceptAndKeepRunningAsync(() => vm.RunPreflightCheckAsync(), "RunPreflightCheckAsync");
                mockService.OnPreflightCheck = null;

                // 4. Backup phase
                phaseEntered = new TaskCompletionSource<bool>();
                phaseRelease = new TaskCompletionSource<bool>();
                mockService.OnBackupDatabase = async _ => { phaseEntered.TrySetResult(true); await phaseRelease.Task; };
                await VerifyCloseInterceptAndKeepRunningAsync(() => vm.ProcessCollationChangeAsync(), "BackupDatabaseAsync");
                mockService.OnBackupDatabase = null;

                // Reset target collation to a distinct value for next run
                vm.TargetCollation = "SQL_Latin1_General_CP1_CI_AS";

                // 5. Alteration phase
                phaseEntered = new TaskCompletionSource<bool>();
                phaseRelease = new TaskCompletionSource<bool>();
                mockService.OnAlterCollation = async _ => { phaseEntered.TrySetResult(true); await phaseRelease.Task; };
                await VerifyCloseInterceptAndKeepRunningAsync(() => vm.ProcessCollationChangeAsync(), "AlterCollationAsync");
                mockService.OnAlterCollation = null;

                // 6. Recovery (Restore) phase after alteration failure
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                mockService.ShouldAlterCollationThrow = true;
                phaseEntered = new TaskCompletionSource<bool>();
                phaseRelease = new TaskCompletionSource<bool>();
                mockService.OnRestoreDatabase = async _ => { phaseEntered.TrySetResult(true); await phaseRelease.Task; };
                await VerifyCloseInterceptAndKeepRunningAsync(() => vm.ProcessCollationChangeAsync(), "RestoreDatabaseAsync");
            });

            await RunAsyncTest("MainViewModel_CancelAndExitSafely_CancelsCts_LocksBanner_AwaitsRestoreAndMultiUser_AndClosesAfterIsBusyClears", async () =>
            {
                var dbInfo = new DatabaseInfo { Name = "SafeExitDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var alterEntered = new TaskCompletionSource<CancellationToken>();
                var restoreEntered = new TaskCompletionSource<bool>();
                var allowRestoreFinish = new TaskCompletionSource<bool>();

                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { dbInfo },
                    OnAlterCollation = async ct =>
                    {
                        alterEntered.TrySetResult(ct);
                        var waitCancel = new TaskCompletionSource<bool>();
                        using var reg = ct.Register(() => waitCancel.TrySetCanceled(ct));
                        await waitCancel.Task;
                    },
                    OnRestoreDatabase = async _ =>
                    {
                        restoreEntered.TrySetResult(true);
                        await allowRestoreFinish.Task;
                    }
                };

                var vm = new MainViewModel(mockService)
                {
                    ConfirmCollationChangeHandler = (_, _) => true
                };
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                bool closeRequested = false;
                bool busyWhenCloseRequested = true;
                int restoreCountWhenCloseRequested = 0;
                int multiUserCountWhenCloseRequested = 0;
                vm.RequestCloseWindow += (_, _) =>
                {
                    closeRequested = true;
                    busyWhenCloseRequested = vm.IsBusy;
                    restoreCountWhenCloseRequested = mockService.RestoreCount;
                    multiUserCountWhenCloseRequested = mockService.TrySetMultiUserCount;
                };

                var processTask = vm.ProcessCollationChangeAsync();
                CancellationToken capturedAlterToken = await alterEntered.Task;

                // 1. User attempts to close window during active alteration
                Assert(!vm.TryRequestClose(), "Close attempt during active alteration must be intercepted.");
                Assert(vm.IsCloseConfirmationVisible, "Inline close banner must be visible.");
                Assert(vm.CloseBannerMessage.Contains("SafeExitDB") && vm.CloseBannerMessage.Contains("SINGLE_USER"),
                    $"CloseBannerMessage must mention active database and SINGLE_USER risk, got '{vm.CloseBannerMessage}'.");

                // 2. User selects Cancel & Exit Safely
                var safeExitCommand = (AsyncRelayCommand)vm.CancelAndExitSafelyCommand;
                var safeExitTask = safeExitCommand.ExecuteAsync();
                await restoreEntered.Task;

                Assert(capturedAlterToken.IsCancellationRequested, "Cancel & Exit Safely must cancel _cts.");
                Assert(vm.IsPendingSafeExit, "IsPendingSafeExit must be true while awaiting rollback.");
                Assert(!vm.CanInteractWithCloseBanner, "Banner actions must be locked during pending safe exit.");
                Assert(!vm.KeepRunningCommand.CanExecute(null) && !vm.CancelAndExitSafelyCommand.CanExecute(null) && !vm.CancelCommand.CanExecute(null),
                    "KeepRunning, CancelAndExitSafely, and Cancel commands must all be disabled during pending safe exit.");
                Assert(vm.CloseBannerBadgeText == "ROLLING BACK", $"Expected badge 'ROLLING BACK', got '{vm.CloseBannerBadgeText}'.");
                Assert(!closeRequested, "MainWindow must NOT close before RestoreDatabaseAsync and TrySetMultiUserAsync finish.");

                // 3. Allow rollback and MULTI_USER recovery to finish
                allowRestoreFinish.TrySetResult(true);
                await Task.WhenAll(processTask, safeExitTask);

                Assert(closeRequested, "RequestCloseWindow must fire once rollback and MULTI_USER recovery complete.");
                Assert(!busyWhenCloseRequested, "RequestCloseWindow must fire only AFTER IsBusy clears.");
                Assert(restoreCountWhenCloseRequested == 1, "RestoreDatabaseAsync must complete before window closes.");
                Assert(multiUserCountWhenCloseRequested == 1, "TrySetMultiUserAsync must complete before window closes.");
                Assert(!vm.IsPendingSafeExit && !vm.IsCloseConfirmationVisible, "Banner and pending-exit state must reset on completion.");
                Assert(vm.TryRequestClose(), "Follow-up Closing callback triggered by RequestCloseWindow must permit closure.");
            });

            await RunAsyncTest("MainViewModel_CancelAndExitSafely_WhenRecoveryFails_CancelsClosure_ResetsPendingExit_AndShowsDiagnostics", async () =>
            {
                // Case 1: RestoreDatabaseAsync fails during pending exit
                {
                    var dbInfo = new DatabaseInfo { Name = "FailedRestoreExitDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                    var alterEntered = new TaskCompletionSource<bool>();
                    var mockService = new MockDatabaseService
                    {
                        DatabasesToReturn = new List<DatabaseInfo> { dbInfo },
                        RestoreExceptionToThrow = new InvalidOperationException("Disk I/O error reading backup media."),
                        OnAlterCollation = async ct =>
                        {
                            alterEntered.TrySetResult(true);
                            var waitCancel = new TaskCompletionSource<bool>();
                            using var reg = ct.Register(() => waitCancel.TrySetCanceled(ct));
                            await waitCancel.Task;
                        }
                    };

                    string? shownDiagnostics = null;
                    bool closeRequested = false;
                    var vm = new MainViewModel(mockService)
                    {
                        ConfirmCollationChangeHandler = (_, _) => true,
                        ShowErrorDetailsHandler = details => shownDiagnostics = details
                    };
                    vm.RequestCloseWindow += (_, _) => closeRequested = true;

                    await vm.ConnectAsync();
                    vm.SelectedDatabase = vm.Databases[0];
                    vm.TargetCollation = "Latin1_General_100_CI_AS";

                    var processTask = vm.ProcessCollationChangeAsync();
                    await alterEntered.Task;

                    Assert(!vm.TryRequestClose(), "Close request must be intercepted.");
                    await vm.CancelAndExitSafelyAsync();
                    await processTask;

                    Assert(!closeRequested, "Window must cancel closure and remain open when RestoreDatabaseAsync fails.");
                    Assert(!vm.IsPendingSafeExit && !vm.IsCloseConfirmationVisible, "Pending exit and banner visibility must reset on recovery failure.");
                    Assert(vm.HasDetailedError, "HasDetailedError must be true when recovery fails.");
                    Assert(!string.IsNullOrWhiteSpace(shownDiagnostics) && shownDiagnostics!.Contains("Disk I/O error"),
                        $"ShowErrorDetails must display restore failure diagnostics, got '{shownDiagnostics}'.");
                }

                // Case 2: TrySetMultiUserAsync fails during pending exit
                {
                    var dbInfo = new DatabaseInfo { Name = "FailedMultiUserExitDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                    var alterEntered = new TaskCompletionSource<bool>();
                    var mockService = new MockDatabaseService
                    {
                        DatabasesToReturn = new List<DatabaseInfo> { dbInfo },
                        ShouldTrySetMultiUserFail = true,
                        OnAlterCollation = async ct =>
                        {
                            alterEntered.TrySetResult(true);
                            var waitCancel = new TaskCompletionSource<bool>();
                            using var reg = ct.Register(() => waitCancel.TrySetCanceled(ct));
                            await waitCancel.Task;
                        }
                    };

                    string? shownDiagnostics = null;
                    bool closeRequested = false;
                    var vm = new MainViewModel(mockService)
                    {
                        ConfirmCollationChangeHandler = (_, _) => true,
                        ShowErrorDetailsHandler = details => shownDiagnostics = details
                    };
                    vm.RequestCloseWindow += (_, _) => closeRequested = true;

                    await vm.ConnectAsync();
                    vm.SelectedDatabase = vm.Databases[0];
                    vm.TargetCollation = "Latin1_General_100_CI_AS";

                    var processTask = vm.ProcessCollationChangeAsync();
                    await alterEntered.Task;

                    Assert(!vm.TryRequestClose(), "Close request must be intercepted.");
                    await vm.CancelAndExitSafelyAsync();
                    await processTask;

                    Assert(!closeRequested, "Window must cancel closure and remain open when TrySetMultiUserAsync fails.");
                    Assert(vm.HasDetailedError, "HasDetailedError must be true when TrySetMultiUserAsync fails.");
                    Assert(!string.IsNullOrWhiteSpace(shownDiagnostics) && shownDiagnostics!.Contains("MULTI_USER"),
                        $"ShowErrorDetails must display MULTI_USER lock recovery diagnostics, got '{shownDiagnostics}'.");
                }
            });

            await RunAsyncTest("MainViewModel_Dispose_DuringActiveAlteration_FinishesRollbackBeforeLoggerDisposes", async () =>
            {
                var dbInfo = new DatabaseInfo { Name = "DisposeRollbackDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var alterEntered = new TaskCompletionSource<bool>();
                var restoreEntered = new TaskCompletionSource<bool>();
                var releaseRestore = new TaskCompletionSource<bool>();

                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { dbInfo },
                    OnAlterCollation = async ct =>
                    {
                        alterEntered.TrySetResult(true);
                        var waitCancel = new TaskCompletionSource<bool>();
                        using var reg = ct.Register(() => waitCancel.TrySetCanceled(ct));
                        await waitCancel.Task;
                    },
                    OnRestoreDatabase = async _ =>
                    {
                        restoreEntered.TrySetResult(true);
                        await releaseRestore.Task;
                    }
                };

                var vm = new MainViewModel(mockService)
                {
                    ConfirmCollationChangeHandler = (_, _) => true
                };
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_CI_AS";

                var processTask = vm.ProcessCollationChangeAsync();
                await alterEntered.Task;

                // Calling Dispose while active must trigger cancellation and defer logger disposal until rollback finishes
                vm.Dispose();
                await restoreEntered.Task;

                Assert(!MainViewModel.WaitForAllActiveOperations(TimeSpan.FromMilliseconds(10)),
                    "WaitForAllActiveOperations must report false while rollback is still in flight.");

                releaseRestore.TrySetResult(true);
                await vm.WaitForActiveOperationAsync();
                await processTask;

                Assert(mockService.RestoreCount == 1 && mockService.TrySetMultiUserCount == 1,
                    "Rollback RestoreDatabaseAsync and TrySetMultiUserAsync must complete before ViewModel teardown finishes.");
                Assert(MainViewModel.WaitForAllActiveOperations(TimeSpan.FromSeconds(1)),
                    "WaitForAllActiveOperations must report true once active rollback completes.");
            });

            RunSyncTest("MainWindowXaml_CloseProtectionBanner_LifecycleFocusAndWcagCompliance", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                string mainWindowCsPath = ResolveCollationModifierFilePath("MainWindow.xaml.cs");
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");
                string appCsPath = ResolveCollationModifierFilePath("App.xaml.cs");

                string xamlContent = System.IO.File.ReadAllText(mainWindowXamlPath);
                var xNs = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
                var mainDoc = System.Xml.Linq.XDocument.Parse(xamlContent);

                // 1. Verify Window omits XAML Closing attribute and wires Closing += MainWindow_Closing in code-behind before Closed +=
                Assert(mainDoc.Root != null && mainDoc.Root.Attribute("Closing") == null,
                    "MainWindow.xaml <Window> must omit XAML Closing attribute so Closing += MainWindow_Closing is wired in code-behind.");

                // 2. Verify CloseProtectionBanner is placed ahead of Database Operations and ahead of Status Bar
                int bannerIndex = xamlContent.IndexOf("x:Name=\"CloseProtectionBanner\"", StringComparison.Ordinal);
                int opsIndex = xamlContent.IndexOf("AutomationProperties.Name=\"Database Operations\"", StringComparison.Ordinal);
                int statusBarIndex = xamlContent.IndexOf("<!-- Status Bar at the bottom -->", StringComparison.Ordinal);
                Assert(bannerIndex > 0, "MainWindow.xaml must declare CloseProtectionBanner.");
                Assert(bannerIndex < opsIndex, "CloseProtectionBanner must appear ahead of Database Operations.");
                Assert(bannerIndex < statusBarIndex, "CloseProtectionBanner must appear ahead of the bottom Status Bar.");

                var banner = mainDoc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Border" && e.Attribute(xNs + "Name")?.Value == "CloseProtectionBanner");
                Assert(banner != null, "CloseProtectionBanner Border element must exist.");
                Assert(banner!.Attribute("Visibility")?.Value == "{Binding IsCloseConfirmationVisible, Converter={StaticResource BooleanToVisibilityConverter}}",
                    "CloseProtectionBanner Visibility must bind to IsCloseConfirmationVisible.");
                Assert(banner.Attribute("AutomationProperties.LiveSetting")?.Value == "Assertive",
                    "CloseProtectionBanner must expose AutomationProperties.LiveSetting='Assertive' for WCAG 2.2 SC 3.3.4 / 4.1.3.");

                var btnKeepRunning = banner.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == "btnKeepRunning");
                Assert(btnKeepRunning != null, "CloseProtectionBanner must declare btnKeepRunning Button.");
                Assert(btnKeepRunning!.Attribute("Content")?.Value == "Keep Running", "btnKeepRunning Content must equal 'Keep Running'.");
                Assert(btnKeepRunning.Attribute("AutomationProperties.Name")?.Value == "Keep Running",
                    "btnKeepRunning AutomationProperties.Name must match visible Content 'Keep Running' (WCAG 2.2 SC 2.5.3 / 4.1.2).");
                Assert(btnKeepRunning.Attribute("Command")?.Value == "{Binding KeepRunningCommand}",
                    "btnKeepRunning must bind to KeepRunningCommand.");

                var btnCancelAndExit = banner.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == "btnCancelAndExitSafely");
                Assert(btnCancelAndExit != null, "CloseProtectionBanner must declare btnCancelAndExitSafely Button.");
                Assert(btnCancelAndExit!.Attribute("Content")?.Value == "Cancel & Exit Safely",
                    $"btnCancelAndExitSafely Content must equal 'Cancel & Exit Safely', got '{btnCancelAndExit.Attribute("Content")?.Value}'.");
                Assert(btnCancelAndExit.Attribute("AutomationProperties.Name")?.Value == "Cancel & Exit Safely",
                    "btnCancelAndExitSafely AutomationProperties.Name must match visible Content 'Cancel & Exit Safely' (WCAG 2.2 SC 2.5.3 / 4.1.2).");
                Assert(btnCancelAndExit.Attribute("Command")?.Value == "{Binding CancelAndExitSafelyCommand}",
                    "btnCancelAndExitSafely must bind to CancelAndExitSafelyCommand.");

                // 3. Verify WCAG 2.2 SC 1.4.3 (>= 4.5:1) and SC 1.4.11 (>= 3.0:1) contrast on banner & danger button brushes
                var appDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(appXamlPath));
                string GetBrushHex(string key) =>
                    appDoc.Descendants().First(e => e.Name.LocalName == "SolidColorBrush" && e.Attribute(xNs + "Key")?.Value == key)
                        .Attribute("Color")!.Value;

                static double Lum(string hex)
                {
                    string clean = hex.TrimStart('#');
                    if (clean.Length == 8) clean = clean.Substring(2);
                    double r = Convert.ToInt32(clean.Substring(0, 2), 16) / 255.0;
                    double g = Convert.ToInt32(clean.Substring(2, 2), 16) / 255.0;
                    double b = Convert.ToInt32(clean.Substring(4, 2), 16) / 255.0;
                    static double Lin(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
                    return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
                }

                static double Contrast(string hex1, string hex2)
                {
                    double l1 = Lum(hex1), l2 = Lum(hex2);
                    return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
                }

                double bannerTitleContrast = Contrast(GetBrushHex("CloseBannerTitleBrush"), GetBrushHex("CloseBannerBackgroundBrush"));
                double bannerBodyContrast = Contrast(GetBrushHex("CloseBannerBodyBrush"), GetBrushHex("CloseBannerBackgroundBrush"));
                double badgeTextContrast = Contrast(GetBrushHex("CloseBannerTitleBrush"), GetBrushHex("CloseBannerBadgeBackgroundBrush"));
                double bannerBorderContrast = Contrast(GetBrushHex("CloseBannerBorderBrush"), "#F8FAFC");
                double dangerBtnContrast = Contrast(GetBrushHex("DangerOutlineButtonForegroundBrush"), GetBrushHex("DangerOutlineButtonBackgroundBrush"));
                double dangerHoverContrast = Contrast(GetBrushHex("DangerOutlineButtonForegroundBrush"), GetBrushHex("DangerOutlineButtonHoverBackgroundBrush"));

                Assert(bannerTitleContrast >= 4.5, $"Banner title contrast {bannerTitleContrast:F2}:1 must be >= 4.5:1.");
                Assert(bannerBodyContrast >= 4.5, $"Banner body contrast {bannerBodyContrast:F2}:1 must be >= 4.5:1.");
                Assert(badgeTextContrast >= 4.5, $"Banner badge contrast {badgeTextContrast:F2}:1 must be >= 4.5:1.");
                Assert(bannerBorderContrast >= 3.0, $"Banner border contrast {bannerBorderContrast:F2}:1 must be >= 3.0:1.");
                Assert(dangerBtnContrast >= 4.5, $"DangerOutlineButton resting contrast {dangerBtnContrast:F2}:1 must be >= 4.5:1.");
                Assert(dangerHoverContrast >= 4.5, $"DangerOutlineButton hover contrast {dangerHoverContrast:F2}:1 must be >= 4.5:1.");

                // 4. Verify MainWindow.xaml.cs and App.xaml.cs lifecycle coordination
                string mainWindowCs = System.IO.File.ReadAllText(mainWindowCsPath);
                int closingSubIdx = mainWindowCs.IndexOf("Closing += MainWindow_Closing;", StringComparison.Ordinal);
                int closedSubIdx = mainWindowCs.IndexOf("Closed += MainWindow_Closed;", StringComparison.Ordinal);
                Assert(closingSubIdx > 0 && closedSubIdx > closingSubIdx,
                    "MainWindow.xaml.cs must wire Closing += MainWindow_Closing before Closed += MainWindow_Closed.");
                Assert(mainWindowCs.Contains("MainWindow_Closing") && mainWindowCs.Contains("TryRequestClose()"),
                    "MainWindow.xaml.cs must intercept Closing via MainViewModel.TryRequestClose().");
                Assert(mainWindowCs.Contains("e.Cancel = true") && mainWindowCs.Contains("btnKeepRunning.Focus()"),
                    "MainWindow.xaml.cs must cancel closure and focus btnKeepRunning when busy.");
                Assert(mainWindowCs.Contains("WaitForActiveOperationAsync()"),
                    "MainWindow.xaml.cs must await WaitForActiveOperationAsync() before disposing MainViewModel.");

                string appCs = System.IO.File.ReadAllText(appCsPath);
                Assert(appCs.Contains("WaitForAllActiveOperations"),
                    "App.xaml.cs OnExit must wait for active operations before disposing LoggerService.");
            });

            RunSyncTest("AppXaml_PrimaryButtonRecognizesAccessKey_AndFormFieldLabelStyleConfigured", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");
                string appXamlCsPath = ResolveCollationModifierFilePath("App.xaml.cs");
                Assert(System.IO.File.Exists(appXamlPath), $"App.xaml should exist at {appXamlPath}");
                Assert(System.IO.File.Exists(appXamlCsPath), $"App.xaml.cs should exist at {appXamlCsPath}");

                var xNs = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
                var appDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(appXamlPath));
                var styles = appDoc.Descendants().Where(e => e.Name.LocalName == "Style").ToList();

                var primaryButtonStyle = styles.FirstOrDefault(s => s.Attribute(xNs + "Key")?.Value == "PrimaryButton");
                Assert(primaryButtonStyle != null, "App.xaml must define PrimaryButton style.");
                var contentPresenter = primaryButtonStyle!.Descendants().FirstOrDefault(e => e.Name.LocalName == "ContentPresenter");
                Assert(contentPresenter != null, "PrimaryButton ControlTemplate must contain a ContentPresenter.");
                Assert(contentPresenter!.Attribute("RecognizesAccessKey")?.Value == "True",
                    $"PrimaryButton ContentPresenter must set RecognizesAccessKey='True', got '{contentPresenter.Attribute("RecognizesAccessKey")?.Value}'");

                var secondaryButtonStyle = styles.FirstOrDefault(s => s.Attribute(xNs + "Key")?.Value == "SecondaryButton");
                Assert(secondaryButtonStyle != null, "App.xaml must define SecondaryButton style.");
                Assert(secondaryButtonStyle!.Attribute("BasedOn")?.Value == "{StaticResource PrimaryButton}",
                    "SecondaryButton must inherit PrimaryButton via BasedOn.");
                Assert(!secondaryButtonStyle.Elements().Any(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Template"),
                    "SecondaryButton must inherit PrimaryButton Template so RecognizesAccessKey='True' applies.");

                var secondarySmallStyle = styles.FirstOrDefault(s => s.Attribute(xNs + "Key")?.Value == "SecondaryButtonSmall");
                Assert(secondarySmallStyle != null, "App.xaml must define SecondaryButtonSmall style.");
                Assert(secondarySmallStyle!.Attribute("BasedOn")?.Value == "{StaticResource SecondaryButton}",
                    "SecondaryButtonSmall must inherit SecondaryButton via BasedOn.");
                Assert(!secondarySmallStyle.Elements().Any(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Template"),
                    "SecondaryButtonSmall must inherit SecondaryButton Template so RecognizesAccessKey='True' applies.");

                var formFieldLabelStyle = styles.FirstOrDefault(s =>
                    s.Attribute(xNs + "Key")?.Value == "FormFieldLabel" &&
                    s.Attribute("TargetType")?.Value == "Label");
                Assert(formFieldLabelStyle != null, "App.xaml must define FormFieldLabel style targeting Label.");
                var paddingSetter = formFieldLabelStyle!.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Padding");
                Assert(paddingSetter?.Attribute("Value")?.Value == "0",
                    $"FormFieldLabel must set Padding='0', got '{paddingSetter?.Attribute("Value")?.Value}'");

                var eventSetter = formFieldLabelStyle.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "EventSetter" && e.Attribute("Event")?.Value == "MouseLeftButtonDown");
                Assert(eventSetter != null, "FormFieldLabel must attach a MouseLeftButtonDown EventSetter.");
                Assert(eventSetter!.Attribute("Handler")?.Value == "FormFieldLabel_MouseLeftButtonDown",
                    $"FormFieldLabel MouseLeftButtonDown handler must be FormFieldLabel_MouseLeftButtonDown, got '{eventSetter.Attribute("Handler")?.Value}'");

                string appCs = System.IO.File.ReadAllText(appXamlCsPath);
                Assert(appCs.Contains("FormFieldLabel_MouseLeftButtonDown"), "App.xaml.cs must implement FormFieldLabel_MouseLeftButtonDown.");
                Assert(appCs.Contains("target.IsEnabled") && appCs.Contains("target.IsVisible"),
                    "App.xaml.cs label click focus helper must check target.IsEnabled and target.IsVisible before focusing Target.");
            });

            RunSyncTest("MainWindowXaml_SevenInputLabels_ConvertedToBoundFormFieldLabelsWithMnemonics", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                string mainWindowCsPath = ResolveCollationModifierFilePath("MainWindow.xaml.cs");
                Assert(System.IO.File.Exists(mainWindowXamlPath), $"MainWindow.xaml should exist at {mainWindowXamlPath}");
                Assert(System.IO.File.Exists(mainWindowCsPath), $"MainWindow.xaml.cs should exist at {mainWindowCsPath}");

                var xNs = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
                var doc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(mainWindowXamlPath));

                var expectedMappings = new (string LabelName, string ExpectedContent, char ExpectedMnemonic, string TargetInputName, string ExpectedInputTag)[]
                {
                    ("ServerNameLabel", "_Server Name", 'S', "ServerNameInput", "TextBox"),
                    ("AuthTypeLabel", "_Authentication Type", 'A', "AuthTypeInput", "ComboBox"),
                    ("UsernameLabel", "_Username", 'U', "UsernameInput", "TextBox"),
                    ("PasswordLabel", "Pass_word", 'W', "PasswordBoxInput", "PasswordBox"),
                    ("SelectDatabaseLabel", "Select _Database", 'D', "SelectDatabaseInput", "ComboBox"),
                    ("TargetCollationLabel", "_New Collation Name", 'N', "TargetCollationInput", "ComboBox"),
                    ("BackupDirectoryLabel", "_Backup Directory (Server Host)", 'B', "BackupDirectoryInput", "TextBox")
                };

                foreach (var mapping in expectedMappings)
                {
                    var strayTextBlock = doc.Descendants().FirstOrDefault(e =>
                        e.Name.LocalName == "TextBlock" && e.Attribute(xNs + "Name")?.Value == mapping.LabelName);
                    Assert(strayTextBlock == null, $"Input label '{mapping.LabelName}' must be converted from TextBlock to Label.");

                    var labelElem = doc.Descendants().FirstOrDefault(e =>
                        e.Name.LocalName == "Label" && e.Attribute(xNs + "Name")?.Value == mapping.LabelName);
                    Assert(labelElem != null, $"MainWindow.xaml must declare <Label x:Name='{mapping.LabelName}'>.");
                    Assert(labelElem!.Attribute("Style")?.Value == "{StaticResource FormFieldLabel}",
                        $"Label '{mapping.LabelName}' must apply Style='{{StaticResource FormFieldLabel}}', got '{labelElem.Attribute("Style")?.Value}'");
                    Assert(labelElem.Attribute("Content")?.Value == mapping.ExpectedContent,
                        $"Label '{mapping.LabelName}' Content must be '{mapping.ExpectedContent}', got '{labelElem.Attribute("Content")?.Value}'");
                    Assert(ExtractWpfAccessKey(labelElem.Attribute("Content")?.Value) == mapping.ExpectedMnemonic,
                        $"Label '{mapping.LabelName}' must expose mnemonic Alt+{mapping.ExpectedMnemonic}.");
                    Assert(labelElem.Attribute("Target")?.Value == $"{{Binding ElementName={mapping.TargetInputName}}}",
                        $"Label '{mapping.LabelName}' must bind Target to '{{Binding ElementName={mapping.TargetInputName}}}', got '{labelElem.Attribute("Target")?.Value}'");

                    var inputElem = doc.Descendants().FirstOrDefault(e =>
                        e.Name.LocalName == mapping.ExpectedInputTag && e.Attribute(xNs + "Name")?.Value == mapping.TargetInputName);
                    Assert(inputElem != null, $"MainWindow.xaml must declare <{mapping.ExpectedInputTag} x:Name='{mapping.TargetInputName}'>.");
                    Assert(inputElem!.Attribute("AutomationProperties.LabeledBy")?.Value == $"{{Binding ElementName={mapping.LabelName}}}",
                        $"Input '{mapping.TargetInputName}' must preserve AutomationProperties.LabeledBy='{{Binding ElementName={mapping.LabelName}}}'.");
                }

                // Verify CardHeader section headings remain unchanged without Target or access-key underscores
                var cardHeaderContents = new[] { "Collation Modifier Utility", "Authentication", "Database Operations", "Target Configuration", "Pre-flight Readiness" };
                foreach (var headerText in cardHeaderContents)
                {
                    var headerLabel = doc.Descendants().FirstOrDefault(e =>
                        e.Name.LocalName == "Label" && e.Attribute("Content")?.Value == headerText);
                    Assert(headerLabel != null, $"MainWindow.xaml must preserve CardHeader Label '{headerText}'.");
                    Assert(headerLabel!.Attribute("Target") == null, $"CardHeader Label '{headerText}' must not bind Target.");
                }

                string mainWindowCs = System.IO.File.ReadAllText(mainWindowCsPath);
                Assert(mainWindowCs.Contains("TargetCollationInput_Loaded"), "MainWindow.xaml.cs must preserve TargetCollationInput_Loaded.");
            });

            RunSyncTest("MainWindowAndErrorDetailsXaml_ButtonMnemonics_NonCollidingAndUnderscoreFreeAutomationNames", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                string errorDetailsXamlPath = ResolveCollationModifierFilePath("ErrorDetailsWindow.xaml");
                var xNs = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");

                var mainDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(mainWindowXamlPath));
                var errorDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(errorDetailsXamlPath));

                // 1. Verify btnConnect toggles between _Connect and Dis_connect via IsConnected while keeping AutomationProperties.Name bound to ConnectButtonText
                var btnConnect = mainDoc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == "btnConnect");
                Assert(btnConnect != null, "MainWindow.xaml must declare btnConnect.");
                Assert(btnConnect!.Attribute("Content") == null, "btnConnect must set Content through Style setters/triggers so mnemonics toggle cleanly.");
                Assert(btnConnect.Attribute("AutomationProperties.Name")?.Value == "{Binding ConnectButtonText}",
                    $"btnConnect AutomationProperties.Name must bind to '{{Binding ConnectButtonText}}', got '{btnConnect.Attribute("AutomationProperties.Name")?.Value}'");

                var btnConnectStyle = btnConnect.Elements().FirstOrDefault(e => e.Name.LocalName == "Button.Style")
                    ?.Elements().FirstOrDefault(e => e.Name.LocalName == "Style");
                Assert(btnConnectStyle != null, "btnConnect must declare inline Button.Style.");
                Assert(btnConnectStyle!.Attribute("BasedOn")?.Value == "{StaticResource SecondaryButton}",
                    "btnConnect inline Style must be BasedOn '{StaticResource SecondaryButton}'.");

                var defaultConnectContent = btnConnectStyle.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Content")
                    ?.Attribute("Value")?.Value;
                Assert(defaultConnectContent == "_Connect", $"btnConnect default Content must be '_Connect', got '{defaultConnectContent}'");

                var connectedTrigger = btnConnectStyle.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "DataTrigger" &&
                                         e.Attribute("Binding")?.Value == "{Binding IsConnected}" &&
                                         e.Attribute("Value")?.Value == "True");
                Assert(connectedTrigger != null, "btnConnect style must define DataTrigger for IsConnected == True.");
                var connectedContent = connectedTrigger!.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "Setter" && e.Attribute("Property")?.Value == "Content")
                    ?.Attribute("Value")?.Value;
                Assert(connectedContent == "Dis_connect", $"btnConnect connected Content must be 'Dis_connect', got '{connectedContent}'");

                var vm = new MainViewModel(new MockDatabaseService());
                Assert(vm.ConnectButtonText == "Connect" && !vm.ConnectButtonText.Contains('_'),
                    $"Disconnected ConnectButtonText must remain 'Connect' without underscores, got '{vm.ConnectButtonText}'");
                vm.IsConnected = true;
                Assert(vm.ConnectButtonText == "Disconnect" && !vm.ConnectButtonText.Contains('_'),
                    $"Connected ConnectButtonText must remain 'Disconnect' without underscores, got '{vm.ConnectButtonText}'");

                // 2. Verify remaining MainWindow buttons with mnemonics
                var expectedMainButtons = new (string Name, string ExpectedContent, char ExpectedKey, string ExpectedAutomationName)[]
                {
                    ("btnCancelConnect", "Cance_l", 'L', "Cancel Connection"),
                    ("btnProcessCollationChange", "_Process Collation Change", 'P', "Process Collation Change"),
                    ("btnCancel", "Cance_l", 'L', "Cancel Operation"),
                    ("btnOpenLog", "_Open Log File", 'O', "Open Log File"),
                    ("btnErrorDetails", "D_etails...", 'E', "Details...")
                };

                foreach (var expected in expectedMainButtons)
                {
                    var button = mainDoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == expected.Name);
                    Assert(button != null, $"MainWindow.xaml must declare button '{expected.Name}'.");
                    Assert(button!.Attribute("Content")?.Value == expected.ExpectedContent,
                        $"Button '{expected.Name}' Content must be '{expected.ExpectedContent}', got '{button.Attribute("Content")?.Value}'");
                    Assert(ExtractWpfAccessKey(button.Attribute("Content")?.Value) == expected.ExpectedKey,
                        $"Button '{expected.Name}' must expose mnemonic Alt+{expected.ExpectedKey}.");

                    string? autoName = button.Attribute("AutomationProperties.Name")?.Value;
                    Assert(autoName == expected.ExpectedAutomationName && !autoName!.Contains('_'),
                        $"Button '{expected.Name}' AutomationProperties.Name must be '{expected.ExpectedAutomationName}' without underscores, got '{autoName}'");
                }

                // 3. Verify ErrorDetailsWindow buttons and zero collisions inside ErrorDetailsWindow
                var expectedDialogButtons = new (string Name, string ExpectedContent, char ExpectedKey, string ExpectedAutomationName)[]
                {
                    ("btnCopy", "_Copy Details", 'C', "Copy Details"),
                    ("btnClose", "C_lose", 'L', "Close")
                };

                var dialogKeys = new HashSet<char>();
                foreach (var expected in expectedDialogButtons)
                {
                    var button = errorDoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Button" && e.Attribute(xNs + "Name")?.Value == expected.Name);
                    Assert(button != null, $"ErrorDetailsWindow.xaml must declare '{expected.Name}'.");
                    Assert(button!.Attribute("Content")?.Value == expected.ExpectedContent,
                        $"'{expected.Name}' Content must be '{expected.ExpectedContent}', got '{button.Attribute("Content")?.Value}'");
                    char? key = ExtractWpfAccessKey(button.Attribute("Content")?.Value);
                    Assert(key == expected.ExpectedKey, $"'{expected.Name}' must expose mnemonic Alt+{expected.ExpectedKey}.");
                    Assert(dialogKeys.Add(key!.Value), $"Duplicate mnemonic Alt+{key} in ErrorDetailsWindow.xaml.");

                    string? autoName = button.Attribute("AutomationProperties.Name")?.Value;
                    Assert(autoName == expected.ExpectedAutomationName && !autoName!.Contains('_'),
                        $"'{expected.Name}' AutomationProperties.Name must be '{expected.ExpectedAutomationName}' without underscores, got '{autoName}'");
                }

                // 4. Verify zero mnemonic collisions across simultaneously active states in MainWindow
                var labelKeys = mainDoc.Descendants()
                    .Where(e => e.Name.LocalName == "Label" && e.Attribute("Style")?.Value == "{StaticResource FormFieldLabel}")
                    .Select(l => (Id: l.Attribute(xNs + "Name")?.Value ?? "Label", Key: ExtractWpfAccessKey(l.Attribute("Content")?.Value)))
                    .ToList();
                Assert(labelKeys.Count == 7 && labelKeys.All(k => k.Key.HasValue), "All 7 FormFieldLabel controls must define valid mnemonics.");

                // State A: Disconnected / Connecting (Auth labels + _Connect + btnCancelConnect + status bar buttons)
                var disconnectedStateItems = new (string Id, char Key)[]
                {
                    ("ServerNameLabel", 'S'),
                    ("AuthTypeLabel", 'A'),
                    ("UsernameLabel", 'U'),
                    ("PasswordLabel", 'W'),
                    ("btnConnect(_Connect)", ExtractWpfAccessKey(defaultConnectContent)!.Value),
                    ("btnCancelConnect", 'L'),
                    ("btnOpenLog", 'O'),
                    ("btnErrorDetails", 'E')
                };
                var disconnectedKeySet = new HashSet<char>();
                foreach (var item in disconnectedStateItems)
                {
                    Assert(disconnectedKeySet.Add(item.Key), $"Mnemonic collision on Alt+{item.Key} in disconnected/connecting state ({item.Id}).");
                }

                // State B: Connected / Busy (All 7 labels + Dis_connect + Process + btnCancel + status bar buttons)
                var connectedKeySet = new HashSet<char>();
                foreach (var lk in labelKeys)
                {
                    Assert(connectedKeySet.Add(lk.Key!.Value), $"Mnemonic collision on Alt+{lk.Key} among MainWindow labels ({lk.Id}).");
                }
                var connectedButtons = new (string Id, char Key)[]
                {
                    ("btnConnect(Dis_connect)", ExtractWpfAccessKey(connectedContent)!.Value),
                    ("btnProcessCollationChange", 'P'),
                    ("btnCancel", 'L'),
                    ("btnOpenLog", 'O'),
                    ("btnErrorDetails", 'E')
                };
                foreach (var btn in connectedButtons)
                {
                    Assert(connectedKeySet.Add(btn.Key), $"Mnemonic collision on Alt+{btn.Key} in connected/busy state ({btn.Id}).");
                }

                // Verify btnCancelConnect and connected btnCancel can never be active simultaneously
                var exclusivityVm = new MainViewModel(new MockDatabaseService());
                exclusivityVm.IsConnected = false;
                exclusivityVm.IsBusy = true;
                Assert(exclusivityVm.IsConnecting && !(exclusivityVm.IsConnected && exclusivityVm.IsBusy),
                    "When connecting, IsConnecting is true while connected operations are disabled.");
                exclusivityVm.IsConnected = true;
                exclusivityVm.IsBusy = true;
                Assert(!exclusivityVm.IsConnecting && (exclusivityVm.IsConnected && exclusivityVm.IsBusy),
                    "When connected and busy, IsConnecting must be false so btnCancelConnect is collapsed.");
            });

            RunSyncTest("MainWindowXaml_SqlCollationControls_PreserveLiteralUnderscores", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                var xNs = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
                var doc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(mainWindowXamlPath));

                var selectDbCombo = doc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "ComboBox" && e.Attribute(xNs + "Name")?.Value == "SelectDatabaseInput");
                var targetCollationCombo = doc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "ComboBox" && e.Attribute(xNs + "Name")?.Value == "TargetCollationInput");
                Assert(selectDbCombo != null && targetCollationCombo != null, "SelectDatabaseInput and TargetCollationInput must exist.");

                foreach (var combo in new[] { selectDbCombo!, targetCollationCombo! })
                {
                    Assert(combo.Attribute("RecognizesAccessKey") == null,
                        $"ComboBox '{combo.Attribute(xNs + "Name")?.Value}' must not set RecognizesAccessKey.");
                    Assert(!combo.Descendants().Any(d => d.Name.LocalName == "AccessText" || d.Attribute("RecognizesAccessKey")?.Value == "True"),
                        $"ComboBox '{combo.Attribute(xNs + "Name")?.Value}' must not enable AccessText mnemonic parsing on SQL identifiers.");
                }

                Assert(targetCollationCombo!.Attribute("ToolTip")?.Value.Contains("SQL_Latin1_General_CP1_CI_AS", StringComparison.Ordinal) == true,
                    "TargetCollationInput ToolTip must preserve literal underscores in SQL_Latin1_General_CP1_CI_AS.");

                // Verify metadata labels and bound value TextBlocks use TextBlock (not Label/AccessText) so SQL_Latin1_General_CP1_CI_AS renders literally
                var metadataLabelNames = new[]
                {
                    "DatabaseDefaultCollationLabel",
                    "UserCharacterColumnsLabel",
                    "CompatibilityLevelLabel",
                    "OwnerLabel",
                    "SizeLabel"
                };

                foreach (var metaLabelName in metadataLabelNames)
                {
                    var metaTb = doc.Descendants().FirstOrDefault(e =>
                        e.Name.LocalName == "TextBlock" && e.Attribute(xNs + "Name")?.Value == metaLabelName);
                    Assert(metaTb != null, $"Metadata label '{metaLabelName}' must remain a TextBlock.");
                    Assert(metaTb!.Attribute("RecognizesAccessKey") == null,
                        $"Metadata TextBlock '{metaLabelName}' must not set RecognizesAccessKey.");

                    var valueTb = doc.Descendants().FirstOrDefault(e =>
                        e.Name.LocalName == "TextBlock" &&
                        e.Attribute("AutomationProperties.LabeledBy")?.Value == $"{{Binding ElementName={metaLabelName}}}");
                    Assert(valueTb != null, $"Metadata value for '{metaLabelName}' must remain a TextBlock.");
                    Assert(valueTb!.Attribute("RecognizesAccessKey") == null,
                        $"Metadata value TextBlock for '{metaLabelName}' must not set RecognizesAccessKey.");
                    Assert(!valueTb.Descendants().Any(d => d.Name.LocalName == "AccessText"),
                        $"Metadata value TextBlock for '{metaLabelName}' must not contain AccessText.");
                }
            });

            RunSyncTest("DatabaseService_SupportedCollationsQuery_SelectsNameAndDescription", () =>
            {
                string query = DatabaseService.SupportedCollationsQuery;
                Assert(query.Contains("sys.fn_helpcollations()", StringComparison.OrdinalIgnoreCase),
                    "SupportedCollationsQuery must query sys.fn_helpcollations().");
                Assert(query.Contains("name", StringComparison.OrdinalIgnoreCase) &&
                       query.Contains("description", StringComparison.OrdinalIgnoreCase),
                    $"SupportedCollationsQuery must select both name and description columns, got: {query}");
                Assert(query.Contains("ORDER BY name", StringComparison.OrdinalIgnoreCase),
                    $"SupportedCollationsQuery must preserve deterministic ORDER BY name, got: {query}");
            });

            await RunAsyncTest("ConnectAsync_LoadsCollationDescriptions_AndCachesSupportedCollations_AvoidingDuplicatePreflightQuery", async () =>
            {
                foreach (bool skipInternalInitCache in new[] { false, true })
                {
                    using var logger = new LoggerService(Path.Combine(Path.GetTempPath(), $"CollationCacheTest_{Guid.NewGuid():N}.log"));
                    var dbService = new TestableDatabaseService(logger)
                    {
                        SkipInternalCacheInInit = skipInternalInitCache,
                        InitializationDataToReturn = new ServerInitializationData
                        {
                            DefaultBackupDirectory = "/var/opt/mssql/backup",
                            Databases = new List<DatabaseInfo>
                            {
                                new DatabaseInfo { Name = "ProdAnalyticsDB", Collation = "SQL_Latin1_General_CP1_CI_AS" }
                            },
                            SupportedCollations = new List<string>
                            {
                                "SQL_Latin1_General_CP1_CI_AS",
                                "Latin1_General_100_CI_AS_SC_UTF8"
                            },
                            CollationCatalog = new List<CollationInfo>
                            {
                                new CollationInfo
                                {
                                    Name = "SQL_Latin1_General_CP1_CI_AS",
                                    Description = "Latin1-General, case-insensitive, accent-sensitive, kanatype-insensitive, width-insensitive for Unicode Data, SQL Server Sort Order 52 on Code Page 1252 for non-Unicode Data"
                                },
                                new CollationInfo
                                {
                                    Name = "Latin1_General_100_CI_AS_SC_UTF8",
                                    Description = "Latin1-General, version 100, case-insensitive, accent-sensitive, supplementary characters, UTF-8"
                                }
                            }
                        }
                    };

                    dbService.OnOpenConnection = (_, _) => throw new InvalidOperationException("Reached SQL connection open after in-memory collation cache validation.");

                    using var vm = new MainViewModel(dbService);
                    await vm.ConnectAsync();

                    Assert(vm.IsConnected, "Expected MainViewModel to be connected.");
                    Assert(dbService.HasCachedSupportedCollations,
                        $"Expected DatabaseService._cachedSupportedCollations to be populated during ConnectAsync (skipInternalInitCache={skipInternalInitCache}).");
                    Assert(vm.FilteredCollations.Count == 2, $"Expected 2 FilteredCollations, got {vm.FilteredCollations.Count}.");
                    Assert(vm.FilteredCollations[1].Name == "Latin1_General_100_CI_AS_SC_UTF8" &&
                           vm.FilteredCollations[1].Description.Contains("UTF-8", StringComparison.Ordinal),
                        "Expected FilteredCollations to retain plain-language descriptions loaded during ConnectAsync.");

                    // 1. Unsupported collation should fail from cache without calling GetSupportedCollationsAsync
                    var unsupportedReport = await dbService.PreflightCheckAsync("ProdAnalyticsDB", "/var/opt/mssql/backup", "Unknown_Collation_XYZ");
                    Assert(dbService.GetSupportedCollationsCallCount == 0,
                        $"Expected 0 duplicate GetSupportedCollationsAsync calls on unsupported preflight check, got {dbService.GetSupportedCollationsCallCount}.");
                    Assert(unsupportedReport.ValidationErrors.Any(e => e.Contains("not supported by SQL Server", StringComparison.OrdinalIgnoreCase)),
                        "Expected cached supported-collations check to flag unsupported collation.");

                    // 2. Supported collation should pass cached collation lookup without calling GetSupportedCollationsAsync
                    var supportedReport = await dbService.PreflightCheckAsync("ProdAnalyticsDB", "/var/opt/mssql/backup", "Latin1_General_100_CI_AS_SC_UTF8");
                    Assert(dbService.GetSupportedCollationsCallCount == 0,
                        $"Expected 0 duplicate GetSupportedCollationsAsync calls on supported preflight check, got {dbService.GetSupportedCollationsCallCount}.");
                    Assert(!supportedReport.ValidationErrors.Any(e => e.Contains("not supported by SQL Server", StringComparison.OrdinalIgnoreCase)),
                        "Supported collation must pass cached validation without unsupported-collation error.");

                    // 3. Switching server invalidates cached collations
                    dbService.SetConnectionString("other-sql-host", "Windows Authentication", string.Empty, string.Empty);
                    Assert(!dbService.HasCachedSupportedCollations, "Changing connection string must clear cached supported collations.");
                }
            });

            await RunAsyncTest("TargetCollation_SubstringAndDescriptionSearch_Filters3885EntriesUnder50Ms_WithoutBinaryAutocompletion", async () =>
            {
                const int targetCatalogSize = 3885;
                var catalog = new List<CollationInfo>(targetCatalogSize)
                {
                    new CollationInfo
                    {
                        Name = "French_100_CI_AS_SC_UTF8",
                        Description = "French-100, case-insensitive, accent-sensitive, kanatype-insensitive, width-insensitive, supplementary characters, UTF-8"
                    },
                    new CollationInfo
                    {
                        Name = "Japanese_XJIS_140_CI_AS_UTF8",
                        Description = "Japanese-XJIS-140, case-insensitive, accent-sensitive, kanatype-insensitive, width-insensitive, UTF-8"
                    },
                    new CollationInfo
                    {
                        Name = "Latin1_General_100_BIN2",
                        Description = "Latin1-General, version 100, binary code point comparison sort"
                    },
                    new CollationInfo
                    {
                        Name = "Latin1_General_100_CI_AS",
                        Description = "Latin1-General, version 100, case-insensitive, accent-sensitive, kanatype-insensitive, width-insensitive"
                    },
                    new CollationInfo
                    {
                        Name = "Latin1_General_100_CI_AS_SC_UTF8",
                        Description = "Latin1-General, version 100, case-insensitive, accent-sensitive, kanatype-insensitive, width-insensitive, supplementary characters, UTF-8"
                    },
                    new CollationInfo
                    {
                        Name = "Latin1_General_BIN",
                        Description = "Latin1-General, binary sort"
                    },
                    new CollationInfo
                    {
                        Name = "Modern_Spanish_100_CI_AS_SC_UTF8",
                        Description = "Modern-Spanish-100, case-insensitive, accent-sensitive, kanatype-insensitive, width-insensitive, supplementary characters, UTF-8"
                    },
                    new CollationInfo
                    {
                        Name = "SQL_Latin1_General_CP1_CI_AS",
                        Description = "Latin1-General, case-insensitive, accent-sensitive, kanatype-insensitive, width-insensitive for Unicode Data, SQL Server Sort Order 52 on Code Page 1252"
                    }
                };

                string[] locales = { "Albanian", "Arabic", "Chinese_PRC", "Czech", "Danish_Norwegian", "Finnish_Swedish", "German_PhoneBook", "Greek", "Hebrew", "Hungarian", "Icelandic", "Korean_Wansung", "Polish", "Turkish", "Ukrainian", "Vietnamese" };
                int index = 0;
                while (catalog.Count < targetCatalogSize)
                {
                    string locale = locales[index % locales.Length];
                    bool caseSensitive = (index % 2) == 0;
                    bool accentSensitive = (index % 3) == 0;
                    string csToken = caseSensitive ? "CS" : "CI";
                    string asToken = accentSensitive ? "AS" : "AI";
                    string name = $"{locale}_100_{csToken}_{asToken}_V{index:D4}";
                    string desc = $"{locale}, version 100, {(caseSensitive ? "case-sensitive" : "case-insensitive")}, {(accentSensitive ? "accent-sensitive" : "accent-insensitive")}, kanatype-insensitive, width-insensitive";
                    catalog.Add(new CollationInfo { Name = name, Description = desc });
                    index++;
                }

                catalog.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));

                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "ProdAnalyticsDB", Collation = "SQL_Latin1_General_CP1_CI_AS" }
                    },
                    CollationsToReturn = catalog.Select(c => c.Name).ToList(),
                    CollationCatalogToReturn = catalog
                };

                using var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];

                Assert(vm.TotalCollationCount == targetCatalogSize, $"Expected TotalCollationCount {targetCatalogSize}, got {vm.TotalCollationCount}.");
                Assert(vm.FilteredCollationCount == targetCatalogSize, $"Expected initial FilteredCollationCount {targetCatalogSize}, got {vm.FilteredCollationCount}.");
                Assert(vm.CollationMatchCountText == "Showing 3,885 of 3,885 collations",
                    $"Unexpected initial CollationMatchCountText: '{vm.CollationMatchCountText}'.");

                // Warm up JIT for filtering path before timing assertions
                vm.TargetCollation = "Warmup_Token";
                vm.TargetCollation = string.Empty;

                var sw = new System.Diagnostics.Stopwatch();

                // 1. Substring search by encoding suffix ("UTF8")
                sw.Restart();
                vm.TargetCollation = "UTF8";
                sw.Stop();
                Assert(sw.Elapsed.TotalMilliseconds < 50.0,
                    $"Filtering 3,885 collations for 'UTF8' took {sw.Elapsed.TotalMilliseconds:F2} ms (must be < 50 ms).");
                Assert(vm.FilteredCollationCount == 4, $"Expected 4 UTF8 matches, got {vm.FilteredCollationCount}.");
                Assert(vm.CollationMatchCountText == "Showing 4 of 3,885 collations",
                    $"Expected 'Showing 4 of 3,885 collations', got '{vm.CollationMatchCountText}'.");

                // 2. Substring search by sensitivity token ("100_CI_AS_SC_UTF8")
                sw.Restart();
                vm.TargetCollation = "100_CI_AS_SC_UTF8";
                sw.Stop();
                Assert(sw.Elapsed.TotalMilliseconds < 50.0,
                    $"Filtering 3,885 collations for '100_CI_AS_SC_UTF8' took {sw.Elapsed.TotalMilliseconds:F2} ms (must be < 50 ms).");
                Assert(vm.FilteredCollationCount == 3, $"Expected 3 matches for '100_CI_AS_SC_UTF8', got {vm.FilteredCollationCount}.");
                Assert(vm.CollationMatchCountText == "Showing 3 of 3,885 collations",
                    $"Expected 'Showing 3 of 3,885 collations', got '{vm.CollationMatchCountText}'.");

                // 3. Plain-language description search ("accent-sensitive" and "case-insensitive")
                sw.Restart();
                vm.TargetCollation = "accent-sensitive";
                sw.Stop();
                Assert(sw.Elapsed.TotalMilliseconds < 50.0,
                    $"Filtering 3,885 collations by description 'accent-sensitive' took {sw.Elapsed.TotalMilliseconds:F2} ms (must be < 50 ms).");
                Assert(vm.FilteredCollationCount > 100, $"Expected > 100 accent-sensitive matches from descriptions, got {vm.FilteredCollationCount}.");

                // 4. Multi-token space-separated case-insensitive search across name + description
                sw.Restart();
                vm.TargetCollation = "french supplementary utf-8";
                sw.Stop();
                Assert(sw.Elapsed.TotalMilliseconds < 50.0,
                    $"Multi-token filtering across 3,885 collations took {sw.Elapsed.TotalMilliseconds:F2} ms (must be < 50 ms).");
                Assert(vm.FilteredCollationCount == 1 && vm.FilteredCollations[0].Name == "French_100_CI_AS_SC_UTF8",
                    "Expected multi-token search 'french supplementary utf-8' to match French_100_CI_AS_SC_UTF8.");

                // 5. Partial prefix typing ("Latin1_General_") must NOT jump to Latin1_General_BIN
                sw.Restart();
                vm.TargetCollation = "Latin1_General_";
                sw.Stop();
                Assert(sw.Elapsed.TotalMilliseconds < 50.0,
                    $"Prefix filtering for 'Latin1_General_' took {sw.Elapsed.TotalMilliseconds:F2} ms (must be < 50 ms).");
                Assert(vm.TargetCollation == "Latin1_General_",
                    $"TargetCollation must remain 'Latin1_General_' without prefix autocompletion to _BIN, got '{vm.TargetCollation}'.");
                Assert(vm.FilteredCollations.Any(c => c.Name == "Latin1_General_100_CI_AS_SC_UTF8") &&
                       vm.FilteredCollations.Any(c => c.Name == "Latin1_General_BIN"),
                    "FilteredCollations should retain all matching Latin1_General_* collations.");
                Assert(!vm.ProcessCommand.CanExecute(null),
                    "Incomplete collation prefix 'Latin1_General_' must not allow execution.");
            });

            await RunAsyncTest("TargetCollation_InlineValidationAndCanExecute_BlocksInvalidIdenticalIncompleteUnrecognized_AndSupportsOfflineMode", async () =>
            {
                var prodDb = new DatabaseInfo { Name = "ProdAnalyticsDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { prodDb },
                    CollationsToReturn = new List<string>
                    {
                        "SQL_Latin1_General_CP1_CI_AS",
                        "Latin1_General_100_CI_AS",
                        "Latin1_General_100_CI_AS_SC_UTF8",
                        "Latin1_General_BIN"
                    },
                    CollationDescriptionsToReturn = new Dictionary<string, string>
                    {
                        ["SQL_Latin1_General_CP1_CI_AS"] = "Latin1-General, case-insensitive, accent-sensitive, SQL Server Sort Order 52",
                        ["Latin1_General_100_CI_AS"] = "Latin1-General, version 100, case-insensitive, accent-sensitive",
                        ["Latin1_General_100_CI_AS_SC_UTF8"] = "Latin1-General, version 100, case-insensitive, accent-sensitive, supplementary characters, UTF-8",
                        ["Latin1_General_BIN"] = "Latin1-General, binary sort"
                    }
                };

                using var vm = new MainViewModel(mockService);
                await vm.ConnectAsync();
                vm.SelectedDatabase = vm.Databases[0];

                // 1. Blank input: disabled, no error banner, no valid banner
                vm.TargetCollation = string.Empty;
                Assert(!vm.ProcessCommand.CanExecute(null), "Empty TargetCollation must disable ProcessCommand.");
                Assert(!vm.HasTargetCollationValidationError, "Empty TargetCollation must not display inline validation error.");
                Assert(!vm.ShowTargetCollationValidConfirmation, "Empty TargetCollation must not display valid confirmation.");

                // 2. Identical to SelectedDatabase.Collation (case-insensitive & trimmed)
                vm.TargetCollation = "  sql_latin1_general_cp1_ci_as  ";
                Assert(!vm.ProcessCommand.CanExecute(null), "Identical TargetCollation must disable ProcessCommand.");
                Assert(vm.HasTargetCollationValidationError, "Identical TargetCollation must display inline validation error.");
                Assert(vm.TargetCollationValidationMessage.Contains("matches the current database collation", StringComparison.OrdinalIgnoreCase) &&
                       vm.TargetCollationValidationMessage.Contains("SQL_Latin1_General_CP1_CI_AS", StringComparison.Ordinal),
                    $"Unexpected identical validation message: '{vm.TargetCollationValidationMessage}'.");

                // 3. Malformed syntax (spaces/hyphens/SQL punctuation)
                vm.TargetCollation = "case-insensitive";
                Assert(!vm.ProcessCommand.CanExecute(null), "Description keyword 'case-insensitive' is not a valid collation identifier and must disable ProcessCommand.");
                Assert(vm.HasTargetCollationValidationError, "Description keyword search string must show inline validation guidance until an item is selected.");
                Assert(vm.FilteredCollationCount == 3, $"Expected 3 matching collations for 'case-insensitive', got {vm.FilteredCollationCount}.");
                Assert(vm.TargetCollationValidationMessage.Contains("Select one of the 3 matching collations", StringComparison.Ordinal),
                    $"Expected matching-dropdown guidance for search phrase, got: '{vm.TargetCollationValidationMessage}'.");

                vm.TargetCollation = "Invalid;DROP TABLE";
                Assert(!vm.ProcessCommand.CanExecute(null), "Malformed SQL-like input must disable ProcessCommand.");
                Assert(vm.HasTargetCollationValidationError &&
                       vm.TargetCollationValidationMessage.Contains("letters, numbers, and underscores", StringComparison.OrdinalIgnoreCase),
                    $"Expected malformed character validation message, got: '{vm.TargetCollationValidationMessage}'.");

                // 4. Incomplete collation prefix with matches in catalog
                vm.TargetCollation = "Latin1_General_";
                Assert(!vm.ProcessCommand.CanExecute(null), "Incomplete collation prefix must disable ProcessCommand.");
                Assert(vm.HasTargetCollationValidationError &&
                       vm.TargetCollationValidationMessage.Contains("incomplete or not an exact collation name", StringComparison.OrdinalIgnoreCase),
                    $"Expected incomplete collation message, got: '{vm.TargetCollationValidationMessage}'.");

                // 5. Syntactically valid identifier missing from loaded SupportedCollations catalog
                vm.TargetCollation = "NonExistent_Collation_100_CI_AS";
                Assert(!vm.ProcessCommand.CanExecute(null), "Unrecognized collation missing from server catalog must disable ProcessCommand.");
                Assert(vm.HasTargetCollationValidationError &&
                       vm.TargetCollationValidationMessage.Contains("not recognized in the server's supported collation catalog", StringComparison.OrdinalIgnoreCase),
                    $"Expected unrecognized catalog message, got: '{vm.TargetCollationValidationMessage}'.");

                // 6. Valid distinct collation from catalog
                vm.TargetCollation = "Latin1_General_100_CI_AS_SC_UTF8";
                Assert(vm.ProcessCommand.CanExecute(null), "Valid distinct supported collation must enable ProcessCommand.");
                Assert(!vm.HasTargetCollationValidationError, "Valid collation must clear inline error message.");
                Assert(vm.IsTargetCollationValid && vm.ShowTargetCollationValidConfirmation,
                    "Valid distinct collation while connected must show confirmation banner.");
                Assert(vm.TargetCollationValidMessage == "Valid target collation selected (differs from SQL_Latin1_General_CP1_CI_AS).",
                    $"Unexpected TargetCollationValidMessage: '{vm.TargetCollationValidMessage}'.");

                // 7. Mutating SelectedDatabase.Collation in-place re-evaluates validation & CanExecute
                prodDb.Collation = "Latin1_General_100_CI_AS_SC_UTF8";
                Assert(!vm.ProcessCommand.CanExecute(null),
                    "Mutating SelectedDatabase.Collation to match TargetCollation must disable ProcessCommand immediately.");
                Assert(vm.HasTargetCollationValidationError,
                    "Mutating SelectedDatabase.Collation to match TargetCollation must surface inline validation message.");

                // 8. Offline / empty SupportedCollations fallback: manual entry validated by DatabaseService.IsValidCollationName
                var offlineService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo>
                    {
                        new DatabaseInfo { Name = "OfflineCatalogDB", Collation = "SQL_Latin1_General_CP1_CI_AS" }
                    },
                    CollationsToReturn = new List<string>()
                };

                using var offlineVm = new MainViewModel(offlineService);
                await offlineVm.ConnectAsync();
                offlineVm.SelectedDatabase = offlineVm.Databases[0];

                Assert(!offlineVm.HasSupportedCollations && offlineVm.CollationMatchCountText == string.Empty,
                    "When SupportedCollations is empty, match counter should be hidden/empty.");

                offlineVm.TargetCollation = "Custom_Manual_Collation_100_CI_AS";
                Assert(offlineVm.ProcessCommand.CanExecute(null),
                    "When SupportedCollations is empty, manual valid collation identifier must be permitted.");
                Assert(!offlineVm.HasTargetCollationValidationError,
                    "Manual valid collation identifier should not report validation error when catalog is empty.");

                offlineVm.TargetCollation = "Invalid Manual Collation!";
                Assert(!offlineVm.ProcessCommand.CanExecute(null),
                    "Invalid collation syntax must still block execution even when SupportedCollations is empty.");
                Assert(offlineVm.HasTargetCollationValidationError,
                    "Invalid collation syntax must show inline error when SupportedCollations is empty.");
            });

            RunSyncTest("MainWindowXaml_TargetCollationSubstringSearchDescriptionsMatchCounterAndPoliteValidation_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                string mainWindowCodeBehindPath = ResolveCollationModifierFilePath("MainWindow.xaml.cs");

                var doc = System.Xml.Linq.XDocument.Parse(File.ReadAllText(mainWindowXamlPath));
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";

                var targetConfigLabel = doc.Descendants()
                    .First(e => e.Name.LocalName == "Label" && e.Attribute("Content")?.Value == "Target Configuration");
                var siblings = targetConfigLabel.Parent!.Elements().ToList();
                var targetConfigContainer = siblings[siblings.IndexOf(targetConfigLabel) + 1];
                var targetCollationPanel = targetConfigContainer.Elements().First(e => e.Name.LocalName == "StackPanel");

                // Verify ComboBox configuration inside first inner StackPanel
                var combo = targetCollationPanel.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "ComboBox" && e.Attribute(xNs + "Name")?.Value == "TargetCollationInput");
                Assert(combo != null, "TargetCollationInput ComboBox must reside inside the first inner StackPanel of Target Configuration.");
                Assert(combo!.Attribute("ItemsSource")?.Value == "{Binding FilteredCollations}",
                    "TargetCollationInput must bind ItemsSource to FilteredCollations.");
                Assert(combo.Attribute("IsTextSearchEnabled")?.Value == "False",
                    "TargetCollationInput must set IsTextSearchEnabled=\"False\" to prevent WPF prefix autocompletion to _BIN.");
                Assert(combo.Attribute("StaysOpenOnEdit")?.Value == "True",
                    "TargetCollationInput must set StaysOpenOnEdit=\"True\".");
                Assert(combo.Attribute("TextSearch.TextPath")?.Value == "Name",
                    "TargetCollationInput must set TextSearch.TextPath=\"Name\".");
                Assert(combo.Attribute("VirtualizingPanel.IsVirtualizing")?.Value == "True" &&
                       combo.Attribute("VirtualizingPanel.VirtualizationMode")?.Value == "Recycling",
                    "TargetCollationInput must preserve VirtualizingStackPanel recycling virtualization.");

                // Verify ItemTemplate renders both Name and Description
                var itemTemplate = combo.Elements().FirstOrDefault(e => e.Name.LocalName == "ComboBox.ItemTemplate");
                Assert(itemTemplate != null, "TargetCollationInput must define a ComboBox.ItemTemplate.");
                var templateTextBlocks = itemTemplate!.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToList();
                Assert(templateTextBlocks.Any(tb => tb.Attribute("Text")?.Value == "{Binding Name}") &&
                       templateTextBlocks.Any(tb => tb.Attribute("Text")?.Value == "{Binding Description}"),
                    "TargetCollationInput ItemTemplate must render both {Binding Name} and {Binding Description}.");

                // Verify visible match counter inside first inner StackPanel
                var matchCounter = targetCollationPanel.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "TextBlock" && e.Attribute(xNs + "Name")?.Value == "CollationMatchCountText");
                Assert(matchCounter != null, "CollationMatchCountText must reside inside the first inner StackPanel.");
                Assert(matchCounter!.Attribute("Text")?.Value == "{Binding CollationMatchCountText}",
                    "CollationMatchCountText must bind to CollationMatchCountText.");
                Assert(matchCounter.Attribute("AutomationProperties.LiveSetting")?.Value == "Polite",
                    "CollationMatchCountText must announce politely to screen readers.");

                // Verify polite inline validation error and confirmation banners inside first inner StackPanel
                var validationText = targetCollationPanel.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "TextBlock" && e.Attribute(xNs + "Name")?.Value == "lblTargetCollationValidation");
                Assert(validationText != null, "lblTargetCollationValidation must reside inside the first inner StackPanel.");
                Assert(validationText!.Attribute("Text")?.Value == "{Binding TargetCollationValidationMessage}",
                    "lblTargetCollationValidation must bind to TargetCollationValidationMessage.");
                Assert(validationText.Attribute("AutomationProperties.LiveSetting")?.Value == "Polite",
                    "lblTargetCollationValidation must set AutomationProperties.LiveSetting=\"Polite\".");

                var validText = targetCollationPanel.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "TextBlock" && e.Attribute(xNs + "Name")?.Value == "lblTargetCollationValid");
                Assert(validText != null && validText.Attribute("AutomationProperties.LiveSetting")?.Value == "Polite",
                    "lblTargetCollationValid must reside inside the first inner StackPanel with Polite LiveSetting.");

                // Verify MainWindow.xaml.cs preserves PART_EditableTextBox AutomationProperties forwarding and cleanup
                string codeBehind = File.ReadAllText(mainWindowCodeBehindPath);
                Assert(codeBehind.Contains("PART_EditableTextBox", StringComparison.Ordinal) &&
                       codeBehind.Contains("AutomationProperties.SetName(textBox", StringComparison.Ordinal) &&
                       codeBehind.Contains("AutomationProperties.SetLabeledBy(textBox", StringComparison.Ordinal) &&
                       codeBehind.Contains("AutomationProperties.SetHelpText(textBox", StringComparison.Ordinal),
                    "MainWindow.xaml.cs must preserve PART_EditableTextBox AutomationProperties forwarding.");
                Assert(codeBehind.Contains("_editableCollationTextBox.TextChanged -= EditableCollationTextBox_TextChanged", StringComparison.Ordinal),
                    "MainWindow.xaml.cs must unsubscribe EditableCollationTextBox_TextChanged to prevent leaks.");
            });

            RunSyncTest("MainViewModel_TrustServerCertificate_DefaultsToFalse_NotifiesPropertyChanged_AndClearsErrorDiagnostics", () =>
            {
                using var vm = new MainViewModel(new MockDatabaseService());
                Assert(vm.TrustServerCertificate == false, "TrustServerCertificate must default to false.");

                var notifiedProperties = new List<string>();
                vm.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName != null)
                    {
                        notifiedProperties.Add(e.PropertyName);
                    }
                };

                vm.SetStatus(
                    "Connection error occurred.",
                    "Error: The certificate chain was issued by an authority that is not trusted.",
                    "Error Type: Microsoft.Data.SqlClient.SqlException\nMessage: The certificate chain was issued by an authority that is not trusted.");
                Assert(vm.HasDetailedError, "Expected HasDetailedError to be true after seeding connection error.");
                Assert(!string.IsNullOrEmpty(vm.StatusToolTip), "Expected StatusToolTip to be populated after seeding connection error.");

                notifiedProperties.Clear();
                vm.TrustServerCertificate = true;

                Assert(vm.TrustServerCertificate == true, "Expected TrustServerCertificate to update to true.");
                Assert(notifiedProperties.Contains(nameof(MainViewModel.TrustServerCertificate)),
                    "Updating TrustServerCertificate must raise PropertyChanged(TrustServerCertificate).");
                Assert(vm.DetailedError == null && !vm.HasDetailedError,
                    "Updating TrustServerCertificate must clear prior DetailedError diagnostics.");
                Assert(vm.StatusToolTip == null,
                    "Updating TrustServerCertificate must clear prior StatusToolTip diagnostics.");

                // Re-assigning the same value must be a no-op
                notifiedProperties.Clear();
                vm.TrustServerCertificate = true;
                Assert(!notifiedProperties.Contains(nameof(MainViewModel.TrustServerCertificate)),
                    "Assigning identical TrustServerCertificate value must not fire duplicate PropertyChanged.");

                // Toggling back to false must also notify and clear any seeded error diagnostics
                vm.SetStatus("Connection error occurred.", "Error: Login failed.", "Detailed login failure");
                notifiedProperties.Clear();
                vm.TrustServerCertificate = false;

                Assert(vm.TrustServerCertificate == false, "Expected TrustServerCertificate to update back to false.");
                Assert(notifiedProperties.Contains(nameof(MainViewModel.TrustServerCertificate)),
                    "Toggling TrustServerCertificate back to false must raise PropertyChanged(TrustServerCertificate).");
                Assert(vm.DetailedError == null && !vm.HasDetailedError && vm.StatusToolTip == null,
                    "Toggling TrustServerCertificate back to false must clear prior error diagnostics.");
            });

            await RunAsyncTest("ConnectAsync_ForwardsTrustServerCertificate_FalseAndTrue_AndLocksCheckBoxStateWhileConnectedOrBusy", async () =>
            {
                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { new DatabaseInfo { Name = "DevDb" } }
                };

                using var vm = new MainViewModel(mockService);
                Assert(vm.CanEditConnectionParameters, "CanEditConnectionParameters must be true initially.");
                Assert(vm.TrustServerCertificate == false, "TrustServerCertificate must default to false.");

                // 1. Default connection forwards trustServerCertificate = false
                await vm.ConnectAsync();
                Assert(mockService.LastTrustServerCertificate == false,
                    $"Expected ConnectAsync to forward TrustServerCertificate=false by default, got {mockService.LastTrustServerCertificate}.");
                Assert(vm.IsConnected && !vm.CanEditConnectionParameters,
                    "CanEditConnectionParameters must be false when connected.");

                vm.Disconnect();
                Assert(!vm.IsConnected && vm.CanEditConnectionParameters,
                    "CanEditConnectionParameters must re-enable after Disconnect().");

                // 2. Opt-in connection forwards trustServerCertificate = true and locks while busy and connected
                var connectionStarted = new TaskCompletionSource<bool>();
                var releaseConnection = new TaskCompletionSource<bool>();
                mockService.OnTestConnection = async _ =>
                {
                    connectionStarted.SetResult(true);
                    await releaseConnection.Task;
                    return true;
                };

                vm.TrustServerCertificate = true;
                var connectTask = vm.ConnectAsync();
                await connectionStarted.Task;

                Assert(vm.IsBusy && !vm.IsConnected, "Expected IsBusy=true while connection is in progress.");
                Assert(!vm.CanEditConnectionParameters, "CanEditConnectionParameters must be false while IsBusy is true.");
                Assert(mockService.LastTrustServerCertificate == true,
                    $"Expected ConnectAsync to forward TrustServerCertificate=true, got {mockService.LastTrustServerCertificate}.");

                releaseConnection.SetResult(true);
                await connectTask;

                Assert(vm.IsConnected && !vm.IsBusy && !vm.CanEditConnectionParameters,
                    "CanEditConnectionParameters must remain false while IsConnected is true.");

                vm.Disconnect();
                Assert(vm.CanEditConnectionParameters,
                    "CanEditConnectionParameters must be true again after Disconnect().");
                Assert(vm.TrustServerCertificate == true,
                    "Disconnect() should preserve current session TrustServerCertificate selection.");
            });

            await RunAsyncTest("DatabaseService_SetConnectionString_PreservesMandatoryTls_AndClearsCollationCacheWhenTrustChanges", async () =>
            {
                using var logger = new LoggerService();
                var dbService = new TestableDatabaseService(logger);
                var connStrField = typeof(DatabaseService).GetField("_connectionString", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert(connStrField != null, "DatabaseService must declare private _connectionString field.");

                // 1. Default trustServerCertificate = false keeps Mandatory encryption and strict cert validation
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "", trustServerCertificate: false);
                var builderFalse = new SqlConnectionStringBuilder((string)connStrField!.GetValue(dbService)!);
                Assert(builderFalse.Encrypt == SqlConnectionEncryptOption.Mandatory,
                    $"Expected Encrypt=Mandatory when trustServerCertificate=false, got {builderFalse.Encrypt}.");
                Assert(builderFalse.TrustServerCertificate == false,
                    "Expected TrustServerCertificate=false in connection string.");

                await dbService.PreflightCheckAsync("TestDB", "", "SQL_Latin1_General_CP1_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 1,
                    $"Expected 1 collation query on initial connection, got {dbService.GetSupportedCollationsCallCount}.");

                // Calling SetConnectionString with identical trustServerCertificate preserves cache
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "", trustServerCertificate: false);
                await dbService.PreflightCheckAsync("TestDB", "", "SQL_Latin1_General_CP1_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 1,
                    "Collation cache must be preserved when connection string and trustServerCertificate do not change.");

                // 2. Enabling trustServerCertificate = true keeps Mandatory encryption and invalidates collation cache
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "", trustServerCertificate: true);
                var builderTrue = new SqlConnectionStringBuilder((string)connStrField.GetValue(dbService)!);
                Assert(builderTrue.Encrypt == SqlConnectionEncryptOption.Mandatory,
                    $"Expected Encrypt=Mandatory to remain enforced when trustServerCertificate=true, got {builderTrue.Encrypt}.");
                Assert(builderTrue.TrustServerCertificate == true,
                    "Expected TrustServerCertificate=true in connection string.");

                await dbService.PreflightCheckAsync("TestDB", "", "SQL_Latin1_General_CP1_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 2,
                    $"Collation cache must be cleared when trustServerCertificate changes to true, got call count {dbService.GetSupportedCollationsCallCount}.");

                // 3. Reverting trustServerCertificate = false invalidates collation cache again
                dbService.SetConnectionString("localhost", "Windows Authentication", "", "", trustServerCertificate: false);
                await dbService.PreflightCheckAsync("TestDB", "", "SQL_Latin1_General_CP1_CI_AS");
                Assert(dbService.GetSupportedCollationsCallCount == 3,
                    $"Collation cache must be cleared when trustServerCertificate reverts to false, got call count {dbService.GetSupportedCollationsCallCount}.");
            });

            RunSyncTest("AppXaml_And_MainWindowXaml_TrustServerCertificateCheckBox_WcagAccessibilityAndLayout_Configured", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");

                var appDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(appXamlPath));
                var mainDoc = System.Xml.Linq.XDocument.Parse(System.IO.File.ReadAllText(mainWindowXamlPath));
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";

                static double RelativeLuminance(int r, int g, int b)
                {
                    static double Channel(int c)
                    {
                        double s = c / 255.0;
                        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
                    }
                    return 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
                }

                static double ContrastRatio((int R, int G, int B) c1, (int R, int G, int B) c2)
                {
                    double l1 = RelativeLuminance(c1.R, c1.G, c1.B);
                    double l2 = RelativeLuminance(c2.R, c2.G, c2.B);
                    return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
                }

                // 1. Verify accessible implicit CheckBox style in App.xaml
                var checkBoxStyle = appDoc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "Style" &&
                    e.Attribute("TargetType")?.Value == "CheckBox" &&
                    e.Attributes().All(a => a.Name.LocalName != "Key"));
                Assert(checkBoxStyle != null, "App.xaml must declare an implicit <Style TargetType=\"CheckBox\">.");

                var setters = checkBoxStyle!.Elements().Where(e => e.Name.LocalName == "Setter").ToList();
                double styleMinHeight = double.TryParse(setters.FirstOrDefault(s => s.Attribute("Property")?.Value == "MinHeight")?.Attribute("Value")?.Value, out var smh) ? smh : 0;
                double styleMinWidth = double.TryParse(setters.FirstOrDefault(s => s.Attribute("Property")?.Value == "MinWidth")?.Attribute("Value")?.Value, out var smw) ? smw : 0;
                Assert(styleMinHeight >= 24.0, $"CheckBox style MinHeight ({styleMinHeight}) must be >= 24 DIP per WCAG 2.2 SC 2.5.8.");
                Assert(styleMinWidth >= 24.0, $"CheckBox style MinWidth ({styleMinWidth}) must be >= 24 DIP per WCAG 2.2 SC 2.5.8.");
                Assert(setters.Any(s => s.Attribute("Property")?.Value == "FocusVisualStyle" && s.Attribute("Value")?.Value == "{StaticResource FocusVisualStyle}"),
                    "CheckBox style must use shared {StaticResource FocusVisualStyle}.");
                Assert(setters.Any(s => s.Attribute("Property")?.Value == "BorderBrush" && s.Attribute("Value")?.Value == "{StaticResource InputRestingBorderBrush}"),
                    "CheckBox style must use shared {StaticResource InputRestingBorderBrush}.");
                Assert(setters.Any(s => s.Attribute("Property")?.Value == "Foreground" && s.Attribute("Value")?.Value == "{StaticResource CardPrimaryTextBrush}"),
                    "CheckBox style must use shared {StaticResource CardPrimaryTextBrush}.");
                Assert(setters.Any(s => s.Attribute("Property")?.Value == "BorderThickness" && s.Attribute("Value")?.Value == "1"),
                    "CheckBox style must set BorderThickness=\"1\" to prevent layout shift.");

                var allTriggerSetters = checkBoxStyle.Descendants()
                    .Where(e => e.Name.LocalName == "Trigger" || e.Name.LocalName == "MultiTrigger")
                    .SelectMany(t => t.Elements().Where(e => e.Name.LocalName == "Setter"))
                    .ToList();
                Assert(!allTriggerSetters.Any(s => s.Attribute("Property")?.Value == "BorderThickness"),
                    "CheckBox triggers must not alter BorderThickness (no layout shift on focus/hover/check).");

                var styleTriggers = checkBoxStyle.Elements().FirstOrDefault(e => e.Name.LocalName == "Style.Triggers");
                Assert(styleTriggers != null, "CheckBox style must declare Style.Triggers.");
                var disabledTrigger = styleTriggers!.Elements().FirstOrDefault(t =>
                    t.Name.LocalName == "Trigger" &&
                    t.Attribute("Property")?.Value == "IsEnabled" &&
                    t.Attribute("Value")?.Value == "False");
                Assert(disabledTrigger != null, "CheckBox style must define IsEnabled=\"False\" trigger.");
                Assert(disabledTrigger!.Elements().Any(s => s.Attribute("Property")?.Value == "Background" && s.Attribute("Value")?.Value == "{StaticResource DisabledBackgroundBrush}"),
                    "CheckBox disabled trigger must set Background to {StaticResource DisabledBackgroundBrush}.");
                Assert(disabledTrigger.Elements().Any(s => s.Attribute("Property")?.Value == "Foreground" && s.Attribute("Value")?.Value == "{StaticResource DisabledForegroundBrush}"),
                    "CheckBox disabled trigger must set Foreground to {StaticResource DisabledForegroundBrush}.");

                // Verify WCAG 2.2 contrast ratios for tokens used by CheckBox and helper text
                var white = (0xFF, 0xFF, 0xFF);
                var restingBorder = (0x64, 0x74, 0x8B); // InputRestingBorderBrush
                var checkedFill = (0x1D, 0x4E, 0xD8);   // SecondaryButtonBackgroundBrush
                var focusRing = (0x02, 0x84, 0xC7);     // FocusBorderBrush
                var primaryText = (0x1E, 0x29, 0x3B);   // CardPrimaryTextBrush
                var secondaryText = (0x33, 0x41, 0x55); // CardSecondaryTextBrush
                var disabledBg = (0xE2, 0xE8, 0xF0);    // DisabledBackgroundBrush
                var disabledFg = (0x47, 0x55, 0x69);    // DisabledForegroundBrush

                Assert(ContrastRatio(restingBorder, white) >= 3.0, "InputRestingBorderBrush must meet >= 3:1 against White.");
                Assert(ContrastRatio(checkedFill, white) >= 3.0, "Checked indicator fill and white checkmark must meet >= 3:1.");
                Assert(ContrastRatio(focusRing, white) >= 3.0, "FocusBorderBrush must meet >= 3:1 against White.");
                Assert(ContrastRatio(primaryText, white) >= 4.5, "CardPrimaryTextBrush must meet >= 4.5:1 against White.");
                Assert(ContrastRatio(secondaryText, white) >= 4.5, "CardSecondaryTextBrush helper text must meet >= 4.5:1 against White.");
                Assert(ContrastRatio(disabledFg, disabledBg) >= 3.0, "Disabled checkmark stroke must remain >= 3:1 against DisabledBackgroundBrush.");

                // 2. Verify TrustServerCertificateCheckBox and helper text in MainWindow.xaml Authentication panel
                var passwordBox = mainDoc.Descendants().FirstOrDefault(e =>
                    e.Name.LocalName == "PasswordBox" && e.Attribute(xNs + "Name")?.Value == "PasswordBoxInput");
                Assert(passwordBox != null, "MainWindow.xaml must contain PasswordBoxInput.");

                var authStackPanel = passwordBox!.Parent;
                Assert(authStackPanel != null && authStackPanel.Name.LocalName == "StackPanel",
                    "Authentication panel controls must reside inside the Authentication StackPanel.");

                var authChildren = authStackPanel!.Elements().ToList();
                int passwordIndex = authChildren.IndexOf(passwordBox);
                int checkBoxIndex = authChildren.FindIndex(e =>
                    e.Name.LocalName == "CheckBox" && e.Attribute(xNs + "Name")?.Value == "TrustServerCertificateCheckBox");
                int helperTextIndex = authChildren.FindIndex(e =>
                    e.Name.LocalName == "TextBlock" && e.Attribute(xNs + "Name")?.Value == "TrustServerCertificateHelpText");
                int connectRowIndex = authChildren.FindIndex(e =>
                    (e.Name.LocalName == "WrapPanel" || e.Name.LocalName == "StackPanel") &&
                    e.Descendants().Any(b => b.Name.LocalName == "Button" && b.Attribute(xNs + "Name")?.Value == "btnConnect"));

                Assert(checkBoxIndex > passwordIndex && checkBoxIndex < connectRowIndex,
                    $"TrustServerCertificateCheckBox (index {checkBoxIndex}) must be placed between PasswordBoxInput ({passwordIndex}) and btnConnect row ({connectRowIndex}).");
                Assert(helperTextIndex > checkBoxIndex && helperTextIndex < connectRowIndex,
                    $"TrustServerCertificateHelpText (index {helperTextIndex}) must appear after TrustServerCertificateCheckBox ({checkBoxIndex}) and before btnConnect row ({connectRowIndex}).");

                var trustCheckBox = authChildren[checkBoxIndex];
                var helpTextBlock = authChildren[helperTextIndex];

                Assert(trustCheckBox.Attribute("Content")?.Value == "Trust server certificate",
                    $"Expected CheckBox Content='Trust server certificate', got '{trustCheckBox.Attribute("Content")?.Value}'.");
                Assert(trustCheckBox.Attribute("AutomationProperties.Name")?.Value == "Trust server certificate",
                    $"Expected AutomationProperties.Name='Trust server certificate', got '{trustCheckBox.Attribute("AutomationProperties.Name")?.Value}'.");

                double checkBoxMinHeight = double.TryParse(trustCheckBox.Attribute("MinHeight")?.Value, out var cbmh) ? cbmh : 0;
                Assert(checkBoxMinHeight >= 24.0, $"TrustServerCertificateCheckBox MinHeight ({checkBoxMinHeight}) must be >= 24 DIP.");

                string isCheckedBinding = trustCheckBox.Attribute("IsChecked")?.Value ?? string.Empty;
                Assert(isCheckedBinding.Contains("Binding") && isCheckedBinding.Contains("TrustServerCertificate"),
                    $"TrustServerCertificateCheckBox IsChecked must bind to TrustServerCertificate, got '{isCheckedBinding}'.");

                Assert(trustCheckBox.Attribute("IsEnabled")?.Value == "{Binding CanEditConnectionParameters}",
                    $"TrustServerCertificateCheckBox IsEnabled must bind to '{{Binding CanEditConnectionParameters}}', got '{trustCheckBox.Attribute("IsEnabled")?.Value}'.");

                string helpTextAttr = trustCheckBox.Attribute("AutomationProperties.HelpText")?.Value ?? string.Empty;
                string toolTipAttr = trustCheckBox.Attribute("ToolTip")?.Value ?? string.Empty;
                string inlineHelperText = helpTextBlock.Attribute("Text")?.Value ?? string.Empty;

                Assert(!string.IsNullOrWhiteSpace(helpTextAttr) &&
                       helpTextAttr.Contains("certificate authority", StringComparison.OrdinalIgnoreCase) &&
                       helpTextAttr.Contains("encryption", StringComparison.OrdinalIgnoreCase),
                    $"AutomationProperties.HelpText must explain bypassing CA validation for encrypted connections, got '{helpTextAttr}'.");
                Assert(!string.IsNullOrWhiteSpace(toolTipAttr) &&
                       toolTipAttr.Contains("certificate authority", StringComparison.OrdinalIgnoreCase) &&
                       toolTipAttr.Contains("encryption", StringComparison.OrdinalIgnoreCase),
                    $"ToolTip must explain bypassing CA validation for encrypted connections, got '{toolTipAttr}'.");
                Assert(!string.IsNullOrWhiteSpace(inlineHelperText) &&
                       inlineHelperText.Contains("certificate authority", StringComparison.OrdinalIgnoreCase) &&
                       inlineHelperText.Contains("encryption", StringComparison.OrdinalIgnoreCase),
                    $"Inline helper TextBlock must explain bypassing CA validation for encrypted connections, got '{inlineHelperText}'.");

                Assert(helpTextBlock.Attribute("Foreground")?.Value == "{StaticResource CardSecondaryTextBrush}",
                    "Helper TextBlock must use high-contrast {StaticResource CardSecondaryTextBrush}.");
                Assert(helpTextBlock.Attribute("TextWrapping")?.Value == "Wrap",
                    "Helper TextBlock must set TextWrapping=\"Wrap\".");

                // Guardrails: omit HeadingLevel and UWP properties
                Assert(trustCheckBox.Attribute("AutomationProperties.HeadingLevel") == null,
                    "TrustServerCertificateCheckBox must omit AutomationProperties.HeadingLevel.");
                Assert(helpTextBlock.Attribute("AutomationProperties.HeadingLevel") == null,
                    "TrustServerCertificateHelpText must omit AutomationProperties.HeadingLevel.");
                Assert(!trustCheckBox.Attributes().Any(a => a.Name.LocalName.Contains("DescribedBy", StringComparison.Ordinal) || a.Name.LocalName.Contains("FullDescription", StringComparison.Ordinal)),
                    "TrustServerCertificateCheckBox must use AutomationProperties.HelpText instead of UWP properties.");
            });

            RunSyncTest("ViewModelBase_INotifyDataErrorInfo_ManagesPropertyErrorsDeduplicatesAndNotifies", () =>
            {
                var mockService = new MockDatabaseService();
                using var vm = new MainViewModel(mockService);

                INotifyDataErrorInfo errorInfo = vm;
                Assert(!errorInfo.HasErrors, "Fresh MainViewModel must start with HasErrors == false.");
                Assert(!errorInfo.GetErrors(null).Cast<object>().Any(), "GetErrors(null) must be empty when no errors exist.");
                Assert(!errorInfo.GetErrors(string.Empty).Cast<object>().Any(), "GetErrors(\"\") must be empty when no errors exist.");
                Assert(!errorInfo.GetErrors(nameof(MainViewModel.ServerName)).Cast<object>().Any(), "ServerName errors must start empty.");
                Assert(!errorInfo.GetErrors(nameof(MainViewModel.Username)).Cast<object>().Any(), "Username errors must start empty.");
                Assert(!errorInfo.GetErrors(nameof(MainViewModel.SelectedDatabase)).Cast<object>().Any(), "SelectedDatabase errors must start empty.");
                Assert(!errorInfo.GetErrors(nameof(MainViewModel.TargetCollation)).Cast<object>().Any(), "TargetCollation errors must start empty.");

                var errorsChangedProperties = new List<string?>();
                var propertyChangedNames = new List<string?>();
                errorInfo.ErrorsChanged += (_, e) => errorsChangedProperties.Add(e.PropertyName);
                vm.PropertyChanged += (_, e) => propertyChangedNames.Add(e.PropertyName);

                vm.ServerName = string.Empty;

                Assert(vm.HasErrors, "Blank ServerName must set HasErrors == true.");
                Assert(vm.HasServerNameError, "Blank ServerName must set HasServerNameError == true.");
                Assert(vm.ServerNameError == "Server Name is required.",
                    $"Expected ServerNameError 'Server Name is required.', got '{vm.ServerNameError}'.");
                var serverErrors = errorInfo.GetErrors(nameof(MainViewModel.ServerName)).Cast<string>().ToList();
                Assert(serverErrors.Count == 1 && serverErrors[0] == "Server Name is required.",
                    "GetErrors(ServerName) must return the exact ServerName error message.");
                var allErrors = errorInfo.GetErrors(null).Cast<string>().ToList();
                Assert(allErrors.Contains("Server Name is required."),
                    "GetErrors(null) must include active property errors.");
                Assert(errorsChangedProperties.Count == 1 && errorsChangedProperties[0] == nameof(MainViewModel.ServerName),
                    "ErrorsChanged must fire once for ServerName when transitioning from valid to invalid.");
                Assert(propertyChangedNames.Contains(nameof(INotifyDataErrorInfo.HasErrors)),
                    "PropertyChanged must notify HasErrors when transitioning from clean to errored.");
                Assert(propertyChangedNames.Contains(nameof(MainViewModel.ServerNameError)) &&
                       propertyChangedNames.Contains(nameof(MainViewModel.HasServerNameError)),
                    "PropertyChanged must notify ServerNameError and HasServerNameError.");

                // Setting another whitespace value keeps the same error message without duplicate ErrorsChanged notifications
                errorsChangedProperties.Clear();
                vm.ServerName = "   ";
                Assert(errorsChangedProperties.Count == 0,
                    "Setting whitespace ServerName with unchanged error message must not emit duplicate ErrorsChanged.");
                Assert(vm.HasServerNameError, "Whitespace ServerName must remain invalid.");

                // Restoring valid ServerName clears errors and notifies
                propertyChangedNames.Clear();
                vm.ServerName = "sql-prod-01";
                Assert(!vm.HasErrors, "Valid ServerName must restore HasErrors == false.");
                Assert(!vm.HasServerNameError && string.IsNullOrEmpty(vm.ServerNameError),
                    "Valid ServerName must clear ServerNameError and HasServerNameError.");
                Assert(!errorInfo.GetErrors(nameof(MainViewModel.ServerName)).Cast<object>().Any(),
                    "GetErrors(ServerName) must be empty after clearing error.");
                Assert(errorsChangedProperties.Count == 1 && errorsChangedProperties[0] == nameof(MainViewModel.ServerName),
                    "ErrorsChanged must fire when ServerName error clears.");
                Assert(propertyChangedNames.Contains(nameof(INotifyDataErrorInfo.HasErrors)),
                    "PropertyChanged must notify HasErrors when last error clears.");
            });

            RunSyncTest("Validation_AuthenticationFields_ServerNameAndUsernameAcrossAuthModeSwitches", () =>
            {
                var mockService = new MockDatabaseService();
                using var vm = new MainViewModel(mockService);

                Assert(vm.SelectedAuthenticationType == "Windows Authentication", "Default authentication should be Windows Authentication.");
                Assert(!vm.IsSqlServerAuth, "IsSqlServerAuth must be false in Windows Authentication.");
                Assert(!vm.HasUsernameError && string.IsNullOrEmpty(vm.UsernameError), "Windows Authentication must not report Username error.");
                Assert(vm.ConnectCommand.CanExecute(null), "ConnectCommand should be enabled with default localhost and Windows Auth.");

                // Blank ServerName disables ConnectCommand and exposes inline error
                vm.ServerName = " \t ";
                Assert(vm.HasServerNameError && vm.ServerNameError == "Server Name is required.",
                    "Whitespace ServerName must emit 'Server Name is required.'.");
                Assert(!vm.ConnectCommand.CanExecute(null), "ConnectCommand must be disabled when ServerName is whitespace.");

                vm.ServerName = "localhost";
                Assert(!vm.HasServerNameError, "Non-empty ServerName must clear ServerNameError.");
                Assert(vm.ConnectCommand.CanExecute(null), "ConnectCommand must re-enable once ServerName is restored.");

                // Switching to SQL Server Authentication with blank Username immediately validates Username
                vm.SelectedAuthenticationType = "SQL Server Authentication";
                Assert(vm.IsSqlServerAuth, "IsSqlServerAuth must be true in SQL Server Authentication.");
                Assert(vm.HasUsernameError, "Blank Username in SQL Server Authentication must set HasUsernameError == true.");
                Assert(vm.UsernameError == "Username is required for SQL Server Authentication.",
                    $"Unexpected UsernameError: '{vm.UsernameError}'.");
                Assert(!vm.ConnectCommand.CanExecute(null), "ConnectCommand must be disabled when SQL Auth Username is blank.");

                vm.Username = "   ";
                Assert(vm.HasUsernameError, "Whitespace Username in SQL Server Authentication must remain invalid.");
                Assert(!vm.ConnectCommand.CanExecute(null), "ConnectCommand must remain disabled when SQL Auth Username is whitespace.");

                vm.Username = "sa";
                Assert(!vm.HasUsernameError && string.IsNullOrEmpty(vm.UsernameError),
                    "Non-empty Username in SQL Server Authentication must clear UsernameError.");
                Assert(!vm.HasErrors, "Valid ServerName and Username must leave HasErrors == false.");
                Assert(vm.ConnectCommand.CanExecute(null), "ConnectCommand must be enabled when ServerName and SQL Auth Username are valid.");

                // Clearing Username triggers error; switching back to Windows Authentication clears Username and its validation error
                vm.Username = string.Empty;
                Assert(vm.HasUsernameError, "Clearing Username under SQL Server Authentication must re-emit UsernameError.");

                vm.SelectedAuthenticationType = "Windows Authentication";
                Assert(!vm.IsSqlServerAuth, "IsSqlServerAuth must be false after switching back to Windows Authentication.");
                Assert(string.IsNullOrEmpty(vm.Username), "Switching to Windows Authentication must clear Username.");
                Assert(!vm.HasUsernameError && string.IsNullOrEmpty(vm.UsernameError),
                    "Switching to Windows Authentication must clear Username validation error.");
                Assert(!vm.HasErrors, "HasErrors must be false after switching back to Windows Authentication with valid ServerName.");
                Assert(vm.ConnectCommand.CanExecute(null), "ConnectCommand must be enabled in Windows Authentication with valid ServerName.");
            });

            await RunAsyncTest("Validation_DatabaseOperations_SelectedDatabaseAndTargetCollation_LifecycleAndInequality", async () =>
            {
                var salesDb = new DatabaseInfo { Name = "SalesDB", Collation = "SQL_Latin1_General_CP1_CI_AS" };
                var analyticsDb = new DatabaseInfo { Name = "AnalyticsDB", Collation = "Latin1_General_100_CI_AS" };
                var emptyCollationDb = new DatabaseInfo { Name = "UnknownCollationDB", Collation = string.Empty };

                var mockService = new MockDatabaseService
                {
                    DatabasesToReturn = new List<DatabaseInfo> { salesDb, analyticsDb, emptyCollationDb },
                    CollationsToReturn = new List<string>
                    {
                        "SQL_Latin1_General_CP1_CI_AS",
                        "Latin1_General_100_CI_AS",
                        "Latin1_General_100_BIN2"
                    }
                };

                using var vm = new MainViewModel(mockService);
                Assert(!vm.HasSelectedDatabaseError && !vm.HasTargetCollationError,
                    "Disconnected initial ViewModel must not pre-populate database operation errors.");

                await vm.ConnectAsync();
                Assert(vm.IsConnected, "Expected connected state.");
                Assert(vm.HasSelectedDatabaseError, "Connected state with unselected database must flag SelectedDatabase.");
                Assert(vm.SelectedDatabaseError == "Select Database is required. Choose a database to continue.",
                    $"Unexpected SelectedDatabaseError: '{vm.SelectedDatabaseError}'.");
                Assert(vm.HasTargetCollationError, "Connected state with blank TargetCollation must flag TargetCollation.");
                Assert(vm.TargetCollationError == "New Collation Name is required.",
                    $"Unexpected TargetCollationError: '{vm.TargetCollationError}'.");
                Assert(!vm.ProcessCommand.CanExecute(null), "ProcessCommand must be disabled while mandatory fields are missing.");

                // Selecting SalesDB clears SelectedDatabaseError while keeping blank TargetCollationError
                vm.SelectedDatabase = vm.Databases[0];
                Assert(!vm.HasSelectedDatabaseError && string.IsNullOrEmpty(vm.SelectedDatabaseError),
                    "Selecting a database must clear SelectedDatabaseError.");
                Assert(vm.HasTargetCollationError && vm.TargetCollationError == "New Collation Name is required.",
                    "Blank TargetCollation must continue reporting 'New Collation Name is required.'.");

                // Exact match against SelectedDatabase.Collation
                vm.TargetCollation = "SQL_Latin1_General_CP1_CI_AS";
                Assert(vm.HasTargetCollationError, "Exact match with Database Default Collation must set HasTargetCollationError.");
                Assert(vm.TargetCollationError == "New Collation Name matches Database Default Collation (SQL_Latin1_General_CP1_CI_AS). Choose a different collation.",
                    $"Unexpected exact-match TargetCollationError: '{vm.TargetCollationError}'.");
                Assert(!vm.ProcessCommand.CanExecute(null), "ProcessCommand must be disabled when TargetCollation matches current collation.");

                // Case-insensitive and whitespace-padded match against SelectedDatabase.Collation
                vm.TargetCollation = "  sql_latin1_general_cp1_ci_as  ";
                Assert(vm.HasTargetCollationError, "Case-insensitive trimmed match must set HasTargetCollationError.");
                Assert(vm.TargetCollationError == "New Collation Name matches Database Default Collation (SQL_Latin1_General_CP1_CI_AS). Choose a different collation.",
                    $"Unexpected case-insensitive TargetCollationError: '{vm.TargetCollationError}'.");
                Assert(!vm.ProcessCommand.CanExecute(null), "ProcessCommand must be disabled on case-insensitive trimmed collation match.");

                // Distinct TargetCollation clears error and enables ProcessCommand
                vm.TargetCollation = "Latin1_General_100_CI_AS";
                Assert(!vm.HasTargetCollationError && string.IsNullOrEmpty(vm.TargetCollationError),
                    "Distinct TargetCollation must clear TargetCollationError.");
                Assert(!vm.HasErrors, "Valid connected configuration must have HasErrors == false.");
                Assert(vm.ProcessCommand.CanExecute(null), "ProcessCommand must be enabled when database and distinct TargetCollation are set.");

                // Switching SelectedDatabase to AnalyticsDB (whose collation matches TargetCollation) re-evaluates inequality immediately
                vm.SelectedDatabase = vm.Databases[1];
                Assert(vm.HasTargetCollationError,
                    "Switching to a database whose default collation matches TargetCollation must flag TargetCollation.");
                Assert(vm.TargetCollationError == "New Collation Name matches Database Default Collation (Latin1_General_100_CI_AS). Choose a different collation.",
                    $"Unexpected TargetCollationError after database switch: '{vm.TargetCollationError}'.");
                Assert(!vm.ProcessCommand.CanExecute(null), "ProcessCommand must be disabled when newly selected database matches TargetCollation.");

                // Database with empty/unknown default collation does not falsely trigger equality error
                vm.SelectedDatabase = vm.Databases[2];
                Assert(!vm.HasTargetCollationError,
                    "Database with empty Collation metadata must not report a false collation match error.");

                // In-place SelectedDatabase.Collation update (e.g., after alteration completes) triggers re-validation via PropertyChanged
                vm.SelectedDatabase = vm.Databases[0];
                vm.TargetCollation = "Latin1_General_100_BIN2";
                Assert(!vm.HasTargetCollationError && vm.ProcessCommand.CanExecute(null),
                    "Distinct TargetCollation before in-place collation update must be valid.");
                salesDb.Collation = "Latin1_General_100_BIN2";
                Assert(vm.HasTargetCollationError &&
                       vm.TargetCollationError == "New Collation Name matches Database Default Collation (Latin1_General_100_BIN2). Choose a different collation.",
                    "In-place DatabaseInfo.Collation update matching TargetCollation must immediately flag TargetCollationError.");
                Assert(!vm.ProcessCommand.CanExecute(null),
                    "ProcessCommand must disable after in-place DatabaseInfo.Collation matches TargetCollation.");

                // Disconnect clears session-scoped database & collation errors cleanly
                vm.Disconnect();
                Assert(!vm.IsConnected, "Expected disconnected state.");
                Assert(!vm.HasSelectedDatabaseError && !vm.HasTargetCollationError && !vm.HasErrors,
                    "Disconnect must clear SelectedDatabase and TargetCollation validation errors.");
            });

            RunSyncTest("AppXaml_ValidationErrorTriggers_ApplyStatusErrorBrushWithoutLayoutShift", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");
                string appContent = File.ReadAllText(appXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(appContent);

                Assert(appContent.Contains("x:Key=\"StatusErrorBrush\" Color=\"#B91C1C\"", StringComparison.Ordinal),
                    "App.xaml must define StatusErrorBrush with #B91C1C.");

                // Verify WCAG 2.2 contrast for #B91C1C against #FFFFFF (input surface) and #F8FAFC (window background)
                double errR = 185.0 / 255.0, errG = 28.0 / 255.0, errB = 28.0 / 255.0;
                double errRLin = errR <= 0.04045 ? errR / 12.92 : Math.Pow((errR + 0.055) / 1.055, 2.4);
                double errGLin = errG <= 0.04045 ? errG / 12.92 : Math.Pow((errG + 0.055) / 1.055, 2.4);
                double errBLin = errB <= 0.04045 ? errB / 12.92 : Math.Pow((errB + 0.055) / 1.055, 2.4);
                double errLum = 0.2126 * errRLin + 0.7152 * errGLin + 0.0722 * errBLin;

                double bgR = 248.0 / 255.0, bgG = 250.0 / 255.0, bgB = 252.0 / 255.0;
                double bgRLin = bgR <= 0.04045 ? bgR / 12.92 : Math.Pow((bgR + 0.055) / 1.055, 2.4);
                double bgGLin = bgG <= 0.04045 ? bgG / 12.92 : Math.Pow((bgG + 0.055) / 1.055, 2.4);
                double bgBLin = bgB <= 0.04045 ? bgB / 12.92 : Math.Pow((bgB + 0.055) / 1.055, 2.4);
                double slateLum = 0.2126 * bgRLin + 0.7152 * bgGLin + 0.0722 * bgBLin;

                double contrastOnWhite = (1.0 + 0.05) / (errLum + 0.05);
                double contrastOnSlate = (slateLum + 0.05) / (errLum + 0.05);
                Assert(contrastOnWhite >= 4.5 && contrastOnSlate >= 4.5,
                    $"StatusErrorBrush (#B91C1C) must satisfy WCAG 1.4.3 (>= 4.5:1) and 1.4.11 (>= 3.0:1), got {contrastOnWhite:F2}:1 on white and {contrastOnSlate:F2}:1 on #F8FAFC.");

                foreach (string targetType in new[] { "TextBox", "ComboBox" })
                {
                    var style = doc.Descendants().FirstOrDefault(e =>
                        e.Name.LocalName == "Style" &&
                        e.Attribute("TargetType")?.Value == targetType &&
                        e.Attributes().All(a => a.Name.LocalName != "Key"));
                    Assert(style != null, $"App.xaml must define an implicit <Style TargetType=\"{targetType}\">.");

                    var setters = style!.Elements().Where(e => e.Name.LocalName == "Setter").ToList();
                    Assert(setters.Any(s => s.Attribute("Property")?.Value == "BorderThickness" && s.Attribute("Value")?.Value == "1"),
                        $"{targetType} style must keep BorderThickness=\"1\".");
                    Assert(setters.Any(s => s.Attribute("Property")?.Value == "Validation.ErrorTemplate" && s.Attribute("Value")?.Value == "{x:Null}"),
                        $"{targetType} style must suppress WPF's clipped default red adorner via Validation.ErrorTemplate=\"{{x:Null}}\".");

                    var triggersElement = style.Elements().FirstOrDefault(e => e.Name.LocalName == "Style.Triggers");
                    Assert(triggersElement != null, $"{targetType} style must define Style.Triggers.");
                    var triggers = triggersElement!.Elements().Where(e => e.Name.LocalName == "Trigger").ToList();

                    int validationTriggerIdx = triggers.FindIndex(t =>
                        t.Attribute("Property")?.Value == "Validation.HasError" &&
                        t.Attribute("Value")?.Value == "True");
                    int disabledTriggerIdx = triggers.FindIndex(t =>
                        t.Attribute("Property")?.Value == "IsEnabled" &&
                        t.Attribute("Value")?.Value == "False");

                    Assert(validationTriggerIdx >= 0,
                        $"{targetType} style must declare <Trigger Property=\"Validation.HasError\" Value=\"True\">.");
                    Assert(disabledTriggerIdx > validationTriggerIdx,
                        $"{targetType} Validation.HasError trigger must precede IsEnabled=\"False\" trigger so disabled controls retain muted border styling.");

                    var validationSetters = triggers[validationTriggerIdx].Elements().Where(e => e.Name.LocalName == "Setter").ToList();
                    Assert(validationSetters.Any(s =>
                        s.Attribute("Property")?.Value == "BorderBrush" &&
                        s.Attribute("Value")?.Value == "{StaticResource StatusErrorBrush}"),
                        $"{targetType} Validation.HasError trigger must set BorderBrush to {{StaticResource StatusErrorBrush}}.");
                    Assert(!triggers.SelectMany(t => t.Elements()).Any(s => s.Attribute("Property")?.Value == "BorderThickness"),
                        $"{targetType} triggers must not alter BorderThickness.");
                }
            });

            RunSyncTest("MainWindowXamlAndCodeBehind_MandatoryLegendsRequiredStatesInstructionsAndPoliteErrors_Configured", () =>
            {
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                string xamlContent = File.ReadAllText(mainWindowXamlPath);
                var doc = System.Xml.Linq.XDocument.Parse(xamlContent);
                System.Xml.Linq.XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";

                System.Xml.Linq.XElement? FindByName(string name) =>
                    doc.Descendants().FirstOrDefault(e => e.Attribute(xNs + "Name")?.Value == name);

                // 1. Section-level '* Required field' legends in Authentication and Database Operations headers
                foreach (string legendName in new[] { "AuthRequiredLegend", "DatabaseOperationsRequiredLegend" })
                {
                    var legend = FindByName(legendName);
                    Assert(legend != null && legend.Name.LocalName == "TextBlock",
                        $"MainWindow.xaml must define TextBlock x:Name=\"{legendName}\".");
                    Assert(legend!.Value.Trim() == "* Required field",
                        $"{legendName} must display '* Required field', got '{legend.Value.Trim()}'.");
                    var legendAsteriskRun = legend.Descendants().FirstOrDefault(e =>
                        e.Name.LocalName == "Run" &&
                        e.Value.Trim() == "*" &&
                        e.Attribute("Foreground")?.Value == "{StaticResource StatusErrorBrush}");
                    Assert(legendAsteriskRun != null,
                        $"{legendName} must style the '*' legend marker with StatusErrorBrush.");
                }

                // 2. Mandatory field labels carry visible StatusErrorBrush '*' Run, omit HeadingLevel, and align input AutomationProperties.Name (WCAG 2.5.3)
                var expectedLabels = new (string LabelName, string InputName, string ExpectedName)[]
                {
                    ("ServerNameLabel", "ServerNameInput", "Server Name"),
                    ("UsernameLabel", "UsernameInput", "Username"),
                    ("SelectDatabaseLabel", "SelectDatabaseInput", "Select Database"),
                    ("TargetCollationLabel", "TargetCollationInput", "New Collation Name")
                };

                foreach (var (labelName, inputName, expectedName) in expectedLabels)
                {
                    var label = FindByName(labelName);
                    var input = FindByName(inputName);
                    Assert(label != null && label.Name.LocalName == "Label" && label.Attribute("Style")?.Value == "{StaticResource FormFieldLabel}",
                        $"MainWindow.xaml must contain FormFieldLabel <Label x:Name=\"{labelName}\">.");
                    Assert(label!.Attribute("AutomationProperties.HeadingLevel") == null,
                        $"{labelName} must not set AutomationProperties.HeadingLevel.");

                    var labelContainer = label.Parent ?? label;
                    var asteriskRun = labelContainer.Descendants().FirstOrDefault(e =>
                        e.Name.LocalName == "Run" &&
                        e.Value.Trim() == "*" &&
                        e.Attribute("Foreground")?.Value == "{StaticResource StatusErrorBrush}");
                    Assert(asteriskRun != null,
                        $"{labelName} row must include a visible '*' <Run Foreground=\"{{StaticResource StatusErrorBrush}}\"> marker.");
                    Assert(StripWpfAccessKey(label.Attribute("Content")?.Value) == expectedName,
                        $"{labelName} visible text (stripped of access key) must equal '{expectedName}', got '{label.Attribute("Content")?.Value}'.");

                    Assert(input != null, $"MainWindow.xaml must contain input x:Name=\"{inputName}\".");
                    Assert(input!.Attribute("AutomationProperties.LabeledBy")?.Value == $"{{Binding ElementName={labelName}}}",
                        $"{inputName} must bind AutomationProperties.LabeledBy to {labelName}.");
                    Assert(input.Attribute("AutomationProperties.Name")?.Value == expectedName,
                        $"{inputName} must set AutomationProperties.Name=\"{expectedName}\" for WCAG 2.5.3 Label in Name alignment.");
                }

                // 3. Programmatic AutomationProperties.IsRequiredForForm and ValidatesOnNotifyDataErrors=True on mandatory inputs
                var serverInput = FindByName("ServerNameInput");
                var usernameInput = FindByName("UsernameInput");
                var selectDbInput = FindByName("SelectDatabaseInput");
                var targetCollationInput = FindByName("TargetCollationInput");

                Assert(serverInput != null && serverInput.Attribute("AutomationProperties.IsRequiredForForm")?.Value == "True",
                    "ServerNameInput must set AutomationProperties.IsRequiredForForm=\"True\".");
                Assert(usernameInput != null && usernameInput.Attribute("AutomationProperties.IsRequiredForForm")?.Value == "{Binding IsSqlServerAuth}",
                    "UsernameInput must bind AutomationProperties.IsRequiredForForm=\"{Binding IsSqlServerAuth}\".");
                Assert(selectDbInput != null && selectDbInput.Attribute("AutomationProperties.IsRequiredForForm")?.Value == "True",
                    "SelectDatabaseInput must set AutomationProperties.IsRequiredForForm=\"True\".");
                Assert(targetCollationInput != null && targetCollationInput.Attribute("AutomationProperties.IsRequiredForForm")?.Value == "True",
                    "TargetCollationInput must set AutomationProperties.IsRequiredForForm=\"True\".");

                Assert(serverInput!.Attribute("Text")?.Value.Contains("ValidatesOnNotifyDataErrors=True", StringComparison.Ordinal) == true,
                    "ServerNameInput Text binding must enable ValidatesOnNotifyDataErrors=True.");
                Assert(usernameInput!.Attribute("Text")?.Value.Contains("ValidatesOnNotifyDataErrors=True", StringComparison.Ordinal) == true,
                    "UsernameInput Text binding must enable ValidatesOnNotifyDataErrors=True.");
                Assert(selectDbInput!.Attribute("SelectedItem")?.Value.Contains("ValidatesOnNotifyDataErrors=True", StringComparison.Ordinal) == true,
                    "SelectDatabaseInput SelectedItem binding must enable ValidatesOnNotifyDataErrors=True.");
                Assert(targetCollationInput!.Attribute("Text")?.Value.Contains("ValidatesOnNotifyDataErrors=True", StringComparison.Ordinal) == true,
                    "TargetCollationInput Text binding must enable ValidatesOnNotifyDataErrors=True.");

                // 4. Persistent collation inequality helper instruction & HelpText/ToolTip
                var collationInstructions = FindByName("TargetCollationInstructions");
                Assert(collationInstructions != null &&
                       collationInstructions.Attribute("Text")?.Value == "Must differ from Database Default Collation. E.g., SQL_Latin1_General_CP1_CI_AS",
                    "TargetCollationInstructions must display persistent inequality guidance and format example.");
                Assert(targetCollationInput.Attribute("AutomationProperties.HelpText")?.Value.Contains("Must differ from Database Default Collation", StringComparison.Ordinal) == true,
                    "TargetCollationInput AutomationProperties.HelpText must describe collation inequality requirement.");
                Assert(targetCollationInput.Attribute("ToolTip")?.Value.Contains("Must differ from Database Default Collation", StringComparison.Ordinal) == true,
                    "TargetCollationInput ToolTip must describe collation inequality requirement.");

                // 5. Polite inline error captions beneath each invalid field
                var expectedErrorBlocks = new (string ElementName, string ErrorProp, string HasErrorProp)[]
                {
                    ("ServerNameErrorText", "ServerNameError", "HasServerNameError"),
                    ("UsernameErrorText", "UsernameError", "HasUsernameError"),
                    ("SelectDatabaseErrorText", "SelectedDatabaseError", "HasSelectedDatabaseError"),
                    ("TargetCollationErrorText", "TargetCollationError", "HasTargetCollationError")
                };

                foreach (var (elementName, errorProp, hasErrorProp) in expectedErrorBlocks)
                {
                    var errorBlock = FindByName(elementName);
                    Assert(errorBlock != null && errorBlock.Name.LocalName == "TextBlock",
                        $"MainWindow.xaml must contain inline error TextBlock x:Name=\"{elementName}\".");
                    Assert(errorBlock!.Attribute("Text")?.Value == $"{{Binding {errorProp}}}",
                        $"{elementName} must bind Text to {errorProp}.");
                    Assert(errorBlock.Attribute("Visibility")?.Value == $"{{Binding {hasErrorProp}, Converter={{StaticResource BooleanToVisibilityConverter}}}}",
                        $"{elementName} must bind Visibility to {hasErrorProp} via BooleanToVisibilityConverter.");
                    Assert(errorBlock.Attribute("Foreground")?.Value == "{StaticResource StatusErrorBrush}",
                        $"{elementName} must set Foreground to {{StaticResource StatusErrorBrush}}.");
                    Assert(errorBlock.Attribute("AutomationProperties.LiveSetting")?.Value == "Polite",
                        $"{elementName} must set AutomationProperties.LiveSetting=\"Polite\" per WCAG 4.1.3 / ARIA19.");
                    Assert(errorBlock.Attribute("TextWrapping")?.Value == "Wrap",
                        $"{elementName} must enable TextWrapping=\"Wrap\".");
                }

                // 6. Code-behind forwards IsRequiredForForm to PART_EditableTextBox and raises LiveRegionChanged on ErrorsChanged
                string codeBehindPath = ResolveCollationModifierFilePath("MainWindow.xaml.cs");
                string codeBehind = File.ReadAllText(codeBehindPath);
                int loadedIdx = codeBehind.IndexOf("private void TargetCollationInput_Loaded", StringComparison.Ordinal);
                Assert(loadedIdx >= 0, "MainWindow.xaml.cs must define TargetCollationInput_Loaded.");
                string loadedSection = codeBehind.Substring(loadedIdx);
                Assert(loadedSection.Contains("AutomationProperties.SetIsRequiredForForm(textBox, AutomationProperties.GetIsRequiredForForm(TargetCollationInput));", StringComparison.Ordinal),
                    "TargetCollationInput_Loaded must forward AutomationProperties.IsRequiredForForm onto PART_EditableTextBox.");
                Assert(codeBehind.Contains("ErrorsChanged += ViewModel_ErrorsChanged;", StringComparison.Ordinal) &&
                       codeBehind.Contains("ErrorsChanged -= ViewModel_ErrorsChanged;", StringComparison.Ordinal) &&
                       codeBehind.Contains("AutomationEvents.LiveRegionChanged", StringComparison.Ordinal),
                    "MainWindow.xaml.cs must manage ErrorsChanged subscriptions and raise AutomationEvents.LiveRegionChanged for polite inline error regions.");

                // 7. Inspect compiled net8.0-windows PE metadata when built on disk
                string collationModifierDir = Path.GetDirectoryName(ResolveCollationModifierFilePath("CollationModifier.csproj"))!;
                string winDebugDll = Path.Combine(collationModifierDir, "bin", "Debug", "net8.0-windows", "CollationModifier.dll");
                string winReleaseDll = Path.Combine(collationModifierDir, "bin", "Release", "net8.0-windows", "CollationModifier.dll");
                string? winDllPath = File.Exists(winDebugDll) ? winDebugDll : (File.Exists(winReleaseDll) ? winReleaseDll : null);
                if (winDllPath != null)
                {
                    using var stream = File.OpenRead(winDllPath);
                    using var peReader = new System.Reflection.PortableExecutable.PEReader(stream);
                    var metadataReader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(peReader);
                    var memberRefs = metadataReader.MemberReferences
                        .Select(h => metadataReader.GetString(metadataReader.GetMemberReference(h).Name))
                        .ToHashSet(StringComparer.Ordinal);

                    Assert(memberRefs.Contains("SetIsRequiredForForm") && memberRefs.Contains("GetIsRequiredForForm"),
                        "net8.0-windows CollationModifier.dll must compile AutomationProperties.SetIsRequiredForForm and GetIsRequiredForForm calls.");
                }
            });

            RunSyncTest("XamlFiles_AllStaticResourceKeys_ResolveInAppOrWindowResources", () =>
            {
                string appXamlPath = ResolveCollationModifierFilePath("App.xaml");
                string mainWindowXamlPath = ResolveCollationModifierFilePath("MainWindow.xaml");
                string errorDetailsXamlPath = ResolveCollationModifierFilePath("ErrorDetailsWindow.xaml");

                var xNs = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
                var appDoc = System.Xml.Linq.XDocument.Parse(File.ReadAllText(appXamlPath));
                var staticResourceRegex = new System.Text.RegularExpressions.Regex(
                    @"\{\s*StaticResource\s+(?:ResourceKey\s*=\s*)?([^\s},]+)",
                    System.Text.RegularExpressions.RegexOptions.Compiled);

                var appKeys = new HashSet<string>(StringComparer.Ordinal);
                var seenAppKeysInOrder = new HashSet<string>(StringComparer.Ordinal);
                var appResourcesRoot = appDoc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Application.Resources");
                Assert(appResourcesRoot != null, "App.xaml must declare <Application.Resources>.");

                foreach (var topEntry in appResourcesRoot!.Elements())
                {
                    foreach (var attr in topEntry.DescendantsAndSelf().SelectMany(el => el.Attributes()))
                    {
                        foreach (System.Text.RegularExpressions.Match match in staticResourceRegex.Matches(attr.Value))
                        {
                            string refKey = match.Groups[1].Value;
                            Assert(seenAppKeysInOrder.Contains(refKey),
                                $"App.xaml StaticResource '{refKey}' must be declared ahead of its point of use in Application.Resources.");
                        }
                    }

                    string? key = topEntry.Attribute(xNs + "Key")?.Value;
                    if (!string.IsNullOrWhiteSpace(key))
                    {
                        appKeys.Add(key);
                        seenAppKeysInOrder.Add(key);
                    }
                }

                foreach (string requiredSharedStyle in new[] { "CardSubheader", "CardContainerGroupBox", "ReadOnlyChecklistListBox", "FormFieldLabel" })
                {
                    Assert(appKeys.Contains(requiredSharedStyle),
                        $"App.xaml must declare shared style x:Key=\"{requiredSharedStyle}\".");
                }

                foreach (var (fileName, xamlPath) in new[]
                {
                    ("MainWindow.xaml", mainWindowXamlPath),
                    ("ErrorDetailsWindow.xaml", errorDetailsXamlPath)
                })
                {
                    var doc = System.Xml.Linq.XDocument.Parse(File.ReadAllText(xamlPath));
                    var localKeys = doc.Root!
                        .Elements()
                        .Where(e => e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal))
                        .SelectMany(e => e.Descendants())
                        .Select(e => e.Attribute(xNs + "Key")?.Value)
                        .Where(k => !string.IsNullOrWhiteSpace(k))
                        .Select(k => k!)
                        .ToHashSet(StringComparer.Ordinal);

                    var availableKeys = new HashSet<string>(appKeys, StringComparer.Ordinal);
                    availableKeys.UnionWith(localKeys);

                    var referencedKeys = new List<string>();
                    foreach (var attr in doc.Descendants().SelectMany(e => e.Attributes()))
                    {
                        foreach (System.Text.RegularExpressions.Match match in staticResourceRegex.Matches(attr.Value))
                        {
                            string refKey = match.Groups[1].Value;
                            referencedKeys.Add(refKey);
                            Assert(availableKeys.Contains(refKey),
                                $"{fileName} references unresolved {{StaticResource {refKey}}} not declared in App.xaml or local Window.Resources.");
                        }
                    }

                    Assert(referencedKeys.Count > 0, $"Expected {fileName} to contain {{StaticResource}} references.");

                    if (fileName == "MainWindow.xaml")
                    {
                        var preflightCard = doc.Descendants()
                            .FirstOrDefault(e => e.Attribute(xNs + "Name")?.Value == "PreflightReadinessCard");
                        Assert(preflightCard != null, "MainWindow.xaml must declare PreflightReadinessCard.");

                        var preflightResourceRefs = preflightCard!
                            .DescendantsAndSelf()
                            .SelectMany(e => e.Attributes())
                            .SelectMany(a => staticResourceRegex.Matches(a.Value).Cast<System.Text.RegularExpressions.Match>())
                            .Select(m => m.Groups[1].Value)
                            .ToList();

                        Assert(preflightResourceRefs.Count >= 10,
                            $"PreflightReadinessCard should contain at least 10 StaticResource references, found {preflightResourceRefs.Count}.");
                        Assert(preflightResourceRefs.Contains("CardSubheader") &&
                               preflightResourceRefs.Contains("CardContainerGroupBox") &&
                               preflightResourceRefs.Contains("ReadOnlyChecklistListBox"),
                            "PreflightReadinessCard must resolve CardSubheader, CardContainerGroupBox, and ReadOnlyChecklistListBox.");
                    }
                }
            });

            Console.WriteLine("\nTest Run Finished: MainViewModel tests completed.");
            return failed;

            static int CountOccurrences(string text, string pattern)
            {
                if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(pattern))
                {
                    return 0;
                }

                int count = 0;
                int index = 0;
                while ((index = text.IndexOf(pattern, index, StringComparison.Ordinal)) >= 0)
                {
                    count++;
                    index += pattern.Length;
                }
                return count;
            }

            async Task RunAsyncTest(string name, Func<Task> testAction)
            {
                failed += await ExecuteAsyncTestAsync(name, testAction);
            }

            void RunSyncTest(string name, Action testAction)
            {
                failed += ExecuteSyncTest(name, testAction);
            }

            void Assert(bool condition, string message)
            {
                if (!condition)
                    throw new InvalidOperationException($"Assertion failed: {message}");
            }
        }
    }
}
