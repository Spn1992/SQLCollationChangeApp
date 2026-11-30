using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MSBuildDiagnosticPatcher.Models;

namespace MSBuildDiagnosticPatcher.Patcher
{
    public class PatchApplicator
    {
        private readonly string? _projectRoot;
        private readonly bool _hasValidRoot;

        public PatchApplicator(string? projectRoot = null)
        {
            _hasValidRoot = PathBoundary.TryNormalizeProjectRoot(projectRoot, out string canonicalRoot);
            _projectRoot = _hasValidRoot ? canonicalRoot : null;
        }

        public bool ApplyPatch(PatchCandidate candidate, bool requireConfirmation = true)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));

            if (!_hasValidRoot || string.IsNullOrEmpty(_projectRoot))
            {
                Console.WriteLine("[ERROR] Invalid project root configured for PatchApplicator.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(candidate.TargetFilePath) ||
                !PathBoundary.HasExtension(candidate.TargetFilePath, ".cs") ||
                !PathBoundary.TryResolveConfinedPath(candidate.TargetFilePath, _projectRoot, out string confinedTargetPath) ||
                !PathBoundary.HasExtension(confinedTargetPath, ".cs"))
            {
                Console.WriteLine($"[ERROR] Target file is outside project root or not a .cs file: {candidate.TargetFilePath}");
                return false;
            }

            if (!File.Exists(confinedTargetPath))
            {
                Console.WriteLine($"[ERROR] Target file not found: {confinedTargetPath}");
                return false;
            }

            if (requireConfirmation)
            {
                Console.Write($"Apply patch to '{confinedTargetPath}'? [y/N]: ");
                string? response = Console.ReadLine()?.Trim().ToLowerInvariant();
                if (response != "y" && response != "yes")
                {
                    Console.WriteLine("[INFO] Patch application skipped by user.");
                    return false;
                }
            }

            var (source, encoding, _) = PatchGenerator.ReadFileWithEncoding(confinedTargetPath);
            string newline = PatchGenerator.DetectNewline(source);

            string checkRegion = ExtractTargetTypeRegion(source, candidate.TargetTypeName);
            var existingMembers = ExtractExistingClassMembers(source, candidate.TargetTypeName);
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
                Console.WriteLine($"[INFO] Target file already contains implementation. Skipped: {confinedTargetPath}");
                candidate.IsApplied = true;
                return true;
            }

            int insertPos = PatchGenerator.FindClassInsertionPoint(source, candidate.TargetTypeName);
            if (insertPos < 0)
            {
                Console.WriteLine($"[ERROR] Could not find class '{candidate.TargetTypeName}' insertion point in {confinedTargetPath}");
                return false;
            }

            string normalizedStubs = string.Join(
                newline + newline,
                missingEntries
                    .Select(m => PatchGenerator.NormalizeNewlines(m.GeneratedCode.Trim('\r', '\n'), newline))
                    .Where(code => !string.IsNullOrWhiteSpace(code)));

            if (string.IsNullOrWhiteSpace(normalizedStubs))
            {
                Console.WriteLine($"[INFO] Target file already contains implementation. Skipped: {confinedTargetPath}");
                candidate.IsApplied = true;
                return true;
            }

            string updatedSource = PatchGenerator.SpliceCodeAtInsertionPoint(source, insertPos, normalizedStubs, newline);
            File.WriteAllText(confinedTargetPath, updatedSource, encoding);

            candidate.IsApplied = true;
            Console.WriteLine($"[SUCCESS] Successfully applied patch to '{confinedTargetPath}'.");
            return true;
        }

        public static string? FindEnclosingProject(string filePath, string? projectRoot = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return null;
            }

            if (!PathBoundary.TryNormalizeProjectRoot(projectRoot, out string canonicalRoot))
            {
                return null;
            }

            if (!PathBoundary.TryResolveConfinedPath(filePath, canonicalRoot, out string confinedFilePath))
            {
                return null;
            }

            try
            {
                string? dir = Path.GetDirectoryName(confinedFilePath);
                while (!string.IsNullOrEmpty(dir))
                {
                    if (!PathBoundary.TryResolveConfinedPath(dir, canonicalRoot, out string confinedDir))
                    {
                        break;
                    }

                    if (Directory.Exists(confinedDir))
                    {
                        var csprojFiles = Directory.GetFiles(confinedDir, "*.csproj", SearchOption.TopDirectoryOnly);
                        if (csprojFiles.Length > 0)
                        {
                            Array.Sort(csprojFiles, StringComparer.OrdinalIgnoreCase);
                            foreach (string csproj in csprojFiles)
                            {
                                if (PathBoundary.HasExtension(csproj, ".csproj") &&
                                    PathBoundary.TryResolveConfinedPath(csproj, canonicalRoot, out string confinedCsproj) &&
                                    PathBoundary.HasExtension(confinedCsproj, ".csproj") &&
                                    File.Exists(confinedCsproj))
                                {
                                    return confinedCsproj;
                                }
                            }
                        }
                    }

                    // Stop walking at projectRoot (never inspect parent directories above projectRoot)
                    if (PathBoundary.PathsEqual(confinedDir, canonicalRoot))
                    {
                        break;
                    }

                    dir = Directory.GetParent(confinedDir)?.FullName;
                }
            }
            catch
            {
                // Ignore path/permission errors and return null
            }

            return null;
        }

        public bool VerifyProjectBuild(string projectFilePath, out string buildOutput)
        {
            buildOutput = string.Empty;
            if (!_hasValidRoot || string.IsNullOrEmpty(_projectRoot))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(projectFilePath) ||
                !PathBoundary.HasExtension(projectFilePath, ".csproj") ||
                !PathBoundary.TryResolveConfinedPath(projectFilePath, _projectRoot, out string confinedProjectPath) ||
                !PathBoundary.HasExtension(confinedProjectPath, ".csproj") ||
                !File.Exists(confinedProjectPath))
            {
                return false;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    WorkingDirectory = Path.GetDirectoryName(confinedProjectPath) ?? _projectRoot,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("build");
                psi.ArgumentList.Add(confinedProjectPath);
                psi.ArgumentList.Add("-p:UseSharedCompilation=false");
                psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
                psi.Environment["DOTNET_NOLOGO"] = "1";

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
                return process.ExitCode == 0;
            }
            catch (Exception ex)
            {
                buildOutput = ex.Message;
                return false;
            }
        }

        private static string ExtractTargetTypeRegion(string source, string targetTypeName)
        {
            if (!string.IsNullOrWhiteSpace(targetTypeName) &&
                CSharpLexer.TryFindTypeScope(source, targetTypeName, out var scope) &&
                scope.CloseBraceIndex > scope.OpenBraceIndex)
            {
                return source.Substring(scope.OpenBraceIndex, scope.CloseBraceIndex - scope.OpenBraceIndex + 1);
            }

            return source;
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
            string targetTypeRegion,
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

            string collapsedRegion = PatchGenerator.CollapseWhitespace(targetTypeRegion);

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

        private static ExistingClassMembers ExtractExistingClassMembers(string source, string targetClassName)
        {
            var result = new ExistingClassMembers();
            if (string.IsNullOrWhiteSpace(source))
            {
                return result;
            }

            var scanned = CSharpLexer.Scan(source);
            string masked = scanned.CommentsAndLiteralsMasked;

            int bodyStart = -1;
            int bodyEnd = -1;
            if (!string.IsNullOrWhiteSpace(targetClassName) &&
                CSharpLexer.TryFindTypeScopeFromMasked(masked, targetClassName, out var scope) &&
                scope.CloseBraceIndex > scope.OpenBraceIndex)
            {
                bodyStart = scope.OpenBraceIndex + 1;
                bodyEnd = scope.CloseBraceIndex;
            }
            else if (CSharpLexer.TryFindTypeScopeFromMasked(masked, null, out var firstScope) &&
                     firstScope.CloseBraceIndex > firstScope.OpenBraceIndex)
            {
                bodyStart = firstScope.OpenBraceIndex + 1;
                bodyEnd = firstScope.CloseBraceIndex;
            }

            if (bodyStart < 0 || bodyEnd <= bodyStart)
            {
                return result;
            }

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

                    int closeBrace = CSharpLexer.FindMatchingBrace(masked, i);
                    if (closeBrace < 0 || closeBrace >= bodyEnd)
                    {
                        break;
                    }
                    i = closeBrace;
                    headerStart = i + 1;
                }
            }

            return result;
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
    }
}
