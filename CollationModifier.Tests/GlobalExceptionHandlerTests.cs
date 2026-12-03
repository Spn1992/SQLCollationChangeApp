using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CollationModifier.Exceptions;
using CollationModifier.Models;
using CollationModifier.Services;
using Microsoft.Data.SqlClient;

namespace CollationModifier.Tests
{
    public static class GlobalExceptionHandlerTests
    {
        public static async Task<int> RunAllTestsAsync()
        {
            int failed = await RunAllTestsAsync(null);
            failed += await RunCredentialRedactionTestsAsync();
            return failed;
        }

        internal static async Task<int> RunAllTestsAsync(Action<string>? beforeTest)
        {
            Console.WriteLine("\n=== Running GlobalExceptionHandler & Centralized WPF Exception Pipeline Tests ===");
            int failed = 0;

            await RunAsyncTest(
                nameof(Test_DispatcherUnhandledException_LogsToLoggerService_AndContinuesWhenUserChoosesYes),
                Test_DispatcherUnhandledException_LogsToLoggerService_AndContinuesWhenUserChoosesYes);

            await RunAsyncTest(
                nameof(Test_DispatcherUnhandledException_LogsToLoggerService_AndInitiatesShutdownWhenUserChoosesNo),
                Test_DispatcherUnhandledException_LogsToLoggerService_AndInitiatesShutdownWhenUserChoosesNo);

            await RunAsyncTest(
                nameof(Test_FatalExceptions_AreNotSuppressed_AndLoggedAsFatal),
                Test_FatalExceptions_AreNotSuppressed_AndLoggedAsFatal);

            RunSyncTest(
                nameof(Test_SqlCredentialsAndPasswords_AreSanitizedInDialog),
                Test_SqlCredentialsAndPasswords_AreSanitizedInDialog);

            await RunAsyncTest(
                nameof(Test_AppDomainUnhandledException_LogsStackTraceAndFlushesWithin5Seconds),
                Test_AppDomainUnhandledException_LogsStackTraceAndFlushesWithin5Seconds);

            await RunAsyncTest(
                nameof(Test_UnobservedTaskException_LogsAndMarksObserved),
                Test_UnobservedTaskException_LogsAndMarksObserved);

            RunSyncTest(
                nameof(Test_AppXamlCs_ConfigurationAndRegistrationVerification),
                Test_AppXamlCs_ConfigurationAndRegistrationVerification);

            return failed;

            async Task RunAsyncTest(string methodName, Func<Task> testAction)
            {
                try
                {
                    beforeTest?.Invoke(methodName);
                    await testAction();
                    Console.WriteLine($"PASS: {methodName}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [FAIL] {nameof(GlobalExceptionHandlerTests)}.{methodName} - {ex}");
                    failed++;
                }
            }

            void RunSyncTest(string methodName, Action testAction)
            {
                try
                {
                    beforeTest?.Invoke(methodName);
                    testAction();
                    Console.WriteLine($"PASS: {methodName}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [FAIL] {nameof(GlobalExceptionHandlerTests)}.{methodName} - {ex}");
                    failed++;
                }
            }
        }

        private static async Task Test_DispatcherUnhandledException_LogsToLoggerService_AndContinuesWhenUserChoosesYes()
        {
            string logPath = Path.Combine(Path.GetTempPath(), $"test_dispatcher_yes_{Guid.NewGuid():N}.txt");
            try
            {
                using var logger = new LoggerService(logPath);
                string testErrorMessage = "Test UI dispatch error with stack trace info";
                Exception ex;
                try
                {
                    throw new InvalidOperationException(testErrorMessage);
                }
                catch (Exception caughtEx)
                {
                    ex = caughtEx;
                }

                bool promptInvoked = false;
                bool handled = GlobalExceptionHandler.HandleDispatcherException(
                    ex,
                    logger,
                    (message, caption) =>
                    {
                        promptInvoked = true;
                        Assert(message.Contains(testErrorMessage), "Prompt should display the error message");
                        Assert(caption == "Application Error - Recovery Option", "Caption should match standard recovery title");
                        return true; // User clicks Yes to continue
                    },
                    shutdownAction: null);

                Assert(promptInvoked, "Interactive prompt handler should have been invoked");
                Assert(handled, "HandleDispatcherException should return true when user elects to continue");

                logger.Flush();
                Assert(File.Exists(logPath), "Log file should exist on disk");

                string[] lines = File.ReadAllLines(logPath);
                Assert(lines.Any(l => l.Contains("[ERROR]") && l.Contains(testErrorMessage)), "Log file must record the UI exception message");
                Assert(lines.Any(l => l.Contains("StackTrace:")), "Log file must record stack trace");
                Assert(lines.Any(l => l.Contains("[INFO]") && l.Contains("User elected to continue")), "Log file must record user continuation decision");
            }
            finally
            {
                if (File.Exists(logPath)) File.Delete(logPath);
            }
        }

        private static async Task Test_DispatcherUnhandledException_LogsToLoggerService_AndInitiatesShutdownWhenUserChoosesNo()
        {
            string logPath = Path.Combine(Path.GetTempPath(), $"test_dispatcher_no_{Guid.NewGuid():N}.txt");
            try
            {
                using var logger = new LoggerService(logPath);
                string testErrorMessage = "Non-recoverable UI event failure";
                var ex = new InvalidOperationException(testErrorMessage);

                bool promptInvoked = false;
                bool shutdownCalled = false;

                bool handled = GlobalExceptionHandler.HandleDispatcherException(
                    ex,
                    logger,
                    (message, caption) =>
                    {
                        promptInvoked = true;
                        return false; // User clicks No to close the application
                    },
                    shutdownAction: () =>
                    {
                        shutdownCalled = true;
                    });

                Assert(promptInvoked, "Interactive prompt handler should have been invoked");
                Assert(shutdownCalled, "Shutdown action should have been invoked when user selected No");
                Assert(handled, "HandleDispatcherException should return true when shutdown is handled cleanly");

                Assert(File.Exists(logPath), "Log file should exist on disk");
                string[] lines = File.ReadAllLines(logPath);
                Assert(lines.Any(l => l.Contains("[ERROR]") && l.Contains(testErrorMessage)), "Log file must record the exception");
                Assert(lines.Any(l => l.Contains("[INFO]") && l.Contains("User elected to exit")), "Log file must record user exit decision");
            }
            finally
            {
                if (File.Exists(logPath)) File.Delete(logPath);
            }
        }

