using CollationModifier.Exceptions;
using CollationModifier.Models;
using CollationModifier.Services;
using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;

namespace CollationModifier
{
    public enum SqlErrorCategory
    {
        Login,
        Tls,
        Network,
        Timeout,
        Catalog,
        Backup,
        Lock
    }

    public sealed class SqlErrorGuidance
    {
        public int ErrorNumber { get; }
        public SqlErrorCategory Category { get; }
        public string ShortCause { get; }
        public string Summary { get; }
        public IReadOnlyList<string> RecoverySteps { get; }

        public SqlErrorGuidance(
            int errorNumber,
            SqlErrorCategory category,
            string shortCause,
            string summary,
            IReadOnlyList<string> recoverySteps)
        {
            ErrorNumber = errorNumber;
            Category = category;
            ShortCause = shortCause ?? throw new ArgumentNullException(nameof(shortCause));
            Summary = summary ?? throw new ArgumentNullException(nameof(summary));
            RecoverySteps = recoverySteps ?? Array.Empty<string>();
        }
    }

    public sealed class ErrorDetailsContent
    {
        public string Summary { get; }
        public IReadOnlyList<string> RecoverySteps { get; }
        public string TechnicalDetails { get; }
        public SqlErrorCategory? Category { get; }
        public int? SqlErrorNumber { get; }

        public bool HasRecoverySteps => RecoverySteps.Count > 0;
        public bool HasTechnicalDetails => !string.IsNullOrWhiteSpace(TechnicalDetails);

        public ErrorDetailsContent(
            string summary,
            IEnumerable<string>? recoverySteps = null,
            string? technicalDetails = null,
            SqlErrorCategory? category = null,
            int? sqlErrorNumber = null)
        {
            string safeSummary = GlobalExceptionHandler.SanitizeExceptionMessage(summary ?? string.Empty).Trim();
            Summary = string.IsNullOrWhiteSpace(safeSummary)
                ? "An unexpected error occurred."
                : safeSummary;

            var cleanedSteps = new List<string>();
            if (recoverySteps != null)
            {
                foreach (var step in recoverySteps)
                {
                    string safeStep = GlobalExceptionHandler.SanitizeExceptionMessage(step ?? string.Empty).Trim();
                    if (!string.IsNullOrWhiteSpace(safeStep))
                    {
                        cleanedSteps.Add(safeStep);
                    }
                }
            }
            RecoverySteps = cleanedSteps;

            TechnicalDetails = string.IsNullOrWhiteSpace(technicalDetails)
                ? string.Empty
                : GlobalExceptionHandler.SanitizeExceptionMessage(technicalDetails).TrimEnd();

            Category = category;
            SqlErrorNumber = sqlErrorNumber;
        }

        public string FormatForClipboard(bool includeTechnicalDetails)
        {
            return ErrorFormattingHelper.BuildClipboardText(this, includeTechnicalDetails);
        }
    }

    public static class ErrorFormattingHelper
    {
        private static readonly IReadOnlyList<string> DefaultConnectionRecoverySteps = new[]
        {
            "Verify the Server Name and instance format (for example, HOSTNAME or HOSTNAME\\INSTANCENAME).",
            "Confirm the SQL Server service is running and reachable over your network.",
            "Check your authentication mode and credentials, or expand Technical Details below for diagnostic trace information."
        };

        private static readonly IReadOnlyList<string> DefaultCatalogRecoverySteps = new[]
        {
            "Verify the SQL Server connection is active and responsive.",
            "Confirm your login has permission to query sys.databases and target database metadata.",
            "Click Refresh to reload the database catalog, or expand Technical Details below for diagnostic trace information."
        };

        private static readonly IReadOnlyList<string> DefaultProcessRecoverySteps = new[]
        {
            "Review the error summary above and verify no external applications are holding locks on the target database.",
            "Run Pre-flight Check to confirm permissions, backup folder access on the server host, and zero blocking dependencies.",
            "Expand Technical Details below or open the application log file for full diagnostic output."
        };

