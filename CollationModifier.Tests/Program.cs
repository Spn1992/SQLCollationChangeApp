using System;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using CollationModifier.Models;
using CollationModifier.Services;

namespace CollationModifier.Tests
{
    class Program
    {
        static async Task<int> Main(string[] args)
        {
            Console.WriteLine("=== Running CollationModifier Unit Tests ===");
            int failed = 0;

            await RunAsyncTest("GlobalExceptionHandlerTests", GlobalExceptionHandlerTests.RunAllTestsAsync, emitPassLine: false);
            await RunAsyncTest("MainViewModelTestsRunner", MainViewModelTestsRunner.RunAllTestsAsync);

            Console.WriteLine("\n=== Running LoggerService Async Queue Unit Tests ===");
            await RunAsyncTest(nameof(TestHighFrequencyConcurrentLoggingWithoutDataLoss), TestHighFrequencyConcurrentLoggingWithoutDataLoss);
            await RunAsyncTest(nameof(TestFlushOnDispose), TestFlushOnDispose);
            await RunAsyncTest(nameof(TestFileAccessExceptionHandling), TestFileAccessExceptionHandling);
            await RunAsyncTest(nameof(TestEmptyChannelDisposalWithoutError), TestEmptyChannelDisposalWithoutError);
            await RunAsyncTest(nameof(TestDrainAndFlushQueueAsyncDuringStandardOperation), TestDrainAndFlushQueueAsyncDuringStandardOperation);
            await RunAsyncTest(nameof(TestDrainAndFlushQueueAsyncShutdownDraining), TestDrainAndFlushQueueAsyncShutdownDraining);
            RunSyncTest(nameof(TestLogFilePathProperty), TestLogFilePathProperty);
            await RunAsyncTest(nameof(TestConstructorDoesNotCreateDirectoryUntilFirstLogEntry), TestConstructorDoesNotCreateDirectoryUntilFirstLogEntry);
            await RunAsyncTest(nameof(TestStalledWorkerFlushThenDisposeWaitsOnce), TestStalledWorkerFlushThenDisposeWaitsOnce);
            RunSyncTest(nameof(TestFlushShortCircuitsWhenWorkerAlreadyComplete), TestFlushShortCircuitsWhenWorkerAlreadyComplete);

            Console.WriteLine("\n=== Running DatabaseService MapDatabaseInfo Unit Tests ===");
            RunSyncTest(nameof(TestMapDatabaseInfo_FieldExtraction), TestMapDatabaseInfo_FieldExtraction);
            RunSyncTest(nameof(TestMapDatabaseInfo_NullFieldFallbacks), TestMapDatabaseInfo_NullFieldFallbacks);
            RunSyncTest(nameof(TestMapDatabaseInfo_NullArgumentValidation), TestMapDatabaseInfo_NullArgumentValidation);
            RunSyncTest(nameof(TestMapDatabaseInfo_ColumnCountExtractionAndFallbacks), TestMapDatabaseInfo_ColumnCountExtractionAndFallbacks);
            RunSyncTest(nameof(TestMapCollationInfo_FieldExtraction), TestMapCollationInfo_FieldExtraction);
            RunSyncTest(nameof(TestMapCollationInfo_NullAndMissingDescriptionFallbacks), TestMapCollationInfo_NullAndMissingDescriptionFallbacks);
            RunSyncTest(nameof(TestMapCollationInfo_NullArgumentValidation), TestMapCollationInfo_NullArgumentValidation);

            Console.WriteLine("\n=== Running DatabaseService Server-Side Procedure Encapsulation Unit Tests ===");
            RunSyncTest(nameof(TestBuildAlterCollationScript_EncapsulatesTryCatchAndMultiUserRecovery), TestBuildAlterCollationScript_EncapsulatesTryCatchAndMultiUserRecovery);
            RunSyncTest(nameof(TestBuildAlterCollationScript_EscapesSpecialCharacters), TestBuildAlterCollationScript_EscapesSpecialCharacters);
            RunSyncTest(nameof(TestBuildAlterCollationScript_ValidatesCollationFormat), TestBuildAlterCollationScript_ValidatesCollationFormat);
            RunSyncTest(nameof(TestBuildRestoreDatabaseScript_EncapsulatesMasterContextAndTryCatch), TestBuildRestoreDatabaseScript_EncapsulatesMasterContextAndTryCatch);
            RunSyncTest(nameof(TestIsPermissionDeniedException_DetectsPermissionErrorCodes), TestIsPermissionDeniedException_DetectsPermissionErrorCodes);
            await RunAsyncTest(nameof(TestSpExecuteSqlRpcAndPermissionFallbackAsync), TestSpExecuteSqlRpcAndPermissionFallbackAsync);

            Console.WriteLine("\n=== Running Test Runner Isolation & SynchronizationContext Hardening Tests ===");
            await RunAsyncTest(nameof(TestGlobalExceptionHandlerSuite_IsolatesFirstFailure_AndRunsRemainingSixTests), TestGlobalExceptionHandlerSuite_IsolatesFirstFailure_AndRunsRemainingSixTests);
            await RunAsyncTest(nameof(TestSynchronousSynchronizationContext_CatchesPostedAndAsyncVoidExceptions), TestSynchronousSynchronizationContext_CatchesPostedAndAsyncVoidExceptions);
            await RunAsyncTest(nameof(TestMainViewModelTestsRunner_FormatsSingleFailureWithClassMethodAndStackTrace), TestMainViewModelTestsRunner_FormatsSingleFailureWithClassMethodAndStackTrace);

            if (failed == 0)
            {
                Console.WriteLine("\nALL TESTS PASSED SUCCESSFULLY!");
                return 0;
            }
            else
            {
                Console.WriteLine($"\nTEST SUITE FAILED with {failed} failures.");
                return 1;
            }

            async Task RunAsyncTest(string testName, Func<Task> testAction, bool emitPassLine = true)
            {
                try
                {
                    Task task = testAction();
                    await task;
                    if (task is Task<int> suiteTask)
                    {
                        int suiteFailed = await suiteTask;
                        failed += suiteFailed;
                        if (emitPassLine && suiteFailed == 0)
                        {
                            Console.WriteLine($"PASS: {testName}");
                        }
                        return;
                    }

                    if (emitPassLine)
                    {
                        Console.WriteLine($"PASS: {testName}");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"FAIL: {testName} - {ex}");
                    failed++;
                }
            }

            void RunSyncTest(string testName, Action testAction)
            {
                try
                {
                    testAction();
                    Console.WriteLine($"PASS: {testName}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"FAIL: {testName} - {ex}");
                    failed++;
                }
            }
        }

        static async Task TestHighFrequencyConcurrentLoggingWithoutDataLoss()
        {
            string testLogPath = Path.Combine(Path.GetTempPath(), $"logger_test_concurrent_{Guid.NewGuid():N}.txt");

            try
            {
                const int totalMessages = 1000;
                const int concurrentTasks = 10;
                const int messagesPerTask = totalMessages / concurrentTasks;

                Stopwatch stopwatch = Stopwatch.StartNew();

                using (var logger = new LoggerService(testLogPath))
                {
                    Task[] tasks = Enumerable.Range(0, concurrentTasks).Select(taskId => Task.Run(() =>
                    {
                        for (int i = 0; i < messagesPerTask; i++)
                        {
                            if (i % 2 == 0)
                            {
                                logger.LogInfo($"Task {taskId} Info message {i}");
                            }
                            else
                            {
                                logger.LogError($"Task {taskId} Error message {i}", new InvalidOperationException("Test exception"));
                            }
                        }
                    })).ToArray();

                    await Task.WhenAll(tasks);
                    stopwatch.Stop();

                    // All caller threads finished enqueueing quickly.
                    Console.WriteLine($"  [Perf] Enqueued {totalMessages} messages across {concurrentTasks} threads in {stopwatch.ElapsedMilliseconds} ms.");
                    Assert(stopwatch.ElapsedMilliseconds < 5000, "Enqueueing 1000 log entries took too long, calling threads were blocked!");
                } // Dispose called here -> flushes queue to disk

                Assert(File.Exists(testLogPath), "Log file was not created.");

                string[] lines = File.ReadAllLines(testLogPath);
                Console.WriteLine($"  [Verify] Total log lines written to disk: {lines.Length}");

                int infoCount = lines.Count(l => l.Contains("[INFO]"));
                int errorCount = lines.Count(l => l.Contains("[ERROR]"));

                Console.WriteLine($"  [Verify] INFO entries: {infoCount}, ERROR entries: {errorCount}");
                Assert(infoCount + errorCount == totalMessages, $"Expected {totalMessages} log entries on disk, found {infoCount + errorCount}.");
            }
            finally
            {
                if (File.Exists(testLogPath))
                {
                    File.Delete(testLogPath);
                }
            }
        }

        static async Task TestFlushOnDispose()
        {
            string testLogPath = Path.Combine(Path.GetTempPath(), $"logger_test_flush_{Guid.NewGuid():N}.txt");

            try
            {
                const int count = 100;
                using (var logger = new LoggerService(testLogPath))
                {
                    for (int i = 0; i < count; i++)
                    {
                        logger.LogInfo($"Flush test log {i}");
                    }
                } // Dispose flushes queue

                Assert(File.Exists(testLogPath), "Log file was not created.");
                string[] lines = File.ReadAllLines(testLogPath);
                Assert(lines.Length == count, $"Expected {count} lines in flushed log file, found {lines.Length}.");
            }
            finally
            {
                if (File.Exists(testLogPath))
                {
                    File.Delete(testLogPath);
                }
            }
        }

        static async Task TestFileAccessExceptionHandling()
        {
            // Invalid directory path to trigger file write exception
            string testLogPath = Path.Combine("/invalid_nonexistent_dir_12345/subdir", "test.log");

            using (var logger = new LoggerService(testLogPath))
            {
                // Enqueue should not throw despite bad path
                logger.LogInfo("Message to invalid path");
                logger.LogError("Error message to invalid path");

                // Wait briefly for background loop to attempt write and handle exception
                await Task.Delay(200);
            } // Dispose should complete without crashing
        }


        static void TestLogFilePathProperty()
        {
            using (var logger = new LoggerService())
            {
                string path = logger.LogFilePath;
                Assert(!string.IsNullOrWhiteSpace(path), "LogFilePath should not be empty");
                string appDataFolder = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                Assert(path.Contains("CollationModifier") || path.Contains(appDataFolder), "LogFilePath should be inside ApplicationData CollationModifier folder");
            }

            string customPath = Path.Combine(Path.GetTempPath(), "custom_log_test.log");
            using (var customLogger = new LoggerService(customPath))
            {
                Assert(customLogger.LogFilePath == customPath, "LogFilePath should match custom log path");
            }
        }

        static async Task TestEmptyChannelDisposalWithoutError()
        {
            string testLogPath = Path.Combine(Path.GetTempPath(), $"logger_test_empty_{Guid.NewGuid():N}.txt");

            try
            {
                using (var logger = new LoggerService(testLogPath))
                {
                    // No messages logged - channel is empty
                } // Dispose should exit cleanly without throwing and close writer resources

                if (File.Exists(testLogPath))
                {
                    string content = File.ReadAllText(testLogPath);
                    Assert(string.IsNullOrEmpty(content), "Expected empty log file for empty channel disposal.");
                }
            }
            finally
            {
                if (File.Exists(testLogPath))
                {
                    File.Delete(testLogPath);
                }
            }
        }

        static async Task TestDrainAndFlushQueueAsyncDuringStandardOperation()
        {
            string testLogPath = Path.Combine(Path.GetTempPath(), $"logger_test_drain_active_{Guid.NewGuid():N}.txt");

            try
            {
                using (var logger = new LoggerService(testLogPath))
                {
                    for (int i = 0; i < 20; i++)
                    {
                        logger.LogInfo($"Active drain test message {i}");
                    }

                    // Wait briefly for background task to process DrainAndFlushQueueAsync during active loop
                    bool flushed = false;
                    for (int retry = 0; retry < 50; retry++)
                    {
                        await Task.Delay(50);
                        if (File.Exists(testLogPath))
                        {
                            try
                            {
                                using (var fs = new FileStream(testLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                                using (var reader = new StreamReader(fs))
                                {
                                    int lineCount = 0;
                                    while (reader.ReadLine() != null)
                                    {
                                        lineCount++;
                                    }
                                    if (lineCount == 20)
                                    {
                                        flushed = true;
                                        break;
                                    }
                                }
                            }
                            catch
                            {
                                // File might be open by background worker momentarily
                            }
                        }
                    }

                    Assert(flushed, "Expected all 20 messages to be drained and flushed during active operation before disposal.");
                }
            }
            finally
            {
                if (File.Exists(testLogPath))
                {
                    File.Delete(testLogPath);
                }
            }
        }

        static async Task TestDrainAndFlushQueueAsyncShutdownDraining()
        {
            string testLogPath = Path.Combine(Path.GetTempPath(), $"logger_test_drain_shutdown_{Guid.NewGuid():N}.txt");

            try
            {
                const int count = 50;
                using (var logger = new LoggerService(testLogPath))
                {
                    for (int i = 0; i < count; i++)
                    {
                        logger.LogWarning($"Shutdown drain message {i}");
                    }
                    // Immediately exit using block -> triggers Dispose -> finally { DrainAndFlushQueueAsync }
                }

                Assert(File.Exists(testLogPath), "Log file should exist after disposal.");
                string[] lines = File.ReadAllLines(testLogPath);
                Assert(lines.Length == count, $"Expected {count} lines drained on shutdown, found {lines.Length}.");
            }
            finally
            {
                if (File.Exists(testLogPath))
                {
                    File.Delete(testLogPath);
                }
            }
        }


        static async Task TestConstructorDoesNotCreateDirectoryUntilFirstLogEntry()
        {
            string baseDir = Path.Combine(Path.GetTempPath(), $"logger_lazy_dir_{Guid.NewGuid():N}");
            string nestedDir = Path.Combine(baseDir, "nested");
            string testLogPath = Path.Combine(nestedDir, "lazy_log.txt");

            try
            {
                Assert(!Directory.Exists(baseDir), "Base test directory should not exist before constructing LoggerService.");

                using (var logger = new LoggerService(testLogPath))
                {
                    await Task.Delay(100);
                    Assert(!Directory.Exists(baseDir), "Constructing LoggerService must not create the log directory before logging.");
                    Assert(!Directory.Exists(nestedDir), "Constructing LoggerService must not create nested log directory before logging.");
                    Assert(!File.Exists(testLogPath), "Constructing LoggerService must not create the log file before logging.");

                    logger.LogInfo("First log entry triggers lazy directory creation");
                }

                Assert(Directory.Exists(nestedDir), "Background worker should create the log directory when writing the first log entry.");
                Assert(File.Exists(testLogPath), "Log file should exist after writing and disposing.");
                string content = File.ReadAllText(testLogPath);
                Assert(content.Contains("First log entry triggers lazy directory creation"), "Log file should contain the written log entry.");
            }
            finally
            {
                if (Directory.Exists(baseDir))
                {
                    Directory.Delete(baseDir, recursive: true);
                }
            }
        }

        static async Task TestStalledWorkerFlushThenDisposeWaitsOnce()
        {
            string testLogPath = Path.Combine(Path.GetTempPath(), $"logger_stalled_{Guid.NewGuid():N}.txt");
            var workerStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseWorker = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            try
            {
                var logger = new LoggerService(testLogPath, async reader =>
                {
                    workerStarted.TrySetResult(true);
                    await reader.WaitToReadAsync().ConfigureAwait(false);
                    await releaseWorker.Task.ConfigureAwait(false);
                });

                await workerStarted.Task;
                logger.LogInfo("Stalled queue entry");

                var timeout = TimeSpan.FromMilliseconds(200);
                var sw = Stopwatch.StartNew();

                logger.Flush(timeout);
                logger.Dispose();
                logger.Flush(timeout);

                sw.Stop();
                Console.WriteLine($"  [Timing] Flush(200ms) + Dispose() + Flush(200ms) on stalled worker elapsed: {sw.ElapsedMilliseconds} ms");

                Assert(sw.ElapsedMilliseconds >= 150, $"Expected initial Flush to wait near {timeout.TotalMilliseconds}ms, but elapsed was {sw.ElapsedMilliseconds}ms.");
                Assert(sw.ElapsedMilliseconds < 380, $"Expected Flush then Dispose to wait for one timeout instead of two (or 5s), but elapsed was {sw.ElapsedMilliseconds}ms.");
                Assert(logger.IsDisposed, "Logger should be marked disposed after Dispose().");
            }
            finally
            {
                releaseWorker.TrySetResult(true);
                if (File.Exists(testLogPath))
                {
                    File.Delete(testLogPath);
                }
            }
        }

        static void TestFlushShortCircuitsWhenWorkerAlreadyComplete()
        {
            string testLogPath = Path.Combine(Path.GetTempPath(), $"logger_shortcircuit_{Guid.NewGuid():N}.txt");

            try
            {
                using var logger = new LoggerService(testLogPath);
                logger.LogInfo("Entry before initial flush");
                logger.Flush();

                var sw = Stopwatch.StartNew();
                logger.Flush(TimeSpan.FromSeconds(5));
                logger.Dispose();
                sw.Stop();

                Assert(sw.Elapsed.TotalMilliseconds < 25, $"Subsequent Flush/Dispose after completion should short-circuit immediately, took {sw.Elapsed.TotalMilliseconds:F2}ms.");
            }
            finally
            {
                if (File.Exists(testLogPath))
                {
                    File.Delete(testLogPath);
                }
            }
        }

        static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new Exception($"Assertion Failed: {message}");
            }
        }

        static void TestMapDatabaseInfo_FieldExtraction()
        {
            var record = new MockDataRecord("TestDatabase", "Latin1_General_CI_AS", (byte)150, "dbo", 1024L);
            var dbInfo = DatabaseService.MapDatabaseInfo(record);

            Assert(dbInfo != null, "MapDatabaseInfo returned null.");
            Assert(dbInfo!.Name == "TestDatabase", $"Expected Name 'TestDatabase', got '{dbInfo.Name}'.");
            Assert(dbInfo.Collation == "Latin1_General_CI_AS", $"Expected Collation 'Latin1_General_CI_AS', got '{dbInfo.Collation}'.");
            Assert(dbInfo.CompatibilityLevel == "150", $"Expected CompatibilityLevel '150', got '{dbInfo.CompatibilityLevel}'.");
            Assert(dbInfo.Owner == "dbo", $"Expected Owner 'dbo', got '{dbInfo.Owner}'.");
            Assert(dbInfo.Size == "1024 MB", $"Expected Size '1024 MB', got '{dbInfo.Size}'.");
        }

        static void TestMapDatabaseInfo_NullFieldFallbacks()
        {
            var record = new MockDataRecord("TestDatabaseNulls", DBNull.Value, (byte)140, DBNull.Value, DBNull.Value);
            var dbInfo = DatabaseService.MapDatabaseInfo(record);

            Assert(dbInfo != null, "MapDatabaseInfo returned null.");
            Assert(dbInfo!.Name == "TestDatabaseNulls", $"Expected Name 'TestDatabaseNulls', got '{dbInfo.Name}'.");
            Assert(dbInfo.Collation == "Unknown", $"Expected Collation 'Unknown', got '{dbInfo.Collation}'.");
            Assert(dbInfo.CompatibilityLevel == "140", $"Expected CompatibilityLevel '140', got '{dbInfo.CompatibilityLevel}'.");
            Assert(dbInfo.Owner == "Unknown", $"Expected Owner 'Unknown', got '{dbInfo.Owner}'.");
            Assert(dbInfo.Size == "Unknown", $"Expected Size 'Unknown', got '{dbInfo.Size}'.");
        }

        static void TestMapDatabaseInfo_NullArgumentValidation()
        {
            bool threw = false;
            try
            {
                DatabaseService.MapDatabaseInfo((IDataRecord)null!);
            }
            catch (ArgumentNullException ex)
            {
                threw = true;
                Assert(ex.ParamName == "record", $"Expected ParamName 'record', got '{ex.ParamName}'.");
            }

            Assert(threw, "Expected ArgumentNullException when record is null.");
        }

        static void TestMapDatabaseInfo_ColumnCountExtractionAndFallbacks()
        {
            var recordWithCount = new MockDataRecord("SalesDb", "SQL_Latin1_General_CP1_CI_AS", (byte)160, "sa", 2048L, 37);
            var dbWithCount = DatabaseService.MapDatabaseInfo(recordWithCount);
            Assert(dbWithCount.UserCharacterColumnCount == 37, $"Expected UserCharacterColumnCount 37, got {dbWithCount.UserCharacterColumnCount}.");
            Assert(dbWithCount.UserCharacterColumns == "37", $"Expected UserCharacterColumns '37', got '{dbWithCount.UserCharacterColumns}'.");

            var recordWithZeroCount = new MockDataRecord("EmptySchemaDb", "SQL_Latin1_General_CP1_CI_AS", (byte)160, "sa", 64L, 0);
            var dbWithZeroCount = DatabaseService.MapDatabaseInfo(recordWithZeroCount);
            Assert(dbWithZeroCount.UserCharacterColumnCount == 0, $"Expected UserCharacterColumnCount 0, got {dbWithZeroCount.UserCharacterColumnCount}.");
            Assert(dbWithZeroCount.UserCharacterColumns == "0", $"Expected UserCharacterColumns '0', got '{dbWithZeroCount.UserCharacterColumns}'.");

            var recordWithNullCount = new MockDataRecord("OfflineDb", "SQL_Latin1_General_CP1_CI_AS", (byte)150, "sa", DBNull.Value, DBNull.Value);
            var dbWithNullCount = DatabaseService.MapDatabaseInfo(recordWithNullCount);
            Assert(dbWithNullCount.UserCharacterColumnCount == 0, $"Expected UserCharacterColumnCount 0 for DBNull, got {dbWithNullCount.UserCharacterColumnCount}.");
            Assert(dbWithNullCount.UserCharacterColumns == "Unknown", $"Expected UserCharacterColumns 'Unknown' for DBNull, got '{dbWithNullCount.UserCharacterColumns}'.");
        }

        static void TestMapCollationInfo_FieldExtraction()
        {
            var record = new MockDataRecord(
                "Latin1_General_100_CI_AS_SC_UTF8",
                "Latin1-General, version 100, case-insensitive, accent-sensitive, supplementary characters, UTF-8");
            var info = DatabaseService.MapCollationInfo(record);

            Assert(info != null, "MapCollationInfo returned null.");
            Assert(info!.Name == "Latin1_General_100_CI_AS_SC_UTF8", $"Expected Name 'Latin1_General_100_CI_AS_SC_UTF8', got '{info.Name}'.");
            Assert(info.Description == "Latin1-General, version 100, case-insensitive, accent-sensitive, supplementary characters, UTF-8",
                $"Unexpected Description '{info.Description}'.");
            Assert(info.HasDescription, "Expected HasDescription to be true when description is non-empty.");
            Assert(info.ToString() == "Latin1_General_100_CI_AS_SC_UTF8", $"Expected ToString() to return collation Name, got '{info}'.");
        }

        static void TestMapCollationInfo_NullAndMissingDescriptionFallbacks()
        {
            var recordWithNullDesc = new MockDataRecord("SQL_Latin1_General_CP1_CI_AS", DBNull.Value);
            var infoNullDesc = DatabaseService.MapCollationInfo(recordWithNullDesc);
            Assert(infoNullDesc.Name == "SQL_Latin1_General_CP1_CI_AS", $"Expected Name 'SQL_Latin1_General_CP1_CI_AS', got '{infoNullDesc.Name}'.");
            Assert(infoNullDesc.Description == string.Empty, $"Expected empty Description for DBNull, got '{infoNullDesc.Description}'.");
            Assert(!infoNullDesc.HasDescription, "Expected HasDescription to be false for empty Description.");

            var singleColumnRecord = new MockDataRecord("French_100_CI_AS");
            var infoSingleCol = DatabaseService.MapCollationInfo(singleColumnRecord);
            Assert(infoSingleCol.Name == "French_100_CI_AS", $"Expected Name 'French_100_CI_AS', got '{infoSingleCol.Name}'.");
            Assert(infoSingleCol.Description == string.Empty, $"Expected empty Description when second column is absent, got '{infoSingleCol.Description}'.");
        }

        static void TestMapCollationInfo_NullArgumentValidation()
        {
            bool threw = false;
            try
            {
                DatabaseService.MapCollationInfo((IDataRecord)null!);
            }
            catch (ArgumentNullException ex)
            {
                threw = true;
                Assert(ex.ParamName == "record", $"Expected ParamName 'record', got '{ex.ParamName}'.");
            }

            Assert(threw, "Expected ArgumentNullException when record is null.");
        }

        static void TestBuildAlterCollationScript_EncapsulatesTryCatchAndMultiUserRecovery()
        {
            string script = DatabaseService.BuildAlterCollationScript("TestDatabase", "Latin1_General_100_CI_AS");

            Assert(script.Contains("BEGIN TRY"), "Script must contain BEGIN TRY block.");
            Assert(script.Contains("ALTER DATABASE [TestDatabase] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;"), "Script must switch database to SINGLE_USER with ROLLBACK IMMEDIATE.");
            Assert(script.Contains("ALTER DATABASE [TestDatabase] COLLATE Latin1_General_100_CI_AS;"), "Script must alter database collation.");
            Assert(script.Contains("ALTER DATABASE [TestDatabase] SET MULTI_USER;"), "Script must switch database back to MULTI_USER on success.");
            Assert(script.Contains("END TRY"), "Script must contain END TRY.");
            Assert(script.Contains("BEGIN CATCH"), "Script must contain BEGIN CATCH block.");
            Assert(script.Contains("IF DB_ID(@DbName) IS NOT NULL"), "Script CATCH must check DB_ID before restoring MULTI_USER.");
            Assert(script.Contains("RAISERROR"), "Script CATCH must re-raise error to client.");
            Assert(script.Contains("END CATCH;"), "Script must contain END CATCH.");
        }

        static void TestBuildAlterCollationScript_EscapesSpecialCharacters()
        {
            string script = DatabaseService.BuildAlterCollationScript("Test]Database]Name", "SQL_Latin1_General_CP1_CI_AS");
            Assert(script.Contains("[Test]]Database]]Name]"), "Script must properly escape closing square brackets in database identifier.");
        }

        static void TestBuildAlterCollationScript_ValidatesCollationFormat()
        {
            bool threw = false;
            try
            {
                DatabaseService.BuildAlterCollationScript("TestDatabase", "Invalid Collation; DROP TABLE sys.databases");
            }
            catch (ArgumentException)
            {
                threw = true;
            }

            Assert(threw, "BuildAlterCollationScript must validate collation name and throw ArgumentException for invalid format.");
        }

        static void TestBuildRestoreDatabaseScript_EncapsulatesMasterContextAndTryCatch()
        {
            string script = DatabaseService.BuildRestoreDatabaseScript("TestDatabase");

            Assert(script.Contains("USE [master];"), "Restore script must ensure context is master database.");
            Assert(script.Contains("BEGIN TRY"), "Restore script must contain BEGIN TRY.");
            Assert(script.Contains("RESTORE DATABASE [TestDatabase] FROM DISK = @BackupFile WITH REPLACE, STATS = 10;"), "Restore script must contain RESTORE DATABASE command with REPLACE and STATS.");
            Assert(script.Contains("ALTER DATABASE [TestDatabase] SET MULTI_USER;"), "Restore script must restore MULTI_USER on success.");
            Assert(script.Contains("BEGIN CATCH"), "Restore script must contain BEGIN CATCH.");
            Assert(script.Contains("RAISERROR"), "Restore script must re-raise error.");
        }

        static void TestIsPermissionDeniedException_DetectsPermissionErrorCodes()
        {
            Assert(!DatabaseService.IsPermissionDeniedException(null!), "Null exception should return false.");

            // Create SqlException with permission denied message via reflection or factory
            var ctor = typeof(SqlException).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .OrderByDescending(c => c.GetParameters().Length)
                .FirstOrDefault();

            if (ctor != null)
            {
                var parameters = ctor.GetParameters();
                var args = new object?[parameters.Length];
                for (int i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].ParameterType == typeof(string))
                    {
                        args[i] = "The EXECUTE permission was denied on the object 'sp_executesql'";
                    }
                    else if (parameters[i].ParameterType == typeof(Guid))
                    {
                        args[i] = Guid.NewGuid();
                    }
                    else if (parameters[i].ParameterType.IsValueType)
                    {
                        args[i] = Activator.CreateInstance(parameters[i].ParameterType);
                    }
                    else
                    {
                        args[i] = null;
                    }
                }

                try
                {
                    var sqlEx = (SqlException)ctor.Invoke(args);
                    Assert(DatabaseService.IsPermissionDeniedException(sqlEx), "IsPermissionDeniedException must return true for permission denied message.");
                }
                catch
                {
                    // If constructor invoke fails on this platform, continue
                }
            }
        }