        private static async Task Test_FatalExceptions_AreNotSuppressed_AndLoggedAsFatal()
        {
            // 1. Verify direct fatal exceptions: OutOfMemoryException, AccessViolationException, and StackOverflowException
            foreach (var (fatalEx, expectedTypeName) in new (Exception, string)[]
            {
                (new OutOfMemoryException("Memory allocation failed"), "OutOfMemoryException"),
                (new AccessViolationException("Access violation occurred"), "AccessViolationException"),
                (new StackOverflowException("Stack overflow occurred"), "StackOverflowException")
            })
            {
                string path = Path.Combine(Path.GetTempPath(), $"test_fatal_{expectedTypeName}_{Guid.NewGuid():N}.txt");
                try
                {
                    using var logger = new LoggerService(path);
                    bool promptInvoked = false;
                    bool handled = GlobalExceptionHandler.HandleDispatcherException(
                        fatalEx,
                        logger,
                        (m, c) => { promptInvoked = true; return true; });

                    Assert(!promptInvoked, $"Prompt should NOT be shown for fatal {expectedTypeName}");
                    Assert(!handled, $"Fatal {expectedTypeName} must NOT be suppressed (handled must be false)");

                    logger.Flush();
                    string[] lines = File.ReadAllLines(path);
                    Assert(lines.Any(l => l.Contains($"Fatal UI thread exception ({expectedTypeName})")), $"Fatal {expectedTypeName} must be logged as fatal error");
                }
                finally
                {
                    if (File.Exists(path)) File.Delete(path);
                }
            }

            // 2. AggregateException wrapping fatal exceptions
            string aggLogPath = Path.Combine(Path.GetTempPath(), $"test_fatal_agg_{Guid.NewGuid():N}.txt");
            try
            {
                using var aggLogger = new LoggerService(aggLogPath);
                var aggOom = new AggregateException(new OutOfMemoryException("Nested OOM"));
                bool aggHandled = GlobalExceptionHandler.HandleDispatcherException(
                    aggOom,
                    aggLogger,
                    (m, c) => true);

                Assert(!aggHandled, "Nested OutOfMemoryException in AggregateException must NOT be suppressed");

                aggLogger.Flush();
                string[] lines = File.ReadAllLines(aggLogPath);
                Assert(lines.Any(l => l.Contains("Fatal UI thread exception (AggregateException)")), "Nested fatal in AggregateException must be logged as fatal");
            }
            finally
            {
                if (File.Exists(aggLogPath)) File.Delete(aggLogPath);
            }

            // 3. Direct IsFatalException checks including nested and edge cases
            Assert(!GlobalExceptionHandler.IsFatalException(null), "Null exception must not be fatal");
            Assert(!GlobalExceptionHandler.IsFatalException(new InvalidOperationException("Non-fatal exception")), "Standard exception must not be fatal");
            Assert(GlobalExceptionHandler.IsFatalException(new OutOfMemoryException()), "OutOfMemoryException must be fatal");
            Assert(GlobalExceptionHandler.IsFatalException(new AccessViolationException()), "AccessViolationException must be fatal");
            Assert(GlobalExceptionHandler.IsFatalException(new StackOverflowException()), "StackOverflowException must be fatal");
            Assert(GlobalExceptionHandler.IsFatalException(new AggregateException(new AccessViolationException())), "Nested AccessViolationException in AggregateException must be fatal");
            Assert(GlobalExceptionHandler.IsFatalException(new Exception("Wrapper", new StackOverflowException())), "Nested StackOverflowException in InnerException must be fatal");
        }