        private static readonly IReadOnlyDictionary<int, SqlErrorGuidance> MappedSqlErrors =
            new Dictionary<int, SqlErrorGuidance>
            {
                [18456] = new SqlErrorGuidance(
                    18456,
                    SqlErrorCategory.Login,
                    "Authentication failed for the specified SQL Server login (SQL Error 18456).",
                    "SQL Server rejected the login credentials (SQL Error 18456). The username, password, or authentication mode is not authorized on this server instance.",
                    new[]
                    {
                        "Verify the Authentication Type (Windows Authentication vs. SQL Server Authentication) matches how your login is configured.",
                        "Re-enter the username and password and confirm the SQL login is enabled and not locked out.",
                        "Ask a SQL Server administrator to confirm the login has CONNECT SQL permission on the target instance."
                    }),

                [-2146893019] = new SqlErrorGuidance(
                    -2146893019,
                    SqlErrorCategory.Tls,
                    "TLS certificate validation failed because the server certificate chain is not trusted (SQL Error -2146893019).",
                    "Encrypted connection setup failed because the SQL Server TLS/SSL certificate was issued by an untrusted certificate authority (SQL Error -2146893019).",
                    new[]
                    {
                        "Connect using the exact fully qualified domain name (FQDN) listed on the SQL Server TLS certificate.",
                        "Install the issuing root or intermediate CA certificate into this machine's Trusted Root Certification Authorities store.",
                        "In trusted non-production environments using a self-signed certificate, verify the server identity before enabling certificate trust."
                    }),

                [2] = new SqlErrorGuidance(
                    2,
                    SqlErrorCategory.Network,
                    "Cannot reach the SQL Server instance—server or named pipe not found (SQL Error 2).",
                    "Could not establish a connection to SQL Server because the server or instance could not be found (SQL Error 2).",
                    new[]
                    {
                        "Check the Server Name format (for example, HOSTNAME, HOSTNAME\\INSTANCENAME, or HOSTNAME,1433) for typos.",
                        "Verify the SQL Server service (and SQL Server Browser service for named instances) is running on the host.",
                        "Confirm TCP/IP is enabled in SQL Server Configuration Manager and firewall rules allow traffic on port 1433."
                    }),

                [26] = new SqlErrorGuidance(
                    26,
                    SqlErrorCategory.Network,
                    "Cannot locate the specified SQL Server named instance via SQL Server Browser (SQL Error 26).",
                    "SQL Server Browser could not locate the requested named instance on the target host (SQL Error 26).",
                    new[]
                    {
                        "Verify the named instance spelling (HOSTNAME\\INSTANCENAME) or connect directly using HOSTNAME,PORT.",
                        "Ensure the SQL Server Browser service is running on the SQL Server machine.",
                        "Confirm UDP port 1434 and the instance TCP port are allowed through host and network firewalls."
                    }),

                [40] = new SqlErrorGuidance(
                    40,
                    SqlErrorCategory.Network,
                    "Could not open a network connection to SQL Server (SQL Error 40).",
                    "Could not open a TCP/IP or named pipes connection to the SQL Server instance (SQL Error 40).",
                    new[]
                    {
                        "Check the Server Name and confirm remote connections are enabled on the SQL Server instance.",
                        "Verify TCP/IP is enabled in SQL Server Network Configuration and the SQL Server service is running.",
                        "Confirm firewall rules permit inbound connections to SQL Server (default TCP port 1433)."
                    }),

                [53] = new SqlErrorGuidance(
                    53,
                    SqlErrorCategory.Network,
                    "Network path to the SQL Server host was not found (SQL Error 53).",
                    "The network path to the SQL Server host could not be resolved or reached (SQL Error 53).",
                    new[]
                    {
                        "Verify the server hostname or IP address is spelled correctly and resolves via DNS.",
                        "Confirm VPN or corporate network connectivity to the subnet hosting SQL Server.",
                        "Verify the target machine is powered on, SQL Server is running, and port 1433 is reachable."
                    }),

                [-2] = new SqlErrorGuidance(
                    -2,
                    SqlErrorCategory.Timeout,
                    "SQL Server connection or command timed out before completing (SQL Error -2).",
                    "The operation timed out while waiting for SQL Server to respond (SQL Error -2). Network latency, heavy server load, or blocking locks prevented completion within the timeout window.",
                    new[]
                    {
                        "Verify network connectivity and VPN stability between this machine and the SQL Server host.",
                        "Check SQL Server CPU, disk I/O, and active blocking sessions (sys.dm_exec_requests) on the target instance.",
                        "Close competing heavy queries or open transactions and retry when server load subsides."
                    }),

                [4060] = new SqlErrorGuidance(
                    4060,
                    SqlErrorCategory.Catalog,
                    "Cannot open the requested database for this login (SQL Error 4060).",
                    "SQL Server rejected access to the requested database or default database because it is offline, missing, or inaccessible to the current login (SQL Error 4060).",
                    new[]
                    {
                        "Confirm the target database exists and is ONLINE in sys.databases (not OFFLINE, RESTORING, or RECOVERY_PENDING).",
                        "Verify your login is mapped to an active user in the database with CONNECT permission.",
                        "If your login's default database was dropped or taken offline, ask an administrator to set the login's default database to master."
                    }),

                [916] = new SqlErrorGuidance(
                    916,
                    SqlErrorCategory.Catalog,
                    "Current login does not have permission to access the target database (SQL Error 916).",
                    "The server principal is not able to access the database under the current security context (SQL Error 916).",
                    new[]
                    {
                        "Grant a database user mapping and CONNECT permission for your login on the target database.",
                        "If loading the server catalog, verify VIEW ANY DATABASE permission is not explicitly DENIED.",
                        "Reconnect using an account with db_owner or sysadmin privileges on the target database."
                    }),

                [229] = new SqlErrorGuidance(
                    229,
                    SqlErrorCategory.Catalog,
                    "Permission denied on a required database object or system catalog view (SQL Error 229).",
                    "SQL Server denied permission on a system catalog view, object, or metadata query required for this operation (SQL Error 229).",
                    new[]
                    {
                        "Ensure your login has VIEW DATABASE STATE and SELECT access to system catalog metadata on the target database.",
                        "Before changing collation, grant ALTER and BACKUP DATABASE permissions on the target database.",
                        "Check for explicit DENY permissions on your user or role memberships that override granted privileges."
                    }),

                [3201] = new SqlErrorGuidance(
                    3201,
                    SqlErrorCategory.Backup,
                    "SQL Server cannot open or write to the backup file path on the server host (SQL Error 3201).",
                    "SQL Server could not open the target backup device on the server host filesystem (SQL Error 3201). Remember that the Backup Directory path is evaluated on the SQL Server machine, not this client.",
                    new[]
                    {
                        "Verify the Backup Directory exists on the SQL Server host filesystem (not your local client machine).",
                        "Grant the SQL Server service account Read and Write permissions on that server folder.",
                        "Confirm the backup path is a local server drive or accessible UNC share and is not locked by another process."
                    }),

                [3013] = new SqlErrorGuidance(
                    3013,
                    SqlErrorCategory.Backup,
                    "Database backup or restore terminated abnormally on SQL Server (SQL Error 3013).",
                    "SQL Server aborted the BACKUP DATABASE or RESTORE DATABASE operation abnormally (SQL Error 3013), typically due to insufficient server disk space, I/O errors, or path permission failures.",
                    new[]
                    {
                        "Verify sufficient free disk space exists on the SQL Server volume hosting the Backup Directory and database files.",
                        "Confirm the Backup Directory exists on the SQL Server host and the SQL Server service account has Write access.",
                        "Expand Technical Details below or check the SQL Server Error Log for the underlying operating system I/O error."
                    }),

                [5030] = new SqlErrorGuidance(
                    5030,
                    SqlErrorCategory.Lock,
                    "Database could not be exclusively locked to change collation (SQL Error 5030).",
                    "SQL Server could not acquire an exclusive database lock to perform the collation change because another session is actively connected to the database (SQL Error 5030).",
                    new[]
                    {
                        "Click 'Run Pre-flight Check' to list active user sessions holding connections to the target database.",
                        "Stop application pools, background workers, SSMS query tabs, or monitoring tools connected to this database.",
                        "Disconnect remaining user sessions and retry once zero external connections are active."
                    }),

                [5070] = new SqlErrorGuidance(
                    5070,
                    SqlErrorCategory.Lock,
                    "Database state cannot be changed while other users or locks are active (SQL Error 5070).",
                    "Database state transition (SINGLE_USER / MULTI_USER) was blocked because another process is holding incompatible locks on the database (SQL Error 5070).",
                    new[]
                    {
                        "Run Pre-flight Check or query sys.dm_exec_sessions to identify sessions connected to the target database.",
                        "Close SSMS Object Explorer connections, open transactions, or background services accessing the database.",
                        "If the database is stuck in SINGLE_USER mode, close the session holding the single connection and set the database to MULTI_USER."
                    }),

                [3702] = new SqlErrorGuidance(
                    3702,
                    SqlErrorCategory.Lock,
                    "Operation blocked because the database is currently in use (SQL Error 3702).",
                    "SQL Server could not complete the database state or restore operation because the database is currently in use by an active session (SQL Error 3702).",
                    new[]
                    {
                        "Identify and close all active client applications, SSMS tabs, and background jobs connected to the database.",
                        "Ensure external administrative tools are connected to 'master' rather than the target database.",
                        "Run Pre-flight Check to verify zero active user sessions remain before retrying."
                    }),

                [5075] = new SqlErrorGuidance(
                    5075,
                    SqlErrorCategory.Lock,
                    "Schema-bound or collation-dependent objects block changing the database collation (SQL Error 5075).",
                    "SQL Server blocked the collation change because one or more database objects (computed columns, check constraints, functions, or schema-bound views) depend on the current database collation (SQL Error 5075).",
                    new[]
                    {
                        "Click 'Run Pre-flight Check' to inspect the Schema Dependencies list blocking this database.",
                        "Script out and temporarily drop the dependent computed columns, check constraints, or schema-bound views/functions.",
                        "Re-run the collation change after removing the blocking dependencies, then recreate the scripted objects."
                    })
            };