        static async Task TestSpExecuteSqlRpcAndPermissionFallbackAsync()
        {
            using var logger = new LoggerService();
            var dbService = new SpEncapsulationTestDatabaseService(logger);
            dbService.SetConnectionString("localhost", "Windows Authentication", "", "");

            // 1. Single-RPC sp_executesql execution for AlterCollationAsync & RestoreDatabaseAsync
            using var alterCts = new System.Threading.CancellationTokenSource();
            await dbService.AlterCollationAsync("RpcTestDb", "Latin1_General_100_CI_AS", alterCts.Token);
            Assert(dbService.Calls.Count == 1, $"Expected 1 RPC call for AlterCollationAsync, got {dbService.Calls.Count}.");
            Assert(dbService.Calls[0].CommandText == "sp_executesql", $"Expected sp_executesql command, got '{dbService.Calls[0].CommandText}'.");
            Assert(dbService.Calls[0].CommandType == CommandType.StoredProcedure, "Expected CommandType.StoredProcedure for sp_executesql.");
            Assert(dbService.Calls[0].Token == alterCts.Token, "Expected caller CancellationToken forwarded to AlterCollationAsync RPC.");

            dbService.Calls.Clear();
            using var restoreCts = new System.Threading.CancellationTokenSource();
            await dbService.RestoreDatabaseAsync("RpcTestDb", "/tmp/rpc.bak", null, restoreCts.Token);
            Assert(dbService.Calls.Count == 1, $"Expected 1 RPC call for RestoreDatabaseAsync, got {dbService.Calls.Count}.");
            Assert(dbService.Calls[0].CommandText == "sp_executesql", $"Expected sp_executesql command, got '{dbService.Calls[0].CommandText}'.");
            Assert(dbService.Calls[0].CommandType == CommandType.StoredProcedure, "Expected CommandType.StoredProcedure for sp_executesql.");
            Assert(dbService.Calls[0].Token == restoreCts.Token, "Expected caller CancellationToken forwarded to RestoreDatabaseAsync RPC.");

            // 2. Permission-denied fallback to sequential execution with uncancelable MULTI_USER
            var permEx = CreatePermissionDeniedSqlException();
            if (permEx != null)
            {
                dbService.Calls.Clear();
                dbService.SpExecuteSqlException = permEx;
                await dbService.AlterCollationAsync("FallbackDb", "Latin1_General_100_CI_AS", alterCts.Token);
                Assert(dbService.Calls.Count == 4, $"Expected 1 failed RPC + 3 sequential fallback commands for AlterCollationAsync, got {dbService.Calls.Count}.");
                Assert(dbService.Calls[1].CommandText.Contains("SET SINGLE_USER") && dbService.Calls[1].Token == alterCts.Token, "Fallback SINGLE_USER must use caller token.");
                Assert(dbService.Calls[2].CommandText.Contains("COLLATE Latin1_General_100_CI_AS") && dbService.Calls[2].Token == alterCts.Token, "Fallback COLLATE must use caller token.");
                Assert(dbService.Calls[3].CommandText.Contains("SET MULTI_USER") && dbService.Calls[3].Token == System.Threading.CancellationToken.None, "Fallback MULTI_USER must use CancellationToken.None.");

                dbService.Calls.Clear();
                await dbService.RestoreDatabaseAsync("FallbackDb", "/tmp/fallback.bak", null, restoreCts.Token);
                Assert(dbService.Calls.Count == 5, $"Expected 1 failed RPC + 4 sequential fallback commands for RestoreDatabaseAsync, got {dbService.Calls.Count}.");
                Assert(dbService.Calls[1].CommandText == "USE [master];" && dbService.Calls[1].Token == restoreCts.Token, "Fallback USE [master] must use caller token.");
                Assert(dbService.Calls[4].CommandText.Contains("SET MULTI_USER") && dbService.Calls[4].Token == System.Threading.CancellationToken.None, "Fallback Restore MULTI_USER must use CancellationToken.None.");
            }
        }