        private static void Test_SqlCredentialsAndPasswords_AreSanitizedInDialog()
        {
            string rawMessageWithCredentials =
                "Connection failed: Server=sql.corp.internal;Database=CustomerDb;User ID=admin_sa;Password=SuperSecretP@ssw0rd!;Timeout=30";

            Assert(GlobalExceptionHandler.ContainsSensitiveCredentials(rawMessageWithCredentials),
                "ContainsSensitiveCredentials must detect raw SQL User ID and Password values");

            string sanitized = GlobalExceptionHandler.SanitizeExceptionMessage(rawMessageWithCredentials);

            Assert(!sanitized.Contains("SuperSecretP@ssw0rd!"), "Exception message must NOT leak password in plain text");
            Assert(!sanitized.Contains("admin_sa"), "Exception message must NOT leak User ID in plain text");
            Assert(sanitized.Contains("Password=********"), "Password must be masked with asterisks");
            Assert(sanitized.Contains("User ID=********"), "User ID credentials must be masked with asterisks");
            Assert(!GlobalExceptionHandler.ContainsSensitiveCredentials(sanitized),
                "ContainsSensitiveCredentials must return false once credentials have been masked");

            // Test PWD / UID aliases and single/double-quoted values
            string rawAliasesAndQuotes = "Data Source=10.0.0.5;UID=\"svc_sql_prod\";PWD='Qu0ted!Secret#2026';Application Name=CollationModifier";
            string sanitizedAliases = GlobalExceptionHandler.SanitizeExceptionMessage(rawAliasesAndQuotes);
            Assert(!sanitizedAliases.Contains("svc_sql_prod"), "Quoted UID must NOT leak in plain text");
            Assert(!sanitizedAliases.Contains("Qu0ted!Secret#2026"), "Quoted PWD must NOT leak in plain text");
            Assert(sanitizedAliases.Contains("UID=********"), "UID alias must be masked with asterisks");
            Assert(sanitizedAliases.Contains("PWD=********"), "PWD alias must be masked with asterisks");

            // Test key: value format across Password, Pwd, User ID, and Uid
            string rawKeyValue = "Failed authentication: Password: TopSecretValue123, Pwd: BackupSecret456, User ID: prod_user, Uid: secondary_admin";
            string sanitizedKeyValue = GlobalExceptionHandler.SanitizeExceptionMessage(rawKeyValue);
            Assert(!sanitizedKeyValue.Contains("TopSecretValue123"), "Key-value password must NOT leak in plain text");
            Assert(!sanitizedKeyValue.Contains("BackupSecret456"), "Key-value pwd must NOT leak in plain text");
            Assert(!sanitizedKeyValue.Contains("prod_user"), "Key-value User ID must NOT leak in plain text");
            Assert(!sanitizedKeyValue.Contains("secondary_admin"), "Key-value Uid must NOT leak in plain text");
            Assert(sanitizedKeyValue.Contains("Password: ********"), "Key-value password must be masked");
            Assert(sanitizedKeyValue.Contains("User ID: ********"), "Key-value User ID must be masked");

            // Test SQL Server Error 18456 'Login failed for user' literal masking
            string rawLoginFailed = "Login failed for user 'CORP\\sql_migration_admin'. Reason: Password did not match.";
            Assert(GlobalExceptionHandler.ContainsSensitiveCredentials(rawLoginFailed),
                "ContainsSensitiveCredentials must detect SQL Server Login failed for user literals");
            string sanitizedLoginFailed = GlobalExceptionHandler.SanitizeExceptionMessage(rawLoginFailed);
            Assert(!sanitizedLoginFailed.Contains("sql_migration_admin"), "SQL login username must NOT leak in Login failed message");
            Assert(sanitizedLoginFailed.Contains("Login failed for user '********'"), "SQL Login failed message must mask user literal");

            // Verify LoggerService masks credentials across info, warning, error, inner exceptions, and AggregateExceptions
            string logPath = Path.Combine(Path.GetTempPath(), $"test_sanitized_log_{Guid.NewGuid():N}.txt");
            try
            {
                using (var fileLogger = new LoggerService(logPath))
                {
                    fileLogger.LogInfo("Connecting with User ID=info_secret_user;Password=InfoSecretPass!");
                    fileLogger.LogWarning("Retry warning for UID=warn_secret_user;PWD=WarnSecretPass!");
                    var innerSecretEx = new InvalidOperationException("Login failed for user 'inner_secret_login'.");
                    var aggSecretEx = new AggregateException(
                        "Batch failed (Password: AggOuterSecret99)",
                        innerSecretEx,
                        new ApplicationException("Connection string: Server=db01;Uid=agg_uid_secret;Pwd=AggPwdSecret88;"));
                    fileLogger.LogError("Unhandled error with User ID: outer_err_user", aggSecretEx);
                    fileLogger.Flush();
                }

                string logContent = File.ReadAllText(logPath);
                foreach (string leaked in new[]
                {
                    "info_secret_user", "InfoSecretPass!",
                    "warn_secret_user", "WarnSecretPass!",
                    "inner_secret_login", "AggOuterSecret99",
                    "agg_uid_secret", "AggPwdSecret88", "outer_err_user"
                })
                {
                    Assert(!logContent.Contains(leaked), $"LoggerService output must NOT contain unredacted secret '{leaked}'");
                }
                Assert(logContent.Contains("********"), "LoggerService output must replace sensitive values with ********");
            }
            finally
            {
                if (File.Exists(logPath)) File.Delete(logPath);
            }

            // Verify dialog prompt text generation also sanitizes credentials
            var ex = new Exception(rawMessageWithCredentials);
            using var logger = new LoggerService();
            string capturedPrompt = string.Empty;
            GlobalExceptionHandler.HandleDispatcherException(
                ex,
                logger,
                (msg, cap) =>
                {
                    capturedPrompt = msg;
                    return true;
                });

            Assert(!capturedPrompt.Contains("SuperSecretP@ssw0rd!"), "Dialog prompt text must NOT contain SQL password");
            Assert(!capturedPrompt.Contains("admin_sa"), "Dialog prompt text must NOT contain SQL User ID");
            Assert(capturedPrompt.Contains("Password=********"), "Dialog prompt text must contain masked password");
        }

        private static async Task Test_AppDomainUnhandledException_LogsStackTraceAndFlushesWithin5Seconds()
        {
            string logPath = Path.Combine(Path.GetTempPath(), $"test_appdomain_{Guid.NewGuid():N}.txt");
            try
            {
                using var logger = new LoggerService(logPath);
                Exception testEx;
                try
                {
                    throw new ApplicationException("Background thread crashed unexpectedly");
                }
                catch (Exception caught)
                {
                    testEx = caught;
                }

                var sw = System.Diagnostics.Stopwatch.StartNew();
                GlobalExceptionHandler.HandleAppDomainException(testEx, isTerminating: true, logger);
                sw.Stop();

                Assert(sw.ElapsedMilliseconds < 5000, "Flush during AppDomain shutdown must complete within 5 seconds");
                Assert(File.Exists(logPath), "Log file should exist on disk after AppDomain flush");

                string[] lines = File.ReadAllLines(logPath);
                Assert(lines.Any(l => l.Contains("[ERROR]") && l.Contains("Unhandled AppDomain exception encountered. IsTerminating=True")), "AppDomain error must be logged with terminating status");
                Assert(lines.Any(l => l.Contains("Background thread crashed unexpectedly")), "Exception message must be in log file");
                Assert(lines.Any(l => l.Contains("StackTrace:")), "Stack trace must be present in log file");
            }
            finally
            {
                if (File.Exists(logPath)) File.Delete(logPath);
            }
        }

        private static async Task Test_UnobservedTaskException_LogsAndMarksObserved()
        {
            string logPath = Path.Combine(Path.GetTempPath(), $"test_unobserved_task_{Guid.NewGuid():N}.txt");
            try
            {
                using var logger = new LoggerService(logPath);
                var inner = new InvalidOperationException("Task failed asynchronously in background");
                var aggEx = new AggregateException("Task faulted", inner);

                bool observed = false;
                GlobalExceptionHandler.HandleUnobservedTaskException(
                    aggEx,
                    () => { observed = true; },
                    logger);

                Assert(observed, "SetObserved action must be invoked to mark task exception as observed");

                logger.Flush();
                string[] lines = File.ReadAllLines(logPath);
                Assert(lines.Any(l => l.Contains("[ERROR]") && l.Contains("Unobserved task exception caught by TaskScheduler pipeline")), "TaskScheduler unobserved exception must be logged");
                Assert(lines.Any(l => l.Contains("Task failed asynchronously in background")), "Inner task exception must be logged");
            }
            finally
            {
                if (File.Exists(logPath)) File.Delete(logPath);
            }
        }