        public static bool TryClassifySqlException(Exception? ex, out SqlErrorGuidance? guidance)
        {
            guidance = null;
            if (ex == null)
            {
                return false;
            }

            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            var queue = new Queue<Exception>();
            queue.Enqueue(ex);

            SqlErrorGuidance? fallbackWrapperGuidance = null;

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (!visited.Add(current))
                {
                    continue;
                }

                if (current is SqlException sqlEx)
                {
                    if (TryMatchSqlExceptionNode(sqlEx, out var matched, out var wrapperCandidate, out string? matchedServer))
                    {
                        guidance = WithServerContext(matched!, matchedServer);
                        return true;
                    }

                    if (fallbackWrapperGuidance == null && wrapperCandidate != null)
                    {
                        fallbackWrapperGuidance = WithServerContext(wrapperCandidate, matchedServer);
                    }
                }

                if (current is AggregateException aggEx)
                {
                    foreach (var inner in aggEx.InnerExceptions)
                    {
                        if (inner != null)
                        {
                            queue.Enqueue(inner);
                        }
                    }
                }
                else if (current.InnerException != null)
                {
                    queue.Enqueue(current.InnerException);
                }
            }

            if (fallbackWrapperGuidance != null)
            {
                guidance = fallbackWrapperGuidance;
                return true;
            }

            return false;
        }

        private static SqlErrorGuidance WithServerContext(SqlErrorGuidance template, string? rawServer)
        {
            if (string.IsNullOrWhiteSpace(rawServer))
            {
                return template;
            }

            string sanitized = GlobalExceptionHandler.SanitizeExceptionMessage(rawServer.Trim());
            int semicolonIndex = sanitized.IndexOf(';');
            if (semicolonIndex >= 0)
            {
                sanitized = sanitized.Substring(0, semicolonIndex).Trim();
            }

            string safeServer = PreflightReport.NormalizeSingleLine(sanitized, 128).Trim('\'', '"');
            if (string.IsNullOrWhiteSpace(safeServer) || safeServer.Contains("********", StringComparison.Ordinal))
            {
                return template;
            }

            string summaryWithServer = template.ErrorNumber == 18456
                ? $"SQL Server rejected the login credentials on {safeServer} (SQL Error 18456). The username, password, or authentication mode is not authorized on this server instance."
                : $"{template.Summary} (Server: {safeServer})";

            return new SqlErrorGuidance(
                template.ErrorNumber,
                template.Category,
                template.ShortCause,
                summaryWithServer,
                template.RecoverySteps);
        }

