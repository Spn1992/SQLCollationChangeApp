using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MSBuildDiagnosticPatcher.Models;

namespace MSBuildDiagnosticPatcher.Patcher
{
    public sealed class BuildVerificationInvocation
    {
        public string ProjectFilePath { get; }
        public IReadOnlyList<string> Arguments { get; }
        public bool UsedNoRestore { get; }
        public bool Succeeded { get; }

        public BuildVerificationInvocation(
            string projectFilePath,
            IReadOnlyList<string> arguments,
            bool usedNoRestore,
            bool succeeded)
        {
            ProjectFilePath = projectFilePath;
            Arguments = arguments;
            UsedNoRestore = usedNoRestore;
            Succeeded = succeeded;
        }
    }

    public class PatchApplicator
    {
        private readonly Dictionary<string, string?> _enclosingProjectDirectoryCache =
            new Dictionary<string, string?>(ProjectBuildGraph.PathComparer);

        private readonly List<BuildVerificationInvocation> _executedBuilds =
            new List<BuildVerificationInvocation>();

        public int DirectoryScanCount { get; private set; }

        public IReadOnlyList<BuildVerificationInvocation> ExecutedBuilds => _executedBuilds;

        internal Func<IReadOnlyList<string>, (int ExitCode, string Output)>? BuildProcessOverride { get; set; }

        public void ClearDirectoryCache()
        {
            _enclosingProjectDirectoryCache.Clear();
            DirectoryScanCount = 0;
        }

        public string? ResolveEnclosingProject(string filePath)
        {
            return FindEnclosingProject(
                filePath,
                _enclosingProjectDirectoryCache,
                dir =>
                {
                    DirectoryScanCount++;
                    return Directory.GetFiles(dir, "*.csproj");
                });
        }

