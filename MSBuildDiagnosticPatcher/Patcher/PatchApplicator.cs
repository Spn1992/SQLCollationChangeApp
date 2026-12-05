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

            var pathComparer = ProjectBuildGraph.PathComparer;
            var groupedIndices = new Dictionary<string, int>(pathComparer);
            var fileGroups = new List<(string ConfinedPath, List<PatchCandidate> Candidates)>();

            foreach (var candidate in candidates)
            {
                if (candidate == null)
                {
                    throw new ArgumentNullException(nameof(candidates), "Patch candidate cannot be null.");
                }

                if (!_hasValidRoot || string.IsNullOrEmpty(_projectRoot))
                {
                    Console.WriteLine("[ERROR] Invalid project root configured for PatchApplicator.");
                    return 0;
                }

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
            foreach (var (confinedPath, confirmedCandidates) in fileGroups)
            {
                totalApplied += ApplyConfirmedGroupToFile(confinedPath, confirmedCandidates, originalFileSnapshots);
            }

            return totalApplied;
        }

        private static int ApplyConfirmedGroupToFile(
            string confinedPath,
            List<PatchCandidate> confirmedCandidates,
            IDictionary<string, (string Content, Encoding Encoding)>? originalFileSnapshots)
        {
            var (source, encoding, _) = PatchGenerator.ReadFileWithEncoding(confinedPath);
            if (originalFileSnapshots != null)
            {
                if (!originalFileSnapshots.ContainsKey(confinedPath))
                {
                    originalFileSnapshots[confinedPath] = (source, encoding);
                }

                foreach (var candidate in confirmedCandidates)
                {
                    if (!string.IsNullOrWhiteSpace(candidate.TargetFilePath))
                    {
                        string rawFull = Path.GetFullPath(candidate.TargetFilePath);
                        if (!originalFileSnapshots.ContainsKey(rawFull))
                        {
                            originalFileSnapshots[rawFull] = (source, encoding);
                        }
                    }
                }
            }

            string newline = PatchGenerator.DetectNewline(source);
            var scanned = CSharpLexer.Scan(source);
            string masked = scanned.CommentsAndLiteralsMasked;

            var scopeCache = new Dictionary<string, CachedTypeScope>(StringComparer.Ordinal);
            var spliceGroupByOffset = new Dictionary<int, SpliceOffsetGroup>();
            var spliceGroups = new List<SpliceOffsetGroup>();
            var augmentationsByDeclStart = new Dictionary<int, (PatchGenerator.ClassMemberDeclaration Decl, bool ReqGet, bool ReqSet, bool ReqInit)>();
            var candidateOutcomes = new List<(PatchCandidate Candidate, SpliceOffsetGroup? OffsetGroup, bool HasAugmentation)>();
            int appliedInFile = 0;

            foreach (var candidate in confirmedCandidates)
            {
                string typeKey = candidate.TargetTypeName?.Trim() ?? string.Empty;
                if (!scopeCache.TryGetValue(typeKey, out var cachedScope))
                {
                    bool foundScope = CSharpLexer.TryFindTypeScopeFromMasked(masked, typeKey, out var scopeInfo);
                    ExistingClassMembers existingMembers = foundScope && scopeInfo.CloseBraceIndex > scopeInfo.OpenBraceIndex
                        ? ExtractExistingMembersFromMaskedRange(source, masked, scopeInfo.OpenBraceIndex + 1, scopeInfo.CloseBraceIndex)
                        : new ExistingClassMembers();

                    int insertPos = string.IsNullOrWhiteSpace(typeKey)
                        ? PatchGenerator.FindClassInsertionPointFromMasked(source, masked, typeKey)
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
                    Console.WriteLine($"[INFO] Target file already contains implementation. Skipped: {confinedPath}");
                    candidate.IsApplied = true;
                    appliedInFile++;
                    continue;
                }

                bool hasAugmentation = false;
                var entriesForInsertion = new List<PatchMemberEntry>(missingAgainstFile.Count);

                foreach (var entry in missingAgainstFile)
                {
                    if (cachedScope.FoundScope &&
                        (entry.IsProperty || PatchGenerator.IsIndexerMemberEntry(entry)) &&
                        PatchGenerator.TryFindMatchingIncompletePropertyOrIndexer(
                            entry,
                            cachedScope.ExistingMembers.Declarations,
                            out var matchedDecl,
                            out bool reqGet,
                            out bool reqSet,
                            out bool reqInit))
                    {
                        hasAugmentation = true;
                        if (augmentationsByDeclStart.TryGetValue(matchedDecl.HeaderTokensStart, out var prevAug))
                        {
                            augmentationsByDeclStart[matchedDecl.HeaderTokensStart] = (
                                matchedDecl,
                                prevAug.ReqGet || reqGet,
                                prevAug.ReqSet || reqSet,
                                prevAug.ReqInit || reqInit);
                        }
                        else
                        {
                            augmentationsByDeclStart[matchedDecl.HeaderTokensStart] = (matchedDecl, reqGet, reqSet, reqInit);
                        }
                    }
                    else
                    {
                        entriesForInsertion.Add(entry);
                    }
                }

                if (entriesForInsertion.Count == 0 && hasAugmentation)
                {
                    candidateOutcomes.Add((candidate, null, true));
                    continue;
                }

                if (cachedScope.InsertPos < 0)
                {
                    if (hasAugmentation)
                    {
                        candidateOutcomes.Add((candidate, null, true));
                    }
                    else
                    {
                        Console.WriteLine($"[ERROR] Could not find class '{candidate.TargetTypeName}' insertion point in {confinedPath}");
                    }
                    continue;
                }

                if (!spliceGroupByOffset.TryGetValue(cachedScope.InsertPos, out var offsetGroup))
                {
                    offsetGroup = new SpliceOffsetGroup(cachedScope.InsertPos);
                    spliceGroupByOffset[cachedScope.InsertPos] = offsetGroup;
                    spliceGroups.Add(offsetGroup);
                }

                bool hasNonWhitespaceCodeInCandidate = false;
                foreach (var entry in entriesForInsertion)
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

                if (!hasNonWhitespaceCodeInCandidate && !hasAugmentation)
                {
                    Console.WriteLine($"[INFO] Target file already contains implementation. Skipped: {confinedPath}");
                    candidate.IsApplied = true;
                    appliedInFile++;
                    continue;
                }

                candidateOutcomes.Add((candidate, hasNonWhitespaceCodeInCandidate ? offsetGroup : null, hasAugmentation));
            }

            var activeSplices = new List<(int StartPos, int ReplaceLength, string ReplacementText)>(
                spliceGroups.Count + augmentationsByDeclStart.Count);

            foreach (var aug in augmentationsByDeclStart.Values)
            {
                if (PatchGenerator.TryBuildAugmentedMemberReplacement(
                    source,
                    masked,
                    aug.Decl,
                    aug.ReqGet,
                    aug.ReqSet,
                    aug.ReqInit,
                    newline,
                    out int repStart,
                    out int repLen,
                    out string repText))
                {
                    activeSplices.Add((repStart, repLen, repText));
                }
            }

            foreach (var group in spliceGroups)
            {
                if (group.NormalizedStubs.Count == 0)
                {
                    continue;
                }

                string combinedStubs = string.Join(newline + newline, group.NormalizedStubs);
                string insertionText = newline + combinedStubs + newline;
                activeSplices.Add((group.InsertPos, 0, insertionText));
            }

            if (activeSplices.Count == 0)
            {
                foreach (var (cand, _, _) in candidateOutcomes)
                {
                    Console.WriteLine($"[INFO] Target file already contains implementation. Skipped: {confinedPath}");
                    cand.IsApplied = true;
                    appliedInFile++;
                }
                return appliedInFile;
            }

            // Sort in descending order of start offsets so earlier offsets remain valid
            activeSplices.Sort(static (a, b) => b.StartPos.CompareTo(a.StartPos));

            string updatedSource = PatchGenerator.ApplySplicesDescending(source, activeSplices);
            File.WriteAllText(confinedPath, updatedSource, encoding);

            // Preserve candidate order when logging and marking applied candidates
            foreach (var (candidate, offsetGroup, hasAugmentation) in candidateOutcomes)
            {
                bool modifiedByInsertion = offsetGroup != null && offsetGroup.NormalizedStubs.Count > 0;
                if (modifiedByInsertion || hasAugmentation)
                {
                    candidate.IsApplied = true;
                    appliedInFile++;
                    Console.WriteLine($"[SUCCESS] Successfully applied patch to '{confinedPath}'.");
                }
                else
                {
                    Console.WriteLine($"[INFO] Target file already contains implementation. Skipped: {confinedPath}");
                    candidate.IsApplied = true;
                    appliedInFile++;
                }
            }

            return appliedInFile;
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
            bool isEvent = PatchGenerator.IsEventMemberEntry(entry);
            bool isIndexer = !isEvent && PatchGenerator.IsIndexerMemberEntry(entry);

            if (isEvent && !string.IsNullOrWhiteSpace(entry.MemberName))
            {
                string cleanEventName = entry.MemberName.TrimStart('@');
                if (cachedScope.ExistingMembers.Events.Contains(cleanEventName))
                {
                    return true;
                }
            }
            else if (isIndexer)
            {
                var expectedParams = entry.ParameterTypes != null && entry.ParameterTypes.Count > 0
                    ? entry.ParameterTypes
                    : PatchGenerator.ExtractNormalizedParameterTypes(entry.ParameterList);

                string indexerKey = BuildIndexerSignatureKey(expectedParams);
                if (cachedScope.ExistingMembers.Indexers.TryGetValue(indexerKey, out var existingIdx))
                {
                    var (reqGet, reqSet, reqInit, hasExplicit) = PatchGenerator.GetRequiredStubAccessors(entry);
                    if (!hasExplicit)
                    {
                        return existingIdx.IsPublicOrExplicit;
                    }
                    return PatchGenerator.IsAccessorRequirementSatisfied(existingIdx, reqGet, reqSet, reqInit);
                }
            }
            else if (entry.IsProperty && !string.IsNullOrWhiteSpace(entry.MemberName))
            {
                string cleanPropName = entry.MemberName.TrimStart('@');
                if (cachedScope.ExistingMembers.Properties.TryGetValue(cleanPropName, out var existingProp))
                {
                    var (reqGet, reqSet, reqInit, hasExplicit) = PatchGenerator.GetRequiredStubAccessors(entry);
                    if (!hasExplicit)
                    {
                        return existingProp.IsPublicOrExplicit;
                    }
                    return PatchGenerator.IsAccessorRequirementSatisfied(existingProp, reqGet, reqSet, reqInit);
                }
            }
            else if (!string.IsNullOrWhiteSpace(entry.MemberName))
            {
                var expectedParams = entry.ParameterTypes != null && entry.ParameterTypes.Count > 0
                    ? entry.ParameterTypes
                    : PatchGenerator.ExtractNormalizedParameterTypes(entry.ParameterList);

                string comparableMethodName = PatchGenerator.BuildComparableMethodName(entry.MemberName);
                string methodKey = BuildMethodSignatureKey(comparableMethodName, expectedParams);
                if (cachedScope.ExistingMembers.MethodSignatureKeys.Contains(methodKey))
                {
                    return true;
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
            bool isEvent = PatchGenerator.IsEventMemberEntry(entry);
            bool isIndexer = !isEvent && PatchGenerator.IsIndexerMemberEntry(entry);

            if (isEvent && !string.IsNullOrWhiteSpace(entry.MemberName))
            {
                if (queued.Events.Contains(entry.MemberName.TrimStart('@')))
                {
                    return true;
                }
            }
            else if (isIndexer)
            {
                var expectedParams = entry.ParameterTypes != null && entry.ParameterTypes.Count > 0
                    ? entry.ParameterTypes
                    : PatchGenerator.ExtractNormalizedParameterTypes(entry.ParameterList);
                if (queued.Indexers.ContainsKey(BuildIndexerSignatureKey(expectedParams)))
                {
                    return true;
                }
            }
            else if (!string.IsNullOrWhiteSpace(entry.MemberName))
            {
                if (entry.IsProperty)
                {
                    if (queued.Properties.ContainsKey(entry.MemberName.TrimStart('@')))
                    {
                        return true;
                    }
                }
                else
                {
                    var expectedParams = entry.ParameterTypes != null && entry.ParameterTypes.Count > 0
                        ? entry.ParameterTypes
                        : PatchGenerator.ExtractNormalizedParameterTypes(entry.ParameterList);
                    string comparableMethodName = PatchGenerator.BuildComparableMethodName(entry.MemberName);
                    string methodKey = BuildMethodSignatureKey(comparableMethodName, expectedParams);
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
            bool isEvent = PatchGenerator.IsEventMemberEntry(entry);
            bool isIndexer = !isEvent && PatchGenerator.IsIndexerMemberEntry(entry);

            if (isEvent && !string.IsNullOrWhiteSpace(entry.MemberName))
            {
                queued.Events.Add(entry.MemberName.TrimStart('@'));
            }
            else if (isIndexer)
            {
                var expectedParams = entry.ParameterTypes != null && entry.ParameterTypes.Count > 0
                    ? entry.ParameterTypes
                    : PatchGenerator.ExtractNormalizedParameterTypes(entry.ParameterList);
                queued.Indexers[BuildIndexerSignatureKey(expectedParams)] = new PatchGenerator.ClassMemberDeclaration
                {
                    Kind = PatchGenerator.MemberDeclarationKind.Indexer,
                    MemberName = "this",
                    IsPublicOrExplicit = true,
                    HasPublicGet = true,
                    HasPublicSet = true,
                    HasPublicInit = true
                };
            }
            else if (!string.IsNullOrWhiteSpace(entry.MemberName))
            {
                if (entry.IsProperty)
                {
                    queued.Properties[entry.MemberName.TrimStart('@')] = new PatchGenerator.ClassMemberDeclaration
                    {
                        Kind = PatchGenerator.MemberDeclarationKind.Property,
                        MemberName = entry.MemberName.TrimStart('@'),
                        IsPublicOrExplicit = true,
                        HasPublicGet = true,
                        HasPublicSet = true,
                        HasPublicInit = true
                    };
                }
                else
                {
                    var expectedParams = entry.ParameterTypes != null && entry.ParameterTypes.Count > 0
                        ? entry.ParameterTypes
                        : PatchGenerator.ExtractNormalizedParameterTypes(entry.ParameterList);
                    string comparableMethodName = PatchGenerator.BuildComparableMethodName(entry.MemberName);
                    queued.MethodSignatureKeys.Add(BuildMethodSignatureKey(comparableMethodName, expectedParams));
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
            public List<PatchGenerator.ClassMemberDeclaration> Declarations { get; } = new List<PatchGenerator.ClassMemberDeclaration>();
            public HashSet<string> MethodSignatureKeys { get; } = new HashSet<string>(StringComparer.Ordinal);
            public HashSet<string> Events { get; } = new HashSet<string>(StringComparer.Ordinal);
            public Dictionary<string, PatchGenerator.ClassMemberDeclaration> Properties { get; } =
                new Dictionary<string, PatchGenerator.ClassMemberDeclaration>(StringComparer.Ordinal);
            public Dictionary<string, PatchGenerator.ClassMemberDeclaration> Indexers { get; } =
                new Dictionary<string, PatchGenerator.ClassMemberDeclaration>(StringComparer.Ordinal);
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
            public ExistingClassMembers QueuedMembers { get; } = new ExistingClassMembers();

            public SpliceOffsetGroup(int insertPos)
            {
                InsertPos = insertPos;
            }
        }

        private static ExistingClassMembers ExtractExistingMembersFromMaskedRange(string source, string masked, int bodyStart, int bodyEnd)
        {
            var result = new ExistingClassMembers();
            var declarations = PatchGenerator.ExtractClassMemberDeclarations(source, masked, bodyStart, bodyEnd);
            foreach (var decl in declarations)
            {
                result.Declarations.Add(decl);
                switch (decl.Kind)
                {
                    case PatchGenerator.MemberDeclarationKind.Method:
                        if (decl.IsPublicOrExplicit)
                        {
                            result.MethodSignatureKeys.Add(BuildMethodSignatureKey(decl.MemberName, decl.NormalizedParamTypes));
                        }
                        break;
                    case PatchGenerator.MemberDeclarationKind.Event:
                        if (decl.IsPublicOrExplicit)
                        {
                            result.Events.Add(decl.MemberName);
                        }
                        break;
                    case PatchGenerator.MemberDeclarationKind.Property:
                        result.Properties.TryAdd(decl.MemberName, decl);
                        break;
                    case PatchGenerator.MemberDeclarationKind.Indexer:
                        result.Indexers.TryAdd(BuildIndexerSignatureKey(decl.NormalizedParamTypes), decl);
                        break;
                }
            }

            return result;
        }

        private static string BuildIndexerSignatureKey(IReadOnlyList<string> normalizedParamTypes)
        {
            return $"this({string.Join(",", normalizedParamTypes)})";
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