        private static bool TryMatchSqlExceptionNode(
            SqlException sqlEx,
            out SqlErrorGuidance? primaryMatch,
            out SqlErrorGuidance? wrapperMatch,
            out string? serverName)
        {
            primaryMatch = null;
            wrapperMatch = null;
            serverName = !string.IsNullOrWhiteSpace(sqlEx.Server) ? sqlEx.Server : null;

            if (sqlEx.Errors != null)
            {
                foreach (SqlError error in sqlEx.Errors)
                {
                    if (error == null)
                    {
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(serverName) && !string.IsNullOrWhiteSpace(error.Server))
                    {
                        serverName = error.Server;
                    }

                    if (MappedSqlErrors.TryGetValue(error.Number, out var mapped))
                    {
                        // Error 3013 ("BACKUP/RESTORE terminating abnormally") often accompanies specific root-cause error 3201
                        if (error.Number == 3013)
                        {
                            wrapperMatch ??= mapped;
                            continue;
                        }

                        if (!string.IsNullOrWhiteSpace(error.Server))
                        {
                            serverName = error.Server;
                        }

                        primaryMatch = mapped;
                        return true;
                    }
                }
            }

            if (MappedSqlErrors.TryGetValue(sqlEx.Number, out var directMapped))
            {
                if (sqlEx.Number == 3013)
                {
                    wrapperMatch ??= directMapped;
                }
                else
                {
                    primaryMatch = directMapped;
                    return true;
                }
            }

            // Inspect Win32Exception children beneath SqlException (e.g. SEC_E_UNTRUSTED_ROOT -2146893019 or Win32 network codes)
            var innerVisited = new HashSet<Exception>(ReferenceEqualityComparer.Instance) { sqlEx };
            var inner = sqlEx.InnerException;
            while (inner != null && innerVisited.Add(inner))
            {
                if (inner is Win32Exception win32Ex)
                {
                    if (MappedSqlErrors.TryGetValue(win32Ex.NativeErrorCode, out var nativeMapped))
                    {
                        primaryMatch = nativeMapped;
                        return true;
                    }

                    if (MappedSqlErrors.TryGetValue(win32Ex.HResult, out var hresultMapped))
                    {
                        primaryMatch = hresultMapped;
                        return true;
                    }
                }

                inner = inner.InnerException;
            }

            return false;
        }

        public static string BuildClipboardText(ErrorDetailsContent? content, bool includeTechnicalDetails)
        {
            if (content == null)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();
            sb.AppendLine(GlobalExceptionHandler.SanitizeExceptionMessage(content.Summary));

            if (content.HasRecoverySteps)
            {
                sb.AppendLine();
                sb.AppendLine("Recommended actions:");
                for (int i = 0; i < content.RecoverySteps.Count; i++)
                {
                    sb.AppendLine($"{i + 1}. {GlobalExceptionHandler.SanitizeExceptionMessage(content.RecoverySteps[i])}");
                }
            }

            if (includeTechnicalDetails && content.HasTechnicalDetails)
            {
                sb.AppendLine();
                sb.AppendLine("Technical details (sanitized stack trace):");
                sb.AppendLine(GlobalExceptionHandler.SanitizeExceptionMessage(content.TechnicalDetails));
            }

            return GlobalExceptionHandler.SanitizeExceptionMessage(sb.ToString().TrimEnd());
        }

        public static ErrorDetailsContent BuildConnectionErrorContent(Exception ex)
        {
            string detailed = GetDetailedErrorText(ex);
            if (TryClassifySqlException(ex, out var guidance) && guidance != null)
            {
                return new ErrorDetailsContent(
                    guidance.Summary,
                    guidance.RecoverySteps,
                    detailed,
                    guidance.Category,
                    guidance.ErrorNumber);
            }

            return new ErrorDetailsContent(
                $"Could not connect to the SQL Server instance: {GetSafeErrorMessage(ex)}",
                DefaultConnectionRecoverySteps,
                detailed);
        }

        public static ErrorDetailsContent BuildLoadDatabasesErrorContent(Exception ex)
        {
            string detailed = GetDetailedErrorText(ex);
            if (TryClassifySqlException(ex, out var guidance) && guidance != null)
            {
                return new ErrorDetailsContent(
                    $"Failed to load the database catalog. {guidance.Summary}",
                    guidance.RecoverySteps,
                    detailed,
                    guidance.Category,
                    guidance.ErrorNumber);
            }

            return new ErrorDetailsContent(
                $"Failed to load databases from the SQL Server instance: {GetSafeErrorMessage(ex)}",
                DefaultCatalogRecoverySteps,
                detailed);
        }

        public static ErrorDetailsContent BuildPreflightBlockedContent(PreflightReport? report, string? precomputedDiagnosticSummary = null)
        {
            if (report == null)
            {
                return new ErrorDetailsContent(
                    "Pre-flight validation found blocking conditions.",
                    new[]
                    {
                        "Resolve the blocking conditions listed in the Pre-flight Readiness card and re-run Pre-flight Check."
                    },
                    technicalDetails: string.Empty);
            }

            var steps = BuildPreflightRecoverySteps(report);
            string rawSummary = !string.IsNullOrWhiteSpace(precomputedDiagnosticSummary)
                ? precomputedDiagnosticSummary
                : report.GetDiagnosticSummary();
            string summary = GlobalExceptionHandler.SanitizeExceptionMessage(rawSummary).TrimEnd();
            return new ErrorDetailsContent(summary, steps, technicalDetails: string.Empty);
        }

        public static ErrorDetailsContent BuildPreflightErrorContent(Exception ex)
        {
            if (ex is PreflightValidationException preflightEx)
            {
                if (preflightEx.Report != null)
                {
                    return BuildPreflightBlockedContent(preflightEx.Report, preflightEx.DiagnosticSummary);
                }

                return new ErrorDetailsContent(
                    GetDetailedErrorText(preflightEx),
                    new[]
                    {
                        "Review and resolve the pre-flight validation blockers, then run Pre-flight Check again."
                    },
                    technicalDetails: string.Empty);
            }

            string detailed = GetDetailedErrorText(ex);
            if (TryClassifySqlException(ex, out var guidance) && guidance != null)
            {
                return new ErrorDetailsContent(
                    $"Pre-flight check failed. {guidance.Summary}",
                    guidance.RecoverySteps,
                    detailed,
                    guidance.Category,
                    guidance.ErrorNumber);
            }

            return new ErrorDetailsContent(
                $"Pre-flight check encountered an error: {GetSafeErrorMessage(ex)}",
                DefaultCatalogRecoverySteps,
                detailed);
        }