        public bool ApplyPatch(PatchCandidate candidate, bool requireConfirmation = true)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));

            if (!File.Exists(candidate.TargetFilePath))
            {
                Console.WriteLine($"[ERROR] Target file not found: {candidate.TargetFilePath}");
                return false;
            }

            if (requireConfirmation)
            {
                Console.Write($"Apply patch to '{candidate.TargetFilePath}'? [y/N]: ");
                string? response = Console.ReadLine()?.Trim().ToLowerInvariant();
                if (response != "y" && response != "yes")
                {
                    Console.WriteLine("[INFO] Patch application skipped by user.");
                    return false;
                }
            }

            var (source, encoding, _) = PatchGenerator.ReadFileWithEncoding(candidate.TargetFilePath);
            string newline = PatchGenerator.DetectNewline(source);

            var (existingMembers, checkRegion) = ExtractExistingClassMembers(source, candidate.TargetTypeName);
            var candidateEntries = ResolveCandidateMembers(candidate);

            var missingEntries = new List<PatchMemberEntry>();
            foreach (var entry in candidateEntries)
            {
                if (!IsMemberAlreadyPresent(entry, checkRegion, existingMembers))
                {
                    missingEntries.Add(entry);
                }
            }
            if (missingEntries.Count == 0)
            {
                Console.WriteLine($"[INFO] Target file already contains implementation. Skipped: {candidate.TargetFilePath}");
                candidate.IsApplied = true;
                return true;
            }

            int insertPos = PatchGenerator.FindClassInsertionPoint(source, candidate.TargetTypeName);
            if (insertPos < 0)
            {
                Console.WriteLine($"[ERROR] Could not find class '{candidate.TargetTypeName}' insertion point in {candidate.TargetFilePath}");
                return false;
            }

            string normalizedStubs = string.Join(
                newline + newline,
                missingEntries
                    .Select(m => PatchGenerator.NormalizeNewlines(m.GeneratedCode.Trim('\r', '\n'), newline))
                    .Where(code => !string.IsNullOrWhiteSpace(code)));

            if (string.IsNullOrWhiteSpace(normalizedStubs))
            {
                Console.WriteLine($"[INFO] Target file already contains implementation. Skipped: {candidate.TargetFilePath}");
                candidate.IsApplied = true;
                return true;
            }

            string updatedSource = PatchGenerator.SpliceCodeAtInsertionPoint(source, insertPos, normalizedStubs, newline);
            File.WriteAllText(candidate.TargetFilePath, updatedSource, encoding);

            candidate.IsApplied = true;
            Console.WriteLine($"[SUCCESS] Successfully applied patch to '{candidate.TargetFilePath}'.");
            return true;
        }

        private static List<PatchMemberEntry> ResolveCandidateMembers(PatchCandidate candidate)
        {
            if (candidate.Members != null && candidate.Members.Count > 0)
            {
                return candidate.Members;
            }

            return PatchGenerator.ParseMemberEntriesFromCode(candidate.GeneratedCode, candidate.MemberSignature);
        }

        private static bool IsMemberAlreadyPresent(
            PatchMemberEntry entry,
            string checkRegion,
            ExistingClassMembers existing)
        {
            if (!string.IsNullOrWhiteSpace(entry.MemberName))
            {
                if (entry.IsProperty)
                {
                    if (existing.Properties.Contains(entry.MemberName))
                    {
                        return true;
                    }
                }
                else
                {
                    var expectedParams = entry.ParameterTypes != null && entry.ParameterTypes.Count > 0
                        ? entry.ParameterTypes
                        : PatchGenerator.ExtractNormalizedParameterTypes(entry.ParameterList);

                    string methodKey = BuildMethodSignatureKey(entry.MemberName, expectedParams);
                    if (existing.MethodSignatureKeys.Contains(methodKey))
                    {
                        return true;
                    }
                }
            }

            string collapsedRegion = PatchGenerator.CollapseWhitespace(checkRegion);

            if (!string.IsNullOrWhiteSpace(entry.MemberSignature))
            {
                string collapsedSig = PatchGenerator.CollapseWhitespace(entry.MemberSignature);
                if (!string.IsNullOrWhiteSpace(collapsedSig) &&
                    collapsedRegion.Contains(collapsedSig, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            if (!string.IsNullOrWhiteSpace(entry.GeneratedCode))
            {
                string collapsedCode = PatchGenerator.CollapseWhitespace(entry.GeneratedCode);
                if (!string.IsNullOrWhiteSpace(collapsedCode) &&
                    collapsedRegion.Contains(collapsedCode, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private sealed class ExistingClassMembers
        {
            public HashSet<string> MethodSignatureKeys { get; } = new HashSet<string>(StringComparer.Ordinal);
            public HashSet<string> Properties { get; } = new HashSet<string>(StringComparer.Ordinal);
        }

        private static (ExistingClassMembers Members, string CheckRegion) ExtractExistingClassMembers(string source, string targetClassName)
        {
            var result = new ExistingClassMembers();
            if (string.IsNullOrWhiteSpace(source))
            {
                return (result, source ?? string.Empty);
            }

            string masked = CSharpLexer.MaskCommentsAndLiterals(source);
            var (bodyStart, bodyEnd) = FindTargetClassBodyBounds(masked, targetClassName);
            if (bodyStart < 0 || bodyEnd <= bodyStart)
            {
                return (result, source);
            }

            string checkRegion = source.Substring(bodyStart - 1, Math.Min(source.Length - (bodyStart - 1), bodyEnd - bodyStart + 2));

            int headerStart = bodyStart;
            int parenDepth = 0;

            for (int i = bodyStart; i < bodyEnd; i++)
            {
                char c = masked[i];
                if (c == '(')
                {
                    parenDepth++;
                }
                else if (c == ')' && parenDepth > 0)
                {
                    parenDepth--;
                }
                else if (parenDepth == 0 && c == '=' && i + 1 < bodyEnd && masked[i + 1] == '>')
                {
                    string header = masked.Substring(headerStart, i - headerStart);
                    RecordParsedHeader(header, result);

                    i += 2;
                    int exprBraceDepth = 0;
                    int exprParenDepth = 0;
                    while (i < bodyEnd)
                    {
                        char ec = masked[i];
                        if (ec == '{') exprBraceDepth++;
                        else if (ec == '}' && exprBraceDepth > 0) exprBraceDepth--;
                        else if (ec == '(') exprParenDepth++;
                        else if (ec == ')' && exprParenDepth > 0) exprParenDepth--;
                        else if (ec == ';' && exprBraceDepth == 0 && exprParenDepth == 0)
                        {
                            break;
                        }
                        i++;
                    }
                    headerStart = i + 1;
                }
                else if (parenDepth == 0 && c == ';')
                {
                    string header = masked.Substring(headerStart, i - headerStart);
                    RecordParsedHeader(header, result);
                    headerStart = i + 1;
                }
                else if (parenDepth == 0 && c == '{')
                {
                    string header = masked.Substring(headerStart, i - headerStart);
                    RecordParsedHeader(header, result);

                    int closeBrace = CSharpLexer.FindMatchingBrace(masked, i, bodyEnd + 1);
                    if (closeBrace < 0 || closeBrace >= bodyEnd)
                    {
                        break;
                    }
                    i = closeBrace;
                    headerStart = i + 1;
                }
            }

            return (result, checkRegion);
        }

        private static void RecordParsedHeader(string maskedHeader, ExistingClassMembers result)
        {
            var parsed = PatchGenerator.TryParseMemberHeader(maskedHeader);
            if (parsed == null)
            {
                return;
            }

            if (parsed.Value.IsProperty)
            {
                result.Properties.Add(parsed.Value.MemberName);
            }
            else
            {
                string key = BuildMethodSignatureKey(parsed.Value.MemberName, parsed.Value.NormalizedParamTypes);
                result.MethodSignatureKeys.Add(key);
            }
        }

        private static string BuildMethodSignatureKey(string memberName, IReadOnlyList<string> normalizedParamTypes)
        {
            return $"{memberName}({string.Join(",", normalizedParamTypes)})";
        }

        internal static bool IsWpfTempProject(string? projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath))
            {
                return false;
            }

            string fileName = Path.GetFileName(projectPath.Trim());
            return fileName.EndsWith("_wpftmp.csproj", StringComparison.OrdinalIgnoreCase);
        }

        private static (int BodyStart, int BodyEnd) FindTargetClassBodyBounds(string masked, string targetClassName)
        {
            if (!string.IsNullOrWhiteSpace(targetClassName) &&
                CSharpLexer.TryFindTypeScopeFromMasked(masked, targetClassName, out var scope) &&
                scope.CloseBraceIndex > scope.OpenBraceIndex)
            {
                return (scope.OpenBraceIndex + 1, scope.CloseBraceIndex);
            }

            if (CSharpLexer.TryFindTypeScopeFromMasked(masked, null, out var firstScope) &&
                firstScope.CloseBraceIndex > firstScope.OpenBraceIndex)
            {
                return (firstScope.OpenBraceIndex + 1, firstScope.CloseBraceIndex);
            }

            return (-1, -1);
        }

        public static string? FindEnclosingProject(string filePath)
        {
            return FindEnclosingProject(filePath, directoryCache: null, directoryCsprojScanner: null);
        }

        public static string? FindEnclosingProject(
            string filePath,
            IDictionary<string, string?>? directoryCache,
            Func<string, string[]>? directoryCsprojScanner = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return null;
            }

            try
            {
                string fullFilePath = Path.GetFullPath(filePath);
                string tempRoot = NormalizeCacheDirectoryKey(Path.GetFullPath(Path.GetTempPath()));

                var visitedDirs = directoryCache != null ? new List<string>() : null;
                string? foundProject = null;

                string? dir = Path.GetDirectoryName(fullFilePath);
                while (!string.IsNullOrEmpty(dir))
                {
                    string normalizedDir = NormalizeCacheDirectoryKey(dir);
                    if (string.IsNullOrEmpty(normalizedDir) ||
                        normalizedDir.Equals(tempRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }

                    if (directoryCache != null && directoryCache.TryGetValue(normalizedDir, out string? cachedProject))
                    {
                        foundProject = cachedProject;
                        break;
                    }

                    visitedDirs?.Add(normalizedDir);

                    if (Directory.Exists(dir))
                    {
                        var rawCsprojFiles = directoryCsprojScanner != null
                            ? directoryCsprojScanner(dir)
                            : Directory.GetFiles(dir, "*.csproj");

                        var csprojFiles = rawCsprojFiles
                            .Where(p => !IsWpfTempProject(p))
                            .ToArray();
                        if (csprojFiles.Length > 0)
                        {
                            Array.Sort(csprojFiles, StringComparer.OrdinalIgnoreCase);
                            foundProject = csprojFiles[0];
                            break;
                        }
                    }

                    dir = Directory.GetParent(dir)?.FullName;
                }

                if (directoryCache != null && visitedDirs != null)
                {
                    foreach (string visited in visitedDirs)
                    {
                        directoryCache[visited] = foundProject;
                    }
                }

                return foundProject;
            }
            catch
            {
                // Ignore path/permission errors and return null
                return null;
            }
        }

        private static string NormalizeCacheDirectoryKey(string dirPath)
        {
            string trimmed = dirPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(trimmed) && dirPath.Length > 0)
            {
                // Preserve root "/" on Unix filesystems when trimming "/" yields empty string
                string root = Path.GetPathRoot(dirPath) ?? string.Empty;
                return root;
            }
            return trimmed;
        }

        public static IReadOnlyList<string> BuildVerifyArguments(string projectFilePath, out bool useNoRestore)
        {
            return BuildVerifyArguments(projectFilePath, targetFramework: null, out useNoRestore);
        }

        public static IReadOnlyList<string> BuildVerifyArguments(
            string projectFilePath,
            string? targetFramework,
            out bool useNoRestore)
        {
            useNoRestore = ProjectBuildGraph.CanBuildWithoutRestore(projectFilePath, targetFramework);
            var args = new List<string>(6)
            {
                "build",
                projectFilePath
            };

            if (!string.IsNullOrWhiteSpace(targetFramework))
            {
                args.Add("-f");
                args.Add(targetFramework.Trim());
            }

            args.Add("-p:UseSharedCompilation=false");

            if (useNoRestore)
            {
                args.Add("--no-restore");
            }

            return args;
        }

        public bool VerifyProjectBuild(string projectFilePath, out string buildOutput)
        {
            return VerifyProjectBuild(projectFilePath, targetFramework: null, out buildOutput);
        }

        public bool VerifyProjectBuild(string projectFilePath, string? targetFramework, out string buildOutput)
        {
            buildOutput = string.Empty;
            if (string.IsNullOrWhiteSpace(projectFilePath) || !File.Exists(projectFilePath))
            {
                return false;
            }

            try
            {
                IReadOnlyList<string> buildArgs = BuildVerifyArguments(projectFilePath, targetFramework, out bool useNoRestore);

                if (BuildProcessOverride != null)
                {
                    var (exitCode, overriddenOutput) = BuildProcessOverride(buildArgs);
                    buildOutput = overriddenOutput ?? string.Empty;
                    bool ok = exitCode == 0;
                    _executedBuilds.Add(new BuildVerificationInvocation(projectFilePath, buildArgs, useNoRestore, ok));
                    return ok;
                }

                var psi = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                foreach (string arg in buildArgs)
                {
                    psi.ArgumentList.Add(arg);
                }

                psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
                psi.Environment["DOTNET_NOLOGO"] = "1";
                psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";

                using var process = Process.Start(psi);
                if (process == null)
                {
                    return false;
                }

                Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
                Task<string> stderrTask = process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                Task.WaitAll(stdoutTask, stderrTask);

                buildOutput = (stdoutTask.Result + "\n" + stderrTask.Result).Trim();
                bool succeeded = process.ExitCode == 0;
                _executedBuilds.Add(new BuildVerificationInvocation(projectFilePath, buildArgs, useNoRestore, succeeded));
                return succeeded;
            }
            catch (Exception ex)
            {
                buildOutput = ex.Message;
                return false;
            }
        }
    }
}