        private static void Test_AppXamlCs_ConfigurationAndRegistrationVerification()
        {
            string appXamlCsPath = MainViewModelTestsRunner.ResolveCollationModifierFilePath("App.xaml.cs");

            string code = File.ReadAllText(appXamlCsPath);

            Assert(code.Contains("this.DispatcherUnhandledException += OnDispatcherUnhandledException;"), "App.xaml.cs must register DispatcherUnhandledException");
            Assert(code.Contains("AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;"), "App.xaml.cs must register AppDomain.CurrentDomain.UnhandledException");
            Assert(code.Contains("TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;"), "App.xaml.cs must register TaskScheduler.UnobservedTaskException");
            Assert(code.Contains("GlobalExceptionHandler.HandleDispatcherException"), "App.xaml.cs must invoke dispatcher exception handler");
            Assert(code.Contains("GlobalExceptionHandler.HandleAppDomainException"), "App.xaml.cs must invoke AppDomain exception handler");
            Assert(code.Contains("GlobalExceptionHandler.HandleUnobservedTaskException"), "App.xaml.cs must invoke unobserved task exception handler");
            Assert(code.Contains("e.SetObserved()"), "App.xaml.cs must mark unobserved task exception as observed");
            Assert(code.Contains("MessageBox.Show"), "App.xaml.cs must have default message box prompt for user recovery");

            // Verify loaded owner window resolution helper and safe fallbacks
            Assert(code.Contains("internal static Window? ResolveLoadedOwnerWindow(Window? excludeWindow = null)"),
                "App.xaml.cs must expose internal ResolveLoadedOwnerWindow helper for WPF modal ownership");
            Assert(code.Contains("app?.Dispatcher == null || !app.Dispatcher.CheckAccess()"),
                "ResolveLoadedOwnerWindow must safely handle null Application.Current and non-UI dispatcher threads");
            Assert(code.Contains("candidate.IsLoaded") && code.Contains("candidate.IsActive"),
                "ResolveLoadedOwnerWindow must prefer an active loaded Window");
            Assert(code.Contains("mainWindow.IsLoaded"),
                "ResolveLoadedOwnerWindow must fall back to a loaded MainWindow and skip unloaded windows");

            // Verify DefaultPromptHandler binds resolved owner and defaults focus to MessageBoxResult.No
            int promptIdx = code.IndexOf("private static bool DefaultPromptHandler(string message, string caption)", StringComparison.Ordinal);
            Assert(promptIdx >= 0, "App.xaml.cs must define DefaultPromptHandler");
            string promptBody = code.Substring(promptIdx);
            Assert(promptBody.Contains("var owner = ResolveLoadedOwnerWindow();"),
                "DefaultPromptHandler must resolve a loaded owner window");
            Assert(promptBody.Contains("MessageBox.Show(owner, message, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)"),
                "DefaultPromptHandler must pass owner and MessageBoxResult.No when a loaded owner window exists");
            Assert(promptBody.Contains("MessageBox.Show(message, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)"),
                "DefaultPromptHandler must fall back to ownerless MessageBox.Show with MessageBoxResult.No when no loaded owner exists");
            Assert(promptBody.Contains("return result == MessageBoxResult.Yes;"),
                "DefaultPromptHandler must only continue session when user explicitly selects MessageBoxResult.Yes");
        }

        private static async Task<int> RunCredentialRedactionTestsAsync()
        {
            int failed = 0;

            RunSyncTest(
                nameof(Test_SanitizeExceptionMessage_MasksQuotedDelimiterAndEscapedCredentials),
                Test_SanitizeExceptionMessage_MasksQuotedDelimiterAndEscapedCredentials);

            await RunAsyncTest(
                nameof(Test_LoggerService_LogError_RedactsExceptionChainsAndRestrictsFileShare),
                Test_LoggerService_LogError_RedactsExceptionChainsAndRestrictsFileShare);

            RunSyncTest(
                nameof(Test_ErrorFormattingHelper_FormatConnectionError_RedactsCredentialsAcrossChains),
                Test_ErrorFormattingHelper_FormatConnectionError_RedactsCredentialsAcrossChains);

            return failed;

            async Task RunAsyncTest(string methodName, Func<Task> testAction)
            {
                try
                {
                    await testAction();
                    Console.WriteLine($"PASS: {methodName}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [FAIL] {nameof(GlobalExceptionHandlerTests)}.{methodName} - {ex}");
                    failed++;
                }
            }

            void RunSyncTest(string methodName, Action testAction)
            {
                try
                {
                    testAction();
                    Console.WriteLine($"PASS: {methodName}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [FAIL] {nameof(GlobalExceptionHandlerTests)}.{methodName} - {ex}");
                    failed++;
                }
            }
        }

