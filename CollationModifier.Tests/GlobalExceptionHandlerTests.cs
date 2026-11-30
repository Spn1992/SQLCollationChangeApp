using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CollationModifier.Services;

namespace CollationModifier.Tests
{
    public static class GlobalExceptionHandlerTests
    {
        public static Task<int> RunAllTestsAsync() => RunAllTestsAsync(null);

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
            string appXamlCsPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "CollationModifier", "App.xaml.cs"));
            if (!File.Exists(appXamlCsPath))
            {
                appXamlCsPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "CollationModifier", "App.xaml.cs"));
            }
            if (!File.Exists(appXamlCsPath))
            {
                appXamlCsPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "CollationModifier", "App.xaml.cs"));
            }

            Assert(File.Exists(appXamlCsPath), $"App.xaml.cs file should exist at path {appXamlCsPath}");

            string code = File.ReadAllText(appXamlCsPath);

            Assert(code.Contains("this.DispatcherUnhandledException += OnDispatcherUnhandledException;"), "App.xaml.cs must register DispatcherUnhandledException");
            Assert(code.Contains("AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;"), "App.xaml.cs must register AppDomain.CurrentDomain.UnhandledException");
            Assert(code.Contains("TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;"), "App.xaml.cs must register TaskScheduler.UnobservedTaskException");
            Assert(code.Contains("GlobalExceptionHandler.HandleDispatcherException"), "App.xaml.cs must invoke dispatcher exception handler");
            Assert(code.Contains("GlobalExceptionHandler.HandleAppDomainException"), "App.xaml.cs must invoke AppDomain exception handler");
            Assert(code.Contains("GlobalExceptionHandler.HandleUnobservedTaskException"), "App.xaml.cs must invoke unobserved task exception handler");
            Assert(code.Contains("e.SetObserved()"), "App.xaml.cs must mark unobserved task exception as observed");
            Assert(code.Contains("MessageBox.Show"), "App.xaml.cs must have default message box prompt for user recovery");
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