        public static ErrorDetailsContent BuildProcessErrorContent(Exception ex, string? backupFile, Exception? restoreEx = null)
        {
            bool isSingleUserLocked = IsSingleUserLockState(ex) || IsSingleUserLockState(restoreEx);

            if (ex is PreflightValidationException preflightEx && backupFile == null && restoreEx == null)
            {
                var blockedContent = BuildPreflightErrorContent(preflightEx);
                if (!isSingleUserLocked)
                {
                    return blockedContent;
                }

                var lockedSteps = new List<string>(blockedContent.RecoverySteps)
                {
                    "WARNING: Verify the database is returned to MULTI_USER mode before allowing client connections."
                };
                return new ErrorDetailsContent(
                    $"{blockedContent.Summary}\n\nWARNING: Database remains locked in SINGLE_USER mode.",
                    lockedSteps,
                    technicalDetails: string.Empty);
            }

            TryClassifySqlException(ex, out var primaryGuidance);
            TryClassifySqlException(restoreEx, out var restoreGuidance);

            string primaryExplanation = primaryGuidance != null
                ? primaryGuidance.Summary
                : GetSafeErrorMessage(ex);

            string summary;
            if (backupFile != null)
            {
                if (restoreEx != null)
                {
                    string restoreExplanation = restoreGuidance != null
                        ? restoreGuidance.Summary
                        : GetSafeErrorMessage(restoreEx);
                    string lockNotice = isSingleUserLocked ? " WARNING: Database remains locked in SINGLE_USER mode." : string.Empty;
                    summary = $"Collation change failed: {primaryExplanation} CRITICAL: Automatic restore from backup also failed: {restoreExplanation}.{lockNotice}";
                }
                else if (isSingleUserLocked)
                {
                    summary = $"Collation change failed: {primaryExplanation} WARNING: Database remains locked in SINGLE_USER mode.";
                }
                else
                {
                    summary = $"Collation change failed: {primaryExplanation} Database was restored to MULTI_USER mode successfully.";
                }
            }
            else
            {
                string lockNotice = isSingleUserLocked ? " WARNING: Database remains locked in SINGLE_USER mode." : string.Empty;
                summary = $"Process failed before backup: {primaryExplanation.TrimEnd('.')}.{lockNotice}";
            }

            var steps = new List<string>();
            var seenSteps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddSteps(IEnumerable<string>? sourceSteps)
            {
                if (sourceSteps == null) return;
                foreach (var s in sourceSteps)
                {
                    if (!string.IsNullOrWhiteSpace(s) && seenSteps.Add(s))
                    {
                        steps.Add(s);
                    }
                }
            }

            if (primaryGuidance != null)
            {
                AddSteps(primaryGuidance.RecoverySteps);
            }

            if (restoreGuidance != null)
            {
                AddSteps(restoreGuidance.RecoverySteps);
            }

            if (isSingleUserLocked)
            {
                AddSteps(new[]
                {
                    "Connect to 'master' as sysadmin, close any session holding the single connection, and run ALTER DATABASE [<DatabaseName>] SET MULTI_USER WITH ROLLBACK IMMEDIATE."
                });
            }

            if (restoreEx != null && backupFile != null)
            {
                AddSteps(new[]
                {
                    $"Inspect backup file '{backupFile}' on the SQL Server host and verify RESTORE permissions and disk health."
                });
            }

            if (steps.Count == 0)
            {
                AddSteps(DefaultProcessRecoverySteps);
            }

            string technicalTrace = BuildProcessTechnicalTrace(ex, backupFile, restoreEx, isSingleUserLocked);
            var effectiveGuidance = primaryGuidance ?? restoreGuidance;

            return new ErrorDetailsContent(
                summary,
                steps,
                technicalTrace,
                effectiveGuidance?.Category,
                effectiveGuidance?.ErrorNumber);
        }

        public static ErrorDetailsContent ParseOrCreateErrorContent(string? errorDetails)
        {
            string sanitized = GlobalExceptionHandler.SanitizeExceptionMessage(errorDetails ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(sanitized))
            {
                return new ErrorDetailsContent("An unexpected error occurred.");
            }

            string normalized = sanitized.Replace("\r\n", "\n");
            const string technicalHeader = "\nTechnical details (sanitized stack trace):\n";
            const string actionsHeader = "\nRecommended actions:\n";

            string guidancePart = normalized;
            string extractedTechnical = string.Empty;
            int techIdx = normalized.IndexOf(technicalHeader, StringComparison.Ordinal);
            if (techIdx >= 0)
            {
                guidancePart = normalized.Substring(0, techIdx).TrimEnd();
                extractedTechnical = normalized.Substring(techIdx + technicalHeader.Length).Trim();
            }

            int actionsIdx = guidancePart.IndexOf(actionsHeader, StringComparison.Ordinal);
            if (actionsIdx >= 0)
            {
                string plainSummary = guidancePart.Substring(0, actionsIdx).Trim();
                string stepsBlock = guidancePart.Substring(actionsIdx + actionsHeader.Length);
                var parsedSteps = new List<string>();
                foreach (string rawStepLine in stepsBlock.Split('\n'))
                {
                    string stepLine = rawStepLine.Trim();
                    if (string.IsNullOrWhiteSpace(stepLine))
                    {
                        continue;
                    }

                    int dotSpace = stepLine.IndexOf(". ", StringComparison.Ordinal);
                    if (dotSpace > 0 && int.TryParse(stepLine.Substring(0, dotSpace), out _))
                    {
                        stepLine = stepLine.Substring(dotSpace + 2).Trim();
                    }

                    if (!string.IsNullOrWhiteSpace(stepLine))
                    {
                        parsedSteps.Add(stepLine);
                    }
                }

                return new ErrorDetailsContent(plainSummary, parsedSteps, extractedTechnical);
            }

            if (!string.IsNullOrEmpty(extractedTechnical))
            {
                return new ErrorDetailsContent(guidancePart, recoverySteps: null, technicalDetails: extractedTechnical);
            }

            bool hasTechnicalMarkers =
                sanitized.Contains("Error Type:", StringComparison.Ordinal) ||
                sanitized.Contains("Stack Trace:", StringComparison.Ordinal) ||
                sanitized.Contains("\n   at ", StringComparison.Ordinal) ||
                sanitized.Contains("\r\n   at ", StringComparison.Ordinal) ||
                sanitized.Contains("=== Primary Error Details ===", StringComparison.Ordinal) ||
                sanitized.Contains("=== Error Details ===", StringComparison.Ordinal);

            if (!hasTechnicalMarkers)
            {
                return new ErrorDetailsContent(sanitized, recoverySteps: null, technicalDetails: string.Empty);
            }

            string extractedSummary = ExtractPlainSummaryFromFormattedDetails(sanitized);
            return new ErrorDetailsContent(
                extractedSummary,
                DefaultProcessRecoverySteps,
                sanitized);
        }

