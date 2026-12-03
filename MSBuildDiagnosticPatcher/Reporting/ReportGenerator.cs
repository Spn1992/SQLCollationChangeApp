using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MSBuildDiagnosticPatcher.Models;

namespace MSBuildDiagnosticPatcher.Reporting
{
    public class ReportGenerator
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        private static readonly Regex LineBreakRegex = new Regex(
            @"\r\n|\r|\n",
            RegexOptions.Compiled | RegexOptions.NonBacktracking,
            RegexTimeout);

        private static readonly char[] InvalidPatchFileNameChars = { '/', '\\', ':', '\0' };

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public string GenerateMarkdownReport(DiagnosticReport report)
        {
            var (errorCount, warningCount) = report.GetSeverityCounts();
            int appliedPatchCount = CountAppliedPatches(report.CandidatePatches);
            var sb = new StringBuilder();
            sb.AppendLine("# MSBuild Log Diagnostic Report");
            sb.AppendLine();
            sb.AppendLine($"- **Source Log**: {FormatInlineCodeSpan(report.SourceLogPath)}");
            sb.AppendLine($"- **Generated At**: `{report.GeneratedAt:yyyy-MM-dd HH:mm:ss} UTC`");
            sb.AppendLine($"- **Parse Duration**: `{report.ParseDuration.TotalMilliseconds:F1} ms`");
            sb.AppendLine($"- **Roslyn Errors**: `{errorCount}`");
            sb.AppendLine($"- **Unresolved Errors**: `{report.UnresolvedErrorCount}`");
            sb.AppendLine($"- **Roslyn Warnings**: `{warningCount}`");
            sb.AppendLine($"- **Failed Tests**: `{report.FailureCount}`");
            sb.AppendLine($"- **Candidate Patches**: `{report.PatchCount}`");
            sb.AppendLine($"- **Applied Patches**: `{appliedPatchCount}`");
            sb.AppendLine();

            // Roslyn Diagnostics Table
            sb.AppendLine("## 1. Compiler Diagnostics");
            sb.AppendLine();
            if (report.Diagnostics.Count == 0)
            {
                sb.AppendLine("No compiler diagnostics detected in the log.");
            }
            else
            {
                sb.AppendLine("| Code | Severity | File | Line:Col | Message |");
                sb.AppendLine("| :--- | :--- | :--- | :--- | :--- |");
                foreach (var diag in report.Diagnostics)
                {
                    string file = Path.GetFileName(diag.FilePath);
                    string loc = diag.LineNumber > 0 ? $"{diag.LineNumber}:{diag.ColumnNumber}" : "-";
                    string cleanMsg = FormatMarkdownTableCell(diag.Message);
                    sb.AppendLine($"| {FormatInlineCodeSpan(diag.Code, escapePipes: true)} | {FormatInlineCodeSpan(diag.Severity.ToString(), escapePipes: true)} | {FormatInlineCodeSpan(file, escapePipes: true)} | {FormatInlineCodeSpan(loc, escapePipes: true)} | {cleanMsg} |");
                }
            }
            sb.AppendLine();

            // Test Failures Section
            sb.AppendLine("## 2. Test Execution Failures");
            sb.AppendLine();
            if (report.TestFailures.Count == 0)
            {
                sb.AppendLine("No test runner failures detected in the log.");
            }
            else
            {
                sb.AppendLine("| Test Suite / Class | Test Method | Failure Message |");
                sb.AppendLine("| :--- | :--- | :--- |");
                foreach (var tf in report.TestFailures)
                {
                    string classSpan = FormatInlineCodeSpan(tf.TestClass, escapePipes: true);
                    string method = string.IsNullOrWhiteSpace(tf.TestMethod)
                        ? "-"
                        : FormatInlineCodeSpan(tf.TestMethod, escapePipes: true);
                    string cleanMsg = FormatMarkdownTableCell(tf.AssertionFailureMessage);
                    sb.AppendLine($"| {classSpan} | {method} | {cleanMsg} |");
                }

                sb.AppendLine();
                sb.AppendLine("### Failure Details");
                sb.AppendLine();
                foreach (var tf in report.TestFailures)
                {
                    string methodSuffix = string.IsNullOrWhiteSpace(tf.TestMethod)
                        ? string.Empty
                        : $".{FormatInlineCodeSpan(tf.TestMethod)}";
                    sb.AppendLine($"#### {FormatInlineCodeSpan(tf.TestClass)}{methodSuffix}");
                    sb.AppendLine("**Assertion / Error:**");
                    AppendFencedCodeBlock(sb, tf.AssertionFailureMessage);
                    if (!string.IsNullOrWhiteSpace(tf.StackTrace))
                    {
                        sb.AppendLine("**Stack Trace:**");
                        AppendFencedCodeBlock(sb, tf.StackTrace);
                    }
                    sb.AppendLine();
                }
            }
            sb.AppendLine();

            // Candidate Patches Section
            sb.AppendLine("## 3. Candidate Remediation Patches");
            sb.AppendLine();
            if (report.CandidatePatches.Count == 0)
            {
                sb.AppendLine("No automated patches generated for detected diagnostics.");
            }
            else
            {
                foreach (var patch in report.CandidatePatches)
                {
                    string patchStatus = patch.IsApplied ? "Applied" : "Not Applied";
                    sb.AppendLine($"### Patch: {FormatInlineCodeSpan(patch.PatchFileName)}");
                    sb.AppendLine($"- **Status**: `{patchStatus}`");
                    sb.AppendLine($"- **Target File**: {FormatInlineCodeSpan(patch.TargetFilePath)}");
                    sb.AppendLine($"- **Interface**: {FormatInlineCodeSpan(patch.InterfaceName)}");
                    sb.AppendLine($"- **Target Type**: {FormatInlineCodeSpan(patch.TargetTypeName)}");
                    sb.AppendLine($"- **Diagnostic Code**: {FormatInlineCodeSpan(patch.DiagnosticCode)}");
                    sb.AppendLine($"- **Resolved Errors**: `{patch.ResolvedErrorCount}`");
                    sb.AppendLine($"- **Description**: {FormatMarkdownTableCell(patch.Description)}");
                    sb.AppendLine();
                    AppendFencedCodeBlock(sb, patch.UnifiedDiff, "diff");
                    sb.AppendLine();
                }
            }

            return sb.ToString();
        }