        private static void Test_SanitizeExceptionMessage_MasksQuotedDelimiterAndEscapedCredentials()
        {
            // 1. Verify compiled, culture-invariant regex configuration and 250ms timeout
            Assert((GlobalExceptionHandler.CredentialRedactionRegex.Options & RegexOptions.Compiled) != 0,
                "CredentialRedactionRegex must use RegexOptions.Compiled");
            Assert((GlobalExceptionHandler.CredentialRedactionRegex.Options & RegexOptions.CultureInvariant) != 0,
                "CredentialRedactionRegex must use RegexOptions.CultureInvariant");
            Assert(GlobalExceptionHandler.CredentialRedactionRegex.MatchTimeout == TimeSpan.FromMilliseconds(250),
                "CredentialRedactionRegex must enforce a 250ms match timeout");

            // 2. Test SqlConnectionStringBuilder secrets starting with semicolons, containing semicolons, and containing escaped quotes
            var passwordCases = new (string Username, string Password)[]
            {
                (";leading_semi_user", ";LeadingSemiP@ssw0rd!"),
                ("sa;admin=true", "Mid;Semi=Secret;Pooling=False"),
                ("quote\"user", "Double\"Quote;Secret!"),
                ("single'user", "Single'Quote;Secret!"),
                ("both\"and'user;1", ";Both\"Double\"And'Single'Quotes;Secret=99!"),
                ("\"leadingDoubleUser", "\"LeadingDoubleQuoteSecret;123"),
                ("'leadingSingleUser", "'LeadingSingleQuoteSecret;456")
            };

            foreach (var (user, pass) in passwordCases)
            {
                var builder = new SqlConnectionStringBuilder
                {
                    DataSource = "sql-prod.corp.internal,1433",
                    InitialCatalog = "CustomerOrdersDb",
                    UserID = user,
                    Password = pass,
                    TrustServerCertificate = true
                };

                string rawError = $"SQL Error 18456 during ConnectAsync on CustomerOrdersDb (Session ID: 54, Guid=11111111-2222-3333-4444-555555555555): {builder.ConnectionString}";
                string sanitized = GlobalExceptionHandler.SanitizeExceptionMessage(rawError);

                Assert(!sanitized.Contains(pass, StringComparison.Ordinal),
                    $"Sanitized message leaked password '{pass}' -> '{sanitized}'");
                Assert(!sanitized.Contains(user, StringComparison.Ordinal),
                    $"Sanitized message leaked username '{user}' -> '{sanitized}'");
                Assert(sanitized.Contains("User ID=********", StringComparison.Ordinal),
                    $"Expected masked User ID in '{sanitized}'");
                Assert(sanitized.Contains("Password=********", StringComparison.Ordinal),
                    $"Expected masked Password in '{sanitized}'");
                Assert(sanitized.Contains("SQL Error 18456", StringComparison.Ordinal),
                    "SQL error number must remain intact");
                Assert(sanitized.Contains("CustomerOrdersDb", StringComparison.Ordinal),
                    "Database name must remain intact");
                Assert(sanitized.Contains("ConnectAsync", StringComparison.Ordinal),
                    "Operation name must remain intact");
                Assert(sanitized.Contains("Session ID: 54", StringComparison.Ordinal),
                    "Session ID metadata must remain intact");
                Assert(sanitized.Contains("Guid=11111111-2222-3333-4444-555555555555", StringComparison.Ordinal),
                    "Guid key-value must not be falsely matched as UID");
            }

            // 3. Single-quoted escaped quotes (''), UID/Pwd aliases, and key-value Password:/Pwd: starting with semicolons or quotes
            string singleQuotedConn = "Error 4060: Server=db01;UID='sa''admin;1';Pwd=';p@ss''word;2';Application Name=CollationModifier";
            string sanitizedSingle = GlobalExceptionHandler.SanitizeExceptionMessage(singleQuotedConn);
            Assert(!sanitizedSingle.Contains("sa''admin", StringComparison.Ordinal) && !sanitizedSingle.Contains("p@ss", StringComparison.Ordinal),
                $"Single-quoted UID/Pwd must be fully redacted: '{sanitizedSingle}'");
            Assert(sanitizedSingle.Contains("UID=********", StringComparison.Ordinal) && sanitizedSingle.Contains("Pwd=********", StringComparison.Ordinal),
                $"UID and Pwd placeholders expected: '{sanitizedSingle}'");
            Assert(sanitizedSingle.Contains("Error 4060", StringComparison.Ordinal), "SQL Error 4060 must remain intact");

            string keyValueVariants = "Auth rejected -> Password: ;SemiStartSecret123, Pwd: \";Quoted,Semi\"\"Secret456\", Password: ';Single''Quote,Secret789', User: operator";
            string sanitizedKv = GlobalExceptionHandler.SanitizeExceptionMessage(keyValueVariants);
            Assert(!sanitizedKv.Contains("SemiStartSecret123", StringComparison.Ordinal), "Unquoted semicolon-prefixed Password: secret leaked");
            Assert(!sanitizedKv.Contains("Secret456", StringComparison.Ordinal), "Double-quoted Password:/Pwd: secret leaked");
            Assert(!sanitizedKv.Contains("Secret789", StringComparison.Ordinal), "Single-quoted Password: secret leaked");
            Assert(sanitizedKv.Contains("User: operator", StringComparison.Ordinal), "Non-secret trailing field must remain intact");
        }

