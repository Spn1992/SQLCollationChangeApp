using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using MSBuildDiagnosticPatcher.Models;
using MSBuildDiagnosticPatcher.Parsers;
using MSBuildDiagnosticPatcher.Patcher;
using MSBuildDiagnosticPatcher.Reporting;

namespace MSBuildDiagnosticPatcher
{
    public class Program
    {
        public static int Main(string[] args)
        {
            if (args.Length == 0)
            {
                PrintHelp();
                return 0;
            }

            string logFilePath = string.Empty;
            string outputDir = Path.Combine(Directory.GetCurrentDirectory(), "build-diagnostics");
            string? projectRoot = null;
            bool applyPatches = false;
            bool autoConfirm = false;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "-h" || arg == "--help")
                {
                    PrintHelp();
                    return 0;
                }
                else if (arg == "-o" || arg == "--output-dir")
                {
                    if (i + 1 < args.Length && args[i + 1] != "-h" && args[i + 1] != "--help")
                    {
                        outputDir = args[++i];
                    }
                }
                else if (arg == "-p" || arg == "--project-root")
                {
                    if (i + 1 < args.Length && args[i + 1] != "-h" && args[i + 1] != "--help")
                    {
                        projectRoot = args[++i];
                    }
                }
                else if (arg == "-a" || arg == "--apply")
                {
                    applyPatches = true;
                }
                else if (arg == "-y" || arg == "--yes")
                {
                    autoConfirm = true;
                }
                else if (!arg.StartsWith("-") && string.IsNullOrEmpty(logFilePath))
                {
                    logFilePath = arg;
                }
            }

            if (string.IsNullOrWhiteSpace(logFilePath))
            {
                Console.WriteLine("[ERROR] No input log file specified.");
                PrintHelp();
                return 1;
            }

            if (!File.Exists(logFilePath))
            {
                Console.WriteLine($"[ERROR] Log file not found: {logFilePath}");
                return 1;
            }

            var stopwatch = Stopwatch.StartNew();

            Console.WriteLine($"[INFO] Parsing build & test execution log: {logFilePath}...");
            var msbuildParser = new MSBuildLogParser();
            var testParser = new TestExecutionLogParser();

            List<CompilerDiagnostic> diagnostics;
            List<TestFailure> testFailures;
            using (var reader = new StreamReader(logFilePath))
            {
                (diagnostics, testFailures) = LogStreamParser.Parse(reader, msbuildParser, testParser);
            }

            stopwatch.Stop();

            Console.WriteLine($"[INFO] Parsed log in {stopwatch.ElapsedMilliseconds} ms: {diagnostics.Count} diagnostics, {testFailures.Count} test failures.");

            if (!PathBoundary.TryNormalizeProjectRoot(projectRoot, out string canonicalProjectRoot))
            {
                Console.WriteLine($"[ERROR] Invalid project root: {projectRoot}");
                return 1;
            }

            var patchResolver = new InterfaceDefinitionResolver();
            var patchGenerator = new PatchGenerator(patchResolver);
            var patchCandidates = patchGenerator.GeneratePatches(diagnostics, canonicalProjectRoot);

            var report = new DiagnosticReport
            {
                SourceLogPath = Path.GetFullPath(logFilePath),
                GeneratedAt = DateTime.UtcNow,
                ParseDuration = stopwatch.Elapsed,
                Diagnostics = diagnostics,
                TestFailures = testFailures,
                CandidatePatches = patchCandidates
            };

            var reporter = new ReportGenerator();
            reporter.PrintConsoleSummary(report);
            reporter.WriteReportFiles(report, outputDir);
            Console.WriteLine($"[INFO] Diagnostic reports and patches written to: {Path.GetFullPath(outputDir)}");

