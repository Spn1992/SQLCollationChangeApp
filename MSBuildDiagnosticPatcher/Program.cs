using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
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
            return RunWithApplicator(args, customApplicator: null);
        }

        internal static int RunWithApplicator(string[] args, PatchApplicator? customApplicator)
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
            bool reportOnly = false;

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
                else if (arg == "--report-only")
                {
                    reportOnly = true;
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

            if (!reportOnly && applyPatches && patchCandidates.Count > 0)
            {
                Console.WriteLine("\n[INFO] Applying candidate remediation patches...");
                PatchApplicator applicator;
                if (customApplicator != null)
                {
                    customApplicator.BindProjectRootIfDefault(canonicalProjectRoot);
                    applicator = customApplicator;
                }
                else
                {
                    applicator = new PatchApplicator(canonicalProjectRoot);
                }

                ApplyAndVerifyCandidates(patchCandidates, applicator, canonicalProjectRoot, autoConfirm);

                reporter.PrintConsoleSummary(report);
                reporter.WriteReportFiles(report, outputDir);
                Console.WriteLine("[INFO] Updated diagnostic reports and candidate statuses on disk after patch application.");
            }

            if (reportOnly)
            {
                return 0;
            }

            // Return non-zero if errors or failures were found
            return (report.UnresolvedErrorCount > 0 || report.FailureCount > 0) ? 1 : 0;
        }

        internal static void ApplyAndVerifyCandidates(
            IReadOnlyList<PatchCandidate> patchCandidates,
            PatchApplicator applicator,
            string canonicalProjectRoot,
            bool autoConfirm)
        {
            var pathComparer = PathBoundary.PathComparer;
            var originalFileContents = new Dictionary<string, (string Content, Encoding Encoding)>(pathComparer);

            applicator.ApplyPatches(patchCandidates, requireConfirmation: !autoConfirm, originalFileContents);

            var appliedByProject = new Dictionary<string, List<PatchCandidate>>(pathComparer);
            foreach (var patch in patchCandidates)
            {
                if (!patch.IsApplied)
                {
                    continue;
                }

                string? verificationCsproj = ResolveVerificationProject(patch, canonicalProjectRoot, applicator);
                if (string.IsNullOrEmpty(verificationCsproj) ||
                    !PathBoundary.HasExtension(verificationCsproj, ".csproj") ||
                    !PathBoundary.TryResolveConfinedPath(verificationCsproj, canonicalProjectRoot, out string confinedCsproj) ||
                    !PathBoundary.HasExtension(confinedCsproj, ".csproj"))
                {
                    continue;
                }

                string normalizedCsproj = ProjectBuildGraph.NormalizeProjectPath(confinedCsproj);
                if (!appliedByProject.TryGetValue(normalizedCsproj, out var projectPatches))
                {
                    projectPatches = new List<PatchCandidate>();
                    appliedByProject[normalizedCsproj] = projectPatches;
                }
                projectPatches.Add(patch);
            }

            if (appliedByProject.Count == 0)
            {
                return;
            }

            ProjectVerificationPlan plan = ProjectBuildGraph.BuildVerificationPlan(appliedByProject);
            var evaluatedProjects = new HashSet<string>(pathComparer);
            var rolledBackProjects = new HashSet<string>(pathComparer);

            foreach (string rootCsproj in plan.RootProjects)
            {
                if (evaluatedProjects.Contains(rootCsproj))
                {
                    continue;
                }

                IReadOnlyList<string> subgraph = plan.SubgraphByRoot.TryGetValue(rootCsproj, out var sub)
                    ? sub
                    : new[] { rootCsproj };

                if (VerifySingleProject(rootCsproj, appliedByProject, applicator))
                {
                    foreach (string coveredProject in subgraph)
                    {
                        evaluatedProjects.Add(coveredProject);
                    }
                    continue;
                }

                // Determine whether any upstream patched projects in this root's subgraph have not yet been verified
                bool hasUnevaluatedUpstream = subgraph.Any(p =>
                    !pathComparer.Equals(p, rootCsproj) && !evaluatedProjects.Contains(p));

                if (!hasUnevaluatedUpstream)
                {
                    Console.WriteLine($"[ERROR] Build verification failed for '{rootCsproj}'. Rolling back applied patches...");
                    RollbackProjectPatches(rootCsproj, canonicalProjectRoot, appliedByProject, originalFileContents);
                    evaluatedProjects.Add(rootCsproj);
                    rolledBackProjects.Add(rootCsproj);
                    continue;
                }

                Console.WriteLine($"[WARN] Root build verification failed for '{rootCsproj}'. Verifying subgraph projects in dependency order...");
                var rolledBackDuringSubgraph = new HashSet<string>(pathComparer);

                foreach (string subProject in subgraph)
                {
                    if (evaluatedProjects.Contains(subProject))
                    {
                        continue;
                    }

                    if (pathComparer.Equals(subProject, rootCsproj))
                    {
                        // Re-verify the root project only if at least one transitive upstream dependency rolled back since the failed root build
                        bool anyTransitiveUpstreamRolledBack =
                            plan.TransitiveReferencesByProject.TryGetValue(rootCsproj, out var transRefs) &&
                            rolledBackDuringSubgraph.Any(rb => transRefs.Contains(rb));

                        if (!anyTransitiveUpstreamRolledBack)
                        {
                            Console.WriteLine($"[ERROR] Build verification failed for '{rootCsproj}'. Rolling back applied patches...");
                            RollbackProjectPatches(rootCsproj, canonicalProjectRoot, appliedByProject, originalFileContents);
                            evaluatedProjects.Add(rootCsproj);
                            rolledBackProjects.Add(rootCsproj);
                            continue;
                        }
                    }

                    if (VerifySingleProject(subProject, appliedByProject, applicator))
                    {
                        evaluatedProjects.Add(subProject);
                    }
                    else
                    {
                        Console.WriteLine($"[ERROR] Build verification failed for '{subProject}'. Rolling back applied patches...");
                        RollbackProjectPatches(subProject, canonicalProjectRoot, appliedByProject, originalFileContents);
                        evaluatedProjects.Add(subProject);
                        rolledBackProjects.Add(subProject);
                        rolledBackDuringSubgraph.Add(subProject);
                    }
                }
            }
        }

        private static bool VerifySingleProject(
            string csprojPath,
            IReadOnlyDictionary<string, List<PatchCandidate>> appliedByProject,
            PatchApplicator applicator)
        {
            var distinctTfms = appliedByProject.TryGetValue(csprojPath, out var projectPatches)
                ? CollectDistinctTargetFrameworks(projectPatches)
                : new List<string>();

            if (distinctTfms.Count == 0)
            {
                Console.WriteLine($"[INFO] Verifying compilation for '{csprojPath}'...");
                if (applicator.VerifyProjectBuild(csprojPath, out string buildOutput))
                {
                    Console.WriteLine($"[SUCCESS] Build verification succeeded for '{csprojPath}'.");
                    return true;
                }

                LogVerificationFailureOutput(buildOutput);
                return false;
            }

            bool allSucceeded = true;
            foreach (string tfm in distinctTfms)
            {
                Console.WriteLine($"[INFO] Verifying compilation for '{csprojPath}' ({tfm})...");
                if (applicator.VerifyProjectBuild(csprojPath, tfm, out string buildOutput))
                {
                    Console.WriteLine($"[SUCCESS] Build verification succeeded for '{csprojPath}' ({tfm}).");
                }
                else
                {
                    allSucceeded = false;
                    LogVerificationFailureOutput(buildOutput);
                }
            }

            return allSucceeded;
        }

        private static string? ResolveVerificationProject(
            PatchCandidate patch,
            string root,
            PatchApplicator applicator)
        {
            string? candidateProject = PatchGenerator.ResolveProjectFilePath(patch.ProjectPath, root);
            if (!string.IsNullOrWhiteSpace(candidateProject) &&
                !PatchApplicator.IsWpfTempProject(candidateProject) &&
                File.Exists(candidateProject))
            {
                return candidateProject;
            }

            return applicator.ResolveEnclosingProject(patch.TargetFilePath);
        }

        private static List<string> CollectDistinctTargetFrameworks(List<PatchCandidate> patches)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var patch in patches)
            {
                if (patch.TargetFrameworks != null)
                {
                    foreach (string tfm in patch.TargetFrameworks)
                    {
                        if (!string.IsNullOrWhiteSpace(tfm) && seen.Add(tfm.Trim()))
                        {
                            result.Add(tfm.Trim());
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(patch.TargetFramework) && seen.Add(patch.TargetFramework.Trim()))
                {
                    result.Add(patch.TargetFramework.Trim());
                }

                var (_, parsedTfm) = PatchGenerator.ParseProjectPathMetadata(patch.ProjectPath);
                if (!string.IsNullOrWhiteSpace(parsedTfm) && seen.Add(parsedTfm!.Trim()))
                {
                    result.Add(parsedTfm!.Trim());
                }
            }

            return result;
        }

        private static void LogVerificationFailureOutput(string? buildOutput)
        {
            if (string.IsNullOrWhiteSpace(buildOutput))
            {
                return;
            }

            foreach (string rawLine in buildOutput.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None))
            {
                string trimmed = rawLine.Trim();
                if (trimmed.Length > 0)
                {
                    Console.WriteLine($"  [VERIFY] {trimmed}");
                }
            }
        }

        private static void RollbackProjectPatches(
            string csprojPath,
            string canonicalProjectRoot,
            IReadOnlyDictionary<string, List<PatchCandidate>> appliedByProject,
            IReadOnlyDictionary<string, (string Content, Encoding Encoding)> originalFileContents)
        {
            if (!appliedByProject.TryGetValue(csprojPath, out var projectPatches))
            {
                return;
            }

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
                        originalFileContents.TryGetValue(fullTargetPath, out var originalSnapshot))
                    {
                        File.WriteAllText(fullTargetPath, originalSnapshot.Content, originalSnapshot.Encoding);
                        Console.WriteLine($"[INFO] Rolled back '{fullTargetPath}' to original contents.");
                    }
                }
            }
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
  --report-only                  Write diagnostic reports and candidate patches and exit with code 0
  -h, --help                     Show command line help
");
        }
    }
}
