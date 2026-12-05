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

            if (hasExplicitProjectRoot)
            {
                downstreamScanRoots.Add(canonicalRoot);
            }

            // Parse and group CS0535 diagnostics by (targetFilePath, ClassName)
            var parsedEntries = new List<(string TargetFilePath, string FileKey, string ClassName, string InterfaceName, string MemberName, string ExpectedParamTypes, DiagnosticSeverity Severity, string ProjectPath)>();

            foreach (var diag in diagnostics)
            {
                if (diag == null ||
                    (!diag.Code.Equals("CS0535", StringComparison.OrdinalIgnoreCase) &&
                     !diag.Code.Equals("CS0277", StringComparison.OrdinalIgnoreCase) &&
                     !diag.Code.Equals("CS0737", StringComparison.OrdinalIgnoreCase)))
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

                string fileKey = OperatingSystem.IsWindows() ? targetFilePath!.ToUpperInvariant() : targetFilePath!;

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

            var typeCountPerFile = groupedByFileAndType
                .GroupBy(g => g.Key.FileKey, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

            var scannedFileCache = new Dictionary<string, (string ContentWithoutBom, bool HasUtf8Bom, string Newline, ScannedSource Scanned)>(StringComparer.Ordinal);

            foreach (var group in groupedByFileAndType)
            {
                var first = group.First();
                string targetFilePath = first.TargetFilePath;
                string targetClassName = group.Key.ClassName;

                // Re-verify confinement and .cs extension immediately prior to reading file content
                if (!PathBoundary.HasExtension(targetFilePath, ".cs") ||
                    !PathBoundary.TryResolveConfinedPath(targetFilePath, canonicalRoot, out string verifiedTargetPath) ||
                    !PathBoundary.HasExtension(verifiedTargetPath, ".cs") ||
                    !File.Exists(verifiedTargetPath))
                {
                    continue;
                }

                patchedClasses.Add($"{verifiedTargetPath}|{targetClassName}");

                var memberInfos = new List<InterfaceMemberInfo>();
                var memberByIdentity = new Dictionary<string, InterfaceMemberInfo>(StringComparer.Ordinal);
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
                        string identityKey = CSharpSourceSanitizer.BuildMemberIdentityKey(member);
                        if (memberByIdentity.TryGetValue(identityKey, out var existingMember))
                        {
                            if (existingMember.IsProperty || existingMember.IsIndexer)
                            {
                                existingMember.HasGetter |= member.HasGetter;
                                existingMember.HasSetter |= member.HasSetter;
                                existingMember.HasInit |= member.HasInit;
                            }
                        }
                        else
                        {
                            memberByIdentity[identityKey] = member;
                            memberInfos.Add(member);
                        }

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

                if (!scannedFileCache.TryGetValue(group.Key.FileKey, out var cachedFile))
                {
                    var (readContent, _, readBom) = ReadFileWithEncoding(verifiedTargetPath);
                    string readNewline = DetectNewline(readContent);
                    var readScanned = CSharpLexer.Scan(readContent);
                    cachedFile = (readContent, readBom, readNewline, readScanned);
                    scannedFileCache[group.Key.FileKey] = cachedFile;
                }

                string contentWithoutBom = cachedFile.ContentWithoutBom;
                bool hasUtf8Bom = cachedFile.HasUtf8Bom;
                string newline = cachedFile.Newline;
                ScannedSource scannedClass = cachedFile.Scanned;

                bool omitVirtual = false;
                string searchScopeSource = scannedClass.CommentStripped;
                if (CSharpLexer.TryFindTypeScopeFromMasked(scannedClass.CommentsAndLiteralsMasked, targetClassName, out var targetScope))
                {
                    omitVirtual = targetScope.IsSealed || targetScope.IsStruct;
                    if (!string.IsNullOrWhiteSpace(targetClassName) && targetScope.CloseBraceIndex > targetScope.OpenBraceIndex)
                    {
                        searchScopeSource = searchScopeSource.Substring(
                            targetScope.OpenBraceIndex + 1,
                            targetScope.CloseBraceIndex - targetScope.OpenBraceIndex - 1);
                    }
                }

                var overloadCache = new Dictionary<string, List<List<(string Type, string Name, bool HasDefault, string DefaultValue)>>>(StringComparer.Ordinal);
                var memberEntries = new List<PatchMemberEntry>(memberInfos.Count);
                foreach (var member in memberInfos)
                {
                    string rawStub = GenerateMemberStubCore(member, omitVirtual, searchScopeSource, overloadCache).Trim('\r', '\n');
                    string normalizedStub = NormalizeNewlines(rawStub, newline);
                    string signature = BuildMemberSignature(member, omitVirtual);
                    string effectiveParamList = (member.IsProperty || member.IsEvent)
                        ? string.Empty
                        : EnsureNamedParameters(member.ParameterList);

                    memberEntries.Add(new PatchMemberEntry
                    {
                        MemberName = member.IsIndexer ? "this" : member.MemberName,
                        ReturnType = member.ReturnType,
                        ParameterList = effectiveParamList,
                        ParameterTypes = ExtractNormalizedParameterTypes(effectiveParamList),
                        IsProperty = member.IsProperty,
                        MemberSignature = signature,
                        GeneratedCode = normalizedStub
                    });
                }
                string stubsCode = string.Join(newline + newline, memberEntries.Select(m => m.GeneratedCode));
                string diffSourceContent = hasUtf8Bom ? "\uFEFF" + contentWithoutBom : contentWithoutBom;
                string interfaceSummary = string.Join(", ", distinctInterfaces);

                bool hasMultipleTypesInFile = typeCountPerFile.TryGetValue(group.Key.FileKey, out int count) && count > 1;
                string patchFileName = BuildUniquePatchFileName(verifiedTargetPath, targetClassName, hasMultipleTypesInFile, usedPatchFileNames);

                var patchCandidate = CreatePatchForFileCore(
                    verifiedTargetPath,
                    diffSourceContent,
                    hasUtf8Bom ? " " + scannedClass.CommentsAndLiteralsMasked : scannedClass.CommentsAndLiteralsMasked,
                    checkDiskBom: false,
                    stubsCode,
                    targetClassName,
                    interfaceSummary,
                    canonicalRoot,
                    memberEntries,
                    patchFileName);

                if (patchCandidate != null)
                {
                    patchCandidate.ResolvedErrorCount = resolvedDiagnosticCount;
                    candidates.Add(patchCandidate);
                }
            }

            // Discover uncompiled downstream classes implementing affected interfaces (e.g. MockDatabaseService in tests)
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
            List<PatchCandidate> candidates)
        {
            var interfaceMembersMap = new Dictionary<string, List<InterfaceMemberInfo>>(StringComparer.Ordinal);
            foreach (var kvp in affectedInterfaces)
            {
                string interfaceName = kvp.Key;
                var combined = new List<InterfaceMemberInfo>();
                var byKey = new Dictionary<string, InterfaceMemberInfo>(StringComparer.Ordinal);

                var requiredFromSource = _resolver.ResolveRequiredInterfaceMembers(
                    interfaceName,
                    kvp.Value.SampleContextFile,
                    kvp.Value.SearchRoot);

                foreach (var m in requiredFromSource)
                {
                    string key = CSharpSourceSanitizer.BuildMemberIdentityKey(m);
                    if (byKey.TryGetValue(key, out var existing))
                    {
                        if (existing.IsProperty || existing.IsIndexer)
                        {
                            existing.HasGetter |= m.HasGetter;
                            existing.HasSetter |= m.HasSetter;
                            existing.HasInit |= m.HasInit;
                        }
                    }
                    else
                    {
                        byKey[key] = m;
                        combined.Add(m);
                    }
                }

                foreach (var m in kvp.Value.DiagnosticMembers)
                {
                    string key = CSharpSourceSanitizer.BuildMemberIdentityKey(m);
                    if (byKey.TryGetValue(key, out var existing))
                    {
                        if (existing.IsProperty || existing.IsIndexer)
                        {
                            existing.HasGetter |= m.HasGetter;
                            existing.HasSetter |= m.HasSetter;
                            existing.HasInit |= m.HasInit;
                        }
                    }
                    else
                    {
                        byKey[key] = m;
                        combined.Add(m);
                    }
                }

                if (combined.Count > 0)
                {
                    interfaceMembersMap[interfaceName] = combined;
                }
            }

            if (interfaceMembersMap.Count == 0)
            {
                return;
            }

            foreach (string confinedCsFile in EnumerateSourceFiles(scanRoot, canonicalRoot))
            {
                string contentWithoutBom;
                bool hasUtf8Bom;
                try
                {
                    (contentWithoutBom, _, hasUtf8Bom) = ReadFileWithEncoding(confinedCsFile);
                }
                catch
                {
                    continue;
                }

                bool mentionsAnyInterface = false;
                foreach (string ifaceName in interfaceMembersMap.Keys)
                {
                    if (contentWithoutBom.Contains(ifaceName, StringComparison.Ordinal))
                    {
                        mentionsAnyInterface = true;
                        break;
                    }
                }

                if (!mentionsAnyInterface)
                {
                    continue;
                }

                string sanitized = CSharpLexer.MaskCommentsAndLiterals(contentWithoutBom, preserveQuoteDelimiters: false);
                var discoveredClasses = FindClassesImplementingInterfaces(contentWithoutBom, sanitized, interfaceMembersMap.Keys);

                foreach (var cls in discoveredClasses)
                {
                    if (!PathBoundary.IsValidTypeOrInterfaceName(cls.ClassName))
                    {
                        continue;
                    }

                    string classKey = $"{confinedCsFile}|{cls.ClassName}";
                    if (!patchedClasses.Add(classKey))
                    {
                        continue;
                    }

                    var existingClassDecls = ExtractClassMemberDeclarations(
                        cls.OriginalBody,
                        cls.SanitizedBody,
                        0,
                        cls.SanitizedBody.Length);

                    var missingMembers = new List<InterfaceMemberInfo>();
                    var missingByKey = new Dictionary<string, InterfaceMemberInfo>(StringComparer.Ordinal);
                    string primaryInterface = cls.ImplementedInterfaces[0];

                    foreach (string ifaceName in cls.ImplementedInterfaces)
                    {
                        if (!interfaceMembersMap.TryGetValue(ifaceName, out var reqMembers))
                        {
                            continue;
                        }

                        foreach (var req in reqMembers)
                        {
                            if (IsMemberImplementedInClass(req, existingClassDecls))
                            {
                                continue;
                            }

                            string key = CSharpSourceSanitizer.BuildMemberIdentityKey(req);
                            if (missingByKey.TryGetValue(key, out var existingMissing))
                            {
                                if (existingMissing.IsProperty || existingMissing.IsIndexer)
                                {
                                    existingMissing.HasGetter |= req.HasGetter;
                                    existingMissing.HasSetter |= req.HasSetter;
                                    existingMissing.HasInit |= req.HasInit;
                                }
                            }
                            else
                            {
                                primaryInterface = ifaceName;
                                missingByKey[key] = req;
                                missingMembers.Add(req);
                            }
                        }
                    }

                    if (missingMembers.Count == 0)
                    {
                        continue;
                    }

                    string newline = DetectNewline(contentWithoutBom);
                    bool omitVirtual = ShouldOmitVirtual(contentWithoutBom, cls.ClassName);
                    var memberEntries = new List<PatchMemberEntry>(missingMembers.Count);

                    foreach (var member in missingMembers)
                    {
                        string rawStub = GenerateMemberStub(member, contentWithoutBom, cls.ClassName).Trim('\r', '\n');
                        string normalizedStub = NormalizeNewlines(rawStub, newline);
                        string signature = BuildMemberSignature(member, omitVirtual);
                        string effectiveParamList = (member.IsProperty || member.IsEvent)
                            ? string.Empty
                            : EnsureNamedParameters(member.ParameterList);

                        memberEntries.Add(new PatchMemberEntry
                        {
                            MemberName = member.IsIndexer ? "this" : member.MemberName,
                            ReturnType = member.ReturnType,
                            ParameterList = effectiveParamList,
                            ParameterTypes = ExtractNormalizedParameterTypes(effectiveParamList),
                            IsProperty = member.IsProperty,
                            MemberSignature = signature,
                            GeneratedCode = normalizedStub
                        });
                    }

                    string stubsCode = string.Join(newline + newline, memberEntries.Select(m => m.GeneratedCode));
                    string diffSourceContent = hasUtf8Bom ? "\uFEFF" + contentWithoutBom : contentWithoutBom;
                    string patchFileName = BuildUniquePatchFileName(confinedCsFile, cls.ClassName, hasMultipleTypesInFile: false, usedPatchFileNames);

                    var patchCandidate = CreatePatchForFile(
                        confinedCsFile,
                        diffSourceContent,
                        stubsCode,
                        cls.ClassName,
                        primaryInterface,
                        canonicalRoot,
                        memberEntries,
                        patchFileName);

                    if (patchCandidate != null)
                    {
                        // Uncompiled downstream classes did not emit errors in the parsed log
                        patchCandidate.ResolvedErrorCount = 0;
                        candidates.Add(patchCandidate);
                    }
                }
            }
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

        private static List<(string ClassName, List<string> ImplementedInterfaces, string OriginalBody, string SanitizedBody)> FindClassesImplementingInterfaces(
            string original,
            string sanitized,
            IEnumerable<string> targetInterfaces)
        {
            var targetSet = new HashSet<string>(targetInterfaces, StringComparer.Ordinal);
            var results = new List<(string, List<string>, string, string)>();

            var classMatches = Regex.Matches(sanitized, @"\bclass\s+(?<name>@?[A-Za-z_][A-Za-z0-9_]*)");
            foreach (Match match in classMatches)
            {
                // Ignore generic constraints such as 'where T : class'
                int prev = match.Index - 1;
                while (prev >= 0 && char.IsWhiteSpace(sanitized[prev])) prev--;
                if (prev >= 0 && sanitized[prev] == ':')
                {
                    continue;
                }

                string className = match.Groups["name"].Value.TrimStart('@');
                int cursor = match.Index + match.Length;

                // Skip optional generic type parameters <...>
                while (cursor < sanitized.Length && char.IsWhiteSpace(sanitized[cursor])) cursor++;
                if (cursor < sanitized.Length && sanitized[cursor] == '<')
                {
                    int angleDepth = 1;
                    cursor++;
                    while (cursor < sanitized.Length && angleDepth > 0)
                    {
                        if (sanitized[cursor] == '<') angleDepth++;
                        else if (sanitized[cursor] == '>') angleDepth--;
                        cursor++;
                    }
                }

                // Skip optional C# 12 primary constructor parameter list (...)
                while (cursor < sanitized.Length && char.IsWhiteSpace(sanitized[cursor])) cursor++;
                if (cursor < sanitized.Length && sanitized[cursor] == '(')
                {
                    int closeParen = CSharpSourceSanitizer.FindMatchingParen(sanitized, cursor);
                    if (closeParen < 0) continue;
                    cursor = closeParen + 1;
                }

                while (cursor < sanitized.Length && char.IsWhiteSpace(sanitized[cursor])) cursor++;
                if (cursor >= sanitized.Length || sanitized[cursor] != ':')
                {
                    continue;
                }

                int colonIdx = cursor;
                // Locate opening '{' of class body (outside <...>)
                int openBrace = -1;
                int depthAngle = 0;
                for (int i = colonIdx + 1; i < sanitized.Length; i++)
                {
                    if (sanitized[i] == '<') depthAngle++;
                    else if (sanitized[i] == '>' && depthAngle > 0) depthAngle--;
                    else if (sanitized[i] == '{' && depthAngle == 0)
                    {
                        openBrace = i;
                        break;
                    }
                    else if (sanitized[i] == ';' && depthAngle == 0)
                    {
                        break;
                    }
                }

                if (openBrace < 0)
                {
                    continue;
                }

                string baseClause = sanitized.Substring(colonIdx + 1, openBrace - colonIdx - 1);
                var whereMatch = Regex.Match(baseClause, @"\bwhere\b");
                if (whereMatch.Success)
                {
                    baseClause = baseClause.Substring(0, whereMatch.Index);
                }

                var matchedInterfaces = new List<string>();
                foreach (string rawBaseType in SplitBaseTypes(baseClause))
                {
                    string cleanBase = Regex.Replace(rawBaseType.Trim(), @"\s+", "");
                    cleanBase = cleanBase.Replace("global::", "");
                    int lt = cleanBase.IndexOf('<');
                    string outerPart = lt >= 0 ? cleanBase.Substring(0, lt) : cleanBase;
                    string genericSuffix = lt >= 0 ? cleanBase.Substring(lt) : string.Empty;
                    int lastDot = outerPart.LastIndexOf('.');
                    if (lastDot >= 0)
                    {
                        outerPart = outerPart.Substring(lastDot + 1);
                    }
                    string unqualifiedBase = outerPart + genericSuffix;

                    foreach (string targetKey in targetSet)
                    {
                        string compactTarget = Regex.Replace(targetKey, @"\s+", "").Replace("global::", "");
                        if (compactTarget.Equals(cleanBase, StringComparison.Ordinal) ||
                            compactTarget.Equals(unqualifiedBase, StringComparison.Ordinal) ||
                            compactTarget.EndsWith("." + cleanBase, StringComparison.Ordinal))
                        {
                            if (!matchedInterfaces.Contains(targetKey))
                            {
                                matchedInterfaces.Add(targetKey);
                            }
                        }
                    }
                }

                if (matchedInterfaces.Count == 0)
                {
                    continue;
                }

                int closeBrace = CSharpLexer.FindMatchingBrace(sanitized, openBrace);
                if (closeBrace < 0)
                {
                    continue;
                }

                string origBody = original.Substring(openBrace + 1, closeBrace - openBrace - 1);
                string sanBody = sanitized.Substring(openBrace + 1, closeBrace - openBrace - 1);
                results.Add((className, matchedInterfaces, origBody, sanBody));
            }

            return results;
        }

        private static List<string> SplitBaseTypes(string baseClause)
        {
            var list = new List<string>();
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            int start = 0;
            for (int i = 0; i < baseClause.Length; i++)
            {
                char c = baseClause[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == ',' && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    list.Add(baseClause.Substring(start, i - start));
                    start = i + 1;
                }
            }
            if (start < baseClause.Length)
            {
                list.Add(baseClause.Substring(start));
            }
            return list;
        }

        private static bool IsMemberImplementedInClass(
            InterfaceMemberInfo required,
            List<ClassMemberDeclaration> existingDecls)
        {
            string cleanReqName = required.MemberName.TrimStart('@');
            if (required.IsEvent)
            {
                return existingDecls.Any(d =>
                    d.Kind == MemberDeclarationKind.Event &&
                    d.IsPublicOrExplicit &&
                    d.MemberName.Equals(cleanReqName, StringComparison.Ordinal));
            }

            if (required.IsIndexer)
            {
                var reqTypes = ExtractNormalizedParameterTypes(required.ParameterList);
                foreach (var decl in existingDecls)
                {
                    if (decl.Kind != MemberDeclarationKind.Indexer ||
                        !ParamTypeListsEqual(reqTypes, decl.NormalizedParamTypes))
                    {
                        continue;
                    }

                    return IsAccessorRequirementSatisfied(decl, required.HasGetter, required.HasSetter, required.HasInit);
                }
                return false;
            }

            if (required.IsProperty)
            {
                foreach (var decl in existingDecls)
                {
                    if (decl.Kind != MemberDeclarationKind.Property ||
                        !decl.MemberName.Equals(cleanReqName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    return IsAccessorRequirementSatisfied(decl, required.HasGetter, required.HasSetter, required.HasInit);
                }
                return false;
            }

            string expectedMethodName = BuildComparableMethodName(required.MemberName);
            var reqMethodParams = ExtractNormalizedParameterTypes(required.ParameterList);
            foreach (var decl in existingDecls)
            {
                if (decl.Kind == MemberDeclarationKind.Method &&
                    decl.IsPublicOrExplicit &&
                    decl.MemberName.Equals(expectedMethodName, StringComparison.Ordinal) &&
                    ParamTypeListsEqual(reqMethodParams, decl.NormalizedParamTypes))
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
            if (CSharpLexer.TryFindTypeScope(classSource, targetClassName, out var scope))
            {
                return scope.IsSealed || scope.IsStruct;
            }

            return false;
        }

        public string GenerateMemberStub(InterfaceMemberInfo member, string classSource, string? targetClassName = null)
        {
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

        private static string BuildMemberSignature(InterfaceMemberInfo member, bool omitVirtual = false)
        {
            string modifierPrefix = omitVirtual ? "public" : "public virtual";
            if (member.IsEvent)
            {
                return $"{modifierPrefix} event {member.ReturnType} {member.MemberName}";
            }
            if (member.IsIndexer)
            {
                string idxParams = EnsureNamedParameters(member.ParameterList);
                return $"{modifierPrefix} {member.ReturnType} this[{idxParams}]";
            }
            if (member.IsProperty)
            {
                return $"{modifierPrefix} {member.ReturnType} {member.MemberName}";
            }
            string methodParams = EnsureNamedParameters(member.ParameterList);
            return $"{modifierPrefix} {member.ReturnType} {member.MemberName}({methodParams})";
        }

        internal static string EnsureNamedParameters(string? paramList)
        {
            if (string.IsNullOrWhiteSpace(paramList))
            {
                return string.Empty;
            }

            var parts = SplitTopLevelParameters(paramList!);
            if (parts.Count == 0)
            {
                return string.Empty;
            }

            var rebuilt = new List<string>(parts.Count);
            int pIndex = 1;
            foreach (string rawPart in parts)
            {
                string withoutDefault = StripTopLevelDefaultValue(rawPart, out bool hasDefault, out string defaultVal);
                string extractedType = InterfaceDefinitionResolver.ExtractParameterType(withoutDefault);
                // Check whether withoutDefault already has a parameter identifier after extractedType
                bool hasName = false;
                if (!string.IsNullOrEmpty(extractedType) && withoutDefault.Length > extractedType.Length)
                {
                    int idx = withoutDefault.LastIndexOf(extractedType, StringComparison.Ordinal);
                    if (idx >= 0)
                    {
                        string afterType = withoutDefault.Substring(idx + extractedType.Length).Trim();
                        if (!string.IsNullOrEmpty(afterType) && PathBoundary.IsValidCSharpIdentifier(afterType))
                        {
                            hasName = true;
                        }
                    }
                }

                if (hasName)
                {
                    rebuilt.Add(rawPart.Trim());
                }
                else
                {
                    string generatedName = $"param{pIndex++}";
                    string paramCore = $"{withoutDefault.Trim()} {generatedName}";
                    rebuilt.Add(hasDefault ? $"{paramCore} = {defaultVal}" : paramCore);
                }
            }

            return string.Join(", ", rebuilt);
        }

        private string GenerateMemberStubCore(
            InterfaceMemberInfo member,
            bool omitVirtual,
            string searchScopeSource,
            Dictionary<string, List<List<(string Type, string Name, bool HasDefault, string DefaultValue)>>>? overloadCache)
        {
            var sb = new StringBuilder();
            string modifierPrefix = omitVirtual ? "public" : "public virtual";

            if (member.IsEvent)
            {
                sb.AppendLine($"        {modifierPrefix} event {member.ReturnType} {member.MemberName}");
                sb.AppendLine("        {");
                sb.AppendLine("            add => throw new NotImplementedException();");
                sb.AppendLine("            remove => throw new NotImplementedException();");
                sb.AppendLine("        }");
                return sb.ToString();
            }

            if (member.IsIndexer)
            {
                string idxParams = EnsureNamedParameters(member.ParameterList);
                sb.AppendLine($"        {modifierPrefix} {member.ReturnType} this[{idxParams}]");
                sb.AppendLine("        {");
                bool emittedAny = false;
                if (member.HasGetter)
                {
                    sb.AppendLine("            get => throw new NotImplementedException();");
                    emittedAny = true;
                }
                if (member.HasSetter)
                {
                    sb.AppendLine("            set => throw new NotImplementedException();");
                    emittedAny = true;
                }
                else if (member.HasInit)
                {
                    sb.AppendLine("            init => throw new NotImplementedException();");
                    emittedAny = true;
                }
                if (!emittedAny)
                {
                    sb.AppendLine("            get => throw new NotImplementedException();");
                }
                sb.AppendLine("        }");
                return sb.ToString();
            }

            if (member.IsProperty)
            {
                sb.AppendLine($"        {modifierPrefix} {member.ReturnType} {member.MemberName}");
                sb.AppendLine("        {");
                bool emittedAny = false;
                if (member.HasGetter)
                {
                    sb.AppendLine("            get => throw new NotImplementedException();");
                    emittedAny = true;
                }
                if (member.HasSetter)
                {
                    sb.AppendLine("            set => throw new NotImplementedException();");
                    emittedAny = true;
                }
                else if (member.HasInit)
                {
                    sb.AppendLine("            init => throw new NotImplementedException();");
                    emittedAny = true;
                }
                if (!emittedAny)
                {
                    sb.AppendLine("            get => throw new NotImplementedException();");
                }
                sb.AppendLine("        }");
                return sb.ToString();
            }

            string methodParams = EnsureNamedParameters(member.ParameterList);
            var effectiveMember = methodParams == member.ParameterList
                ? member
                : new InterfaceMemberInfo
                {
                    MemberName = member.MemberName,
                    ReturnType = member.ReturnType,
                    ParameterList = methodParams,
                    IsProperty = false
                };

            // Check if target class has an existing overload of the same method
            string? delegationCall = FindDelegationCall(effectiveMember, searchScopeSource, overloadCache);

            sb.AppendLine($"        {modifierPrefix} {member.ReturnType} {member.MemberName}({methodParams})");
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

                int end = clean.Length - 1;
                int idStart = end;
                while (idStart >= 0 && (char.IsLetterOrDigit(clean[idStart]) || clean[idStart] == '_' || clean[idStart] == '@'))
                {
                    idStart--;
                }

                if (idStart >= 0 && idStart < end)
                {
                    string rawType = clean.Substring(0, idStart + 1);
                    string name = clean.Substring(idStart + 1).Trim();
                    string type = CollapseWhitespace(rawType);
                    if (!string.IsNullOrEmpty(type) && !string.IsNullOrEmpty(name))
                    {
                        result.Add((type, name, hasDefault, defVal));
                    }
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

            string newContent = ComputePatchedClassContent(
                effectiveOriginal,
                effectiveMasked,
                className,
                resolvedMembers,
                normalizedStubs,
                insertPos,
                newline);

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
            return source.Insert(insertPos, newline + normalizedStubs + newline);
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
            return FindClassInsertionPointFromMasked(source, scanned.CommentsAndLiteralsMasked, trimmedClassName);
        }

        internal static int FindClassInsertionPointFromMasked(string source, string masked, string? className)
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

            if (CSharpLexer.TryFindTypeScopeFromMasked(masked, trimmedClassName, out var scope))
            {
                return ResolveScopeInsertionPoint(source, scope);
            }

            return -1;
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

            string masked = CSharpLexer.MaskCommentsAndLiterals(generatedCode, preserveQuoteDelimiters: false);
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
                        ? BuildEntryFromHeaderAndBlock(CSharpLexer.MaskCommentsAndLiterals(fallbackSignature!, preserveQuoteDelimiters: false), trimmed)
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
                    var parsedSig = TryParseMemberHeader(CSharpLexer.MaskCommentsAndLiterals(fallbackSignature!, preserveQuoteDelimiters: false));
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
            var parsed = TryParseMemberHeader(CSharpLexer.MaskCommentsAndLiterals(signature, preserveQuoteDelimiters: false));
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

        internal enum MemberDeclarationKind
        {
            Method,
            Property,
            Indexer,
            Event
        }

        internal sealed class ClassMemberDeclaration
        {
            public MemberDeclarationKind Kind { get; init; }
            public string MemberName { get; init; } = string.Empty;
            public string ReturnType { get; init; } = string.Empty;
            public string RawParamList { get; init; } = string.Empty;
            public List<string> NormalizedParamTypes { get; init; } = new List<string>();
            public bool IsPublicOrExplicit { get; init; }
            public bool IsExplicitInterfaceImpl { get; init; }
            public bool HasPublicGet { get; init; }
            public bool HasPublicSet { get; init; }
            public bool HasPublicInit { get; init; }
            public bool HasAnyGet { get; init; }
            public bool HasAnySet { get; init; }
            public bool HasAnyInit { get; init; }
            public bool IsAutoAccessorBlock { get; init; }
            public bool IsExpressionBodied { get; init; }
            public int HeaderTokensStart { get; init; }
            public int OpenBraceIndex { get; init; } = -1;
            public int CloseBraceIndex { get; init; } = -1;
            public int ArrowIndex { get; init; } = -1;
            public int SemicolonIndex { get; init; } = -1;
        }

        internal static bool IsEventMemberEntry(PatchMemberEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(entry.MemberSignature) &&
                Regex.IsMatch(entry.MemberSignature, @"\bevent\b"))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(entry.GeneratedCode))
            {
                string masked = CSharpLexer.MaskCommentsAndLiterals(entry.GeneratedCode, preserveQuoteDelimiters: false);
                string stripped = StripLeadingAttributes(masked).TrimStart();
                int brace = stripped.IndexOf('{');
                int semi = stripped.IndexOf(';');
                int headerLen = brace >= 0 ? brace : (semi >= 0 ? semi : stripped.Length);
                string header = stripped.Substring(0, headerLen);
                return Regex.IsMatch(header, @"\bevent\b");
            }

            return false;
        }

        internal static bool IsIndexerMemberEntry(PatchMemberEntry entry)
        {
            if (entry.MemberName.Equals("this", StringComparison.Ordinal) ||
                entry.MemberName.StartsWith("this[", StringComparison.Ordinal))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(entry.MemberSignature) &&
                Regex.IsMatch(entry.MemberSignature, @"\bthis\s*\["))
            {
                return true;
            }

            return false;
        }

        internal static (bool ReqGet, bool ReqSet, bool ReqInit, bool HasExplicitAccessors) GetRequiredStubAccessors(PatchMemberEntry entry)
        {
            if (string.IsNullOrWhiteSpace(entry.GeneratedCode))
            {
                return (false, false, false, false);
            }

            string masked = CSharpLexer.MaskCommentsAndLiterals(entry.GeneratedCode, preserveQuoteDelimiters: false);
            int openBrace = masked.IndexOf('{');
            int closeBrace = openBrace >= 0 ? CSharpLexer.FindMatchingBrace(masked, openBrace) : -1;
            if (openBrace >= 0 && closeBrace > openBrace)
            {
                string body = masked.Substring(openBrace + 1, closeBrace - openBrace - 1);
                AnalyzeClassPropertyAccessors(
                    body,
                    headerPublicOrExplicit: true,
                    out bool pubGet,
                    out bool pubSet,
                    out bool pubInit,
                    out _,
                    out _,
                    out _,
                    out _);
                return (pubGet, pubSet, pubInit, pubGet || pubSet || pubInit);
            }

            int arrow = FindArrowOutsideParens(masked);
            if (arrow >= 0)
            {
                return (true, false, false, true);
            }

            return (false, false, false, false);
        }

        internal static bool IsAccessorRequirementSatisfied(
            ClassMemberDeclaration existing,
            bool reqGet,
            bool reqSet,
            bool reqInit)
        {
            if (!existing.IsPublicOrExplicit)
            {
                return false;
            }

            if (reqGet && !existing.HasPublicGet)
            {
                return false;
            }

            if (reqSet && !existing.HasPublicSet)
            {
                return false;
            }

            if (reqInit && !reqSet && !existing.HasPublicInit)
            {
                return false;
            }

            return true;
        }

        internal static bool ParamTypeListsEqual(IReadOnlyList<string> a, IReadOnlyList<string> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (!a[i].Equals(b[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        internal static string BuildComparableMethodName(string rawMemberName)
        {
            string trimmed = rawMemberName.Trim();
            int lt = trimmed.IndexOf('<');
            int gt = trimmed.LastIndexOf('>');
            if (lt > 0 && gt > lt)
            {
                string baseName = ExtractUnqualifiedMemberName(trimmed.Substring(0, lt)).TrimStart('@');
                int arity = SplitTopLevelParameters(trimmed.Substring(lt + 1, gt - lt - 1)).Count;
                return $"{baseName}`{arity}";
            }

            return ExtractUnqualifiedMemberName(trimmed).TrimStart('@');
        }

        private static string ComputePatchedClassContent(
            string source,
            string? preScannedMasked,
            string className,
            IReadOnlyList<PatchMemberEntry> members,
            string fallbackNormalizedStubs,
            int insertPos,
            string newline)
        {
            string masked = preScannedMasked ?? CSharpLexer.MaskCommentsAndLiterals(source, preserveQuoteDelimiters: false);
            if (!CSharpLexer.TryFindTypeScopeFromMasked(masked, className.Trim(), out var scope) ||
                scope.CloseBraceIndex <= scope.OpenBraceIndex)
            {
                return SpliceCodeAtInsertionPoint(source, insertPos, fallbackNormalizedStubs, newline);
            }

            var existingDecls = ExtractClassMemberDeclarations(
                source,
                masked,
                scope.OpenBraceIndex + 1,
                scope.CloseBraceIndex);

            var replacementsByDeclStart = new Dictionary<int, (ClassMemberDeclaration Decl, bool ReqGet, bool ReqSet, bool ReqInit)>();
            var newMemberStubs = new List<string>();

            foreach (var entry in members)
            {
                if ((entry.IsProperty || IsIndexerMemberEntry(entry)) &&
                    TryFindMatchingIncompletePropertyOrIndexer(entry, existingDecls, out var matchedDecl, out bool rGet, out bool rSet, out bool rInit))
                {
                    if (replacementsByDeclStart.TryGetValue(matchedDecl.HeaderTokensStart, out var prev))
                    {
                        replacementsByDeclStart[matchedDecl.HeaderTokensStart] = (
                            matchedDecl,
                            prev.ReqGet || rGet,
                            prev.ReqSet || rSet,
                            prev.ReqInit || rInit);
                    }
                    else
                    {
                        replacementsByDeclStart[matchedDecl.HeaderTokensStart] = (matchedDecl, rGet, rSet, rInit);
                    }
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(entry.GeneratedCode))
                {
                    newMemberStubs.Add(NormalizeNewlines(entry.GeneratedCode.Trim('\r', '\n'), newline));
                }
            }

            if (replacementsByDeclStart.Count == 0)
            {
                return SpliceCodeAtInsertionPoint(source, insertPos, fallbackNormalizedStubs, newline);
            }

            var splices = new List<(int StartPos, int ReplaceLength, string ReplacementText)>();
            foreach (var item in replacementsByDeclStart.Values)
            {
                if (TryBuildAugmentedMemberReplacement(
                    source,
                    masked,
                    item.Decl,
                    item.ReqGet,
                    item.ReqSet,
                    item.ReqInit,
                    newline,
                    out int repStart,
                    out int repLen,
                    out string repText))
                {
                    splices.Add((repStart, repLen, repText));
                }
            }

            if (newMemberStubs.Count > 0)
            {
                string combinedNew = string.Join(newline + newline, newMemberStubs);
                splices.Add((insertPos, 0, newline + combinedNew + newline));
            }

            if (splices.Count == 0)
            {
                return source;
            }

            splices.Sort(static (a, b) => b.StartPos.CompareTo(a.StartPos));
            return ApplySplicesDescending(source, splices);
        }

        internal static bool TryFindMatchingIncompletePropertyOrIndexer(
            PatchMemberEntry entry,
            IReadOnlyList<ClassMemberDeclaration> existingDecls,
            out ClassMemberDeclaration matchedDecl,
            out bool reqGet,
            out bool reqSet,
            out bool reqInit)
        {
            matchedDecl = null!;
            var (g, s, ini, hasExplicit) = GetRequiredStubAccessors(entry);
            reqGet = g;
            reqSet = s;
            reqInit = ini;

            if (!hasExplicit)
            {
                return false;
            }

            if (IsIndexerMemberEntry(entry))
            {
                var expectedParams = entry.ParameterTypes != null && entry.ParameterTypes.Count > 0
                    ? entry.ParameterTypes
                    : ExtractNormalizedParameterTypes(entry.ParameterList);

                foreach (var decl in existingDecls)
                {
                    if (decl.Kind == MemberDeclarationKind.Indexer &&
                        ParamTypeListsEqual(expectedParams, decl.NormalizedParamTypes))
                    {
                        if (!IsAccessorRequirementSatisfied(decl, reqGet, reqSet, reqInit))
                        {
                            matchedDecl = decl;
                            return true;
                        }
                        return false;
                    }
                }
                return false;
            }

            if (entry.IsProperty && !string.IsNullOrWhiteSpace(entry.MemberName))
            {
                string cleanName = entry.MemberName.TrimStart('@');
                foreach (var decl in existingDecls)
                {
                    if (decl.Kind == MemberDeclarationKind.Property &&
                        decl.MemberName.Equals(cleanName, StringComparison.Ordinal))
                    {
                        if (!IsAccessorRequirementSatisfied(decl, reqGet, reqSet, reqInit))
                        {
                            matchedDecl = decl;
                            return true;
                        }
                        return false;
                    }
                }
            }

            return false;
        }

        internal static bool TryBuildAugmentedMemberReplacement(
            string source,
            string masked,
            ClassMemberDeclaration decl,
            bool reqGet,
            bool reqSet,
            bool reqInit,
            string newline,
            out int replaceStart,
            out int replaceLength,
            out string replacementText)
        {
            replaceStart = decl.HeaderTokensStart;
            replaceLength = 0;
            replacementText = string.Empty;

            string indent = DetectLineIndentation(source, decl.HeaderTokensStart);

            // Form 1: Auto-property '{ get; }' / '{ get; private set; }'
            if (!decl.IsExpressionBodied &&
                decl.Kind == MemberDeclarationKind.Property &&
                decl.IsAutoAccessorBlock &&
                decl.OpenBraceIndex > decl.HeaderTokensStart &&
                decl.CloseBraceIndex > decl.OpenBraceIndex)
            {
                string rawHeader = source.Substring(decl.HeaderTokensStart, decl.OpenBraceIndex - decl.HeaderTokensStart).TrimEnd();
                string updatedHeader = EnsurePublicHeaderVisibility(rawHeader, decl.IsExplicitInterfaceImpl);

                bool emitGet = decl.HasAnyGet || reqGet;
                bool emitSet = reqSet || (decl.HasAnySet && !reqInit);
                bool emitInit = !emitSet && (decl.HasAnyInit || reqInit);

                var accessors = new List<string>(3);
                if (emitGet) accessors.Add("get;");
                if (emitSet) accessors.Add("set;");
                if (emitInit) accessors.Add("init;");

                replaceStart = decl.HeaderTokensStart;
                replaceLength = decl.CloseBraceIndex - decl.HeaderTokensStart + 1;
                replacementText = $"{updatedHeader} {{ {string.Join(" ", accessors)} }}";
                return true;
            }

            // Form 2: Body-accessor property or indexer '{ get => _x; }' / '{ get { return _x; } }'
            if (!decl.IsExpressionBodied &&
                decl.OpenBraceIndex > decl.HeaderTokensStart &&
                decl.CloseBraceIndex > decl.OpenBraceIndex)
            {
                string rawHeader = source.Substring(decl.HeaderTokensStart, decl.OpenBraceIndex - decl.HeaderTokensStart).TrimEnd();
                string updatedHeader = EnsurePublicHeaderVisibility(rawHeader, decl.IsExplicitInterfaceImpl);
                string wsBeforeBrace = source.Substring(
                    decl.HeaderTokensStart + rawHeader.Length,
                    decl.OpenBraceIndex - (decl.HeaderTokensStart + rawHeader.Length));

                string innerOriginal = source.Substring(decl.OpenBraceIndex + 1, decl.CloseBraceIndex - decl.OpenBraceIndex - 1);
                string innerMasked = masked.Substring(decl.OpenBraceIndex + 1, decl.CloseBraceIndex - decl.OpenBraceIndex - 1);

                string upgradedInner = UpgradeRestrictiveAccessorVisibility(innerOriginal, innerMasked, reqGet, reqSet, reqInit);

                var missingLines = new List<string>();
                if (reqGet && !decl.HasAnyGet)
                {
                    missingLines.Add("get => throw new NotImplementedException();");
                }
                if (reqSet && !decl.HasAnySet)
                {
                    missingLines.Add("set => throw new NotImplementedException();");
                }
                else if (reqInit && !reqSet && !decl.HasAnyInit && !decl.HasAnySet)
                {
                    missingLines.Add("init => throw new NotImplementedException();");
                }

                bool isMultiLine = innerOriginal.IndexOfAny(new[] { '\r', '\n' }) >= 0;
                string newBlock;
                if (missingLines.Count == 0)
                {
                    newBlock = "{" + upgradedInner + "}";
                }
                else if (isMultiLine)
                {
                    string trimmedInner = upgradedInner.TrimEnd();
                    string accIndent = indent + "    ";
                    var sb = new StringBuilder();
                    sb.Append('{');
                    sb.Append(trimmedInner);
                    foreach (string line in missingLines)
                    {
                        sb.Append(newline).Append(accIndent).Append(line);
                    }
                    sb.Append(newline).Append(indent).Append('}');
                    newBlock = sb.ToString();
                }
                else
                {
                    string trimmedInner = upgradedInner.Trim();
                    string joinedMissing = string.Join(" ", missingLines);
                    string combinedInner = string.IsNullOrEmpty(trimmedInner)
                        ? joinedMissing
                        : $"{trimmedInner} {joinedMissing}";
                    newBlock = $"{{ {combinedInner} }}";
                }

                replaceStart = decl.HeaderTokensStart;
                replaceLength = decl.CloseBraceIndex - decl.HeaderTokensStart + 1;
                replacementText = updatedHeader + (wsBeforeBrace.Length > 0 ? wsBeforeBrace : " ") + newBlock;
                return true;
            }

            // Form 3: Expression-bodied property or indexer 'public T Name => _name;'
            if (decl.IsExpressionBodied &&
                decl.ArrowIndex > decl.HeaderTokensStart &&
                decl.SemicolonIndex > decl.ArrowIndex)
            {
                string rawHeader = source.Substring(decl.HeaderTokensStart, decl.ArrowIndex - decl.HeaderTokensStart).TrimEnd();
                string updatedHeader = EnsurePublicHeaderVisibility(rawHeader, decl.IsExplicitInterfaceImpl);
                string expr = source.Substring(decl.ArrowIndex + 2, decl.SemicolonIndex - (decl.ArrowIndex + 2)).Trim();

                string accIndent = indent + "    ";
                var sb = new StringBuilder();
                sb.Append(updatedHeader).Append(newline);
                sb.Append(indent).Append('{').Append(newline);
                sb.Append(accIndent).Append("get => ").Append(expr).Append(';').Append(newline);
                if (reqSet)
                {
                    sb.Append(accIndent).Append("set => throw new NotImplementedException();").Append(newline);
                }
                else if (reqInit)
                {
                    sb.Append(accIndent).Append("init => throw new NotImplementedException();").Append(newline);
                }
                sb.Append(indent).Append('}');

                replaceStart = decl.HeaderTokensStart;
                replaceLength = decl.SemicolonIndex - decl.HeaderTokensStart + 1;
                replacementText = sb.ToString();
                return true;
            }

            return false;
        }

        private static string DetectLineIndentation(string source, int pos)
        {
            int lineStart = pos;
            while (lineStart > 0 && source[lineStart - 1] != '\n' && source[lineStart - 1] != '\r')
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

        private static string EnsurePublicHeaderVisibility(string rawHeader, bool isExplicitInterfaceImpl)
        {
            if (isExplicitInterfaceImpl)
            {
                return rawHeader;
            }

            string masked = CSharpLexer.MaskCommentsAndLiterals(rawHeader, preserveQuoteDelimiters: false);
            int attrEnd = CSharpSourceSanitizer.StripLeadingAttributes(masked, 0, masked.Length);
            string afterAttrMasked = masked.Substring(attrEnd);
            if (Regex.IsMatch(afterAttrMasked, @"\bpublic\b"))
            {
                return rawHeader;
            }

            // Replace leading private/protected/internal modifier with public, or prepend public
            string prefixAttrs = rawHeader.Substring(0, attrEnd);
            string remainder = rawHeader.Substring(attrEnd);
            string cleanedRemainder = Regex.Replace(
                remainder,
                @"^(\s*)(?:private\s+protected|protected\s+internal|private|protected|internal)\b\s*",
                "$1");
            int leadingWs = 0;
            while (leadingWs < cleanedRemainder.Length && char.IsWhiteSpace(cleanedRemainder[leadingWs]))
            {
                leadingWs++;
            }

            return prefixAttrs +
                   cleanedRemainder.Substring(0, leadingWs) +
                   "public " +
                   cleanedRemainder.Substring(leadingWs);
        }

        private static string UpgradeRestrictiveAccessorVisibility(
            string innerOriginal,
            string innerMasked,
            bool reqGet,
            bool reqSet,
            bool reqInit)
        {
            string result = innerOriginal;
            if (reqGet)
            {
                result = Regex.Replace(result, @"\b(?:private\s+protected|protected\s+internal|private|protected|internal)\s+(?=get\b)", "");
            }
            if (reqSet)
            {
                result = Regex.Replace(result, @"\b(?:private\s+protected|protected\s+internal|private|protected|internal)\s+(?=set\b)", "");
            }
            if (reqInit && !reqSet)
            {
                result = Regex.Replace(result, @"\b(?:private\s+protected|protected\s+internal|private|protected|internal)\s+(?=init\b)", "");
            }
            return result;
        }

        internal static string ApplySplicesDescending(
            string source,
            List<(int StartPos, int ReplaceLength, string ReplacementText)> descendingSplices)
        {
            if (descendingSplices.Count == 0)
            {
                return source;
            }

            if (descendingSplices.Count == 1)
            {
                var single = descendingSplices[0];
                if (single.ReplaceLength == 0)
                {
                    return source.Insert(single.StartPos, single.ReplacementText);
                }

                return string.Concat(
                    source.AsSpan(0, single.StartPos),
                    single.ReplacementText.AsSpan(),
                    source.AsSpan(single.StartPos + single.ReplaceLength));
            }

            int netDelta = 0;
            foreach (var sp in descendingSplices)
            {
                netDelta += sp.ReplacementText.Length - sp.ReplaceLength;
            }

            int finalLength = checked(source.Length + netDelta);
            return string.Create(finalLength, (Source: source, Splices: descendingSplices), static (dest, state) =>
            {
                ReadOnlySpan<char> src = state.Source.AsSpan();
                int writePos = dest.Length;
                int readEnd = src.Length;

                foreach (var splice in state.Splices)
                {
                    int spliceEnd = splice.StartPos + splice.ReplaceLength;
                    int tailLen = readEnd - spliceEnd;
                    if (tailLen > 0)
                    {
                        writePos -= tailLen;
                        src.Slice(spliceEnd, tailLen).CopyTo(dest.Slice(writePos, tailLen));
                    }

                    ReadOnlySpan<char> rep = splice.ReplacementText.AsSpan();
                    writePos -= rep.Length;
                    rep.CopyTo(dest.Slice(writePos, rep.Length));

                    readEnd = splice.StartPos;
                }

                if (readEnd > 0)
                {
                    src.Slice(0, readEnd).CopyTo(dest.Slice(0, readEnd));
                }
            });
        }

        internal static List<ClassMemberDeclaration> ExtractClassMemberDeclarations(
            string source,
            string masked,
            int bodyStart,
            int bodyEnd)
        {
            var declarations = new List<ClassMemberDeclaration>();
            if (bodyStart < 0 || bodyEnd <= bodyStart || bodyEnd > masked.Length || bodyEnd > source.Length)
            {
                return declarations;
            }

            int headerStart = bodyStart;
            int parenDepth = 0;
            int bracketDepth = 0;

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
                else if (parenDepth == 0 && c == '[')
                {
                    bracketDepth++;
                }
                else if (parenDepth == 0 && c == ']' && bracketDepth > 0)
                {
                    bracketDepth--;
                }
                else if (parenDepth == 0 && bracketDepth == 0 && c == '=' && i + 1 < bodyEnd && masked[i + 1] == '>')
                {
                    int arrowIdx = i;
                    int tokStart = SkipWhitespaceIndex(masked, headerStart, arrowIdx);
                    string headerMasked = masked.Substring(tokStart, arrowIdx - tokStart);

                    i += 2;
                    int exprBraceDepth = 0;
                    int exprParenDepth = 0;
                    int exprBracketDepth = 0;
                    while (i < bodyEnd)
                    {
                        char ec = masked[i];
                        if (ec == '{') exprBraceDepth++;
                        else if (ec == '}' && exprBraceDepth > 0) exprBraceDepth--;
                        else if (ec == '(') exprParenDepth++;
                        else if (ec == ')' && exprParenDepth > 0) exprParenDepth--;
                        else if (ec == '[') exprBracketDepth++;
                        else if (ec == ']' && exprBracketDepth > 0) exprBracketDepth--;
                        else if (ec == ';' && exprBraceDepth == 0 && exprParenDepth == 0 && exprBracketDepth == 0)
                        {
                            break;
                        }
                        i++;
                    }

                    int semiIdx = i < bodyEnd ? i : bodyEnd - 1;
                    if (TryBuildClassMemberDeclaration(headerMasked, null, isExpressionBodied: true, isSemicolonOnly: false, tokStart, -1, -1, arrowIdx, semiIdx, out var exprDecl))
                    {
                        declarations.Add(exprDecl);
                    }
                    headerStart = i + 1;
                }
                else if (parenDepth == 0 && bracketDepth == 0 && c == ';')
                {
                    int tokStart = SkipWhitespaceIndex(masked, headerStart, i);
                    string headerMasked = masked.Substring(tokStart, i - tokStart);
                    if (TryBuildClassMemberDeclaration(headerMasked, null, isExpressionBodied: false, isSemicolonOnly: true, tokStart, -1, -1, -1, i, out var semiDecl))
                    {
                        declarations.Add(semiDecl);
                    }
                    headerStart = i + 1;
                }
                else if (parenDepth == 0 && bracketDepth == 0 && c == '{')
                {
                    int openBrace = i;
                    int tokStart = SkipWhitespaceIndex(masked, headerStart, openBrace);
                    string headerMasked = masked.Substring(tokStart, openBrace - tokStart);

                    int closeBrace = CSharpLexer.FindMatchingBrace(masked, openBrace);
                    if (closeBrace < 0 || closeBrace >= bodyEnd)
                    {
                        break;
                    }

                    string blockBodyMasked = masked.Substring(openBrace + 1, closeBrace - openBrace - 1);
                    if (TryBuildClassMemberDeclaration(headerMasked, blockBodyMasked, isExpressionBodied: false, isSemicolonOnly: false, tokStart, openBrace, closeBrace, -1, -1, out var blockDecl))
                    {
                        declarations.Add(blockDecl);
                    }

                    // Skip optional auto-property initializer '= ...;' following '}'
                    int afterBrace = SkipWhitespaceIndex(masked, closeBrace + 1, bodyEnd);
                    if (afterBrace < bodyEnd && masked[afterBrace] == '=')
                    {
                        int k = afterBrace + 1;
                        int initBrace = 0;
                        int initParen = 0;
                        int initBracket = 0;
                        while (k < bodyEnd)
                        {
                            char ic = masked[k];
                            if (ic == '{') initBrace++;
                            else if (ic == '}' && initBrace > 0) initBrace--;
                            else if (ic == '(') initParen++;
                            else if (ic == ')' && initParen > 0) initParen--;
                            else if (ic == '[') initBracket++;
                            else if (ic == ']' && initBracket > 0) initBracket--;
                            else if (ic == ';' && initBrace == 0 && initParen == 0 && initBracket == 0)
                            {
                                break;
                            }
                            k++;
                        }
                        i = k;
                    }
                    else
                    {
                        i = closeBrace;
                    }

                    headerStart = i + 1;
                }
            }

            return declarations;
        }

        private static int SkipWhitespaceIndex(string text, int start, int end)
        {
            while (start < end && char.IsWhiteSpace(text[start]))
            {
                start++;
            }
            return start;
        }

        private static bool TryBuildClassMemberDeclaration(
            string maskedHeader,
            string? maskedBlockBody,
            bool isExpressionBodied,
            bool isSemicolonOnly,
            int headerTokensStart,
            int openBraceIdx,
            int closeBraceIdx,
            int arrowIdx,
            int semiIdx,
            out ClassMemberDeclaration decl)
        {
            decl = null!;
            string clean = StripLeadingAttributes(maskedHeader).Trim();
            if (string.IsNullOrWhiteSpace(clean))
            {
                return false;
            }

            if (Regex.IsMatch(clean, @"\b(?:class|struct|interface|record|enum|delegate|namespace|operator)\b"))
            {
                return false;
            }

            bool isStatic = Regex.IsMatch(clean, @"\bstatic\b");
            if (isStatic)
            {
                return false;
            }

            bool isHeaderPublic = Regex.IsMatch(clean, @"\bpublic\b");

            // Event declaration: field-like 'public event EventHandler Changed;' or 'public event EventHandler Changed = null!;' or block-bodied
            if (Regex.IsMatch(clean, @"\bevent\b"))
            {
                string withoutInit = clean;
                int eq = FindTopLevelEquals(withoutInit);
                if (eq > 0)
                {
                    withoutInit = withoutInit.Substring(0, eq).Trim();
                }

                var (evRet, evRawName) = SplitReturnTypeAndMemberNameAfterEvent(withoutInit);
                if (string.IsNullOrWhiteSpace(evRawName) || string.IsNullOrWhiteSpace(evRet))
                {
                    return false;
                }

                bool evExplicit = evRawName.Contains('.');
                string evSimple = ExtractUnqualifiedMemberName(evRawName).TrimStart('@');
                decl = new ClassMemberDeclaration
                {
                    Kind = MemberDeclarationKind.Event,
                    MemberName = evSimple,
                    ReturnType = evRet,
                    IsPublicOrExplicit = isHeaderPublic || evExplicit,
                    IsExplicitInterfaceImpl = evExplicit,
                    HeaderTokensStart = headerTokensStart,
                    OpenBraceIndex = openBraceIdx,
                    CloseBraceIndex = closeBraceIdx,
                    SemicolonIndex = semiIdx
                };
                return true;
            }

            // Indexer declaration: 'public T this[int i] { ... }' or 'public T this[int i] => ...;'
            if (!isSemicolonOnly && clean.EndsWith("]", StringComparison.Ordinal))
            {
                int openBracket = FindMatchingOpenBracketInHeader(clean, clean.Length - 1);
                if (openBracket > 0)
                {
                    string beforeBracket = clean.Substring(0, openBracket).TrimEnd();
                    var (idxRet, idxRawName) = SplitReturnTypeAndMemberName(beforeBracket);
                    string idxSimple = ExtractUnqualifiedMemberName(idxRawName).TrimStart('@');
                    if (idxSimple.Equals("this", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(idxRet))
                    {
                        bool idxExplicit = idxRawName.Contains('.');
                        bool idxPublicOrExplicit = isHeaderPublic || idxExplicit;
                        string rawIdxParams = clean.Substring(openBracket + 1, clean.Length - openBracket - 2).Trim();
                        var normIdxParams = ExtractNormalizedParameterTypes(rawIdxParams);

                        bool pubGet = false, pubSet = false, pubInit = false;
                        bool anyGet = false, anySet = false, anyInit = false;
                        bool isAuto = false;

                        if (isExpressionBodied)
                        {
                            pubGet = idxPublicOrExplicit;
                            anyGet = true;
                        }
                        else if (maskedBlockBody != null)
                        {
                            AnalyzeClassPropertyAccessors(
                                maskedBlockBody,
                                idxPublicOrExplicit,
                                out pubGet,
                                out pubSet,
                                out pubInit,
                                out anyGet,
                                out anySet,
                                out anyInit,
                                out isAuto);
                        }

                        decl = new ClassMemberDeclaration
                        {
                            Kind = MemberDeclarationKind.Indexer,
                            MemberName = "this",
                            ReturnType = idxRet,
                            RawParamList = rawIdxParams,
                            NormalizedParamTypes = normIdxParams,
                            IsPublicOrExplicit = idxPublicOrExplicit,
                            IsExplicitInterfaceImpl = idxExplicit,
                            HasPublicGet = pubGet,
                            HasPublicSet = pubSet,
                            HasPublicInit = pubInit,
                            HasAnyGet = anyGet,
                            HasAnySet = anySet,
                            HasAnyInit = anyInit,
                            IsAutoAccessorBlock = isAuto,
                            IsExpressionBodied = isExpressionBodied,
                            HeaderTokensStart = headerTokensStart,
                            OpenBraceIndex = openBraceIdx,
                            CloseBraceIndex = closeBraceIdx,
                            ArrowIndex = arrowIdx,
                            SemicolonIndex = semiIdx
                        };
                        return true;
                    }
                }
            }

            // Method declaration
            string noConstraints = StripTrailingGenericConstraints(clean).Trim();
            if (noConstraints.EndsWith(")", StringComparison.Ordinal))
            {
                int openParen = FindMatchingOpenParen(noConstraints, noConstraints.Length - 1);
                if (openParen < 0)
                {
                    return false;
                }

                string beforeParen = noConstraints.Substring(0, openParen).Trim();
                if (beforeParen.Contains('='))
                {
                    return false;
                }

                string rawParams = noConstraints.Substring(openParen + 1, noConstraints.Length - openParen - 2).Trim();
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

                var (mRet, mRawName) = SplitReturnTypeAndMemberName(beforeParen);
                if (string.IsNullOrWhiteSpace(mRawName) || string.IsNullOrWhiteSpace(mRet))
                {
                    return false;
                }

                bool mExplicit = mRawName.Contains('.');
                string mSimple = ExtractUnqualifiedMemberName(mRawName).TrimStart('@') + genericAritySuffix;
                decl = new ClassMemberDeclaration
                {
                    Kind = MemberDeclarationKind.Method,
                    MemberName = mSimple,
                    ReturnType = mRet,
                    RawParamList = rawParams,
                    NormalizedParamTypes = ExtractNormalizedParameterTypes(rawParams),
                    IsPublicOrExplicit = isHeaderPublic || mExplicit,
                    IsExplicitInterfaceImpl = mExplicit,
                    IsExpressionBodied = isExpressionBodied,
                    HeaderTokensStart = headerTokensStart,
                    OpenBraceIndex = openBraceIdx,
                    CloseBraceIndex = closeBraceIdx,
                    ArrowIndex = arrowIdx,
                    SemicolonIndex = semiIdx
                };
                return true;
            }

            // Property declaration (must have '{ ... }' or '=> ...;', never bare ';' which is a field)
            if (!isSemicolonOnly && !clean.Contains('=') && !clean.Contains('['))
            {
                var (pRet, pRawName) = SplitReturnTypeAndMemberName(clean);
                if (string.IsNullOrWhiteSpace(pRawName) || string.IsNullOrWhiteSpace(pRet))
                {
                    return false;
                }

                bool pExplicit = pRawName.Contains('.');
                bool pPublicOrExplicit = isHeaderPublic || pExplicit;
                string pSimple = ExtractUnqualifiedMemberName(pRawName).TrimStart('@');

                bool pubGet = false, pubSet = false, pubInit = false;
                bool anyGet = false, anySet = false, anyInit = false;
                bool isAuto = false;

                if (isExpressionBodied)
                {
                    pubGet = pPublicOrExplicit;
                    anyGet = true;
                }
                else if (maskedBlockBody != null)
                {
                    AnalyzeClassPropertyAccessors(
                        maskedBlockBody,
                        pPublicOrExplicit,
                        out pubGet,
                        out pubSet,
                        out pubInit,
                        out anyGet,
                        out anySet,
                        out anyInit,
                        out isAuto);
                }

                decl = new ClassMemberDeclaration
                {
                    Kind = MemberDeclarationKind.Property,
                    MemberName = pSimple,
                    ReturnType = pRet,
                    IsPublicOrExplicit = pPublicOrExplicit,
                    IsExplicitInterfaceImpl = pExplicit,
                    HasPublicGet = pubGet,
                    HasPublicSet = pubSet,
                    HasPublicInit = pubInit,
                    HasAnyGet = anyGet,
                    HasAnySet = anySet,
                    HasAnyInit = anyInit,
                    IsAutoAccessorBlock = isAuto,
                    IsExpressionBodied = isExpressionBodied,
                    HeaderTokensStart = headerTokensStart,
                    OpenBraceIndex = openBraceIdx,
                    CloseBraceIndex = closeBraceIdx,
                    ArrowIndex = arrowIdx,
                    SemicolonIndex = semiIdx
                };
                return true;
            }

            return false;
        }

        private static void AnalyzeClassPropertyAccessors(
            string maskedBlockBody,
            bool headerPublicOrExplicit,
            out bool hasPublicGet,
            out bool hasPublicSet,
            out bool hasPublicInit,
            out bool hasAnyGet,
            out bool hasAnySet,
            out bool hasAnyInit,
            out bool isAutoAccessorBlock)
        {
            hasPublicGet = false;
            hasPublicSet = false;
            hasPublicInit = false;
            hasAnyGet = false;
            hasAnySet = false;
            hasAnyInit = false;

            bool sawAnyAccessor = false;
            bool sawAnyAccessorBody = false;

            int i = 0;
            int n = maskedBlockBody.Length;
            while (i < n)
            {
                int clauseStart = SkipWhitespaceIndex(maskedBlockBody, i, n);
                if (clauseStart >= n) break;

                int braceDepth = 0;
                int parenDepth = 0;
                int bracketDepth = 0;
                int clauseEnd = n;
                bool clauseHasBody = false;

                int j = clauseStart;
                while (j < n)
                {
                    char c = maskedBlockBody[j];
                    if (c == '[') bracketDepth++;
                    else if (c == ']' && bracketDepth > 0) bracketDepth--;
                    else if (c == '(') parenDepth++;
                    else if (c == ')' && parenDepth > 0) parenDepth--;
                    else if (c == '{' && parenDepth == 0 && bracketDepth == 0)
                    {
                        clauseHasBody = true;
                        braceDepth++;
                    }
                    else if (c == '}' && parenDepth == 0 && bracketDepth == 0 && braceDepth > 0)
                    {
                        braceDepth--;
                        if (braceDepth == 0)
                        {
                            clauseEnd = j + 1;
                            j++;
                            break;
                        }
                    }
                    else if (c == '=' && j + 1 < n && maskedBlockBody[j + 1] == '>' && braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                    {
                        clauseHasBody = true;
                    }
                    else if (c == ';' && braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                    {
                        clauseEnd = j + 1;
                        j++;
                        break;
                    }
                    j++;
                }

                string clause = maskedBlockBody.Substring(clauseStart, clauseEnd - clauseStart);
                int headerLimit = clause.IndexOf('{');
                int arrowPos = FindArrowOutsideParens(clause);
                if (arrowPos >= 0 && (headerLimit < 0 || arrowPos < headerLimit))
                {
                    headerLimit = arrowPos;
                }
                string accHeader = headerLimit >= 0 ? clause.Substring(0, headerLimit) : clause;
                bool hasRestrictiveMod = Regex.IsMatch(accHeader, @"\b(?:private|protected|internal)\b");
                bool accIsPublic = headerPublicOrExplicit && !hasRestrictiveMod;

                if (Regex.IsMatch(accHeader, @"\bget\b"))
                {
                    sawAnyAccessor = true;
                    hasAnyGet = true;
                    if (accIsPublic) hasPublicGet = true;
                    if (clauseHasBody) sawAnyAccessorBody = true;
                }
                else if (Regex.IsMatch(accHeader, @"\bset\b"))
                {
                    sawAnyAccessor = true;
                    hasAnySet = true;
                    if (accIsPublic) hasPublicSet = true;
                    if (clauseHasBody) sawAnyAccessorBody = true;
                }
                else if (Regex.IsMatch(accHeader, @"\binit\b"))
                {
                    sawAnyAccessor = true;
                    hasAnyInit = true;
                    if (accIsPublic) hasPublicInit = true;
                    if (clauseHasBody) sawAnyAccessorBody = true;
                }

                i = j;
            }

            isAutoAccessorBlock = sawAnyAccessor && !sawAnyAccessorBody;
        }

        private static (string ReturnType, string MemberName) SplitReturnTypeAndMemberNameAfterEvent(string cleanHeader)
        {
            var m = Regex.Match(cleanHeader, @"\bevent\b\s+(?<rest>.+)$");
            if (!m.Success)
            {
                return (string.Empty, string.Empty);
            }

            return SplitReturnTypeAndMemberName(m.Groups["rest"].Value);
        }

        private static int FindMatchingOpenBracketInHeader(string text, int closeBracketIndex)
        {
            int depth = 0;
            for (int i = closeBracketIndex; i >= 0; i--)
            {
                if (text[i] == ']') depth++;
                else if (text[i] == '[')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        internal static (string MemberName, string ReturnType, bool IsProperty, string RawParamList, List<string> NormalizedParamTypes)?
            TryParseMemberHeader(string maskedHeader)
        {
            string clean = StripLeadingAttributes(maskedHeader).Trim();
            if (string.IsNullOrWhiteSpace(clean))
            {
                return null;
            }

            if (Regex.IsMatch(clean, @"\b(?:class|struct|interface|record|enum|delegate|namespace|operator)\b"))
            {
                return null;
            }

            if (Regex.IsMatch(clean, @"\bevent\b"))
            {
                string withoutInit = clean;
                int eq = FindTopLevelEquals(withoutInit);
                if (eq > 0)
                {
                    withoutInit = withoutInit.Substring(0, eq).Trim();
                }

                var (evRet, evRawName) = SplitReturnTypeAndMemberNameAfterEvent(withoutInit);
                if (string.IsNullOrWhiteSpace(evRawName) || string.IsNullOrWhiteSpace(evRet))
                {
                    return null;
                }

                return (ExtractUnqualifiedMemberName(evRawName).TrimStart('@'), evRet, false, string.Empty, new List<string>());
            }

            if (clean.EndsWith("]", StringComparison.Ordinal))
            {
                int openBracket = FindMatchingOpenBracketInHeader(clean, clean.Length - 1);
                if (openBracket > 0)
                {
                    string beforeBracket = clean.Substring(0, openBracket).TrimEnd();
                    var (idxRet, idxRawName) = SplitReturnTypeAndMemberName(beforeBracket);
                    string idxSimple = ExtractUnqualifiedMemberName(idxRawName).TrimStart('@');
                    if (idxSimple.Equals("this", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(idxRet))
                    {
                        string rawIdxParams = clean.Substring(openBracket + 1, clean.Length - openBracket - 2).Trim();
                        return ("this", idxRet, false, rawIdxParams, ExtractNormalizedParameterTypes(rawIdxParams));
                    }
                }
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

                string simpleMemberName = ExtractUnqualifiedMemberName(rawMemberName).TrimStart('@') + genericAritySuffix;
                var normalizedParamTypes = ExtractNormalizedParameterTypes(rawParams);

                return (simpleMemberName, returnType, false, rawParams, normalizedParamTypes);
            }
            else
            {
                if (clean.Contains('=') || clean.Contains('['))
                {
                    return null;
                }

                var (returnType, rawMemberName) = SplitReturnTypeAndMemberName(clean);
                if (string.IsNullOrWhiteSpace(rawMemberName) || string.IsNullOrWhiteSpace(returnType))
                {
                    return null;
                }

                string simpleMemberName = ExtractUnqualifiedMemberName(rawMemberName).TrimStart('@');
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

            string masked = (list.IndexOf('"') >= 0 || list.IndexOf('\'') >= 0 || list.IndexOf('/') >= 0)
                ? CSharpLexer.MaskCommentsAndLiterals(list, preserveQuoteDelimiters: false)
                : list;

            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            int start = 0;

            for (int i = 0; i < masked.Length; i++)
            {
                char c = masked[i];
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
            string masked = (param.IndexOf('"') >= 0 || param.IndexOf('\'') >= 0 || param.IndexOf('/') >= 0)
                ? CSharpLexer.MaskCommentsAndLiterals(param, preserveQuoteDelimiters: false)
                : param;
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
