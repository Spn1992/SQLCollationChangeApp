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

        private readonly Dictionary<string, string?> _enclosingProjectDirectoryCache =
            new Dictionary<string, string?>(ProjectBuildGraph.PathComparer);

        private readonly List<BuildVerificationInvocation> _executedBuilds =
            new List<BuildVerificationInvocation>();

        public PatchApplicator(string? projectRoot = null)
        {
            _hasExplicitRoot = !string.IsNullOrWhiteSpace(projectRoot);
            _hasValidRoot = PathBoundary.TryNormalizeProjectRoot(projectRoot, out string canonicalRoot);
            _projectRoot = _hasValidRoot ? canonicalRoot : null;
        }

        internal string? ProjectRoot => _projectRoot;

        internal void BindProjectRootIfDefault(string canonicalProjectRoot)
        {
            if (!_hasExplicitRoot && PathBoundary.TryNormalizeProjectRoot(canonicalProjectRoot, out string normalized))
            {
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

        public static readonly TimeSpan DefaultBuildTimeout = TimeSpan.FromSeconds(120);

        public TimeSpan BuildTimeout { get; set; } = DefaultBuildTimeout;

        internal Func<IReadOnlyList<string>, (int ExitCode, string Output)>? BuildProcessOverride { get; set; }

        public void ClearDirectoryCache()
        {
            _enclosingProjectDirectoryCache.Clear();
            DirectoryScanCount = 0;
        }

        public string? ResolveEnclosingProject(string filePath)
        {
            if (!_hasValidRoot || string.IsNullOrEmpty(_projectRoot))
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
                _projectRoot);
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

            var candidateList = candidates as IList<PatchCandidate> ?? candidates.ToList();
            for (int i = 0; i < candidateList.Count; i++)
            {
                if (candidateList[i] == null)
                {
                    throw new ArgumentNullException(nameof(candidates), "Patch candidate cannot be null.");
                }
            }

            if (candidateList.Count == 0)
            {
                return 0;
            }

            if (!_hasValidRoot || string.IsNullOrEmpty(_projectRoot))
            {
                Console.WriteLine("[ERROR] Invalid project root configured for PatchApplicator.");
                return 0;
            }

            var pathComparer = ProjectBuildGraph.PathComparer;
            var groupedIndices = new Dictionary<string, int>(pathComparer);
            var fileGroups = new List<(string FullPath, List<PatchCandidate> Candidates)>();

            foreach (var candidate in candidateList)
            {
                if (string.IsNullOrWhiteSpace(candidate.TargetFilePath) ||
                    !PathBoundary.HasExtension(candidate.TargetFilePath, ".cs") ||
                    !PathBoundary.TryResolveConfinedPath(candidate.TargetFilePath, _projectRoot, out string confinedTargetPath) ||
                    !PathBoundary.HasExtension(confinedTargetPath, ".cs"))
                {
                    Console.WriteLine($"[ERROR] Target file is outside project root or not a .cs file: {candidate.TargetFilePath}");
                    continue;
                }

                if (!File.Exists(confinedTargetPath))
                {
                    Console.WriteLine($"[ERROR] Target file not found: {confinedTargetPath}");
                    continue;
                }

                if (requireConfirmation)
                {
                    Console.Write($"Apply patch to '{confinedTargetPath}'? [y/N]: ");
                    string? response = Console.ReadLine()?.Trim().ToLowerInvariant();
                    if (response != "y" && response != "yes")
                    {
                        Console.WriteLine("[INFO] Patch application skipped by user.");
                        continue;
                    }
                }

                if (!groupedIndices.TryGetValue(confinedTargetPath, out int groupIdx))
                {
                    groupIdx = fileGroups.Count;
                    groupedIndices[confinedTargetPath] = groupIdx;
                    fileGroups.Add((confinedTargetPath, new List<PatchCandidate>()));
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

                    int insertPos = foundScope
                        ? PatchGenerator.ResolveScopeInsertionPoint(source, scopeInfo)
                        : -1;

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
                return (firstScope.OpenBraceIndex + 1, firstScope.OpenBraceIndex < firstScope.CloseBraceIndex ? firstScope.CloseBraceIndex : -1);
            }

            return (-1, -1);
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
                string startingFilePath = Path.IsPathRooted(filePath.Trim())
                    ? Path.GetFullPath(filePath.Trim())
                    : confinedFilePath;
                string tempRoot = NormalizeCacheDirectoryKey(Path.GetFullPath(Path.GetTempPath()));

                var visitedDirs = directoryCache != null ? new List<string>() : null;
                string? foundProject = null;

                string? dir = Path.GetDirectoryName(startingFilePath);
                while (!string.IsNullOrEmpty(dir))
                {
                    if (!PathBoundary.TryResolveConfinedPath(dir, canonicalRoot, out string confinedDir))
                    {
                        break;
                    }

                    string normalizedDir = NormalizeCacheDirectoryKey(confinedDir);
                    if (string.IsNullOrEmpty(normalizedDir) ||
                        (!PathBoundary.PathsEqual(confinedDir, canonicalRoot) &&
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
                        var csprojFiles = directoryCsprojScanner != null
                            ? directoryCsprojScanner(dir)
                            : Directory.GetFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly);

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
                    }

                    // Stop walking at projectRoot (never inspect parent directories above projectRoot)
                    if (PathBoundary.PathsEqual(confinedDir, canonicalRoot))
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
            return BuildVerifyArguments(projectFilePath, out useNoRestore, canonicalRoot: null);
        }

        internal static IReadOnlyList<string> BuildVerifyArguments(string projectFilePath, out bool useNoRestore, string? canonicalRoot)
        {
            useNoRestore = ProjectBuildGraph.CanBuildWithoutRestore(projectFilePath, canonicalRoot);
            var args = new List<string>(4)
            {
                "build",
                projectFilePath,
                "-p:UseSharedCompilation=false"
            };

            if (useNoRestore)
            {
                args.Add("--no-restore");
            }

            return args;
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
                IReadOnlyList<string> buildArgs = BuildVerifyArguments(confinedProjectPath, out bool useNoRestore, _projectRoot);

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
                    WorkingDirectory = Path.GetDirectoryName(confinedProjectPath) ?? _projectRoot,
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

                var runResult = BoundedProcessRunner.Run(psi, BuildTimeout);
                if (!runResult.Started)
                {
                    return false;
                }

                string combined = (runResult.Stdout + "\n" + runResult.Stderr).Trim();
                if (runResult.TimedOut)
                {
                    int timeoutMs = BuildTimeout <= TimeSpan.Zero
                        ? 1
                        : (int)Math.Min(int.MaxValue, Math.Ceiling(BuildTimeout.TotalMilliseconds));
                    string timeoutMsg = $"[ERROR] Build verification timed out after {timeoutMs} ms.";
                    buildOutput = string.IsNullOrEmpty(combined) ? timeoutMsg : combined + "\n" + timeoutMsg;
                    _executedBuilds.Add(new BuildVerificationInvocation(confinedProjectPath, buildArgs, useNoRestore, succeeded: false));
                    return false;
                }

                buildOutput = combined;
                bool succeeded = runResult.ExitCode == 0;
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

    internal readonly struct BoundedProcessResult
    {
        public bool Started { get; }
        public bool TimedOut { get; }
        public int ExitCode { get; }
        public string Stdout { get; }
        public string Stderr { get; }

        public BoundedProcessResult(bool started, bool timedOut, int exitCode, string stdout, string stderr)
        {
            Started = started;
            TimedOut = timedOut;
            ExitCode = exitCode;
            Stdout = stdout;
            Stderr = stderr;
        }
    }

    internal static class BoundedProcessRunner
    {
        public static BoundedProcessResult Run(ProcessStartInfo psi, TimeSpan timeout)
        {
            if (psi == null) throw new ArgumentNullException(nameof(psi));

            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.Environment["MSBUILDDISABLENODEREUSE"] = "1";

            using var process = Process.Start(psi);
            if (process == null)
            {
                return new BoundedProcessResult(started: false, timedOut: false, exitCode: -1, stdout: string.Empty, stderr: string.Empty);
            }

            string? stdoutPipeToken = OperatingSystem.IsLinux() ? TryGetLinuxPipeToken(process.StandardOutput.BaseStream) : null;
            string? stderrPipeToken = OperatingSystem.IsLinux() ? TryGetLinuxPipeToken(process.StandardError.BaseStream) : null;

            var stdoutBuilder = new StringBuilder();
            var stderrBuilder = new StringBuilder();
            Task stdoutTask = DrainStreamAsync(process.StandardOutput, stdoutBuilder);
            Task stderrTask = DrainStreamAsync(process.StandardError, stderrBuilder);

            int totalTimeoutMs = timeout <= TimeSpan.Zero
                ? 1
                : (timeout.TotalMilliseconds >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)Math.Ceiling(timeout.TotalMilliseconds)));

            var sw = Stopwatch.StartNew();
            bool exited = process.WaitForExit(totalTimeoutMs);
            bool streamsCompleted = false;
            if (exited)
            {
                int remainingMs = Math.Max(0, totalTimeoutMs - (int)sw.ElapsedMilliseconds);
                streamsCompleted = Task.WaitAll(new[] { stdoutTask, stderrTask }, remainingMs);
            }

            bool timedOut = !exited || !streamsCompleted;
            if (timedOut)
            {
                KillProcessTreeAndPipeHolders(process, stdoutPipeToken, stderrPipeToken);
                try { process.StandardOutput.Close(); } catch { }
                try { process.StandardError.Close(); } catch { }
                try { Task.WaitAll(new[] { stdoutTask, stderrTask }, 250); } catch { }
            }

            string stdout;
            lock (stdoutBuilder)
            {
                stdout = stdoutBuilder.ToString();
            }

            string stderr;
            lock (stderrBuilder)
            {
                stderr = stderrBuilder.ToString();
            }

            int exitCode = timedOut ? -1 : SafeGetExitCode(process);
            return new BoundedProcessResult(started: true, timedOut: timedOut, exitCode: exitCode, stdout: stdout, stderr: stderr);
        }

        private static int SafeGetExitCode(Process process)
        {
            try
            {
                return process.ExitCode;
            }
            catch
            {
                return -1;
            }
        }

        private static async Task DrainStreamAsync(StreamReader reader, StringBuilder sink)
        {
            char[] buffer = new char[4096];
            try
            {
                int read;
                while ((read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                {
                    lock (sink)
                    {
                        sink.Append(buffer, 0, read);
                    }
                }
            }
            catch
            {
                // Stream closed during timeout cleanup; keep buffered partial output.
            }
        }

        private static void KillProcessTreeAndPipeHolders(Process process, string? stdoutPipeToken, string? stderrPipeToken)
        {
            HashSet<string>? targetPipes = null;
            if (OperatingSystem.IsLinux())
            {
                stdoutPipeToken ??= TryGetLinuxPipeToken(process.StandardOutput.BaseStream);
                stderrPipeToken ??= TryGetLinuxPipeToken(process.StandardError.BaseStream);
                targetPipes = CollectLinuxSubtreePipeTokens(process, stdoutPipeToken, stderrPipeToken);
            }

            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
            }

            if (OperatingSystem.IsLinux() && targetPipes != null && targetPipes.Count > 0)
            {
                KillLinuxPipeHolders(targetPipes);
            }

            try
            {
                process.WaitForExit(1000);
            }
            catch
            {
            }
        }

        private static string? TryGetLinuxPipeToken(Stream stream)
        {
            try
            {
                if (stream is FileStream fs)
                {
                    long handleVal = fs.SafeFileHandle.DangerousGetHandle().ToInt64();
                    if (handleVal >= 0)
                    {
                        string? linkTarget = new FileInfo($"/proc/self/fd/{handleVal}").LinkTarget;
                        if (!string.IsNullOrEmpty(linkTarget) && linkTarget.StartsWith("pipe:[", StringComparison.Ordinal))
                        {
                            return linkTarget;
                        }
                    }
                }
            }
            catch
            {
            }

            return null;
        }

        private static HashSet<string> CollectLinuxSubtreePipeTokens(Process rootProcess, string? stdoutPipeToken, string? stderrPipeToken)
        {
            var targetPipes = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(stdoutPipeToken)) targetPipes.Add(stdoutPipeToken);
            if (!string.IsNullOrEmpty(stderrPipeToken)) targetPipes.Add(stderrPipeToken);

            int selfPid = Environment.ProcessId;
            int rootPid;
            try
            {
                rootPid = rootProcess.Id;
            }
            catch
            {
                return targetPipes;
            }

            // Record pipes open in our own process so we never target inherited ancestor pipes (e.g. stdin).
            var selfPipes = new HashSet<string>(StringComparer.Ordinal);
            ReadProcessPipeTokens($"/proc/{selfPid}/fd", selfPipes);

            var childrenByParent = new Dictionary<int, List<int>>();
            var pipesByPid = new Dictionary<int, List<string>>();

            try
            {
                foreach (string procEntry in Directory.EnumerateDirectories("/proc"))
                {
                    string dirName = Path.GetFileName(procEntry);
                    if (!int.TryParse(dirName, out int pid) || pid <= 1 || pid == selfPid)
                    {
                        continue;
                    }

                    if (TryReadLinuxParentPid(procEntry, out int ppid))
                    {
                        if (!childrenByParent.TryGetValue(ppid, out var list))
                        {
                            list = new List<int>();
                            childrenByParent[ppid] = list;
                        }
                        list.Add(pid);
                    }

                    var pidPipes = new List<string>();
                    ReadProcessPipeTokens(Path.Combine(procEntry, "fd"), pidPipes);
                    if (pidPipes.Count > 0)
                    {
                        pipesByPid[pid] = pidPipes;
                    }
                }
            }
            catch
            {
                return targetPipes;
            }

            var visitedPids = new HashSet<int>();
            var queue = new Queue<int>();
            visitedPids.Add(rootPid);
            queue.Enqueue(rootPid);

            while (queue.Count > 0)
            {
                int currentPid = queue.Dequeue();

                if (childrenByParent.TryGetValue(currentPid, out var children))
                {
                    foreach (int childPid in children)
                    {
                        if (visitedPids.Add(childPid))
                        {
                            queue.Enqueue(childPid);
                        }
                    }
                }

                if (pipesByPid.TryGetValue(currentPid, out var currentPipes))
                {
                    foreach (string pipeToken in currentPipes)
                    {
                        if (!selfPipes.Contains(pipeToken) ||
                            string.Equals(pipeToken, stdoutPipeToken, StringComparison.Ordinal) ||
                            string.Equals(pipeToken, stderrPipeToken, StringComparison.Ordinal))
                        {
                            targetPipes.Add(pipeToken);
                        }
                    }
                }
            }

            return targetPipes;
        }

        private static bool TryReadLinuxParentPid(string procEntry, out int ppid)
        {
            ppid = 0;
            try
            {
                string statusPath = Path.Combine(procEntry, "status");
                foreach (string line in File.ReadLines(statusPath))
                {
                    if (line.StartsWith("PPid:", StringComparison.Ordinal))
                    {
                        return int.TryParse(line.Substring("PPid:".Length).Trim(), out ppid);
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        private static void ReadProcessPipeTokens(string fdDir, ICollection<string> destination)
        {
            try
            {
                foreach (string fdPath in Directory.EnumerateFileSystemEntries(fdDir))
                {
                    string? target = new FileInfo(fdPath).LinkTarget;
                    if (!string.IsNullOrEmpty(target) && target.StartsWith("pipe:[", StringComparison.Ordinal))
                    {
                        destination.Add(target);
                    }
                }
            }
            catch
            {
            }
        }

        private static void KillLinuxPipeHolders(HashSet<string> targetPipes)
        {
            int selfPid = Environment.ProcessId;
            try
            {
                foreach (string procEntry in Directory.EnumerateDirectories("/proc"))
                {
                    string dirName = Path.GetFileName(procEntry);
                    if (!int.TryParse(dirName, out int pid) || pid <= 1 || pid == selfPid)
                    {
                        continue;
                    }

                    string fdDir = Path.Combine(procEntry, "fd");
                    bool holdsPipe = false;
                    try
                    {
                        foreach (string fdPath in Directory.EnumerateFileSystemEntries(fdDir))
                        {
                            string? target = new FileInfo(fdPath).LinkTarget;
                            if (!string.IsNullOrEmpty(target) && targetPipes.Contains(target))
                            {
                                holdsPipe = true;
                                break;
                            }
                        }
                    }
                    catch
                    {
                        continue;
                    }

                    if (holdsPipe)
                    {
                        try
                        {
                            using var holder = Process.GetProcessById(pid);
                            holder.Kill(entireProcessTree: true);
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }
        }
    }
}