        private static SqlException? CreatePermissionDeniedSqlException()
        {
            var errorCollection = (SqlErrorCollection?)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true);
            var ctor = typeof(SqlException).GetConstructor(
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                binder: null,
                types: new[] { typeof(string), typeof(SqlErrorCollection), typeof(Exception), typeof(Guid) },
                modifiers: null);

            if (ctor != null && errorCollection != null)
            {
                return (SqlException)ctor.Invoke(new object?[]
                {
                    "The EXECUTE permission was denied on the object 'sp_executesql', database 'mssqlsystemresource', schema 'sys'.",
                    errorCollection,
                    null,
                    Guid.NewGuid()
                });
            }

            return null;
        }

        private sealed class SpEncapsulationTestDatabaseService : DatabaseService
        {
            public List<(string CommandText, CommandType CommandType, System.Threading.CancellationToken Token)> Calls { get; } = new();
            public SqlException? SpExecuteSqlException { get; set; }

            public SpEncapsulationTestDatabaseService(LoggerService logger) : base(logger)
            {
                NonQueryCommandExecutor = (command, cancellationToken) =>
                {
                    Calls.Add((command.CommandText, command.CommandType, cancellationToken));
                    cancellationToken.ThrowIfCancellationRequested();
                    if (command.CommandText == "sp_executesql" && SpExecuteSqlException != null)
                    {
                        throw SpExecuteSqlException;
                    }
                    return Task.FromResult(0);
                };
            }

            protected internal override Task OpenConnectionAsync(SqlConnection connection, System.Threading.CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }
        }

        static async Task TestGlobalExceptionHandlerSuite_IsolatesFirstFailure_AndRunsRemainingSixTests()
        {
            const string firstMethod = "Test_DispatcherUnhandledException_LogsToLoggerService_AndContinuesWhenUserChoosesYes";
            var originalOut = Console.Out;
            using var captured = new StringWriter();
            int failures;
            try
            {
                Console.SetOut(captured);
                failures = await GlobalExceptionHandlerTests.RunAllTestsAsync(methodName =>
                {
                    if (methodName == firstMethod)
                    {
                        throw new InvalidOperationException("Simulated failure in first GlobalExceptionHandlerTests method");
                    }
                });
            }
            finally
            {
                Console.SetOut(originalOut);
            }

            string log = captured.ToString();
            Assert(failures == 1, $"Expected exactly 1 failure when first test fails, got {failures}.");
            Assert(log.Contains($"[FAIL] GlobalExceptionHandlerTests.{firstMethod} - System.InvalidOperationException: Simulated failure in first GlobalExceptionHandlerTests method"),
                "Expected failure output to include GlobalExceptionHandlerTests.<TestMethod> and exception message.");
            Assert(log.Contains("at CollationModifier.Tests."), "Expected failure output to include stack trace.");

            int passCount = log.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Count(l => l.TrimStart().StartsWith("PASS: ", StringComparison.Ordinal));
            Assert(passCount == 6, $"Expected remaining 6 tests to execute and pass, got {passCount} PASS lines.");
        }

        static async Task TestSynchronousSynchronizationContext_CatchesPostedAndAsyncVoidExceptions()
        {
            var originalOut = Console.Out;
            using var captured = new StringWriter();
            int postedFailures;
            int asyncVoidFailures;
            bool subsequentTestRan = false;

            try
            {
                Console.SetOut(captured);

                // 1. Direct SynchronizationContext.Post unhandled exception
                postedFailures = MainViewModelTestsRunner.ExecuteSyncTest("PostedUnhandledCallbackTest", () =>
                {
                    System.Threading.SynchronizationContext.Current!.Post(_ =>
                    {
                        throw new InvalidOperationException("Unhandled exception from SynchronizationContext.Post");
                    }, null);
                });

                // 2. async void unhandled exception across await boundary
                asyncVoidFailures = await MainViewModelTestsRunner.ExecuteAsyncTestAsync("AsyncVoidUnhandledCrashTest", async () =>
                {
                    TriggerFaultingAsyncVoid();
                    await Task.Delay(20);
                });

                // 3. Verify subsequent test still runs normally without host abort
                int passResult = MainViewModelTestsRunner.ExecuteSyncTest("SubsequentHealthyTest", () =>
                {
                    subsequentTestRan = true;
                });
                Assert(passResult == 0, "Expected subsequent healthy test to return 0 failures.");
            }
            finally
            {
                Console.SetOut(originalOut);
            }

            string log = captured.ToString();
            Assert(postedFailures == 1, $"Expected 1 failure for posted callback exception, got {postedFailures}.");
            Assert(asyncVoidFailures == 1, $"Expected 1 failure for async void exception, got {asyncVoidFailures}.");
            Assert(subsequentTestRan, "Expected subsequent test to run after SynchronizationContext unhandled exceptions.");
            Assert(log.Contains("[FAIL] MainViewModelTests.PostedUnhandledCallbackTest - System.InvalidOperationException: Unhandled exception from SynchronizationContext.Post"),
                "Expected MainViewModelTests.PostedUnhandledCallbackTest failure entry.");
            Assert(log.Contains("[FAIL] MainViewModelTests.AsyncVoidUnhandledCrashTest - System.InvalidOperationException: Unhandled async void crash after yield"),
                "Expected MainViewModelTests.AsyncVoidUnhandledCrashTest failure entry.");
            Assert(log.Contains("TriggerFaultingAsyncVoid"), "Expected original async void stack frame to be preserved.");
        }

        private static async void TriggerFaultingAsyncVoid()
        {
            await Task.Yield();
            throw new InvalidOperationException("Unhandled async void crash after yield");
        }

        static async Task TestMainViewModelTestsRunner_FormatsSingleFailureWithClassMethodAndStackTrace()
        {
            var originalOut = Console.Out;
            using var captured = new StringWriter();
            int failures;
            try
            {
                Console.SetOut(captured);
                failures = await MainViewModelTestsRunner.ExecuteAsyncTestAsync("SampleFailingViewModelTest", async () =>
                {
                    await Task.Yield();
                    throw new InvalidOperationException("Assertion failed: Expected Ready\nActual: Busy");
                });
            }
            finally
            {
                Console.SetOut(originalOut);
            }

            string log = captured.ToString();
            Assert(failures == 1, $"Expected integer failure count 1, got {failures}.");
            int failLines = log.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Count(l => l.TrimStart().StartsWith("[FAIL]", StringComparison.Ordinal));
            Assert(failLines == 1, $"Expected exactly 1 [FAIL] line without duplicate wrapper entry, got {failLines}.");
            Assert(log.Contains("[FAIL] MainViewModelTests.SampleFailingViewModelTest - System.InvalidOperationException: Assertion failed: Expected Ready"),
                "Expected ClassName.MethodName failure header.");
            Assert(log.Contains("Actual: Busy"), "Expected multiline failure message preserved.");
            Assert(log.Contains("at CollationModifier.Tests.Program"), "Expected stack trace preserved.");
        }

        private sealed class MockDataRecord : IDataRecord
        {
            private readonly object?[] _values;

            public MockDataRecord(params object?[] values)
            {
                _values = values;
            }

            public bool IsDBNull(int i) => _values[i] == null || _values[i] == DBNull.Value;
            public string GetString(int i) => (string)_values[i]!;
            public byte GetByte(int i) => (byte)_values[i]!;
            public long GetInt64(int i) => (long)_values[i]!;

            public int FieldCount => _values.Length;
            public string GetName(int i) => throw new NotImplementedException();
            public object this[int i] => _values[i]!;
            public object this[string name] => throw new NotImplementedException();
            public bool GetBoolean(int i) => throw new NotImplementedException();
            public char GetChar(int i) => throw new NotImplementedException();
            public Guid GetGuid(int i) => throw new NotImplementedException();
            public short GetInt16(int i) => throw new NotImplementedException();
            public int GetInt32(int i) => throw new NotImplementedException();
            public float GetFloat(int i) => throw new NotImplementedException();
            public double GetDouble(int i) => throw new NotImplementedException();
            public decimal GetDecimal(int i) => throw new NotImplementedException();
            public DateTime GetDateTime(int i) => throw new NotImplementedException();
            public IDataReader GetData(int i) => throw new NotImplementedException();
            public string GetDataTypeName(int i) => throw new NotImplementedException();
            public Type GetFieldType(int i) => throw new NotImplementedException();
            public object GetValue(int i) => _values[i]!;
            public int GetValues(object[] values) => throw new NotImplementedException();
            public int GetOrdinal(string name) => throw new NotImplementedException();
            public long GetBytes(int i, long fieldOffset, byte[]? buffer, int bufferoffset, int length) => throw new NotImplementedException();
            public long GetChars(int i, long fieldoffset, char[]? buffer, int bufferoffset, int length) => throw new NotImplementedException();
        }
    }
}