        public string GenerateJsonReport(DiagnosticReport report)
        {
            return JsonSerializer.Serialize(report, JsonOptions);
        }

        private static int GetMaxBacktickRun(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return 0;
            }

            int maxRun = 0;
            int currentRun = 0;
            foreach (char c in value)
            {
                if (c == '`')
                {
                    currentRun++;
                    if (currentRun > maxRun)
                    {
                        maxRun = currentRun;
                    }
                }
                else
                {
                    currentRun = 0;
                }
            }

            return maxRun;
        }

        private static string FormatInlineCodeSpan(string? value, bool escapePipes = false)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "` `";
            }

            string sanitized = ReplaceLineBreaks(value);
            if (escapePipes && sanitized.IndexOf('|') >= 0)
            {
                var pipeBuilder = new StringBuilder(sanitized.Length + 4);
                int backslashRun = 0;
                foreach (char c in sanitized)
                {
                    if (c == '\\')
                    {
                        backslashRun++;
                        pipeBuilder.Append(c);
                    }
                    else if (c == '|')
                    {
                        if (backslashRun % 2 == 0)
                        {
                            pipeBuilder.Append('\\');
                        }
                        pipeBuilder.Append('|');
                        backslashRun = 0;
                    }
                    else
                    {
                        backslashRun = 0;
                        pipeBuilder.Append(c);
                    }
                }

                sanitized = pipeBuilder.ToString();
            }

            string fence = new string('`', GetMaxBacktickRun(sanitized) + 1);
            bool needsSpacePadding = sanitized[0] == '`'
                || sanitized[sanitized.Length - 1] == '`'
                || (sanitized[0] == ' ' && sanitized[sanitized.Length - 1] == ' ' && sanitized.Trim(' ').Length > 0);

            return needsSpacePadding
                ? $"{fence} {sanitized} {fence}"
                : $"{fence}{sanitized}{fence}";
        }

        private static void AppendFencedCodeBlock(StringBuilder sb, string? content, string language = "")
        {
            string body = content ?? string.Empty;
            string fence = new string('`', Math.Max(3, GetMaxBacktickRun(body) + 1));
            sb.AppendLine(string.IsNullOrEmpty(language) ? fence : $"{fence}{language}");
            if (body.Length > 0)
            {
                sb.Append(body);
                if (!body.EndsWith('\n'))
                {
                    sb.AppendLine();
                }
            }

            sb.AppendLine(fence);
        }

        private static string ReplaceLineBreaks(string value)
        {
            try
            {
                return LineBreakRegex.Replace(value, " ");
            }
            catch (RegexMatchTimeoutException)
            {
                return value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
            }
        }

        private static string FormatMarkdownTableCell(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            string singleLine = ReplaceLineBreaks(value).Trim();
            if (singleLine.Length == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(singleLine.Length + 16);
            foreach (char c in singleLine)
            {
                switch (c)
                {
                    case '&':
                        sb.Append("&amp;");
                        break;
                    case '<':
                        sb.Append("&lt;");
                        break;
                    case '>':
                        sb.Append("&gt;");
                        break;
                    case '\\':
                    case '`':
                    case '*':
                    case '_':
                    case '[':
                    case ']':
                    case '(':
                    case ')':
                    case '!':
                    case '~':
                    case '|':
                        sb.Append('\\');
                        sb.Append(c);
                        break;
                    default:
                        sb.Append(c);
                        break;
                }
            }

            return sb.ToString();
        }

        public void PrintConsoleSummary(DiagnosticReport report)
        {
            var (errorCount, warningCount) = report.GetSeverityCounts();
            int appliedPatchCount = CountAppliedPatches(report.CandidatePatches);

            Console.WriteLine("=================================================");
            Console.WriteLine(" MSBuild Log Diagnostic & Patch Generator Report");
            Console.WriteLine("=================================================");
            Console.WriteLine($" Source Log:       {report.SourceLogPath}");
            Console.WriteLine($" Parse Duration:   {report.ParseDuration.TotalMilliseconds:F1} ms");
            Console.WriteLine($" Compiler Errors:  {errorCount}");
            Console.WriteLine($" Unresolved Errors:{report.UnresolvedErrorCount}");
            Console.WriteLine($" Compiler Warnings:{warningCount}");
            Console.WriteLine($" Test Failures:    {report.FailureCount}");
            Console.WriteLine($" Patches Created:  {report.PatchCount}");
            Console.WriteLine($" Patches Applied:  {appliedPatchCount}");
            Console.WriteLine("-------------------------------------------------");

            if (errorCount > 0)
            {
                Console.WriteLine("\n[Compiler Errors]");
                foreach (var err in report.Diagnostics)
                {
                    if (err.Severity == DiagnosticSeverity.Error)
                    {
                        Console.WriteLine($"  [{err.Code}] {err.FilePath}({err.LineNumber},{err.ColumnNumber}): {err.Message}");
                    }
                }
            }

            if (report.FailureCount > 0)
            {
                Console.WriteLine("\n[Test Failures]");
                foreach (var tf in report.TestFailures)
                {
                    string name = string.IsNullOrEmpty(tf.TestMethod) ? tf.TestClass : $"{tf.TestClass}.{tf.TestMethod}";
                    Console.WriteLine($"  [TEST-FAILURE] {name}: {tf.AssertionFailureMessage}");
                }
            }

            if (report.PatchCount > 0)
            {
                Console.WriteLine("\n[Generated Candidate Patches]");
                foreach (var patch in report.CandidatePatches)
                {
                    string patchStatus = patch.IsApplied ? "Applied" : "Not Applied";
                    Console.WriteLine($"  [PATCH] {patch.PatchFileName} -> {patch.TargetFilePath} (Status: {patchStatus}, Resolved Errors: {patch.ResolvedErrorCount})");
                }
            }
            Console.WriteLine("=================================================");
        }

        public void WriteReportFiles(DiagnosticReport report, string outputDir)
        {
            ArgumentNullException.ThrowIfNull(report);
            Directory.CreateDirectory(outputDir);

            string fullOutputDir = Path.GetFullPath(outputDir);
            string outputDirPrefix = fullOutputDir.EndsWith(Path.DirectorySeparatorChar)
                ? fullOutputDir
                : fullOutputDir + Path.DirectorySeparatorChar;

            var validatedPatches = new List<(string FilePath, string UnifiedDiff)>(report.CandidatePatches.Count);
            foreach (var patch in report.CandidatePatches)
            {
                if (patch == null)
                {
                    throw new ArgumentException("Candidate patch entry cannot be null.", nameof(report));
                }

                string patchPath = ResolveValidatedPatchFilePath(fullOutputDir, outputDirPrefix, patch.PatchFileName);
                validatedPatches.Add((patchPath, patch.UnifiedDiff));
            }

            foreach (string existingPatchFile in Directory.EnumerateFiles(fullOutputDir, "*.patch", SearchOption.TopDirectoryOnly))
            {
                if (existingPatchFile.EndsWith(".patch", StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(existingPatchFile);
                }
            }

            // Write markdown report
            string mdPath = Path.Combine(fullOutputDir, "diagnostic-report.md");
            File.WriteAllText(mdPath, GenerateMarkdownReport(report));

            // Write json report
            string jsonPath = Path.Combine(fullOutputDir, "diagnostic-report.json");
            File.WriteAllText(jsonPath, GenerateJsonReport(report));

            // Write each patch file
            foreach (var (patchPath, unifiedDiff) in validatedPatches)
            {
                File.WriteAllText(patchPath, unifiedDiff);
            }
        }

        private static int CountAppliedPatches(IReadOnlyList<PatchCandidate> patches)
        {
            int count = 0;
            foreach (var patch in patches)
            {
                if (patch.IsApplied)
                {
                    count++;
                }
            }

            return count;
        }

        private static string ResolveValidatedPatchFilePath(string fullOutputDir, string outputDirPrefix, string? patchFileName)
        {
            if (string.IsNullOrWhiteSpace(patchFileName))
            {
                throw new ArgumentException("PatchFileName cannot be null, empty, or whitespace.", nameof(patchFileName));
            }

            if (patchFileName.IndexOfAny(InvalidPatchFileNameChars) >= 0 || Path.IsPathRooted(patchFileName))
            {
                throw new ArgumentException(
                    $"PatchFileName '{patchFileName}' must be a plain file name without path separators or drive specifiers.",
                    nameof(patchFileName));
            }

            string trimmed = patchFileName.Trim();
            if (trimmed.Length != patchFileName.Length || trimmed == "." || trimmed == ".." || trimmed.Trim('.').Length == 0)
            {
                throw new ArgumentException(
                    $"PatchFileName '{patchFileName}' cannot be a relative dot segment or contain leading/trailing whitespace.",
                    nameof(patchFileName));
            }

            string candidatePath = Path.GetFullPath(Path.Combine(fullOutputDir, patchFileName));
            StringComparison pathComparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (!candidatePath.StartsWith(outputDirPrefix, pathComparison))
            {
                throw new ArgumentException(
                    $"PatchFileName '{patchFileName}' resolves outside output directory '{fullOutputDir}'.",
                    nameof(patchFileName));
            }

            string? parentDir = Path.GetDirectoryName(candidatePath);
            if (parentDir == null ||
                !string.Equals(
                    Path.TrimEndingDirectorySeparator(parentDir),
                    Path.TrimEndingDirectorySeparator(fullOutputDir),
                    pathComparison))
            {
                throw new ArgumentException(
                    $"PatchFileName '{patchFileName}' must resolve directly inside output directory '{fullOutputDir}'.",
                    nameof(patchFileName));
            }

            if (!string.Equals(Path.GetFileName(candidatePath), patchFileName, pathComparison))
            {
                throw new ArgumentException(
                    $"PatchFileName '{patchFileName}' is not a canonical file name.",
                    nameof(patchFileName));
            }

            return candidatePath;
        }
    }
}
