using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MSBuildDiagnosticPatcher.Models;

namespace MSBuildDiagnosticPatcher.Patcher
{
    public class PatchGenerator
    {
        internal const int MaxTypeNormalizationDepth = 64;

        private readonly InterfaceDefinitionResolver _resolver;

        private static readonly HashSet<string> ValueTypeNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "bool", "byte", "sbyte", "char", "decimal", "double", "float",
            "int", "uint", "long", "ulong", "short", "ushort", "nint", "nuint",
            "DateTime", "DateTimeOffset", "TimeSpan", "Guid", "CancellationToken"
        };

        private static readonly HashSet<string> MemberModifierKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "public", "private", "protected", "internal", "static", "virtual",
            "override", "abstract", "sealed", "async", "extern", "unsafe",
            "new", "partial", "readonly", "volatile", "required"
        };

        private static readonly HashSet<string> TypeDeclarationModifiers = new HashSet<string>(StringComparer.Ordinal)
        {
            "public", "private", "protected", "internal", "file",
            "new", "abstract", "sealed", "static", "readonly",
            "ref", "unsafe", "partial"
        };

        private static readonly HashSet<string> DisallowedDeclarationNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "where", "class", "struct", "record", "interface", "namespace", "default", "new",
            "public", "private", "protected", "internal", "sealed", "abstract", "static",
            "readonly", "ref", "unsafe", "partial", "void", "return", "in", "out"
        };

        private static readonly HashSet<string> NonSubstitutableBuiltInNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "bool", "byte", "sbyte", "char", "decimal", "double", "float",
            "int", "uint", "long", "ulong", "short", "ushort", "nint", "nuint",
            "object", "string", "void", "CancellationToken", "Task", "ValueTask",
            "Guid", "DateTime", "DateTimeOffset", "TimeSpan"
        };

        internal readonly struct ParsedTypeReference
        {
            public string RawText { get; }
            public string QualifierPrefix { get; }
            public string ShortName { get; }
            public IReadOnlyList<string> TypeArguments { get; }
            public int Arity => TypeArguments.Count > 0 ? TypeArguments.Count : _explicitTickArity;
            public string ArityKey => $"{ShortName}`{Arity}";
            public string DisplayName => TypeArguments.Count > 0
                ? $"{ShortName}<{string.Join(", ", TypeArguments)}>"
                : ShortName;

            private readonly int _explicitTickArity;

            public ParsedTypeReference(
                string rawText,
                string qualifierPrefix,
                string shortName,
                IReadOnlyList<string> typeArguments,
                int explicitTickArity = 0)
            {
                RawText = rawText;
                QualifierPrefix = qualifierPrefix;
                ShortName = shortName;
                TypeArguments = typeArguments;
                _explicitTickArity = explicitTickArity;
            }
        }

        internal sealed class DiscoveredTypeDeclaration
        {
            public string ShortName { get; set; } = string.Empty;
            public string Kind { get; set; } = string.Empty;
            public string Namespace { get; set; } = string.Empty;
            public List<(string ShortName, int Arity, string DisplaySegment)> EnclosingTypes { get; set; } = new();
            public List<string> TypeParameters { get; set; } = new();
            public int Arity => TypeParameters.Count;
            public string TypeQualifiedDisplay { get; set; } = string.Empty;
            public string FullDisplayName { get; set; } = string.Empty;
            public string EffectiveClassName { get; set; } = string.Empty;
            public string FullArityKey { get; set; } = string.Empty;
            public bool IsSealed { get; set; }
            public bool IsStruct { get; set; }
            public bool IsRecord { get; set; }
            public int OpenBrace { get; set; } = -1;
            public int CloseBrace { get; set; } = -1;
            public int SemicolonTerminator { get; set; } = -1;
            public List<ParsedTypeReference> BaseTypes { get; set; } = new();
            public HashSet<string> SynthesizedProperties { get; set; } = new(StringComparer.Ordinal);
            public List<(string OriginalBody, string SanitizedBody, int OpenBrace, int CloseBrace)> BodyParts { get; set; } = new();
        }

        internal sealed class IndexedInterfaceDeclaration
        {
            public string ShortName { get; set; } = string.Empty;
            public string Namespace { get; set; } = string.Empty;
            public string ScopePrefix { get; set; } = string.Empty;
            public List<string> TypeParameters { get; set; } = new();
            public int Arity => TypeParameters.Count;
            public string ArityKey => $"{ShortName}`{Arity}";
            public string FullArityKey { get; set; } = string.Empty;
            public List<ParsedTypeReference> BaseInterfaces { get; set; } = new();
            public List<InterfaceMemberInfo> DirectMembers { get; set; } = new();
        }

        private sealed class ExternalInterfaceFallback
        {
            public string ShortName { get; set; } = string.Empty;
            public int Arity { get; set; }
            public List<string> PlaceholderNames { get; set; } = new();
            public List<InterfaceMemberInfo> ParameterizedMembers { get; set; } = new();
        }

        private sealed class InterfaceGraphIndex
        {
            public Dictionary<string, List<IndexedInterfaceDeclaration>> ByArityKey { get; } =
                new Dictionary<string, List<IndexedInterfaceDeclaration>>(StringComparer.Ordinal);

            public Dictionary<string, ExternalInterfaceFallback> ExternalByArityKey { get; } =
                new Dictionary<string, ExternalInterfaceFallback>(StringComparer.Ordinal);
        }

        private sealed class FilePatchSession
        {
            public string FilePath { get; }
            public string OriginalContentWithoutBom { get; }
            public string WorkingContentWithoutBom { get; set; }
            public string CommentStrippedOriginal { get; }
            public bool HasUtf8Bom { get; }
            public string Newline { get; }
            public List<DiscoveredTypeDeclaration> DiscoveredTypes { get; }
            public List<IndexedInterfaceDeclaration> IndexedInterfaces { get; }
            public List<(int InsertPos, int DeltaLength)> AppliedInsertions { get; } = new();
            public List<PatchCandidate> EmittedCandidates { get; } = new();

            public FilePatchSession(
                string filePath,
                string contentWithoutBom,
                bool hasUtf8Bom,
                List<DiscoveredTypeDeclaration> discoveredTypes,
                List<IndexedInterfaceDeclaration> indexedInterfaces)
            {
                FilePath = filePath;
                OriginalContentWithoutBom = contentWithoutBom;
                WorkingContentWithoutBom = contentWithoutBom;
                CommentStrippedOriginal = CSharpLexer.StripComments(contentWithoutBom);
                HasUtf8Bom = hasUtf8Bom;
                Newline = DetectNewline(contentWithoutBom);
                DiscoveredTypes = discoveredTypes;
                IndexedInterfaces = indexedInterfaces;
            }

            public (int OpenBrace, int CloseBrace) GetShiftedBraces(int initialOpenBrace, int initialCloseBrace)
            {
                int open = initialOpenBrace;
                int close = initialCloseBrace;
                foreach (var (insertPos, delta) in AppliedInsertions)
                {
                    if (open >= insertPos) open += delta;
                    if (close >= insertPos) close += delta;
                }
                return (open, close);
            }

            public int GetShiftedOffset(int initialOffset)
            {
                int pos = initialOffset;
                foreach (var (insertPos, delta) in AppliedInsertions)
                {
                    if (pos >= insertPos) pos += delta;
                }
                return pos;
            }
        }

        internal readonly struct DiffLine : IEquatable<DiffLine>
        {
            public string Content { get; }
            public string Terminator { get; }

            public DiffLine(string content, string terminator)
            {
                Content = content;
                Terminator = terminator;
            }

            public bool Equals(DiffLine other) =>
                string.Equals(Content, other.Content, StringComparison.Ordinal) &&
                string.Equals(Terminator, other.Terminator, StringComparison.Ordinal);

            public override bool Equals(object? obj) => obj is DiffLine other && Equals(other);

            public override int GetHashCode() => HashCode.Combine(Content, Terminator);
        }

        public PatchGenerator(InterfaceDefinitionResolver? resolver = null)
        {
            _resolver = resolver ?? new InterfaceDefinitionResolver();
        }

        public List<PatchCandidate> GeneratePatches(
            IEnumerable<CompilerDiagnostic> diagnostics,
            string? projectRoot = null)
        {
            var candidates = new List<PatchCandidate>();
            if (diagnostics == null)
            {
                return candidates;
            }

            if (!PathBoundary.TryNormalizeProjectRoot(projectRoot, out string canonicalRoot))
            {
                return candidates;
            }

            bool hasExplicitProjectRoot = !string.IsNullOrWhiteSpace(projectRoot);

            var patchedClasses = new HashSet<string>(PathBoundary.PathComparer);
            var usedPatchFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var affectedInterfaces = new Dictionary<string, (string SampleContextFile, string SearchRoot, List<InterfaceMemberInfo> DiagnosticMembers)>(
                StringComparer.Ordinal);
            var downstreamScanRoots = new HashSet<string>(PathBoundary.PathComparer);
            var fileSessions = new Dictionary<string, FilePatchSession>(StringComparer.Ordinal);

            if (hasExplicitProjectRoot)
            {
                downstreamScanRoots.Add(canonicalRoot);
            }

            // Parse and group CS0535 diagnostics by (targetFilePath, ClassName)
            var parsedEntries = new List<(string TargetFilePath, string FileKey, string ClassName, string InterfaceName, string MemberName, string ExpectedParamTypes, DiagnosticSeverity Severity, string ProjectPath)>();

            foreach (var diag in diagnostics)
            {
                if (diag == null || !diag.Code.Equals("CS0535", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var parsed = InterfaceDefinitionResolver.ParseCs0535Message(diag.Message);
                if (parsed == null)
                {
                    continue;
                }

                string? targetFilePath = ResolveAbsoluteFilePath(diag.FilePath, canonicalRoot, diag.ProjectPath);
                if (string.IsNullOrEmpty(targetFilePath))
                {
                    continue;
                }

                string fileKey = GetCanonicalFileKey(targetFilePath!);

                parsedEntries.Add((
                    targetFilePath!,
                    fileKey,
                    parsed.Value.ClassName,
                    parsed.Value.InterfaceName,
                    parsed.Value.MemberName,
                    parsed.Value.ExpectedParamTypes,
                    diag.Severity,
                    diag.ProjectPath));
            }

            var groupedByFileAndType = parsedEntries
                .GroupBy(e => (e.FileKey, e.ClassName))
                .ToList();

            var resolvedUpstreamPlans = new List<(
                string TargetFilePath,
                string FileKey,
                string TargetClassName,
                FilePatchSession Session,
                DiscoveredTypeDeclaration? MatchedDecl,
                List<InterfaceMemberInfo> MemberInfos,
                List<string> DistinctInterfaces,
                int ResolvedDiagnosticCount)>();

            foreach (var group in groupedByFileAndType)
            {
                var first = group.First();
                string targetFilePath = first.TargetFilePath;
                string targetClassName = group.Key.ClassName;

                if (string.IsNullOrWhiteSpace(targetClassName) ||
                    !PathBoundary.IsValidTypeOrInterfaceName(targetClassName.Trim()))
                {
                    continue;
                }

                // Re-verify confinement and .cs extension immediately prior to reading file content
                if (!PathBoundary.HasExtension(targetFilePath, ".cs") ||
                    !PathBoundary.TryResolveConfinedPath(targetFilePath, canonicalRoot, out string verifiedTargetPath) ||
                    !PathBoundary.HasExtension(verifiedTargetPath, ".cs") ||
                    !File.Exists(verifiedTargetPath))
                {
                    continue;
                }

                var session = TryGetOrCreateFileSession(verifiedTargetPath, canonicalRoot, fileSessions);
                if (session == null)
                {
                    continue;
                }

                var matchedDecl = ResolveMatchingTypeDeclaration(session.DiscoveredTypes, targetClassName);
                patchedClasses.Add($"{verifiedTargetPath}|{targetClassName}");
                patchedClasses.Add($"{verifiedTargetPath}|{NormalizeClassArityKey(targetClassName)}");
                if (matchedDecl != null)
                {
                    patchedClasses.Add($"{verifiedTargetPath}|{matchedDecl.FullArityKey}");
                }

                var memberInfos = new List<InterfaceMemberInfo>();
                var seenMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var resolvedMemberKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var distinctInterfaces = new List<string>();
                int resolvedDiagnosticCount = 0;

                foreach (var entry in group)
                {
                    string memberKey = $"{targetClassName}|{entry.InterfaceName}.{entry.MemberName}({entry.ExpectedParamTypes})";
                    if (!seenMembers.Add(memberKey))
                    {
                        if (entry.Severity == DiagnosticSeverity.Error && resolvedMemberKeys.Contains(memberKey))
                        {
                            resolvedDiagnosticCount++;
                        }
                        continue;
                    }

                    if (!distinctInterfaces.Contains(entry.InterfaceName, StringComparer.Ordinal))
                    {
                        distinctInterfaces.Add(entry.InterfaceName);
                    }

                    string interfaceSearchRoot = hasExplicitProjectRoot
                        ? canonicalRoot
                        : FindRepoRoot(verifiedTargetPath, canonicalRoot)
                            ?? ResolveProjectDirectory(entry.ProjectPath, canonicalRoot)
                            ?? canonicalRoot;

                    if (!hasExplicitProjectRoot && !string.IsNullOrWhiteSpace(interfaceSearchRoot))
                    {
                        downstreamScanRoots.Add(interfaceSearchRoot);
                    }

                    var member = _resolver.ResolveInterfaceMember(
                        entry.InterfaceName,
                        entry.MemberName,
                        entry.ExpectedParamTypes,
                        verifiedTargetPath,
                        interfaceSearchRoot);

                    if (member != null)
                    {
                        memberInfos.Add(member);
                        resolvedMemberKeys.Add(memberKey);
                        if (entry.Severity == DiagnosticSeverity.Error)
                        {
                            resolvedDiagnosticCount++;
                        }

                        if (!affectedInterfaces.TryGetValue(entry.InterfaceName, out var ifaceEntry))
                        {
                            ifaceEntry = (verifiedTargetPath, interfaceSearchRoot, new List<InterfaceMemberInfo>());
                            affectedInterfaces[entry.InterfaceName] = ifaceEntry;
                        }
                        ifaceEntry.DiagnosticMembers.Add(member);
                    }
                }

                if (memberInfos.Count == 0)
                {
                    continue;
                }

                resolvedUpstreamPlans.Add((
                    verifiedTargetPath,
                    group.Key.FileKey,
                    targetClassName,
                    session,
                    matchedDecl,
                    memberInfos,
                    distinctInterfaces,
                    resolvedDiagnosticCount));
            }

            var upstreamPatchCountPerFile = resolvedUpstreamPlans
                .GroupBy(p => p.FileKey, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

            foreach (var plan in resolvedUpstreamPlans)
            {
                var session = plan.Session;
                bool omitVirtual = plan.MatchedDecl != null
                    ? (plan.MatchedDecl.IsSealed || plan.MatchedDecl.IsStruct)
                    : ShouldOmitVirtual(session.OriginalContentWithoutBom, plan.TargetClassName);

                var memberEntries = BuildPatchMemberEntries(
                    plan.MemberInfos,
                    session,
                    plan.MatchedDecl,
                    plan.TargetClassName,
                    omitVirtual);

                string stubsCode = string.Join(session.Newline + session.Newline, memberEntries.Select(m => m.GeneratedCode));
                string interfaceSummary = string.Join(", ", plan.DistinctInterfaces);

                bool hasMultipleTypesInFile = upstreamPatchCountPerFile.TryGetValue(plan.FileKey, out int count) && count > 1;
                string patchFileName = BuildUniquePatchFileName(
                    plan.TargetFilePath,
                    plan.TargetClassName,
                    hasMultipleTypesInFile,
                    usedPatchFileNames);

                var patchCandidate = CreateAndAdvanceSessionPatch(
                    session,
                    plan.MatchedDecl,
                    plan.TargetClassName,
                    interfaceSummary,
                    stubsCode,
                    canonicalRoot,
                    memberEntries,
                    patchFileName);

                if (patchCandidate != null)
                {
                    patchCandidate.ResolvedErrorCount = plan.ResolvedDiagnosticCount;
                    candidates.Add(patchCandidate);
                }
            }

            // Discover uncompiled downstream types implementing affected interfaces (e.g. mocks, structs, records, derived/generic interfaces)
            if (affectedInterfaces.Count > 0)
            {
                foreach (string scanRoot in downstreamScanRoots)
                {
                    if (Directory.Exists(scanRoot))
                    {
                        DiscoverDownstreamCs0535Patches(
                            scanRoot,
                            canonicalRoot,
                            affectedInterfaces,
                            patchedClasses,
                            usedPatchFileNames,
                            fileSessions,
                            candidates);
                    }
                }
            }

            return candidates;
        }

        private void DiscoverDownstreamCs0535Patches(
            string scanRoot,
            string canonicalRoot,
            Dictionary<string, (string SampleContextFile, string SearchRoot, List<InterfaceMemberInfo> DiagnosticMembers)> affectedInterfaces,
            HashSet<string> patchedClasses,
            HashSet<string> usedPatchFileNames,
            Dictionary<string, FilePatchSession> fileSessions,
            List<PatchCandidate> candidates)
        {
            var sourceFiles = EnumerateSourceFiles(scanRoot, canonicalRoot).ToList();
            var interfaceIndex = BuildInterfaceGraphIndex(sourceFiles, canonicalRoot, affectedInterfaces, fileSessions);

            var expandedAffectedArityKeys = ExpandAffectedInterfaceArityKeys(interfaceIndex, affectedInterfaces.Keys);
            if (expandedAffectedArityKeys.Count == 0)
            {
                return;
            }

            var affectedShortNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (string arityKey in expandedAffectedArityKeys)
            {
                int tick = arityKey.IndexOf('`');
                string shortName = tick > 0 ? arityKey.Substring(0, tick) : arityKey;
                if (!string.IsNullOrEmpty(shortName))
                {
                    affectedShortNames.Add(shortName);
                }
            }

            foreach (string confinedCsFile in sourceFiles)
            {
                string fileKey = GetCanonicalFileKey(confinedCsFile);

                string rawContent;
                if (fileSessions.TryGetValue(fileKey, out var existingSession))
                {
                    rawContent = existingSession.OriginalContentWithoutBom;
                }
                else
                {
                    try
                    {
                        (rawContent, _, _) = ReadFileWithEncoding(confinedCsFile);
                    }
                    catch
                    {
                        continue;
                    }
                }

                bool mentionsAnyAffected = false;
                foreach (string shortName in affectedShortNames)
                {
                    if (rawContent.Contains(shortName, StringComparison.Ordinal))
                    {
                        mentionsAnyAffected = true;
                        break;
                    }
                }

                if (!mentionsAnyAffected)
                {
                    continue;
                }

                var session = TryGetOrCreateFileSession(confinedCsFile, canonicalRoot, fileSessions);
                if (session == null)
                {
                    continue;
                }

                var matchingTypes = FindTypesImplementingAffectedInterfaces(
                    session.DiscoveredTypes,
                    expandedAffectedArityKeys);

                if (matchingTypes.Count == 0)
                {
                    continue;
                }

                var pendingDownstreamPlans = new List<(
                    DiscoveredTypeDeclaration Decl,
                    List<InterfaceMemberInfo> MissingMembers,
                    string InterfaceSummary)>();

                foreach (var (decl, matchedInterfaces) in matchingTypes)
                {
                    if (string.IsNullOrWhiteSpace(decl.EffectiveClassName) ||
                        !PathBoundary.IsValidTypeOrInterfaceName(decl.EffectiveClassName))
                    {
                        continue;
                    }

                    string canonicalClassKey = $"{confinedCsFile}|{decl.FullArityKey}";
                    if (!patchedClasses.Add(canonicalClassKey))
                    {
                        continue;
                    }

                    // Also record display/short forms to prevent duplicate re-patching across multiple scanRoots
                    patchedClasses.Add($"{confinedCsFile}|{decl.EffectiveClassName}");
                    patchedClasses.Add($"{confinedCsFile}|{NormalizeClassArityKey(decl.EffectiveClassName)}");

                    var (implementedMethods, implementedProperties) = ExtractImplementedTypeMembers(decl);

                    var missingMembers = new List<InterfaceMemberInfo>();
                    var seenMissing = new HashSet<string>(StringComparer.Ordinal);
                    var contributingInterfaces = new List<string>();

                    foreach (var ifaceRef in matchedInterfaces)
                    {
                        var requiredMembers = ResolveExpandedInterfaceMembers(
                            ifaceRef,
                            decl.Namespace,
                            interfaceIndex);

                        foreach (var req in requiredMembers)
                        {
                            if (IsMemberImplemented(req, implementedMethods, implementedProperties))
                            {
                                continue;
                            }

                            string key = CSharpSourceSanitizer.BuildMemberIdentityKey(req);
                            if (seenMissing.Add(key))
                            {
                                missingMembers.Add(req);
                                if (!contributingInterfaces.Contains(ifaceRef.DisplayName, StringComparer.Ordinal))
                                {
                                    contributingInterfaces.Add(ifaceRef.DisplayName);
                                }
                            }
                        }
                    }

                    if (missingMembers.Count == 0)
                    {
                        continue;
                    }

                    string interfaceSummary = contributingInterfaces.Count > 0
                        ? string.Join(", ", contributingInterfaces)
                        : matchedInterfaces[0].DisplayName;

                    pendingDownstreamPlans.Add((decl, missingMembers, interfaceSummary));
                }

                if (pendingDownstreamPlans.Count == 0)
                {
                    continue;
                }

                int totalPatchesForFile = session.EmittedCandidates.Count + pendingDownstreamPlans.Count;
                bool hasMultipleTypesInFile = totalPatchesForFile > 1;

                // If this file previously emitted a single upstream patch named '<File>.patch' and now has additional downstream patches,
                // upgrade that upstream patch's file name to include its target type segment for consistent multi-type naming.
                if (hasMultipleTypesInFile && session.EmittedCandidates.Count == 1)
                {
                    var singleUpstream = session.EmittedCandidates[0];
                    string defaultSingleName = $"{Path.GetFileNameWithoutExtension(confinedCsFile)}.patch";
                    if (singleUpstream.PatchFileName.Equals(defaultSingleName, StringComparison.OrdinalIgnoreCase))
                    {
                        usedPatchFileNames.Remove(singleUpstream.PatchFileName);
                        singleUpstream.PatchFileName = BuildUniquePatchFileName(
                            confinedCsFile,
                            singleUpstream.TargetTypeName,
                            hasMultipleTypesInFile: true,
                            usedPatchFileNames);
                    }
                }

                foreach (var (decl, missingMembers, interfaceSummary) in pendingDownstreamPlans)
                {
                    bool omitVirtual = decl.IsSealed || decl.IsStruct;
                    var memberEntries = BuildPatchMemberEntries(
                        missingMembers,
                        session,
                        decl,
                        decl.EffectiveClassName,
                        omitVirtual);

                    string stubsCode = string.Join(session.Newline + session.Newline, memberEntries.Select(m => m.GeneratedCode));
                    string patchFileName = BuildUniquePatchFileName(
                        confinedCsFile,
                        decl.EffectiveClassName,
                        hasMultipleTypesInFile,
                        usedPatchFileNames);

                    var patchCandidate = CreateAndAdvanceSessionPatch(
                        session,
                        decl,
                        decl.EffectiveClassName,
                        interfaceSummary,
                        stubsCode,
                        canonicalRoot,
                        memberEntries,
                        patchFileName);

                    if (patchCandidate != null)
                    {
                        patchCandidate.ResolvedErrorCount = 0;
                        candidates.Add(patchCandidate);
                    }
                }
            }
        }

        private List<PatchMemberEntry> BuildPatchMemberEntries(
            List<InterfaceMemberInfo> memberInfos,
            FilePatchSession session,
            DiscoveredTypeDeclaration? decl,
            string targetClassName,
            bool omitVirtual)
        {
            var overloadCache = new Dictionary<string, List<List<(string Type, string Name, bool HasDefault, string DefaultValue)>>>(StringComparer.Ordinal);
            var memberEntries = new List<PatchMemberEntry>(memberInfos.Count);
            foreach (var member in memberInfos)
            {
                string rawStub = decl != null
                    ? GenerateMemberStubForScope(member, session.CommentStrippedOriginal, decl, omitVirtual, overloadCache).Trim('\r', '\n')
                    : GenerateMemberStub(member, session.OriginalContentWithoutBom, targetClassName).Trim('\r', '\n');
                string normalizedStub = NormalizeNewlines(rawStub, session.Newline);
                string signature = BuildMemberSignature(member, omitVirtual);

                memberEntries.Add(new PatchMemberEntry
                {
                    MemberName = member.MemberName,
                    ReturnType = member.ReturnType,
                    ParameterList = member.ParameterList,
                    ParameterTypes = ExtractNormalizedParameterTypes(member.ParameterList),
                    IsProperty = member.IsProperty,
                    MemberSignature = signature,
                    GeneratedCode = normalizedStub
                });
            }

            return memberEntries;
        }

        private PatchCandidate? CreateAndAdvanceSessionPatch(
            FilePatchSession session,
            DiscoveredTypeDeclaration? decl,
            string targetTypeName,
            string interfaceSummary,
            string stubsCode,
            string canonicalRoot,
            List<PatchMemberEntry> memberEntries,
            string patchFileName)
        {
            if (string.IsNullOrWhiteSpace(targetTypeName) ||
                !PathBoundary.IsValidTypeOrInterfaceName(targetTypeName.Trim()))
            {
                return null;
            }

            if (!PathBoundary.HasExtension(session.FilePath, ".cs") ||
                !PathBoundary.TryResolveConfinedPath(session.FilePath, canonicalRoot, out string confinedTargetPath) ||
                !PathBoundary.HasExtension(confinedTargetPath, ".cs"))
            {
                return null;
            }

            string oldWorkingWithoutBom = session.WorkingContentWithoutBom;
            int insertPosWithoutBom;

            if (decl != null && decl.OpenBrace >= 0 && decl.CloseBrace > decl.OpenBrace)
            {
                var (shiftedOpen, shiftedClose) = session.GetShiftedBraces(decl.OpenBrace, decl.CloseBrace);
                if (shiftedClose >= oldWorkingWithoutBom.Length || oldWorkingWithoutBom[shiftedClose] != '}')
                {
                    insertPosWithoutBom = FindClassInsertionPoint(oldWorkingWithoutBom, targetTypeName);
                }
                else
                {
                    insertPosWithoutBom = ResolveClosingBraceInsertionIndex(oldWorkingWithoutBom, shiftedOpen, shiftedClose);
                }
            }
            else if (decl != null && decl.SemicolonTerminator >= 0)
            {
                int shiftedSemi = session.GetShiftedOffset(decl.SemicolonTerminator);
                if (shiftedSemi >= 0 && shiftedSemi < oldWorkingWithoutBom.Length && oldWorkingWithoutBom[shiftedSemi] == ';')
                {
                    insertPosWithoutBom = shiftedSemi;
                }
                else
                {
                    insertPosWithoutBom = FindClassInsertionPoint(oldWorkingWithoutBom, targetTypeName);
                }
            }
            else
            {
                insertPosWithoutBom = FindClassInsertionPoint(oldWorkingWithoutBom, targetTypeName);
            }

            if (insertPosWithoutBom < 0)
            {
                return null;
            }

            string newline = session.Newline;
            string normalizedStubs = NormalizeNewlines(stubsCode.Trim('\r', '\n'), newline);
            string newWorkingWithoutBom = SpliceCodeAtInsertionPoint(
                oldWorkingWithoutBom,
                insertPosWithoutBom,
                normalizedStubs,
                newline);

            int deltaLength = newWorkingWithoutBom.Length - oldWorkingWithoutBom.Length;

            string oldDiffText = session.HasUtf8Bom ? "\uFEFF" + oldWorkingWithoutBom : oldWorkingWithoutBom;
            string newDiffText = session.HasUtf8Bom ? "\uFEFF" + newWorkingWithoutBom : newWorkingWithoutBom;

            string baseDir = FindRepoRoot(confinedTargetPath, canonicalRoot) ?? canonicalRoot;
            string relPath = GetRelativePath(baseDir, confinedTargetPath).Replace('\\', '/');

            string unifiedDiff = GenerateUnifiedDiff(
                oldDiffText,
                newDiffText,
                $"a/{relPath}",
                $"b/{relPath}");

            List<PatchMemberEntry> resolvedMembers = memberEntries.Select(m => new PatchMemberEntry
            {
                MemberName = m.MemberName,
                ReturnType = m.ReturnType,
                ParameterList = m.ParameterList,
                ParameterTypes = new List<string>(m.ParameterTypes),
                IsProperty = m.IsProperty,
                MemberSignature = m.MemberSignature,
                GeneratedCode = NormalizeNewlines(m.GeneratedCode.Trim('\r', '\n'), newline)
            }).ToList();

            string combinedSignature = resolvedMembers.Count > 0
                ? string.Join("; ", resolvedMembers
                    .Select(m => m.MemberSignature)
                    .Where(s => !string.IsNullOrWhiteSpace(s)))
                : string.Empty;

            var candidate = new PatchCandidate
            {
                TargetFilePath = confinedTargetPath,
                DiagnosticCode = "CS0535",
                InterfaceName = interfaceSummary,
                TargetTypeName = targetTypeName,
                MemberSignature = combinedSignature,
                GeneratedCode = normalizedStubs,
                Members = resolvedMembers,
                UnifiedDiff = unifiedDiff,
                PatchFileName = patchFileName,
                Description = $"Implement missing interface members of '{interfaceSummary}' in '{targetTypeName}'"
            };

            session.WorkingContentWithoutBom = newWorkingWithoutBom;
            session.AppliedInsertions.Add((insertPosWithoutBom, deltaLength));
            session.EmittedCandidates.Add(candidate);

            return candidate;
        }

        private static string GetCanonicalFileKey(string fullFilePath)
        {
            return OperatingSystem.IsWindows() ? fullFilePath.ToUpperInvariant() : fullFilePath;
        }

        private static FilePatchSession? TryGetOrCreateFileSession(
            string filePath,
            string canonicalRoot,
            Dictionary<string, FilePatchSession> fileSessions)
        {
            if (string.IsNullOrWhiteSpace(filePath) ||
                !PathBoundary.HasExtension(filePath, ".cs") ||
                !PathBoundary.TryResolveConfinedPath(filePath, canonicalRoot, out string confinedPath) ||
                !PathBoundary.HasExtension(confinedPath, ".cs") ||
                !File.Exists(confinedPath))
            {
                return null;
            }

            string fileKey = GetCanonicalFileKey(confinedPath);

            if (fileSessions.TryGetValue(fileKey, out var cached))
            {
                return cached;
            }

            try
            {
                var (contentWithoutBom, _, hasUtf8Bom) = ReadFileWithEncoding(confinedPath);
                string sanitized = CSharpSourceSanitizer.SanitizePreserveLength(contentWithoutBom);
                var (types, interfaces) = WalkSourceDeclarations(contentWithoutBom, sanitized);
                var created = new FilePatchSession(confinedPath, contentWithoutBom, hasUtf8Bom, types, interfaces);
                fileSessions[fileKey] = created;
                return created;
            }
            catch
            {
                return null;
            }
        }

        private InterfaceGraphIndex BuildInterfaceGraphIndex(
            List<string> scanRootFiles,
            string canonicalRoot,
            Dictionary<string, (string SampleContextFile, string SearchRoot, List<InterfaceMemberInfo> DiagnosticMembers)> affectedInterfaces,
            Dictionary<string, FilePatchSession> fileSessions)
        {
            var index = new InterfaceGraphIndex();
            var candidateFiles = new List<string>(scanRootFiles);
            var seenFileKeys = new HashSet<string>(
                scanRootFiles.Select(GetCanonicalFileKey),
                StringComparer.Ordinal);

            foreach (var kvp in affectedInterfaces)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Value.SampleContextFile) &&
                    PathBoundary.HasExtension(kvp.Value.SampleContextFile, ".cs") &&
                    PathBoundary.TryResolveConfinedPath(kvp.Value.SampleContextFile, canonicalRoot, out string confinedSample) &&
                    PathBoundary.HasExtension(confinedSample, ".cs") &&
                    File.Exists(confinedSample))
                {
                    if (seenFileKeys.Add(GetCanonicalFileKey(confinedSample)))
                    {
                        candidateFiles.Add(confinedSample);
                    }
                }

                string? resolvedFile = _resolver.FindInterfaceFile(kvp.Key, kvp.Value.SampleContextFile, kvp.Value.SearchRoot);
                if (!string.IsNullOrWhiteSpace(resolvedFile) &&
                    PathBoundary.HasExtension(resolvedFile, ".cs") &&
                    PathBoundary.TryResolveConfinedPath(resolvedFile, canonicalRoot, out string confinedResolved) &&
                    PathBoundary.HasExtension(confinedResolved, ".cs") &&
                    File.Exists(confinedResolved))
                {
                    if (seenFileKeys.Add(GetCanonicalFileKey(confinedResolved)))
                    {
                        candidateFiles.Add(confinedResolved);
                    }
                }
            }

            var byFullArityKey = new Dictionary<string, IndexedInterfaceDeclaration>(StringComparer.Ordinal);

            foreach (string file in candidateFiles)
            {
                if (!PathBoundary.HasExtension(file, ".cs") ||
                    !PathBoundary.TryResolveConfinedPath(file, canonicalRoot, out string confinedPath) ||
                    !PathBoundary.HasExtension(confinedPath, ".cs"))
                {
                    continue;
                }

                string fileKey = GetCanonicalFileKey(confinedPath);

                if (!fileSessions.TryGetValue(fileKey, out var session))
                {
                    string content;
                    bool hasBom;
                    try
                    {
                        (content, _, hasBom) = ReadFileWithEncoding(confinedPath);
                    }
                    catch
                    {
                        continue;
                    }

                    if (!content.Contains("interface", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string sanitized = CSharpSourceSanitizer.SanitizePreserveLength(content);
                    var (types, interfaces) = WalkSourceDeclarations(content, sanitized);
                    session = new FilePatchSession(confinedPath, content, hasBom, types, interfaces);
                    fileSessions[fileKey] = session;
                }

                foreach (var ifaceDecl in session.IndexedInterfaces)
                {
                    if (!byFullArityKey.TryGetValue(ifaceDecl.FullArityKey, out var existing))
                    {
                        var cloned = new IndexedInterfaceDeclaration
                        {
                            ShortName = ifaceDecl.ShortName,
                            Namespace = ifaceDecl.Namespace,
                            ScopePrefix = ifaceDecl.ScopePrefix,
                            TypeParameters = new List<string>(ifaceDecl.TypeParameters),
                            FullArityKey = ifaceDecl.FullArityKey,
                            BaseInterfaces = new List<ParsedTypeReference>(ifaceDecl.BaseInterfaces),
                            DirectMembers = new List<InterfaceMemberInfo>(ifaceDecl.DirectMembers)
                        };
                        byFullArityKey[ifaceDecl.FullArityKey] = cloned;

                        if (!index.ByArityKey.TryGetValue(cloned.ArityKey, out var bucket))
                        {
                            bucket = new List<IndexedInterfaceDeclaration>();
                            index.ByArityKey[cloned.ArityKey] = bucket;
                        }
                        bucket.Add(cloned);
                    }
                    else
                    {
                        MergePartialInterfaceDeclaration(existing, ifaceDecl);
                    }
                }
            }

            // Populate normalized diagnostic member fallbacks when external interface files do not exist
            foreach (var kvp in affectedInterfaces)
            {
                var diagRef = ParseTypeReference(kvp.Key);
                if (string.IsNullOrEmpty(diagRef.ShortName))
                {
                    continue;
                }

                if (index.ByArityKey.ContainsKey(diagRef.ArityKey))
                {
                    continue;
                }

                if (!index.ExternalByArityKey.TryGetValue(diagRef.ArityKey, out var extFallback))
                {
                    var placeholders = new List<string>(diagRef.Arity);
                    for (int p = 0; p < diagRef.Arity; p++)
                    {
                        placeholders.Add($"__TDiag{p}");
                    }

                    extFallback = new ExternalInterfaceFallback
                    {
                        ShortName = diagRef.ShortName,
                        Arity = diagRef.Arity,
                        PlaceholderNames = placeholders
                    };
                    index.ExternalByArityKey[diagRef.ArityKey] = extFallback;
                }

                var existingKeys = new HashSet<string>(
                    extFallback.ParameterizedMembers.Select(CSharpSourceSanitizer.BuildMemberIdentityKey),
                    StringComparer.Ordinal);

                foreach (var rawMember in kvp.Value.DiagnosticMembers)
                {
                    var normalizedMember = NormalizeDiagnosticFallbackMember(
                        rawMember,
                        diagRef.TypeArguments,
                        extFallback.PlaceholderNames);

                    if (existingKeys.Add(CSharpSourceSanitizer.BuildMemberIdentityKey(normalizedMember)))
                    {
                        extFallback.ParameterizedMembers.Add(normalizedMember);
                    }
                }
            }

            return index;
        }

        private static void MergePartialInterfaceDeclaration(
            IndexedInterfaceDeclaration target,
            IndexedInterfaceDeclaration additional)
        {
            Dictionary<string, string>? renameMap = null;
            if (target.TypeParameters.Count == additional.TypeParameters.Count && target.TypeParameters.Count > 0)
            {
                for (int i = 0; i < target.TypeParameters.Count; i++)
                {
                    if (!target.TypeParameters[i].Equals(additional.TypeParameters[i], StringComparison.Ordinal))
                    {
                        renameMap ??= new Dictionary<string, string>(StringComparer.Ordinal);
                        renameMap[additional.TypeParameters[i]] = target.TypeParameters[i];
                    }
                }
            }

            foreach (var baseRef in additional.BaseInterfaces)
            {
                var adjusted = renameMap != null ? SubstituteTypeReference(baseRef, renameMap) : baseRef;
                if (!target.BaseInterfaces.Any(b => b.DisplayName.Equals(adjusted.DisplayName, StringComparison.Ordinal)))
                {
                    target.BaseInterfaces.Add(adjusted);
                }
            }

            var seenMembers = new HashSet<string>(
                target.DirectMembers.Select(CSharpSourceSanitizer.BuildMemberIdentityKey),
                StringComparer.Ordinal);

            foreach (var member in additional.DirectMembers)
            {
                var adjusted = renameMap != null ? SubstituteMemberTypeParameters(member, renameMap) : member;
                if (seenMembers.Add(CSharpSourceSanitizer.BuildMemberIdentityKey(adjusted)))
                {
                    target.DirectMembers.Add(adjusted);
                }
            }
        }

        private static HashSet<string> ExpandAffectedInterfaceArityKeys(
            InterfaceGraphIndex index,
            IEnumerable<string> rawAffectedInterfaceNames)
        {
            var expanded = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>();

            foreach (string rawName in rawAffectedInterfaceNames)
            {
                var parsed = ParseTypeReference(rawName);
                if (string.IsNullOrEmpty(parsed.ShortName))
                {
                    continue;
                }

                if (index.ByArityKey.ContainsKey(parsed.ArityKey) ||
                    index.ExternalByArityKey.ContainsKey(parsed.ArityKey))
                {
                    if (expanded.Add(parsed.ArityKey))
                    {
                        queue.Enqueue(parsed.ArityKey);
                    }
                }
            }

            while (queue.Count > 0)
            {
                string currentArityKey = queue.Dequeue();

                foreach (var kvp in index.ByArityKey)
                {
                    if (expanded.Contains(kvp.Key))
                    {
                        continue;
                    }

                    foreach (var decl in kvp.Value)
                    {
                        if (decl.BaseInterfaces.Any(b => b.ArityKey.Equals(currentArityKey, StringComparison.Ordinal)))
                        {
                            expanded.Add(kvp.Key);
                            queue.Enqueue(kvp.Key);
                            break;
                        }
                    }
                }
            }

            return expanded;
        }

        private static List<InterfaceMemberInfo> ResolveExpandedInterfaceMembers(
            ParsedTypeReference ifaceRef,
            string contextNamespace,
            InterfaceGraphIndex index)
        {
            var collected = new List<InterfaceMemberInfo>();
            var seenMemberKeys = new HashSet<string>(StringComparer.Ordinal);
            var visitedInstantiations = new HashSet<string>(StringComparer.Ordinal);

            ExpandInterfaceRecursive(
                ifaceRef,
                contextNamespace,
                index,
                visitedInstantiations,
                seenMemberKeys,
                collected);

            return collected;
        }

        private static void ExpandInterfaceRecursive(
            ParsedTypeReference ifaceRef,
            string contextNamespace,
            InterfaceGraphIndex index,
            HashSet<string> visitedInstantiations,
            HashSet<string> seenMemberKeys,
            List<InterfaceMemberInfo> collected)
        {
            string visitKey = $"{ifaceRef.QualifierPrefix}|{ifaceRef.ArityKey}<{string.Join(",", ifaceRef.TypeArguments)}>";
            if (!visitedInstantiations.Add(visitKey))
            {
                return;
            }

            if (index.ByArityKey.TryGetValue(ifaceRef.ArityKey, out var candidates) && candidates.Count > 0)
            {
                var chosen = SelectBestInterfaceDeclaration(candidates, ifaceRef.QualifierPrefix, contextNamespace);

                Dictionary<string, string>? substMap = null;
                if (chosen.Arity > 0 && ifaceRef.TypeArguments.Count == chosen.Arity)
                {
                    substMap = new Dictionary<string, string>(StringComparer.Ordinal);
                    for (int i = 0; i < chosen.Arity; i++)
                    {
                        if (!chosen.TypeParameters[i].Equals(ifaceRef.TypeArguments[i], StringComparison.Ordinal))
                        {
                            substMap[chosen.TypeParameters[i]] = ifaceRef.TypeArguments[i];
                        }
                    }
                    if (substMap.Count == 0)
                    {
                        substMap = null;
                    }
                }

                foreach (var direct in chosen.DirectMembers)
                {
                    var resolved = substMap != null
                        ? SubstituteMemberTypeParameters(direct, substMap)
                        : CloneInterfaceMember(direct);

                    if (seenMemberKeys.Add(CSharpSourceSanitizer.BuildMemberIdentityKey(resolved)))
                    {
                        collected.Add(resolved);
                    }
                }

                string nextNamespace = !string.IsNullOrEmpty(chosen.Namespace) ? chosen.Namespace : contextNamespace;
                foreach (var baseRef in chosen.BaseInterfaces)
                {
                    var substitutedBase = substMap != null
                        ? SubstituteTypeReference(baseRef, substMap)
                        : baseRef;

                    ExpandInterfaceRecursive(
                        substitutedBase,
                        nextNamespace,
                        index,
                        visitedInstantiations,
                        seenMemberKeys,
                        collected);
                }

                return;
            }

            if (index.ExternalByArityKey.TryGetValue(ifaceRef.ArityKey, out var extFallback))
            {
                Dictionary<string, string>? extSubst = null;
                if (extFallback.Arity > 0 &&
                    ifaceRef.TypeArguments.Count == extFallback.Arity &&
                    extFallback.PlaceholderNames.Count == extFallback.Arity)
                {
                    extSubst = new Dictionary<string, string>(StringComparer.Ordinal);
                    for (int i = 0; i < extFallback.Arity; i++)
                    {
                        extSubst[extFallback.PlaceholderNames[i]] = ifaceRef.TypeArguments[i];
                    }
                }

                foreach (var paramMember in extFallback.ParameterizedMembers)
                {
                    var resolved = extSubst != null
                        ? SubstituteMemberTypeParameters(paramMember, extSubst)
                        : CloneInterfaceMember(paramMember);

                    if (seenMemberKeys.Add(CSharpSourceSanitizer.BuildMemberIdentityKey(resolved)))
                    {
                        collected.Add(resolved);
                    }
                }
            }
        }

        private static IndexedInterfaceDeclaration SelectBestInterfaceDeclaration(
            List<IndexedInterfaceDeclaration> candidates,
            string qualifierPrefix,
            string contextNamespace)
        {
            if (candidates.Count == 1)
            {
                return candidates[0];
            }

            if (!string.IsNullOrWhiteSpace(qualifierPrefix))
            {
                string cleanQualifier = Regex.Replace(qualifierPrefix, @"<[^>]*>", "");
                foreach (var cand in candidates)
                {
                    if (cand.ScopePrefix.Equals(cleanQualifier, StringComparison.Ordinal) ||
                        cand.ScopePrefix.EndsWith("." + cleanQualifier, StringComparison.Ordinal))
                    {
                        return cand;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(contextNamespace))
            {
                foreach (var cand in candidates)
                {
                    if (cand.Namespace.Equals(contextNamespace, StringComparison.Ordinal))
                    {
                        return cand;
                    }
                }
            }

            return candidates[0];
        }

        private static InterfaceMemberInfo NormalizeDiagnosticFallbackMember(
            InterfaceMemberInfo rawMember,
            IReadOnlyList<string> diagnosticTypeArgs,
            IReadOnlyList<string> placeholderNames)
        {
            var argReplaceMap = new Dictionary<string, string>(StringComparer.Ordinal);
            int count = Math.Min(diagnosticTypeArgs.Count, placeholderNames.Count);
            for (int i = 0; i < count; i++)
            {
                string normArg = NormalizeDiagnosticEmittedType(diagnosticTypeArgs[i]);
                if (!string.IsNullOrEmpty(normArg) &&
                    Regex.IsMatch(normArg, @"^[A-Za-z_][A-Za-z0-9_]*$") &&
                    !NonSubstitutableBuiltInNames.Contains(normArg))
                {
                    argReplaceMap[normArg] = placeholderNames[i];
                }
            }

            string normalizedReturn = NormalizeDiagnosticEmittedType(rawMember.ReturnType);
            if (argReplaceMap.Count > 0)
            {
                normalizedReturn = ReplaceIdentifiersSimultaneous(normalizedReturn, argReplaceMap);
            }

            if (rawMember.IsProperty)
            {
                return new InterfaceMemberInfo
                {
                    MemberName = rawMember.MemberName.TrimStart('@'),
                    ReturnType = normalizedReturn,
                    IsProperty = true,
                    HasGetter = rawMember.HasGetter,
                    HasSetter = rawMember.HasSetter
                };
            }

            var formattedParams = new List<string>();
            if (!string.IsNullOrWhiteSpace(rawMember.ParameterList))
            {
                var parts = SplitTopLevelParameters(rawMember.ParameterList);
                int pIndex = 1;
                foreach (string part in parts)
                {
                    string clean = StripLeadingAttributes(part).Trim();
                    int eqIdx = FindTopLevelEquals(clean);
                    string defaultSuffix = string.Empty;
                    if (eqIdx >= 0)
                    {
                        defaultSuffix = " = " + clean.Substring(eqIdx + 1).Trim();
                        clean = clean.Substring(0, eqIdx).Trim();
                    }

                    var modMatch = Regex.Match(clean, @"^(?<mods>(?:(?:ref\s+readonly|ref|out|in|params|scoped|this)\s+)+)");
                    string mods = modMatch.Success ? CollapseWhitespace(modMatch.Groups["mods"].Value) + " " : string.Empty;
                    if (modMatch.Success)
                    {
                        clean = clean.Substring(modMatch.Length).Trim();
                    }

                    string rawType = ExtractTypeFromParameterDeclaration(clean);
                    string paramName = $"param{pIndex}";
                    if (rawType.Length < clean.Length)
                    {
                        string extractedName = clean.Substring(rawType.Length).Trim();
                        if (!string.IsNullOrEmpty(extractedName))
                        {
                            paramName = extractedName;
                        }
                    }

                    string normType = NormalizeDiagnosticEmittedType(rawType);
                    if (argReplaceMap.Count > 0)
                    {
                        normType = ReplaceIdentifiersSimultaneous(normType, argReplaceMap);
                    }

                    if (normType.Equals("CancellationToken", StringComparison.Ordinal) && string.IsNullOrEmpty(mods))
                    {
                        formattedParams.Add("CancellationToken cancellationToken = default");
                    }
                    else
                    {
                        formattedParams.Add($"{mods}{normType} {paramName}{defaultSuffix}");
                        pIndex++;
                    }
                }
            }

            return new InterfaceMemberInfo
            {
                MemberName = rawMember.MemberName,
                ReturnType = normalizedReturn,
                ParameterList = string.Join(", ", formattedParams),
                IsProperty = false
            };
        }

        private static string NormalizeDiagnosticEmittedType(string rawType)
        {
            if (string.IsNullOrWhiteSpace(rawType))
            {
                return string.Empty;
            }

            string t = CollapseWhitespace(rawType).Replace("global::", "");

            if (t.EndsWith("?", StringComparison.Ordinal))
            {
                return NormalizeDiagnosticEmittedType(t.Substring(0, t.Length - 1).TrimEnd()) + "?";
            }

            if (t.EndsWith("]", StringComparison.Ordinal))
            {
                int openBracket = t.LastIndexOf('[');
                if (openBracket > 0)
                {
                    string elem = t.Substring(0, openBracket).TrimEnd();
                    string rank = Regex.Replace(t.Substring(openBracket), @"\s+", "");
                    return NormalizeDiagnosticEmittedType(elem) + rank;
                }
            }

            if (t.StartsWith("(", StringComparison.Ordinal) && t.EndsWith(")", StringComparison.Ordinal) &&
                FindMatchingOpenParen(t, t.Length - 1) == 0)
            {
                string inner = t.Substring(1, t.Length - 2);
                var elems = SplitTopLevelParameters(inner)
                    .Select(e => NormalizeDiagnosticEmittedType(ExtractTypeFromParameterDeclaration(e)));
                return "(" + string.Join(", ", elems) + ")";
            }

            if (t.EndsWith(">", StringComparison.Ordinal))
            {
                int openAngle = FindMatchingOpenAngle(t, t.Length - 1);
                if (openAngle > 0)
                {
                    string outer = StripNamespaceAndMapBuiltin(t.Substring(0, openAngle).Trim());
                    string inner = t.Substring(openAngle + 1, t.Length - openAngle - 2);
                    var normArgs = SplitTopLevelParameters(inner).Select(NormalizeDiagnosticEmittedType).ToList();
                    if (outer == "Nullable" && normArgs.Count == 1)
                    {
                        return normArgs[0].EndsWith("?", StringComparison.Ordinal) ? normArgs[0] : normArgs[0] + "?";
                    }
                    return $"{outer}<{string.Join(", ", normArgs)}>";
                }
            }

            return StripNamespaceAndMapBuiltin(t);
        }

        private static ParsedTypeReference SubstituteTypeReference(
            ParsedTypeReference original,
            Dictionary<string, string> substMap)
        {
            if (original.TypeArguments.Count == 0 || substMap.Count == 0)
            {
                return original;
            }

            var newArgs = new List<string>(original.TypeArguments.Count);
            foreach (string arg in original.TypeArguments)
            {
                newArgs.Add(ReplaceIdentifiersSimultaneous(arg, substMap));
            }

            string newQualifier = string.IsNullOrEmpty(original.QualifierPrefix)
                ? string.Empty
                : ReplaceIdentifiersSimultaneous(original.QualifierPrefix, substMap);

            string display = $"{original.ShortName}<{string.Join(", ", newArgs)}>";
            return new ParsedTypeReference(display, newQualifier, original.ShortName, newArgs);
        }

        private static InterfaceMemberInfo SubstituteMemberTypeParameters(
            InterfaceMemberInfo member,
            Dictionary<string, string> substMap)
        {
            Dictionary<string, string> effectiveMap = substMap;

            // Do not substitute method-level generic type parameters that shadow interface type parameters
            int lt = member.MemberName.IndexOf('<');
            if (lt > 0 && member.MemberName.EndsWith(">", StringComparison.Ordinal))
            {
                string methodParamsRaw = member.MemberName.Substring(lt + 1, member.MemberName.Length - lt - 2);
                var methodTypeParams = SplitTopLevelParameters(methodParamsRaw);
                if (methodTypeParams.Any(mp => substMap.ContainsKey(mp)))
                {
                    effectiveMap = new Dictionary<string, string>(substMap, StringComparer.Ordinal);
                    foreach (string mp in methodTypeParams)
                    {
                        effectiveMap.Remove(mp);
                    }
                }
            }

            if (effectiveMap.Count == 0)
            {
                return CloneInterfaceMember(member);
            }

            string newReturnType = ReplaceIdentifiersSimultaneous(member.ReturnType, effectiveMap);
            string newParamList = member.IsProperty
                ? string.Empty
                : SubstituteParameterListTypeParameters(member.ParameterList, effectiveMap);

            return new InterfaceMemberInfo
            {
                MemberName = member.MemberName,
                ReturnType = newReturnType,
                ParameterList = newParamList,
                IsProperty = member.IsProperty,
                HasGetter = member.HasGetter,
                HasSetter = member.HasSetter
            };
        }

        private static string SubstituteParameterListTypeParameters(
            string parameterList,
            Dictionary<string, string> substMap)
        {
            if (string.IsNullOrWhiteSpace(parameterList) || substMap.Count == 0)
            {
                return parameterList;
            }

            string sanitized = CSharpSourceSanitizer.SanitizePreserveLength(parameterList);
            return Regex.Replace(parameterList, @"(?<!\.)\b[A-Za-z_][A-Za-z0-9_]*\b", match =>
            {
                if (match.Index < sanitized.Length && sanitized[match.Index] == ' ')
                {
                    // Inside a string or char literal (e.g. default parameter value): preserve literal verbatim
                    return match.Value;
                }
                return substMap.TryGetValue(match.Value, out string? replacement) ? replacement : match.Value;
            });
        }

        private static string ReplaceIdentifiersSimultaneous(
            string text,
            Dictionary<string, string> substMap)
        {
            if (string.IsNullOrWhiteSpace(text) || substMap.Count == 0)
            {
                return text;
            }

            return Regex.Replace(text, @"(?<!\.)\b[A-Za-z_][A-Za-z0-9_]*\b", match =>
                substMap.TryGetValue(match.Value, out string? replacement) ? replacement : match.Value);
        }

        private static InterfaceMemberInfo CloneInterfaceMember(InterfaceMemberInfo m)
        {
            return new InterfaceMemberInfo
            {
                MemberName = m.MemberName,
                ReturnType = m.ReturnType,
                ParameterList = m.ParameterList,
                IsProperty = m.IsProperty,
                HasGetter = m.HasGetter,
                HasSetter = m.HasSetter
            };
        }

        private static IEnumerable<string> EnumerateSourceFiles(string root, string canonicalRoot)
        {
            if (!PathBoundary.TryResolveConfinedPath(root, canonicalRoot, out string confinedRoot) ||
                !Directory.Exists(confinedRoot))
            {
                yield break;
            }

            var excludedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".git",
                "bin",
                "obj",
                ".vs",
                ".idea",
                "node_modules",
                "build-diagnostics"
            };

            var visitedDirs = new HashSet<string>(PathBoundary.PathComparer);
            var stack = new Stack<string>();
            visitedDirs.Add(confinedRoot);
            stack.Push(confinedRoot);

            while (stack.Count > 0)
            {
                string currentDir = stack.Pop();
                string[] files;
                try
                {
                    files = Directory.GetFiles(currentDir, "*.cs", SearchOption.TopDirectoryOnly);
                }
                catch
                {
                    continue;
                }

                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    if (PathBoundary.HasExtension(file, ".cs") &&
                        PathBoundary.TryResolveConfinedPath(file, canonicalRoot, out string confinedFile) &&
                        PathBoundary.HasExtension(confinedFile, ".cs"))
                    {
                        yield return confinedFile;
                    }
                }

                string[] subDirs;
                try
                {
                    subDirs = Directory.GetDirectories(currentDir, "*", SearchOption.TopDirectoryOnly);
                }
                catch
                {
                    continue;
                }

                Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
                for (int i = subDirs.Length - 1; i >= 0; i--)
                {
                    string dirName = Path.GetFileName(subDirs[i]);
                    if (!excludedDirs.Contains(dirName) &&
                        PathBoundary.TryResolveConfinedPath(subDirs[i], canonicalRoot, out string confinedSubDir) &&
                        visitedDirs.Add(confinedSubDir))
                    {
                        stack.Push(confinedSubDir);
                    }
                }
            }
        }

        internal static List<(DiscoveredTypeDeclaration Declaration, List<ParsedTypeReference> MatchedInterfaces)> FindTypesImplementingAffectedInterfaces(
            List<DiscoveredTypeDeclaration> discoveredTypes,
            HashSet<string> targetInterfaceArityKeys)
        {
            var results = new List<(DiscoveredTypeDeclaration, List<ParsedTypeReference>)>();

            foreach (var decl in discoveredTypes)
            {
                if (decl.BaseTypes.Count == 0)
                {
                    continue;
                }

                var matched = new List<ParsedTypeReference>();
                foreach (var baseRef in decl.BaseTypes)
                {
                    if (targetInterfaceArityKeys.Contains(baseRef.ArityKey) &&
                        !matched.Any(m => m.DisplayName.Equals(baseRef.DisplayName, StringComparison.Ordinal)))
                    {
                        matched.Add(baseRef);
                    }
                }

                if (matched.Count > 0)
                {
                    results.Add((decl, matched));
                }
            }

            return results;
        }

        internal static List<(
            string ClassName,
            string FullArityKey,
            bool IsSealed,
            bool IsStruct,
            int OpenBrace,
            int CloseBrace,
            List<string> ImplementedInterfaces,
            string OriginalBody,
            string SanitizedBody)> FindClassesImplementingInterfaces(
            string original,
            string sanitized,
            IEnumerable<string> targetInterfaces)
        {
            var targetArityKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (string rawTarget in targetInterfaces)
            {
                var parsed = ParseTypeReference(rawTarget);
                if (!string.IsNullOrEmpty(parsed.ShortName))
                {
                    targetArityKeys.Add(parsed.ArityKey);
                }
            }

            var (types, _) = WalkSourceDeclarations(original, sanitized);
            var matched = FindTypesImplementingAffectedInterfaces(types, targetArityKeys);

            var results = new List<(string, string, bool, bool, int, int, List<string>, string, string)>(matched.Count);
            foreach (var (decl, interfaces) in matched)
            {
                string origBody = decl.BodyParts.Count > 0 ? decl.BodyParts[0].OriginalBody : string.Empty;
                string sanBody = decl.BodyParts.Count > 0 ? decl.BodyParts[0].SanitizedBody : string.Empty;
                results.Add((
                    decl.EffectiveClassName,
                    decl.FullArityKey,
                    decl.IsSealed,
                    decl.IsStruct,
                    decl.OpenBrace,
                    decl.CloseBrace,
                    interfaces.Select(i => i.DisplayName).ToList(),
                    origBody,
                    sanBody));
            }

            return results;
        }

        internal static (List<DiscoveredTypeDeclaration> Types, List<IndexedInterfaceDeclaration> Interfaces) WalkSourceDeclarations(
            string original,
            string sanitized)
        {
            var rawTypes = new List<DiscoveredTypeDeclaration>();
            var interfaces = new List<IndexedInterfaceDeclaration>();

            WalkScopeRange(
                original,
                sanitized,
                0,
                sanitized.Length,
                currentNamespace: string.Empty,
                enclosingTypes: new List<(string ShortName, int Arity, string DisplaySegment)>(),
                rawTypes,
                interfaces);

            // Merge partial type declarations sharing the same canonical FullArityKey within the file
            var mergedTypes = new List<DiscoveredTypeDeclaration>();
            var byArityKey = new Dictionary<string, DiscoveredTypeDeclaration>(StringComparer.Ordinal);

            foreach (var t in rawTypes)
            {
                if (!byArityKey.TryGetValue(t.FullArityKey, out var existing))
                {
                    byArityKey[t.FullArityKey] = t;
                    mergedTypes.Add(t);
                }
                else
                {
                    existing.IsSealed |= t.IsSealed;
                    foreach (var prop in t.SynthesizedProperties)
                    {
                        existing.SynthesizedProperties.Add(prop);
                    }
                    bool hadBaseTypes = existing.BaseTypes.Count > 0;
                    foreach (var bt in t.BaseTypes)
                    {
                        if (!existing.BaseTypes.Any(b => b.DisplayName.Equals(bt.DisplayName, StringComparison.Ordinal)))
                        {
                            existing.BaseTypes.Add(bt);
                        }
                    }
                    if ((existing.OpenBrace < 0 && t.OpenBrace >= 0) ||
                        (!hadBaseTypes && t.BaseTypes.Count > 0 && t.OpenBrace >= 0))
                    {
                        existing.OpenBrace = t.OpenBrace;
                        existing.CloseBrace = t.CloseBrace;
                        existing.SemicolonTerminator = -1;
                    }
                    else if (existing.OpenBrace < 0 && existing.SemicolonTerminator < 0 && t.SemicolonTerminator >= 0)
                    {
                        existing.SemicolonTerminator = t.SemicolonTerminator;
                    }
                    existing.BodyParts.AddRange(t.BodyParts);
                }
            }

            // Disambiguate EffectiveClassName with namespace when two types in different namespaces in the same file share TypeQualifiedDisplay
            var displayCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var t in mergedTypes)
            {
                displayCounts.TryGetValue(t.TypeQualifiedDisplay, out int count);
                displayCounts[t.TypeQualifiedDisplay] = count + 1;
            }

            foreach (var t in mergedTypes)
            {
                t.EffectiveClassName = (displayCounts.TryGetValue(t.TypeQualifiedDisplay, out int count) && count > 1 && !string.IsNullOrEmpty(t.FullDisplayName))
                    ? t.FullDisplayName
                    : t.TypeQualifiedDisplay;
            }

            return (mergedTypes, interfaces);
        }

        private static void WalkScopeRange(
            string original,
            string sanitized,
            int rangeStart,
            int rangeEnd,
            string currentNamespace,
            List<(string ShortName, int Arity, string DisplaySegment)> enclosingTypes,
            List<DiscoveredTypeDeclaration> typesOut,
            List<IndexedInterfaceDeclaration> interfacesOut)
        {
            string activeNamespace = currentNamespace;
            int i = rangeStart;

            while (i < rangeEnd)
            {
                char c = sanitized[i];

                if (c == '[')
                {
                    i = CSharpLexer.SkipBalanced(sanitized, i, rangeEnd, '[', ']');
                    continue;
                }

                if (c == '{')
                {
                    int close = CSharpSourceSanitizer.FindMatchingBrace(sanitized, i);
                    i = (close > i && close < rangeEnd) ? close + 1 : rangeEnd;
                    continue;
                }

                if (CSharpLexer.IsIdentifierStart(c))
                {
                    int wordStart = i;
                    int wordEnd = CSharpLexer.ReadWord(sanitized, i, rangeEnd);
                    string word = sanitized.Substring(wordStart, wordEnd - wordStart);

                    if (enclosingTypes.Count == 0 && word == "namespace")
                    {
                        int delim = FindNamespaceDelimiter(sanitized, wordEnd, rangeEnd);
                        if (delim < 0)
                        {
                            i = wordEnd;
                            continue;
                        }

                        string rawNs = sanitized.Substring(wordEnd, delim - wordEnd);
                        string cleanNs = Regex.Replace(rawNs, @"\s+", "").Replace("global::", "").Trim('.');
                        string combinedNs = CombineDot(activeNamespace, cleanNs);

                        if (sanitized[delim] == ';')
                        {
                            activeNamespace = combinedNs;
                            i = delim + 1;
                            continue;
                        }

                        int nsClose = CSharpSourceSanitizer.FindMatchingBrace(sanitized, delim);
                        if (nsClose > delim && nsClose < rangeEnd)
                        {
                            WalkScopeRange(
                                original,
                                sanitized,
                                delim + 1,
                                nsClose,
                                combinedNs,
                                enclosingTypes,
                                typesOut,
                                interfacesOut);
                            i = nsClose + 1;
                            continue;
                        }

                        i = delim + 1;
                        continue;
                    }

                    if (word == "class" || word == "struct" || word == "record" || word == "interface")
                    {
                        if (IsDeclarationHeader(sanitized, rangeStart, wordStart, out bool isSealed))
                        {
                            int afterKind = wordEnd;
                            string kind = word;

                            if (word == "record")
                            {
                                int nextStart = CSharpLexer.SkipWhitespace(sanitized, afterKind, rangeEnd);
                                if (nextStart < rangeEnd && CSharpLexer.IsIdentifierStart(sanitized[nextStart]))
                                {
                                    int nextEnd = CSharpLexer.ReadWord(sanitized, nextStart, rangeEnd);
                                    string nextWord = sanitized.Substring(nextStart, nextEnd - nextStart);
                                    if (nextWord == "class" || nextWord == "struct")
                                    {
                                        kind = $"record {nextWord}";
                                        afterKind = nextEnd;
                                    }
                                }
                            }

                            int nameStart = CSharpLexer.SkipWhitespace(sanitized, afterKind, rangeEnd);
                            if (nameStart < rangeEnd && CSharpLexer.IsIdentifierStart(sanitized[nameStart]))
                            {
                                int nameEnd = CSharpLexer.ReadWord(sanitized, nameStart, rangeEnd);
                                string rawName = original.Substring(nameStart, nameEnd - nameStart);
                                string shortName = rawName.TrimStart('@');

                                if (rawName.StartsWith("@", StringComparison.Ordinal) ||
                                    !DisallowedDeclarationNames.Contains(shortName))
                                {
                                    bool isInterface = kind == "interface";
                                    bool isStruct = kind == "struct" || kind == "record struct";
                                    bool isRecord = kind == "record" || kind == "record class" || kind == "record struct";

                                    int cursor = CSharpLexer.SkipWhitespace(sanitized, nameEnd, rangeEnd);
                                    var typeParams = new List<string>();
                                    if (cursor < rangeEnd && sanitized[cursor] == '<')
                                    {
                                        int gtAfter = CSharpLexer.SkipBalanced(sanitized, cursor, rangeEnd, '<', '>');
                                        if (gtAfter > cursor + 1)
                                        {
                                            string origTpSlice = original.Substring(cursor + 1, gtAfter - cursor - 2);
                                            string sanTpSlice = sanitized.Substring(cursor + 1, gtAfter - cursor - 2);
                                            typeParams = ExtractDeclaredTypeParameterNames(origTpSlice, sanTpSlice);
                                            cursor = CSharpLexer.SkipWhitespace(sanitized, gtAfter, rangeEnd);
                                        }
                                    }

                                    var synthesizedProps = new HashSet<string>(StringComparer.Ordinal);
                                    if (!isInterface && cursor < rangeEnd && sanitized[cursor] == '(')
                                    {
                                        int closeParen = CSharpSourceSanitizer.FindMatchingParen(sanitized, cursor);
                                        if (closeParen < 0 || closeParen >= rangeEnd)
                                        {
                                            i = nameEnd;
                                            continue;
                                        }

                                        if (isRecord)
                                        {
                                            string origParams = original.Substring(cursor + 1, closeParen - cursor - 1);
                                            string sanParams = sanitized.Substring(cursor + 1, closeParen - cursor - 1);
                                            foreach (string pName in ExtractPositionalRecordPropertyNames(origParams, sanParams))
                                            {
                                                synthesizedProps.Add(pName);
                                            }
                                        }

                                        cursor = CSharpLexer.SkipWhitespace(sanitized, closeParen + 1, rangeEnd);
                                    }

                                    int bodyDelim = FindHeaderBodyDelimiter(sanitized, cursor, rangeEnd);
                                    if (bodyDelim < 0)
                                    {
                                        i = nameEnd;
                                        continue;
                                    }

                                    var baseTypes = new List<ParsedTypeReference>();
                                    if (cursor < bodyDelim && sanitized[cursor] == ':')
                                    {
                                        string origAfterColon = original.Substring(cursor + 1, bodyDelim - cursor - 1);
                                        string sanAfterColon = sanitized.Substring(cursor + 1, bodyDelim - cursor - 1);
                                        baseTypes = ParseHeaderBaseTypes(origAfterColon, sanAfterColon);
                                    }

                                    int arity = typeParams.Count;
                                    string displaySeg = arity > 0
                                        ? $"{shortName}<{string.Join(", ", typeParams)}>"
                                        : shortName;

                                    string enclosingArityPrefix = string.Join(".", enclosingTypes.Select(e => $"{e.ShortName}`{e.Arity}"));
                                    string enclosingShortPrefix = string.Join(".", enclosingTypes.Select(e => e.ShortName));
                                    string enclosingDisplayPrefix = string.Join(".", enclosingTypes.Select(e => e.DisplaySegment));

                                    string typeQualifiedDisplay = CombineDot(enclosingDisplayPrefix, displaySeg);
                                    string fullDisplayName = CombineDot(activeNamespace, typeQualifiedDisplay);
                                    string fullArityKey = CombineDot(activeNamespace, CombineDot(enclosingArityPrefix, $"{shortName}`{arity}"));
                                    string scopePrefix = CombineDot(activeNamespace, enclosingShortPrefix);

                                    if (sanitized[bodyDelim] == ';')
                                    {
                                        if (!isInterface)
                                        {
                                            typesOut.Add(new DiscoveredTypeDeclaration
                                            {
                                                ShortName = shortName,
                                                Kind = kind,
                                                Namespace = activeNamespace,
                                                EnclosingTypes = new List<(string ShortName, int Arity, string DisplaySegment)>(enclosingTypes),
                                                TypeParameters = typeParams,
                                                TypeQualifiedDisplay = typeQualifiedDisplay,
                                                FullDisplayName = fullDisplayName,
                                                EffectiveClassName = typeQualifiedDisplay,
                                                FullArityKey = fullArityKey,
                                                IsSealed = isSealed,
                                                IsStruct = isStruct,
                                                IsRecord = isRecord,
                                                OpenBrace = -1,
                                                CloseBrace = -1,
                                                SemicolonTerminator = bodyDelim,
                                                BaseTypes = baseTypes,
                                                SynthesizedProperties = synthesizedProps
                                            });
                                        }

                                        i = bodyDelim + 1;
                                        continue;
                                    }

                                    int openBrace = bodyDelim;
                                    int closeBrace = CSharpSourceSanitizer.FindMatchingBrace(sanitized, openBrace);
                                    if (closeBrace < 0 || closeBrace >= rangeEnd)
                                    {
                                        i = openBrace + 1;
                                        continue;
                                    }

                                    string origBody = original.Substring(openBrace + 1, closeBrace - openBrace - 1);
                                    string sanBody = sanitized.Substring(openBrace + 1, closeBrace - openBrace - 1);

                                    if (isInterface)
                                    {
                                        var directMembers = ExtractInterfaceDirectMembers(origBody, sanBody);
                                        interfacesOut.Add(new IndexedInterfaceDeclaration
                                        {
                                            ShortName = shortName,
                                            Namespace = activeNamespace,
                                            ScopePrefix = scopePrefix,
                                            TypeParameters = typeParams,
                                            FullArityKey = fullArityKey,
                                            BaseInterfaces = baseTypes,
                                            DirectMembers = directMembers
                                        });
                                    }
                                    else
                                    {
                                        var decl = new DiscoveredTypeDeclaration
                                        {
                                            ShortName = shortName,
                                            Kind = kind,
                                            Namespace = activeNamespace,
                                            EnclosingTypes = new List<(string ShortName, int Arity, string DisplaySegment)>(enclosingTypes),
                                            TypeParameters = typeParams,
                                            TypeQualifiedDisplay = typeQualifiedDisplay,
                                            FullDisplayName = fullDisplayName,
                                            EffectiveClassName = typeQualifiedDisplay,
                                            FullArityKey = fullArityKey,
                                            IsSealed = isSealed,
                                            IsStruct = isStruct,
                                            IsRecord = isRecord,
                                            OpenBrace = openBrace,
                                            CloseBrace = closeBrace,
                                            BaseTypes = baseTypes,
                                            SynthesizedProperties = synthesizedProps
                                        };
                                        decl.BodyParts.Add((origBody, sanBody, openBrace, closeBrace));
                                        typesOut.Add(decl);
                                    }

                                    var childEnclosing = new List<(string ShortName, int Arity, string DisplaySegment)>(enclosingTypes)
                                    {
                                        (shortName, arity, displaySeg)
                                    };

                                    WalkScopeRange(
                                        original,
                                        sanitized,
                                        openBrace + 1,
                                        closeBrace,
                                        activeNamespace,
                                        childEnclosing,
                                        typesOut,
                                        interfacesOut);

                                    i = closeBrace + 1;
                                    continue;
                                }
                            }
                        }
                    }

                    i = wordEnd;
                    continue;
                }

                i++;
            }
        }

        private static bool IsDeclarationHeader(
            string sanitized,
            int boundStart,
            int keywordIndex,
            out bool isSealed)
        {
            isSealed = false;
            int headerStart = boundStart;

            for (int k = keywordIndex - 1; k >= boundStart; k--)
            {
                char ch = sanitized[k];
                if (ch == '{' || ch == '}' || ch == ';' || ch == ']')
                {
                    headerStart = k + 1;
                    break;
                }
            }

            int pos = headerStart;
            while (pos < keywordIndex)
            {
                pos = CSharpLexer.SkipWhitespace(sanitized, pos, keywordIndex);
                if (pos >= keywordIndex)
                {
                    break;
                }

                if (!CSharpLexer.IsIdentifierStart(sanitized[pos]))
                {
                    return false;
                }

                int wordEnd = CSharpLexer.ReadWord(sanitized, pos, keywordIndex);
                string word = sanitized.Substring(pos, wordEnd - pos);
                if (!TypeDeclarationModifiers.Contains(word))
                {
                    return false;
                }

                if (word.Equals("sealed", StringComparison.Ordinal))
                {
                    isSealed = true;
                }

                pos = wordEnd;
            }

            return true;
        }

        private static int FindNamespaceDelimiter(string sanitized, int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                if (sanitized[i] == '{' || sanitized[i] == ';')
                {
                    return i;
                }
            }
            return -1;
        }

        private static int FindHeaderBodyDelimiter(string sanitized, int start, int end)
        {
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;

            for (int i = start; i < end; i++)
            {
                char c = sanitized[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if ((c == '{' || c == ';') && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    return i;
                }
            }

            return -1;
        }

        private static List<string> ExtractDeclaredTypeParameterNames(string origSlice, string sanSlice)
        {
            var names = new List<string>();
            var spans = SplitSpansAtTopLevelCommas(sanSlice);
            foreach (var (start, len) in spans)
            {
                string subOrig = origSlice.Substring(start, len);
                string subSan = sanSlice.Substring(start, len);
                int afterAttrs = CSharpSourceSanitizer.StripLeadingAttributes(subSan, 0, subSan.Length);
                string trimmed = subOrig.Substring(afterAttrs).Trim();
                trimmed = Regex.Replace(trimmed, @"^(?:(?:in|out)\s+)+", "").Trim().TrimStart('@');
                if (!string.IsNullOrEmpty(trimmed))
                {
                    names.Add(trimmed);
                }
            }
            return names;
        }

        private static List<string> ExtractPositionalRecordPropertyNames(string origParams, string sanParams)
        {
            var props = new List<string>();
            if (string.IsNullOrWhiteSpace(origParams))
            {
                return props;
            }

            var spans = SplitSpansAtTopLevelCommas(sanParams);
            foreach (var (start, len) in spans)
            {
                string subOrig = origParams.Substring(start, len);
                string subSan = sanParams.Substring(start, len);

                int eqIdx = FindTopLevelEqualsInSanitized(subSan);
                if (eqIdx >= 0)
                {
                    subOrig = subOrig.Substring(0, eqIdx);
                    subSan = subSan.Substring(0, eqIdx);
                }

                int afterAttrs = CSharpSourceSanitizer.StripLeadingAttributes(subSan, 0, subSan.Length);
                string clean = subOrig.Substring(afterAttrs).Trim();
                if (string.IsNullOrEmpty(clean))
                {
                    continue;
                }

                var trailingId = Regex.Match(clean, @"(?<=[\s>\?\)\]])(?<name>@?[A-Za-z_][A-Za-z0-9_]*)\s*$");
                if (trailingId.Success)
                {
                    string propName = trailingId.Groups["name"].Value.TrimStart('@');
                    if (!string.IsNullOrEmpty(propName))
                    {
                        props.Add(propName);
                    }
                }
            }

            return props;
        }

        private static List<ParsedTypeReference> ParseHeaderBaseTypes(string origAfterColon, string sanAfterColon)
        {
            int whereCut = FindTopLevelWhereIndex(sanAfterColon);
            if (whereCut >= 0)
            {
                origAfterColon = origAfterColon.Substring(0, whereCut);
                sanAfterColon = sanAfterColon.Substring(0, whereCut);
            }

            var result = new List<ParsedTypeReference>();
            foreach (var (start, len) in SplitSpansAtTopLevelCommas(sanAfterColon))
            {
                string rawBase = origAfterColon.Substring(start, len).Trim();
                if (string.IsNullOrWhiteSpace(rawBase))
                {
                    continue;
                }

                var parsed = ParseTypeReference(rawBase);
                if (!string.IsNullOrEmpty(parsed.ShortName))
                {
                    result.Add(parsed);
                }
            }

            return result;
        }

        private static int FindTopLevelWhereIndex(string sanitizedClause)
        {
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;

            for (int i = 0; i < sanitizedClause.Length; i++)
            {
                char c = sanitizedClause[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (angleDepth == 0 && parenDepth == 0 && bracketDepth == 0 && CSharpLexer.IsIdentifierStart(c))
                {
                    int wEnd = CSharpLexer.ReadWord(sanitizedClause, i, sanitizedClause.Length);
                    if (wEnd - i == 5 && string.CompareOrdinal(sanitizedClause, i, "where", 0, 5) == 0)
                    {
                        return i;
                    }
                    i = wEnd - 1;
                }
            }

            return -1;
        }

        internal static ParsedTypeReference ParseTypeReference(string rawType)
        {
            if (string.IsNullOrWhiteSpace(rawType))
            {
                return default;
            }

            string strippedComments = rawType.IndexOf('/') >= 0
                ? CSharpLexer.StripComments(rawType).Trim()
                : rawType.Trim();
            if (strippedComments.StartsWith("global::", StringComparison.Ordinal))
            {
                strippedComments = strippedComments.Substring(8).TrimStart();
            }

            var dotSegments = SplitAtTopLevelDots(strippedComments);
            if (dotSegments.Count == 0)
            {
                return default;
            }

            string leaf = dotSegments[dotSegments.Count - 1].Trim();
            string qualifier = dotSegments.Count > 1
                ? Regex.Replace(string.Join(".", dotSegments.Take(dotSegments.Count - 1)), @"\s+", "")
                : string.Empty;

            int openAngle = FindFirstTopLevelOpenAngle(leaf);
            if (openAngle > 0 && leaf.EndsWith(">", StringComparison.Ordinal))
            {
                string shortName = leaf.Substring(0, openAngle).Trim().TrimStart('@');
                string innerArgs = leaf.Substring(openAngle + 1, leaf.Length - openAngle - 2);
                var args = SplitTopLevelParameters(innerArgs)
                    .Select(CollapseTypeArgumentWhitespace)
                    .ToList();
                return new ParsedTypeReference(strippedComments, qualifier, shortName, args);
            }

            int tick = leaf.IndexOf('`');
            if (tick > 0 && int.TryParse(leaf.Substring(tick + 1).Trim(), out int tickArity))
            {
                string shortName = leaf.Substring(0, tick).Trim().TrimStart('@');
                return new ParsedTypeReference(strippedComments, qualifier, shortName, Array.Empty<string>(), tickArity);
            }

            return new ParsedTypeReference(strippedComments, qualifier, leaf.TrimStart('@'), Array.Empty<string>());
        }

        private static string CollapseTypeArgumentWhitespace(string rawArg)
        {
            return CollapseWhitespace(rawArg);
        }

        private static List<string> SplitAtTopLevelDots(string text)
        {
            var segments = new List<string>();
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            int start = 0;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == '.' && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    segments.Add(text.Substring(start, i - start));
                    start = i + 1;
                }
            }

            if (start <= text.Length)
            {
                segments.Add(text.Substring(start));
            }

            return segments;
        }

        private static int FindFirstTopLevelOpenAngle(string text)
        {
            int parenDepth = 0;
            int bracketDepth = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == '<' && parenDepth == 0 && bracketDepth == 0)
                {
                    return i;
                }
            }
            return -1;
        }

        private static List<(int Start, int Length)> SplitSpansAtTopLevelCommas(string sanitized)
        {
            var spans = new List<(int Start, int Length)>();
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            int braceDepth = 0;
            int start = 0;

            for (int i = 0; i < sanitized.Length; i++)
            {
                char c = sanitized[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == '{') braceDepth++;
                else if (c == '}' && braceDepth > 0) braceDepth--;
                else if (c == ',' && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
                {
                    spans.Add((start, i - start));
                    start = i + 1;
                }
            }

            if (start <= sanitized.Length)
            {
                spans.Add((start, sanitized.Length - start));
            }

            return spans;
        }

        private static int FindTopLevelEqualsInSanitized(string sanitized)
        {
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            int braceDepth = 0;

            for (int i = 0; i < sanitized.Length; i++)
            {
                char c = sanitized[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == '{') braceDepth++;
                else if (c == '}' && braceDepth > 0) braceDepth--;
                else if (c == '=' && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
                {
                    if (i + 1 < sanitized.Length && sanitized[i + 1] == '>')
                    {
                        i++;
                        continue;
                    }
                    return i;
                }
            }

            return -1;
        }

        private static string CombineDot(string prefix, string suffix)
        {
            if (string.IsNullOrEmpty(prefix)) return suffix;
            if (string.IsNullOrEmpty(suffix)) return prefix;
            return $"{prefix}.{suffix}";
        }

        private static string NormalizeClassArityKey(string rawClassName)
        {
            if (string.IsNullOrWhiteSpace(rawClassName))
            {
                return string.Empty;
            }

            string clean = rawClassName.Trim();
            if (clean.StartsWith("global::", StringComparison.Ordinal))
            {
                clean = clean.Substring(8).TrimStart();
            }

            var segments = SplitAtTopLevelDots(clean);
            var normalizedSegments = new List<string>(segments.Count);
            foreach (string seg in segments)
            {
                var parsedSeg = ParseTypeReference(seg);
                if (!string.IsNullOrEmpty(parsedSeg.ShortName))
                {
                    normalizedSegments.Add($"{parsedSeg.ShortName}`{parsedSeg.Arity}");
                }
            }

            return string.Join(".", normalizedSegments);
        }

        internal static DiscoveredTypeDeclaration? ResolveMatchingTypeDeclaration(
            List<DiscoveredTypeDeclaration> types,
            string? targetClassName)
        {
            if (types.Count == 0)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(targetClassName))
            {
                return types[0];
            }

            string clean = targetClassName!.Trim();
            if (clean.StartsWith("global::", StringComparison.Ordinal))
            {
                clean = clean.Substring(8).TrimStart();
            }

            var rawSegments = SplitAtTopLevelDots(clean);
            var querySegments = new List<(string ShortName, int Arity, bool HasExplicitArity)>();
            foreach (string seg in rawSegments)
            {
                string trimmed = seg.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;

                bool hasExplicit = trimmed.Contains('<') || trimmed.Contains('`');
                var parsed = ParseTypeReference(trimmed);
                if (!string.IsNullOrEmpty(parsed.ShortName))
                {
                    querySegments.Add((parsed.ShortName, parsed.Arity, hasExplicit));
                }
            }

            if (querySegments.Count == 0)
            {
                return null;
            }

            // Pass 1: Strict arity match
            var strictMatch = MatchTypeDeclarationBySegments(types, querySegments, enforceArity: true);
            if (strictMatch != null)
            {
                return strictMatch;
            }

            // Pass 2: Relaxed arity fallback only when caller passed bare type names without '<...>' or '`N'
            if (querySegments.All(q => !q.HasExplicitArity))
            {
                return MatchTypeDeclarationBySegments(types, querySegments, enforceArity: false);
            }

            return null;
        }

        private static DiscoveredTypeDeclaration? MatchTypeDeclarationBySegments(
            List<DiscoveredTypeDeclaration> types,
            List<(string ShortName, int Arity, bool HasExplicitArity)> querySegments,
            bool enforceArity)
        {
            // 1. Exact full chain match (Namespace + EnclosingTypes + Self)
            foreach (var decl in types)
            {
                var fullChain = BuildCandidateSegmentChain(decl, includeNamespace: true);
                if (SegmentsMatch(fullChain, querySegments, enforceArity))
                {
                    return decl;
                }
            }

            // 2. Exact type-only chain match (EnclosingTypes + Self, omitting namespace)
            foreach (var decl in types)
            {
                var typeChain = BuildCandidateSegmentChain(decl, includeNamespace: false);
                if (SegmentsMatch(typeChain, querySegments, enforceArity))
                {
                    return decl;
                }
            }

            // 3. Suffix match when partial outer/namespace prefix was supplied (e.g. SubNs.Outer.Inner or single leaf name)
            DiscoveredTypeDeclaration? fallbackNested = null;
            foreach (var decl in types)
            {
                var fullChain = BuildCandidateSegmentChain(decl, includeNamespace: true);
                if (querySegments.Count <= fullChain.Count)
                {
                    int offset = fullChain.Count - querySegments.Count;
                    var tail = fullChain.GetRange(offset, querySegments.Count);
                    if (SegmentsMatch(tail, querySegments, enforceArity))
                    {
                        if (decl.EnclosingTypes.Count == 0)
                        {
                            return decl;
                        }
                        fallbackNested ??= decl;
                    }
                }
            }

            return fallbackNested;
        }

        private static List<(string ShortName, int Arity, bool IsNamespace)> BuildCandidateSegmentChain(
            DiscoveredTypeDeclaration decl,
            bool includeNamespace)
        {
            var chain = new List<(string ShortName, int Arity, bool IsNamespace)>();
            if (includeNamespace && !string.IsNullOrEmpty(decl.Namespace))
            {
                foreach (string nsPart in decl.Namespace.Split('.', StringSplitOptions.RemoveEmptyEntries))
                {
                    chain.Add((nsPart, 0, true));
                }
            }

            foreach (var enc in decl.EnclosingTypes)
            {
                chain.Add((enc.ShortName, enc.Arity, false));
            }

            chain.Add((decl.ShortName, decl.Arity, false));
            return chain;
        }

        private static bool SegmentsMatch(
            List<(string ShortName, int Arity, bool IsNamespace)> candidate,
            List<(string ShortName, int Arity, bool HasExplicitArity)> query,
            bool enforceArity)
        {
            if (candidate.Count != query.Count)
            {
                return false;
            }

            for (int i = 0; i < candidate.Count; i++)
            {
                if (!candidate[i].ShortName.Equals(query[i].ShortName, StringComparison.Ordinal))
                {
                    return false;
                }

                if (enforceArity && !candidate[i].IsNamespace && candidate[i].Arity != query[i].Arity)
                {
                    return false;
                }
            }

            return true;
        }

        private static List<InterfaceMemberInfo> ExtractInterfaceDirectMembers(string origBody, string sanBody)
        {
            var members = new List<InterfaceMemberInfo>();
            if (string.IsNullOrWhiteSpace(origBody))
            {
                return members;
            }

            string strippedBody = CSharpLexer.StripComments(origBody);
            var spans = CSharpSourceSanitizer.SplitTopLevelMemberSpans(sanBody, 0, sanBody.Length);

            foreach (var (spanStart, spanEnd) in spans)
            {
                int declStart = CSharpSourceSanitizer.StripLeadingAttributes(sanBody, spanStart, spanEnd + 1);
                if (declStart > spanEnd)
                {
                    continue;
                }

                string sanDecl = sanBody.Substring(declStart, spanEnd - declStart + 1).Trim();
                string strippedDecl = strippedBody.Substring(declStart, spanEnd - declStart + 1).Trim();
                if (string.IsNullOrWhiteSpace(sanDecl))
                {
                    continue;
                }

                if (sanDecl.EndsWith(";", StringComparison.Ordinal))
                {
                    if (HasTopLevelArrowInSanitized(sanDecl))
                    {
                        continue;
                    }

                    if (TryParseInterfaceMethodSpan(strippedDecl, sanDecl, out var methodInfo))
                    {
                        members.Add(methodInfo);
                    }
                }
                else if (sanDecl.EndsWith("}", StringComparison.Ordinal))
                {
                    if (TryParseInterfacePropertySpan(strippedDecl, sanDecl, out var propInfo))
                    {
                        members.Add(propInfo);
                    }
                }
            }

            return members;
        }

        private static bool HasTopLevelArrowInSanitized(string sanDecl)
        {
            int paren = 0;
            int brace = 0;
            int bracket = 0;
            int angle = 0;

            for (int i = 0; i < sanDecl.Length - 1; i++)
            {
                char c = sanDecl[i];
                if (c == '(') paren++;
                else if (c == ')' && paren > 0) paren--;
                else if (c == '{') brace++;
                else if (c == '}' && brace > 0) brace--;
                else if (c == '[') bracket++;
                else if (c == ']' && bracket > 0) bracket--;
                else if (c == '<' && paren == 0 && bracket == 0) angle++;
                else if (c == '>' && paren == 0 && bracket == 0 && angle > 0) angle--;
                else if (c == '=' && sanDecl[i + 1] == '>' && paren == 0 && brace == 0 && bracket == 0 && angle == 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryParseInterfaceMethodSpan(
            string strippedDecl,
            string sanDecl,
            out InterfaceMemberInfo info)
        {
            info = null!;
            int sigEnd = sanDecl.Length - 1; // index of ';'

            var parenGroups = new List<(int Open, int Close)>();
            int angle = 0;
            int bracket = 0;
            int paren = 0;
            int openStart = -1;

            for (int i = 0; i < sigEnd; i++)
            {
                char c = sanDecl[i];
                if (c == '<' && paren == 0 && bracket == 0) angle++;
                else if (c == '>' && paren == 0 && bracket == 0 && angle > 0) angle--;
                else if (c == '[' && paren == 0) bracket++;
                else if (c == ']' && paren == 0 && bracket > 0) bracket--;
                else if (c == '(')
                {
                    if (paren == 0 && bracket == 0 && angle == 0)
                    {
                        openStart = i;
                    }
                    paren++;
                }
                else if (c == ')' && paren > 0)
                {
                    paren--;
                    if (paren == 0 && bracket == 0 && angle == 0 && openStart >= 0)
                    {
                        parenGroups.Add((openStart, i));
                        openStart = -1;
                    }
                }
                else if ((c == '{' || c == '}') && paren == 0 && bracket == 0 && angle == 0)
                {
                    return false;
                }
            }

            if (parenGroups.Count == 0)
            {
                return false;
            }

            int groupIdx = parenGroups.Count - 1;
            while (groupIdx > 0)
            {
                int prevClose = parenGroups[groupIdx - 1].Close;
                int thisOpen = parenGroups[groupIdx].Open;
                string between = sanDecl.Substring(prevClose + 1, thisOpen - prevClose - 1);
                if (Regex.IsMatch(between, @"\bwhere\b"))
                {
                    groupIdx--;
                }
                else
                {
                    break;
                }
            }

            var (openParen, closeParen) = parenGroups[groupIdx];
            string trailing = sanDecl.Substring(closeParen + 1, sigEnd - closeParen - 1).Trim();
            if (trailing.Length > 0 && !Regex.IsMatch(trailing, @"^where\b"))
            {
                return false;
            }

            string headerSan = sanDecl.Substring(0, openParen).Trim();
            if (Regex.IsMatch(headerSan, @"\b(?:static|event|const|delegate|operator)\b"))
            {
                return false;
            }

            string headerStripped = strippedDecl.Substring(0, openParen).Trim();
            if (!TryExtractInterfaceReturnAndName(headerStripped, allowGenericMethodSuffix: true, out string returnType, out string memberName))
            {
                return false;
            }

            string rawParams = strippedDecl.Substring(openParen + 1, closeParen - openParen - 1);
            string paramList = CSharpLexer.CollapseWhitespacePreservingLiterals(rawParams);

            info = new InterfaceMemberInfo
            {
                MemberName = memberName,
                ReturnType = returnType,
                ParameterList = paramList,
                IsProperty = false
            };
            return true;
        }

        private static bool TryParseInterfacePropertySpan(
            string strippedDecl,
            string sanDecl,
            out InterfaceMemberInfo info)
        {
            info = null!;

            int angle = 0;
            int bracket = 0;
            int paren = 0;
            int openBrace = -1;

            for (int i = 0; i < sanDecl.Length; i++)
            {
                char c = sanDecl[i];
                if (c == '<' && paren == 0 && bracket == 0) angle++;
                else if (c == '>' && paren == 0 && bracket == 0 && angle > 0) angle--;
                else if (c == '[' && paren == 0) bracket++;
                else if (c == ']' && paren == 0 && bracket > 0) bracket--;
                else if (c == '(') paren++;
                else if (c == ')' && paren > 0) paren--;
                else if (c == '{' && angle == 0 && bracket == 0 && paren == 0)
                {
                    openBrace = i;
                    break;
                }
            }

            if (openBrace <= 0)
            {
                return false;
            }

            int closeBrace = CSharpSourceSanitizer.FindMatchingBrace(sanDecl, openBrace);
            if (closeBrace != sanDecl.Length - 1)
            {
                return false;
            }

            string headerSan = StripTrailingGenericConstraints(sanDecl.Substring(0, openBrace).Trim()).Trim();
            if (headerSan.EndsWith(")", StringComparison.Ordinal))
            {
                // Block-bodied default interface method
                return false;
            }

            if (Regex.IsMatch(headerSan, @"\b(?:static|event|class|struct|interface|enum|record|delegate|operator)\b") ||
                Regex.IsMatch(headerSan, @"\bthis\s*\["))
            {
                return false;
            }

            string sanAccessors = sanDecl.Substring(openBrace + 1, closeBrace - openBrace - 1);
            if (sanAccessors.Contains('{') || sanAccessors.Contains("=>", StringComparison.Ordinal))
            {
                return false;
            }

            bool hasGetter = Regex.IsMatch(sanAccessors, @"\bget\s*;");
            bool hasSetter = Regex.IsMatch(sanAccessors, @"\b(?:set|init)\s*;");
            if (!hasGetter && !hasSetter)
            {
                return false;
            }

            string headerStripped = strippedDecl.Substring(0, openBrace).Trim();
            if (!TryExtractInterfaceReturnAndName(headerStripped, allowGenericMethodSuffix: false, out string returnType, out string propName))
            {
                return false;
            }

            info = new InterfaceMemberInfo
            {
                MemberName = propName,
                ReturnType = returnType,
                IsProperty = true,
                HasGetter = hasGetter,
                HasSetter = hasSetter
            };
            return true;
        }

        private static bool TryExtractInterfaceReturnAndName(
            string headerStripped,
            bool allowGenericMethodSuffix,
            out string returnType,
            out string memberName)
        {
            returnType = string.Empty;
            memberName = string.Empty;

            string cleaned = Regex.Replace(
                headerStripped.Trim(),
                @"^(?:(?:public|internal|protected|private|new|abstract|virtual|unsafe|partial|required)\s+)+",
                "").Trim();

            string genericSuffix = string.Empty;
            if (allowGenericMethodSuffix && cleaned.EndsWith(">", StringComparison.Ordinal))
            {
                int openAngle = FindMatchingOpenAngle(cleaned, cleaned.Length - 1);
                if (openAngle > 0)
                {
                    genericSuffix = CollapseWhitespace(cleaned.Substring(openAngle));
                    cleaned = cleaned.Substring(0, openAngle).TrimEnd();
                }
            }

            var nameMatch = Regex.Match(cleaned, @"(?<=[\s>\?\)\]])(?<name>@?[A-Za-z_][A-Za-z0-9_]*)\s*$");
            if (!nameMatch.Success)
            {
                return false;
            }

            string rawReturn = cleaned.Substring(0, nameMatch.Index).Trim();
            if (string.IsNullOrWhiteSpace(rawReturn))
            {
                return false;
            }

            returnType = NormalizeCompactMultiLineType(rawReturn);
            memberName = nameMatch.Groups["name"].Value.Trim() + genericSuffix;
            return !string.IsNullOrWhiteSpace(returnType) && !string.IsNullOrWhiteSpace(memberName);
        }

        private static string NormalizeCompactMultiLineType(string rawReturnType)
        {
            var sb = new StringBuilder(rawReturnType.Length);
            bool inWhitespace = false;
            foreach (char c in rawReturnType)
            {
                if (char.IsWhiteSpace(c))
                {
                    inWhitespace = true;
                }
                else
                {
                    if (inWhitespace && sb.Length > 0)
                    {
                        char prev = sb[sb.Length - 1];
                        if (prev != '<' && prev != '(' && prev != '.' &&
                            c != '>' && c != ')' && c != ',' && c != '?' && c != '[')
                        {
                            sb.Append(' ');
                        }
                    }
                    sb.Append(c);
                    inWhitespace = false;
                }
            }
            return sb.ToString();
        }

        private static (List<(string NameWithArity, List<string> ParamTypes)> Methods, HashSet<string> Properties) ExtractImplementedTypeMembers(
            DiscoveredTypeDeclaration decl)
        {
            var allMethods = new List<(string NameWithArity, List<string> ParamTypes)>();
            var allProps = new HashSet<string>(decl.SynthesizedProperties, StringComparer.Ordinal);

            foreach (var (origBody, sanBody, _, _) in decl.BodyParts)
            {
                var (partMethods, partProps) = ExtractImplementedClassMembers(origBody, sanBody);
                allMethods.AddRange(partMethods);
                foreach (string p in partProps)
                {
                    allProps.Add(p);
                }
            }

            return (allMethods, allProps);
        }

        private static (List<(string Name, List<string> ParamTypes)> Methods, HashSet<string> Properties) ExtractImplementedClassMembers(
            string origBody,
            string sanBody)
        {
            var methods = new List<(string Name, List<string> ParamTypes)>();
            var properties = new HashSet<string>(StringComparer.Ordinal);

            var spans = CSharpSourceSanitizer.SplitTopLevelMemberSpans(sanBody, 0, sanBody.Length);
            foreach (var (spanStart, spanEnd) in spans)
            {
                int declStart = CSharpSourceSanitizer.StripLeadingAttributes(sanBody, spanStart, spanEnd + 1);
                if (declStart > spanEnd) continue;

                string sanDecl = sanBody.Substring(declStart, spanEnd - declStart + 1);
                string origDecl = origBody.Substring(declStart, spanEnd - declStart + 1);

                // Locate end of member header at parenDepth == 0, bracketDepth == 0, angleDepth == 0
                int headerEnd = -1;
                string delimiterKind = string.Empty;
                int parenDepth = 0;
                int bracketDepth = 0;
                int angleDepth = 0;

                for (int i = 0; i < sanDecl.Length; i++)
                {
                    char c = sanDecl[i];
                    if (c == '(') parenDepth++;
                    else if (c == ')' && parenDepth > 0) parenDepth--;
                    else if (c == '[') bracketDepth++;
                    else if (c == ']' && bracketDepth > 0) bracketDepth--;
                    else if (c == '<' && parenDepth == 0 && bracketDepth == 0) angleDepth++;
                    else if (c == '>' && parenDepth == 0 && bracketDepth == 0 && angleDepth > 0) angleDepth--;
                    else if (parenDepth == 0 && bracketDepth == 0 && angleDepth == 0)
                    {
                        if (c == '{')
                        {
                            headerEnd = i;
                            delimiterKind = "{";
                            break;
                        }
                        if (c == '=' && i + 1 < sanDecl.Length && sanDecl[i + 1] == '>')
                        {
                            headerEnd = i;
                            delimiterKind = "=>";
                            break;
                        }
                        if (c == '=')
                        {
                            headerEnd = i;
                            delimiterKind = "=";
                            break;
                        }
                        if (c == ';')
                        {
                            headerEnd = i;
                            delimiterKind = ";";
                            break;
                        }
                    }
                }

                if (headerEnd <= 0 || delimiterKind == "=")
                {
                    continue;
                }

                string headerSan = StripTrailingGenericConstraints(sanDecl.Substring(0, headerEnd).Trim()).Trim();
                string headerOrig = StripTrailingGenericConstraints(origDecl.Substring(0, headerEnd).Trim()).Trim();

                if (string.IsNullOrWhiteSpace(headerSan) ||
                    Regex.IsMatch(headerSan, @"\b(?:class|struct|interface|enum|record|event|delegate|operator)\b"))
                {
                    continue;
                }

                if (headerSan.EndsWith(")", StringComparison.Ordinal))
                {
                    // For ';'-terminated declarations, only abstract/extern/partial methods implement interface members (not fields)
                    if (delimiterKind == ";" && !Regex.IsMatch(headerSan, @"\b(?:abstract|extern|partial)\b"))
                    {
                        continue;
                    }

                    int openParen = FindMatchingOpenParen(headerSan, headerSan.Length - 1);
                    int origOpenParen = FindMatchingOpenParen(headerOrig, headerOrig.Length - 1);
                    if (openParen <= 0 || origOpenParen <= 0)
                    {
                        continue;
                    }

                    string beforeParenOrig = headerOrig.Substring(0, origOpenParen).Trim();
                    string? mNameWithArity = ExtractDeclarationMethodNameWithArity(beforeParenOrig);
                    if (string.IsNullOrWhiteSpace(mNameWithArity))
                    {
                        continue;
                    }

                    string paramList = headerOrig.Substring(origOpenParen + 1, headerOrig.Length - origOpenParen - 2);
                    var paramTypes = CSharpSourceSanitizer.ExtractNormalizedParameterTypes(paramList, hasParameterNames: true);
                    methods.Add((mNameWithArity!, paramTypes));
                }
                else if (delimiterKind == "{" || delimiterKind == "=>")
                {
                    if (Regex.IsMatch(headerSan, @"\bthis\s*\["))
                    {
                        continue;
                    }

                    string? pName = ExtractDeclarationMemberName(headerOrig);
                    if (!string.IsNullOrWhiteSpace(pName))
                    {
                        properties.Add(pName!);
                    }
                }
            }

            return (methods, properties);
        }

        private static string? ExtractDeclarationMethodNameWithArity(string beforeParenOrig)
        {
            string cleaned = CSharpLexer.StripComments(beforeParenOrig).Trim();
            int methodArity = 0;

            if (cleaned.EndsWith(">", StringComparison.Ordinal))
            {
                int openAngle = FindMatchingOpenAngle(cleaned, cleaned.Length - 1);
                if (openAngle > 0)
                {
                    string tpInner = cleaned.Substring(openAngle + 1, cleaned.Length - openAngle - 2);
                    methodArity = string.IsNullOrWhiteSpace(tpInner) ? 0 : SplitTopLevelParameters(tpInner).Count;
                    cleaned = cleaned.Substring(0, openAngle).TrimEnd();
                }
            }

            var match = Regex.Match(cleaned, @"(?<name>@?[A-Za-z_][A-Za-z0-9_]*)\s*$");
            if (!match.Success)
            {
                return null;
            }

            // Ensure a return type precedes the method name (skips constructors)
            string beforeName = cleaned.Substring(0, match.Index).TrimEnd();
            if (beforeName.EndsWith(".", StringComparison.Ordinal))
            {
                // Explicit interface implementation: ReturnType IInterface<...>.Method
                string withoutExplicitIface = StripTrailingExplicitInterfacePrefix(beforeName);
                if (string.IsNullOrWhiteSpace(StripLeadingModifiers(withoutExplicitIface)))
                {
                    return null;
                }
            }
            else if (string.IsNullOrWhiteSpace(StripLeadingModifiers(beforeName)))
            {
                return null;
            }

            string baseName = match.Groups["name"].Value.TrimStart('@');
            return methodArity > 0 ? $"{baseName}`{methodArity}" : baseName;
        }

        private static string StripTrailingExplicitInterfacePrefix(string beforeDotAndMethod)
        {
            string s = beforeDotAndMethod.TrimEnd();
            while (s.EndsWith(".", StringComparison.Ordinal))
            {
                s = s.Substring(0, s.Length - 1).TrimEnd();
                if (s.EndsWith(">", StringComparison.Ordinal))
                {
                    int openAngle = FindMatchingOpenAngle(s, s.Length - 1);
                    if (openAngle <= 0) break;
                    s = s.Substring(0, openAngle).TrimEnd();
                }
                int idPos = s.Length - 1;
                while (idPos >= 0 && (char.IsLetterOrDigit(s[idPos]) || s[idPos] == '_' || s[idPos] == '@' || s[idPos] == ':'))
                {
                    idPos--;
                }
                s = s.Substring(0, idPos + 1).TrimEnd();
            }
            return s;
        }

        private static string? ExtractDeclarationMemberName(string headerOrig)
        {
            string cleaned = CSharpLexer.StripComments(headerOrig).Trim();

            if (cleaned.EndsWith(">", StringComparison.Ordinal))
            {
                int openAngle = FindMatchingOpenAngle(cleaned, cleaned.Length - 1);
                if (openAngle > 0)
                {
                    cleaned = cleaned.Substring(0, openAngle).TrimEnd();
                }
            }

            var match = Regex.Match(cleaned, @"(?<name>@?[A-Za-z_][A-Za-z0-9_]*)\s*$");
            if (!match.Success)
            {
                return null;
            }

            return match.Groups["name"].Value.TrimStart('@');
        }

        private static bool IsMemberImplemented(
            InterfaceMemberInfo required,
            List<(string Name, List<string> ParamTypes)> implementedMethods,
            HashSet<string> implementedProperties)
        {
            if (required.IsProperty)
            {
                return implementedProperties.Contains(required.MemberName.TrimStart('@'));
            }

            string requiredNameWithArity = CSharpSourceSanitizer.NormalizeMethodNameWithArity(required.MemberName);
            var reqTypes = CSharpSourceSanitizer.ExtractNormalizedParameterTypes(required.ParameterList, hasParameterNames: true);
            foreach (var (name, implTypes) in implementedMethods)
            {
                if (!name.Equals(requiredNameWithArity, StringComparison.Ordinal))
                {
                    continue;
                }

                if (reqTypes.Count != implTypes.Count)
                {
                    continue;
                }

                bool allMatch = true;
                for (int i = 0; i < reqTypes.Count; i++)
                {
                    if (!reqTypes[i].Equals(implTypes[i], StringComparison.Ordinal))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    return true;
                }
            }

            return false;
        }

        private static string BuildUniquePatchFileName(
            string targetFilePath,
            string targetClassName,
            bool hasMultipleTypesInFile,
            HashSet<string> usedPatchFileNames)
        {
            string safeFileName = Path.GetFileNameWithoutExtension(targetFilePath);
            string sanitizedType = SanitizeFileNameSegment(targetClassName);

            string baseCandidate = (!hasMultipleTypesInFile || string.IsNullOrEmpty(sanitizedType))
                ? $"{safeFileName}.patch"
                : $"{safeFileName}.{sanitizedType}.patch";

            if (usedPatchFileNames.Add(baseCandidate))
            {
                return baseCandidate;
            }

            if (!string.IsNullOrEmpty(sanitizedType))
            {
                string typedCandidate = $"{safeFileName}.{sanitizedType}.patch";
                if (usedPatchFileNames.Add(typedCandidate))
                {
                    return typedCandidate;
                }
            }

            int suffix = 2;
            string stem = Path.GetFileNameWithoutExtension(baseCandidate);
            while (true)
            {
                string numbered = $"{stem}.{suffix}.patch";
                if (usedPatchFileNames.Add(numbered))
                {
                    return numbered;
                }
                suffix++;
            }
        }

        private static string SanitizeFileNameSegment(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(raw.Length);
            foreach (char c in raw)
            {
                if (char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '-')
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append('_');
                }
            }

            return sb.ToString().Trim('.', '_');
        }

        private static bool ShouldOmitVirtual(string classSource, string? targetClassName)
        {
            if (string.IsNullOrEmpty(classSource))
            {
                return false;
            }

            string scanInput = classSource[0] == '\uFEFF' ? " " + classSource.Substring(1) : classSource;
            string sanitized = CSharpSourceSanitizer.SanitizePreserveLength(scanInput);
            var (types, _) = WalkSourceDeclarations(scanInput, sanitized);
            var matchedDecl = ResolveMatchingTypeDeclaration(types, targetClassName);
            if (matchedDecl != null)
            {
                return matchedDecl.IsSealed || matchedDecl.IsStruct;
            }

            if (CSharpLexer.TryFindTypeScope(classSource, targetClassName, out var scope))
            {
                return scope.IsSealed || scope.IsStruct;
            }

            return false;
        }

        public string GenerateMemberStub(InterfaceMemberInfo member, string classSource, string? targetClassName = null)
        {
            if (!string.IsNullOrEmpty(classSource))
            {
                string scanInput = classSource[0] == '\uFEFF' ? " " + classSource.Substring(1) : classSource;
                string commentStripped = CSharpLexer.StripComments(scanInput);
                string sanitized = CSharpSourceSanitizer.SanitizePreserveLength(scanInput);
                var (types, _) = WalkSourceDeclarations(scanInput, sanitized);
                var matchedDecl = ResolveMatchingTypeDeclaration(types, targetClassName);
                if (matchedDecl != null)
                {
                    bool omit = matchedDecl.IsSealed || matchedDecl.IsStruct;
                    if (!string.IsNullOrWhiteSpace(targetClassName))
                    {
                        return GenerateMemberStubForScope(member, commentStripped, matchedDecl, omit, overloadCache: null);
                    }
                    return GenerateMemberStubCore(member, omit, commentStripped, overloadCache: null);
                }
            }

            var scanned = CSharpLexer.Scan(classSource);
            bool omitVirtual = false;
            string searchScopeSource = scanned.CommentStripped;

            if (CSharpLexer.TryFindTypeScopeFromMasked(scanned.CommentsAndLiteralsMasked, targetClassName ?? string.Empty, out var scope))
            {
                omitVirtual = scope.IsSealed || scope.IsStruct;
                if (!string.IsNullOrWhiteSpace(targetClassName) && scope.CloseBraceIndex > scope.OpenBraceIndex)
                {
                    searchScopeSource = searchScopeSource.Substring(
                        scope.OpenBraceIndex + 1,
                        scope.CloseBraceIndex - scope.OpenBraceIndex - 1);
                }
            }

            return GenerateMemberStubCore(member, omitVirtual, searchScopeSource, overloadCache: null);
        }

        private string GenerateMemberStubForScope(
            InterfaceMemberInfo member,
            string commentStrippedSource,
            DiscoveredTypeDeclaration decl,
            bool omitVirtual,
            Dictionary<string, List<List<(string Type, string Name, bool HasDefault, string DefaultValue)>>>? overloadCache = null)
        {
            var scopeBuilder = new StringBuilder();
            foreach (var (_, _, openBrace, closeBrace) in decl.BodyParts)
            {
                if (openBrace >= 0 && closeBrace > openBrace && closeBrace <= commentStrippedSource.Length)
                {
                    if (scopeBuilder.Length > 0)
                    {
                        scopeBuilder.Append('\n');
                    }
                    scopeBuilder.Append(commentStrippedSource, openBrace + 1, closeBrace - openBrace - 1);
                }
            }

            return GenerateMemberStubCore(member, omitVirtual, scopeBuilder.ToString(), overloadCache);
        }

        private static string BuildMemberSignature(InterfaceMemberInfo member, bool omitVirtual = false)
        {
            string modifierPrefix = omitVirtual ? "public" : "public virtual";
            if (member.IsProperty)
            {
                return $"{modifierPrefix} {member.ReturnType} {member.MemberName}";
            }
            return $"{modifierPrefix} {member.ReturnType} {member.MemberName}({member.ParameterList})";
        }

        private static string GenerateMemberStubCore(
            InterfaceMemberInfo member,
            bool omitVirtual,
            string searchScopeSource,
            Dictionary<string, List<List<(string Type, string Name, bool HasDefault, string DefaultValue)>>>? overloadCache)
        {
            var sb = new StringBuilder();
            string modifierPrefix = omitVirtual ? "public" : "public virtual";

            if (member.IsProperty)
            {
                sb.AppendLine($"        {modifierPrefix} {member.ReturnType} {member.MemberName}");
                sb.AppendLine("        {");
                if (member.HasGetter)
                {
                    sb.AppendLine("            get => throw new NotImplementedException();");
                }
                if (member.HasSetter)
                {
                    sb.AppendLine("            set => throw new NotImplementedException();");
                }
                sb.AppendLine("        }");
                return sb.ToString();
            }

            // Check if target class has an existing overload of the same method
            string? delegationCall = FindDelegationCall(member, searchScopeSource, overloadCache);

            sb.AppendLine($"        {modifierPrefix} {member.ReturnType} {member.MemberName}({member.ParameterList})");
            sb.AppendLine("        {");

            if (delegationCall != null)
            {
                if (member.ReturnType.Equals("void", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"            {delegationCall};");
                }
                else
                {
                    sb.AppendLine($"            return {delegationCall};");
                }
            }
            else
            {
                sb.AppendLine("            throw new NotImplementedException();");
            }

            sb.AppendLine("        }");
            return sb.ToString();
        }

        private static string? FindDelegationCall(
            InterfaceMemberInfo member,
            string strippedClassSource,
            Dictionary<string, List<List<(string Type, string Name, bool HasDefault, string DefaultValue)>>>? overloadCache = null)
        {
            List<List<(string Type, string Name, bool HasDefault, string DefaultValue)>>? overloads = null;
            if (overloadCache == null || !overloadCache.TryGetValue(member.MemberName, out overloads))
            {
                overloads = new List<List<(string Type, string Name, bool HasDefault, string DefaultValue)>>();
                var pattern = new Regex(
                    $@"\b(?:public|protected|internal|private)?\s*(?:async\s+)?(?:virtual\s+)?[\w\<\>\?,\.\s\[\]\(\)]+\s+{Regex.Escape(member.MemberName)}\s*\((?<params>[^;{{}}]*?)\)\s*(?:\{{|=>)");

                var matches = pattern.Matches(strippedClassSource);
                foreach (Match match in matches)
                {
                    string existingParamList = match.Groups["params"].Value.Trim();
                    overloads.Add(ParseParameters(existingParamList));
                }

                if (overloadCache != null)
                {
                    overloadCache[member.MemberName] = overloads;
                }
            }

            var myParamNames = ExtractParameterNames(member.ParameterList);

            foreach (var existingParams in overloads)
            {
                // If existing method has strictly more parameters than the missing member
                if (existingParams.Count > myParamNames.Count)
                {
                    var callArgs = new List<string>();
                    bool canDelegate = true;

                    for (int i = 0; i < existingParams.Count; i++)
                    {
                        var (pType, pName, hasDefault, defaultValue) = existingParams[i];

                        // Match by name or type with missing member's parameters
                        var matchMyParam = myParamNames.FirstOrDefault(p =>
                            p.Equals(pName, StringComparison.OrdinalIgnoreCase) ||
                            (p.EndsWith("token", StringComparison.OrdinalIgnoreCase) && pName.EndsWith("token", StringComparison.OrdinalIgnoreCase)) ||
                            (p.EndsWith("directory", StringComparison.OrdinalIgnoreCase) && pName.EndsWith("directory", StringComparison.OrdinalIgnoreCase)) ||
                            (p.EndsWith("database", StringComparison.OrdinalIgnoreCase) && pName.EndsWith("database", StringComparison.OrdinalIgnoreCase)));

                        if (matchMyParam != null)
                        {
                            callArgs.Add(matchMyParam);
                        }
                        else if (hasDefault)
                        {
                            // If parameter has a default, pass default value or fallback expression
                            callArgs.Add(!string.IsNullOrWhiteSpace(defaultValue) ? defaultValue : "default");
                        }
                        else if (pType.EndsWith("?", StringComparison.Ordinal))
                        {
                            callArgs.Add("null");
                        }
                        else
                        {
                            canDelegate = false;
                            break;
                        }
                    }

                    if (canDelegate)
                    {
                        return $"{member.MemberName}({string.Join(", ", callArgs)})";
                    }
                }
            }

            return null;
        }

        private static List<string> ExtractParameterNames(string? paramList)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(paramList)) return result;

            var parts = SplitTopLevelParameters(paramList);
            foreach (var part in parts)
            {
                string clean = StripTopLevelDefaultValue(part, out _, out _);
                if (string.IsNullOrWhiteSpace(clean))
                {
                    continue;
                }

                string typePart = InterfaceDefinitionResolver.ExtractParameterType(clean);
                if (!string.IsNullOrEmpty(typePart) && clean.Length > typePart.Length)
                {
                    int nameStart = clean.Length;
                    while (nameStart > 0 && !char.IsWhiteSpace(clean[nameStart - 1]))
                    {
                        nameStart--;
                    }
                    if (nameStart > 0 && nameStart < clean.Length)
                    {
                        result.Add(clean.Substring(nameStart).Trim());
                        continue;
                    }
                }

                var tokens = clean.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length >= 2)
                {
                    result.Add(tokens[tokens.Length - 1]);
                }
            }
            return result;
        }

        private static List<(string Type, string Name, bool HasDefault, string DefaultValue)> ParseParameters(string? paramList)
        {
            var result = new List<(string, string, bool, string)>();
            if (string.IsNullOrWhiteSpace(paramList))
            {
                return result;
            }

            var parts = SplitTopLevelParameters(paramList!);
            foreach (var part in parts)
            {
                string clean = StripTopLevelDefaultValue(part, out bool hasDefault, out string defVal);
                if (string.IsNullOrWhiteSpace(clean))
                {
                    continue;
                }

                string extractedType = InterfaceDefinitionResolver.ExtractParameterType(clean);
                if (!string.IsNullOrEmpty(extractedType) && clean.Length > extractedType.Length)
                {
                    int nameStart = clean.Length;
                    while (nameStart > 0 && !char.IsWhiteSpace(clean[nameStart - 1]))
                    {
                        nameStart--;
                    }
                    if (nameStart > 0 && nameStart < clean.Length)
                    {
                        string name = clean.Substring(nameStart).Trim();
                        result.Add((CollapseWhitespace(extractedType), name, hasDefault, defVal));
                        continue;
                    }
                }

                var tokens = clean.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length >= 2)
                {
                    string name = tokens[tokens.Length - 1];
                    string type = string.Join(" ", tokens.Take(tokens.Length - 1));
                    result.Add((type, name, hasDefault, defVal));
                }
            }

            return result;
        }

        private static string StripTopLevelDefaultValue(string paramText, out bool hasDefault, out string defaultValue)
        {
            hasDefault = false;
            defaultValue = string.Empty;

            string masked = CSharpLexer.MaskCommentsAndLiterals(paramText);
            int angle = 0;
            int bracket = 0;
            int paren = 0;

            for (int i = 0; i < masked.Length; i++)
            {
                char c = masked[i];
                if (c == '<') angle++;
                else if (c == '>' && angle > 0) angle--;
                else if (c == '[') bracket++;
                else if (c == ']' && bracket > 0) bracket--;
                else if (c == '(') paren++;
                else if (c == ')' && paren > 0) paren--;
                else if (c == '=' && angle == 0 && bracket == 0 && paren == 0)
                {
                    hasDefault = true;
                    defaultValue = paramText.Substring(i + 1).Trim();
                    return paramText.Substring(0, i).Trim();
                }
            }

            return paramText.Trim();
        }

        public PatchCandidate? CreatePatchForFile(
            string targetFilePath,
            string originalContent,
            string stubsCode,
            string className,
            string interfaceName,
            string projectRoot,
            IReadOnlyList<PatchMemberEntry>? members = null,
            string? patchFileNameOverride = null)
        {
            return CreatePatchForFileCore(
                targetFilePath,
                originalContent,
                preScannedMasked: null,
                checkDiskBom: true,
                stubsCode,
                className,
                interfaceName,
                projectRoot,
                members,
                patchFileNameOverride);
        }

        private PatchCandidate? CreatePatchForFileCore(
            string targetFilePath,
            string originalContent,
            string? preScannedMasked,
            bool checkDiskBom,
            string stubsCode,
            string className,
            string interfaceName,
            string projectRoot,
            IReadOnlyList<PatchMemberEntry>? members,
            string? patchFileNameOverride)
        {
            if (string.IsNullOrWhiteSpace(className) || !PathBoundary.IsValidTypeOrInterfaceName(className.Trim()))
            {
                return null;
            }

            if (!PathBoundary.TryNormalizeProjectRoot(projectRoot, out string canonicalRoot))
            {
                return null;
            }

            if (!PathBoundary.HasExtension(targetFilePath, ".cs") ||
                !PathBoundary.TryResolveConfinedPath(targetFilePath, canonicalRoot, out string confinedTargetPath) ||
                !PathBoundary.HasExtension(confinedTargetPath, ".cs"))
            {
                return null;
            }

            string effectiveOriginal = originalContent;
            string? effectiveMasked = preScannedMasked;
            if (checkDiskBom && !effectiveOriginal.StartsWith('\uFEFF') && HasUtf8BomOnDisk(confinedTargetPath))
            {
                effectiveOriginal = "\uFEFF" + effectiveOriginal;
                if (effectiveMasked != null)
                {
                    effectiveMasked = " " + effectiveMasked;
                }
            }

            // Find insertion point before class closing brace
            int insertPos = effectiveMasked != null
                ? FindClassInsertionPointFromMasked(effectiveOriginal, effectiveMasked, className)
                : FindClassInsertionPoint(effectiveOriginal, className);
            if (insertPos < 0)
            {
                return null;
            }

            string newline = DetectNewline(effectiveOriginal);
            string normalizedStubs = NormalizeNewlines(stubsCode.Trim('\r', '\n'), newline);
            string newContent = SpliceCodeAtInsertionPoint(effectiveOriginal, insertPos, normalizedStubs, newline);

            // Format relative path for diff headers (prefer git root within canonicalRoot if found)
            string baseDir = FindRepoRoot(confinedTargetPath, canonicalRoot) ?? canonicalRoot;
            string relPath = GetRelativePath(baseDir, confinedTargetPath).Replace('\\', '/');

            string unifiedDiff = GenerateUnifiedDiff(
                effectiveOriginal,
                newContent,
                $"a/{relPath}",
                $"b/{relPath}");

            string safeFileName = Path.GetFileNameWithoutExtension(confinedTargetPath);
            string patchFileName = string.IsNullOrWhiteSpace(patchFileNameOverride)
                ? $"{safeFileName}.patch"
                : patchFileNameOverride!;

            List<PatchMemberEntry> resolvedMembers = members != null && members.Count > 0
                ? members.Select(m => new PatchMemberEntry
                {
                    MemberName = m.MemberName,
                    ReturnType = m.ReturnType,
                    ParameterList = m.ParameterList,
                    ParameterTypes = new List<string>(m.ParameterTypes),
                    IsProperty = m.IsProperty,
                    MemberSignature = m.MemberSignature,
                    GeneratedCode = NormalizeNewlines(m.GeneratedCode.Trim('\r', '\n'), newline)
                }).ToList()
                : ParseMemberEntriesFromCode(normalizedStubs, null);

            string combinedSignature = resolvedMembers.Count > 0
                ? string.Join("; ", resolvedMembers
                    .Select(m => m.MemberSignature)
                    .Where(s => !string.IsNullOrWhiteSpace(s)))
                : string.Empty;

            return new PatchCandidate
            {
                TargetFilePath = confinedTargetPath,
                DiagnosticCode = "CS0535",
                InterfaceName = interfaceName,
                TargetTypeName = className,
                MemberSignature = combinedSignature,
                GeneratedCode = normalizedStubs,
                Members = resolvedMembers,
                UnifiedDiff = unifiedDiff,
                PatchFileName = patchFileName,
                Description = $"Implement missing interface members of '{interfaceName}' in '{className}'"
            };
        }

        internal static string SpliceCodeAtInsertionPoint(
            string source,
            int insertPos,
            string normalizedStubs,
            string newline)
        {
            if (insertPos >= 0 && insertPos < source.Length && source[insertPos] == ';')
            {
                string indent = DetectLineLeadingWhitespace(source, insertPos);
                return source.Substring(0, insertPos) +
                       newline + indent + "{" +
                       newline + normalizedStubs +
                       newline + indent + "}" +
                       source.Substring(insertPos + 1);
            }

            return source.Insert(insertPos, newline + normalizedStubs + newline);
        }

        internal static string DetectLineLeadingWhitespace(string source, int pos)
        {
            int lineStart = pos;
            while (lineStart > 0 && source[lineStart - 1] != '\r' && source[lineStart - 1] != '\n')
            {
                lineStart--;
            }

            int wsEnd = lineStart;
            while (wsEnd < pos && (source[wsEnd] == ' ' || source[wsEnd] == '\t'))
            {
                wsEnd++;
            }

            return source.Substring(lineStart, wsEnd - lineStart);
        }

        public static int FindClassInsertionPoint(string source, string className)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrWhiteSpace(className))
            {
                return -1;
            }

            string trimmedClassName = className.Trim();
            if (!PathBoundary.IsValidTypeOrInterfaceName(trimmedClassName))
            {
                return -1;
            }

            var scanned = CSharpLexer.Scan(source);
            return FindClassInsertionPointFromMasked(source, scanned.CommentsAndLiteralsMasked, className);
        }

        internal static int FindClassInsertionPointFromMasked(string source, string masked, string? className)
        {
            return ResolveInsertionAndScopeFromMasked(source, masked, className, out _, out _);
        }

        internal static List<DiscoveredTypeDeclaration> WalkTypeDeclarationsOnly(string source)
        {
            if (string.IsNullOrEmpty(source))
            {
                return new List<DiscoveredTypeDeclaration>();
            }

            string scanInput = source[0] == '\uFEFF' ? " " + source.Substring(1) : source;
            string sanitized = CSharpSourceSanitizer.SanitizePreserveLength(scanInput);
            var (types, _) = WalkSourceDeclarations(scanInput, sanitized);
            return types;
        }

        internal static int ResolveInsertionAndScopeFromWalkedTypes(
            string source,
            string masked,
            string? className,
            List<DiscoveredTypeDeclaration> types,
            out bool foundScope,
            out TypeScopeInfo scopeInfo,
            out HashSet<string>? synthesizedProperties)
        {
            foundScope = false;
            scopeInfo = default;
            synthesizedProperties = null;

            if (string.IsNullOrEmpty(source) || string.IsNullOrWhiteSpace(className))
            {
                return -1;
            }

            string trimmedClassName = className.Trim();
            if (!PathBoundary.IsValidTypeOrInterfaceName(trimmedClassName))
            {
                return -1;
            }

            var matchedDecl = ResolveMatchingTypeDeclaration(types, trimmedClassName);
            if (matchedDecl != null)
            {
                synthesizedProperties = matchedDecl.SynthesizedProperties;
                if (matchedDecl.OpenBrace >= 0 && matchedDecl.CloseBrace > matchedDecl.OpenBrace)
                {
                    foundScope = true;
                    scopeInfo = new TypeScopeInfo(
                        matchedDecl.ShortName,
                        matchedDecl.Kind,
                        matchedDecl.IsSealed,
                        matchedDecl.IsStruct,
                        matchedDecl.OpenBrace,
                        matchedDecl.CloseBrace);
                    return ResolveClosingBraceInsertionIndex(source, matchedDecl.OpenBrace, matchedDecl.CloseBrace);
                }

                if (matchedDecl.SemicolonTerminator >= 0 &&
                    matchedDecl.SemicolonTerminator < source.Length &&
                    source[matchedDecl.SemicolonTerminator] == ';')
                {
                    foundScope = true;
                    scopeInfo = new TypeScopeInfo(
                        matchedDecl.ShortName,
                        matchedDecl.Kind,
                        matchedDecl.IsSealed,
                        matchedDecl.IsStruct,
                        -1,
                        -1);
                    return matchedDecl.SemicolonTerminator;
                }
            }

            string effectiveMasked = masked.Length == source.Length && source[0] == '\uFEFF' && masked[0] == '\uFEFF'
                ? " " + masked.Substring(1)
                : masked;
            if (CSharpLexer.TryFindTypeScopeFromMasked(effectiveMasked, trimmedClassName, out scopeInfo))
            {
                foundScope = true;
                return ResolveScopeInsertionPoint(source, scopeInfo);
            }

            return -1;
        }

        internal static int ResolveInsertionAndScopeFromMasked(
            string source,
            string masked,
            string? className,
            out bool foundScope,
            out TypeScopeInfo scopeInfo)
        {
            foundScope = false;
            scopeInfo = default;

            if (string.IsNullOrEmpty(source) || string.IsNullOrWhiteSpace(className))
            {
                return -1;
            }

            string trimmedClassName = className.Trim();
            if (!PathBoundary.IsValidTypeOrInterfaceName(trimmedClassName))
            {
                return -1;
            }

            var types = WalkTypeDeclarationsOnly(source);
            return ResolveInsertionAndScopeFromWalkedTypes(
                source,
                masked,
                trimmedClassName,
                types,
                out foundScope,
                out scopeInfo,
                out _);
        }

        internal static int ResolveScopeInsertionPoint(string source, TypeScopeInfo scope)
        {
            if (string.IsNullOrEmpty(source) || scope.CloseBraceIndex < 0 || scope.CloseBraceIndex >= source.Length)
            {
                return -1;
            }

            return ResolveClosingBraceInsertionIndex(source, scope.OpenBraceIndex, scope.CloseBraceIndex);
        }

        internal static int FindMatchingClosingBrace(string maskedSource, int openBrace)
        {
            return CSharpLexer.FindMatchingBrace(maskedSource, openBrace);
        }

        private static int ResolveClosingBraceInsertionIndex(string source, int openBrace, int closingBrace)
        {
            // Scan backwards to find the line break (\r\n, \n, or \r) preceding closingBrace
            int lineBreakPos = -1;
            for (int i = closingBrace - 1; i >= 0; i--)
            {
                if (source[i] == '\n' || source[i] == '\r')
                {
                    lineBreakPos = i;
                    break;
                }
            }

            if (lineBreakPos >= 0)
            {
                // Advance past the line break (\n of \r\n, bare \n, or bare \r)
                int lineStart = lineBreakPos + 1;
                if (lineStart > openBrace && IsHorizontalWhitespaceOnly(source, lineStart, closingBrace))
                {
                    return lineStart;
                }
            }

            return closingBrace;
        }
        private static bool IsHorizontalWhitespaceOnly(string text, int start, int endExclusive)
        {
            for (int i = start; i < endExclusive; i++)
            {
                if (text[i] != ' ' && text[i] != '\t')
                {
                    return false;
                }
            }

            return true;
        }

        public static string GenerateUnifiedDiff(
            string oldText,
            string newText,
            string oldHeader,
            string newHeader)
        {
            var oldLines = SplitLinesWithTerminators(oldText);
            var newLines = SplitLinesWithTerminators(newText);

            int startCommon = 0;
            while (startCommon < oldLines.Count && startCommon < newLines.Count &&
                   oldLines[startCommon].Equals(newLines[startCommon]))
            {
                startCommon++;
            }

            var sb = new StringBuilder();
            sb.Append("--- ").Append(oldHeader).Append('\n');
            sb.Append("+++ ").Append(newHeader).Append('\n');

            if (startCommon == oldLines.Count && startCommon == newLines.Count)
            {
                return sb.ToString();
            }

            int endCommonOld = oldLines.Count - 1;
            int endCommonNew = newLines.Count - 1;
            while (endCommonOld >= startCommon && endCommonNew >= startCommon &&
                   oldLines[endCommonOld].Equals(newLines[endCommonNew]))
            {
                endCommonOld--;
                endCommonNew--;
            }

            // Context lines (up to 3 lines before and after)
            int contextBefore = Math.Max(0, startCommon - 3);
            int contextAfterOld = Math.Min(oldLines.Count, endCommonOld + 4);
            int contextAfterNew = Math.Min(newLines.Count, endCommonNew + 4);

            int hunkOldCount = contextAfterOld - contextBefore;
            int hunkNewCount = contextAfterNew - contextBefore;
            int hunkOldStart = hunkOldCount == 0 ? 0 : contextBefore + 1;
            int hunkNewStart = hunkNewCount == 0 ? 0 : contextBefore + 1;

            sb.Append($"@@ -{hunkOldStart},{hunkOldCount} +{hunkNewStart},{hunkNewCount} @@\n");

            // Context lines before
            for (int i = contextBefore; i < startCommon; i++)
            {
                AppendDiffLine(sb, ' ', oldLines[i]);
            }

            // Removed lines
            for (int i = startCommon; i <= endCommonOld; i++)
            {
                AppendDiffLine(sb, '-', oldLines[i]);
            }

            // Added lines
            for (int i = startCommon; i <= endCommonNew; i++)
            {
                AppendDiffLine(sb, '+', newLines[i]);
            }

            for (int i = endCommonOld + 1; i < contextAfterOld; i++)
            {
                AppendDiffLine(sb, ' ', oldLines[i]);
            }

            return sb.ToString();
        }

        private static void AppendDiffLine(StringBuilder sb, char prefix, DiffLine line)
        {
            sb.Append(prefix);
            sb.Append(line.Content);
            if (line.Terminator.Length > 0)
            {
                sb.Append(line.Terminator);
            }
            else
            {
                sb.Append('\n');
                sb.Append("\\ No newline at end of file\n");
            }
        }

        internal static List<DiffLine> SplitLinesWithTerminators(string text)
        {
            var lines = new List<DiffLine>();
            if (string.IsNullOrEmpty(text))
            {
                return lines;
            }

            int i = 0;
            int n = text.Length;
            while (i < n)
            {
                int lineStart = i;
                while (i < n && text[i] != '\r' && text[i] != '\n')
                {
                    i++;
                }

                string content = text.Substring(lineStart, i - lineStart);
                string terminator;
                if (i < n)
                {
                    if (text[i] == '\r')
                    {
                        if (i + 1 < n && text[i + 1] == '\n')
                        {
                            terminator = "\r\n";
                            i += 2;
                        }
                        else
                        {
                            terminator = "\r";
                            i += 1;
                        }
                    }
                    else
                    {
                        terminator = "\n";
                        i += 1;
                    }
                }
                else
                {
                    terminator = string.Empty;
                }

                lines.Add(new DiffLine(content, terminator));
            }

            return lines;
        }

        internal static (string ContentWithoutBom, Encoding Encoding, bool HasUtf8Bom) ReadFileWithEncoding(string filePath)
        {
            byte[] bytes = File.ReadAllBytes(filePath);

            // UTF-8 BOM: EF BB BF
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
                return (utf8Bom.GetString(bytes, 3, bytes.Length - 3), utf8Bom, true);
            }

            // UTF-32 LE BOM: FF FE 00 00
            if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
            {
                var utf32Le = new UTF32Encoding(bigEndian: false, byteOrderMark: true);
                return (utf32Le.GetString(bytes, 4, bytes.Length - 4), utf32Le, false);
            }

            // UTF-32 BE BOM: 00 00 FE FF
            if (bytes.Length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            {
                var utf32Be = new UTF32Encoding(bigEndian: true, byteOrderMark: true);
                return (utf32Be.GetString(bytes, 4, bytes.Length - 4), utf32Be, false);
            }

            // UTF-16 LE BOM: FF FE
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                var utf16Le = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
                return (utf16Le.GetString(bytes, 2, bytes.Length - 2), utf16Le, false);
            }

            // UTF-16 BE BOM: FE FF
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                var utf16Be = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
                return (utf16Be.GetString(bytes, 2, bytes.Length - 2), utf16Be, false);
            }

            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            return (utf8NoBom.GetString(bytes), utf8NoBom, false);
        }

        private static bool HasUtf8BomOnDisk(string filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                {
                    return false;
                }

                using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length < 3)
                {
                    return false;
                }

                int b0 = fs.ReadByte();
                int b1 = fs.ReadByte();
                int b2 = fs.ReadByte();
                return b0 == 0xEF && b1 == 0xBB && b2 == 0xBF;
            }
            catch
            {
                return false;
            }
        }

        internal static string DetectNewline(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "\n";
            }

            int crlfCount = 0;
            int lfOnlyCount = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        crlfCount++;
                        i++;
                    }
                }
                else if (text[i] == '\n')
                {
                    lfOnlyCount++;
                }
            }

            return crlfCount > 0 && crlfCount >= lfOnlyCount ? "\r\n" : "\n";
        }

        internal static string NormalizeNewlines(string text, string newline)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(text.Length + 16);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }
                    sb.Append(newline);
                }
                else if (text[i] == '\n')
                {
                    sb.Append(newline);
                }
                else
                {
                    sb.Append(text[i]);
                }
            }
            return sb.ToString();
        }

        internal static string MaskCommentsAndStrings(string source)
        {
            return CSharpLexer.MaskCommentsAndLiterals(source);
        }

        internal static List<PatchMemberEntry> ParseMemberEntriesFromCode(string generatedCode, string? fallbackSignature)
        {
            var entries = new List<PatchMemberEntry>();
            if (string.IsNullOrWhiteSpace(generatedCode))
            {
                if (!string.IsNullOrWhiteSpace(fallbackSignature))
                {
                    var sigEntry = CreateEntryFromSignatureOnly(fallbackSignature!);
                    if (sigEntry != null)
                    {
                        entries.Add(sigEntry);
                    }
                }
                return entries;
            }

            string masked = CSharpSourceSanitizer.SanitizePreserveLength(generatedCode);
            int n = masked.Length;
            int blockStart = 0;
            int braceDepth = 0;
            int parenDepth = 0;
            int headerEnd = -1;

            for (int i = 0; i < n; i++)
            {
                char c = masked[i];
                if (braceDepth == 0)
                {
                    if (c == '(') parenDepth++;
                    else if (c == ')' && parenDepth > 0) parenDepth--;
                    else if (c == '{')
                    {
                        headerEnd = i;
                        braceDepth = 1;
                    }
                    else if (parenDepth == 0 && c == ';')
                    {
                        string rawBlock = TrimBlankOuterLines(generatedCode.Substring(blockStart, i - blockStart + 1));
                        if (!string.IsNullOrWhiteSpace(rawBlock))
                        {
                            string headerText = masked.Substring(blockStart, i - blockStart);
                            int arrowIdx = FindArrowOutsideParens(headerText);
                            if (arrowIdx >= 0)
                            {
                                headerText = headerText.Substring(0, arrowIdx);
                            }
                            entries.Add(BuildEntryFromHeaderAndBlock(headerText, rawBlock));
                        }
                        blockStart = i + 1;
                        headerEnd = -1;
                    }
                }
                else
                {
                    if (c == '{') braceDepth++;
                    else if (c == '}')
                    {
                        braceDepth--;
                        if (braceDepth == 0)
                        {
                            string rawBlock = TrimBlankOuterLines(generatedCode.Substring(blockStart, i - blockStart + 1));
                            string headerText = headerEnd >= blockStart
                                ? masked.Substring(blockStart, headerEnd - blockStart)
                                : string.Empty;
                            if (!string.IsNullOrWhiteSpace(rawBlock))
                            {
                                entries.Add(BuildEntryFromHeaderAndBlock(headerText, rawBlock));
                            }
                            blockStart = i + 1;
                            headerEnd = -1;
                        }
                    }
                }
            }

            if (entries.Count == 0)
            {
                string trimmed = TrimBlankOuterLines(generatedCode);
                if (!string.IsNullOrWhiteSpace(trimmed))
                {
                    var fallbackEntry = !string.IsNullOrWhiteSpace(fallbackSignature)
                        ? BuildEntryFromHeaderAndBlock(CSharpSourceSanitizer.SanitizePreserveLength(fallbackSignature!), trimmed)
                        : new PatchMemberEntry { GeneratedCode = trimmed };
                    if (!string.IsNullOrWhiteSpace(fallbackSignature))
                    {
                        fallbackEntry.MemberSignature = fallbackSignature!.Trim();
                    }
                    entries.Add(fallbackEntry);
                }
            }
            else if (entries.Count == 1 && !string.IsNullOrWhiteSpace(fallbackSignature))
            {
                if (string.IsNullOrWhiteSpace(entries[0].MemberSignature))
                {
                    entries[0].MemberSignature = fallbackSignature!.Trim();
                }
                if (string.IsNullOrWhiteSpace(entries[0].MemberName))
                {
                    var parsedSig = TryParseMemberHeader(CSharpSourceSanitizer.SanitizePreserveLength(fallbackSignature!));
                    if (parsedSig != null)
                    {
                        entries[0].MemberName = parsedSig.Value.MemberName;
                        entries[0].IsProperty = parsedSig.Value.IsProperty;
                        entries[0].ParameterList = parsedSig.Value.RawParamList;
                        entries[0].ParameterTypes = parsedSig.Value.NormalizedParamTypes;
                    }
                }
            }

            return entries;
        }

        private static PatchMemberEntry? CreateEntryFromSignatureOnly(string signature)
        {
            var parsed = TryParseMemberHeader(CSharpSourceSanitizer.SanitizePreserveLength(signature));
            return new PatchMemberEntry
            {
                MemberName = parsed?.MemberName ?? string.Empty,
                ParameterList = parsed?.RawParamList ?? string.Empty,
                ParameterTypes = parsed?.NormalizedParamTypes ?? new List<string>(),
                IsProperty = parsed?.IsProperty ?? false,
                MemberSignature = signature.Trim(),
                GeneratedCode = string.Empty
            };
        }

        private static PatchMemberEntry BuildEntryFromHeaderAndBlock(string maskedHeader, string rawBlock)
        {
            string cleanHeader = CollapseWhitespace(StripLeadingAttributes(maskedHeader));
            var parsed = TryParseMemberHeader(maskedHeader);
            return new PatchMemberEntry
            {
                MemberName = parsed?.MemberName ?? string.Empty,
                ReturnType = parsed?.ReturnType ?? string.Empty,
                ParameterList = parsed?.RawParamList ?? string.Empty,
                ParameterTypes = parsed?.NormalizedParamTypes ?? new List<string>(),
                IsProperty = parsed?.IsProperty ?? false,
                MemberSignature = cleanHeader,
                GeneratedCode = rawBlock
            };
        }

        internal static (string MemberName, string ReturnType, bool IsProperty, string RawParamList, List<string> NormalizedParamTypes)?
            TryParseMemberHeader(string maskedHeader)
        {
            string clean = StripLeadingAttributes(maskedHeader).Trim();
            if (string.IsNullOrWhiteSpace(clean))
            {
                return null;
            }

            if (Regex.IsMatch(clean, @"\b(?:class|struct|interface|record|enum|event|delegate|namespace)\b"))
            {
                return null;
            }

            clean = StripTrailingGenericConstraints(clean).Trim();

            if (clean.EndsWith(")", StringComparison.Ordinal))
            {
                int openParen = FindMatchingOpenParen(clean, clean.Length - 1);
                if (openParen < 0)
                {
                    return null;
                }

                string beforeParen = clean.Substring(0, openParen).Trim();
                if (beforeParen.Contains('='))
                {
                    return null;
                }

                string rawParams = clean.Substring(openParen + 1, clean.Length - openParen - 2).Trim();

                string genericAritySuffix = string.Empty;
                if (beforeParen.EndsWith(">", StringComparison.Ordinal))
                {
                    int openAngle = FindMatchingOpenAngle(beforeParen, beforeParen.Length - 1);
                    if (openAngle > 0)
                    {
                        string typeParams = beforeParen.Substring(openAngle + 1, beforeParen.Length - openAngle - 2);
                        int arity = SplitTopLevelParameters(typeParams).Count;
                        genericAritySuffix = $"`{arity}";
                        beforeParen = beforeParen.Substring(0, openAngle).Trim();
                    }
                }

                var (returnType, rawMemberName) = SplitReturnTypeAndMemberName(beforeParen);
                if (string.IsNullOrWhiteSpace(rawMemberName) || string.IsNullOrWhiteSpace(returnType))
                {
                    return null;
                }

                string simpleMemberName = ExtractUnqualifiedMemberName(rawMemberName) + genericAritySuffix;
                var normalizedParamTypes = ExtractNormalizedParameterTypes(rawParams);

                return (simpleMemberName, returnType, false, rawParams, normalizedParamTypes);
            }
            else
            {
                if (clean.Contains('=') || clean.Contains('['))
                {
                    if (Regex.IsMatch(clean, @"\bthis\s*\["))
                    {
                        return null;
                    }
                    if (clean.Contains('='))
                    {
                        return null;
                    }
                }

                var (returnType, rawMemberName) = SplitReturnTypeAndMemberName(clean);
                if (string.IsNullOrWhiteSpace(rawMemberName) || string.IsNullOrWhiteSpace(returnType))
                {
                    return null;
                }

                string simpleMemberName = ExtractUnqualifiedMemberName(rawMemberName);
                return (simpleMemberName, returnType, true, string.Empty, new List<string>());
            }
        }

        private static (string ReturnType, string MemberName) SplitReturnTypeAndMemberName(string declarationBeforeParams)
        {
            string trimmed = declarationBeforeParams.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return (string.Empty, string.Empty);
            }

            int end = trimmed.Length;
            int pos = end - 1;
            while (pos >= 0 && (char.IsLetterOrDigit(trimmed[pos]) || trimmed[pos] == '_' || trimmed[pos] == '.' || trimmed[pos] == '<' || trimmed[pos] == '>' || trimmed[pos] == ',' || trimmed[pos] == ' '))
            {
                if (trimmed[pos] == ' ' || trimmed[pos] == '>' || trimmed[pos] == '<' || trimmed[pos] == ',')
                {
                    break;
                }
                pos--;
            }

            while (pos >= 0 && trimmed[pos] == '>' && pos + 1 < trimmed.Length && trimmed[pos + 1] == '.')
            {
                int openAngle = FindMatchingOpenAngle(trimmed, pos);
                if (openAngle <= 0) break;
                pos = openAngle - 1;
                while (pos >= 0 && (char.IsLetterOrDigit(trimmed[pos]) || trimmed[pos] == '_' || trimmed[pos] == '.'))
                {
                    pos--;
                }
            }

            int nameStart = pos + 1;
            if (nameStart <= 0 || nameStart >= end)
            {
                return (string.Empty, string.Empty);
            }

            string memberName = trimmed.Substring(nameStart).Trim();
            string prefix = trimmed.Substring(0, nameStart).Trim();

            string returnType = StripLeadingModifiers(prefix);
            if (string.IsNullOrWhiteSpace(returnType))
            {
                return (string.Empty, string.Empty);
            }

            return (CollapseWhitespace(returnType), memberName);
        }

        private static string ExtractUnqualifiedMemberName(string rawName)
        {
            int lastDot = rawName.LastIndexOf('.');
            return lastDot >= 0 ? rawName.Substring(lastDot + 1).Trim() : rawName.Trim();
        }

        private static string StripLeadingModifiers(string text)
        {
            int i = 0;
            int n = text.Length;
            while (i < n)
            {
                while (i < n && char.IsWhiteSpace(text[i])) i++;
                int wordStart = i;
                while (i < n && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                if (i == wordStart)
                {
                    return text.Substring(wordStart).Trim();
                }

                string word = text.Substring(wordStart, i - wordStart);
                if (MemberModifierKeywords.Contains(word) && i < n && char.IsWhiteSpace(text[i]))
                {
                    continue;
                }

                return text.Substring(wordStart).Trim();
            }
            return string.Empty;
        }

        internal static string StripLeadingAttributes(string header)
        {
            if (string.IsNullOrWhiteSpace(header))
            {
                return string.Empty;
            }

            int i = 0;
            int n = header.Length;
            while (i < n)
            {
                while (i < n && char.IsWhiteSpace(header[i])) i++;
                if (i < n && header[i] == '[')
                {
                    int depth = 1;
                    int j = i + 1;
                    bool hasLetter = false;
                    while (j < n && depth > 0)
                    {
                        if (char.IsLetter(header[j])) hasLetter = true;
                        if (header[j] == '[') depth++;
                        else if (header[j] == ']') depth--;
                        j++;
                    }
                    if (depth == 0 && hasLetter)
                    {
                        i = j;
                        continue;
                    }
                }
                break;
            }

            return header.Substring(i);
        }

        private static string StripTrailingGenericConstraints(string header)
        {
            int closeParen = header.LastIndexOf(')');
            if (closeParen < 0 || closeParen + 1 >= header.Length)
            {
                return header;
            }

            string afterParen = header.Substring(closeParen + 1);
            var whereMatch = Regex.Match(afterParen, @"^\s+where\s+\w+\s*:");
            if (whereMatch.Success)
            {
                return header.Substring(0, closeParen + 1);
            }
            return header;
        }

        private static int FindMatchingOpenParen(string text, int closeParenIndex)
        {
            int depth = 0;
            for (int i = closeParenIndex; i >= 0; i--)
            {
                if (text[i] == ')') depth++;
                else if (text[i] == '(')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static int FindMatchingOpenAngle(string text, int closeAngleIndex)
        {
            int depth = 0;
            for (int i = closeAngleIndex; i >= 0; i--)
            {
                if (text[i] == '>') depth++;
                else if (text[i] == '<')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        internal static int FindArrowOutsideParens(string text)
        {
            int parenDepth = 0;
            int angleDepth = 0;
            for (int i = 0; i < text.Length - 1; i++)
            {
                char c = text[i];
                if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (parenDepth == 0 && angleDepth == 0 && c == '=' && text[i + 1] == '>')
                {
                    return i;
                }
            }
            return -1;
        }

        internal static List<string> ExtractNormalizedParameterTypes(string paramList)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(paramList))
            {
                return result;
            }

            var parts = SplitTopLevelParameters(paramList);
            foreach (var rawPart in parts)
            {
                string part = StripLeadingAttributes(rawPart);
                part = StripTopLevelDefaultValue(part);
                part = CollapseWhitespace(part);
                if (string.IsNullOrWhiteSpace(part))
                {
                    continue;
                }

                bool isByRef = false;
                while (true)
                {
                    if (part.StartsWith("this ", StringComparison.Ordinal))
                    {
                        part = part.Substring(5).TrimStart();
                    }
                    else if (part.StartsWith("params ", StringComparison.Ordinal))
                    {
                        part = part.Substring(7).TrimStart();
                    }
                    else if (part.StartsWith("scoped ", StringComparison.Ordinal))
                    {
                        part = part.Substring(7).TrimStart();
                    }
                    else if (part.StartsWith("ref readonly ", StringComparison.Ordinal))
                    {
                        isByRef = true;
                        part = part.Substring(13).TrimStart();
                    }
                    else if (part.StartsWith("ref ", StringComparison.Ordinal))
                    {
                        isByRef = true;
                        part = part.Substring(4).TrimStart();
                    }
                    else if (part.StartsWith("out ", StringComparison.Ordinal))
                    {
                        isByRef = true;
                        part = part.Substring(4).TrimStart();
                    }
                    else if (part.StartsWith("in ", StringComparison.Ordinal))
                    {
                        isByRef = true;
                        part = part.Substring(3).TrimStart();
                    }
                    else
                    {
                        break;
                    }
                }

                string rawType = ExtractTypeFromParameterDeclaration(part);
                string normalizedType = NormalizeTypeName(rawType);
                result.Add(isByRef ? "byref:" + normalizedType : normalizedType);
            }

            return result;
        }

        private static string ExtractTypeFromParameterDeclaration(string paramWithoutModifiersOrDefault)
        {
            string s = paramWithoutModifiersOrDefault.Trim();
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }

            int end = s.Length - 1;
            if (char.IsLetterOrDigit(s[end]) || s[end] == '_')
            {
                int idStart = end;
                while (idStart >= 0 && (char.IsLetterOrDigit(s[idStart]) || s[idStart] == '_' || s[idStart] == '@'))
                {
                    idStart--;
                }

                string beforeId = s.Substring(0, idStart + 1).Trim();
                if (!string.IsNullOrEmpty(beforeId) &&
                    !beforeId.EndsWith(".", StringComparison.Ordinal) &&
                    !beforeId.EndsWith("::", StringComparison.Ordinal))
                {
                    return beforeId;
                }
            }

            return s;
        }

        internal static string NormalizeTypeName(string rawType, int depth = 0)
        {
            if (string.IsNullOrWhiteSpace(rawType))
            {
                return string.Empty;
            }

            string t = CollapseWhitespace(rawType);
            if (t.StartsWith("global::", StringComparison.Ordinal))
            {
                t = t.Substring(8).TrimStart();
            }

            // Iteratively peel trailing '?' and '[...]' suffixes from right to left without call-stack recursion
            int endIdx = t.Length;
            List<string>? suffixes = null;
            while (endIdx > 0)
            {
                if (t[endIdx - 1] == '?')
                {
                    suffixes ??= new List<string>();
                    suffixes.Add("?");
                    endIdx--;
                    while (endIdx > 0 && char.IsWhiteSpace(t[endIdx - 1]))
                    {
                        endIdx--;
                    }
                    continue;
                }

                if (t[endIdx - 1] == ']')
                {
                    int openBracket = t.LastIndexOf('[', endIdx - 1, endIdx);
                    if (openBracket > 0)
                    {
                        var rankSb = new StringBuilder(endIdx - openBracket);
                        for (int k = openBracket; k < endIdx; k++)
                        {
                            if (!char.IsWhiteSpace(t[k]))
                            {
                                rankSb.Append(t[k]);
                            }
                        }
                        suffixes ??= new List<string>();
                        suffixes.Add(rankSb.ToString());
                        endIdx = openBracket;
                        while (endIdx > 0 && char.IsWhiteSpace(t[endIdx - 1]))
                        {
                            endIdx--;
                        }
                        continue;
                    }
                }

                break;
            }

            if (endIdx < t.Length)
            {
                t = t.Substring(0, endIdx);
            }

            if (t.StartsWith("global::", StringComparison.Ordinal))
            {
                t = t.Substring(8).TrimStart();
            }

            string core = NormalizeCoreTypeName(t, depth);
            if (suffixes == null || suffixes.Count == 0)
            {
                return core;
            }

            var sb = new StringBuilder(core.Length + suffixes.Count * 2);
            sb.Append(core);
            bool currentIsValueType = IsKnownValueType(core);

            for (int i = suffixes.Count - 1; i >= 0; i--)
            {
                string suffix = suffixes[i];
                if (suffix == "?")
                {
                    if (currentIsValueType)
                    {
                        sb.Append('?');
                        currentIsValueType = false;
                    }
                }
                else
                {
                    sb.Append(suffix);
                    currentIsValueType = false;
                }
            }

            return sb.ToString();
        }

        private static string NormalizeCoreTypeName(string t, int depth)
        {
            if (string.IsNullOrWhiteSpace(t))
            {
                return string.Empty;
            }

            if (depth >= MaxTypeNormalizationDepth)
            {
                return t;
            }

            if (t.StartsWith("(", StringComparison.Ordinal) && t.EndsWith(")", StringComparison.Ordinal) &&
                FindMatchingOpenParen(t, t.Length - 1) == 0)
            {
                string inner = t.Substring(1, t.Length - 2);
                var elems = SplitTopLevelParameters(inner)
                    .Select(e => NormalizeTypeName(ExtractTypeFromParameterDeclaration(e), depth + 1));
                return "(" + string.Join(",", elems) + ")";
            }

            if (t.EndsWith(">", StringComparison.Ordinal))
            {
                int openAngle = FindMatchingOpenAngle(t, t.Length - 1);
                if (openAngle > 0)
                {
                    string outerRaw = t.Substring(0, openAngle).Trim();
                    string outerSimple = StripNamespaceAndMapBuiltin(outerRaw);
                    string innerRaw = t.Substring(openAngle + 1, t.Length - openAngle - 2);
                    var normArgs = SplitTopLevelParameters(innerRaw)
                        .Select(arg => NormalizeTypeName(arg, depth + 1))
                        .ToList();

                    if (outerSimple == "Nullable" && normArgs.Count == 1)
                    {
                        return normArgs[0].EndsWith("?", StringComparison.Ordinal) ? normArgs[0] : normArgs[0] + "?";
                    }

                    return $"{outerSimple}<{string.Join(",", normArgs)}>";
                }
            }

            return StripNamespaceAndMapBuiltin(t);
        }

        private static bool IsKnownValueType(string normalizedBaseType)
        {
            if (normalizedBaseType.StartsWith("(", StringComparison.Ordinal) && normalizedBaseType.EndsWith(")", StringComparison.Ordinal))
            {
                return true;
            }
            return ValueTypeNames.Contains(normalizedBaseType);
        }

        private static string StripNamespaceAndMapBuiltin(string typeName)
        {
            string clean = Regex.Replace(typeName, @"\s+", "");
            if (clean.StartsWith("global::", StringComparison.Ordinal))
            {
                clean = clean.Substring(8);
            }

            int lastDot = clean.LastIndexOf('.');
            string simple = lastDot >= 0 ? clean.Substring(lastDot + 1) : clean;

            return simple switch
            {
                "Boolean" => "bool",
                "Byte" => "byte",
                "SByte" => "sbyte",
                "Char" => "char",
                "Decimal" => "decimal",
                "Double" => "double",
                "Single" => "float",
                "Int32" => "int",
                "UInt32" => "uint",
                "Int64" => "long",
                "UInt64" => "ulong",
                "Int16" => "short",
                "UInt16" => "ushort",
                "IntPtr" => "nint",
                "UIntPtr" => "nuint",
                "Object" => "object",
                "String" => "string",
                "Void" => "void",
                _ => simple
            };
        }

        internal static List<string> SplitTopLevelParameters(string list)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(list))
            {
                return result;
            }

            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            int start = 0;

            for (int i = 0; i < list.Length; i++)
            {
                char c = list[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == ',' && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    result.Add(list.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }

            string tail = list.Substring(start).Trim();
            if (!string.IsNullOrEmpty(tail))
            {
                result.Add(tail);
            }

            return result;
        }

        private static string StripTopLevelDefaultValue(string param)
        {
            int eqIdx = FindTopLevelEquals(param);
            return eqIdx >= 0 ? param.Substring(0, eqIdx).Trim() : param;
        }

        private static int FindTopLevelEquals(string param)
        {
            if (param.IndexOf('=') < 0)
            {
                return -1;
            }

            string masked = CSharpSourceSanitizer.SanitizePreserveLength(param);
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            for (int i = 0; i < masked.Length; i++)
            {
                char c = masked[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == '=' && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    return i;
                }
            }
            return -1;
        }

        internal static string CollapseWhitespace(string text)
        {
            return CollapseWhitespace(text.AsSpan());
        }

        internal static string CollapseWhitespace(ReadOnlySpan<char> span)
        {
            int start = 0;
            while (start < span.Length && char.IsWhiteSpace(span[start]))
            {
                start++;
            }

            int end = span.Length - 1;
            while (end >= start && char.IsWhiteSpace(span[end]))
            {
                end--;
            }

            if (start > end)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(end - start + 1);
            bool prevWasSpace = false;
            for (int i = start; i <= end; i++)
            {
                char c = span[i];
                if (char.IsWhiteSpace(c))
                {
                    if (!prevWasSpace)
                    {
                        sb.Append(' ');
                        prevWasSpace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    prevWasSpace = false;
                }
            }

            return sb.ToString();
        }

        private static string TrimBlankOuterLines(string block)
        {
            if (string.IsNullOrEmpty(block))
            {
                return string.Empty;
            }

            string trimmedEnd = block.TrimEnd();
            int lineStart = 0;
            int i = 0;
            while (i < trimmedEnd.Length)
            {
                if (trimmedEnd[i] == ' ' || trimmedEnd[i] == '\t')
                {
                    i++;
                }
                else if (trimmedEnd[i] == '\r')
                {
                    i += (i + 1 < trimmedEnd.Length && trimmedEnd[i + 1] == '\n') ? 2 : 1;
                    lineStart = i;
                }
                else if (trimmedEnd[i] == '\n')
                {
                    i++;
                    lineStart = i;
                }
                else
                {
                    break;
                }
            }

            return trimmedEnd.Substring(lineStart);
        }

        private static string? ResolveAbsoluteFilePath(string? path, string? root, string? projectPath = null)
        {
            if (string.IsNullOrWhiteSpace(path) || !PathBoundary.HasExtension(path, ".cs"))
            {
                return null;
            }

            if (!PathBoundary.TryNormalizeProjectRoot(root, out string canonicalRoot))
            {
                return null;
            }

            string trimmedPath = path.Trim();
            string? projectDir = null;

            if (!string.IsNullOrWhiteSpace(projectPath))
            {
                projectDir = ResolveProjectDirectory(projectPath, canonicalRoot);
                if (projectDir == null)
                {
                    // Reject diagnostics whose ProjectPath escapes canonicalRoot
                    return null;
                }
            }

            bool isInputRooted = Path.IsPathRooted(trimmedPath) ||
                                 PathBoundary.IsUncPath(trimmedPath) ||
                                 PathBoundary.HasWindowsDrivePrefix(trimmedPath);

            if (!isInputRooted && !string.IsNullOrEmpty(projectDir))
            {
                string relNormalized = PathBoundary.NormalizeRelativeSeparators(trimmedPath);
                if (!Path.IsPathRooted(relNormalized))
                {
                    string rawProjectCandidate = Path.Combine(projectDir!, relNormalized);
                    if (PathBoundary.TryResolveConfinedPath(rawProjectCandidate, canonicalRoot, out string confinedProjCandidate) &&
                        PathBoundary.HasExtension(confinedProjCandidate, ".cs") &&
                        File.Exists(confinedProjCandidate))
                    {
                        return confinedProjCandidate;
                    }
                }
            }

            if (!PathBoundary.TryResolveConfinedPath(trimmedPath, canonicalRoot, out string confinedPath) ||
                !PathBoundary.HasExtension(confinedPath, ".cs"))
            {
                return null;
            }

            return confinedPath;
        }

        private static string? ResolveProjectDirectory(string? projectPath, string? root)
        {
            if (string.IsNullOrWhiteSpace(projectPath))
            {
                return null;
            }

            if (!PathBoundary.TryNormalizeProjectRoot(root, out string canonicalRoot))
            {
                return null;
            }

            if (!PathBoundary.TryResolveConfinedPath(projectPath, canonicalRoot, out string confinedProjectPath))
            {
                return null;
            }

            if (Directory.Exists(confinedProjectPath))
            {
                return confinedProjectPath;
            }

            string? dir = Path.GetDirectoryName(confinedProjectPath);
            if (string.IsNullOrEmpty(dir) ||
                !PathBoundary.TryResolveConfinedPath(dir, canonicalRoot, out string confinedDir))
            {
                return null;
            }

            return confinedDir;
        }

        private static string GetRelativePath(string relativeTo, string path)
        {
            try
            {
                return Path.GetRelativePath(relativeTo, path);
            }
            catch
            {
                return path;
            }
        }

        private static string? FindRepoRoot(string filePath, string? root)
        {
            try
            {
                if (!PathBoundary.TryNormalizeProjectRoot(root, out string canonicalRoot))
                {
                    return null;
                }

                string? dir = Path.GetDirectoryName(filePath);
                while (!string.IsNullOrEmpty(dir))
                {
                    if (!PathBoundary.TryResolveConfinedPath(dir, canonicalRoot, out string confinedDir))
                    {
                        break;
                    }

                    string gitPath = Path.Combine(confinedDir, ".git");
                    if (Directory.Exists(gitPath) || File.Exists(gitPath))
                    {
                        return confinedDir;
                    }

                    // Do not walk above projectRoot
                    if (PathBoundary.PathsEqual(confinedDir, canonicalRoot))
                    {
                        break;
                    }

                    dir = Directory.GetParent(confinedDir)?.FullName;
                }
            }
            catch
            {
                // Fallback to null
            }

            return null;
        }
    }
}
