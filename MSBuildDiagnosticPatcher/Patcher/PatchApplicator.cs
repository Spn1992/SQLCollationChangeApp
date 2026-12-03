using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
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
        private string? _projectRoot;
        private bool _hasValidRoot;
        private readonly bool _hasExplicitRoot;
        private bool _hasBoundRoot;

        private readonly Dictionary<string, string?> _enclosingProjectDirectoryCache =
            new Dictionary<string, string?>(ProjectBuildGraph.PathComparer);

        private readonly List<BuildVerificationInvocation> _executedBuilds =
            new List<BuildVerificationInvocation>();

        public PatchApplicator(string? projectRoot = null)
        {
            _hasExplicitRoot = !string.IsNullOrWhiteSpace(projectRoot);
            _hasBoundRoot = _hasExplicitRoot;
            _hasValidRoot = PathBoundary.TryNormalizeProjectRoot(projectRoot, out string canonicalRoot);
            _projectRoot = _hasValidRoot ? canonicalRoot : null;
        }

        internal string? ProjectRoot => _projectRoot;

        internal void BindProjectRootIfDefault(string canonicalProjectRoot)
        {
            if (!_hasExplicitRoot && PathBoundary.TryNormalizeProjectRoot(canonicalProjectRoot, out string normalized))
            {
                _hasBoundRoot = true;
                if (!string.Equals(_projectRoot, normalized, PathBoundary.PathComparison))
                {
                    _projectRoot = normalized;
                    _hasValidRoot = true;
                    ClearDirectoryCache();
                }
            }
        }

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
            if (_hasBoundRoot && (!_hasValidRoot || string.IsNullOrEmpty(_projectRoot)))
            {
                return null;
            }

            return FindEnclosingProject(
                filePath,
                _enclosingProjectDirectoryCache,
                dir =>
                {
                    DirectoryScanCount++;
                    return Directory.GetFiles(dir, "*.csproj");
                },
                _hasBoundRoot ? _projectRoot : null);
        }

        public bool ApplyPatch(PatchCandidate candidate, bool requireConfirmation = true)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            return ApplyPatches(new[] { candidate }, requireConfirmation) > 0;
        }

        public int ApplyPatches(
            IEnumerable<PatchCandidate> candidates,
            bool requireConfirmation = true,
            IDictionary<string, (string Content, Encoding Encoding)>? originalFileSnapshots = null)
        {
            if (candidates == null) throw new ArgumentNullException(nameof(candidates));

            if (_hasBoundRoot && (!_hasValidRoot || string.IsNullOrEmpty(_projectRoot)))
            {
                Console.WriteLine("[ERROR] Invalid project root configured for PatchApplicator.");
                return 0;
            }

            var pathComparer = PathBoundary.PathComparer;
            var groupedIndices = new Dictionary<string, int>(pathComparer);
            var fileGroups = new List<(string FullPath, List<PatchCandidate> Candidates)>();

            foreach (var candidate in candidates)
            {
                if (candidate == null)
                {
                    throw new ArgumentNullException(nameof(candidates), "Patch candidate cannot be null.");
                }

                string fullPath;
                if (_hasBoundRoot)
                {
                    if (string.IsNullOrWhiteSpace(candidate.TargetFilePath) ||
                        !PathBoundary.HasExtension(candidate.TargetFilePath, ".cs") ||
                        !PathBoundary.TryResolveConfinedPath(candidate.TargetFilePath, _projectRoot!, out fullPath) ||
                        !PathBoundary.HasExtension(fullPath, ".cs"))
                    {
                        Console.WriteLine($"[ERROR] Target file is outside project root or not a .cs file: {candidate.TargetFilePath}");
                        continue;
                    }

                    if (!File.Exists(fullPath))
                    {
                        Console.WriteLine($"[ERROR] Target file not found: {fullPath}");
                        continue;
                    }
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(candidate.TargetFilePath) || !File.Exists(candidate.TargetFilePath))
                    {
                        Console.WriteLine($"[ERROR] Target file not found: {candidate.TargetFilePath}");
                        continue;
                    }

                    if (!PathBoundary.HasExtension(candidate.TargetFilePath, ".cs"))
                    {
                        Console.WriteLine($"[ERROR] Target file is outside project root or not a .cs file: {candidate.TargetFilePath}");
                        continue;
                    }

                    fullPath = Path.GetFullPath(candidate.TargetFilePath);
                }

                if (requireConfirmation)
                {
                    Console.Write($"Apply patch to '{candidate.TargetFilePath}'? [y/N]: ");
                    string? response = Console.ReadLine()?.Trim().ToLowerInvariant();
                    if (response != "y" && response != "yes")
                    {
                        Console.WriteLine("[INFO] Patch application skipped by user.");
                        continue;
                    }
                }

                if (!groupedIndices.TryGetValue(fullPath, out int groupIdx))
                {
                    groupIdx = fileGroups.Count;
                    groupedIndices[fullPath] = groupIdx;
                    fileGroups.Add((fullPath, new List<PatchCandidate>()));
                }

                fileGroups[groupIdx].Candidates.Add(candidate);
            }

            int totalApplied = 0;
            foreach (var (fullPath, confirmedCandidates) in fileGroups)
            {
                totalApplied += ApplyConfirmedGroupToFile(fullPath, confirmedCandidates, originalFileSnapshots);
            }

            return totalApplied;
        }

        private static int ApplyConfirmedGroupToFile(
            string fullPath,
            List<PatchCandidate> confirmedCandidates,
            IDictionary<string, (string Content, Encoding Encoding)>? originalFileSnapshots)
        {
            var (source, encoding, _) = PatchGenerator.ReadFileWithEncoding(fullPath);
            if (originalFileSnapshots != null && !originalFileSnapshots.ContainsKey(fullPath))
            {
                originalFileSnapshots[fullPath] = (source, encoding);
            }

            string newline = PatchGenerator.DetectNewline(source);
            var scanned = CSharpLexer.Scan(source);
            string masked = scanned.CommentsAndLiteralsMasked;

            var scopeCache = new Dictionary<string, CachedTypeScope>(StringComparer.Ordinal);
            var spliceGroupByOffset = new Dictionary<int, SpliceOffsetGroup>();
            var spliceGroups = new List<SpliceOffsetGroup>();
            int appliedInFile = 0;

            foreach (var candidate in confirmedCandidates)
            {
                string typeKey = candidate.TargetTypeName?.Trim() ?? string.Empty;
                if (!scopeCache.TryGetValue(typeKey, out var cachedScope))
                {
                    bool foundScope = CSharpLexer.TryFindTypeScopeFromMasked(masked, typeKey, out var scopeInfo);
                    ExistingClassMembers existingMembers = foundScope && scopeInfo.CloseBraceIndex > scopeInfo.OpenBraceIndex
                        ? ExtractExistingMembersFromMaskedRange(masked, scopeInfo.OpenBraceIndex + 1, scopeInfo.CloseBraceIndex)
                        : new ExistingClassMembers();

                    int insertPos = string.IsNullOrWhiteSpace(typeKey)
                        ? PatchGenerator.ResolveFallbackInsertionPointFromMasked(source, masked)
                        : (foundScope ? PatchGenerator.ResolveScopeInsertionPoint(source, scopeInfo) : -1);

                    cachedScope = new CachedTypeScope(foundScope, scopeInfo, existingMembers, insertPos);
                    scopeCache[typeKey] = cachedScope;
                }

                var candidateEntries = ResolveCandidateMembers(candidate);
                var missingAgainstFile = new List<PatchMemberEntry>(candidateEntries.Count);
                foreach (var entry in candidateEntries)
                {
                    if (!IsMemberAlreadyPresent(entry, source, cachedScope))
                    {
                        missingAgainstFile.Add(entry);
                    }
                }

                if (missingAgainstFile.Count == 0)
                {
                    Console.WriteLine($"[INFO] Target file already contains implementation. Skipped: {candidate.TargetFilePath}");
                    candidate.IsApplied = true;
                    appliedInFile++;
                    continue;
                }

                if (cachedScope.InsertPos < 0)
                {
                    Console.WriteLine($"[ERROR] Could not find class '{candidate.TargetTypeName}' insertion point in {candidate.TargetFilePath}");
                    continue;
                }

                if (!spliceGroupByOffset.TryGetValue(cachedScope.InsertPos, out var offsetGroup))
                {
                    offsetGroup = new SpliceOffsetGroup(cachedScope.InsertPos);
                    spliceGroupByOffset[cachedScope.InsertPos] = offsetGroup;
                    spliceGroups.Add(offsetGroup);
                }

                bool hasNonWhitespaceCodeInCandidate = false;
                foreach (var entry in missingAgainstFile)
                {
                    string normalizedCode = PatchGenerator.NormalizeNewlines(entry.GeneratedCode.Trim('\r', '\n'), newline);
                    if (string.IsNullOrWhiteSpace(normalizedCode))
                    {
                        continue;
                    }

                    hasNonWhitespaceCodeInCandidate = true;
                    if (!IsMemberTrackedInBatch(entry, normalizedCode, offsetGroup.QueuedMembers))
                    {
                        TrackMemberInBatch(entry, normalizedCode, offsetGroup.QueuedMembers);
                        offsetGroup.NormalizedStubs.Add(normalizedCode);
                    }
                }

                if (!hasNonWhitespaceCodeInCandidate)
                {
                    Console.WriteLine($"[INFO] Target file already contains implementation. Skipped: {candidate.TargetFilePath}");
                    candidate.IsApplied = true;
                    appliedInFile++;
                    continue;
                }

                offsetGroup.Candidates.Add(candidate);
            }

            // Filter to offset groups that actually have stubs to splice
            var activeSplices = new List<(int InsertPos, string InsertionText, List<PatchCandidate> Candidates)>(spliceGroups.Count);
            int totalInsertedChars = 0;

            foreach (var group in spliceGroups)
            {
                if (group.NormalizedStubs.Count == 0)
                {
                    foreach (var cand in group.Candidates)
                    {
                        Console.WriteLine($"[INFO] Target file already contains implementation. Skipped: {cand.TargetFilePath}");
                        cand.IsApplied = true;
                        appliedInFile++;
                    }
                    continue;
                }

                string combinedStubs = string.Join(newline + newline, group.NormalizedStubs);
                string insertionText = newline + combinedStubs + newline;
                totalInsertedChars += insertionText.Length;
                activeSplices.Add((group.InsertPos, insertionText, group.Candidates));
            }

            if (activeSplices.Count == 0)
            {
                return appliedInFile;
            }

            // Sort in descending order of insertion offsets so earlier offsets remain valid
            activeSplices.Sort(static (a, b) => b.InsertPos.CompareTo(a.InsertPos));

            string updatedSource = SpliceInDescendingOrder(source, activeSplices, totalInsertedChars);
            File.WriteAllText(fullPath, updatedSource, encoding);

            // Preserve candidate order when logging and marking applied candidates
            foreach (var group in spliceGroups)
            {
                if (group.NormalizedStubs.Count == 0)
                {
                    continue;
                }

                foreach (var candidate in group.Candidates)
                {
                    candidate.IsApplied = true;
                    appliedInFile++;
                    Console.WriteLine($"[SUCCESS] Successfully applied patch to '{candidate.TargetFilePath}'.");
                }
            }

            return appliedInFile;
        }

        private static string SpliceInDescendingOrder(
            string source,
            List<(int InsertPos, string InsertionText, List<PatchCandidate> Candidates)> descendingSplices,
            int totalInsertedChars)
        {
            if (descendingSplices.Count == 1)
            {
                var single = descendingSplices[0];
                return source.Insert(single.InsertPos, single.InsertionText);
            }

            int finalLength = checked(source.Length + totalInsertedChars);
            return string.Create(finalLength, (Source: source, Splices: descendingSplices), static (dest, state) =>
            {
                ReadOnlySpan<char> src = state.Source.AsSpan();
                int writePos = dest.Length;
                int readEnd = src.Length;

                foreach (var splice in state.Splices)
                {
                    int tailLen = readEnd - splice.InsertPos;
                    if (tailLen > 0)
                    {
                        writePos -= tailLen;
                        src.Slice(splice.InsertPos, tailLen).CopyTo(dest.Slice(writePos, tailLen));
                    }

                    ReadOnlySpan<char> ins = splice.InsertionText.AsSpan();
                    writePos -= ins.Length;
                    ins.CopyTo(dest.Slice(writePos, ins.Length));

                    readEnd = splice.InsertPos;
                }

                if (readEnd > 0)
                {
                    src.Slice(0, readEnd).CopyTo(dest.Slice(0, readEnd));
                }
            });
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
            string rawSource,
            CachedTypeScope cachedScope)
        {
            if (!string.IsNullOrWhiteSpace(entry.MemberName))
            {
                if (entry.IsProperty)
                {
                    if (cachedScope.ExistingMembers.Properties.Contains(entry.MemberName))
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
                    if (cachedScope.ExistingMembers.MethodSignatureKeys.Contains(methodKey))
                    {
                        return true;
                    }
                }
            }

            // Fallback checks scoped to the target type body (or full file when target type name is omitted and no scope found)
            string collapsedRegion = cachedScope.GetOrComputeCollapsedRegion(rawSource);
            if (string.IsNullOrEmpty(collapsedRegion))
            {
                return false;
            }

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

        private static bool IsMemberTrackedInBatch(
            PatchMemberEntry entry,
            string normalizedCode,
            ExistingClassMembers queued)
        {
            if (!string.IsNullOrWhiteSpace(entry.MemberName))
            {
                if (entry.IsProperty)
                {
                    if (queued.Properties.Contains(entry.MemberName))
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
                    if (queued.MethodSignatureKeys.Contains(methodKey))
                    {
                        return true;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(entry.MemberSignature))
            {
                string collapsedSig = PatchGenerator.CollapseWhitespace(entry.MemberSignature);
                if (!string.IsNullOrWhiteSpace(collapsedSig) && queued.CollapsedSnippets.Contains(collapsedSig))
                {
                    return true;
                }
            }

            string collapsedCode = PatchGenerator.CollapseWhitespace(normalizedCode);
            return !string.IsNullOrWhiteSpace(collapsedCode) && queued.CollapsedSnippets.Contains(collapsedCode);
        }

        private static void TrackMemberInBatch(
            PatchMemberEntry entry,
            string normalizedCode,
            ExistingClassMembers queued)
        {
            if (!string.IsNullOrWhiteSpace(entry.MemberName))
            {
                if (entry.IsProperty)
                {
                    queued.Properties.Add(entry.MemberName);
                }
                else
                {
                    var expectedParams = entry.ParameterTypes != null && entry.ParameterTypes.Count > 0
                        ? entry.ParameterTypes
                        : PatchGenerator.ExtractNormalizedParameterTypes(entry.ParameterList);
                    queued.MethodSignatureKeys.Add(BuildMethodSignatureKey(entry.MemberName, expectedParams));
                }
            }

            if (!string.IsNullOrWhiteSpace(entry.MemberSignature))
            {
                string collapsedSig = PatchGenerator.CollapseWhitespace(entry.MemberSignature);
                if (!string.IsNullOrWhiteSpace(collapsedSig))
                {
                    queued.CollapsedSnippets.Add(collapsedSig);
                }
            }

            string collapsedCode = PatchGenerator.CollapseWhitespace(normalizedCode);
            if (!string.IsNullOrWhiteSpace(collapsedCode))
            {
                queued.CollapsedSnippets.Add(collapsedCode);
            }
        }

        private sealed class ExistingClassMembers
        {
            public HashSet<string> MethodSignatureKeys { get; } = new HashSet<string>(StringComparer.Ordinal);
            public HashSet<string> Properties { get; } = new HashSet<string>(StringComparer.Ordinal);
            public HashSet<string> CollapsedSnippets { get; } = new HashSet<string>(StringComparer.Ordinal);
        }

        private sealed class CachedTypeScope
        {
            public bool FoundScope { get; }
            public TypeScopeInfo Scope { get; }
            public ExistingClassMembers ExistingMembers { get; }
            public int InsertPos { get; }
            private string? _collapsedRegion;

            public CachedTypeScope(bool foundScope, TypeScopeInfo scope, ExistingClassMembers existingMembers, int insertPos)
            {
                FoundScope = foundScope;
                Scope = scope;
                ExistingMembers = existingMembers;
                InsertPos = insertPos;
            }

            public string GetOrComputeCollapsedRegion(string rawSource)
            {
                if (_collapsedRegion != null)
                {
                    return _collapsedRegion;
                }

                if (FoundScope && Scope.CloseBraceIndex > Scope.OpenBraceIndex && Scope.CloseBraceIndex < rawSource.Length)
                {
                    ReadOnlySpan<char> slice = rawSource.AsSpan(
                        Scope.OpenBraceIndex,
                        Scope.CloseBraceIndex - Scope.OpenBraceIndex + 1);
                    _collapsedRegion = PatchGenerator.CollapseWhitespace(slice);
                }
                else if (InsertPos >= 0 && !FoundScope)
                {
                    _collapsedRegion = PatchGenerator.CollapseWhitespace(rawSource.AsSpan());
                }
                else
                {
                    _collapsedRegion = string.Empty;
                }

                return _collapsedRegion;
            }
        }

        private sealed class SpliceOffsetGroup
        {
            public int InsertPos { get; }
            public List<string> NormalizedStubs { get; } = new List<string>();
            public List<PatchCandidate> Candidates { get; } = new List<PatchCandidate>();
            public ExistingClassMembers QueuedMembers { get; } = new ExistingClassMembers();

            public SpliceOffsetGroup(int insertPos)
            {
                InsertPos = insertPos;
            }
        }

        private static ExistingClassMembers ExtractExistingMembersFromMaskedRange(string masked, int bodyStart, int bodyEnd)
        {
            var result = new ExistingClassMembers();
            if (bodyStart < 0 || bodyEnd <= bodyStart || bodyEnd > masked.Length)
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

                    int closeBrace = CSharpLexer.FindMatchingBrace(masked, i, bodyEnd + 1);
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

        internal static bool IsWpfTempProject(string? projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath))
            {
                return false;
            }

            string fileName = Path.GetFileName(projectPath.Trim());
            return fileName.EndsWith("_wpftmp.csproj", StringComparison.OrdinalIgnoreCase);
        }

        public static string? FindEnclosingProject(string filePath, string? projectRoot = null)
        {
            return FindEnclosingProject(filePath, directoryCache: null, directoryCsprojScanner: null, projectRoot: projectRoot);
        }

        public static string? FindEnclosingProject(
            string filePath,
            IDictionary<string, string?>? directoryCache,
            Func<string, string[]>? directoryCsprojScanner = null,
            string? projectRoot = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return null;
            }

            bool hasExplicitRoot = !string.IsNullOrWhiteSpace(projectRoot);
            string canonicalRoot = string.Empty;
            string confinedFilePath = string.Empty;

            if (hasExplicitRoot)
            {
                if (!PathBoundary.TryNormalizeProjectRoot(projectRoot, out canonicalRoot) ||
                    !PathBoundary.TryResolveConfinedPath(filePath, canonicalRoot, out confinedFilePath))
                {
                    return null;
                }
            }

            try
            {
                string startingFilePath = hasExplicitRoot
                    ? (Path.IsPathRooted(filePath.Trim()) ? Path.GetFullPath(filePath.Trim()) : confinedFilePath)
                    : Path.GetFullPath(filePath.Trim());
                string tempRoot = NormalizeCacheDirectoryKey(Path.GetFullPath(Path.GetTempPath()));

                var visitedDirs = directoryCache != null ? new List<string>() : null;
                string? foundProject = null;

                string? dir = Path.GetDirectoryName(startingFilePath);
                while (!string.IsNullOrEmpty(dir))
                {
                    string effectiveDir = dir;
                    if (hasExplicitRoot)
                    {
                        if (!PathBoundary.TryResolveConfinedPath(dir, canonicalRoot, out effectiveDir))
                        {
                            break;
                        }
                    }

                    string normalizedDir = NormalizeCacheDirectoryKey(effectiveDir);
                    if (string.IsNullOrEmpty(normalizedDir) ||
                        (!(hasExplicitRoot && PathBoundary.PathsEqual(effectiveDir, canonicalRoot)) &&
                         normalizedDir.Equals(tempRoot, StringComparison.OrdinalIgnoreCase)))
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
                            : Directory.GetFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly);

                        var csprojFiles = rawCsprojFiles
                            .Where(p => !IsWpfTempProject(p))
                            .ToArray();
                        if (csprojFiles.Length > 0)
                        {
                            Array.Sort(csprojFiles, StringComparer.OrdinalIgnoreCase);
                            if (hasExplicitRoot)
                            {
                                foreach (string csproj in csprojFiles)
                                {
                                    if (PathBoundary.HasExtension(csproj, ".csproj") &&
                                        PathBoundary.TryResolveConfinedPath(csproj, canonicalRoot, out string confinedCsproj) &&
                                        PathBoundary.HasExtension(confinedCsproj, ".csproj") &&
                                        File.Exists(confinedCsproj))
                                    {
                                        var csprojInfo = new FileInfo(csproj);
                                        foundProject = csprojInfo.LinkTarget != null ? confinedCsproj : Path.GetFullPath(csproj);
                                        break;
                                    }
                                }

                                if (foundProject != null)
                                {
                                    break;
                                }
                            }
                            else
                            {
                                foundProject = Path.GetFullPath(csprojFiles[0]);
                                break;
                            }
                        }
                    }

                    if (hasExplicitRoot && PathBoundary.PathsEqual(effectiveDir, canonicalRoot))
                    {
                        break;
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
            return BuildVerifyArguments(projectFilePath, targetFramework: null, out useNoRestore, canonicalRoot: null);
        }

        public static IReadOnlyList<string> BuildVerifyArguments(
            string projectFilePath,
            string? targetFramework,
            out bool useNoRestore)
        {
            return BuildVerifyArguments(projectFilePath, targetFramework, out useNoRestore, canonicalRoot: null);
        }

        internal static IReadOnlyList<string> BuildVerifyArguments(
            string projectFilePath,
            string? targetFramework,
            out bool useNoRestore,
            string? canonicalRoot)
        {
            useNoRestore = ProjectBuildGraph.CanBuildWithoutRestore(projectFilePath, targetFramework, canonicalRoot);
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

            string confinedProjectPath;
            string workingRootFallback;
            if (_hasBoundRoot)
            {
                if (!_hasValidRoot || string.IsNullOrEmpty(_projectRoot))
                {
                    return false;
                }

                if (string.IsNullOrWhiteSpace(projectFilePath) ||
                    !PathBoundary.HasExtension(projectFilePath, ".csproj") ||
                    !PathBoundary.TryResolveConfinedPath(projectFilePath, _projectRoot, out confinedProjectPath) ||
                    !PathBoundary.HasExtension(confinedProjectPath, ".csproj") ||
                    !File.Exists(confinedProjectPath))
                {
                    return false;
                }

                workingRootFallback = _projectRoot;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(projectFilePath) ||
                    !PathBoundary.HasExtension(projectFilePath, ".csproj") ||
                    PathBoundary.IsUncPath(projectFilePath) ||
                    !File.Exists(projectFilePath))
                {
                    return false;
                }

                confinedProjectPath = Path.GetFullPath(projectFilePath);
                workingRootFallback = Directory.GetCurrentDirectory();
            }

            try
            {
                IReadOnlyList<string> buildArgs = BuildVerifyArguments(
                    confinedProjectPath,
                    targetFramework,
                    out bool useNoRestore,
                    _hasBoundRoot ? _projectRoot : null);

                if (BuildProcessOverride != null)
                {
                    var (exitCode, overriddenOutput) = BuildProcessOverride(buildArgs);
                    buildOutput = overriddenOutput ?? string.Empty;
                    bool ok = exitCode == 0;
                    _executedBuilds.Add(new BuildVerificationInvocation(confinedProjectPath, buildArgs, useNoRestore, ok));
                    return ok;
                }

                var psi = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    WorkingDirectory = Path.GetDirectoryName(confinedProjectPath) ?? workingRootFallback,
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
                _executedBuilds.Add(new BuildVerificationInvocation(confinedProjectPath, buildArgs, useNoRestore, succeeded));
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