            if (applyPatches && patchCandidates.Count > 0)
            {
                Console.WriteLine("\n[INFO] Applying candidate remediation patches...");
                var applicator = new PatchApplicator(canonicalProjectRoot);
                var originalFileBytes = new Dictionary<string, byte[]>(PathBoundary.PathComparer);

                foreach (var patch in patchCandidates)
                {
                    if (!string.IsNullOrWhiteSpace(patch.TargetFilePath) &&
                        PathBoundary.HasExtension(patch.TargetFilePath, ".cs") &&
                        PathBoundary.TryResolveConfinedPath(patch.TargetFilePath, canonicalProjectRoot, out string fullTargetPath) &&
                        PathBoundary.HasExtension(fullTargetPath, ".cs") &&
                        File.Exists(fullTargetPath))
                    {
                        if (!originalFileBytes.ContainsKey(fullTargetPath))
                        {
                            originalFileBytes[fullTargetPath] = File.ReadAllBytes(fullTargetPath);
                        }
                    }

                    applicator.ApplyPatch(patch, requireConfirmation: !autoConfirm);
                }

                var appliedByProject = new Dictionary<string, List<PatchCandidate>>(PathBoundary.PathComparer);
                foreach (var patch in patchCandidates)
                {
                    if (!patch.IsApplied)
                    {
                        continue;
                    }

                    string? enclosingCsproj = PatchApplicator.FindEnclosingProject(patch.TargetFilePath, canonicalProjectRoot);
                    if (string.IsNullOrEmpty(enclosingCsproj))
                    {
                        continue;
                    }

                    if (!appliedByProject.TryGetValue(enclosingCsproj, out var projectPatches))
                    {
                        projectPatches = new List<PatchCandidate>();
                        appliedByProject[enclosingCsproj] = projectPatches;
                    }
                    projectPatches.Add(patch);
                }

                foreach (var kvp in appliedByProject)
                {
                    string csprojPath = kvp.Key;
                    var projectPatches = kvp.Value;

                    Console.WriteLine($"[INFO] Verifying compilation for '{csprojPath}'...");
                    if (applicator.VerifyProjectBuild(csprojPath, out string buildOutput))
                    {
                        Console.WriteLine($"[SUCCESS] Build verification succeeded for '{csprojPath}'.");
                        continue;
                    }

                    Console.WriteLine($"[ERROR] Build verification failed for '{csprojPath}'. Rolling back applied patches...");
                    var restoredFiles = new HashSet<string>(PathBoundary.PathComparer);
                    foreach (var patch in projectPatches)
                    {
                        patch.IsApplied = false;
                        if (!string.IsNullOrWhiteSpace(patch.TargetFilePath) &&
                            PathBoundary.HasExtension(patch.TargetFilePath, ".cs") &&
                            PathBoundary.TryResolveConfinedPath(patch.TargetFilePath, canonicalProjectRoot, out string fullTargetPath) &&
                            PathBoundary.HasExtension(fullTargetPath, ".cs"))
                        {
                            if (restoredFiles.Add(fullTargetPath) &&
                                originalFileBytes.TryGetValue(fullTargetPath, out var originalBytes))
                            {
                                File.WriteAllBytes(fullTargetPath, originalBytes);
                                Console.WriteLine($"[INFO] Rolled back '{fullTargetPath}' to original contents.");
                            }
                        }
                    }
                }

                reporter.WriteReportFiles(report, outputDir);
                Console.WriteLine("[INFO] Updated diagnostic reports and candidate statuses on disk after patch application.");
            }

            // Return non-zero if errors or failures were found
            return (report.UnresolvedErrorCount > 0 || report.FailureCount > 0) ? 1 : 0;
        }

        private static void PrintHelp()
        {
            Console.WriteLine(@"MSBuild Log Diagnostic Parser and Patch Generator Utility

Usage:
  dotnet run --project MSBuildDiagnosticPatcher -- <log-file> [options]

Arguments:
  <log-file>                     Path to MSBuild stdout log or test runner output file.

Options:
  -o, --output-dir <directory>   Directory to write diagnostic reports and patch files (default: ./build-diagnostics)
  -p, --project-root <directory> Project root directory for resolving interface files (default: current directory)
  -a, --apply                    Apply candidate patches to source files
  -y, --yes                      Automatically confirm patch application without prompting
  -h, --help                     Show command line help
");
        }
    }
}