        private static async Task Test_LoggerService_LogError_RedactsExceptionChainsAndRestrictsFileShare()
        {
            string logPath = Path.Combine(Path.GetTempPath(), $"test_logger_redaction_{Guid.NewGuid():N}.txt");
            const string msgSecret = ";MsgSecret;With=Delims";
            const string outerSecret = "Outer\"Quoted;Secret1!";
            const string innerSecret = ";Inner'Single\"Double;Secret2!";
            const string aggSecret1 = "Agg;SecretOne\"Escaped!";
            const string aggSecret2 = "'Agg;SecretTwo''Escaped!";

            string BuildConn(string user, string pwd) => new SqlConnectionStringBuilder
            {
                DataSource = "sql.internal",
                InitialCatalog = "SalesAnalyticsDb",
                UserID = user,
                Password = pwd
            }.ConnectionString;

            try
            {
                using (var logger = new LoggerService(logPath))
                {
                    logger.LogInfo($"Connecting to SalesAnalyticsDb with {BuildConn("info_user;1", msgSecret)}");
                    logger.LogWarning($"Retry warning Password: \";WarnSecret,999\" on AlterCollationAsync");

                    Exception chainedEx;
                    try
                    {
                        var deepInner = new InvalidOperationException($"Msg 18456: Inner failure {BuildConn("inner_sa", innerSecret)}");
                        throw new ApplicationException($"Msg 4060: Outer failure {BuildConn("outer_sa", outerSecret)}", deepInner);
                    }
                    catch (Exception caught)
                    {
                        chainedEx = caught;
                    }

                    logger.LogError($"AlterCollationAsync failed for SalesAnalyticsDb ({BuildConn("caller_sa", msgSecret)})", chainedEx);

                    var aggEx = new AggregateException(
                        "Multiple SQL operations failed",
                        new InvalidOperationException($"Primary failure: {BuildConn("agg_user1", aggSecret1)}"),
                        new AggregateException(new Exception($"Nested failure: UID='agg_user2;x';Pwd='{aggSecret2}'")));

                    logger.LogError("Batch recovery failed on SalesAnalyticsDb", aggEx);

                    // Also verify HandleDispatcherException redacts both dialog and log across inner/aggregate exceptions
                    string capturedDialog = string.Empty;
                    GlobalExceptionHandler.HandleDispatcherException(
                        chainedEx,
                        logger,
                        (dialogMsg, _) =>
                        {
                            capturedDialog = dialogMsg;
                            return true;
                        });

                    Assert(!capturedDialog.Contains(outerSecret, StringComparison.Ordinal) &&
                           !capturedDialog.Contains(innerSecret, StringComparison.Ordinal) &&
                           !capturedDialog.Contains("outer_sa", StringComparison.Ordinal) &&
                           !capturedDialog.Contains("inner_sa", StringComparison.Ordinal),
                        $"HandleDispatcherException dialog leaked credentials: {capturedDialog}");
                    Assert(capturedDialog.Contains("Password=********", StringComparison.Ordinal),
                        "HandleDispatcherException dialog must show masked password");

                    // Wait for background writer to open log file and verify FileShare.Read allows reading
                    bool readableWhileOpen = false;
                    for (int i = 0; i < 40; i++)
                    {
                        await Task.Delay(25);
                        if (File.Exists(logPath))
                        {
                            using var readStream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                            using var reader = new StreamReader(readStream);
                            string partial = await reader.ReadToEndAsync();
                            if (partial.Contains("SalesAnalyticsDb", StringComparison.Ordinal))
                            {
                                readableWhileOpen = true;
                                if (OperatingSystem.IsWindows())
                                {
                                    bool writeBlocked = false;
                                    try
                                    {
                                        using var writeStream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                                    }
                                    catch (IOException)
                                    {
                                        writeBlocked = true;
                                    }
                                    Assert(writeBlocked, "External write access must be blocked while LoggerService holds FileShare.Read lock on Windows");
                                }
                                break;
                            }
                        }
                    }

                    Assert(readableWhileOpen, "Log file should be readable with FileAccess.Read while LoggerService is active");
                    logger.Flush();
                }

                string logContent = File.ReadAllText(logPath);
                foreach (string secret in new[] { msgSecret, outerSecret, innerSecret, aggSecret1, "Agg;SecretTwo", "WarnSecret,999", "info_user;1", "inner_sa", "outer_sa", "caller_sa", "agg_user1", "agg_user2;x" })
                {
                    Assert(!logContent.Contains(secret, StringComparison.Ordinal),
                        $"Log file leaked secret '{secret}'. Content:\n{logContent}");
                }

                Assert(logContent.Contains("Password=********", StringComparison.Ordinal), "Log file must contain masked Password=********");
                Assert(logContent.Contains("User ID=********", StringComparison.Ordinal), "Log file must contain masked User ID=********");
                Assert(logContent.Contains("Pwd=********", StringComparison.Ordinal), "Log file must contain masked Pwd=********");
                Assert(logContent.Contains("UID=********", StringComparison.Ordinal), "Log file must contain masked UID=********");
                Assert(logContent.Contains("Password: ********", StringComparison.Ordinal), "Log file must contain masked Password: ********");
                Assert(logContent.Contains("Msg 18456", StringComparison.Ordinal) && logContent.Contains("Msg 4060", StringComparison.Ordinal),
                    "SQL error numbers must remain intact in log file");
                Assert(logContent.Contains("SalesAnalyticsDb", StringComparison.Ordinal) && logContent.Contains("AlterCollationAsync", StringComparison.Ordinal),
                    "Database and operation names must remain intact in log file");
                Assert(logContent.Contains("StackTrace:", StringComparison.Ordinal), "Stack traces must remain intact in log file");

                // Verify LoggerService.cs CreateStreamWriter configures FileShare.Read
                string loggerCsPath = ResolveCollationModifierSourcePath(Path.Combine("Services", "LoggerService.cs"));
                string loggerSource = File.ReadAllText(loggerCsPath);
                Assert(loggerSource.Contains("FileShare.Read,", StringComparison.Ordinal) &&
                       !loggerSource.Contains("FileShare.ReadWrite", StringComparison.Ordinal),
                    "LoggerService.CreateStreamWriter must use FileShare.Read instead of FileShare.ReadWrite");
            }
            finally
            {
                if (File.Exists(logPath)) File.Delete(logPath);
            }
        }