        private static string ExtractPlainSummaryFromFormattedDetails(string sanitizedDetails)
        {
            string[] lines = sanitizedDetails.Replace("\r\n", "\n").Split('\n');
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.StartsWith("Message:", StringComparison.Ordinal))
                {
                    string messageValue = line.Substring("Message:".Length).Trim();
                    if (!string.IsNullOrWhiteSpace(messageValue))
                    {
                        return messageValue;
                    }
                }
            }

            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (!string.IsNullOrWhiteSpace(line) &&
                    !line.StartsWith("===", StringComparison.Ordinal) &&
                    !line.StartsWith("Error Type:", StringComparison.Ordinal) &&
                    !line.StartsWith("Stack Trace:", StringComparison.Ordinal))
                {
                    return line;
                }
            }

            return "An unexpected error occurred during the operation.";
        }

        private static List<string> BuildPreflightRecoverySteps(PreflightReport report)
        {
            var steps = new List<string>();

            if (report.HasValidationErrors)
            {
                steps.Add("Enter a valid target collation and verify the Backup Directory exists on the SQL Server host filesystem.");
            }

            if (report.HasMissingPermissions)
            {
                steps.Add("Reconnect with an account granted ALTER and BACKUP DATABASE permissions on the target database.");
            }

            if (report.HasActiveSessions)
            {
                steps.Add("Close active client applications, background workers, or SSMS tabs connected to the target database.");
            }

            if (report.HasSchemaDependencies)
            {
                steps.Add("Script out and drop schema-bound views, functions, computed columns, or constraints listed in the Pre-flight Readiness card before changing collation.");
            }

            if (steps.Count == 0)
            {
                steps.Add("Resolve the blocking conditions listed above and click 'Run Pre-flight Check' to re-verify readiness.");
            }

            return steps;
        }

        private static string BuildProcessTechnicalTrace(Exception ex, string? backupFile, Exception? restoreEx, bool isSingleUserLocked)
        {
            string detailedPrimary = GetDetailedErrorText(ex);
            if (backupFile != null)
            {
                if (restoreEx != null)
                {
                    string detailedRestore = GetDetailedErrorText(restoreEx);
                    string lockWarning = isSingleUserLocked ? "\n\nWARNING: Database remains locked in SINGLE_USER mode." : string.Empty;
                    return $"=== Primary Error Details ===\n{detailedPrimary}\n\n=== CRITICAL: Auto-restore failed ({GlobalExceptionHandler.SanitizeExceptionMessage(backupFile)}) ===\n{detailedRestore}{lockWarning}".Trim();
                }

                string postBackupNote = isSingleUserLocked
                    ? "WARNING: Database remains locked in SINGLE_USER mode."
                    : $"Database was restored to MULTI_USER mode successfully from backup: {GlobalExceptionHandler.SanitizeExceptionMessage(backupFile)}";
                return $"=== Primary Error Details ===\n{detailedPrimary}\n\n{postBackupNote}".Trim();
            }

            if (isSingleUserLocked)
            {
                return $"{detailedPrimary}\n\nWARNING: Database remains locked in SINGLE_USER mode.".Trim();
            }

            return detailedPrimary;
        }

        public static string GetSafeErrorMessage(Exception? ex)
        {
            if (ex == null) return "An unknown error occurred.";

            string message = GlobalExceptionHandler.SanitizeExceptionMessage(ex.Message);
            if (string.IsNullOrWhiteSpace(message))
            {
                message = ex.GetType().Name;
            }

            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance) { ex };
            AppendSafeInnerMessages(ref message, ex, visited);

            return message;
        }

        private static void AppendSafeInnerMessages(ref string message, Exception current, HashSet<Exception> visited)
        {
            if (current is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    AppendSafeInnerException(ref message, inner, visited);
                }
            }
            else
            {
                AppendSafeInnerException(ref message, current.InnerException, visited);
            }
        }

        private static void AppendSafeInnerException(ref string message, Exception? inner, HashSet<Exception> visited)
        {
            if (inner == null || !visited.Add(inner))
            {
                return;
            }

            string safeInner = GlobalExceptionHandler.SanitizeExceptionMessage(inner.Message);
            if (!string.IsNullOrWhiteSpace(safeInner) &&
                !message.Contains(safeInner, StringComparison.Ordinal))
            {
                message += $" ({safeInner})";
            }

            AppendSafeInnerMessages(ref message, inner, visited);
        }

        public static string GetDetailedErrorText(Exception? ex)
        {
            if (ex == null) return "An unknown error occurred.";

            if (ex is PreflightValidationException preflightEx)
            {
                if (!string.IsNullOrWhiteSpace(preflightEx.DiagnosticSummary))
                {
                    return GlobalExceptionHandler.SanitizeExceptionMessage(preflightEx.DiagnosticSummary).TrimEnd();
                }

                if (preflightEx.Report != null)
                {
                    return GlobalExceptionHandler.SanitizeExceptionMessage(preflightEx.Report.GetDiagnosticSummary()).TrimEnd();
                }

                string safePreflightMessage = GlobalExceptionHandler.SanitizeExceptionMessage(preflightEx.Message);
                return !string.IsNullOrWhiteSpace(safePreflightMessage)
                    ? safePreflightMessage.TrimEnd()
                    : "Pre-flight validation failed.";
            }

            var sb = new StringBuilder();
            sb.AppendLine($"Error Type: {ex.GetType().FullName}");
            sb.AppendLine($"Message: {GlobalExceptionHandler.SanitizeExceptionMessage(ex.Message)}");

            var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance) { ex };

            if (ex is AggregateException aggEx)
            {
                if (aggEx.Flatten().InnerExceptions.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("Inner Exceptions:");
                    int index = 1;
                    AppendFlattenedDetailedInnerExceptions(sb, aggEx, visited, ref index);
                }
            }
            else if (ex.InnerException != null)
            {
                sb.AppendLine();
                sb.AppendLine("Inner Exception:");
                AppendChainedDetailedInnerExceptions(sb, ex.InnerException, visited);
            }

            if (!string.IsNullOrWhiteSpace(ex.StackTrace))
            {
                sb.AppendLine();
                sb.AppendLine("Stack Trace:");
                sb.AppendLine(GlobalExceptionHandler.SanitizeExceptionMessage(ex.StackTrace));
            }

            return sb.ToString().TrimEnd();
        }

        private static void AppendDetailedExceptionEntry(
            StringBuilder sb,
            Exception exception,
            string entryPrefix,
            string stackTracePrefix)
        {
            sb.AppendLine($"{entryPrefix}{exception.GetType().FullName}: {GlobalExceptionHandler.SanitizeExceptionMessage(exception.Message)}");
            if (!string.IsNullOrWhiteSpace(exception.StackTrace))
            {
                sb.AppendLine($"{stackTracePrefix}Stack Trace:\n{GlobalExceptionHandler.SanitizeExceptionMessage(exception.StackTrace)}");
            }
        }

        private static void AppendFlattenedDetailedInnerExceptions(
            StringBuilder sb,
            AggregateException aggEx,
            HashSet<Exception> visited,
            ref int index)
        {
            foreach (var inner in aggEx.Flatten().InnerExceptions)
            {
                if (inner == null || !visited.Add(inner))
                {
                    continue;
                }

                AppendDetailedExceptionEntry(sb, inner, $"  [{index++}] ", "      ");
                AppendNestedDetailedInnerExceptions(sb, inner, visited, ref index);
            }
        }

        private static void AppendNestedDetailedInnerExceptions(
            StringBuilder sb,
            Exception parent,
            HashSet<Exception> visited,
            ref int index)
        {
            var inner = parent.InnerException;
            while (inner != null && visited.Add(inner))
            {
                if (inner is AggregateException nestedAgg)
                {
                    AppendFlattenedDetailedInnerExceptions(sb, nestedAgg, visited, ref index);
                    break;
                }

                AppendDetailedExceptionEntry(sb, inner, $"  [{index++}] ", "      ");
                inner = inner.InnerException;
            }
        }

        private static void AppendChainedDetailedInnerExceptions(
            StringBuilder sb,
            Exception? firstInner,
            HashSet<Exception> visited)
        {
            var current = firstInner;
            while (current != null && visited.Add(current))
            {
                AppendDetailedExceptionEntry(sb, current, "  ", "  ");

                if (current is AggregateException nestedAgg)
                {
                    int index = 1;
                    AppendFlattenedDetailedInnerExceptions(sb, nestedAgg, visited, ref index);
                    break;
                }

                current = current.InnerException;
            }
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatConnectionError(Exception ex)
        {
            string summary = GetSafeErrorMessage(ex);
            string detailed = GetDetailedErrorText(ex);

            if (TryClassifySqlException(ex, out var guidance) && guidance != null)
            {
                var content = new ErrorDetailsContent(
                    guidance.Summary,
                    guidance.RecoverySteps,
                    detailed,
                    guidance.Category,
                    guidance.ErrorNumber);
                string statusText = GlobalExceptionHandler.SanitizeExceptionMessage($"Connection failed: {guidance.ShortCause}");
                string nextStep = guidance.RecoverySteps.Count > 0 ? $" Next step: {guidance.RecoverySteps[0]}" : string.Empty;
                string toolTipText = GlobalExceptionHandler.SanitizeExceptionMessage(
                    PreflightReport.NormalizeSingleLine($"{guidance.Summary}{nextStep} ({summary})", 512));
                string structuredDetailed = BuildClipboardText(content, includeTechnicalDetails: true);
                return (statusText, toolTipText, structuredDetailed);
            }

            return ("Connection error occurred.", $"Error: {summary}", detailed);
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatLoadDatabasesError(Exception ex)
        {
            string summary = GetSafeErrorMessage(ex);
            string detailed = GetDetailedErrorText(ex);

            if (TryClassifySqlException(ex, out var guidance) && guidance != null)
            {
                var content = new ErrorDetailsContent(
                    $"Failed to load the database catalog. {guidance.Summary}",
                    guidance.RecoverySteps,
                    detailed,
                    guidance.Category,
                    guidance.ErrorNumber);
                string statusText = GlobalExceptionHandler.SanitizeExceptionMessage($"Failed to load databases: {guidance.ShortCause}");
                string nextStep = guidance.RecoverySteps.Count > 0 ? $" Next step: {guidance.RecoverySteps[0]}" : string.Empty;
                string toolTipText = GlobalExceptionHandler.SanitizeExceptionMessage(
                    PreflightReport.NormalizeSingleLine($"Failed to load databases: {guidance.Summary}{nextStep} ({summary})", 512));
                string structuredDetailed = BuildClipboardText(content, includeTechnicalDetails: true);
                return (statusText, toolTipText, structuredDetailed);
            }

            return ("Failed to load databases.", $"Failed to load databases: {summary}", detailed);
        }

        public static bool IsSingleUserLockState(Exception? ex)
        {
            if (ex == null || ex is PreflightValidationException) return false;
            if (ex is AggregateException aggEx)
            {
                foreach (var inner in aggEx.Flatten().InnerExceptions)
                {
                    if (IsSingleUserLockState(inner)) return true;
                }
            }
            string msg = ex.Message ?? string.Empty;
            return msg.IndexOf("SINGLE_USER", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("reset failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("emergency MULTI_USER reset", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static (string StatusText, string ToolTipText, string DetailedError) FormatProcessError(Exception ex, string? backupFile, Exception? restoreEx = null)
        {
            if (ex is PreflightValidationException preflightEx && backupFile == null)
            {
                string singleLineSummary = preflightEx.Report != null
                    ? GlobalExceptionHandler.SanitizeExceptionMessage(preflightEx.Report.GetSingleLineFailureSummary())
                    : PreflightReport.NormalizeSingleLine(GetSafeErrorMessage(preflightEx), PreflightReport.MaxRenderedDetailLength);

                if (string.IsNullOrWhiteSpace(singleLineSummary))
                {
                    singleLineSummary = "Pre-flight validation failed";
                }

                string status = $"Process failed before backup: {singleLineSummary.TrimEnd('.')}.";
                string detailed = GetDetailedErrorText(preflightEx);
                return (status, status, detailed);
            }

            TryClassifySqlException(ex, out var primaryGuidance);
            TryClassifySqlException(restoreEx, out var restoreGuidance);

            string rawPrimarySummary = GetSafeErrorMessage(ex);
            string primarySummary = primaryGuidance != null
                ? GlobalExceptionHandler.SanitizeExceptionMessage(primaryGuidance.ShortCause.TrimEnd('.'))
                : rawPrimarySummary;
            string detailedPrimary = GetDetailedErrorText(ex);
            bool isSingleUserLocked = IsSingleUserLockState(ex) || IsSingleUserLockState(restoreEx);

            if (backupFile != null)
            {
                if (restoreEx != null)
                {
                    string rawRestoreSummary = GetSafeErrorMessage(restoreEx);
                    string restoreSummary = restoreGuidance != null
                        ? GlobalExceptionHandler.SanitizeExceptionMessage(restoreGuidance.ShortCause.TrimEnd('.'))
                        : rawRestoreSummary;
                    string detailedRestore = GetDetailedErrorText(restoreEx);
                    string lockWarning = isSingleUserLocked ? " WARNING: Database remains locked in SINGLE_USER mode." : "";
                    string status = $"Process failed: {primarySummary}. CRITICAL: Auto-restore also failed: {restoreSummary}.{lockWarning}";
                    string toolTip = (primaryGuidance != null || restoreGuidance != null)
                        ? GlobalExceptionHandler.SanitizeExceptionMessage($"{status} {(primaryGuidance ?? restoreGuidance)!.Summary}")
                        : status;
                    string detailed = $"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\n=== CRITICAL: Auto-restore failed ({backupFile}) ===\n{detailedRestore}\n\n{lockWarning.Trim()}";
                    return (status, toolTip, detailed.Trim());
                }
                else
                {
                    if (isSingleUserLocked)
                    {
                        string status = $"Process failed: {primarySummary}. WARNING: Database remains locked in SINGLE_USER mode.";
                        string toolTip = primaryGuidance != null
                            ? GlobalExceptionHandler.SanitizeExceptionMessage($"{status} {primaryGuidance.Summary}")
                            : status;
                        string detailed = $"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\nWARNING: Database remains locked in SINGLE_USER mode.";
                        return (status, toolTip, detailed);
                    }
                    else
                    {
                        string status = $"Process failed: {primarySummary}. Database restored to MULTI_USER mode successfully.";
                        string toolTip = primaryGuidance != null
                            ? GlobalExceptionHandler.SanitizeExceptionMessage($"{status} {primaryGuidance.Summary}")
                            : status;
                        string detailed = $"Process failed: {primarySummary}\n\n=== Primary Error Details ===\n{detailedPrimary}\n\nDatabase was restored to MULTI_USER mode successfully from backup: {backupFile}";
                        return (status, toolTip, detailed);
                    }
                }
            }
            else
            {
                string lockWarning = isSingleUserLocked ? " WARNING: Database remains locked in SINGLE_USER mode." : "";
                string status = $"Process failed before backup: {primarySummary}.{lockWarning}";
                if (ex is PreflightValidationException)
                {
                    string preflightDetailed = string.IsNullOrEmpty(lockWarning)
                        ? detailedPrimary
                        : $"{detailedPrimary}\n\n{lockWarning.Trim()}";
                    return (status, status, preflightDetailed.Trim());
                }

                string toolTip = primaryGuidance != null
                    ? GlobalExceptionHandler.SanitizeExceptionMessage($"{status} {primaryGuidance.Summary}")
                    : status;
                string detailed = $"Process failed before backup: {primarySummary}\n\n=== Error Details ===\n{detailedPrimary}\n\n{lockWarning.Trim()}";
                return (status, toolTip, detailed.Trim());
            }
        }
    }
}
