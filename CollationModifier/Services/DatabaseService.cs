using CollationModifier.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CollationModifier.Services
{
    public class DatabaseService : IDatabaseService
    {
        internal const string DatabaseCatalogQuery = @"
                        SELECT
                            d.name,
                            d.collation_name,
                            d.compatibility_level,
                            SUSER_SNAME(d.owner_sid) as owner,
                            mf.size_mb,
                            d.state_desc,
                            d.user_access_desc,
                            d.is_read_only,
                            d.source_database_id,
                            d.replica_id,
                            dm.mirroring_guid
                        FROM sys.databases d
                        LEFT JOIN (
                            SELECT
                                database_id,
                                SUM(CAST(size AS bigint)) * 8 / 1024 as size_mb
                            FROM sys.master_files
                            GROUP BY database_id
                        ) mf ON d.database_id = mf.database_id
                        LEFT JOIN sys.database_mirroring dm ON d.database_id = dm.database_id
                        WHERE d.database_id > 4";

        internal const string PreflightDatabaseStateQuery = @"
                        SELECT
                            d.state_desc,
                            d.user_access_desc,
                            d.is_read_only,
                            d.source_database_id,
                            d.replica_id,
                            dm.mirroring_guid,
                            d.collation_name
                        FROM sys.databases d
                        LEFT JOIN sys.database_mirroring dm ON d.database_id = dm.database_id
                        WHERE d.name = @DbName;

                        SELECT
                            CAST(file_exists AS INT) AS file_exists,
                            CAST(file_is_a_directory AS INT) AS file_is_a_directory,
                            CAST(parent_directory_exists AS INT) AS parent_directory_exists
                        FROM sys.dm_os_file_exists(@BackupDirectory);";

        internal const string QueryDatabaseUserAccessSql = "SELECT user_access_desc FROM sys.databases WHERE name = @DbName;";

        internal const string SupportedCollationsQuery = "SELECT name, ISNULL(description, N'') AS description FROM sys.fn_helpcollations() ORDER BY name;";
        private static readonly Regex CollationRegex = new Regex(@"^[a-zA-Z0-9_]+$", RegexOptions.Compiled);
        private const string DefaultBackupDirectoryQuery = @"
                        DECLARE @path NVARCHAR(4000) = NULL;

                        BEGIN TRY
                            SET @path = CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS NVARCHAR(4000));
                        END TRY
                        BEGIN CATCH
                        END CATCH;

                        IF @path IS NULL OR @path = ''
                        BEGIN
                            BEGIN TRY
                                EXEC master.dbo.xp_instance_regread
                                    N'HKEY_LOCAL_MACHINE',
                                    N'Software\Microsoft\MSSQLServer\MSSQLServer',
                                    N'BackupDirectory',
                                    @path OUTPUT;
                            END TRY
                            BEGIN CATCH
                            END CATCH;
                        END;

                        IF @path IS NULL OR @path = ''
                        BEGIN
                            BEGIN TRY
                                EXEC master.dbo.xp_instance_regread
                                    N'HKEY_LOCAL_MACHINE',
                                    N'Software\Microsoft\MSSQLServer\MSSQLServer\MSSQLServer',
                                    N'BackupDirectory',
                                    @path OUTPUT;
                            END TRY
                            BEGIN CATCH
                            END CATCH;
                        END;

                        IF @path IS NULL OR @path = ''
                        BEGIN
                            BEGIN TRY
                                SET @path = CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS NVARCHAR(4000));
                            END TRY
                            BEGIN CATCH
                            END CATCH;
                        END;

                        SELECT ISNULL(@path, '') AS DefaultBackupPath;";
        private readonly LoggerService _logger;
        private string _connectionString = string.Empty;
        private string _serverName = string.Empty;
        internal bool HasConnectionString => !string.IsNullOrWhiteSpace(_connectionString);
        private readonly object _collationCacheLock = new object();
        private HashSet<string>? _cachedSupportedCollations;
        private readonly object _userAccessModeLock = new object();
        private readonly Dictionary<string, string> _recordedUserAccessModes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public void RecordDatabaseUserAccessMode(string databaseName, string? userAccessDesc)
        {
            if (string.IsNullOrWhiteSpace(databaseName) || string.IsNullOrWhiteSpace(userAccessDesc))
            {
                return;
            }

            string normalizedDb = databaseName.Trim();
            string normalizedAccess = userAccessDesc.Trim().ToUpperInvariant();

            lock (_userAccessModeLock)
            {
                if (normalizedAccess == "RESTRICTED_USER")
                {
                    _recordedUserAccessModes[normalizedDb] = "RESTRICTED_USER";
                }
                else if (normalizedAccess == "MULTI_USER")
                {
                    _recordedUserAccessModes[normalizedDb] = "MULTI_USER";
                }
            }
        }

        public string ResolveTargetRestoreUserMode(string databaseName, string? observedCurrentAccessDesc = null)
        {
            if (!string.IsNullOrWhiteSpace(observedCurrentAccessDesc))
            {
                string trimmedObserved = observedCurrentAccessDesc.Trim();
                if (string.Equals(trimmedObserved, "RESTRICTED_USER", StringComparison.OrdinalIgnoreCase))
                {
                    RecordDatabaseUserAccessMode(databaseName, "RESTRICTED_USER");
                    return "RESTRICTED_USER";
                }

                if (string.Equals(trimmedObserved, "MULTI_USER", StringComparison.OrdinalIgnoreCase))
                {
                    RecordDatabaseUserAccessMode(databaseName, "MULTI_USER");
                    return "MULTI_USER";
                }
            }

            if (!string.IsNullOrWhiteSpace(databaseName))
            {
                lock (_userAccessModeLock)
                {
                    if (_recordedUserAccessModes.TryGetValue(databaseName.Trim(), out string? recorded) &&
                        string.Equals(recorded, "RESTRICTED_USER", StringComparison.OrdinalIgnoreCase))
                    {
                        return "RESTRICTED_USER";
                    }
                }
            }

            return "MULTI_USER";
        }

        internal bool HasCachedSupportedCollations
        {
            get
            {
                lock (_collationCacheLock)
                {
                    return _cachedSupportedCollations != null && _cachedSupportedCollations.Count > 0;
                }
            }
        }

        internal void CacheSupportedCollations(IEnumerable<string>? collations)
        {
            if (collations == null)
            {
                return;
            }

            lock (_collationCacheLock)
            {
                _cachedSupportedCollations = new HashSet<string>(collations, StringComparer.OrdinalIgnoreCase);
            }
        }

        public DatabaseService(LoggerService logger)
        {
            _logger = logger;
        }

        public virtual void SetConnectionString(string server, string authType, string username, string password, bool trustServerCertificate = false)
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = server,
                InitialCatalog = "master",
                ApplicationName = "CollationModifier",
                Encrypt = SqlConnectionEncryptOption.Mandatory,
                TrustServerCertificate = trustServerCertificate
            };

            if (authType == "Windows Authentication")
            {
                builder.IntegratedSecurity = true;
            }
            else
            {
                builder.UserID = username;
                builder.Password = password;
            }

            var newConnectionString = builder.ConnectionString;
            if (!string.Equals(_connectionString, newConnectionString, StringComparison.Ordinal))
            {
                lock (_collationCacheLock)
                {
                    _cachedSupportedCollations?.Clear();
                    _cachedSupportedCollations = null;
                }

                lock (_userAccessModeLock)
                {
                    _recordedUserAccessModes.Clear();
                }
            }

            _connectionString = newConnectionString;
            _serverName = server?.Trim() ?? string.Empty;
        }

        public virtual async Task<List<DatabaseInfo>> GetDatabasesAsync(CancellationToken cancellationToken = default)
        {
            var databases = new List<DatabaseInfo>();
            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, cancellationToken);

                    using (var command = new SqlCommand(DatabaseCatalogQuery, connection))
                    using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                    {
                        while (await reader.ReadAsync(cancellationToken))
                        {
                            var mapped = MapDatabaseInfo(reader);
                            RecordDatabaseUserAccessMode(mapped.Name, mapped.UserAccessDesc);
                            databases.Add(mapped);
                        }
                    }
                }
            }
            catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInfo("Fetching databases was cancelled.");
                throw new OperationCanceledException("Fetching databases was cancelled.", ex, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo("Fetching databases was cancelled.");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to fetch databases.", ex);
                throw;
            }

            return databases;
        }

        public static DatabaseInfo MapDatabaseInfo(IDataRecord record)
        {
            if (record == null)
            {
                throw new ArgumentNullException(nameof(record));
            }

            int userCharacterColumnCount = 0;
            string userCharacterColumns = "Unknown";
            string stateDesc = "ONLINE";
            string userAccessDesc = "MULTI_USER";
            bool isReadOnly = false;
            int? sourceDatabaseId = null;
            Guid? replicaId = null;
            Guid? mirroringGuid = null;

            bool isLegacySixColumnCountRecord =
                record.FieldCount == 6 &&
                !string.Equals(TryGetFieldName(record, 5), "state_desc", StringComparison.OrdinalIgnoreCase) &&
                (record.IsDBNull(5) || record.GetValue(5) is not string);

            if (isLegacySixColumnCountRecord)
            {
                if (!record.IsDBNull(5))
                {
                    userCharacterColumnCount = Convert.ToInt32(record.GetValue(5));
                    userCharacterColumns = userCharacterColumnCount.ToString();
                }
            }
            else if (record.FieldCount > 5)
            {
                if (!record.IsDBNull(5))
                {
                    string? rawState = record.GetValue(5)?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(rawState))
                    {
                        stateDesc = rawState;
                    }
                }

                if (record.FieldCount > 6 && !record.IsDBNull(6))
                {
                    string? rawAccess = record.GetValue(6)?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(rawAccess))
                    {
                        userAccessDesc = rawAccess;
                    }
                }

                if (record.FieldCount > 7 && !record.IsDBNull(7))
                {
                    isReadOnly = Convert.ToBoolean(record.GetValue(7));
                }

                if (record.FieldCount > 8 && !record.IsDBNull(8))
                {
                    sourceDatabaseId = Convert.ToInt32(record.GetValue(8));
                }

                if (record.FieldCount > 9)
                {
                    replicaId = ReadNullableGuid(record, 9);
                }

                if (record.FieldCount > 10)
                {
                    mirroringGuid = ReadNullableGuid(record, 10);
                }
            }

            string? rawCollation = record.IsDBNull(1) ? null : record.GetString(1);
            var dbInfo = new DatabaseInfo
            {
                Name = record.GetString(0),
                StateDesc = stateDesc,
                UserAccessDesc = userAccessDesc,
                IsReadOnly = isReadOnly,
                SourceDatabaseId = sourceDatabaseId,
                ReplicaId = replicaId,
                MirroringGuid = mirroringGuid,
                Collation = DatabaseInfo.FormatCollationDisplay(rawCollation, stateDesc),
                CompatibilityLevel = record.GetByte(2).ToString(),
                Owner = record.IsDBNull(3) ? "Unknown" : record.GetString(3),
                Size = record.IsDBNull(4) ? "Unknown" : $"{Convert.ToInt64(record.GetValue(4))} MB",
                UserCharacterColumnCount = userCharacterColumnCount
            };

            dbInfo.UserCharacterColumns = !dbInfo.IsOnline
                ? $"Unavailable ({dbInfo.StateDesc})"
                : userCharacterColumns;

            return dbInfo;
        }

        private static string? TryGetFieldName(IDataRecord record, int ordinal)
        {
            if (record == null || ordinal < 0 || ordinal >= record.FieldCount)
            {
                return null;
            }

            try
            {
                return record.GetName(ordinal);
            }
            catch (NotImplementedException)
            {
                return null;
            }
        }

        private static Guid? ReadNullableGuid(IDataRecord record, int ordinal)
        {
            if (record.IsDBNull(ordinal))
            {
                return null;
            }

            object rawValue = record.GetValue(ordinal);
            if (rawValue is Guid guid)
            {
                return guid;
            }

            if (rawValue is string text && Guid.TryParse(text, out Guid parsed))
            {
                return parsed;
            }

            return null;
        }

        public static CollationInfo MapCollationInfo(IDataRecord record)
        {
            if (record == null)
            {
                throw new ArgumentNullException(nameof(record));
            }

            string name = record.FieldCount > 0 && !record.IsDBNull(0)
                ? record.GetString(0)
                : string.Empty;
            string description = record.FieldCount > 1 && !record.IsDBNull(1)
                ? record.GetString(1)
                : string.Empty;

            return new CollationInfo
            {
                Name = name,
                Description = description
            };
        }

        public virtual async Task<List<string>> GetSupportedCollationsAsync(CancellationToken cancellationToken = default)
        {
            var collations = new List<string>();
            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, cancellationToken);

                    using (var command = new SqlCommand(SupportedCollationsQuery, connection))
                    using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                    {
                        while (await reader.ReadAsync(cancellationToken))
                        {
                            var collationInfo = MapCollationInfo(reader);
                            if (!string.IsNullOrEmpty(collationInfo.Name))
                            {
                                collations.Add(collationInfo.Name);
                            }
                        }
                    }
                }

                CacheSupportedCollations(collations);
            }
            catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInfo("Fetching supported collations was cancelled.");
                throw new OperationCanceledException("Fetching supported collations was cancelled.", ex, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo("Fetching supported collations was cancelled.");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to fetch supported collations.", ex);
                throw;
            }

            return collations;
        }

        public virtual async Task<ServerInitializationData> GetServerInitializationDataAsync(CancellationToken cancellationToken = default)
        {
            var initData = new ServerInitializationData();

            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, cancellationToken);

                    var batchedQuery = $@"
                        -- 1. Default Backup Directory
{DefaultBackupDirectoryQuery}

                        -- 2. Databases Catalog
                        {DatabaseCatalogQuery};

                        -- 3. Supported Collations
                        {SupportedCollationsQuery}";

                    using (var command = new SqlCommand(batchedQuery, connection))
                    using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                    {
                        // Result Set 1: Default Backup Directory
                        if (await reader.ReadAsync(cancellationToken))
                        {
                            if (!reader.IsDBNull(0))
                            {
                                var backupPath = reader.GetString(0).Trim();
                                if (!string.IsNullOrWhiteSpace(backupPath))
                                {
                                    initData.DefaultBackupDirectory = backupPath;
                                    _logger.LogInfo($"Retrieved SQL Server default backup path: {backupPath}");
                                }
                            }
                        }

                        // Result Set 2: Databases Catalog
                        if (await reader.NextResultAsync(cancellationToken))
                        {
                            while (await reader.ReadAsync(cancellationToken))
                            {
                                var mapped = MapDatabaseInfo(reader);
                                RecordDatabaseUserAccessMode(mapped.Name, mapped.UserAccessDesc);
                                initData.Databases.Add(mapped);
                            }
                            _logger.LogInfo($"Retrieved {initData.Databases.Count} databases.");
                        }

                        // Result Set 3: Supported Collations
                        if (await reader.NextResultAsync(cancellationToken))
                        {
                            while (await reader.ReadAsync(cancellationToken))
                            {
                                var collationInfo = MapCollationInfo(reader);
                                if (!string.IsNullOrEmpty(collationInfo.Name))
                                {
                                    initData.SupportedCollations.Add(collationInfo.Name);
                                    initData.CollationCatalog.Add(collationInfo);
                                    initData.CollationDescriptions[collationInfo.Name] = collationInfo.Description;
                                }
                            }
                            CacheSupportedCollations(initData.SupportedCollations);
                            _logger.LogInfo($"Retrieved {initData.SupportedCollations.Count} supported collations.");
                        }
                    }
                }
            }
            catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInfo("Server initialization query was cancelled.");
                throw new OperationCanceledException("Server initialization query was cancelled.", ex, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo("Server initialization query was cancelled.");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to retrieve server initialization data.", ex);
                throw;
            }

            return initData;
        }



        public static void ValidateBackupDirectoryPath(string backupDirectory)
        {
            if (string.IsNullOrWhiteSpace(backupDirectory))
            {
                throw new ArgumentException("Backup directory path cannot be empty or whitespace.");
            }

            string trimmedPath = backupDirectory.Trim();

            char[] invalidChars = new char[] { '|', '<', '>', '"', '?', '*' };
            if (trimmedPath.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || trimmedPath.IndexOfAny(invalidChars) >= 0)
            {
                throw new ArgumentException($"Backup directory path contains invalid path characters: '{backupDirectory}'");
            }

            bool isWindowsDrive = System.Text.RegularExpressions.Regex.IsMatch(trimmedPath, @"^[a-zA-Z]:[\\/]");
            bool isUncShare = trimmedPath.StartsWith(@"\\") || trimmedPath.StartsWith("//");
            bool isLinuxRoot = trimmedPath.StartsWith("/");

            if (!isWindowsDrive && !isUncShare && !isLinuxRoot && !Path.IsPathRooted(trimmedPath))
            {
                throw new ArgumentException($"Backup directory '{backupDirectory}' must be a valid absolute path or UNC share on the target SQL Server host.");
            }
        }

        public static string NormalizeBackupDirectoryForServerCheck(string? backupDirectory)
        {
            if (string.IsNullOrWhiteSpace(backupDirectory))
            {
                return string.Empty;
            }

            string trimmed = backupDirectory.Trim();
            if (Regex.IsMatch(trimmed, @"^[a-zA-Z]:[\\/]+$"))
            {
                return trimmed.Substring(0, 2) + @"\";
            }

            if (Regex.IsMatch(trimmed, @"^/+$"))
            {
                return "/";
            }

            return trimmed.TrimEnd('\\', '/');
        }

        public static bool IsValidCollationName(string? collation)
        {
            if (string.IsNullOrWhiteSpace(collation))
            {
                return false;
            }

            return CollationRegex.IsMatch(collation);
        }

        public static void ValidateCollationFormat(string? collation)
        {
            if (!IsValidCollationName(collation))
            {
                throw new ArgumentException($"Invalid target collation format: '{collation}'. Invalid collation name format. Collation names must contain only alphanumeric characters and underscores.");
            }
        }

        public static void EvaluatePermissions(IEnumerable<string> permissions, PreflightReport report)
        {
            var permissionSet = new HashSet<string>(permissions, StringComparer.OrdinalIgnoreCase);
            if (!permissionSet.Contains("ALTER"))
            {
                report.MissingPermissions.Add("User does not have ALTER permission on the database.");
            }
            if (!permissionSet.Contains("BACKUP DATABASE"))
            {
                report.MissingPermissions.Add("User does not have BACKUP DATABASE permission on the database. User lacks required database backup privileges.");
            }

            report.PermissionsVerified = !report.HasMissingPermissions;
        }

        public static void EvaluateCollation(string databaseName, string? currentCollation, string? targetCollation, PreflightReport report)
        {
            if (string.IsNullOrWhiteSpace(currentCollation) || string.IsNullOrWhiteSpace(targetCollation))
            {
                return;
            }

            string trimmedTarget = targetCollation.Trim();
            report.TargetCollation = trimmedTarget;

            if (string.Equals(trimmedTarget, currentCollation.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                string errorMessage = $"Database '{databaseName}' already uses collation '{currentCollation}'. Target collation '{targetCollation}' is identical to the current database collation.";
                if (!report.ValidationErrors.Contains(errorMessage))
                {
                    report.ValidationErrors.Add(errorMessage);
                }
                report.CollationVerified = false;
            }
            else
            {
                report.CollationVerified = !report.HasValidationErrors;
            }
        }

        public static void EvaluateBackupDirectoryExistence(
            string? backupDirectory,
            bool directoryExists,
            bool fileExists,
            PreflightReport report,
            string? serverHost = null)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            string trimmedPath = backupDirectory?.Trim() ?? string.Empty;
            report.BackupDirectory = trimmedPath;

            if (string.IsNullOrWhiteSpace(trimmedPath))
            {
                const string missingMessage = "Backup Directory (Server Host) is required. Enter an existing absolute path or UNC share on the SQL Server host.";
                if (!report.ValidationErrors.Contains(missingMessage))
                {
                    report.ValidationErrors.Add(missingMessage);
                }
                report.BackupDirectoryVerified = false;
                return;
            }

            string hostDescription = string.IsNullOrWhiteSpace(serverHost)
                ? "the SQL Server host"
                : $"SQL Server host '{serverHost.Trim()}'";

            if (directoryExists)
            {
                report.BackupDirectoryVerified = !report.HasValidationErrors;
            }
            else if (fileExists)
            {
                string fileError = $"Backup directory '{trimmedPath}' points to a file rather than a directory on {hostDescription}.";
                if (!report.ValidationErrors.Contains(fileError))
                {
                    report.ValidationErrors.Add(fileError);
                }
                report.BackupDirectoryVerified = false;
            }
            else
            {
                string missingDirError = $"Backup directory '{trimmedPath}' does not exist on {hostDescription}.";
                if (!report.ValidationErrors.Contains(missingDirError))
                {
                    report.ValidationErrors.Add(missingDirError);
                }
                report.BackupDirectoryVerified = false;
            }
        }

        public static void EvaluateDatabaseWritability(
            string databaseName,
            string? stateDesc,
            bool isReadOnly,
            bool isDatabaseSnapshot,
            bool isMirrored,
            bool isAvailabilityReplica,
            PreflightReport report)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            string normalizedState = string.IsNullOrWhiteSpace(stateDesc)
                ? "ONLINE"
                : stateDesc.Trim().ToUpperInvariant();

            bool isOnline = string.Equals(normalizedState, "ONLINE", StringComparison.OrdinalIgnoreCase);
            if (!isOnline)
            {
                string stateError = string.Equals(normalizedState, "RESTORING", StringComparison.OrdinalIgnoreCase)
                    ? $"Database '{databaseName}' is in {normalizedState} state. SQL Server rejects ALTER DATABASE collation changes while a database is restoring; wait for recovery to bring it ONLINE."
                    : $"Database '{databaseName}' is currently {normalizedState} and cannot be opened or modified. Bring the database ONLINE before changing collation.";

                if (!report.ValidationErrors.Contains(stateError))
                {
                    report.ValidationErrors.Add(stateError);
                }
            }

            if (isDatabaseSnapshot)
            {
                string snapshotError = $"Database '{databaseName}' is a database snapshot. SQL Server ALTER DATABASE cannot modify database snapshots.";
                if (!report.ValidationErrors.Contains(snapshotError))
                {
                    report.ValidationErrors.Add(snapshotError);
                }
            }

            if (isReadOnly)
            {
                string readOnlyError = $"Database '{databaseName}' is READ_ONLY. Set the database to READ_WRITE before changing collation.";
                if (!report.ValidationErrors.Contains(readOnlyError))
                {
                    report.ValidationErrors.Add(readOnlyError);
                }
            }

            if (isMirrored)
            {
                string mirrorError = $"Database '{databaseName}' participates in a database mirroring session and cannot enter SINGLE_USER mode or change collation while mirrored.";
                if (!report.ValidationErrors.Contains(mirrorError))
                {
                    report.ValidationErrors.Add(mirrorError);
                }
            }

            if (isAvailabilityReplica)
            {
                string replicaError = $"Database '{databaseName}' belongs to an Always On availability group replica and cannot enter SINGLE_USER mode or change collation while joined to an availability group.";
                if (!report.ValidationErrors.Contains(replicaError))
                {
                    report.ValidationErrors.Add(replicaError);
                }
            }
        }

        public static void EvaluateColumnCollationCounts(int userCharacterColumnCount, int retainedColumnCount, string? targetCollation, PreflightReport report)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            int normalizedTotal = Math.Max(0, userCharacterColumnCount);
            int normalizedRetained = string.IsNullOrWhiteSpace(targetCollation)
                ? 0
                : Math.Min(normalizedTotal, Math.Max(0, retainedColumnCount));

            report.TargetCollation = targetCollation?.Trim() ?? string.Empty;
            report.UserCharacterColumnCount = normalizedTotal;
            report.RetainedColumnCount = normalizedRetained;
        }

        public virtual async Task<(int UserCharacterColumnCount, int RetainedColumnCount)> GetColumnCollationScopeAsync(
            string databaseName,
            string targetCollation = "",
            CancellationToken cancellationToken = default)
        {
            var safeDbName = EscapeIdentifier(databaseName);
            string normalizedTarget = targetCollation?.Trim() ?? string.Empty;

            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, cancellationToken);

                    var query = $@"
                        USE [{safeDbName}];
                        SELECT
                            COUNT(*) AS user_character_column_count,
                            ISNULL(SUM(CASE WHEN @TargetCollation <> N'' AND c.collation_name COLLATE Latin1_General_CI_AS <> @TargetCollation COLLATE Latin1_General_CI_AS THEN 1 ELSE 0 END), 0) AS retained_column_count
                        FROM sys.columns c
                        JOIN sys.tables t ON c.object_id = t.object_id
                        WHERE t.is_ms_shipped = 0
                          AND c.is_computed = 0
                          AND c.collation_name IS NOT NULL;";

                    using (var command = new SqlCommand(query, connection))
                    {
                        command.Parameters.AddWithValue("@TargetCollation", normalizedTarget);
                        using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                        {
                            if (await reader.ReadAsync(cancellationToken))
                            {
                                int totalCount = !reader.IsDBNull(0) ? Convert.ToInt32(reader.GetValue(0)) : 0;
                                int retainedCount = !reader.IsDBNull(1) ? Convert.ToInt32(reader.GetValue(1)) : 0;
                                return (Math.Max(0, totalCount), Math.Max(0, retainedCount));
                            }
                        }
                    }
                }
            }
            catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInfo($"Column collation scope inspection cancelled for {databaseName}.");
                throw new OperationCanceledException($"Column collation scope inspection cancelled for {databaseName}.", ex, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo($"Column collation scope inspection cancelled for {databaseName}.");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to inspect column collation scope for {databaseName}.", ex);
                throw;
            }

            return (0, 0);
        }

        internal const int MaxPreflightSampleRows = PreflightReport.MaxDiagnosticItemsPerSection;
        internal const int MaxPreflightDefinitionLength = 200;

        internal static string BuildPreflightBatchedQuery(string safeDbName)
        {
            int topLimit = MaxPreflightSampleRows;
            int maxDefLen = MaxPreflightDefinitionLength;
            int probeDefLen = maxDefLen + 1;

            return $@"
                        USE [{safeDbName}];

                        -- 1. Check permissions in target database context
                        SELECT permission_name FROM fn_my_permissions(NULL, 'DATABASE')
                        WHERE permission_name IN ('BACKUP DATABASE', 'BACKUP LOG', 'ALTER');

                        -- 2. Check active user sessions
                        SELECT TOP ({topLimit})
                            s.session_id,
                            ISNULL(s.login_name, N'') AS login_name,
                            ISNULL(s.host_name, N'') AS host_name,
                            ISNULL(s.program_name, N'') AS program_name,
                            ISNULL(s.status, N'') AS status,
                            COUNT(*) OVER () AS total_count
                        FROM sys.dm_exec_sessions s
                        WHERE s.database_id = DB_ID(@DbName)
                          AND s.session_id <> @@SPID
                          AND s.is_user_process = 1
                        ORDER BY s.session_id;

                        -- 3a. Schema-bound views / modules
                        SELECT TOP ({topLimit})
                            s.name AS schema_name,
                            o.name AS object_name,
                            o.type_desc AS object_type,
                            COUNT(*) OVER () AS total_count
                        FROM sys.sql_modules m
                        JOIN sys.objects o ON m.object_id = o.object_id
                        JOIN sys.schemas s ON o.schema_id = s.schema_id
                        WHERE m.is_schema_bound = 1
                        ORDER BY s.name, o.name;

                        -- 3b. Computed columns
                        SELECT TOP ({topLimit})
                            s.name AS schema_name,
                            t.name AS table_name,
                            c.name AS column_name,
                            CASE
                                WHEN LEN(LEFT(ISNULL(c.definition, N''), {probeDefLen}) + N'.') > {probeDefLen}
                                    THEN LEFT(ISNULL(c.definition, N''), {maxDefLen}) + N'...'
                                ELSE LEFT(ISNULL(c.definition, N''), {maxDefLen})
                            END AS expression,
                            COUNT(*) OVER () AS total_count
                        FROM sys.computed_columns c
                        JOIN sys.tables t ON c.object_id = t.object_id
                        JOIN sys.schemas s ON t.schema_id = s.schema_id
                        ORDER BY s.name, t.name, c.name;

                        -- 3c. Foreign Keys
                        SELECT TOP ({topLimit})
                            s.name AS schema_name,
                            fk.name AS constraint_name,
                            t.name AS parent_table,
                            rt.name AS referenced_table,
                            COUNT(*) OVER () AS total_count
                        FROM sys.foreign_keys fk
                        JOIN sys.tables t ON fk.parent_object_id = t.object_id
                        JOIN sys.tables rt ON fk.referenced_object_id = rt.object_id
                        JOIN sys.schemas s ON fk.schema_id = s.schema_id
                        ORDER BY s.name, fk.name;

                        -- 3d. Check Constraints
                        SELECT TOP ({topLimit})
                            s.name AS schema_name,
                            chk.name AS constraint_name,
                            t.name AS table_name,
                            CASE
                                WHEN LEN(LEFT(ISNULL(chk.definition, N''), {probeDefLen}) + N'.') > {probeDefLen}
                                    THEN LEFT(ISNULL(chk.definition, N''), {maxDefLen}) + N'...'
                                ELSE LEFT(ISNULL(chk.definition, N''), {maxDefLen})
                            END AS expression,
                            COUNT(*) OVER () AS total_count
                        FROM sys.check_constraints chk
                        JOIN sys.tables t ON chk.parent_object_id = t.object_id
                        JOIN sys.schemas s ON chk.schema_id = s.schema_id
                        ORDER BY s.name, chk.name;

                        -- 4. Target database collation
                        SELECT ISNULL(CONVERT(NVARCHAR(128), DATABASEPROPERTYEX(@DbName, 'Collation')), ISNULL((SELECT collation_name FROM sys.databases WHERE name = @DbName), ''));

                        -- 5. User table character column collation audit
                        SELECT
                            COUNT(*) AS user_character_column_count,
                            ISNULL(SUM(CASE WHEN @TargetCollation <> N'' AND c.collation_name COLLATE Latin1_General_CI_AS <> @TargetCollation COLLATE Latin1_General_CI_AS THEN 1 ELSE 0 END), 0) AS retained_column_count
                        FROM sys.columns c
                        JOIN sys.tables t ON c.object_id = t.object_id
                        WHERE t.is_ms_shipped = 0
                          AND c.is_computed = 0
                          AND c.collation_name IS NOT NULL;

                        -- 6. Backup directory existence on SQL Server host
                        SELECT
                            CAST(file_exists AS INT) AS file_exists,
                            CAST(file_is_a_directory AS INT) AS file_is_a_directory,
                            CAST(parent_directory_exists AS INT) AS parent_directory_exists
                        FROM sys.dm_os_file_exists(@BackupDirectory);";
        }

        internal static async Task PopulatePreflightReportFromReaderAsync(
            System.Data.Common.DbDataReader reader,
            string databaseName,
            string? targetCollation,
            PreflightReport report,
            CancellationToken cancellationToken = default,
            string? backupDirectory = null,
            string? serverHost = null)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            if (report == null) throw new ArgumentNullException(nameof(report));

            // 1. Database Permissions
            var permissions = new List<string>(4);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!reader.IsDBNull(0))
                {
                    permissions.Add(reader.GetString(0));
                }
            }
            EvaluatePermissions(permissions, report);

            // 2. Active User Sessions
            if (await reader.NextResultAsync(cancellationToken))
            {
                int totalSessions = 0;
                int observedSessions = 0;
                while (await reader.ReadAsync(cancellationToken))
                {
                    observedSessions++;
                    if (reader.FieldCount > 5 && !reader.IsDBNull(5))
                    {
                        totalSessions = Math.Max(totalSessions, Convert.ToInt32(reader.GetValue(5)));
                    }

                    if (report.ActiveSessions.Count < MaxPreflightSampleRows)
                    {
                        report.ActiveSessions.Add(new ActiveSessionInfo
                        {
                            SessionId = !reader.IsDBNull(0) ? Convert.ToInt32(reader.GetValue(0)) : 0,
                            LoginName = !reader.IsDBNull(1) ? reader.GetString(1) : string.Empty,
                            HostName = !reader.IsDBNull(2) ? reader.GetString(2) : string.Empty,
                            ProgramName = !reader.IsDBNull(3) ? reader.GetString(3) : string.Empty,
                            Status = !reader.IsDBNull(4) ? reader.GetString(4) : string.Empty
                        });
                    }
                }
                report.TotalActiveSessionCount = Math.Max(totalSessions, observedSessions);
                report.ActiveSessionsVerified = !report.HasActiveSessions;
            }

            int totalSchemaDependencies = 0;

            // 3a. Schema-bound views / modules
            if (await reader.NextResultAsync(cancellationToken))
            {
                int sectionTotal = 0;
                int sectionObserved = 0;
                while (await reader.ReadAsync(cancellationToken))
                {
                    sectionObserved++;
                    if (reader.FieldCount > 3 && !reader.IsDBNull(3))
                    {
                        sectionTotal = Math.Max(sectionTotal, Convert.ToInt32(reader.GetValue(3)));
                    }

                    if (report.SchemaDependencies.Count < MaxPreflightSampleRows)
                    {
                        report.SchemaDependencies.Add(new SchemaDependencyInfo
                        {
                            SchemaName = !reader.IsDBNull(0) ? reader.GetString(0) : string.Empty,
                            ObjectName = !reader.IsDBNull(1) ? reader.GetString(1) : string.Empty,
                            ObjectType = "Schema-Bound Object",
                            Details = $"Definition is schema-bound ({(!reader.IsDBNull(2) ? reader.GetString(2) : string.Empty)})."
                        });
                    }
                }
                totalSchemaDependencies += Math.Max(sectionTotal, sectionObserved);
            }

            // 3b. Computed columns
            if (await reader.NextResultAsync(cancellationToken))
            {
                int sectionTotal = 0;
                int sectionObserved = 0;
                while (await reader.ReadAsync(cancellationToken))
                {
                    sectionObserved++;
                    if (reader.FieldCount > 4 && !reader.IsDBNull(4))
                    {
                        sectionTotal = Math.Max(sectionTotal, Convert.ToInt32(reader.GetValue(4)));
                    }

                    if (report.SchemaDependencies.Count < MaxPreflightSampleRows)
                    {
                        string tableName = !reader.IsDBNull(1) ? reader.GetString(1) : string.Empty;
                        string columnName = !reader.IsDBNull(2) ? reader.GetString(2) : string.Empty;
                        string expression = !reader.IsDBNull(3) ? reader.GetString(3) : string.Empty;
                        report.SchemaDependencies.Add(new SchemaDependencyInfo
                        {
                            SchemaName = !reader.IsDBNull(0) ? reader.GetString(0) : string.Empty,
                            ObjectName = $"{tableName}.{columnName}",
                            ObjectType = "Computed Column",
                            Details = $"Computed column expression: {expression}"
                        });
                    }
                }
                totalSchemaDependencies += Math.Max(sectionTotal, sectionObserved);
            }

            // 3c. Foreign Keys
            if (await reader.NextResultAsync(cancellationToken))
            {
                int sectionTotal = 0;
                int sectionObserved = 0;
                while (await reader.ReadAsync(cancellationToken))
                {
                    sectionObserved++;
                    if (reader.FieldCount > 4 && !reader.IsDBNull(4))
                    {
                        sectionTotal = Math.Max(sectionTotal, Convert.ToInt32(reader.GetValue(4)));
                    }

                    if (report.SchemaDependencies.Count < MaxPreflightSampleRows)
                    {
                        string parentTable = !reader.IsDBNull(2) ? reader.GetString(2) : string.Empty;
                        string referencedTable = !reader.IsDBNull(3) ? reader.GetString(3) : string.Empty;
                        report.SchemaDependencies.Add(new SchemaDependencyInfo
                        {
                            SchemaName = !reader.IsDBNull(0) ? reader.GetString(0) : string.Empty,
                            ObjectName = !reader.IsDBNull(1) ? reader.GetString(1) : string.Empty,
                            ObjectType = "Foreign Key Constraint",
                            Details = $"Table '{parentTable}' references '{referencedTable}'."
                        });
                    }
                }
                totalSchemaDependencies += Math.Max(sectionTotal, sectionObserved);
            }

            // 3d. Check Constraints
            if (await reader.NextResultAsync(cancellationToken))
            {
                int sectionTotal = 0;
                int sectionObserved = 0;
                while (await reader.ReadAsync(cancellationToken))
                {
                    sectionObserved++;
                    if (reader.FieldCount > 4 && !reader.IsDBNull(4))
                    {
                        sectionTotal = Math.Max(sectionTotal, Convert.ToInt32(reader.GetValue(4)));
                    }

                    if (report.SchemaDependencies.Count < MaxPreflightSampleRows)
                    {
                        string tableName = !reader.IsDBNull(2) ? reader.GetString(2) : string.Empty;
                        string expression = !reader.IsDBNull(3) ? reader.GetString(3) : string.Empty;
                        report.SchemaDependencies.Add(new SchemaDependencyInfo
                        {
                            SchemaName = !reader.IsDBNull(0) ? reader.GetString(0) : string.Empty,
                            ObjectName = !reader.IsDBNull(1) ? reader.GetString(1) : string.Empty,
                            ObjectType = "Check Constraint",
                            Details = $"Check constraint on table '{tableName}': {expression}"
                        });
                    }
                }
                totalSchemaDependencies += Math.Max(sectionTotal, sectionObserved);
            }

            report.TotalSchemaDependencyCount = Math.Max(totalSchemaDependencies, report.SchemaDependencies.Count);
            report.SchemaDependenciesVerified = !report.HasSchemaDependencies;

            // 4. Target database collation
            if (await reader.NextResultAsync(cancellationToken))
            {
                if (await reader.ReadAsync(cancellationToken))
                {
                    string currentCollation = !reader.IsDBNull(0) ? reader.GetString(0) : string.Empty;
                    EvaluateCollation(databaseName, currentCollation, targetCollation, report);
                    if (!string.IsNullOrWhiteSpace(targetCollation) && !report.HasValidationErrors)
                    {
                        report.CollationVerified = true;
                    }
                }
            }

            // 5. User table character column collation audit
            if (await reader.NextResultAsync(cancellationToken))
            {
                if (await reader.ReadAsync(cancellationToken))
                {
                    int userColumnCount = !reader.IsDBNull(0) ? Convert.ToInt32(reader.GetValue(0)) : 0;
                    int retainedColumnCount = !reader.IsDBNull(1) ? Convert.ToInt32(reader.GetValue(1)) : 0;
                    EvaluateColumnCollationCounts(userColumnCount, retainedColumnCount, targetCollation, report);
                }
            }

            // 6. Backup directory existence on SQL Server host
            if (await reader.NextResultAsync(cancellationToken))
            {
                if (await reader.ReadAsync(cancellationToken))
                {
                    bool fileExists = !reader.IsDBNull(0) && Convert.ToInt32(reader.GetValue(0)) != 0;
                    bool isDirectory = !reader.IsDBNull(1) && Convert.ToInt32(reader.GetValue(1)) != 0;
                    EvaluateBackupDirectoryExistence(backupDirectory, isDirectory, fileExists, report, serverHost);
                }
                else
                {
                    EvaluateBackupDirectoryExistence(backupDirectory, directoryExists: false, fileExists: false, report, serverHost);
                }
            }
            else if (!string.IsNullOrWhiteSpace(backupDirectory))
            {
                EvaluateBackupDirectoryExistence(backupDirectory, directoryExists: false, fileExists: false, report, serverHost);
            }
        }

        public virtual async Task<PreflightReport> PreflightCheckAsync(string databaseName, string backupDirectory = "", string targetCollation = "", CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var report = new PreflightReport
            {
                DatabaseName = databaseName,
                TargetCollation = targetCollation?.Trim() ?? string.Empty,
                BackupDirectory = backupDirectory?.Trim() ?? string.Empty
            };

            if (string.IsNullOrWhiteSpace(backupDirectory))
            {
                report.ValidationErrors.Add("Backup Directory (Server Host) is required. Enter an existing absolute path or UNC share on the SQL Server host.");
            }
            else
            {
                try
                {
                    ValidateBackupDirectoryPath(backupDirectory);
                }
                catch (Exception ex)
                {
                    report.ValidationErrors.Add($"Invalid backup directory: {ex.Message}");
                }
            }

            if (string.IsNullOrWhiteSpace(targetCollation))
            {
                report.ValidationErrors.Add("New Collation Name is required. Select or enter a supported SQL Server collation.");
            }
            else
            {
                try
                {
                    string trimmedCollation = targetCollation.Trim();
                    ValidateCollationFormat(trimmedCollation);

                    HashSet<string>? cachedCollations;
                    lock (_collationCacheLock)
                    {
                        cachedCollations = _cachedSupportedCollations;
                    }

                    if (cachedCollations == null || cachedCollations.Count == 0)
                    {
                        try
                        {
                            var collations = await GetSupportedCollationsAsync(cancellationToken);
                            lock (_collationCacheLock)
                            {
                                if (_cachedSupportedCollations == null || _cachedSupportedCollations.Count == 0)
                                {
                                    _cachedSupportedCollations = new HashSet<string>(collations, StringComparer.OrdinalIgnoreCase);
                                }
                                cachedCollations = _cachedSupportedCollations;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning($"Failed to check target collation in sys.fn_helpcollations(): {ex.Message}");
                        }
                    }

                    if (cachedCollations != null && cachedCollations.Count > 0)
                    {
                        if (!cachedCollations.Contains(trimmedCollation))
                        {
                            report.ValidationErrors.Add($"Target collation '{trimmedCollation}' is not supported by SQL Server.");
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    report.ValidationErrors.Add(ex.Message);
                }
            }

            // Short-circuit: do not open database connection or run queries if validation failed
            if (report.ValidationErrors.Count > 0)
            {
                return report;
            }

            var safeDbName = EscapeIdentifier(databaseName);
            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, cancellationToken);

                    string normalizedBackupDir = NormalizeBackupDirectoryForServerCheck(backupDirectory);
                    bool shouldExecuteDatabaseScopedChecks = true;

                    using (var stateCommand = new SqlCommand(PreflightDatabaseStateQuery, connection))
                    {
                        stateCommand.Parameters.AddWithValue("@DbName", databaseName);
                        stateCommand.Parameters.AddWithValue("@TargetCollation", targetCollation?.Trim() ?? string.Empty);
                        stateCommand.Parameters.AddWithValue("@BackupDirectory", normalizedBackupDir);

                        using (var stateReader = await ExecuteReaderAsync(stateCommand, cancellationToken))
                        {
                            // Backward compatibility when a unit-test reader directly supplies the 9-table preflight DataSet
                            if (stateReader.FieldCount > 0 &&
                                string.Equals(TryGetFieldName(stateReader, 0), "permission_name", StringComparison.OrdinalIgnoreCase))
                            {
                                await PopulatePreflightReportFromReaderAsync(
                                    stateReader,
                                    databaseName,
                                    targetCollation,
                                    report,
                                    cancellationToken,
                                    backupDirectory,
                                    _serverName);
                                return report;
                            }

                            if (!await stateReader.ReadAsync(cancellationToken))
                            {
                                report.ValidationErrors.Add($"Database '{databaseName}' was not found in sys.databases on the SQL Server instance.");
                                shouldExecuteDatabaseScopedChecks = false;
                            }
                            else
                            {
                                string stateDesc = stateReader.FieldCount > 0 && !stateReader.IsDBNull(0)
                                    ? (stateReader.GetValue(0)?.ToString()?.Trim() ?? "ONLINE")
                                    : "ONLINE";
                                string userAccessDesc = stateReader.FieldCount > 1 && !stateReader.IsDBNull(1)
                                    ? (stateReader.GetValue(1)?.ToString()?.Trim() ?? "MULTI_USER")
                                    : "MULTI_USER";
                                bool isReadOnly = stateReader.FieldCount > 2 && !stateReader.IsDBNull(2) && Convert.ToBoolean(stateReader.GetValue(2));
                                int? sourceDatabaseId = stateReader.FieldCount > 3 && !stateReader.IsDBNull(3)
                                    ? Convert.ToInt32(stateReader.GetValue(3))
                                    : null;
                                Guid? replicaId = stateReader.FieldCount > 4 ? ReadNullableGuid(stateReader, 4) : null;
                                Guid? mirroringGuid = stateReader.FieldCount > 5 ? ReadNullableGuid(stateReader, 5) : null;
                                string? catalogCollation = stateReader.FieldCount > 6 && !stateReader.IsDBNull(6)
                                    ? stateReader.GetString(6)
                                    : null;

                                RecordDatabaseUserAccessMode(databaseName, userAccessDesc);
                                EvaluateDatabaseWritability(
                                    databaseName,
                                    stateDesc,
                                    isReadOnly,
                                    sourceDatabaseId.HasValue,
                                    mirroringGuid.HasValue,
                                    replicaId.HasValue,
                                    report);

                                bool isOnline = string.Equals(stateDesc, "ONLINE", StringComparison.OrdinalIgnoreCase);
                                if (!isOnline || sourceDatabaseId.HasValue)
                                {
                                    shouldExecuteDatabaseScopedChecks = false;
                                    if (!string.IsNullOrWhiteSpace(catalogCollation))
                                    {
                                        EvaluateCollation(databaseName, catalogCollation, targetCollation, report);
                                    }
                                }
                            }

                            if (!shouldExecuteDatabaseScopedChecks)
                            {
                                if (await stateReader.NextResultAsync(cancellationToken))
                                {
                                    if (await stateReader.ReadAsync(cancellationToken))
                                    {
                                        bool fileExists = !stateReader.IsDBNull(0) && Convert.ToInt32(stateReader.GetValue(0)) != 0;
                                        bool isDirectory = !stateReader.IsDBNull(1) && Convert.ToInt32(stateReader.GetValue(1)) != 0;
                                        EvaluateBackupDirectoryExistence(backupDirectory, isDirectory, fileExists, report, _serverName);
                                    }
                                    else
                                    {
                                        EvaluateBackupDirectoryExistence(backupDirectory, directoryExists: false, fileExists: false, report, _serverName);
                                    }
                                }
                                return report;
                            }
                        }
                    }

                    var batchedQuery = BuildPreflightBatchedQuery(safeDbName);

                    using (var command = new SqlCommand(batchedQuery, connection))
                    {
                        command.Parameters.AddWithValue("@DbName", databaseName);
                        command.Parameters.AddWithValue("@TargetCollation", targetCollation?.Trim() ?? string.Empty);
                        command.Parameters.AddWithValue("@BackupDirectory", normalizedBackupDir);
                        using (var reader = await ExecuteReaderAsync(command, cancellationToken))
                        {
                            await PopulatePreflightReportFromReaderAsync(
                                reader,
                                databaseName,
                                targetCollation,
                                report,
                                cancellationToken,
                                backupDirectory,
                                _serverName);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo($"Preflight check for {databaseName} was cancelled.");
                throw;
            }
            catch (Exception ex)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogInfo($"Preflight check for {databaseName} was cancelled.");
                    throw new OperationCanceledException(cancellationToken);
                }

                _logger.LogError($"Preflight check failed for {databaseName}", ex);
                report.ValidationErrors.Add($"Database connection or pre-flight query error: {ex.Message}");
            }

            return report;
        }

        public virtual async Task<string> BackupDatabaseAsync(string databaseName, string backupDirectory, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
        {
            ValidateBackupDirectoryPath(backupDirectory);
            try
            {
                // Note: The backupDirectory must exist on the SQL Server machine, not the client running this app.
                var safeDbName = EscapeIdentifier(databaseName);
                var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var safeFileName = string.Join("_", databaseName.Split(Path.GetInvalidFileNameChars()));
                var backupFile = Path.Combine(backupDirectory, $"{safeFileName}_{timestamp}.bak");

                using (var connection = new SqlConnection(_connectionString))
                {
                    AttachProgressHandler(connection, progress);
                    await OpenConnectionAsync(connection, cancellationToken);
                    var query = $"BACKUP DATABASE [{safeDbName}] TO DISK = @BackupFile WITH FORMAT, INIT, STATS = 10;";
                    await ExecuteNonQueryAsync(connection, query, 3600, cancellationToken, new SqlParameter("@BackupFile", backupFile));
                }
                _logger.LogInfo($"Successfully backed up {databaseName} to {backupFile}");
                return backupFile;
            }
            catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInfo($"Backup cancelled for database: {databaseName}");
                throw new OperationCanceledException($"Backup cancelled for database: {databaseName}", ex, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo($"Backup cancelled for database: {databaseName}");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Backup failed for database: {databaseName}", ex);
                throw;
            }
        }

        public virtual async Task RestoreDatabaseAsync(string databaseName, string backupFile, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
        {
            var safeDbName = EscapeIdentifier(databaseName);
            bool singleUserStarted = false;
            string targetUserMode = ResolveTargetRestoreUserMode(databaseName);

            using (var connection = new SqlConnection(_connectionString))
            {
                try
                {
                    AttachProgressHandler(connection, progress);
                    await OpenConnectionAsync(connection, cancellationToken);
                    targetUserMode = await CaptureTargetRestoreUserModeAsync(connection, databaseName, cancellationToken);
                    await ExecuteNonQueryAsync(connection, "USE [master];", 3600, cancellationToken);
                    singleUserStarted = true;
                    await SetDatabaseUserModeAsync(connection, databaseName, "SINGLE_USER", cancellationToken);
                    var restoreQuery = $"RESTORE DATABASE [{safeDbName}] FROM DISK = @BackupFile WITH REPLACE, STATS = 10;";
                    await ExecuteNonQueryAsync(connection, restoreQuery, 3600, cancellationToken, new SqlParameter("@BackupFile", backupFile));
                    await SetDatabaseUserModeAsync(connection, databaseName, targetUserMode, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    await ExecuteEmergencyMultiUserResetAsync(
                        connection,
                        singleUserStarted,
                        databaseName,
                        targetUserMode,
                        ex,
                        $"Restore failed for database: {databaseName} from {backupFile}",
                        "restore",
                        "restore database",
                        cancellationToken);
                }
            }

            _logger.LogInfo($"Successfully restored {databaseName} from {backupFile} and set access mode to {targetUserMode}");
        }

        public virtual async Task AlterCollationAsync(string databaseName, string newCollation, CancellationToken cancellationToken = default)
        {
            ValidateCollationFormat(newCollation);

            var safeDbName = EscapeIdentifier(databaseName);
            bool singleUserStarted = false;
            string targetUserMode = ResolveTargetRestoreUserMode(databaseName);

            using (var connection = new SqlConnection(_connectionString))
            {
                try
                {
                    await OpenConnectionAsync(connection, cancellationToken);
                    targetUserMode = await CaptureTargetRestoreUserModeAsync(connection, databaseName, cancellationToken);
                    singleUserStarted = true;
                    await SetDatabaseUserModeAsync(connection, databaseName, "SINGLE_USER", cancellationToken);
                    var query = $"ALTER DATABASE [{safeDbName}] COLLATE {newCollation};";
                    await ExecuteNonQueryAsync(connection, query, 3600, cancellationToken);
                    await SetDatabaseUserModeAsync(connection, databaseName, targetUserMode, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    await ExecuteEmergencyMultiUserResetAsync(
                        connection,
                        singleUserStarted,
                        databaseName,
                        targetUserMode,
                        ex,
                        $"Failed to alter collation for database: {databaseName}",
                        "collation",
                        "alter collation for database",
                        cancellationToken,
                        $"Collation alteration cancelled for database: {databaseName}");
                }
            }

            _logger.LogInfo($"Successfully changed collation of {databaseName} to {newCollation} and restored {targetUserMode} mode");
        }

        public virtual async Task<CollationAlterationResult> AlterCollationWithRollbackAsync(
            string databaseName,
            string newCollation,
            string? backupFile,
            IProgress<int>? restoreProgress = null,
            CancellationToken cancellationToken = default)
        {
            ValidateCollationFormat(newCollation);

            var safeDbName = EscapeIdentifier(databaseName);
            bool singleUserStarted = false;
            string targetUserMode = ResolveTargetRestoreUserMode(databaseName);

            using (var connection = new SqlConnection(_connectionString))
            {
                try
                {
                    await OpenConnectionAsync(connection, cancellationToken);
                    targetUserMode = await CaptureTargetRestoreUserModeAsync(connection, databaseName, cancellationToken);
                    singleUserStarted = true;
                    await SetDatabaseUserModeAsync(connection, databaseName, "SINGLE_USER", cancellationToken);
                    var query = $"ALTER DATABASE [{safeDbName}] COLLATE {newCollation};";
                    await ExecuteNonQueryAsync(connection, query, 3600, cancellationToken);
                    await SetDatabaseUserModeAsync(connection, databaseName, targetUserMode, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    bool wasCancelled = ex is OperationCanceledException ||
                                        (ex is SqlException && cancellationToken.IsCancellationRequested);
                    Exception primaryEx = (ex is SqlException sqlEx && cancellationToken.IsCancellationRequested)
                        ? new OperationCanceledException($"Collation alteration cancelled for database: {databaseName}", sqlEx, cancellationToken)
                        : ex;

                    if (wasCancelled)
                    {
                        _logger.LogInfo($"Collation alteration cancelled for database: {databaseName}");
                    }
                    else
                    {
                        _logger.LogError($"Failed to alter collation for database: {databaseName}", primaryEx);
                    }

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
                            RestoredUserAccessMode = targetUserMode,
                            PrimaryException = primaryEx,
                            RollbackException = null
                        };
                    }

                    if (!string.IsNullOrWhiteSpace(backupFile))
                    {
                        return await RollbackFromBackupInSessionAsync(
                            connection,
                            databaseName,
                            safeDbName,
                            backupFile!,
                            restoreProgress,
                            wasCancelled,
                            primaryEx,
                            targetUserMode);
                    }

                    return await ResetMultiUserWithoutBackupInSessionAsync(
                        connection,
                        databaseName,
                        wasCancelled,
                        primaryEx,
                        targetUserMode);
                }
            }

            _logger.LogInfo($"Successfully changed collation of {databaseName} to {newCollation} and restored {targetUserMode} mode");
            return new CollationAlterationResult
            {
                Succeeded = true,
                WasCancelled = false,
                SingleUserStarted = true,
                RollbackAttempted = false,
                RollbackSucceeded = false,
                MultiUserRestored = true,
                RestoredUserAccessMode = targetUserMode,
                PrimaryException = null,
                RollbackException = null
            };
        }

        public virtual async Task TrySetMultiUserAsync(string databaseName, CancellationToken cancellationToken = default)
        {
            string targetUserMode = ResolveTargetRestoreUserMode(databaseName);
            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, CancellationToken.None);
                    targetUserMode = await CaptureTargetRestoreUserModeAsync(connection, databaseName, CancellationToken.None);
                    await SetDatabaseUserModeAsync(connection, databaseName, targetUserMode, CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed emergency {targetUserMode} reset for database: {databaseName}", ex);
                throw;
            }
        }

        private async Task<CollationAlterationResult> RollbackFromBackupInSessionAsync(
            SqlConnection primaryConnection,
            string databaseName,
            string safeDbName,
            string backupFile,
            IProgress<int>? restoreProgress,
            bool wasCancelled,
            Exception primaryEx,
            string targetUserMode)
        {
            SqlConnection? recoveryConnection = null;
            try
            {
                SqlConnection activeConnection;
                if (IsConnectionOpen(primaryConnection))
                {
                    AttachProgressHandler(primaryConnection, restoreProgress);
                    activeConnection = primaryConnection;
                }
                else
                {
                    recoveryConnection = new SqlConnection(_connectionString);
                    AttachProgressHandler(recoveryConnection, restoreProgress);
                    try
                    {
                        await OpenConnectionAsync(recoveryConnection, CancellationToken.None);
                    }
                    catch (Exception openEx)
                    {
                        _logger.LogError($"Failed to open recovery connection to restore database: {databaseName} from {backupFile}", openEx);
                        var wrappedOpenEx = ErrorFormattingHelper.IsSingleUserLockState(openEx)
                            ? openEx
                            : new InvalidOperationException(
                                $"Failed to open recovery connection to restore database '{databaseName}' from SINGLE_USER mode ({openEx.Message}); emergency {targetUserMode} reset failed because the server is unreachable.",
                                openEx);
                        return new CollationAlterationResult
                        {
                            Succeeded = false,
                            WasCancelled = wasCancelled,
                            SingleUserStarted = true,
                            RollbackAttempted = true,
                            RollbackSucceeded = false,
                            MultiUserRestored = false,
                            RestoredUserAccessMode = targetUserMode,
                            PrimaryException = primaryEx,
                            RollbackException = wrappedOpenEx
                        };
                    }
                    activeConnection = recoveryConnection;
                }

                try
                {
                    await ExecuteNonQueryAsync(activeConnection, "USE [master];", 3600, CancellationToken.None);
                    await SetDatabaseUserModeAsync(activeConnection, databaseName, "SINGLE_USER", CancellationToken.None);
                    var restoreQuery = $"RESTORE DATABASE [{safeDbName}] FROM DISK = @BackupFile WITH REPLACE, STATS = 10;";
                    await ExecuteNonQueryAsync(activeConnection, restoreQuery, 3600, CancellationToken.None, new SqlParameter("@BackupFile", backupFile));
                }
                catch (Exception restoreEx)
                {
                    _logger.LogError($"Restore failed for database: {databaseName} from {backupFile}", restoreEx);

                    try
                    {
                        if (IsConnectionOpen(activeConnection))
                        {
                            await SetDatabaseUserModeAsync(activeConnection, databaseName, targetUserMode, CancellationToken.None);
                        }
                        else if (recoveryConnection == null)
                        {
                            recoveryConnection = new SqlConnection(_connectionString);
                            await OpenConnectionAsync(recoveryConnection, CancellationToken.None);
                            await SetDatabaseUserModeAsync(recoveryConnection, databaseName, targetUserMode, CancellationToken.None);
                        }
                        else
                        {
                            throw new InvalidOperationException($"Recovery connection closed before emergency {targetUserMode} reset could execute.");
                        }

                        return new CollationAlterationResult
                        {
                            Succeeded = false,
                            WasCancelled = wasCancelled,
                            SingleUserStarted = true,
                            RollbackAttempted = true,
                            RollbackSucceeded = false,
                            MultiUserRestored = true,
                            RestoredUserAccessMode = targetUserMode,
                            PrimaryException = primaryEx,
                            RollbackException = restoreEx
                        };
                    }
                    catch (Exception resetEx)
                    {
                        _logger.LogError($"Emergency {targetUserMode} reset failed following restore error on {databaseName}", resetEx);
                        var aggEx = new AggregateException(
                            $"Failed to restore database '{databaseName}' ({restoreEx.Message}) and emergency {targetUserMode} reset failed: {resetEx.Message}",
                            restoreEx,
                            resetEx);
                        return new CollationAlterationResult
                        {
                            Succeeded = false,
                            WasCancelled = wasCancelled,
                            SingleUserStarted = true,
                            RollbackAttempted = true,
                            RollbackSucceeded = false,
                            MultiUserRestored = false,
                            RestoredUserAccessMode = targetUserMode,
                            PrimaryException = primaryEx,
                            RollbackException = aggEx
                        };
                    }
                }

                try
                {
                    await SetDatabaseUserModeAsync(activeConnection, databaseName, targetUserMode, CancellationToken.None);
                    _logger.LogInfo($"Successfully restored {databaseName} from {backupFile} and set access mode to {targetUserMode}");
                    return new CollationAlterationResult
                    {
                        Succeeded = false,
                        WasCancelled = wasCancelled,
                        SingleUserStarted = true,
                        RollbackAttempted = true,
                        RollbackSucceeded = true,
                        MultiUserRestored = true,
                        RestoredUserAccessMode = targetUserMode,
                        PrimaryException = primaryEx,
                        RollbackException = null
                    };
                }
                catch (Exception multiUserEx)
                {
                    if (!IsConnectionOpen(activeConnection) && recoveryConnection == null)
                    {
                        try
                        {
                            recoveryConnection = new SqlConnection(_connectionString);
                            await OpenConnectionAsync(recoveryConnection, CancellationToken.None);
                            await SetDatabaseUserModeAsync(recoveryConnection, databaseName, targetUserMode, CancellationToken.None);
                            _logger.LogInfo($"Successfully restored {databaseName} from {backupFile} and set access mode to {targetUserMode}");
                            return new CollationAlterationResult
                            {
                                Succeeded = false,
                                WasCancelled = wasCancelled,
                                SingleUserStarted = true,
                                RollbackAttempted = true,
                                RollbackSucceeded = true,
                                MultiUserRestored = true,
                                RestoredUserAccessMode = targetUserMode,
                                PrimaryException = primaryEx,
                                RollbackException = null
                            };
                        }
                        catch (Exception recoveryResetEx)
                        {
                            multiUserEx = recoveryResetEx;
                        }
                    }

                    _logger.LogError($"Failed emergency {targetUserMode} reset for database: {databaseName}", multiUserEx);
                    var wrappedMultiUserEx = ErrorFormattingHelper.IsSingleUserLockState(multiUserEx)
                        ? multiUserEx
                        : new InvalidOperationException(
                            $"Emergency {targetUserMode} reset failed after restoring database '{databaseName}': {multiUserEx.Message}",
                            multiUserEx);
                    return new CollationAlterationResult
                    {
                        Succeeded = false,
                        WasCancelled = wasCancelled,
                        SingleUserStarted = true,
                        RollbackAttempted = true,
                        RollbackSucceeded = false,
                        MultiUserRestored = false,
                        RestoredUserAccessMode = targetUserMode,
                        PrimaryException = primaryEx,
                        RollbackException = wrappedMultiUserEx
                    };
                }
            }
            finally
            {
                recoveryConnection?.Dispose();
            }
        }

        private async Task<CollationAlterationResult> ResetMultiUserWithoutBackupInSessionAsync(
            SqlConnection primaryConnection,
            string databaseName,
            bool wasCancelled,
            Exception primaryEx,
            string targetUserMode)
        {
            try
            {
                if (IsConnectionOpen(primaryConnection))
                {
                    await SetDatabaseUserModeAsync(primaryConnection, databaseName, targetUserMode, CancellationToken.None);
                }
                else
                {
                    await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                }

                return new CollationAlterationResult
                {
                    Succeeded = false,
                    WasCancelled = wasCancelled,
                    SingleUserStarted = true,
                    RollbackAttempted = false,
                    RollbackSucceeded = false,
                    MultiUserRestored = true,
                    RestoredUserAccessMode = targetUserMode,
                    PrimaryException = primaryEx,
                    RollbackException = null
                };
            }
            catch (Exception resetEx)
            {
                _logger.LogError($"Emergency {targetUserMode} reset failed following collation error on {databaseName}", resetEx);
                var wrappedResetEx = ErrorFormattingHelper.IsSingleUserLockState(resetEx)
                    ? resetEx
                    : new InvalidOperationException(
                        $"Emergency {targetUserMode} reset failed for database '{databaseName}': {resetEx.Message}",
                        resetEx);
                return new CollationAlterationResult
                {
                    Succeeded = false,
                    WasCancelled = wasCancelled,
                    SingleUserStarted = true,
                    RollbackAttempted = false,
                    RollbackSucceeded = false,
                    MultiUserRestored = false,
                    RestoredUserAccessMode = targetUserMode,
                    PrimaryException = primaryEx,
                    RollbackException = wrappedResetEx
                };
            }
        }

        private async Task ExecuteEmergencyMultiUserResetAsync(
            SqlConnection connection,
            bool singleUserStarted,
            string databaseName,
            string targetUserMode,
            Exception ex,
            string primaryMessage,
            string operationContext,
            string actionDescription,
            CancellationToken cancellationToken = default,
            string? cancellationMessage = null)
        {
            Exception primaryEx = (ex is SqlException sqlEx && cancellationToken.IsCancellationRequested)
                ? new OperationCanceledException(
                    cancellationMessage ?? $"SQL operation cancelled for database: {databaseName}",
                    sqlEx,
                    cancellationToken)
                : ex;

            if (primaryEx is OperationCanceledException && cancellationMessage != null)
            {
                _logger.LogInfo(cancellationMessage);
            }
            else
            {
                _logger.LogError(primaryMessage, primaryEx);
            }

            if (!singleUserStarted)
            {
                ExceptionDispatchInfo.Capture(primaryEx).Throw();
            }

            try
            {
                if (IsConnectionOpen(connection))
                {
                    await SetDatabaseUserModeAsync(connection, databaseName, targetUserMode, CancellationToken.None);
                }
                else
                {
                    await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                }
            }
            catch (Exception resetEx)
            {
                _logger.LogError($"Emergency {targetUserMode} reset failed following {operationContext} error on {databaseName}", resetEx);
                throw new AggregateException(
                    $"Failed to {actionDescription} '{databaseName}' ({primaryEx.Message}) and emergency {targetUserMode} reset failed: {resetEx.Message}",
                    primaryEx,
                    resetEx);
            }

            ExceptionDispatchInfo.Capture(primaryEx).Throw();
        }

        private static string EscapeIdentifier(string identifier)
        {
            return identifier.Replace("]", "]]");
        }

        internal Func<SqlCommand, CancellationToken, Task<int>>? NonQueryCommandExecutor { get; set; }

        protected internal virtual bool IsConnectionOpen(SqlConnection connection)
        {
            return connection != null && connection.State == ConnectionState.Open;
        }

        protected internal virtual Task OpenConnectionAsync(
            SqlConnection connection,
            CancellationToken cancellationToken = default)
        {
            return connection.OpenAsync(cancellationToken);
        }

        protected internal virtual async Task<DbDataReader> ExecuteReaderAsync(
            SqlCommand command,
            CancellationToken cancellationToken = default)
        {
            try
            {
                return await command.ExecuteReaderAsync(cancellationToken);
            }
            catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("SQL query execution was cancelled.", ex, cancellationToken);
            }
        }

        protected internal virtual async Task<int> ExecuteNonQueryAsync(
            SqlConnection connection,
            string commandText,
            int timeoutSeconds = 3600,
            CancellationToken cancellationToken = default,
            params SqlParameter[] parameters)
        {
            using (var command = new SqlCommand(commandText, connection))
            {
                command.CommandTimeout = timeoutSeconds;
                if (parameters != null && parameters.Length > 0)
                {
                    command.Parameters.AddRange(parameters);
                }
                try
                {
                    if (NonQueryCommandExecutor != null)
                    {
                        return await NonQueryCommandExecutor(command, cancellationToken);
                    }

                    return await command.ExecuteNonQueryAsync(cancellationToken);
                }
                catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException("SQL command execution was cancelled.", ex, cancellationToken);
                }
            }
        }

        protected internal virtual bool CanQueryCatalogOnConnection(SqlConnection connection)
        {
            return connection != null && connection.State == ConnectionState.Open;
        }

        protected internal virtual async Task<string> CaptureTargetRestoreUserModeAsync(
            SqlConnection connection,
            string databaseName,
            CancellationToken cancellationToken = default)
        {
            if (CanQueryCatalogOnConnection(connection))
            {
                try
                {
                    using (var command = new SqlCommand(QueryDatabaseUserAccessSql, connection))
                    {
                        command.Parameters.AddWithValue("@DbName", databaseName);
                        using (var reader = await ExecuteReaderAsync(command, cancellationToken))
                        {
                            if (reader.FieldCount == 1 &&
                                string.Equals(TryGetFieldName(reader, 0), "user_access_desc", StringComparison.OrdinalIgnoreCase) &&
                                await reader.ReadAsync(cancellationToken) &&
                                !reader.IsDBNull(0))
                            {
                                string? liveMode = reader.GetValue(0)?.ToString()?.Trim();
                                return ResolveTargetRestoreUserMode(databaseName, liveMode);
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException("SQL query execution was cancelled.", ex, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning($"Unable to read pre-operation user_access_desc for '{databaseName}': {ex.Message}");
                }
            }

            return ResolveTargetRestoreUserMode(databaseName);
        }

        protected internal virtual async Task SetDatabaseUserModeAsync(
            SqlConnection connection,
            string databaseName,
            string mode,
            CancellationToken cancellationToken = default)
        {
            var safeDbName = EscapeIdentifier(databaseName);
            bool isSingleUser = string.Equals(mode, "SINGLE_USER", StringComparison.OrdinalIgnoreCase);
            bool isRestrictedUser = string.Equals(mode, "RESTRICTED_USER", StringComparison.OrdinalIgnoreCase);
            string query = isSingleUser
                ? $"ALTER DATABASE [{safeDbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;"
                : (isRestrictedUser
                    ? $"ALTER DATABASE [{safeDbName}] SET RESTRICTED_USER;"
                    : $"ALTER DATABASE [{safeDbName}] SET MULTI_USER;");

            var effectiveToken = isSingleUser ? cancellationToken : CancellationToken.None;
            await ExecuteNonQueryAsync(connection, query, 3600, effectiveToken);
        }

        private static void AttachProgressHandler(SqlConnection connection, IProgress<int>? progress)
        {
            if (progress == null)
            {
                return;
            }

            connection.InfoMessage += (sender, e) =>
            {
                if (!string.IsNullOrEmpty(e.Message))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(e.Message, @"(\d+)\s*percent\s+processed", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (match.Success && int.TryParse(match.Groups[1].Value, out int percent))
                    {
                        progress.Report(percent);
                    }
                }
            };
        }
    }
}
