using CollationModifier.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CollationModifier.Services
{
    public class DatabaseService : IDatabaseService
    {
        private const string DatabaseCatalogQuery = @"
                        IF OBJECT_ID('tempdb..#CollationModifierColCounts') IS NOT NULL
                            DROP TABLE #CollationModifierColCounts;

                        CREATE TABLE #CollationModifierColCounts (
                            database_id INT PRIMARY KEY,
                            user_character_column_count INT NOT NULL
                        );

                        DECLARE @colCountSql NVARCHAR(MAX) = N'';
                        SELECT @colCountSql = @colCountSql +
                            N'BEGIN TRY INSERT INTO #CollationModifierColCounts (database_id, user_character_column_count) ' +
                            N'SELECT ' + CAST(d.database_id AS NVARCHAR(20)) + N', COUNT(*) ' +
                            N'FROM [' + REPLACE(d.name, N']', N']]') + N'].sys.columns c ' +
                            N'JOIN [' + REPLACE(d.name, N']', N']]') + N'].sys.tables t ON c.object_id = t.object_id ' +
                            N'WHERE t.is_ms_shipped = 0 AND c.is_computed = 0 AND c.collation_name IS NOT NULL; ' +
                            N'END TRY BEGIN CATCH END CATCH; '
                        FROM sys.databases d
                        WHERE d.database_id > 4 AND d.state = 0 AND HAS_DBACCESS(d.name) = 1;

                        IF @colCountSql <> N''
                            EXEC sp_executesql @colCountSql;

                        SELECT
                            d.name,
                            d.collation_name,
                            d.compatibility_level,
                            SUSER_SNAME(d.owner_sid) as owner,
                            mf.size_mb,
                            cc.user_character_column_count
                        FROM sys.databases d
                        LEFT JOIN (
                            SELECT
                                database_id,
                                SUM(CAST(size AS bigint)) * 8 / 1024 as size_mb
                            FROM sys.master_files
                            GROUP BY database_id
                        ) mf ON d.database_id = mf.database_id
                        LEFT JOIN #CollationModifierColCounts cc ON d.database_id = cc.database_id
                        WHERE d.database_id > 4;

                        DROP TABLE #CollationModifierColCounts";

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
        private readonly object _collationCacheLock = new object();
        private HashSet<string>? _cachedSupportedCollations;

        public DatabaseService(LoggerService logger)
        {
            _logger = logger;
        }

        public virtual void SetConnectionString(string server, string authType, string username, string password)
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = server,
                InitialCatalog = "master",
                ApplicationName = "CollationModifier",
                TrustServerCertificate = true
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
            }

            _connectionString = newConnectionString;
        }

        public virtual async Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, cancellationToken);
                    return true;
                }
            }
            catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("Connection test was cancelled.", ex, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Connection test failed.", ex);
                return false;
            }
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
                            databases.Add(MapDatabaseInfo(reader));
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
            string userCharacterColumns = "0";
            if (record.FieldCount > 5)
            {
                if (record.IsDBNull(5))
                {
                    userCharacterColumns = "Unknown";
                }
                else
                {
                    userCharacterColumnCount = Convert.ToInt32(record.GetValue(5));
                    userCharacterColumns = userCharacterColumnCount.ToString();
                }
            }

            var dbInfo = new DatabaseInfo
            {
                Name = record.GetString(0),
                Collation = record.IsDBNull(1) ? "Unknown" : record.GetString(1),
                CompatibilityLevel = record.GetByte(2).ToString(),
                Owner = record.IsDBNull(3) ? "Unknown" : record.GetString(3),
                Size = record.IsDBNull(4) ? "Unknown" : $"{record.GetInt64(4)} MB",
                UserCharacterColumnCount = userCharacterColumnCount
            };
            dbInfo.UserCharacterColumns = userCharacterColumns;
            return dbInfo;
        }

        public virtual async Task<List<string>> GetSupportedCollationsAsync(CancellationToken cancellationToken = default)
        {
            var collations = new List<string>();
            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, cancellationToken);
                    var query = "SELECT name FROM sys.fn_helpcollations() ORDER BY name;";

                    using (var command = new SqlCommand(query, connection))
                    using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                    {
                        while (await reader.ReadAsync(cancellationToken))
                        {
                            if (!reader.IsDBNull(0))
                            {
                                collations.Add(reader.GetString(0));
                            }
                        }
                    }
                }

                lock (_collationCacheLock)
                {
                    _cachedSupportedCollations = new HashSet<string>(collations, StringComparer.OrdinalIgnoreCase);
                }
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

        public async Task<string?> GetDefaultBackupDirectoryAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, cancellationToken);

                    using (var command = new SqlCommand(DefaultBackupDirectoryQuery, connection))
                    {
                        var result = await command.ExecuteScalarAsync(cancellationToken);
                        if (result != null && result != DBNull.Value)
                        {
                            var backupPath = result.ToString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(backupPath))
                            {
                                _logger.LogInfo($"Retrieved SQL Server default backup path: {backupPath}");
                                return backupPath;
                            }
                        }
                    }
                }
            }
            catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInfo("Retrieving default backup directory was cancelled.");
                throw new OperationCanceledException("Retrieving default backup directory was cancelled.", ex, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo("Retrieving default backup directory was cancelled.");
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to retrieve default backup directory from server.", ex);
            }

            return null;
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
                        SELECT name FROM sys.fn_helpcollations() ORDER BY name;";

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
                                initData.Databases.Add(MapDatabaseInfo(reader));
                            }
                            _logger.LogInfo($"Retrieved {initData.Databases.Count} databases.");
                        }

                        // Result Set 3: Supported Collations
                        if (await reader.NextResultAsync(cancellationToken))
                        {
                            while (await reader.ReadAsync(cancellationToken))
                            {
                                if (!reader.IsDBNull(0))
                                {
                                    initData.SupportedCollations.Add(reader.GetString(0));
                                }
                            }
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
        }

        public static void EvaluateCollation(string databaseName, string? currentCollation, string? targetCollation, PreflightReport report)
        {
            if (string.IsNullOrWhiteSpace(currentCollation) || string.IsNullOrWhiteSpace(targetCollation))
            {
                return;
            }

            if (string.Equals(targetCollation.Trim(), currentCollation.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                string errorMessage = $"Database '{databaseName}' already uses collation '{currentCollation}'. Target collation '{targetCollation}' is identical to the current database collation.";
                if (!report.ValidationErrors.Contains(errorMessage))
                {
                    report.ValidationErrors.Add(errorMessage);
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

        public static void EvaluateColumnCollations(IEnumerable<string?> userColumnCollations, string? targetCollation, PreflightReport report)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            string normalizedTarget = targetCollation?.Trim() ?? string.Empty;
            int totalCharacterColumns = 0;
            int retainedColumns = 0;

            if (userColumnCollations != null)
            {
                foreach (var colCollation in userColumnCollations)
                {
                    if (string.IsNullOrWhiteSpace(colCollation))
                    {
                        continue;
                    }

                    totalCharacterColumns++;
                    if (!string.IsNullOrEmpty(normalizedTarget) &&
                        !string.Equals(colCollation.Trim(), normalizedTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        retainedColumns++;
                    }
                }
            }

            EvaluateColumnCollationCounts(totalCharacterColumns, retainedColumns, normalizedTarget, report);
        }

        public sealed class SqlModuleDependencyCandidate
        {
            public string SchemaName { get; set; } = "dbo";
            public string ObjectName { get; set; } = string.Empty;
            public string ObjectTypeCode { get; set; } = string.Empty;
            public string ObjectTypeDesc { get; set; } = string.Empty;
            public bool IsSchemaBound { get; set; }
            public bool UsesDatabaseCollation { get; set; }
            public bool HasCharacterColumns { get; set; }
            public bool HasCharacterParameters { get; set; }
            public bool HasCharacterDependencies { get; set; }
            public string Definition { get; set; } = string.Empty;
        }

        public sealed class ComputedColumnDependencyCandidate
        {
            public string SchemaName { get; set; } = "dbo";
            public string TableName { get; set; } = string.Empty;
            public string ColumnName { get; set; } = string.Empty;
            public string Expression { get; set; } = string.Empty;
            public string? CollationName { get; set; }
            public bool ReferencesCharacterColumn { get; set; }
            public bool UsesDatabaseCollation { get; set; }
        }

        public sealed class CheckConstraintDependencyCandidate
        {
            public string SchemaName { get; set; } = "dbo";
            public string ConstraintName { get; set; } = string.Empty;
            public string TableName { get; set; } = string.Empty;
            public string Expression { get; set; } = string.Empty;
            public bool ReferencesCharacterColumn { get; set; }
            public bool UsesDatabaseCollation { get; set; }
        }

        public sealed class ForeignKeyDependencyCandidate
        {
            public string SchemaName { get; set; } = "dbo";
            public string ConstraintName { get; set; } = string.Empty;
            public string ParentTable { get; set; } = string.Empty;
            public string ReferencedTable { get; set; } = string.Empty;
        }

        private static readonly HashSet<string> CollationSensitiveStringFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ASCII",
            "CHAR",
            "CHARINDEX",
            "CONCAT",
            "CONCAT_WS",
            "DATENAME",
            "DIFFERENCE",
            "FORMAT",
            "LEFT",
            "LEN",
            "LOWER",
            "LTRIM",
            "NCHAR",
            "PATINDEX",
            "QUOTENAME",
            "REPLACE",
            "REPLICATE",
            "REVERSE",
            "RIGHT",
            "RTRIM",
            "SOUNDEX",
            "SPACE",
            "STR",
            "STRING_AGG",
            "STRING_ESCAPE",
            "STRING_SPLIT",
            "STUFF",
            "SUBSTRING",
            "TRANSLATE",
            "TRIM",
            "UNICODE",
            "UPPER"
        };

        private static readonly HashSet<string> CharacterSqlTypeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CHAR",
            "VARCHAR",
            "NCHAR",
            "NVARCHAR",
            "TEXT",
            "NTEXT",
            "SYSNAME",
            "CHARACTER"
        };

        private static readonly Regex IsoDateTimeLiteralRegex = new Regex(
            @"^\d{4}[-/]\d{2}[-/]\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d{1,7})?)?(?:\s*(?:Z|[+-]\d{2}:?\d{2}))?)?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex IsoTimeLiteralRegex = new Regex(
            @"^\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:\s*(?:Z|[+-]\d{2}:?\d{2}))?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex CompactIsoDateLiteralRegex = new Regex(
            @"^(?:19|20|21)\d{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12]\d|3[01])$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private enum SqlExprTokenKind
        {
            Identifier,
            QuotedIdentifier,
            StringLiteral,
            Symbol
        }

        private readonly struct SqlExprToken
        {
            public SqlExprToken(SqlExprTokenKind kind, string value)
            {
                Kind = kind;
                Value = value;
            }

            public SqlExprTokenKind Kind { get; }
            public string Value { get; }
        }

        private static bool IsTemporalLiteral(string literalValue)
        {
            if (string.IsNullOrWhiteSpace(literalValue))
            {
                return false;
            }

            if (IsoDateTimeLiteralRegex.IsMatch(literalValue))
            {
                return DateTimeOffset.TryParse(literalValue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _);
            }

            if (IsoTimeLiteralRegex.IsMatch(literalValue))
            {
                return DateTimeOffset.TryParse("2000-01-01T" + literalValue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _);
            }

            if (CompactIsoDateLiteralRegex.IsMatch(literalValue))
            {
                return DateTime.TryParseExact(literalValue, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
            }

            return false;
        }

        private static List<SqlExprToken> TokenizeSqlExpression(string expression)
        {
            var tokens = new List<SqlExprToken>();
            int i = 0;
            int n = expression.Length;

            while (i < n)
            {
                char ch = expression[i];

                if (char.IsWhiteSpace(ch))
                {
                    i++;
                    continue;
                }

                // Single-line comment: -- ...
                if (ch == '-' && i + 1 < n && expression[i + 1] == '-')
                {
                    i += 2;
                    while (i < n && expression[i] != '\n' && expression[i] != '\r')
                    {
                        i++;
                    }
                    continue;
                }

                // Block comment: /* ... */
                if (ch == '/' && i + 1 < n && expression[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < n && !(expression[i] == '*' && expression[i + 1] == '/'))
                    {
                        i++;
                    }
                    i = Math.Min(n, i + 2);
                    continue;
                }

                // Bracketed identifier: [ ... ]
                if (ch == '[')
                {
                    i++;
                    var sb = new StringBuilder();
                    while (i < n)
                    {
                        if (expression[i] == ']')
                        {
                            if (i + 1 < n && expression[i + 1] == ']')
                            {
                                sb.Append(']');
                                i += 2;
                                continue;
                            }
                            i++;
                            break;
                        }
                        sb.Append(expression[i]);
                        i++;
                    }
                    tokens.Add(new SqlExprToken(SqlExprTokenKind.QuotedIdentifier, sb.ToString()));
                    continue;
                }

                // Double-quoted identifier: " ... "
                if (ch == '"')
                {
                    i++;
                    var sb = new StringBuilder();
                    while (i < n)
                    {
                        if (expression[i] == '"')
                        {
                            if (i + 1 < n && expression[i + 1] == '"')
                            {
                                sb.Append('"');
                                i += 2;
                                continue;
                            }
                            i++;
                            break;
                        }
                        sb.Append(expression[i]);
                        i++;
                    }
                    tokens.Add(new SqlExprToken(SqlExprTokenKind.QuotedIdentifier, sb.ToString()));
                    continue;
                }

                // National string literal N'...' or standard string literal '...'
                if ((ch == 'N' || ch == 'n') && i + 1 < n && expression[i + 1] == '\'')
                {
                    i += 2;
                    var sb = new StringBuilder();
                    while (i < n)
                    {
                        if (expression[i] == '\'')
                        {
                            if (i + 1 < n && expression[i + 1] == '\'')
                            {
                                sb.Append('\'');
                                i += 2;
                                continue;
                            }
                            i++;
                            break;
                        }
                        sb.Append(expression[i]);
                        i++;
                    }
                    tokens.Add(new SqlExprToken(SqlExprTokenKind.StringLiteral, sb.ToString()));
                    continue;
                }

                if (ch == '\'')
                {
                    i++;
                    var sb = new StringBuilder();
                    while (i < n)
                    {
                        if (expression[i] == '\'')
                        {
                            if (i + 1 < n && expression[i + 1] == '\'')
                            {
                                sb.Append('\'');
                                i += 2;
                                continue;
                            }
                            i++;
                            break;
                        }
                        sb.Append(expression[i]);
                        i++;
                    }
                    tokens.Add(new SqlExprToken(SqlExprTokenKind.StringLiteral, sb.ToString()));
                    continue;
                }

                // Bare identifier / keyword / variable
                if (char.IsLetter(ch) || ch == '_' || ch == '@' || ch == '#')
                {
                    int start = i;
                    i++;
                    while (i < n && (char.IsLetterOrDigit(expression[i]) || expression[i] == '_' || expression[i] == '@' || expression[i] == '#' || expression[i] == '$'))
                    {
                        i++;
                    }
                    tokens.Add(new SqlExprToken(SqlExprTokenKind.Identifier, expression.Substring(start, i - start)));
                    continue;
                }

                // Numbers (skip numeric literal cleanly so 1e5 or 10.50 isn't split into identifiers)
                if (char.IsDigit(ch))
                {
                    int start = i;
                    i++;
                    while (i < n && (char.IsLetterOrDigit(expression[i]) || expression[i] == '.'))
                    {
                        i++;
                    }
                    tokens.Add(new SqlExprToken(SqlExprTokenKind.Symbol, expression.Substring(start, i - start)));
                    continue;
                }

                tokens.Add(new SqlExprToken(SqlExprTokenKind.Symbol, ch.ToString()));
                i++;
            }

            return tokens;
        }

        private static bool IsCharacterTypeTokenAt(List<SqlExprToken> tokens, int index)
        {
            if (index >= tokens.Count)
            {
                return false;
            }

            var tok = tokens[index];
            if (tok.Kind != SqlExprTokenKind.Identifier && tok.Kind != SqlExprTokenKind.QuotedIdentifier)
            {
                return false;
            }

            // Optional schema qualification like [sys].[sysname] or dbo.sysname
            if (index + 2 < tokens.Count &&
                tokens[index + 1].Kind == SqlExprTokenKind.Symbol &&
                tokens[index + 1].Value == "." &&
                (tokens[index + 2].Kind == SqlExprTokenKind.Identifier || tokens[index + 2].Kind == SqlExprTokenKind.QuotedIdentifier))
            {
                return CharacterSqlTypeNames.Contains(tokens[index + 2].Value);
            }

            return CharacterSqlTypeNames.Contains(tok.Value);
        }

        public static bool ExpressionDependsOnCollation(string? expression)
        {
            if (string.IsNullOrWhiteSpace(expression))
            {
                return false;
            }

            var tokens = TokenizeSqlExpression(expression);
            bool hasExplicitCollate = false;
            bool hasDatabaseDefaultCollate = false;
            bool hasNonTemporalStringLiteral = false;
            bool hasStringOperation = false;
            bool hasCharacterCast = false;

            for (int i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];

                if (token.Kind == SqlExprTokenKind.StringLiteral)
                {
                    if (!IsTemporalLiteral(token.Value))
                    {
                        hasNonTemporalStringLiteral = true;
                    }
                    continue;
                }

                if (token.Kind != SqlExprTokenKind.Identifier)
                {
                    continue;
                }

                if (string.Equals(token.Value, "COLLATE", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < tokens.Count &&
                        (tokens[i + 1].Kind == SqlExprTokenKind.Identifier || tokens[i + 1].Kind == SqlExprTokenKind.QuotedIdentifier) &&
                        (IsValidCollationName(tokens[i + 1].Value) || string.Equals(tokens[i + 1].Value, "DATABASE_DEFAULT", StringComparison.OrdinalIgnoreCase)))
                    {
                        // COLLATE DATABASE_DEFAULT explicitly binds to the database collation (always a blocker),
                        // whereas an explicit named collation (e.g. COLLATE Latin1_General_100_CI_AS) decouples from default database collation.
                        if (string.Equals(tokens[i + 1].Value, "DATABASE_DEFAULT", StringComparison.OrdinalIgnoreCase))
                        {
                            hasDatabaseDefaultCollate = true;
                        }
                        else
                        {
                            hasExplicitCollate = true;
                        }
                    }
                    continue;
                }

                if (string.Equals(token.Value, "LIKE", StringComparison.OrdinalIgnoreCase))
                {
                    hasStringOperation = true;
                    continue;
                }

                bool followedByOpenParen = i + 1 < tokens.Count &&
                    tokens[i + 1].Kind == SqlExprTokenKind.Symbol &&
                    tokens[i + 1].Value == "(";

                if (!followedByOpenParen)
                {
                    continue;
                }

                if (CollationSensitiveStringFunctions.Contains(token.Value))
                {
                    hasStringOperation = true;
                    continue;
                }

                if (string.Equals(token.Value, "CONVERT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(token.Value, "TRY_CONVERT", StringComparison.OrdinalIgnoreCase))
                {
                    if (IsCharacterTypeTokenAt(tokens, i + 2))
                    {
                        hasCharacterCast = true;
                    }
                    continue;
                }

                if (string.Equals(token.Value, "CAST", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(token.Value, "TRY_CAST", StringComparison.OrdinalIgnoreCase))
                {
                    int depth = 1;
                    for (int j = i + 2; j < tokens.Count && depth > 0; j++)
                    {
                        if (tokens[j].Kind == SqlExprTokenKind.Symbol)
                        {
                            if (tokens[j].Value == "(")
                            {
                                depth++;
                            }
                            else if (tokens[j].Value == ")")
                            {
                                depth--;
                            }
                        }
                        else if (depth == 1 &&
                                 tokens[j].Kind == SqlExprTokenKind.Identifier &&
                                 string.Equals(tokens[j].Value, "AS", StringComparison.OrdinalIgnoreCase))
                        {
                            if (IsCharacterTypeTokenAt(tokens, j + 1))
                            {
                                hasCharacterCast = true;
                            }
                            break;
                        }
                    }
                }
            }

            if (hasDatabaseDefaultCollate)
            {
                return true;
            }

            if (hasExplicitCollate)
            {
                return false;
            }

            return hasNonTemporalStringLiteral || hasStringOperation || hasCharacterCast;
        }

        public static bool IsTableValuedFunctionType(string? objectTypeCode)
        {
            if (string.IsNullOrWhiteSpace(objectTypeCode))
            {
                return false;
            }

            string trimmed = objectTypeCode.Trim();
            return string.Equals(trimmed, "IF", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(trimmed, "TF", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(trimmed, "FT", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsCollationDependentModule(
            string? objectTypeCode,
            bool isSchemaBound,
            bool hasCharacterColumns,
            bool hasCharacterParameters,
            bool hasCharacterDependencies,
            string? definition = null)
        {
            bool isTvf = IsTableValuedFunctionType(objectTypeCode);
            if (!isSchemaBound && !isTvf)
            {
                return false;
            }

            return hasCharacterColumns ||
                   hasCharacterParameters ||
                   hasCharacterDependencies ||
                   ExpressionDependsOnCollation(definition);
        }

        public static SchemaDependencyInfo? CreateModuleDependencyIfBlocking(
            string schemaName,
            string objectName,
            string? objectTypeCode,
            string? objectTypeDesc,
            bool isSchemaBound,
            bool hasCharacterColumns,
            bool hasCharacterParameters,
            bool hasCharacterDependencies,
            string? definition = null)
        {
            if (!IsCollationDependentModule(
                objectTypeCode,
                isSchemaBound,
                hasCharacterColumns,
                hasCharacterParameters,
                hasCharacterDependencies,
                definition))
            {
                return null;
            }

            bool isTvf = IsTableValuedFunctionType(objectTypeCode);
            string resolvedTypeDesc = !string.IsNullOrWhiteSpace(objectTypeDesc)
                ? objectTypeDesc.Trim()
                : (isTvf ? "SQL_TABLE_VALUED_FUNCTION" : "SQL_MODULE");

            string objectTypeLabel = isSchemaBound ? "Schema-Bound Object" : "Table-Valued Function";
            string details = isSchemaBound
                ? $"Schema-bound {resolvedTypeDesc} blocks ALTER DATABASE COLLATE due to database collation or character references."
                : $"Table-valued function ({resolvedTypeDesc}) blocks ALTER DATABASE COLLATE due to character columns, parameters, or collation-dependent expressions.";

            return new SchemaDependencyInfo
            {
                SchemaName = string.IsNullOrWhiteSpace(schemaName) ? "dbo" : schemaName,
                ObjectName = objectName ?? string.Empty,
                ObjectType = objectTypeLabel,
                Details = details
            };
        }

        public static bool IsCollationDependentComputedColumn(
            string? collationName,
            bool referencesCharacterColumn,
            string? expression)
        {
            return !string.IsNullOrWhiteSpace(collationName) ||
                   referencesCharacterColumn ||
                   ExpressionDependsOnCollation(expression);
        }

        public static SchemaDependencyInfo? CreateComputedColumnDependencyIfBlocking(
            string schemaName,
            string tableName,
            string columnName,
            string? expression,
            string? collationName = null,
            bool referencesCharacterColumn = false)
        {
            if (!IsCollationDependentComputedColumn(collationName, referencesCharacterColumn, expression))
            {
                return null;
            }

            return new SchemaDependencyInfo
            {
                SchemaName = string.IsNullOrWhiteSpace(schemaName) ? "dbo" : schemaName,
                ObjectName = $"{tableName}.{columnName}",
                ObjectType = "Computed Column",
                Details = $"Computed column expression blocks ALTER DATABASE COLLATE: {expression ?? string.Empty}"
            };
        }

        public static bool IsCollationDependentCheckConstraint(
            bool referencesCharacterColumn,
            string? expression)
        {
            return referencesCharacterColumn ||
                   ExpressionDependsOnCollation(expression);
        }

        public static SchemaDependencyInfo? CreateCheckConstraintDependencyIfBlocking(
            string schemaName,
            string constraintName,
            string tableName,
            string? expression,
            bool referencesCharacterColumn = false)
        {
            if (!IsCollationDependentCheckConstraint(referencesCharacterColumn, expression))
            {
                return null;
            }

            return new SchemaDependencyInfo
            {
                SchemaName = string.IsNullOrWhiteSpace(schemaName) ? "dbo" : schemaName,
                ObjectName = constraintName ?? string.Empty,
                ObjectType = "Check Constraint",
                Details = $"Check constraint on table '{tableName}' blocks ALTER DATABASE COLLATE: {expression ?? string.Empty}"
            };
        }

        public static void EvaluateSchemaDependencies(
            PreflightReport report,
            IEnumerable<SqlModuleDependencyCandidate>? modules = null,
            IEnumerable<ComputedColumnDependencyCandidate>? computedColumns = null,
            IEnumerable<CheckConstraintDependencyCandidate>? checkConstraints = null,
            IEnumerable<ForeignKeyDependencyCandidate>? foreignKeys = null)
        {
            if (report == null)
            {
                throw new ArgumentNullException(nameof(report));
            }

            // Note: foreignKeys are intentionally ignored because foreign key constraints do NOT block ALTER DATABASE ... COLLATE.
            _ = foreignKeys;

            if (modules != null)
            {
                foreach (var mod in modules)
                {
                    if (mod == null)
                    {
                        continue;
                    }

                    var dep = CreateModuleDependencyIfBlocking(
                        mod.SchemaName,
                        mod.ObjectName,
                        mod.ObjectTypeCode,
                        mod.ObjectTypeDesc,
                        mod.IsSchemaBound,
                        mod.HasCharacterColumns,
                        mod.HasCharacterParameters,
                        mod.HasCharacterDependencies,
                        mod.Definition);
                    if (dep != null)
                    {
                        report.SchemaDependencies.Add(dep);
                    }
                }
            }

            if (computedColumns != null)
            {
                foreach (var col in computedColumns)
                {
                    if (col == null)
                    {
                        continue;
                    }

                    var dep = CreateComputedColumnDependencyIfBlocking(
                        col.SchemaName,
                        col.TableName,
                        col.ColumnName,
                        col.Expression,
                        col.CollationName,
                        col.ReferencesCharacterColumn);
                    if (dep != null)
                    {
                        report.SchemaDependencies.Add(dep);
                    }
                }
            }

            if (checkConstraints != null)
            {
                foreach (var chk in checkConstraints)
                {
                    if (chk == null)
                    {
                        continue;
                    }

                    var dep = CreateCheckConstraintDependencyIfBlocking(
                        chk.SchemaName,
                        chk.ConstraintName,
                        chk.TableName,
                        chk.Expression,
                        chk.ReferencesCharacterColumn);
                    if (dep != null)
                    {
                        report.SchemaDependencies.Add(dep);
                    }
                }
            }
        }

        public static string BuildPreflightQuery(string databaseName)
        {
            var safeDbName = EscapeIdentifier(databaseName ?? string.Empty);
            return $@"
                        USE [{safeDbName}];

                        -- 1. Check permissions in target database context
                        SELECT permission_name FROM fn_my_permissions(NULL, 'DATABASE')
                        WHERE permission_name IN ('BACKUP DATABASE', 'BACKUP LOG', 'ALTER');

                        -- 2. Check active user sessions
                        SELECT 
                            s.session_id,
                            ISNULL(s.login_name, '') as login_name,
                            ISNULL(s.host_name, '') as host_name,
                            ISNULL(s.program_name, '') as program_name,
                            ISNULL(s.status, '') as status
                        FROM sys.dm_exec_sessions s
                        WHERE s.database_id = DB_ID(@DbName)
                          AND s.session_id <> @@SPID
                          AND s.is_user_process = 1;

                        -- 3a. Collation-dependent schema-bound modules and table-valued functions
                        SELECT 
                            s.name AS schema_name,
                            o.name AS object_name,
                            RTRIM(o.type) AS object_type_code,
                            o.type_desc AS object_type_desc,
                            CAST(ISNULL(m.is_schema_bound, 0) AS BIT) AS is_schema_bound,
                            CAST(ISNULL(m.uses_database_collation, 0) AS BIT) AS uses_database_collation,
                            mod_char.has_character_columns,
                            mod_char.has_character_parameters,
                            mod_char.has_character_dependencies,
                            ISNULL(m.definition, N'') AS definition
                        FROM sys.sql_modules m
                        JOIN sys.objects o ON m.object_id = o.object_id
                        JOIN sys.schemas s ON o.schema_id = s.schema_id
                        CROSS APPLY (
                            SELECT
                                CAST(CASE WHEN EXISTS (
                                    SELECT 1
                                    FROM sys.columns mc
                                    WHERE mc.object_id = m.object_id
                                      AND (mc.collation_name IS NOT NULL OR mc.system_type_id IN (35, 99, 167, 175, 231, 239))
                                ) THEN 1 ELSE 0 END AS BIT) AS has_character_columns,
                                CAST(CASE WHEN EXISTS (
                                    SELECT 1
                                    FROM sys.parameters mp
                                    JOIN sys.types mtp ON mp.user_type_id = mtp.user_type_id
                                    WHERE mp.object_id = m.object_id
                                      AND (mtp.collation_name IS NOT NULL OR mp.system_type_id IN (35, 99, 167, 175, 231, 239))
                                ) THEN 1 ELSE 0 END AS BIT) AS has_character_parameters,
                                CAST(CASE WHEN EXISTS (
                                    SELECT 1
                                    FROM sys.sql_expression_dependencies sed
                                    LEFT JOIN sys.objects ro
                                        ON sed.referenced_id = ro.object_id
                                    LEFT JOIN sys.columns rc
                                        ON sed.referenced_id = rc.object_id
                                       AND (
                                           (sed.referenced_minor_id > 0 AND rc.column_id = sed.referenced_minor_id)
                                           OR (sed.referenced_minor_id = 0 AND RTRIM(ro.type) IN ('IF', 'TF', 'FT'))
                                       )
                                    LEFT JOIN sys.parameters rp
                                        ON sed.referenced_id = rp.object_id
                                       AND sed.referenced_minor_id = 0
                                    LEFT JOIN sys.types rtp
                                        ON rp.user_type_id = rtp.user_type_id
                                    WHERE sed.referencing_id = m.object_id
                                      AND (
                                          rc.collation_name IS NOT NULL
                                          OR rc.system_type_id IN (35, 99, 167, 175, 231, 239)
                                          OR rtp.collation_name IS NOT NULL
                                          OR rp.system_type_id IN (35, 99, 167, 175, 231, 239)
                                      )
                                ) THEN 1 ELSE 0 END AS BIT) AS has_character_dependencies
                        ) mod_char
                        WHERE o.is_ms_shipped = 0
                          AND (ISNULL(m.is_schema_bound, 0) = 1 OR RTRIM(o.type) IN ('IF', 'TF', 'FT'))
                          AND (
                              mod_char.has_character_columns = 1
                              OR mod_char.has_character_parameters = 1
                              OR mod_char.has_character_dependencies = 1
                              OR (
                                  ISNULL(m.uses_database_collation, 0) = 1
                                  AND (
                                      CHARINDEX(N'''', ISNULL(m.definition, N'')) > 0
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%CHAR%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%TEXT%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%SYSNAME%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%CONCAT%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%SUBSTRING%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%TRIM%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%UPPER%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%LOWER%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%REPLACE%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%LEFT%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%RIGHT%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%LEN%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%FORMAT%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%DATENAME%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%STR%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%SOUNDEX%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%DIFFERENCE%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%PATINDEX%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%QUOTENAME%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%REPLICATE%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%REVERSE%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%SPACE%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%STUFF%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%TRANSLATE%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%UNICODE%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%ASCII%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%LIKE%'
                                      OR UPPER(ISNULL(m.definition, N'')) LIKE N'%DATABASE_DEFAULT%'
                                  )
                              )
                          );

                        -- 3b. Collation-dependent computed columns
                        SELECT 
                            s.name AS schema_name,
                            t.name AS table_name,
                            c.name AS column_name,
                            ISNULL(c.definition, N'') AS expression,
                            c.collation_name,
                            cc_dep.references_character_column
                        FROM sys.computed_columns c
                        JOIN sys.tables t ON c.object_id = t.object_id
                        JOIN sys.schemas s ON t.schema_id = s.schema_id
                        CROSS APPLY (
                            SELECT CAST(CASE WHEN EXISTS (
                                SELECT 1
                                FROM sys.sql_expression_dependencies sed
                                JOIN sys.columns rc
                                    ON sed.referenced_id = rc.object_id
                                   AND sed.referenced_minor_id = rc.column_id
                                WHERE sed.referencing_id = c.object_id
                                  AND sed.referencing_minor_id = c.column_id
                                  AND sed.referenced_minor_id > 0
                                  AND (rc.collation_name IS NOT NULL OR rc.system_type_id IN (35, 99, 167, 175, 231, 239))
                            ) OR EXISTS (
                                SELECT 1
                                FROM sys.columns tc
                                WHERE tc.object_id = c.object_id
                                  AND tc.column_id <> c.column_id
                                  AND (tc.collation_name IS NOT NULL OR tc.system_type_id IN (35, 99, 167, 175, 231, 239))
                                  AND CHARINDEX(N'[' + REPLACE(tc.name, N']', N']]') + N']', ISNULL(c.definition, N'')) > 0
                            ) THEN 1 ELSE 0 END AS BIT) AS references_character_column
                        ) cc_dep
                        WHERE t.is_ms_shipped = 0
                          AND (
                              c.collation_name IS NOT NULL
                              OR cc_dep.references_character_column = 1
                              OR CHARINDEX(N'''', ISNULL(c.definition, N'')) > 0
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%CHAR%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%TEXT%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%SYSNAME%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%CONCAT%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%SUBSTRING%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%TRIM%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%UPPER%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%LOWER%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%REPLACE%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%LEFT%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%RIGHT%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%LEN%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%FORMAT%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%DATENAME%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%STR%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%SOUNDEX%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%DIFFERENCE%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%PATINDEX%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%QUOTENAME%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%REPLICATE%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%REVERSE%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%SPACE%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%STUFF%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%TRANSLATE%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%UNICODE%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%ASCII%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%LIKE%'
                              OR UPPER(ISNULL(c.definition, N'')) LIKE N'%DATABASE_DEFAULT%'
                          );

                        -- 3c. Collation-dependent check constraints
                        SELECT 
                            s.name AS schema_name,
                            chk.name AS constraint_name,
                            t.name AS table_name,
                            ISNULL(chk.definition, N'') AS expression,
                            chk_dep.references_character_column
                        FROM sys.check_constraints chk
                        JOIN sys.tables t ON chk.parent_object_id = t.object_id
                        JOIN sys.schemas s ON chk.schema_id = s.schema_id
                        CROSS APPLY (
                            SELECT CAST(CASE WHEN EXISTS (
                                SELECT 1
                                FROM sys.columns pc
                                WHERE pc.object_id = chk.parent_object_id
                                  AND chk.parent_column_id > 0
                                  AND pc.column_id = chk.parent_column_id
                                  AND (pc.collation_name IS NOT NULL OR pc.system_type_id IN (35, 99, 167, 175, 231, 239))
                            ) OR EXISTS (
                                SELECT 1
                                FROM sys.sql_expression_dependencies sed
                                JOIN sys.columns rc
                                    ON sed.referenced_id = rc.object_id
                                   AND sed.referenced_minor_id = rc.column_id
                                WHERE sed.referencing_id = chk.object_id
                                  AND sed.referenced_id = chk.parent_object_id
                                  AND sed.referenced_minor_id > 0
                                  AND (rc.collation_name IS NOT NULL OR rc.system_type_id IN (35, 99, 167, 175, 231, 239))
                            ) OR EXISTS (
                                SELECT 1
                                FROM sys.columns tc
                                WHERE tc.object_id = chk.parent_object_id
                                  AND (tc.collation_name IS NOT NULL OR tc.system_type_id IN (35, 99, 167, 175, 231, 239))
                                  AND CHARINDEX(N'[' + REPLACE(tc.name, N']', N']]') + N']', ISNULL(chk.definition, N'')) > 0
                            ) THEN 1 ELSE 0 END AS BIT) AS references_character_column
                        ) chk_dep
                        WHERE t.is_ms_shipped = 0
                          AND (
                              chk_dep.references_character_column = 1
                              OR CHARINDEX(N'''', ISNULL(chk.definition, N'')) > 0
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%CHAR%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%TEXT%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%SYSNAME%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%CONCAT%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%SUBSTRING%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%TRIM%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%UPPER%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%LOWER%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%REPLACE%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%LEFT%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%RIGHT%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%LEN%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%FORMAT%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%DATENAME%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%STR%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%SOUNDEX%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%DIFFERENCE%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%PATINDEX%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%QUOTENAME%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%REPLICATE%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%REVERSE%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%SPACE%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%STUFF%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%TRANSLATE%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%UNICODE%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%ASCII%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%LIKE%'
                              OR UPPER(ISNULL(chk.definition, N'')) LIKE N'%DATABASE_DEFAULT%'
                          );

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
                          AND c.collation_name IS NOT NULL;";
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
                    await connection.OpenAsync(cancellationToken);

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
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to inspect column collation scope for {databaseName}.", ex);
                throw;
            }

            return (0, 0);
        }

        public virtual async Task<PreflightReport> PreflightCheckAsync(string databaseName, string backupDirectory = "", string targetCollation = "", CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var report = new PreflightReport
            {
                DatabaseName = databaseName,
                TargetCollation = targetCollation?.Trim() ?? string.Empty
            };

            if (!string.IsNullOrWhiteSpace(backupDirectory))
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

            if (!string.IsNullOrEmpty(targetCollation))
            {
                try
                {
                    ValidateCollationFormat(targetCollation);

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
                        if (!cachedCollations.Contains(targetCollation))
                        {
                            report.ValidationErrors.Add($"Target collation '{targetCollation}' is not supported by SQL Server.");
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

            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, cancellationToken);

                    var batchedQuery = BuildPreflightQuery(databaseName);

                    using (var command = new SqlCommand(batchedQuery, connection))
                    {
                        command.Parameters.AddWithValue("@DbName", databaseName);
                        command.Parameters.AddWithValue("@TargetCollation", targetCollation?.Trim() ?? string.Empty);
                        using (var reader = await ExecutePreflightReaderAsync(command, cancellationToken))
                        {
                            // 1. Database Permissions
                            var permissions = new List<string>();
                            while (await reader.ReadAsync(cancellationToken))
                            {
                                permissions.Add(reader.GetString(0));
                            }
                            EvaluatePermissions(permissions, report);

                            // 2. Active User Sessions
                            if (await reader.NextResultAsync(cancellationToken))
                            {
                                while (await reader.ReadAsync(cancellationToken))
                                {
                                    report.ActiveSessions.Add(new ActiveSessionInfo
                                    {
                                        SessionId = Convert.ToInt16(reader.GetValue(0), CultureInfo.InvariantCulture),
                                        LoginName = !reader.IsDBNull(1) ? reader.GetString(1) : string.Empty,
                                        HostName = !reader.IsDBNull(2) ? reader.GetString(2) : string.Empty,
                                        ProgramName = !reader.IsDBNull(3) ? reader.GetString(3) : string.Empty,
                                        Status = !reader.IsDBNull(4) ? reader.GetString(4) : string.Empty
                                    });
                                }
                            }

                            var moduleCandidates = new List<SqlModuleDependencyCandidate>();
                            var computedColumnCandidates = new List<ComputedColumnDependencyCandidate>();
                            var checkConstraintCandidates = new List<CheckConstraintDependencyCandidate>();

                            // 3a. Collation-dependent schema-bound modules and table-valued functions
                            if (await reader.NextResultAsync(cancellationToken))
                            {
                                while (await reader.ReadAsync(cancellationToken))
                                {
                                    moduleCandidates.Add(new SqlModuleDependencyCandidate
                                    {
                                        SchemaName = !reader.IsDBNull(0) ? reader.GetString(0) : "dbo",
                                        ObjectName = !reader.IsDBNull(1) ? reader.GetString(1) : string.Empty,
                                        ObjectTypeCode = reader.FieldCount > 2 && !reader.IsDBNull(2) ? reader.GetString(2) : string.Empty,
                                        ObjectTypeDesc = reader.FieldCount > 3 && !reader.IsDBNull(3) ? reader.GetString(3) : string.Empty,
                                        IsSchemaBound = reader.FieldCount > 4 && !reader.IsDBNull(4) && Convert.ToBoolean(reader.GetValue(4), CultureInfo.InvariantCulture),
                                        UsesDatabaseCollation = reader.FieldCount > 5 && !reader.IsDBNull(5) && Convert.ToBoolean(reader.GetValue(5), CultureInfo.InvariantCulture),
                                        HasCharacterColumns = reader.FieldCount > 6 && !reader.IsDBNull(6) && Convert.ToBoolean(reader.GetValue(6), CultureInfo.InvariantCulture),
                                        HasCharacterParameters = reader.FieldCount > 7 && !reader.IsDBNull(7) && Convert.ToBoolean(reader.GetValue(7), CultureInfo.InvariantCulture),
                                        HasCharacterDependencies = reader.FieldCount > 8 && !reader.IsDBNull(8) && Convert.ToBoolean(reader.GetValue(8), CultureInfo.InvariantCulture),
                                        Definition = reader.FieldCount > 9 && !reader.IsDBNull(9) ? reader.GetString(9) : string.Empty
                                    });
                                }
                            }

                            // 3b. Collation-dependent computed columns
                            if (await reader.NextResultAsync(cancellationToken))
                            {
                                while (await reader.ReadAsync(cancellationToken))
                                {
                                    computedColumnCandidates.Add(new ComputedColumnDependencyCandidate
                                    {
                                        SchemaName = !reader.IsDBNull(0) ? reader.GetString(0) : "dbo",
                                        TableName = !reader.IsDBNull(1) ? reader.GetString(1) : string.Empty,
                                        ColumnName = !reader.IsDBNull(2) ? reader.GetString(2) : string.Empty,
                                        Expression = reader.FieldCount > 3 && !reader.IsDBNull(3) ? reader.GetString(3) : string.Empty,
                                        CollationName = reader.FieldCount > 4 && !reader.IsDBNull(4) ? reader.GetString(4) : null,
                                        ReferencesCharacterColumn = reader.FieldCount > 5 && !reader.IsDBNull(5) && Convert.ToBoolean(reader.GetValue(5), CultureInfo.InvariantCulture)
                                    });
                                }
                            }

                            // 3c. Collation-dependent check constraints (foreign keys are intentionally excluded as non-blocking)
                            if (await reader.NextResultAsync(cancellationToken))
                            {
                                while (await reader.ReadAsync(cancellationToken))
                                {
                                    checkConstraintCandidates.Add(new CheckConstraintDependencyCandidate
                                    {
                                        SchemaName = !reader.IsDBNull(0) ? reader.GetString(0) : "dbo",
                                        TableName = reader.FieldCount > 2 && !reader.IsDBNull(2) ? reader.GetString(2) : string.Empty,
                                        ConstraintName = !reader.IsDBNull(1) ? reader.GetString(1) : string.Empty,
                                        Expression = reader.FieldCount > 3 && !reader.IsDBNull(3) ? reader.GetString(3) : string.Empty,
                                        ReferencesCharacterColumn = reader.FieldCount > 4 && !reader.IsDBNull(4) && Convert.ToBoolean(reader.GetValue(4), CultureInfo.InvariantCulture)
                                    });
                                }
                            }

                            EvaluateSchemaDependencies(report, moduleCandidates, computedColumnCandidates, checkConstraintCandidates);

                            // 4. Target database collation
                            if (await reader.NextResultAsync(cancellationToken))
                            {
                                if (await reader.ReadAsync(cancellationToken))
                                {
                                    string currentCollation = !reader.IsDBNull(0) ? reader.GetString(0) : string.Empty;
                                    EvaluateCollation(databaseName, currentCollation, targetCollation, report);
                                }
                            }

                            // 5. User table character column collation audit
                            if (await reader.NextResultAsync(cancellationToken))
                            {
                                if (await reader.ReadAsync(cancellationToken))
                                {
                                    int userColumnCount = !reader.IsDBNull(0) ? Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture) : 0;
                                    int retainedColumnCount = !reader.IsDBNull(1) ? Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture) : 0;
                                    EvaluateColumnCollationCounts(userColumnCount, retainedColumnCount, targetCollation, report);
                                }
                            }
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
            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    AttachProgressHandler(connection, progress);
                    await OpenConnectionAsync(connection, cancellationToken);
                    await ExecuteNonQueryAsync(connection, "USE [master];", 3600, cancellationToken);
                    await SetDatabaseUserModeAsync(connection, databaseName, "SINGLE_USER", cancellationToken);
                    var restoreQuery = $"RESTORE DATABASE [{safeDbName}] FROM DISK = @BackupFile WITH REPLACE, STATS = 10;";
                    await ExecuteNonQueryAsync(connection, restoreQuery, 3600, cancellationToken, new SqlParameter("@BackupFile", backupFile));
                    await SetDatabaseUserModeAsync(connection, databaseName, "MULTI_USER", CancellationToken.None);
                }
                _logger.LogInfo($"Successfully restored {databaseName} from {backupFile}");
            }
            catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInfo($"Restore cancelled for database: {databaseName}");
                try
                {
                    await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                }
                catch (Exception resetEx)
                {
                    _logger.LogError($"Emergency MULTI_USER reset failed following restore cancellation on {databaseName}", resetEx);
                }
                throw new OperationCanceledException($"Restore cancelled for database: {databaseName}", ex, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo($"Restore cancelled for database: {databaseName}");
                try
                {
                    await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                }
                catch (Exception resetEx)
                {
                    _logger.LogError($"Emergency MULTI_USER reset failed following restore cancellation on {databaseName}", resetEx);
                }
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Restore failed for database: {databaseName} from {backupFile}", ex);
                // Attempt emergency MULTI_USER reset if batch execution failed
                try
                {
                    await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                }
                catch (Exception resetEx)
                {
                    _logger.LogError($"Emergency MULTI_USER reset failed following restore error on {databaseName}", resetEx);
                    throw new AggregateException(
                        $"Failed to restore database '{databaseName}' ({ex.Message}) and emergency MULTI_USER reset failed: {resetEx.Message}",
                        ex, resetEx);
                }
                throw;
            }
        }

        public virtual async Task AlterCollationAsync(string databaseName, string newCollation, CancellationToken cancellationToken = default)
        {
            ValidateCollationFormat(newCollation);

            var safeDbName = EscapeIdentifier(databaseName);

            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, cancellationToken);
                    await SetDatabaseUserModeAsync(connection, databaseName, "SINGLE_USER", cancellationToken);
                    var query = $"ALTER DATABASE [{safeDbName}] COLLATE {newCollation};";
                    await ExecuteNonQueryAsync(connection, query, 3600, cancellationToken);
                    await SetDatabaseUserModeAsync(connection, databaseName, "MULTI_USER", CancellationToken.None);
                }
                _logger.LogInfo($"Successfully changed collation of {databaseName} to {newCollation}");
            }
            catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInfo($"Collation alteration cancelled for database: {databaseName}");
                try
                {
                    await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                }
                catch (Exception resetEx)
                {
                    _logger.LogError($"Emergency MULTI_USER reset failed following collation cancellation on {databaseName}", resetEx);
                }
                throw new OperationCanceledException($"Collation alteration cancelled for database: {databaseName}", ex, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInfo($"Collation alteration cancelled for database: {databaseName}");
                try
                {
                    await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                }
                catch (Exception resetEx)
                {
                    _logger.LogError($"Emergency MULTI_USER reset failed following collation cancellation on {databaseName}", resetEx);
                }
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to alter collation for database: {databaseName}", ex);
                // Attempt to put it back to multi-user if it failed mid-way
                try
                {
                    await TrySetMultiUserAsync(databaseName, CancellationToken.None);
                }
                catch (Exception resetEx)
                {
                    _logger.LogError($"Emergency MULTI_USER reset failed following collation error on {databaseName}", resetEx);
                    throw new AggregateException(
                        $"Failed to alter collation for database '{databaseName}' ({ex.Message}) and emergency MULTI_USER reset failed: {resetEx.Message}",
                        ex, resetEx);
                }
                throw;
            }
        }

        public virtual async Task TrySetMultiUserAsync(string databaseName, CancellationToken cancellationToken = default)
        {
            try
            {
                using (var connection = new SqlConnection(_connectionString))
                {
                    await OpenConnectionAsync(connection, CancellationToken.None);
                    await SetDatabaseUserModeAsync(connection, databaseName, "MULTI_USER", CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                 _logger.LogError($"Failed emergency MULTI_USER reset for database: {databaseName}", ex);
                 throw;
            }
        }

        private static string EscapeIdentifier(string identifier)
        {
            return identifier.Replace("]", "]]");
        }

        internal Func<SqlCommand, CancellationToken, Task<int>>? NonQueryCommandExecutor { get; set; }

        protected internal virtual async Task<DbDataReader> ExecutePreflightReaderAsync(
            SqlCommand command,
            CancellationToken cancellationToken = default)
        {
            return await command.ExecuteReaderAsync(cancellationToken);
        }

        protected internal virtual Task OpenConnectionAsync(
            SqlConnection connection,
            CancellationToken cancellationToken = default)
        {
            return connection.OpenAsync(cancellationToken);
        }

        protected virtual Task<int> ExecuteCommandNonQueryAsync(SqlCommand command, CancellationToken cancellationToken)
        {
            return command.ExecuteNonQueryAsync(cancellationToken);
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

                    return await ExecuteCommandNonQueryAsync(command, cancellationToken);
                }
                catch (SqlException ex) when (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException("SQL command execution was cancelled.", ex, cancellationToken);
                }
            }
        }

        protected internal virtual async Task SetDatabaseUserModeAsync(
            SqlConnection connection,
            string databaseName,
            string mode,
            CancellationToken cancellationToken = default)
        {
            var safeDbName = EscapeIdentifier(databaseName);
            bool isSingleUser = string.Equals(mode, "SINGLE_USER", StringComparison.OrdinalIgnoreCase);
            string query = isSingleUser
                ? $"ALTER DATABASE [{safeDbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;"
                : $"ALTER DATABASE [{safeDbName}] SET MULTI_USER;";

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