        private static void Test_ErrorFormattingHelper_FormatConnectionError_RedactsCredentialsAcrossChains()
        {
            const string outerPass = ";OuterConn;Pass\"123!";
            const string innerPass = "Inner'Conn;Pass\"456!";
            const string aggPass = ";AggConn;Pass=789!";

            string outerConn = new SqlConnectionStringBuilder
            {
                DataSource = "sql01.corp.local",
                InitialCatalog = "InventoryDb",
                UserID = "inv_admin;1",
                Password = outerPass
            }.ConnectionString;

            string innerConn = new SqlConnectionStringBuilder
            {
                DataSource = "sql01.corp.local",
                InitialCatalog = "InventoryDb",
                UserID = "inv_inner",
                Password = innerPass
            }.ConnectionString;

            Exception connectionEx;
            try
            {
                throw new InvalidOperationException(
                    $"SQL Error 18456 connecting to InventoryDb via ConnectAsync: {outerConn}",
                    new Exception($"Underlying provider failure: {innerConn}"));
            }
            catch (Exception caught)
            {
                connectionEx = caught;
            }

            var (statusText, toolTipText, detailedError) = CollationModifier.ErrorFormattingHelper.FormatConnectionError(connectionEx);

            Assert(statusText == "Connection error occurred.", $"Unexpected status text: {statusText}");
            foreach (string surface in new[] { toolTipText, detailedError })
            {
                Assert(!surface.Contains(outerPass, StringComparison.Ordinal), $"Surface leaked outer password: {surface}");
                Assert(!surface.Contains(innerPass, StringComparison.Ordinal), $"Surface leaked inner password: {surface}");
                Assert(!surface.Contains("inv_admin;1", StringComparison.Ordinal), $"Surface leaked outer User ID: {surface}");
                Assert(!surface.Contains("inv_inner", StringComparison.Ordinal), $"Surface leaked inner User ID: {surface}");
                Assert(surface.Contains("Password=********", StringComparison.Ordinal), $"Expected masked Password in: {surface}");
                Assert(surface.Contains("User ID=********", StringComparison.Ordinal), $"Expected masked User ID in: {surface}");
                Assert(surface.Contains("SQL Error 18456", StringComparison.Ordinal), "SQL error number must be preserved");
                Assert(surface.Contains("InventoryDb", StringComparison.Ordinal), "Database name must be preserved");
                Assert(surface.Contains("ConnectAsync", StringComparison.Ordinal), "Operation name must be preserved");
            }
            Assert(detailedError.Contains("Stack Trace:", StringComparison.Ordinal), "Detailed error must preserve stack trace");

            // AggregateException formatting in GetSafeErrorMessage, GetDetailedErrorText, and FormatProcessError
            string aggConn = new SqlConnectionStringBuilder
            {
                DataSource = "sql01.corp.local",
                UserID = "agg_sa",
                Password = aggPass
            }.ConnectionString;
            var aggEx = new AggregateException(
                "Restore and emergency MULTI_USER reset failed",
                new Exception($"Restore error on InventoryDb: {aggConn}"),
                new Exception("Password: ;InlineColonSecret99, SINGLE_USER lock active"));

            var (procStatus, procToolTip, procDetailed) = CollationModifier.ErrorFormattingHelper.FormatProcessError(
                connectionEx,
                @"C:\SQLBackups\InventoryDb.bak",
                aggEx);

            foreach (string procSurface in new[] { procStatus, procToolTip, procDetailed })
            {
                Assert(!procSurface.Contains(outerPass, StringComparison.Ordinal) &&
                       !procSurface.Contains(innerPass, StringComparison.Ordinal) &&
                       !procSurface.Contains(aggPass, StringComparison.Ordinal) &&
                       !procSurface.Contains("InlineColonSecret99", StringComparison.Ordinal) &&
                       !procSurface.Contains("agg_sa", StringComparison.Ordinal),
                    $"FormatProcessError leaked credentials: {procSurface}");
                Assert(procSurface.Contains("SINGLE_USER", StringComparison.Ordinal),
                    "SINGLE_USER lock warning must remain intact");
            }

            // PreflightValidationException formatting
            var report = new PreflightReport { DatabaseName = "InventoryDb", TargetCollation = "Latin1_General_100_CI_AS_SC_UTF8" };
            report.ValidationErrors.Add($"Database connection or pre-flight query error: {outerConn}");
            string preflightDetailed = CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(new PreflightValidationException(report));
            Assert(!preflightDetailed.Contains(outerPass, StringComparison.Ordinal) && !preflightDetailed.Contains("inv_admin;1", StringComparison.Ordinal),
                $"PreflightValidationException detailed text leaked credentials: {preflightDetailed}");
            Assert(preflightDetailed.Contains("Password=********", StringComparison.Ordinal),
                "PreflightValidationException detailed text must mask Password");

            // Verify ErrorDetailsWindow.xaml.cs sanitizes constructor input and BtnCopy_Click clipboard text
            string errorWindowCsPath = ResolveCollationModifierSourcePath("ErrorDetailsWindow.xaml.cs");
            string errorWindowSource = File.ReadAllText(errorWindowCsPath);
            Assert(errorWindowSource.Contains("GlobalExceptionHandler.SanitizeExceptionMessage", StringComparison.Ordinal),
                "ErrorDetailsWindow.xaml.cs must sanitize error details text before display and clipboard copy");

            // Exact character-for-character output across null/empty fallbacks, linear chains, nested AggregateException trees, duplicate messages, and cycles
            string nl = Environment.NewLine;

            Assert(CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(null) == "An unknown error occurred.",
                "Null exception safe message mismatch");
            Assert(CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(null) == "An unknown error occurred.",
                "Null exception detailed error mismatch");

            var emptyAgg = new AggregateException("Empty aggregate");
            Assert(CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(emptyAgg) == "Empty aggregate",
                "Empty AggregateException safe message mismatch");
            Assert(CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(emptyAgg) == $"Error Type: System.AggregateException{nl}Message: Empty aggregate",
                "Empty AggregateException detailed text mismatch");

            var emptyNestedAgg = new AggregateException("Empty aggregate wrapper", new AggregateException("Inner empty"));
            Assert(CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(emptyNestedAgg) == "Empty aggregate wrapper (Inner empty)",
                $"Empty nested AggregateException safe message mismatch: '{CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(emptyNestedAgg)}'");
            string expectedEmptyAggDetailed = string.Join(nl,
                "Error Type: System.AggregateException",
                "Message: Empty aggregate wrapper (Inner empty)");
            Assert(CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(emptyNestedAgg) == expectedEmptyAggDetailed,
                $"Empty nested AggregateException detailed text mismatch:\n{CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(emptyNestedAgg)}");

            // 1. Linear chain exact output (with credential redaction)
            var linearChain = new ApplicationException(
                "Outer step failed Password=OuterLinearSecret1",
                new InvalidOperationException(
                    "Middle step failed UID=linear_admin",
                    new ArgumentException("Leaf step failed Pwd=LeafLinearSecret2")));

            string expectedLinearSafe =
                "Outer step failed Password=******** (Middle step failed UID=********) (Leaf step failed Pwd=********)";
            Assert(CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(linearChain) == expectedLinearSafe,
                $"Linear chain safe message mismatch: '{CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(linearChain)}'");

            string expectedLinearDetailed = string.Join(nl,
                "Error Type: System.ApplicationException",
                "Message: Outer step failed Password=********",
                "",
                "Inner Exception:",
                "  System.InvalidOperationException: Middle step failed UID=********",
                "  System.ArgumentException: Leaf step failed Pwd=********");
            Assert(CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(linearChain) == expectedLinearDetailed,
                $"Linear chain detailed text mismatch:\n{CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(linearChain)}");

            // Linear chain hitting a nested AggregateException (prints unindexed 2-space node first, then starts index at 1)
            Exception thrownLeafWithStack;
            try
            {
                throw new FormatException("Thrown indexed leaf Password=StackLeafSecret;");
            }
            catch (Exception caughtLeaf)
            {
                thrownLeafWithStack = caughtLeaf;
            }

            Exception thrownChainedAgg;
            try
            {
                throw new AggregateException(
                    "Chained aggregate header",
                    thrownLeafWithStack,
                    new TimeoutException("Second chained branch"));
            }
            catch (Exception caughtAgg)
            {
                thrownChainedAgg = caughtAgg;
            }

            var chainedIntoAgg = new InvalidOperationException("Top non-aggregate failure", thrownChainedAgg);
            string chainedAggDetailed = CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(chainedIntoAgg);
            Assert(chainedAggDetailed.Contains($"{nl}Inner Exception:{nl}  System.AggregateException: Chained aggregate header (Thrown indexed leaf Password=********;) (Second chained branch){nl}  Stack Trace:\n", StringComparison.Ordinal),
                $"Chained AggregateException must print unindexed 2-space entry and 2-space stack trace before indexed children:\n{chainedAggDetailed}");
            Assert(chainedAggDetailed.Contains($"{nl}  [1] System.FormatException: Thrown indexed leaf Password=********;{nl}      Stack Trace:\n", StringComparison.Ordinal),
                $"First flattened child under chained AggregateException must start at [1] with 6-space stack trace:\n{chainedAggDetailed}");
            Assert(chainedAggDetailed.Contains($"{nl}  [2] System.TimeoutException: Second chained branch", StringComparison.Ordinal),
                $"Second flattened child under chained AggregateException must be [2]:\n{chainedAggDetailed}");

            // 2. Nested AggregateException tree (shared ref index across chained inner exceptions and hidden nested AggregateException wrapper)
            var nestedAggInChain = new AggregateException(
                "Wrapper inside chain",
                new ArgumentException("Deep leaf A"),
                new FormatException("Deep leaf B"));
            var nestedAggTree = new AggregateException(
                "Top batch failure",
                new InvalidOperationException(
                    "Branch 1 root",
                    new ApplicationException("Branch 1 child", nestedAggInChain)),
                new AggregateException(
                    "Flattened sibling wrapper",
                    new TimeoutException("Branch 2 leaf")));

            string expectedNestedTreeSafe =
                "Top batch failure (Branch 1 root) (Flattened sibling wrapper (Branch 2 leaf)) (Branch 1 child) (Wrapper inside chain (Deep leaf A) (Deep leaf B))";
            Assert(CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(nestedAggTree) == expectedNestedTreeSafe,
                $"Nested AggregateException safe message mismatch: '{CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(nestedAggTree)}'");

            string expectedNestedTreeDetailed = string.Join(nl,
                "Error Type: System.AggregateException",
                "Message: Top batch failure (Branch 1 root) (Flattened sibling wrapper (Branch 2 leaf))",
                "",
                "Inner Exceptions:",
                "  [1] System.InvalidOperationException: Branch 1 root",
                "  [2] System.ApplicationException: Branch 1 child",
                "  [3] System.ArgumentException: Deep leaf A",
                "  [4] System.FormatException: Deep leaf B",
                "  [5] System.TimeoutException: Branch 2 leaf");
            Assert(CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(nestedAggTree) == expectedNestedTreeDetailed,
                $"Nested AggregateException detailed text mismatch:\n{CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(nestedAggTree)}");

            // 3. Duplicate messages (Ordinal containment deduplication vs case-sensitive preservation)
            var duplicateChain = new InvalidOperationException(
                "Connection reset by peer",
                new ApplicationException(
                    "Connection reset",
                    new Exception("connection reset")));
            Assert(CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(duplicateChain) == "Connection reset by peer (connection reset)",
                $"Duplicate/ordinal safe message mismatch: '{CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(duplicateChain)}'");

            string expectedDuplicateDetailed = string.Join(nl,
                "Error Type: System.InvalidOperationException",
                "Message: Connection reset by peer",
                "",
                "Inner Exception:",
                "  System.ApplicationException: Connection reset",
                "  System.Exception: connection reset");
            Assert(CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(duplicateChain) == expectedDuplicateDetailed,
                $"Duplicate chain detailed text must preserve all nodes:\n{CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(duplicateChain)}");

            // 4. Shared references and cyclic InnerException graphs (ReferenceEqualityComparer.Instance)
            var sharedLeaf = new InvalidOperationException("Shared root cause");
            var sharedAgg = new AggregateException(
                "Shared graph",
                sharedLeaf,
                sharedLeaf,
                new ApplicationException("Branch referencing shared leaf", sharedLeaf));

            string expectedSharedDetailed = string.Join(nl,
                "Error Type: System.AggregateException",
                "Message: Shared graph (Shared root cause) (Shared root cause) (Branch referencing shared leaf)",
                "",
                "Inner Exceptions:",
                "  [1] System.InvalidOperationException: Shared root cause",
                "  [2] System.ApplicationException: Branch referencing shared leaf");
            Assert(CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(sharedAgg) == expectedSharedDetailed,
                $"Shared reference AggregateException detailed text mismatch:\n{CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(sharedAgg)}");

            var cycleNodeA = new Exception("Cycle node A");
            var cycleNodeB = new InvalidOperationException("Cycle node B", cycleNodeA);
            FieldInfo? innerExField = typeof(Exception).GetField("_innerException", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert(innerExField != null, "Expected non-public _innerException field on System.Exception");
            innerExField!.SetValue(cycleNodeA, cycleNodeB);

            Assert(CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(cycleNodeA) == "Cycle node A (Cycle node B)",
                $"Cyclic exception safe message mismatch: '{CollationModifier.ErrorFormattingHelper.GetSafeErrorMessage(cycleNodeA)}'");

            string expectedCycleDetailed = string.Join(nl,
                "Error Type: System.Exception",
                "Message: Cycle node A",
                "",
                "Inner Exception:",
                "  System.InvalidOperationException: Cycle node B");
            Assert(CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(cycleNodeA) == expectedCycleDetailed,
                $"Cyclic exception detailed text mismatch:\n{CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(cycleNodeA)}");

            var aggWithCycle = new AggregateException("Aggregate with cyclic child", cycleNodeA);
            string expectedAggCycleDetailed = string.Join(nl,
                "Error Type: System.AggregateException",
                "Message: Aggregate with cyclic child (Cycle node A)",
                "",
                "Inner Exceptions:",
                "  [1] System.Exception: Cycle node A",
                "  [2] System.InvalidOperationException: Cycle node B");
            Assert(CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(aggWithCycle) == expectedAggCycleDetailed,
                $"AggregateException with cyclic child detailed text mismatch:\n{CollationModifier.ErrorFormattingHelper.GetDetailedErrorText(aggWithCycle)}");
        }

        private static string ResolveCollationModifierSourcePath(string relativePath)
        {
            string candidate = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "CollationModifier", relativePath));
            if (!File.Exists(candidate))
            {
                candidate = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "CollationModifier", relativePath));
            }
            if (!File.Exists(candidate))
            {
                candidate = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "CollationModifier", relativePath));
            }
            Assert(File.Exists(candidate), $"Expected source file at {candidate}");
            return candidate;
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException($"Assertion failed: {message}");
            }
        }
    }
}
