using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MSBuildDiagnosticPatcher.Patcher
{
    public class InterfaceMemberInfo
    {
        public string MemberName { get; set; } = string.Empty;
        public string ReturnType { get; set; } = "void";
        public string ParameterList { get; set; } = string.Empty;
        public bool IsProperty { get; set; }
        public bool HasGetter { get; set; } = true;
        public bool HasSetter { get; set; }
        public bool HasInit { get; set; }
        public bool IsEvent { get; set; }
        public bool IsIndexer { get; set; }
    }

    public class InterfaceDefinitionResolver
    {
        private static readonly Regex Cs0535OuterRegex = new Regex(
            @"^'(?<class>[^']+)'\s+does not implement interface member\s+'(?<memberSpec>[^']+)'",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly HashSet<string> MemberLeadingModifiers = new HashSet<string>(StringComparer.Ordinal)
        {
            "public", "protected", "internal", "private",
            "new", "unsafe", "virtual", "abstract", "static",
            "sealed", "readonly", "partial", "extern", "async"
        };

        private static readonly HashSet<string> ParameterModifiers = new HashSet<string>(StringComparer.Ordinal)
        {
            "ref", "out", "in", "params", "this", "scoped", "readonly"
        };

        private static readonly HashSet<string> TypeDeclarationKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "class", "struct", "interface", "enum", "delegate", "record"
        };

        private static readonly HashSet<string> TrailingAccessorSuffixes = new HashSet<string>(StringComparer.Ordinal)
        {
            "get", "set", "init", "add", "remove"
        };

        internal const int MaxExpectedParamsLength = 4096;
        internal const int MaxTupleNestingDepth = 64;
        private const int MaxInheritanceDepth = 32;

        private sealed class EnclosingTypeSpec
        {
            public string Name { get; init; } = string.Empty;
            public List<string> DeclaredTypeParameters { get; init; } = new List<string>();
        }

        private sealed class IndexedInterfaceDeclaration
        {
            public string FilePath { get; init; } = string.Empty;
            public string ShortName { get; init; } = string.Empty;
            public string Namespace { get; init; } = string.Empty;
            public List<EnclosingTypeSpec> EnclosingTypes { get; init; } = new List<EnclosingTypeSpec>();
            public List<string> DeclaredTypeParameters { get; init; } = new List<string>();
            public int Arity => DeclaredTypeParameters.Count;
            public bool IsPartial { get; init; }
            public List<string> BaseInterfaces { get; init; } = new List<string>();
            public int BodyStart { get; init; }
            public int BodyLength { get; init; }
            public int DeclarationOrder { get; init; }
            public string LogicalIdentityKey { get; init; } = string.Empty;
        }

        private sealed class RootInterfaceIndex
        {
            public Dictionary<string, string> ByFileName { get; } =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public HashSet<string> AllConfinedFiles { get; } =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public Dictionary<string, List<IndexedInterfaceDeclaration>> ByShortName { get; } =
                new Dictionary<string, List<IndexedInterfaceDeclaration>>(StringComparer.Ordinal);

            public List<IndexedInterfaceDeclaration> AllDeclarations { get; } =
                new List<IndexedInterfaceDeclaration>();
        }

        private sealed class ContextFileScopeInfo
        {
            public HashSet<string> DeclaredNamespaces { get; } = new HashSet<string>(StringComparer.Ordinal);
            public HashSet<string> UsingNamespaces { get; } = new HashSet<string>(StringComparer.Ordinal);
            public Dictionary<string, string> TypeAliases { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        private sealed class RequestedSegment
        {
            public string Identifier { get; init; } = string.Empty;
            public List<string>? TypeArguments { get; init; }
            public int? ExplicitArity { get; init; }

            public int? RequestedArity => TypeArguments != null ? TypeArguments.Count : ExplicitArity;
        }

        private sealed class RequestedInterfaceSpec
        {
            public string RawName { get; init; } = string.Empty;
            public bool HasGlobalPrefix { get; init; }
            public List<RequestedSegment> Segments { get; init; } = new List<RequestedSegment>();
            public RequestedSegment Leaf => Segments[Segments.Count - 1];
        }

        private readonly object _cacheLock = new object();
        private readonly Dictionary<string, string?> _filePathCache = new Dictionary<string, string?>(StringComparer.Ordinal);
        private readonly Dictionary<string, RootInterfaceIndex> _rootIndexCache = new Dictionary<string, RootInterfaceIndex>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _fileContentCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ScannedSource> _scannedFileCache = new Dictionary<string, ScannedSource>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ContextFileScopeInfo> _contextScopeCache = new Dictionary<string, ContextFileScopeInfo>(StringComparer.OrdinalIgnoreCase);

        public void ClearCache()
        {
            lock (_cacheLock)
            {
                _filePathCache.Clear();
                _rootIndexCache.Clear();
                _fileContentCache.Clear();
                _scannedFileCache.Clear();
                _contextScopeCache.Clear();
            }
        }

        public static (string ClassName, string InterfaceName, string MemberName, string ExpectedParamTypes)? ParseCs0535Message(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return null;
            }

            var match = Cs0535OuterRegex.Match(message.Trim());
            if (!match.Success)
            {
                return null;
            }

            string rawClass = match.Groups["class"].Value;
            if (string.IsNullOrWhiteSpace(rawClass))
            {
                return null;
            }

            string className = rawClass.Trim();
            if (!PathBoundary.IsValidTypeOrInterfaceName(className))
            {
                return null;
            }

            string memberSpec = match.Groups["memberSpec"].Value.Trim();
            if (string.IsNullOrWhiteSpace(memberSpec))
            {
                return null;
            }

            // Scan memberSpec tracking <...>, [...], and (...) so tuples inside <...> or this[...]
            // are not mistaken for top-level method parameter parentheses.
            int angleDepth = 0;
            int bracketDepth = 0;
            int parenDepth = 0;
            int openParen = -1;
            int closeParen = -1;

            for (int i = 0; i < memberSpec.Length; i++)
            {
                char c = memberSpec[i];
                if (c == '<')
                {
                    if (parenDepth == 0 && bracketDepth == 0)
                    {
                        angleDepth++;
                    }
                    else
                    {
                        angleDepth++;
                    }
                }
                else if (c == '>')
                {
                    angleDepth--;
                    if (angleDepth < 0)
                    {
                        return null;
                    }
                }
                else if (c == '[')
                {
                    bracketDepth++;
                }
                else if (c == ']')
                {
                    bracketDepth--;
                    if (bracketDepth < 0)
                    {
                        return null;
                    }
                }
                else if (c == '(')
                {
                    if (angleDepth == 0 && bracketDepth == 0 && parenDepth == 0)
                    {
                        if (openParen >= 0)
                        {
                            return null;
                        }
                        openParen = i;
                    }
                    parenDepth++;
                }
                else if (c == ')')
                {
                    parenDepth--;
                    if (parenDepth < 0)
                    {
                        return null;
                    }
                    if (openParen >= 0 && angleDepth == 0 && bracketDepth == 0 && parenDepth == 0)
                    {
                        closeParen = i;
                    }
                }
            }

            if (angleDepth != 0 || bracketDepth != 0 || parenDepth != 0)
            {
                return null;
            }

            string head;
            string expectedParams = string.Empty;
            if (openParen >= 0)
            {
                if (closeParen != memberSpec.Length - 1)
                {
                    return null;
                }

                head = memberSpec.Substring(0, openParen).Trim();
                expectedParams = memberSpec.Substring(openParen + 1, closeParen - openParen - 1).Trim();
                if (expectedParams.Length > MaxExpectedParamsLength)
                {
                    return null;
                }
            }
            else
            {
                head = StripTrailingAccessorSuffix(memberSpec);
            }

            // Find last '.' at depth 0 separating InterfaceName and MemberName
            int lastDot = FindLastTopLevelDot(head);
            if (lastDot <= 0 || lastDot >= head.Length - 1)
            {
                return null;
            }

            string interfaceName = head.Substring(0, lastDot).Trim();
            string memberName = head.Substring(lastDot + 1).Trim();

            // Handle indexer syntax: this[T1, T2]
            if (openParen < 0 && TryExtractIndexerParamsFromMemberName(memberName, out string indexerParams))
            {
                if (indexerParams.Length == 0 || indexerParams.Length > MaxExpectedParamsLength)
                {
                    return null;
                }

                expectedParams = indexerParams;
                memberName = $"this[{indexerParams}]";
            }

            if (!PathBoundary.IsValidTypeOrInterfaceName(interfaceName) ||
                !PathBoundary.IsValidMemberName(memberName) ||
                !PathBoundary.IsSafeParameterTypeList(expectedParams))
            {
                return null;
            }

            return (className, interfaceName, memberName, expectedParams);
        }

        private static string StripTrailingAccessorSuffix(string spec)
        {
            var topLevelDots = new List<int>();
            int angleDepth = 0;
            int bracketDepth = 0;
            int parenDepth = 0;

            for (int i = 0; i < spec.Length; i++)
            {
                char c = spec[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '.' && angleDepth == 0 && bracketDepth == 0 && parenDepth == 0)
                {
                    topLevelDots.Add(i);
                }
            }

            if (topLevelDots.Count >= 2)
            {
                int lastDot = topLevelDots[topLevelDots.Count - 1];
                string suffix = spec.Substring(lastDot + 1).Trim();
                if (TrailingAccessorSuffixes.Contains(suffix))
                {
                    return spec.Substring(0, lastDot).Trim();
                }
            }

            return spec;
        }

        private static int FindLastTopLevelDot(string text)
        {
            int angleDepth = 0;
            int bracketDepth = 0;
            int parenDepth = 0;
            int lastDot = -1;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '.' && angleDepth == 0 && bracketDepth == 0 && parenDepth == 0)
                {
                    lastDot = i;
                }
            }

            return lastDot;
        }

        private static bool TryExtractIndexerParamsFromMemberName(string memberName, out string indexerParams)
        {
            indexerParams = string.Empty;
            if (!memberName.StartsWith("this", StringComparison.Ordinal) || memberName.Length <= 4)
            {
                return false;
            }

            int pos = 4;
            while (pos < memberName.Length && char.IsWhiteSpace(memberName[pos]))
            {
                pos++;
            }

            if (pos >= memberName.Length || memberName[pos] != '[' || !memberName.EndsWith("]", StringComparison.Ordinal))
            {
                return false;
            }

            indexerParams = memberName.Substring(pos + 1, memberName.Length - pos - 2).Trim();
            return true;
        }

        public InterfaceMemberInfo? ResolveInterfaceMember(
            string interfaceName,
            string memberName,
            string expectedParamTypes,
            string contextFilePath,
            string? projectRoot = null)
        {
            if (!PathBoundary.IsValidTypeOrInterfaceName(interfaceName) ||
                !PathBoundary.IsValidMemberName(memberName) ||
                !PathBoundary.IsSafeParameterTypeList(expectedParamTypes))
            {
                return null;
            }

            if (!PathBoundary.TryNormalizeProjectRoot(projectRoot, out string canonicalRoot))
            {
                return null;
            }

            string confinedContextPath = GetConfinedContextPath(contextFilePath, canonicalRoot);
            RootInterfaceIndex rootIndex = GetOrBuildRootInterfaceIndex(canonicalRoot);

            if (TryParseRequestedInterfaceSpec(interfaceName, confinedContextPath, out var requestedSpec))
            {
                var pool = BuildProjectDeclarationPool(rootIndex, confinedContextPath);
                var primaryDecl = SelectBestInterfaceDeclaration(pool, requestedSpec, confinedContextPath, canonicalRoot);
                if (primaryDecl != null)
                {
                    var effectiveBodies = CollectEffectiveInterfaceBodies(
                        primaryDecl,
                        requestedSpec,
                        pool,
                        (baseName, baseContextFile) =>
                        {
                            if (!TryParseRequestedInterfaceSpec(baseName, baseContextFile, out var baseSpec))
                            {
                                return null;
                            }
                            return SelectBestInterfaceDeclaration(pool, baseSpec, baseContextFile, canonicalRoot);
                        });

                    var resolved = ExtractMemberFromEffectiveBodies(effectiveBodies, memberName, expectedParamTypes);
                    if (resolved != null)
                    {
                        return resolved;
                    }
                }
            }

            // Legacy / direct file fallback (for interfaces declared in unindexed context file or non-standard layouts)
            string? interfaceFile = FindInterfaceFile(interfaceName, contextFilePath, canonicalRoot);
            if (interfaceFile != null)
            {
                var scanned = GetOrScanFileContent(interfaceFile);
                if (scanned != null)
                {
                    var memberInfo = ExtractMemberFromScannedSource(scanned.Value, interfaceName, memberName, expectedParamTypes);
                    if (memberInfo != null)
                    {
                        return memberInfo;
                    }
                }
            }

            if (!string.IsNullOrEmpty(confinedContextPath) && PathBoundary.HasExtension(confinedContextPath, ".cs"))
            {
                var contextScanned = GetOrScanFileContent(confinedContextPath);
                if (contextScanned != null && ContainsInterfaceDeclaration(contextScanned.Value.CommentsAndLiteralsMasked, interfaceName))
                {
                    var contextMember = ExtractMemberFromScannedSource(contextScanned.Value, interfaceName, memberName, expectedParamTypes);
                    if (contextMember != null)
                    {
                        return contextMember;
                    }
                }
            }

            // Fallback: construct signature directly from diagnostic error if interface definition is not found
            return FallbackMemberInfo(memberName, expectedParamTypes);
        }

        public List<InterfaceMemberInfo> ResolveRequiredInterfaceMembers(
            string interfaceName,
            string contextFilePath,
            string? projectRoot = null)
        {
            if (!PathBoundary.IsValidTypeOrInterfaceName(interfaceName) ||
                !PathBoundary.TryNormalizeProjectRoot(projectRoot, out string canonicalRoot))
            {
                return new List<InterfaceMemberInfo>();
            }

            string confinedContextPath = GetConfinedContextPath(contextFilePath, canonicalRoot);
            RootInterfaceIndex rootIndex = GetOrBuildRootInterfaceIndex(canonicalRoot);

            if (TryParseRequestedInterfaceSpec(interfaceName, confinedContextPath, out var requestedSpec))
            {
                var pool = BuildProjectDeclarationPool(rootIndex, confinedContextPath);
                var primaryDecl = SelectBestInterfaceDeclaration(pool, requestedSpec, confinedContextPath, canonicalRoot);
                if (primaryDecl != null)
                {
                    var effectiveBodies = CollectEffectiveInterfaceBodies(
                        primaryDecl,
                        requestedSpec,
                        pool,
                        (baseName, baseContextFile) =>
                        {
                            if (!TryParseRequestedInterfaceSpec(baseName, baseContextFile, out var baseSpec))
                            {
                                return null;
                            }
                            return SelectBestInterfaceDeclaration(pool, baseSpec, baseContextFile, canonicalRoot);
                        });

                    var members = ExtractRequiredMembersFromEffectiveBodies(effectiveBodies);
                    if (members.Count > 0)
                    {
                        return members;
                    }
                }
            }

            string? interfaceFile = FindInterfaceFile(interfaceName, contextFilePath, canonicalRoot);
            if (interfaceFile != null)
            {
                var scanned = GetOrScanFileContent(interfaceFile);
                if (scanned != null)
                {
                    var members = ExtractRequiredMembersFromScannedSource(scanned.Value, interfaceName);
                    if (members.Count > 0)
                    {
                        return members;
                    }
                }
            }

            if (!string.IsNullOrEmpty(confinedContextPath) && PathBoundary.HasExtension(confinedContextPath, ".cs"))
            {
                var contextScanned = GetOrScanFileContent(confinedContextPath);
                if (contextScanned != null && ContainsInterfaceDeclaration(contextScanned.Value.CommentsAndLiteralsMasked, interfaceName))
                {
                    return ExtractRequiredMembersFromScannedSource(contextScanned.Value, interfaceName);
                }
            }

            return new List<InterfaceMemberInfo>();
        }

        public string? FindInterfaceFile(string interfaceName, string contextFilePath, string? projectRoot)
        {
            if (!PathBoundary.IsValidTypeOrInterfaceName(interfaceName))
            {
                return null;
            }

            if (!PathBoundary.TryNormalizeProjectRoot(projectRoot, out string canonicalRoot))
            {
                return null;
            }

            string shortName = GetShortInterfaceName(interfaceName);
            if (string.IsNullOrEmpty(shortName) || !PathBoundary.IsValidCSharpIdentifier(shortName))
            {
                return null;
            }

            string confinedContextKey = GetConfinedContextPath(contextFilePath, canonicalRoot);
            string cacheKey = $"{interfaceName.Trim()}|{confinedContextKey}|{canonicalRoot}";

            lock (_cacheLock)
            {
                if (_filePathCache.TryGetValue(cacheKey, out var cachedPath))
                {
                    return cachedPath;
                }
            }

            string? resolvedPath = ResolveInterfaceFilePathInternal(interfaceName, shortName, confinedContextKey, canonicalRoot);

            lock (_cacheLock)
            {
                _filePathCache[cacheKey] = resolvedPath;
            }

            return resolvedPath;
        }

        private string? ResolveInterfaceFilePathInternal(
            string interfaceName,
            string shortInterfaceName,
            string confinedContextFilePath,
            string canonicalRoot)
        {
            if (!PathBoundary.IsValidCSharpIdentifier(shortInterfaceName))
            {
                return null;
            }

            RootInterfaceIndex rootIndex = GetOrBuildRootInterfaceIndex(canonicalRoot);

            if (TryParseRequestedInterfaceSpec(interfaceName, confinedContextFilePath, out var requestedSpec))
            {
                var pool = BuildProjectDeclarationPool(rootIndex, confinedContextFilePath);
                var bestDecl = SelectBestInterfaceDeclaration(pool, requestedSpec, confinedContextFilePath, canonicalRoot);
                if (bestDecl != null)
                {
                    return bestDecl.FilePath;
                }

                // If caller explicitly specified a namespace or outer-type qualification that matched nothing,
                // do not return an unrelated file that merely happens to share the leaf filename.
                if (requestedSpec.Segments.Count > 1)
                {
                    return null;
                }
            }

            // Fallback to indexed filename lookup (supports placeholder empty files in tests while honoring cache snapshot)
            string fileName = $"{shortInterfaceName}.cs";
            if (!string.IsNullOrEmpty(confinedContextFilePath))
            {
                string? dir = Path.GetDirectoryName(confinedContextFilePath);
                if (!string.IsNullOrEmpty(dir) && PathBoundary.IsPathWithinRoot(dir, canonicalRoot))
                {
                    string sameDirCandidate = Path.Combine(dir, fileName);
                    if (rootIndex.AllConfinedFiles.Contains(sameDirCandidate))
                    {
                        return sameDirCandidate;
                    }

                    if (!PathBoundary.PathsEqual(dir, canonicalRoot))
                    {
                        string? parent = Directory.GetParent(dir)?.FullName;
                        if (!string.IsNullOrEmpty(parent) &&
                            PathBoundary.TryResolveConfinedPath(parent, canonicalRoot, out string confinedParent))
                        {
                            string parentCandidate = Path.Combine(confinedParent, fileName);
                            if (rootIndex.AllConfinedFiles.Contains(parentCandidate))
                            {
                                return parentCandidate;
                            }

                            string siblingCandidate = Path.Combine(confinedParent, "Services", fileName);
                            if (rootIndex.AllConfinedFiles.Contains(siblingCandidate))
                            {
                                return siblingCandidate;
                            }
                        }
                    }
                }
            }

            return rootIndex.ByFileName.TryGetValue(fileName, out string? foundRootPath) ? foundRootPath : null;
        }

        private string GetConfinedContextPath(string contextFilePath, string canonicalRoot)
        {
            if (!string.IsNullOrWhiteSpace(contextFilePath) &&
                PathBoundary.TryResolveConfinedPath(contextFilePath, canonicalRoot, out string confinedContext))
            {
                return confinedContext;
            }

            return string.Empty;
        }

        private List<IndexedInterfaceDeclaration> BuildProjectDeclarationPool(RootInterfaceIndex rootIndex, string confinedContextPath)
        {
            if (string.IsNullOrEmpty(confinedContextPath) ||
                rootIndex.AllConfinedFiles.Contains(confinedContextPath) ||
                !PathBoundary.HasExtension(confinedContextPath, ".cs"))
            {
                return rootIndex.AllDeclarations;
            }

            var contextScanned = GetOrScanFileContent(confinedContextPath);
            if (contextScanned == null || !contextScanned.Value.CommentsAndLiteralsMasked.Contains("interface", StringComparison.Ordinal))
            {
                return rootIndex.AllDeclarations;
            }

            var extraDecls = ParseInterfaceDeclarationsInSource(confinedContextPath, contextScanned.Value);
            if (extraDecls.Count == 0)
            {
                return rootIndex.AllDeclarations;
            }

            var combined = new List<IndexedInterfaceDeclaration>(rootIndex.AllDeclarations.Count + extraDecls.Count);
            combined.AddRange(rootIndex.AllDeclarations);
            combined.AddRange(extraDecls);
            return combined;
        }

        private RootInterfaceIndex GetOrBuildRootInterfaceIndex(string canonicalRoot)
        {
            lock (_cacheLock)
            {
                if (_rootIndexCache.TryGetValue(canonicalRoot, out var cachedIndex))
                {
                    return cachedIndex;
                }
            }

            var builtIndex = BuildRootInterfaceIndex(canonicalRoot);

            lock (_cacheLock)
            {
                if (_rootIndexCache.TryGetValue(canonicalRoot, out var existingIndex))
                {
                    return existingIndex;
                }

                _rootIndexCache[canonicalRoot] = builtIndex;
                return builtIndex;
            }
        }

        private RootInterfaceIndex BuildRootInterfaceIndex(string canonicalRoot)
        {
            var index = new RootInterfaceIndex();
            if (string.IsNullOrWhiteSpace(canonicalRoot) || !Directory.Exists(canonicalRoot))
            {
                return index;
            }

            var discoveredFiles = new List<(string FileName, string ConfinedPath)>();

            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = 0
                };

                var enumerable = new FileSystemEnumerable<(string FileName, string FullPath)>(
                    canonicalRoot,
                    static (ref FileSystemEntry entry) => (entry.FileName.ToString(), entry.ToSpecifiedFullPath()),
                    options)
                {
                    ShouldIncludePredicate = static (ref FileSystemEntry entry) =>
                        !entry.IsDirectory &&
                        entry.FileName.Length > 3 &&
                        entry.FileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase),
                    ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                        ShouldRecurseIntoDirectory(ref entry, canonicalRoot)
                };

                foreach (var (csFileName, fullPath) in enumerable)
                {
                    if (TryResolveExistingConfinedInterfaceFile(fullPath, canonicalRoot, out string confinedFullPath))
                    {
                        discoveredFiles.Add((csFileName, confinedFullPath));
                    }
                }
            }
            catch
            {
                // Ignore directory enumeration permission exceptions
            }

            discoveredFiles.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.ConfinedPath, b.ConfinedPath));

            foreach (var (csFileName, confinedFullPath) in discoveredFiles)
            {
                index.AllConfinedFiles.Add(confinedFullPath);
                index.ByFileName.TryAdd(csFileName, confinedFullPath);

                string? content = GetOrReadFileContent(confinedFullPath);
                if (content == null || !content.Contains("interface", StringComparison.Ordinal))
                {
                    continue;
                }

                ScannedSource scanned = GetOrScanFileContentInternal(confinedFullPath, content, recordScan: false);
                var decls = ParseInterfaceDeclarationsInSource(confinedFullPath, scanned);
                foreach (var decl in decls)
                {
                    index.AllDeclarations.Add(decl);
                    if (!index.ByShortName.TryGetValue(decl.ShortName, out var list))
                    {
                        list = new List<IndexedInterfaceDeclaration>();
                        index.ByShortName[decl.ShortName] = list;
                    }
                    list.Add(decl);
                }
            }

            return index;
        }

        private static bool ShouldRecurseIntoDirectory(ref FileSystemEntry entry, string canonicalRoot)
        {
            ReadOnlySpan<char> name = entry.FileName;
            if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                name.Equals(".vs", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("packages", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("build-diagnostics", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string dirFullPath = entry.ToSpecifiedFullPath();
            return PathBoundary.TryResolveConfinedPath(dirFullPath, canonicalRoot, out _);
        }

        private static bool TryResolveExistingConfinedInterfaceFile(
            string candidatePath,
            string canonicalRoot,
            out string confinedFilePath)
        {
            confinedFilePath = string.Empty;
            if (!PathBoundary.HasExtension(candidatePath, ".cs"))
            {
                return false;
            }

            if (!PathBoundary.TryResolveConfinedPath(candidatePath, canonicalRoot, out string resolved) ||
                !PathBoundary.HasExtension(resolved, ".cs") ||
                !File.Exists(resolved))
            {
                return false;
            }

            confinedFilePath = resolved;
            return true;
        }

        private string? GetOrReadFileContent(string filePath)
        {
            lock (_cacheLock)
            {
                if (_fileContentCache.TryGetValue(filePath, out var content))
                {
                    return content;
                }
            }

            if (!File.Exists(filePath))
            {
                return null;
            }

            try
            {
                string diskContent = File.ReadAllText(filePath);
                lock (_cacheLock)
                {
                    _fileContentCache[filePath] = diskContent;
                }
                return diskContent;
            }
            catch
            {
                return null;
            }
        }

        private ScannedSource? GetOrScanFileContent(string filePath)
        {
            lock (_cacheLock)
            {
                if (_scannedFileCache.TryGetValue(filePath, out var cached))
                {
                    return cached;
                }
            }

            string? content = GetOrReadFileContent(filePath);
            if (content == null)
            {
                return null;
            }

            return GetOrScanFileContentInternal(filePath, content, recordScan: false);
        }

        private ScannedSource GetOrScanFileContentInternal(string filePath, string content, bool recordScan)
        {
            lock (_cacheLock)
            {
                if (_scannedFileCache.TryGetValue(filePath, out var cached))
                {
                    return cached;
                }
            }

            var scanned = CSharpLexer.ScanInternal(content, preserveQuoteDelimiters: false, recordScan: recordScan);
            lock (_cacheLock)
            {
                _scannedFileCache[filePath] = scanned;
            }

            return scanned;
        }

        private ContextFileScopeInfo GetContextScopeInfo(string confinedContextPath)
        {
            if (string.IsNullOrEmpty(confinedContextPath))
            {
                return new ContextFileScopeInfo();
            }

            lock (_cacheLock)
            {
                if (_contextScopeCache.TryGetValue(confinedContextPath, out var cached))
                {
                    return cached;
                }
            }

            var info = new ContextFileScopeInfo();
            var scanned = GetOrScanFileContent(confinedContextPath);
            if (scanned != null)
            {
                PopulateContextScopeInfo(scanned.Value, info);
            }

            lock (_cacheLock)
            {
                _contextScopeCache[confinedContextPath] = info;
            }

            return info;
        }

        private static void PopulateContextScopeInfo(ScannedSource scanned, ContextFileScopeInfo info)
        {
            string masked = scanned.CommentsAndLiteralsMasked;
            string stripped = scanned.CommentStripped;
            int n = masked.Length;
            int i = 0;
            string currentNs = string.Empty;

            while (i < n)
            {
                i = CSharpLexer.SkipWhitespace(masked, i, n);
                if (i >= n) break;

                if (masked[i] == '[')
                {
                    i = CSharpLexer.SkipBalanced(masked, i, n, '[', ']');
                    continue;
                }

                if (CSharpLexer.IsIdentifierStart(masked[i]))
                {
                    int wEnd = CSharpLexer.ReadWord(masked, i, n);
                    string word = masked.Substring(i, wEnd - posOrZero(i));

                    if (word == "global")
                    {
                        int next = CSharpLexer.SkipWhitespace(masked, wEnd, n);
                        if (next < n && CSharpLexer.IsIdentifierStart(masked[next]))
                        {
                            int nextEnd = CSharpLexer.ReadWord(masked, next, n);
                            if (masked.Substring(next, nextEnd - next) == "using")
                            {
                                wEnd = nextEnd;
                                word = "using";
                            }
                        }
                    }

                    if (word == "using")
                    {
                        int semi = masked.IndexOf(';', wEnd);
                        if (semi < 0) break;
                        string clause = stripped.Substring(wEnd, semi - wEnd).Trim();
                        if (!clause.StartsWith("static ", StringComparison.Ordinal) && !clause.Contains('('))
                        {
                            int eq = clause.IndexOf('=');
                            if (eq > 0)
                            {
                                string alias = clause.Substring(0, eq).Trim().TrimStart('@');
                                string target = clause.Substring(eq + 1).Trim();
                                if (PathBoundary.IsValidCSharpIdentifier(alias) && !string.IsNullOrEmpty(target))
                                {
                                    info.TypeAliases[alias] = target;
                                }
                            }
                            else
                            {
                                string ns = NormalizeQualifiedIdentifier(clause);
                                if (!string.IsNullOrEmpty(ns))
                                {
                                    info.UsingNamespaces.Add(ns);
                                }
                            }
                        }
                        i = semi + 1;
                        continue;
                    }

                    if (word == "namespace")
                    {
                        int cur = CSharpLexer.SkipWhitespace(masked, wEnd, n);
                        int delim = cur;
                        while (delim < n && masked[delim] != '{' && masked[delim] != ';')
                        {
                            delim++;
                        }
                        if (delim < n)
                        {
                            string nsPart = NormalizeQualifiedIdentifier(stripped.Substring(cur, delim - cur));
                            string combinedNs = CombineNamespace(currentNs, nsPart);
                            if (!string.IsNullOrEmpty(combinedNs))
                            {
                                info.DeclaredNamespaces.Add(combinedNs);
                            }

                            if (masked[delim] == ';')
                            {
                                currentNs = combinedNs;
                                i = delim + 1;
                                continue;
                            }

                            // Enter namespace '{' to pick up nested usings/namespaces at top of block
                            currentNs = combinedNs;
                            i = delim + 1;
                            continue;
                        }
                    }
                }

                if (masked[i] == '{')
                {
                    int close = CSharpLexer.FindMatchingBrace(masked, i);
                    i = close > i ? close + 1 : n;
                    continue;
                }

                i++;
            }

            static int posOrZero(int p) => p;
        }

        private bool TryParseRequestedInterfaceSpec(
            string interfaceName,
            string confinedContextPath,
            out RequestedInterfaceSpec spec)
        {
            spec = null!;
            if (string.IsNullOrWhiteSpace(interfaceName))
            {
                return false;
            }

            string trimmed = interfaceName.Trim();
            bool hasGlobal = false;
            if (trimmed.StartsWith("global::", StringComparison.Ordinal))
            {
                hasGlobal = true;
                trimmed = trimmed.Substring("global::".Length).TrimStart();
            }
            else if (!string.IsNullOrEmpty(confinedContextPath))
            {
                var ctxInfo = GetContextScopeInfo(confinedContextPath);
                if (ctxInfo.TypeAliases.Count > 0)
                {
                    trimmed = ExpandLeadingUsingAlias(trimmed, ctxInfo.TypeAliases, out bool expandedGlobal);
                    if (expandedGlobal)
                    {
                        hasGlobal = true;
                    }
                }
            }

            var rawSegments = SplitTopLevelQualifiedSegments(trimmed);
            if (rawSegments.Count == 0)
            {
                return false;
            }

            var parsedSegments = new List<RequestedSegment>(rawSegments.Count);
            foreach (string rawSeg in rawSegments)
            {
                if (!TryParseRequestedSegment(rawSeg, out var seg))
                {
                    return false;
                }
                parsedSegments.Add(seg);
            }

            spec = new RequestedInterfaceSpec
            {
                RawName = interfaceName.Trim(),
                HasGlobalPrefix = hasGlobal,
                Segments = parsedSegments
            };
            return true;
        }

        private static string ExpandLeadingUsingAlias(
            string typeName,
            Dictionary<string, string> aliases,
            out bool expandedGlobal)
        {
            expandedGlobal = false;
            var segments = SplitTopLevelQualifiedSegments(typeName);
            if (segments.Count == 0)
            {
                return typeName;
            }

            string first = segments[0].Trim();
            if (first.IndexOf('<') >= 0 || first.IndexOf('`') >= 0)
            {
                return typeName;
            }

            string cleanFirst = first.TrimStart('@');
            if (!aliases.TryGetValue(cleanFirst, out string? target))
            {
                return typeName;
            }

            string cleanTarget = target.Trim();
            if (cleanTarget.StartsWith("global::", StringComparison.Ordinal))
            {
                expandedGlobal = true;
                cleanTarget = cleanTarget.Substring("global::".Length).TrimStart();
            }

            if (segments.Count == 1)
            {
                return cleanTarget;
            }

            return cleanTarget + "." + string.Join(".", segments.Skip(1));
        }

        private static List<string> SplitTopLevelQualifiedSegments(string name)
        {
            var segments = new List<string>();
            int angle = 0;
            int paren = 0;
            int bracket = 0;
            int start = 0;

            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c == '<') angle++;
                else if (c == '>' && angle > 0) angle--;
                else if (c == '(') paren++;
                else if (c == ')' && paren > 0) paren--;
                else if (c == '[') bracket++;
                else if (c == ']' && bracket > 0) bracket--;
                else if ((c == '.' || c == '+') && angle == 0 && paren == 0 && bracket == 0)
                {
                    segments.Add(name.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }

            if (start < name.Length)
            {
                segments.Add(name.Substring(start).Trim());
            }

            return segments;
        }

        private static bool TryParseRequestedSegment(string rawSeg, out RequestedSegment segment)
        {
            segment = null!;
            if (string.IsNullOrWhiteSpace(rawSeg))
            {
                return false;
            }

            string s = rawSeg.Trim();
            int lt = s.IndexOf('<');
            if (lt >= 0)
            {
                if (!s.EndsWith(">", StringComparison.Ordinal) || lt == 0)
                {
                    return false;
                }

                string id = s.Substring(0, lt).Trim().TrimStart('@');
                int bt = id.IndexOf('`');
                if (bt > 0)
                {
                    id = id.Substring(0, bt);
                }

                if (!PathBoundary.IsValidCSharpIdentifier(id))
                {
                    return false;
                }

                string inner = s.Substring(lt + 1, s.Length - lt - 2);
                var args = string.IsNullOrWhiteSpace(inner)
                    ? new List<string>()
                    : CSharpLexer.SplitTopLevelCommas(inner);

                segment = new RequestedSegment
                {
                    Identifier = id,
                    TypeArguments = args
                };
                return true;
            }

            int backtick = s.IndexOf('`');
            if (backtick > 0)
            {
                string id = s.Substring(0, backtick).Trim().TrimStart('@');
                string arityStr = s.Substring(backtick + 1).Trim();
                if (!PathBoundary.IsValidCSharpIdentifier(id) ||
                    !int.TryParse(arityStr, out int arity) ||
                    arity < 0)
                {
                    return false;
                }

                segment = new RequestedSegment
                {
                    Identifier = id,
                    ExplicitArity = arity
                };
                return true;
            }

            string plainId = s.TrimStart('@');
            if (!PathBoundary.IsValidCSharpIdentifier(plainId))
            {
                return false;
            }

            segment = new RequestedSegment
            {
                Identifier = plainId
            };
            return true;
        }

        private IndexedInterfaceDeclaration? SelectBestInterfaceDeclaration(
            IReadOnlyList<IndexedInterfaceDeclaration> pool,
            RequestedInterfaceSpec requestedSpec,
            string confinedContextPath,
            string canonicalRoot)
        {
            string targetShortName = requestedSpec.Leaf.Identifier;
            ContextFileScopeInfo contextScope = GetContextScopeInfo(confinedContextPath);

            IndexedInterfaceDeclaration? best = null;
            (int QualTier, int ArityTier, int NestingBonus, int ProximityTier, int SharedPrefixDepth, int NegDirectoryHops, int ExactFileNameBonus) bestScore = default;

            foreach (var candidate in pool)
            {
                if (!candidate.ShortName.Equals(targetShortName, StringComparison.Ordinal))
                {
                    continue;
                }

                int qualTier = ComputeQualificationTier(candidate, requestedSpec, contextScope);
                if (qualTier <= 0)
                {
                    continue;
                }

                int arityTier = ComputeArityTier(candidate, requestedSpec);
                if (arityTier <= 0)
                {
                    continue;
                }

                int nestingBonus = requestedSpec.Segments.Count == 1 && candidate.EnclosingTypes.Count == 0 ? 1 : 0;
                var (proxTier, sharedDepth, hops) = ComputeProximityMetrics(candidate.FilePath, confinedContextPath, canonicalRoot);
                int exactFileBonus = Path.GetFileName(candidate.FilePath).Equals($"{targetShortName}.cs", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

                var score = (qualTier, arityTier, nestingBonus, proxTier, sharedDepth, -hops, exactFileBonus);
                if (best == null || CompareCandidateScores(score, bestScore, candidate, best) > 0)
                {
                    best = candidate;
                    bestScore = score;
                }
            }

            return best;
        }

        private static int CompareCandidateScores(
            (int QualTier, int ArityTier, int NestingBonus, int ProximityTier, int SharedPrefixDepth, int NegDirectoryHops, int ExactFileNameBonus) a,
            (int QualTier, int ArityTier, int NestingBonus, int ProximityTier, int SharedPrefixDepth, int NegDirectoryHops, int ExactFileNameBonus) b,
            IndexedInterfaceDeclaration candA,
            IndexedInterfaceDeclaration candB)
        {
            int cmp = a.CompareTo(b);
            if (cmp != 0)
            {
                return cmp;
            }

            int pathCmp = StringComparer.OrdinalIgnoreCase.Compare(candB.FilePath, candA.FilePath);
            if (pathCmp != 0)
            {
                return pathCmp;
            }

            return candB.DeclarationOrder.CompareTo(candA.DeclarationOrder);
        }

        private static int ComputeQualificationTier(
            IndexedInterfaceDeclaration candidate,
            RequestedInterfaceSpec requestedSpec,
            ContextFileScopeInfo contextScope)
        {
            int prefixCount = requestedSpec.Segments.Count - 1;
            if (prefixCount > 0)
            {
                // Build candidate's full qualification chain: Namespace segments + EnclosingTypes
                var nsParts = string.IsNullOrEmpty(candidate.Namespace)
                    ? Array.Empty<string>()
                    : candidate.Namespace.Split('.');

                int totalChainLen = nsParts.Length + candidate.EnclosingTypes.Count;
                if (prefixCount > totalChainLen)
                {
                    return 0;
                }

                if (requestedSpec.HasGlobalPrefix && prefixCount != totalChainLen)
                {
                    return 0;
                }

                // Match requestedSpec.Segments[0 .. prefixCount - 1] against suffix of (nsParts + EnclosingTypes)
                int offset = totalChainLen - prefixCount;
                for (int i = 0; i < prefixCount; i++)
                {
                    var reqSeg = requestedSpec.Segments[i];
                    int chainIdx = offset + i;
                    if (chainIdx < nsParts.Length)
                    {
                        // Namespace segment cannot carry type arguments
                        if (reqSeg.RequestedArity.HasValue && reqSeg.RequestedArity.Value > 0)
                        {
                            return 0;
                        }
                        if (!nsParts[chainIdx].Equals(reqSeg.Identifier, StringComparison.Ordinal))
                        {
                            return 0;
                        }
                    }
                    else
                    {
                        var enc = candidate.EnclosingTypes[chainIdx - nsParts.Length];
                        if (!enc.Name.Equals(reqSeg.Identifier, StringComparison.Ordinal))
                        {
                            return 0;
                        }
                        if (reqSeg.RequestedArity.HasValue && reqSeg.RequestedArity.Value != enc.DeclaredTypeParameters.Count)
                        {
                            return 0;
                        }
                    }
                }

                if (prefixCount == totalChainLen)
                {
                    return 5; // Exact full namespace + enclosing type match
                }

                // Suffix match (e.g. Outer<int>.IInner inside namespace MyApp): boost if remaining namespace prefix is in scope
                string remainingNs = offset <= nsParts.Length
                    ? string.Join(".", nsParts.Take(offset))
                    : string.Empty;

                if (!string.IsNullOrEmpty(remainingNs) && IsNamespaceInContextScope(remainingNs, contextScope))
                {
                    return 4;
                }

                return 3;
            }

            // Unqualified lookup (Segments.Count == 1)
            if (requestedSpec.HasGlobalPrefix)
            {
                return string.IsNullOrEmpty(candidate.Namespace) && candidate.EnclosingTypes.Count == 0 ? 5 : 0;
            }

            if (string.IsNullOrEmpty(candidate.Namespace))
            {
                return 2;
            }

            if (IsInDeclaredOrParentNamespace(candidate.Namespace, contextScope))
            {
                return 4;
            }

            if (contextScope.UsingNamespaces.Contains(candidate.Namespace))
            {
                return 3;
            }

            return 1;
        }

        private static bool IsNamespaceInContextScope(string ns, ContextFileScopeInfo contextScope)
        {
            return IsInDeclaredOrParentNamespace(ns, contextScope) || contextScope.UsingNamespaces.Contains(ns);
        }

        private static bool IsInDeclaredOrParentNamespace(string candidateNs, ContextFileScopeInfo contextScope)
        {
            foreach (string ctxNs in contextScope.DeclaredNamespaces)
            {
                if (ctxNs.Equals(candidateNs, StringComparison.Ordinal) ||
                    ctxNs.StartsWith(candidateNs + ".", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static int ComputeArityTier(IndexedInterfaceDeclaration candidate, RequestedInterfaceSpec requestedSpec)
        {
            var leaf = requestedSpec.Leaf;
            if (leaf.RequestedArity.HasValue)
            {
                return candidate.Arity == leaf.RequestedArity.Value ? 2 : 0;
            }

            // Unparameterized interface name (e.g. "IRepo"): prefer 0-arity interface, allow generic only as fallback
            return candidate.Arity == 0 ? 2 : 1;
        }

        private static (int ProximityTier, int SharedPrefixDepth, int DirectoryHops) ComputeProximityMetrics(
            string candidateFilePath,
            string confinedContextPath,
            string canonicalRoot)
        {
            if (string.IsNullOrEmpty(confinedContextPath))
            {
                return (1, 0, 0);
            }

            if (PathBoundary.PathsEqual(candidateFilePath, confinedContextPath))
            {
                return (5, 1000, 0);
            }

            string? candDir = Path.GetDirectoryName(candidateFilePath);
            string? ctxDir = Path.GetDirectoryName(confinedContextPath);
            if (string.IsNullOrEmpty(candDir) || string.IsNullOrEmpty(ctxDir))
            {
                return (1, 0, 0);
            }

            if (PathBoundary.PathsEqual(candDir, ctxDir))
            {
                return (4, 1000, 0);
            }

            if (!PathBoundary.PathsEqual(ctxDir, canonicalRoot))
            {
                string? parent = Directory.GetParent(ctxDir)?.FullName;
                if (!string.IsNullOrEmpty(parent) && PathBoundary.IsPathWithinRoot(parent, canonicalRoot))
                {
                    if (PathBoundary.PathsEqual(candDir, parent))
                    {
                        return (3, 500, 1);
                    }

                    string siblingServices = Path.Combine(parent, "Services");
                    if (PathBoundary.PathsEqual(candDir, siblingServices))
                    {
                        return (2, 500, 2);
                    }
                }
            }

            string relCand = Path.GetRelativePath(canonicalRoot, candDir);
            string relCtx = Path.GetRelativePath(canonicalRoot, ctxDir);

            string[] candSegs = SplitRelativeDirSegments(relCand);
            string[] ctxSegs = SplitRelativeDirSegments(relCtx);

            int shared = 0;
            int minLen = Math.Min(candSegs.Length, ctxSegs.Length);
            while (shared < minLen && candSegs[shared].Equals(ctxSegs[shared], StringComparison.OrdinalIgnoreCase))
            {
                shared++;
            }

            int hops = (candSegs.Length - shared) + (ctxSegs.Length - shared);
            return (1, shared, hops);
        }

        private static string[] SplitRelativeDirSegments(string relDir)
        {
            if (string.IsNullOrEmpty(relDir) || relDir == ".")
            {
                return Array.Empty<string>();
            }

            return relDir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        }

        private sealed class EffectiveInterfaceBody
        {
            public IndexedInterfaceDeclaration Declaration { get; init; } = null!;
            public string BodyStripped { get; init; } = string.Empty;
            public string BodyMasked { get; init; } = string.Empty;
            public Dictionary<string, string>? TypeParamMap { get; init; }
            public int Depth { get; init; }
        }

        private List<EffectiveInterfaceBody> CollectEffectiveInterfaceBodies(
            IndexedInterfaceDeclaration rootDecl,
            RequestedInterfaceSpec rootSpec,
            IReadOnlyList<IndexedInterfaceDeclaration> pool,
            Func<string, string, IndexedInterfaceDeclaration?> resolveBaseDeclaration,
            Func<string, ScannedSource?>? customScannedProvider = null)
        {
            var results = new List<EffectiveInterfaceBody>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<(IndexedInterfaceDeclaration Decl, RequestedInterfaceSpec Spec, Dictionary<string, string>? InheritedEnclosingMap, int Depth)>();

            queue.Enqueue((rootDecl, rootSpec, null, 0));

            while (queue.Count > 0)
            {
                var (currentDecl, currentSpec, inheritedEnclosingMap, depth) = queue.Dequeue();
                if (depth > MaxInheritanceDepth)
                {
                    continue;
                }

                string visitKey = $"{currentDecl.LogicalIdentityKey}<{BuildCanonicalSpecArgsKey(currentSpec, inheritedEnclosingMap)}>";
                if (!visited.Add(visitKey))
                {
                    continue;
                }

                // Aggregate all partial declarations sharing the same logical interface identity
                var partialParts = GetOrderedPartialDeclarations(currentDecl, pool);
                var discoveredBaseSpecs = new List<(string InstantiatedBaseName, string BaseContextFile, Dictionary<string, string>? EnclosingMap)>();

                foreach (var part in partialParts)
                {
                    ScannedSource? scanned = customScannedProvider != null
                        ? customScannedProvider(part.FilePath)
                        : GetOrScanFileContent(part.FilePath);

                    if (scanned == null)
                    {
                        continue;
                    }

                    string stripped = scanned.Value.CommentStripped;
                    string masked = scanned.Value.CommentsAndLiteralsMasked;
                    if (part.BodyStart < 0 || part.BodyStart + part.BodyLength > masked.Length)
                    {
                        continue;
                    }

                    var partTypeMap = BuildTypeMapForDeclaration(part, currentSpec, inheritedEnclosingMap);
                    var enclosingOnlyMap = ExtractEnclosingTypeMap(part, partTypeMap);

                    results.Add(new EffectiveInterfaceBody
                    {
                        Declaration = part,
                        BodyStripped = stripped.Substring(part.BodyStart, part.BodyLength),
                        BodyMasked = masked.Substring(part.BodyStart, part.BodyLength),
                        TypeParamMap = partTypeMap,
                        Depth = depth
                    });

                    foreach (string rawBase in part.BaseInterfaces)
                    {
                        string instantiatedBase = partTypeMap != null && partTypeMap.Count > 0
                            ? SubstituteTypeParameters(rawBase, partTypeMap)
                            : rawBase;

                        discoveredBaseSpecs.Add((instantiatedBase, part.FilePath, enclosingOnlyMap));
                    }
                }

                if (depth + 1 <= MaxInheritanceDepth)
                {
                    foreach (var (instantiatedBase, baseContextFile, enclosingMap) in discoveredBaseSpecs)
                    {
                        var baseDecl = resolveBaseDeclaration(instantiatedBase, baseContextFile);
                        if (baseDecl != null && TryParseRequestedInterfaceSpec(instantiatedBase, baseContextFile, out var baseSpec))
                        {
                            queue.Enqueue((baseDecl, baseSpec, enclosingMap, depth + 1));
                        }
                    }
                }
            }

            return results;
        }

        private static string BuildCanonicalSpecArgsKey(RequestedInterfaceSpec spec, Dictionary<string, string>? inheritedEnclosingMap)
        {
            var sb = new StringBuilder();
            foreach (var seg in spec.Segments)
            {
                if (seg.TypeArguments != null && seg.TypeArguments.Count > 0)
                {
                    sb.Append(seg.Identifier).Append('<').Append(string.Join(",", seg.TypeArguments)).Append(">.");
                }
            }
            if (inheritedEnclosingMap != null && inheritedEnclosingMap.Count > 0)
            {
                foreach (var kvp in inheritedEnclosingMap.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    sb.Append('|').Append(kvp.Key).Append('=').Append(kvp.Value);
                }
            }
            return sb.ToString();
        }

        private static List<IndexedInterfaceDeclaration> GetOrderedPartialDeclarations(
            IndexedInterfaceDeclaration primary,
            IReadOnlyList<IndexedInterfaceDeclaration> pool)
        {
            var parts = new List<IndexedInterfaceDeclaration> { primary };
            foreach (var candidate in pool)
            {
                if (ReferenceEquals(candidate, primary))
                {
                    continue;
                }

                if (candidate.LogicalIdentityKey.Equals(primary.LogicalIdentityKey, StringComparison.Ordinal) &&
                    (primary.IsPartial || candidate.IsPartial))
                {
                    parts.Add(candidate);
                }
            }

            if (parts.Count > 1)
            {
                parts.Sort((a, b) =>
                {
                    bool aSameFile = PathBoundary.PathsEqual(a.FilePath, primary.FilePath);
                    bool bSameFile = PathBoundary.PathsEqual(b.FilePath, primary.FilePath);
                    if (aSameFile != bSameFile)
                    {
                        return aSameFile ? -1 : 1;
                    }

                    int pathCmp = StringComparer.OrdinalIgnoreCase.Compare(a.FilePath, b.FilePath);
                    if (pathCmp != 0)
                    {
                        return pathCmp;
                    }

                    return a.DeclarationOrder.CompareTo(b.DeclarationOrder);
                });
            }

            return parts;
        }

        private static Dictionary<string, string>? BuildTypeMapForDeclaration(
            IndexedInterfaceDeclaration decl,
            RequestedInterfaceSpec spec,
            Dictionary<string, string>? inheritedEnclosingMap)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);

            if (inheritedEnclosingMap != null)
            {
                foreach (var kvp in inheritedEnclosingMap)
                {
                    map[kvp.Key] = kvp.Value;
                }
            }

            // Map enclosing outer type parameters from matching prefix segments (right-to-left)
            int prefixCount = spec.Segments.Count - 1;
            int encIdx = decl.EnclosingTypes.Count - 1;
            int segIdx = prefixCount - 1;
            while (encIdx >= 0 && segIdx >= 0)
            {
                var enc = decl.EnclosingTypes[encIdx];
                var reqSeg = spec.Segments[segIdx];
                if (enc.Name.Equals(reqSeg.Identifier, StringComparison.Ordinal) &&
                    reqSeg.TypeArguments != null &&
                    reqSeg.TypeArguments.Count == enc.DeclaredTypeParameters.Count)
                {
                    for (int i = 0; i < enc.DeclaredTypeParameters.Count; i++)
                    {
                        string tp = enc.DeclaredTypeParameters[i];
                        string arg = reqSeg.TypeArguments[i].Trim();
                        if (!tp.Equals(arg, StringComparison.Ordinal))
                        {
                            map[tp] = arg;
                        }
                        else
                        {
                            map.Remove(tp);
                        }
                    }
                }
                encIdx--;
                segIdx--;
            }

            // Map leaf interface's own declared type parameters
            var leafArgs = spec.Leaf.TypeArguments;
            if (leafArgs != null && leafArgs.Count == decl.DeclaredTypeParameters.Count)
            {
                for (int i = 0; i < decl.DeclaredTypeParameters.Count; i++)
                {
                    string tp = decl.DeclaredTypeParameters[i];
                    string arg = leafArgs[i].Trim();
                    if (!tp.Equals(arg, StringComparison.Ordinal))
                    {
                        map[tp] = arg;
                    }
                    else
                    {
                        map.Remove(tp);
                    }
                }
            }

            return map.Count > 0 ? map : null;
        }

        private static Dictionary<string, string>? ExtractEnclosingTypeMap(
            IndexedInterfaceDeclaration decl,
            Dictionary<string, string>? fullMap)
        {
            if (fullMap == null || decl.EnclosingTypes.Count == 0)
            {
                return null;
            }

            var encMap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var enc in decl.EnclosingTypes)
            {
                foreach (string tp in enc.DeclaredTypeParameters)
                {
                    if (fullMap.TryGetValue(tp, out string? val))
                    {
                        encMap[tp] = val;
                    }
                }
            }

            return encMap.Count > 0 ? encMap : null;
        }

        private static List<IndexedInterfaceDeclaration> ParseInterfaceDeclarationsInSource(
            string filePath,
            ScannedSource scanned)
        {
            var results = new List<IndexedInterfaceDeclaration>();
            string masked = scanned.CommentsAndLiteralsMasked;
            string stripped = scanned.CommentStripped;
            int len = masked.Length;

            var stack = new Stack<(int Cursor, int End, string Namespace, List<EnclosingTypeSpec> EnclosingTypes, int Depth)>();
            stack.Push((0, len, string.Empty, new List<EnclosingTypeSpec>(), 0));

            int declOrder = 0;

            while (stack.Count > 0)
            {
                var frame = stack.Pop();
                int i = frame.Cursor;
                int end = frame.End;
                string currentNs = frame.Namespace;
                var enclosing = frame.EnclosingTypes;
                int depth = frame.Depth;

                bool sawPartial = false;

                while (i < end)
                {
                    char c = masked[i];
                    if (char.IsWhiteSpace(c))
                    {
                        i++;
                        continue;
                    }

                    if (c == '[')
                    {
                        i = CSharpLexer.SkipBalanced(masked, i, end, '[', ']');
                        continue;
                    }

                    if (c == ';')
                    {
                        sawPartial = false;
                        i++;
                        continue;
                    }

                    if (c == '{')
                    {
                        sawPartial = false;
                        int skipClose = CSharpLexer.FindMatchingBrace(masked, i);
                        i = skipClose > i && skipClose < end ? skipClose + 1 : end;
                        continue;
                    }

                    if (CSharpLexer.IsIdentifierStart(c))
                    {
                        int wEnd = CSharpLexer.ReadWord(masked, i, end);
                        string word = masked.Substring(i, wEnd - i);

                        if (word == "partial")
                        {
                            sawPartial = true;
                            i = wEnd;
                            continue;
                        }

                        if (word == "namespace")
                        {
                            sawPartial = false;
                            int nsPos = CSharpLexer.SkipWhitespace(masked, wEnd, end);
                            int delim = nsPos;
                            while (delim < end && masked[delim] != '{' && masked[delim] != ';')
                            {
                                delim++;
                            }

                            if (delim >= end)
                            {
                                break;
                            }

                            string nsIdent = NormalizeQualifiedIdentifier(stripped.Substring(nsPos, delim - nsPos));
                            string nextNs = CombineNamespace(currentNs, nsIdent);

                            if (masked[delim] == ';')
                            {
                                currentNs = nextNs;
                                i = delim + 1;
                                continue;
                            }

                            int nsClose = CSharpLexer.FindMatchingBrace(masked, delim);
                            int innerEnd = nsClose > delim && nsClose < end ? nsClose : end;
                            int resumePos = nsClose > delim && nsClose < end ? nsClose + 1 : end;

                            if (depth + 1 <= CSharpLexer.MaxScopeNestingDepth)
                            {
                                if (resumePos < end)
                                {
                                    stack.Push((resumePos, end, currentNs, enclosing, depth));
                                }
                                stack.Push((delim + 1, innerEnd, nextNs, enclosing, depth + 1));
                                break;
                            }

                            i = resumePos;
                            continue;
                        }

                        if (word == "class" || word == "struct" || word == "record" || word == "interface")
                        {
                            bool isPartialDecl = sawPartial;
                            sawPartial = false;

                            string kind = word;
                            int cur = CSharpLexer.SkipWhitespace(masked, wEnd, end);

                            if (kind == "record" && cur < end && CSharpLexer.IsIdentifierStart(masked[cur]))
                            {
                                int nextWordEnd = CSharpLexer.ReadWord(masked, cur, end);
                                string nextWord = masked.Substring(cur, nextWordEnd - cur);
                                if (nextWord == "class" || nextWord == "struct")
                                {
                                    cur = CSharpLexer.SkipWhitespace(masked, nextWordEnd, end);
                                }
                            }

                            if (cur >= end || !CSharpLexer.IsIdentifierStart(masked[cur]))
                            {
                                i = wEnd;
                                continue;
                            }

                            int idEnd = CSharpLexer.ReadWord(masked, cur, end);
                            string typeName = stripped.Substring(cur, idEnd - cur).Trim().TrimStart('@');
                            cur = CSharpLexer.SkipWhitespace(masked, idEnd, end);

                            var declaredTypeParams = new List<string>();
                            if (cur < end && masked[cur] == '<')
                            {
                                int gtEnd = CSharpLexer.SkipBalanced(masked, cur, end, '<', '>');
                                if (gtEnd > cur + 1)
                                {
                                    string rawTypeParams = stripped.Substring(cur + 1, gtEnd - cur - 2);
                                    declaredTypeParams = ParseDeclaredTypeParameterNames(rawTypeParams);
                                    cur = CSharpLexer.SkipWhitespace(masked, gtEnd, end);
                                }
                            }

                            // Optional primary constructor parameters on class/struct/record
                            if (kind != "interface" && cur < end && masked[cur] == '(')
                            {
                                cur = CSharpLexer.SkipBalanced(masked, cur, end, '(', ')');
                                cur = CSharpLexer.SkipWhitespace(masked, cur, end);
                            }

                            int headerStart = cur;
                            int openBrace = FindTypeBodyOpenBraceOrSemicolon(masked, cur, end, out bool endedWithSemicolon);
                            if (endedWithSemicolon)
                            {
                                i = openBrace + 1;
                                continue;
                            }

                            if (openBrace < 0)
                            {
                                break;
                            }

                            int closeBrace = CSharpLexer.FindMatchingBrace(masked, openBrace);
                            int bodyEnd = closeBrace > openBrace && closeBrace <= end ? closeBrace : end;
                            int resumeAfterType = closeBrace > openBrace && closeBrace < end ? closeBrace + 1 : end;

                            if (kind == "interface")
                            {
                                var baseInterfaces = ParseInterfaceBaseList(
                                    stripped.Substring(headerStart, openBrace - headerStart),
                                    masked.Substring(headerStart, openBrace - headerStart));

                                results.Add(new IndexedInterfaceDeclaration
                                {
                                    FilePath = filePath,
                                    ShortName = typeName,
                                    Namespace = currentNs,
                                    EnclosingTypes = new List<EnclosingTypeSpec>(enclosing),
                                    DeclaredTypeParameters = declaredTypeParams,
                                    IsPartial = isPartialDecl,
                                    BaseInterfaces = baseInterfaces,
                                    BodyStart = openBrace + 1,
                                    BodyLength = Math.Max(0, bodyEnd - openBrace - 1),
                                    DeclarationOrder = declOrder++,
                                    LogicalIdentityKey = BuildLogicalIdentityKey(currentNs, enclosing, typeName, declaredTypeParams.Count)
                                });
                            }

                            if (depth + 1 <= CSharpLexer.MaxScopeNestingDepth)
                            {
                                var childEnclosing = new List<EnclosingTypeSpec>(enclosing.Count + 1);
                                childEnclosing.AddRange(enclosing);
                                childEnclosing.Add(new EnclosingTypeSpec
                                {
                                    Name = typeName,
                                    DeclaredTypeParameters = declaredTypeParams
                                });

                                if (resumeAfterType < end)
                                {
                                    stack.Push((resumeAfterType, end, currentNs, enclosing, depth));
                                }
                                stack.Push((openBrace + 1, bodyEnd, currentNs, childEnclosing, depth + 1));
                                break;
                            }

                            i = resumeAfterType;
                            continue;
                        }

                        if (!MemberLeadingModifiers.Contains(word))
                        {
                            sawPartial = false;
                        }

                        i = wEnd;
                        continue;
                    }

                    i++;
                }
            }

            return results;
        }

        private static string BuildLogicalIdentityKey(
            string ns,
            List<EnclosingTypeSpec> enclosing,
            string shortName,
            int arity)
        {
            var sb = new StringBuilder();
            sb.Append(ns).Append('|');
            for (int i = 0; i < enclosing.Count; i++)
            {
                if (i > 0) sb.Append('+');
                sb.Append(enclosing[i].Name).Append('`').Append(enclosing[i].DeclaredTypeParameters.Count);
            }
            sb.Append('|').Append(shortName).Append('`').Append(arity);
            return sb.ToString();
        }

        private static List<string> ParseDeclaredTypeParameterNames(string rawTypeParams)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(rawTypeParams))
            {
                return list;
            }

            string masked = CSharpLexer.MaskCommentsAndLiterals(rawTypeParams);
            foreach (string part in SplitCommaSlices(rawTypeParams, masked))
            {
                string mPart = CSharpLexer.MaskCommentsAndLiterals(part);
                int pos = 0;
                while (pos < mPart.Length)
                {
                    pos = CSharpLexer.SkipWhitespace(mPart, pos, mPart.Length);
                    if (pos >= mPart.Length) break;
                    if (mPart[pos] == '[')
                    {
                        pos = CSharpLexer.SkipBalanced(mPart, pos, mPart.Length, '[', ']');
                        continue;
                    }
                    if (CSharpLexer.IsIdentifierStart(mPart[pos]))
                    {
                        int wEnd = CSharpLexer.ReadWord(mPart, pos, mPart.Length);
                        string word = mPart.Substring(pos, wEnd - pos);
                        if (word == "in" || word == "out")
                        {
                            pos = wEnd;
                            continue;
                        }
                    }
                    break;
                }

                string tpName = part.Substring(pos).Trim().TrimStart('@');
                if (PathBoundary.IsValidCSharpIdentifier(tpName))
                {
                    list.Add(tpName);
                }
            }

            return list;
        }

        private static int FindTypeBodyOpenBraceOrSemicolon(string masked, int start, int end, out bool endedWithSemicolon)
        {
            endedWithSemicolon = false;
            int angle = 0;
            int paren = 0;
            int bracket = 0;

            for (int i = start; i < end; i++)
            {
                char c = masked[i];
                if (c == '<') angle++;
                else if (c == '>' && angle > 0) angle--;
                else if (c == '(') paren++;
                else if (c == ')' && paren > 0) paren--;
                else if (c == '[') bracket++;
                else if (c == ']' && bracket > 0) bracket--;
                else if (angle == 0 && paren == 0 && bracket == 0)
                {
                    if (c == '{')
                    {
                        return i;
                    }
                    if (c == ';')
                    {
                        endedWithSemicolon = true;
                        return i;
                    }
                }
            }

            return -1;
        }

        private static List<string> ParseInterfaceBaseList(string headerStripped, string headerMasked)
        {
            var bases = new List<string>();
            if (string.IsNullOrWhiteSpace(headerMasked))
            {
                return bases;
            }

            int colon = -1;
            int angle = 0;
            int paren = 0;
            int bracket = 0;

            for (int i = 0; i < headerMasked.Length; i++)
            {
                char c = headerMasked[i];
                if (c == '<') angle++;
                else if (c == '>' && angle > 0) angle--;
                else if (c == '(') paren++;
                else if (c == ')' && paren > 0) paren--;
                else if (c == '[') bracket++;
                else if (c == ']' && bracket > 0) bracket--;
                else if (c == ':' && angle == 0 && paren == 0 && bracket == 0)
                {
                    // Ignore '::' inside global::
                    if (i + 1 < headerMasked.Length && headerMasked[i + 1] == ':')
                    {
                        i++;
                        continue;
                    }
                    colon = i;
                    break;
                }
            }

            if (colon < 0)
            {
                return bases;
            }

            // Cut off at top-level 'where' constraint clause if present
            int end = headerMasked.Length;
            angle = 0;
            paren = 0;
            bracket = 0;
            for (int i = colon + 1; i < headerMasked.Length; i++)
            {
                char c = headerMasked[i];
                if (c == '<') angle++;
                else if (c == '>' && angle > 0) angle--;
                else if (c == '(') paren++;
                else if (c == ')' && paren > 0) paren--;
                else if (c == '[') bracket++;
                else if (c == ']' && bracket > 0) bracket--;
                else if (angle == 0 && paren == 0 && bracket == 0 && CSharpLexer.IsIdentifierStart(c))
                {
                    int wEnd = CSharpLexer.ReadWord(headerMasked, i, headerMasked.Length);
                    if (headerMasked.Substring(i, wEnd - i) == "where")
                    {
                        end = i;
                        break;
                    }
                    i = wEnd - 1;
                }
            }

            if (end <= colon + 1)
            {
                return bases;
            }

            string baseSliceStripped = headerStripped.Substring(colon + 1, end - colon - 1);
            string baseSliceMasked = headerMasked.Substring(colon + 1, end - colon - 1);

            foreach (string rawBase in SplitCommaSlices(baseSliceStripped, baseSliceMasked))
            {
                string collapsed = NormalizeReturnType(rawBase);
                if (!string.IsNullOrWhiteSpace(collapsed) && PathBoundary.IsValidTypeOrInterfaceName(collapsed))
                {
                    bases.Add(collapsed);
                }
            }

            return bases;
        }

        private static string NormalizeQualifiedIdentifier(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(raw.Length);
            foreach (char c in raw)
            {
                if (!char.IsWhiteSpace(c) && c != '@')
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        private static string CombineNamespace(string outerNs, string innerNs)
        {
            if (string.IsNullOrEmpty(outerNs)) return innerNs;
            if (string.IsNullOrEmpty(innerNs)) return outerNs;
            return $"{outerNs}.{innerNs}";
        }

        private static bool ContainsInterfaceDeclaration(string maskedCode, string interfaceName)
        {
            string shortName = GetShortInterfaceName(interfaceName);
            if (string.IsNullOrEmpty(shortName))
            {
                return false;
            }

            return Regex.IsMatch(maskedCode, $@"\binterface\s+@?{Regex.Escape(shortName)}\b");
        }

        private static string GetShortInterfaceName(string interfaceName)
        {
            if (!PathBoundary.IsValidTypeOrInterfaceName(interfaceName))
            {
                return string.Empty;
            }

            var segments = CSharpLexer.SplitQualifiedTypeSegments(interfaceName);
            string candidate = segments.Count > 0
                ? segments[segments.Count - 1].TrimStart('@')
                : CSharpLexer.StripGenericArity(interfaceName).TrimStart('@');

            int backtickIdx = candidate.IndexOf('`');
            if (backtickIdx > 0)
            {
                candidate = candidate.Substring(0, backtickIdx);
            }

            return PathBoundary.IsValidCSharpIdentifier(candidate) ? candidate : string.Empty;
        }

        public List<InterfaceMemberInfo> ExtractRequiredMembersFromInterfaceSource(
            string sourceCode,
            string interfaceName)
        {
            if (string.IsNullOrWhiteSpace(sourceCode) || string.IsNullOrWhiteSpace(interfaceName))
            {
                return new List<InterfaceMemberInfo>();
            }

            var scanned = CSharpLexer.ScanInternal(sourceCode, preserveQuoteDelimiters: false, recordScan: false);
            return ExtractRequiredMembersFromScannedSource(scanned, interfaceName);
        }

        private List<InterfaceMemberInfo> ExtractRequiredMembersFromScannedSource(
            ScannedSource scanned,
            string interfaceName)
        {
            if (!TryParseRequestedInterfaceSpec(interfaceName, string.Empty, out var requestedSpec))
            {
                return new List<InterfaceMemberInfo>();
            }

            const string syntheticPath = "__source__.cs";
            var pool = ParseInterfaceDeclarationsInSource(syntheticPath, scanned);
            if (pool.Count == 0)
            {
                return new List<InterfaceMemberInfo>();
            }

            var primaryDecl = SelectBestInterfaceDeclaration(pool, requestedSpec, string.Empty, string.Empty);
            if (primaryDecl == null)
            {
                return new List<InterfaceMemberInfo>();
            }

            var effectiveBodies = CollectEffectiveInterfaceBodies(
                primaryDecl,
                requestedSpec,
                pool,
                (baseName, _) =>
                {
                    if (!TryParseRequestedInterfaceSpec(baseName, string.Empty, out var baseSpec))
                    {
                        return null;
                    }
                    return SelectBestInterfaceDeclaration(pool, baseSpec, string.Empty, string.Empty);
                },
                _ => scanned);

            return ExtractRequiredMembersFromEffectiveBodies(effectiveBodies);
        }

        private static List<InterfaceMemberInfo> ExtractRequiredMembersFromEffectiveBodies(
            List<EffectiveInterfaceBody> effectiveBodies)
        {
            var members = new List<InterfaceMemberInfo>();
            var byKey = new Dictionary<string, InterfaceMemberInfo>(StringComparer.Ordinal);

            foreach (var body in effectiveBodies)
            {
                var declarations = SplitInterfaceDeclarations(body.BodyStripped, body.BodyMasked);
                foreach (var (declStripped, declMasked) in declarations)
                {
                    if (!TryParseAnyInterfaceMember(declStripped, declMasked, body.TypeParamMap, out var member, out bool isDefaultImplemented) ||
                        isDefaultImplemented)
                    {
                        continue;
                    }

                    string key = CSharpSourceSanitizer.BuildMemberIdentityKey(member);
                    if (byKey.TryGetValue(key, out var existing))
                    {
                        // Merge split accessors across partial or base interface declarations (e.g. IBase { get; } + IDerived { set; })
                        if (existing.IsProperty || existing.IsIndexer)
                        {
                            existing.HasGetter |= member.HasGetter;
                            existing.HasSetter |= member.HasSetter;
                            existing.HasInit |= member.HasInit;
                        }
                        continue;
                    }

                    byKey[key] = member;
                    members.Add(member);
                }
            }

            return members;
        }

        public InterfaceMemberInfo? ExtractMemberFromInterfaceSource(
            string sourceCode,
            string interfaceName,
            string memberName,
            string expectedParamTypes)
        {
            if (string.IsNullOrWhiteSpace(sourceCode) || string.IsNullOrWhiteSpace(memberName))
            {
                return null;
            }

            var scanned = CSharpLexer.Scan(sourceCode);
            return ExtractMemberFromScannedSource(scanned, interfaceName, memberName, expectedParamTypes);
        }

        private InterfaceMemberInfo? ExtractMemberFromScannedSource(
            ScannedSource scanned,
            string interfaceName,
            string memberName,
            string expectedParamTypes)
        {
            if (string.IsNullOrWhiteSpace(memberName))
            {
                return null;
            }

            if (TryParseRequestedInterfaceSpec(interfaceName, string.Empty, out var requestedSpec))
            {
                const string syntheticPath = "__source__.cs";
                var pool = ParseInterfaceDeclarationsInSource(syntheticPath, scanned);
                var primaryDecl = SelectBestInterfaceDeclaration(pool, requestedSpec, string.Empty, string.Empty);
                if (primaryDecl != null)
                {
                    var effectiveBodies = CollectEffectiveInterfaceBodies(
                        primaryDecl,
                        requestedSpec,
                        pool,
                        (baseName, _) =>
                        {
                            if (!TryParseRequestedInterfaceSpec(baseName, string.Empty, out var baseSpec))
                            {
                                return null;
                            }
                            return SelectBestInterfaceDeclaration(pool, baseSpec, string.Empty, string.Empty);
                        },
                        _ => scanned);

                    return ExtractMemberFromEffectiveBodies(effectiveBodies, memberName, expectedParamTypes);
                }
            }

            // Fallback slice scan if sourceCode is an bare interface body snippet without an 'interface' header
            var fallbackBodies = new List<EffectiveInterfaceBody>
            {
                new EffectiveInterfaceBody
                {
                    BodyStripped = scanned.CommentStripped,
                    BodyMasked = scanned.CommentsAndLiteralsMasked,
                    TypeParamMap = null,
                    Depth = 0
                }
            };
            return ExtractMemberFromEffectiveBodies(fallbackBodies, memberName, expectedParamTypes);
        }

        private static InterfaceMemberInfo? ExtractMemberFromEffectiveBodies(
            List<EffectiveInterfaceBody> effectiveBodies,
            string memberName,
            string expectedParamTypes)
        {
            bool isIndexerLookup = memberName.Equals("this", StringComparison.Ordinal) ||
                                   TryExtractIndexerParamsFromMemberName(memberName, out _);

            if (isIndexerLookup)
            {
                string effectiveIndexerParams = expectedParamTypes;
                if (string.IsNullOrWhiteSpace(effectiveIndexerParams) &&
                    TryExtractIndexerParamsFromMemberName(memberName, out string extractedIdxParams))
                {
                    effectiveIndexerParams = extractedIdxParams;
                }

                InterfaceMemberInfo? exactIndexer = null;
                InterfaceMemberInfo? fallbackIndexer = null;

                foreach (var body in effectiveBodies)
                {
                    var declarations = SplitInterfaceDeclarations(body.BodyStripped, body.BodyMasked);
                    foreach (var (declStripped, declMasked) in declarations)
                    {
                        if (TryParseIndexerDeclaration(declStripped, declMasked, body.TypeParamMap, out var idxInfo, out bool isDefaultImpl))
                        {
                            if (MatchesParameterTypes(idxInfo.ParameterList, effectiveIndexerParams))
                            {
                                if (exactIndexer == null)
                                {
                                    exactIndexer = idxInfo;
                                }
                                else if (!isDefaultImpl)
                                {
                                    exactIndexer.HasGetter |= idxInfo.HasGetter;
                                    exactIndexer.HasSetter |= idxInfo.HasSetter;
                                    exactIndexer.HasInit |= idxInfo.HasInit;
                                }
                            }
                            else if (!isDefaultImpl && string.IsNullOrWhiteSpace(effectiveIndexerParams))
                            {
                                fallbackIndexer ??= idxInfo;
                            }
                        }
                    }
                }

                return exactIndexer ?? fallbackIndexer;
            }

            string targetBaseMemberName = CSharpLexer.StripGenericArity(memberName).TrimStart('@');
            int? targetMethodGenericArity = GetMethodGenericArity(memberName);

            InterfaceMemberInfo? exactAbstractMethod = null;
            InterfaceMemberInfo? exactDimMethod = null;
            InterfaceMemberInfo? fallbackMethod = null;

            foreach (var body in effectiveBodies)
            {
                var declarations = SplitInterfaceDeclarations(body.BodyStripped, body.BodyMasked);
                foreach (var (declStripped, declMasked) in declarations)
                {
                    if (TryParseMethodDeclaration(declStripped, declMasked, targetBaseMemberName, body.TypeParamMap, out var methodInfo, out int methodArity, out bool isDim))
                    {
                        if (targetMethodGenericArity.HasValue && targetMethodGenericArity.Value != methodArity)
                        {
                            continue;
                        }

                        if (MatchesParameterTypes(methodInfo.ParameterList, expectedParamTypes))
                        {
                            if (!isDim)
                            {
                                exactAbstractMethod ??= methodInfo;
                                break;
                            }
                            exactDimMethod ??= methodInfo;
                        }
                        else if (!isDim)
                        {
                            fallbackMethod ??= methodInfo;
                        }
                    }
                }

                if (exactAbstractMethod != null)
                {
                    return exactAbstractMethod;
                }
            }

            if (exactDimMethod != null)
            {
                return exactDimMethod;
            }

            // Check properties and events across partial parts + base interfaces before falling back to an overload-mismatched method
            InterfaceMemberInfo? matchedProperty = null;
            foreach (var body in effectiveBodies)
            {
                var declarations = SplitInterfaceDeclarations(body.BodyStripped, body.BodyMasked);
                foreach (var (declStripped, declMasked) in declarations)
                {
                    if (TryParsePropertyDeclaration(declStripped, declMasked, targetBaseMemberName, body.TypeParamMap, out var propInfo, out bool isDimProp))
                    {
                        if (matchedProperty == null)
                        {
                            matchedProperty = propInfo;
                        }
                        else if (!isDimProp)
                        {
                            matchedProperty.HasGetter |= propInfo.HasGetter;
                            matchedProperty.HasSetter |= propInfo.HasSetter;
                            matchedProperty.HasInit |= propInfo.HasInit;
                        }
                    }
                }
            }

            if (matchedProperty != null)
            {
                return matchedProperty;
            }

            foreach (var body in effectiveBodies)
            {
                var declarations = SplitInterfaceDeclarations(body.BodyStripped, body.BodyMasked);
                foreach (var (declStripped, declMasked) in declarations)
                {
                    if (TryParseEventDeclaration(declStripped, declMasked, targetBaseMemberName, body.TypeParamMap, out var eventInfo, out _))
                    {
                        return eventInfo;
                    }
                }
            }

            return fallbackMethod;
        }

        private static int? GetMethodGenericArity(string memberName)
        {
            int lt = memberName.IndexOf('<');
            int gt = memberName.LastIndexOf('>');
            if (lt > 0 && gt > lt)
            {
                string inner = memberName.Substring(lt + 1, gt - lt - 1);
                return string.IsNullOrWhiteSpace(inner) ? 0 : CSharpLexer.SplitTopLevelCommas(inner).Count;
            }
            return null;
        }

        private static List<(string Stripped, string Masked)> SplitInterfaceDeclarations(string bodyStripped, string bodyMasked)
        {
            var results = new List<(string Stripped, string Masked)>();
            int len = bodyMasked.Length;
            int declStart = 0;
            int braceDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;

            for (int i = 0; i < len; i++)
            {
                char c = bodyMasked[i];
                switch (c)
                {
                    case '(':
                        parenDepth++;
                        break;
                    case ')':
                        if (parenDepth > 0) parenDepth--;
                        break;
                    case '[':
                        bracketDepth++;
                        break;
                    case ']':
                        if (bracketDepth > 0) bracketDepth--;
                        break;
                    case '{':
                        if (parenDepth == 0 && bracketDepth == 0) braceDepth++;
                        break;
                    case '}':
                        if (parenDepth == 0 && bracketDepth == 0 && braceDepth > 0)
                        {
                            braceDepth--;
                            if (braceDepth == 0)
                            {
                                // Check for trailing '= initializer;' only if present, otherwise finalize block declaration
                                AddTrimmedSlice(results, bodyStripped, bodyMasked, declStart, i + 1);
                                declStart = i + 1;
                            }
                        }
                        break;
                    case ';':
                        if (braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                        {
                            AddTrimmedSlice(results, bodyStripped, bodyMasked, declStart, i + 1);
                            declStart = i + 1;
                        }
                        break;
                }
            }

            return results;
        }

        private static void AddTrimmedSlice(
            List<(string Stripped, string Masked)> list,
            string stripped,
            string masked,
            int start,
            int end)
        {
            while (start < end && char.IsWhiteSpace(masked[start])) start++;
            while (end > start && char.IsWhiteSpace(masked[end - 1])) end--;

            if (end > start)
            {
                list.Add((
                    stripped.Substring(start, end - start),
                    masked.Substring(start, end - start)));
            }
        }

        private static int SkipAttributesAndMemberModifiers(
            string declMasked,
            out bool isEvent,
            out bool isStatic,
            out bool isPrivate,
            out bool isNestedTypeOrConst)
        {
            isEvent = false;
            isStatic = false;
            isPrivate = false;
            isNestedTypeOrConst = false;

            int pos = 0;
            int len = declMasked.Length;

            while (pos < len)
            {
                pos = CSharpLexer.SkipWhitespace(declMasked, pos, len);
                if (pos >= len) break;

                if (declMasked[pos] == '[')
                {
                    pos = CSharpLexer.SkipBalanced(declMasked, pos, len, '[', ']');
                    continue;
                }

                if (CSharpLexer.IsIdentifierStart(declMasked[pos]))
                {
                    int wordEnd = CSharpLexer.ReadWord(declMasked, pos, len);
                    string word = declMasked.Substring(pos, wordEnd - pos);

                    if (word == "event")
                    {
                        isEvent = true;
                        pos = wordEnd;
                        continue;
                    }

                    if (word == "const" || word == "operator" || TypeDeclarationKeywords.Contains(word))
                    {
                        isNestedTypeOrConst = true;
                        return pos;
                    }

                    if (MemberLeadingModifiers.Contains(word))
                    {
                        if (word == "static") isStatic = true;
                        if (word == "private") isPrivate = true;
                        pos = wordEnd;
                        continue;
                    }

                    // Handle 'ref readonly' or 'ref' return modifier ONLY if followed by another type token + member name
                    if (word == "ref")
                    {
                        int afterRef = CSharpLexer.SkipWhitespace(declMasked, wordEnd, len);
                        if (afterRef < len && CSharpLexer.IsIdentifierStart(declMasked[afterRef]))
                        {
                            // Keep 'ref' / 'ref readonly' inside returnType if needed, or stop modifier stripping here
                            break;
                        }
                    }
                }

                break;
            }

            return CSharpLexer.SkipWhitespace(declMasked, pos, len);
        }

        private static bool TryParseAnyInterfaceMember(
            string declStripped,
            string declMasked,
            Dictionary<string, string>? typeParamMap,
            out InterfaceMemberInfo info,
            out bool isDefaultImplemented)
        {
            if (TryParseEventDeclaration(declStripped, declMasked, null, typeParamMap, out info, out isDefaultImplemented))
            {
                return true;
            }

            if (TryParseIndexerDeclaration(declStripped, declMasked, typeParamMap, out info, out isDefaultImplemented))
            {
                return true;
            }

            if (TryParsePropertyDeclaration(declStripped, declMasked, null, typeParamMap, out info, out isDefaultImplemented))
            {
                return true;
            }

            if (TryParseMethodDeclaration(declStripped, declMasked, null, typeParamMap, out info, out _, out isDefaultImplemented))
            {
                return true;
            }

            info = null!;
            isDefaultImplemented = false;
            return false;
        }

        private static bool TryParseEventDeclaration(
            string declStripped,
            string declMasked,
            string? targetBaseMemberName,
            Dictionary<string, string>? typeParamMap,
            out InterfaceMemberInfo info,
            out bool isDefaultImplemented)
        {
            info = null!;
            isDefaultImplemented = false;

            int pos = SkipAttributesAndMemberModifiers(
                declMasked,
                out bool isEvent,
                out bool isStatic,
                out bool isPrivate,
                out bool isNestedTypeOrConst);

            if (!isEvent || isStatic || isPrivate || isNestedTypeOrConst || pos >= declMasked.Length - 1)
            {
                return false;
            }

            int sigEnd;
            if (declMasked.EndsWith(";", StringComparison.Ordinal))
            {
                sigEnd = declMasked.Length - 1;
                // Field-like event in an interface cannot have '=' initializer
                if (FindTopLevelEqualsIndex(declMasked, pos, sigEnd) >= 0)
                {
                    return false;
                }
            }
            else if (declMasked.EndsWith("}", StringComparison.Ordinal))
            {
                int openBrace = FindTopLevelOpenBrace(declMasked, pos);
                if (openBrace <= pos)
                {
                    return false;
                }

                int closeBrace = CSharpLexer.FindMatchingBrace(declMasked, openBrace);
                if (closeBrace != declMasked.Length - 1)
                {
                    return false;
                }

                string accessorBodyMasked = declMasked.Substring(openBrace + 1, closeBrace - openBrace - 1);
                if (accessorBodyMasked.IndexOf('{') >= 0 || accessorBodyMasked.Contains("=>", StringComparison.Ordinal))
                {
                    isDefaultImplemented = true;
                }

                sigEnd = openBrace;
            }
            else
            {
                return false;
            }

            int cursor = TrimRightIndex(declMasked, pos, sigEnd);
            int nameStart = ReadIdentifierBackward(declMasked, pos, cursor);
            if (nameStart <= pos || nameStart >= cursor)
            {
                return false;
            }

            string parsedName = declStripped.Substring(nameStart, cursor - nameStart).Trim();
            string cleanParsedName = parsedName.TrimStart('@');
            if (targetBaseMemberName != null && !cleanParsedName.Equals(targetBaseMemberName, StringComparison.Ordinal))
            {
                return false;
            }

            string rawDelegateType = declStripped.Substring(pos, nameStart - pos);
            string delegateType = NormalizeReturnType(rawDelegateType);
            if (string.IsNullOrWhiteSpace(delegateType) || !IsBalancedTypeTokens(delegateType))
            {
                return false;
            }

            if (typeParamMap != null && typeParamMap.Count > 0)
            {
                delegateType = SubstituteTypeParameters(delegateType, typeParamMap);
            }

            info = new InterfaceMemberInfo
            {
                MemberName = parsedName,
                ReturnType = delegateType,
                IsEvent = true,
                IsProperty = false,
                HasGetter = false,
                HasSetter = false
            };
            return true;
        }

        private static bool TryParseIndexerDeclaration(
            string declStripped,
            string declMasked,
            Dictionary<string, string>? typeParamMap,
            out InterfaceMemberInfo info,
            out bool isDefaultImplemented)
        {
            info = null!;
            isDefaultImplemented = false;

            int pos = SkipAttributesAndMemberModifiers(
                declMasked,
                out bool isEvent,
                out bool isStatic,
                out bool isPrivate,
                out bool isNestedTypeOrConst);

            if (isEvent || isStatic || isPrivate || isNestedTypeOrConst || pos >= declMasked.Length - 1)
            {
                return false;
            }

            bool hasGet = false;
            bool hasSet = false;
            bool hasInit = false;
            int headerEnd;

            if (declMasked.EndsWith("}", StringComparison.Ordinal))
            {
                int openBrace = FindTopLevelOpenBrace(declMasked, pos);
                if (openBrace <= pos)
                {
                    return false;
                }

                int closeBrace = CSharpLexer.FindMatchingBrace(declMasked, openBrace);
                if (closeBrace != declMasked.Length - 1)
                {
                    return false;
                }

                string accessMasked = declMasked.Substring(openBrace + 1, closeBrace - openBrace - 1);
                AnalyzePropertyAccessors(accessMasked, out hasGet, out hasSet, out hasInit, out bool hasAnyAbstractAccessor);
                isDefaultImplemented = !hasAnyAbstractAccessor;
                headerEnd = openBrace;
            }
            else if (declMasked.EndsWith(";", StringComparison.Ordinal))
            {
                // Expression-bodied default indexer: T this[int i] => ...;
                int arrow = FindTopLevelArrowOrEnd(declMasked, pos, declMasked.Length - 1);
                if (arrow >= declMasked.Length - 1)
                {
                    return false;
                }
                hasGet = true;
                isDefaultImplemented = true;
                headerEnd = arrow;
            }
            else
            {
                return false;
            }

            int cursor = TrimRightIndex(declMasked, pos, headerEnd);
            if (cursor <= pos || declMasked[cursor - 1] != ']')
            {
                return false;
            }

            int openBracket = FindMatchingOpenBracket(declMasked, pos, cursor - 1);
            if (openBracket <= pos)
            {
                return false;
            }

            int beforeBracket = TrimRightIndex(declMasked, pos, openBracket);
            int thisStart = ReadIdentifierBackward(declMasked, pos, beforeBracket);
            if (thisStart <= pos || !declMasked.Substring(thisStart, beforeBracket - thisStart).Equals("this", StringComparison.Ordinal))
            {
                return false;
            }

            string rawReturnType = declStripped.Substring(pos, thisStart - pos);
            string returnType = NormalizeReturnType(rawReturnType);
            if (string.IsNullOrWhiteSpace(returnType) || !IsBalancedTypeTokens(returnType))
            {
                return false;
            }

            string rawParams = declStripped.Substring(openBracket + 1, cursor - 1 - openBracket - 1);
            string paramList = CSharpLexer.CollapseWhitespacePreservingLiterals(rawParams);
            if (string.IsNullOrWhiteSpace(paramList))
            {
                return false;
            }

            if (typeParamMap != null && typeParamMap.Count > 0)
            {
                returnType = SubstituteTypeParameters(returnType, typeParamMap);
                paramList = SubstituteParameterListTypes(paramList, typeParamMap, null);
            }

            info = new InterfaceMemberInfo
            {
                MemberName = "this",
                ReturnType = returnType,
                ParameterList = paramList,
                IsIndexer = true,
                IsProperty = false,
                HasGetter = hasGet,
                HasSetter = hasSet,
                HasInit = hasInit
            };
            return true;
        }

        private static bool TryParsePropertyDeclaration(
            string declStripped,
            string declMasked,
            string? targetBaseMemberName,
            Dictionary<string, string>? typeParamMap,
            out InterfaceMemberInfo info,
            out bool isDefaultImplemented)
        {
            info = null!;
            isDefaultImplemented = false;

            int pos = SkipAttributesAndMemberModifiers(
                declMasked,
                out bool isEvent,
                out bool isStatic,
                out bool isPrivate,
                out bool isNestedTypeOrConst);

            if (isEvent || isStatic || isPrivate || isNestedTypeOrConst || pos >= declMasked.Length - 1)
            {
                return false;
            }

            bool hasGet = false;
            bool hasSet = false;
            bool hasInit = false;
            int headerEnd;

            if (declMasked.EndsWith("}", StringComparison.Ordinal))
            {
                int openBrace = FindTopLevelOpenBrace(declMasked, pos);
                if (openBrace <= pos)
                {
                    return false;
                }

                int closeBrace = CSharpLexer.FindMatchingBrace(declMasked, openBrace);
                if (closeBrace != declMasked.Length - 1)
                {
                    return false;
                }

                // Ensure this is not a method with a default body '{ ... }' (which has top-level '(...)' before '{')
                if (HasTopLevelMethodParensBefore(declMasked, pos, openBrace))
                {
                    return false;
                }

                string accessMasked = declMasked.Substring(openBrace + 1, closeBrace - openBrace - 1);
                AnalyzePropertyAccessors(accessMasked, out hasGet, out hasSet, out hasInit, out bool hasAnyAbstractAccessor);
                isDefaultImplemented = !hasAnyAbstractAccessor;
                headerEnd = openBrace;
            }
            else if (declMasked.EndsWith(";", StringComparison.Ordinal))
            {
                // Expression-bodied default property: int Prop => 42;
                int arrow = FindTopLevelArrowOrEnd(declMasked, pos, declMasked.Length - 1);
                if (arrow >= declMasked.Length - 1 || HasTopLevelMethodParensBefore(declMasked, pos, arrow))
                {
                    return false;
                }

                hasGet = true;
                isDefaultImplemented = true;
                headerEnd = arrow;
            }
            else
            {
                return false;
            }

            int cursor = TrimRightIndex(declMasked, pos, headerEnd);
            int nameStart = ReadIdentifierBackward(declMasked, pos, cursor);
            if (nameStart <= pos || nameStart >= cursor)
            {
                return false;
            }

            string parsedName = declStripped.Substring(nameStart, cursor - nameStart).Trim();
            string cleanParsedName = parsedName.TrimStart('@');
            if (cleanParsedName.Equals("this", StringComparison.Ordinal))
            {
                return false;
            }

            if (targetBaseMemberName != null && !cleanParsedName.Equals(targetBaseMemberName, StringComparison.Ordinal))
            {
                return false;
            }

            string rawReturnType = declStripped.Substring(pos, nameStart - pos);
            string returnType = NormalizeReturnType(rawReturnType);
            if (string.IsNullOrWhiteSpace(returnType) || !IsBalancedTypeTokens(returnType))
            {
                return false;
            }

            if (typeParamMap != null && typeParamMap.Count > 0)
            {
                returnType = SubstituteTypeParameters(returnType, typeParamMap);
            }

            info = new InterfaceMemberInfo
            {
                MemberName = parsedName,
                ReturnType = returnType,
                IsProperty = true,
                HasGetter = hasGet,
                HasSetter = hasSet,
                HasInit = hasInit
            };
            return true;
        }

        private static bool HasTopLevelMethodParensBefore(string declMasked, int start, int limit)
        {
            int angle = 0;
            int bracket = 0;
            int paren = 0;

            for (int i = start; i < limit; i++)
            {
                char c = declMasked[i];
                if (c == '<' && paren == 0 && bracket == 0) angle++;
                else if (c == '>' && paren == 0 && bracket == 0 && angle > 0) angle--;
                else if (c == '[' && paren == 0) bracket++;
                else if (c == ']' && paren == 0 && bracket > 0) bracket--;
                else if (c == '(')
                {
                    if (angle == 0 && bracket == 0 && paren == 0)
                    {
                        // Distinguish tuple return type '(int a, int b) Prop' from method 'int Foo()'
                        int before = TrimRightIndex(declMasked, start, i);
                        if (before > start && (char.IsLetterOrDigit(declMasked[before - 1]) || declMasked[before - 1] == '_' || declMasked[before - 1] == '>'))
                        {
                            return true;
                        }
                    }
                    paren++;
                }
                else if (c == ')' && paren > 0) paren--;
            }

            return false;
        }

        private static void AnalyzePropertyAccessors(
            string accessMasked,
            out bool hasGet,
            out bool hasSet,
            out bool hasInit,
            out bool hasAnyAbstractAccessor)
        {
            hasGet = false;
            hasSet = false;
            hasInit = false;
            hasAnyAbstractAccessor = false;

            int i = 0;
            int n = accessMasked.Length;

            while (i < n)
            {
                int clauseStart = CSharpLexer.SkipWhitespace(accessMasked, i, n);
                if (clauseStart >= n) break;

                int braceDepth = 0;
                int parenDepth = 0;
                int bracketDepth = 0;
                int clauseEnd = n;
                bool hasBody = false;

                int j = clauseStart;
                while (j < n)
                {
                    char c = accessMasked[j];
                    if (c == '[') bracketDepth++;
                    else if (c == ']' && bracketDepth > 0) bracketDepth--;
                    else if (c == '(') parenDepth++;
                    else if (c == ')' && parenDepth > 0) parenDepth--;
                    else if (c == '{' && parenDepth == 0 && bracketDepth == 0)
                    {
                        hasBody = true;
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
                    else if (c == '=' && j + 1 < n && accessMasked[j + 1] == '>' && braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                    {
                        hasBody = true;
                    }
                    else if (c == ';' && braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                    {
                        clauseEnd = j + 1;
                        j++;
                        break;
                    }
                    j++;
                }

                string clause = accessMasked.Substring(clauseStart, clauseEnd - clauseStart);
                bool isPrivateAcc = Regex.IsMatch(clause, @"\bprivate\b");
                if (Regex.IsMatch(clause, @"\bget\b"))
                {
                    if (!isPrivateAcc) hasGet = true;
                    if (!hasBody && !isPrivateAcc) hasAnyAbstractAccessor = true;
                }
                else if (Regex.IsMatch(clause, @"\bset\b"))
                {
                    if (!isPrivateAcc) hasSet = true;
                    if (!hasBody && !isPrivateAcc) hasAnyAbstractAccessor = true;
                }
                else if (Regex.IsMatch(clause, @"\binit\b"))
                {
                    if (!isPrivateAcc) hasInit = true;
                    if (!hasBody && !isPrivateAcc) hasAnyAbstractAccessor = true;
                }

                i = j;
            }
        }

        private static bool TryParseMethodDeclaration(
            string declStripped,
            string declMasked,
            string? targetBaseMemberName,
            Dictionary<string, string>? typeParamMap,
            out InterfaceMemberInfo info,
            out int methodGenericArity,
            out bool isDefaultImplemented)
        {
            info = null!;
            methodGenericArity = 0;
            isDefaultImplemented = false;

            int pos = SkipAttributesAndMemberModifiers(
                declMasked,
                out bool isEvent,
                out bool isStatic,
                out bool isPrivate,
                out bool isNestedTypeOrConst);

            if (isEvent || isStatic || isPrivate || isNestedTypeOrConst || pos >= declMasked.Length - 1)
            {
                return false;
            }

            int sigEnd;
            if (declMasked.EndsWith(";", StringComparison.Ordinal))
            {
                int arrowPos = FindTopLevelArrowOrEnd(declMasked, pos, declMasked.Length - 1);
                if (arrowPos < declMasked.Length - 1)
                {
                    isDefaultImplemented = true;
                    sigEnd = arrowPos;
                }
                else
                {
                    sigEnd = declMasked.Length - 1;
                }
            }
            else if (declMasked.EndsWith("}", StringComparison.Ordinal))
            {
                int openBrace = FindTopLevelOpenBrace(declMasked, pos);
                if (openBrace <= pos || CSharpLexer.FindMatchingBrace(declMasked, openBrace) != declMasked.Length - 1)
                {
                    return false;
                }

                isDefaultImplemented = true;
                sigEnd = openBrace;
            }
            else
            {
                return false;
            }

            // Collect all top-level (...) groups in [pos, sigEnd)
            var parenGroups = new List<(int Open, int Close)>();
            int parenDepth = 0;
            int bracketDepth = 0;
            int angleDepth = 0;
            int groupStart = -1;

            for (int i = pos; i < sigEnd; i++)
            {
                char c = declMasked[i];
                switch (c)
                {
                    case '[':
                        if (parenDepth == 0) bracketDepth++;
                        break;
                    case ']':
                        if (parenDepth == 0 && bracketDepth > 0) bracketDepth--;
                        break;
                    case '<':
                        if (parenDepth == 0 && bracketDepth == 0) angleDepth++;
                        break;
                    case '>':
                        if (parenDepth == 0 && bracketDepth == 0 && angleDepth > 0) angleDepth--;
                        break;
                    case '(':
                        if (bracketDepth == 0 && angleDepth == 0 && parenDepth == 0)
                        {
                            groupStart = i;
                        }
                        parenDepth++;
                        break;
                    case ')':
                        if (parenDepth > 0)
                        {
                            parenDepth--;
                            if (parenDepth == 0 && bracketDepth == 0 && angleDepth == 0 && groupStart >= 0)
                            {
                                parenGroups.Add((groupStart, i));
                                groupStart = -1;
                            }
                        }
                        break;
                }
            }

            if (parenGroups.Count == 0)
            {
                return false;
            }

            // Walk back from last (...) group if trailing 'where' constraints contain tuple types
            int paramGroupIdx = parenGroups.Count - 1;
            while (paramGroupIdx > 0)
            {
                int prevClose = parenGroups[paramGroupIdx - 1].Close;
                int thisOpen = parenGroups[paramGroupIdx].Open;
                string between = declMasked.Substring(prevClose + 1, thisOpen - prevClose - 1);
                if (Regex.IsMatch(between, @"\bwhere\b"))
                {
                    paramGroupIdx--;
                }
                else
                {
                    break;
                }
            }

            var (openParen, closeParen) = parenGroups[paramGroupIdx];

            // Verify trailing tokens after closeParen are only whitespace or 'where' constraints
            string trailing = declMasked.Substring(closeParen + 1, sigEnd - closeParen - 1).Trim();
            if (trailing.Length > 0 && !trailing.StartsWith("where", StringComparison.Ordinal))
            {
                return false;
            }

            // Walk backward before openParen for optional generic <T> and method identifier
            int cursor = TrimRightIndex(declMasked, pos, openParen);
            string methodTypeParams = string.Empty;
            HashSet<string>? shadowedMethodTypeParams = null;

            if (cursor > pos && declMasked[cursor - 1] == '>')
            {
                int ltIdx = FindMatchingOpenAngle(declMasked, pos, cursor - 1);
                if (ltIdx > pos)
                {
                    string rawMethodTp = declStripped.Substring(ltIdx + 1, cursor - ltIdx - 2);
                    var methodTpNames = ParseDeclaredTypeParameterNames(rawMethodTp);
                    methodGenericArity = methodTpNames.Count;
                    if (methodTpNames.Count > 0)
                    {
                        shadowedMethodTypeParams = new HashSet<string>(methodTpNames, StringComparer.Ordinal);
                        methodTypeParams = $"<{string.Join(", ", methodTpNames)}>";
                    }
                    else
                    {
                        methodTypeParams = CSharpLexer.CollapseWhitespacePreservingLiterals(
                            declStripped.Substring(ltIdx, cursor - ltIdx));
                    }
                    cursor = TrimRightIndex(declMasked, pos, ltIdx);
                }
            }

            int nameStart = ReadIdentifierBackward(declMasked, pos, cursor);
            if (nameStart <= pos || nameStart >= cursor)
            {
                return false;
            }

            string parsedName = declStripped.Substring(nameStart, cursor - nameStart).Trim();
            string cleanParsedName = parsedName.TrimStart('@');
            if (targetBaseMemberName != null && !cleanParsedName.Equals(targetBaseMemberName, StringComparison.Ordinal))
            {
                return false;
            }

            string rawReturnType = declStripped.Substring(pos, nameStart - pos);
            string returnType = NormalizeReturnType(rawReturnType);
            if (string.IsNullOrWhiteSpace(returnType) || !IsBalancedTypeTokens(returnType))
            {
                return false;
            }

            string rawParams = declStripped.Substring(openParen + 1, closeParen - openParen - 1);
            string paramList = CSharpLexer.CollapseWhitespacePreservingLiterals(rawParams);

            if (typeParamMap != null && typeParamMap.Count > 0)
            {
                returnType = SubstituteTypeParameters(returnType, typeParamMap, shadowedMethodTypeParams);
                paramList = SubstituteParameterListTypes(paramList, typeParamMap, shadowedMethodTypeParams);
            }

            string emittedMemberName = string.IsNullOrEmpty(methodTypeParams)
                ? parsedName
                : $"{parsedName}{methodTypeParams}";

            info = new InterfaceMemberInfo
            {
                MemberName = emittedMemberName,
                ReturnType = returnType,
                ParameterList = paramList,
                IsProperty = false
            };
            return true;
        }

        private static int FindTopLevelOpenBrace(string declMasked, int start)
        {
            int angleDepth = 0;
            int bracketDepth = 0;
            int parenDepth = 0;

            for (int i = start; i < declMasked.Length; i++)
            {
                char c = declMasked[i];
                switch (c)
                {
                    case '<':
                        if (parenDepth == 0 && bracketDepth == 0) angleDepth++;
                        break;
                    case '>':
                        if (parenDepth == 0 && bracketDepth == 0 && angleDepth > 0) angleDepth--;
                        break;
                    case '[':
                        if (parenDepth == 0) bracketDepth++;
                        break;
                    case ']':
                        if (parenDepth == 0 && bracketDepth > 0) bracketDepth--;
                        break;
                    case '(':
                        parenDepth++;
                        break;
                    case ')':
                        if (parenDepth > 0) parenDepth--;
                        break;
                    case '{':
                        if (angleDepth == 0 && bracketDepth == 0 && parenDepth == 0)
                        {
                            return i;
                        }
                        break;
                }
            }

            return -1;
        }

        private static int FindTopLevelEqualsIndex(string masked, int start, int end)
        {
            int angle = 0;
            int bracket = 0;
            int paren = 0;

            for (int i = start; i < end; i++)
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
                    if (i + 1 < end && masked[i + 1] == '>')
                    {
                        i++;
                        continue;
                    }
                    return i;
                }
            }

            return -1;
        }

        private static int FindMatchingOpenBracket(string masked, int minIndex, int closeBracketIndex)
        {
            int depth = 0;
            for (int i = closeBracketIndex; i >= minIndex; i--)
            {
                if (masked[i] == ']') depth++;
                else if (masked[i] == '[')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static string NormalizeReturnType(string rawReturnType)
        {
            ReadOnlySpan<char> span = rawReturnType.AsSpan().Trim();
            if (span.IsEmpty)
            {
                return string.Empty;
            }

            if (span.IndexOfAny('\r', '\n') < 0)
            {
                return CSharpLexer.CollapseWhitespacePreservingLiterals(rawReturnType);
            }

            var sb = new StringBuilder(span.Length);
            bool inWhitespace = false;
            for (int i = 0; i < span.Length; i++)
            {
                char c = span[i];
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

        private static bool IsBalancedTypeTokens(string typeText)
        {
            int angle = 0;
            int bracket = 0;
            int paren = 0;

            for (int i = 0; i < typeText.Length; i++)
            {
                switch (typeText[i])
                {
                    case '<': angle++; break;
                    case '>':
                        angle--;
                        if (angle < 0) return false;
                        break;
                    case '[': bracket++; break;
                    case ']':
                        bracket--;
                        if (bracket < 0) return false;
                        break;
                    case '(': paren++; break;
                    case ')':
                        paren--;
                        if (paren < 0) return false;
                        break;
                    case ';':
                    case '{':
                    case '}':
                        return false;
                }
            }

            return angle == 0 && bracket == 0 && paren == 0;
        }

        private static int FindTopLevelArrowOrEnd(string masked, int start, int end)
        {
            int paren = 0;
            int bracket = 0;
            int angle = 0;

            for (int i = start; i < end - 1; i++)
            {
                char c = masked[i];
                if (c == '(') paren++;
                else if (c == ')' && paren > 0) paren--;
                else if (c == '[') bracket++;
                else if (c == ']' && bracket > 0) bracket--;
                else if (c == '<' && paren == 0) angle++;
                else if (c == '>' && paren == 0 && angle > 0) angle--;
                else if (c == '=' && masked[i + 1] == '>' && paren == 0 && bracket == 0 && angle == 0)
                {
                    return i;
                }
            }

            return end;
        }

        private static int TrimRightIndex(string text, int minIndex, int endExclusive)
        {
            while (endExclusive > minIndex && char.IsWhiteSpace(text[endExclusive - 1]))
            {
                endExclusive--;
            }
            return endExclusive;
        }

        private static int FindMatchingOpenAngle(string masked, int minIndex, int closeAngleIndex)
        {
            int depth = 0;
            for (int i = closeAngleIndex; i >= minIndex; i--)
            {
                if (masked[i] == '>') depth++;
                else if (masked[i] == '<')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static int ReadIdentifierBackward(string masked, int minIndex, int endExclusive)
        {
            int i = endExclusive;
            while (i > minIndex && (char.IsLetterOrDigit(masked[i - 1]) || masked[i - 1] == '_'))
            {
                i--;
            }
            if (i == endExclusive)
            {
                return -1;
            }
            if (i > minIndex && masked[i - 1] == '@')
            {
                i--;
            }
            return CSharpLexer.IsIdentifierStart(masked[i]) ? i : -1;
        }

        private static bool MatchesParameterTypes(string actualParamList, string expectedParamTypes)
        {
            if (string.IsNullOrWhiteSpace(expectedParamTypes) && string.IsNullOrWhiteSpace(actualParamList))
            {
                return true;
            }

            var expectedTypes = CSharpLexer.SplitTopLevelCommas(expectedParamTypes);
            string maskedActual = CSharpLexer.MaskCommentsAndLiterals(actualParamList);
            var actualParams = SplitCommaSlices(actualParamList, maskedActual);

            if (expectedTypes.Count != actualParams.Count)
            {
                return false;
            }

            for (int i = 0; i < expectedTypes.Count; i++)
            {
                string expNorm = NormalizeTypeForComparison(expectedTypes[i]);
                string actRawType = ExtractParameterType(actualParams[i]);
                string actNorm = NormalizeTypeForComparison(actRawType);

                if (!expNorm.Equals(actNorm, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        private static List<string> SplitCommaSlices(string original, string masked)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(masked))
            {
                return result;
            }

            int angle = 0;
            int paren = 0;
            int bracket = 0;
            int start = 0;

            for (int i = 0; i < masked.Length; i++)
            {
                char c = masked[i];
                if (c == '<') angle++;
                else if (c == '>' && angle > 0) angle--;
                else if (c == '(') paren++;
                else if (c == ')' && paren > 0) paren--;
                else if (c == '[') bracket++;
                else if (c == ']' && bracket > 0) bracket--;
                else if (c == ',' && angle == 0 && paren == 0 && bracket == 0)
                {
                    string item = original.Substring(start, i - start).Trim();
                    if (item.Length > 0)
                    {
                        result.Add(item);
                    }
                    start = i + 1;
                }
            }

            if (start < original.Length)
            {
                string tail = original.Substring(start).Trim();
                if (tail.Length > 0)
                {
                    result.Add(tail);
                }
            }

            return result;
        }

        internal static string ExtractParameterType(string paramDecl)
        {
            if (string.IsNullOrWhiteSpace(paramDecl))
            {
                return string.Empty;
            }

            string masked = CSharpLexer.MaskCommentsAndLiterals(paramDecl);

            int eqIdx = FindTopLevelEqualsIndex(masked, 0, masked.Length);
            int end = eqIdx >= 0 ? eqIdx : paramDecl.Length;
            int pos = SkipParameterAttributesAndModifiers(masked, 0, end);

            int trimmedEnd = TrimRightIndex(masked, pos, end);
            int paramNameStart = ReadIdentifierBackward(masked, pos, trimmedEnd);
            if (paramNameStart > pos)
            {
                return paramDecl.Substring(pos, paramNameStart - pos).Trim();
            }

            return paramDecl.Substring(pos, trimmedEnd - pos).Trim();
        }

        private static int SkipParameterAttributesAndModifiers(string masked, int start, int end)
        {
            int pos = start;
            while (pos < end)
            {
                pos = CSharpLexer.SkipWhitespace(masked, pos, end);
                if (pos >= end) break;

                if (masked[pos] == '[')
                {
                    pos = CSharpLexer.SkipBalanced(masked, pos, end, '[', ']');
                    continue;
                }

                if (CSharpLexer.IsIdentifierStart(masked[pos]))
                {
                    int wEnd = CSharpLexer.ReadWord(masked, pos, end);
                    string word = masked.Substring(pos, wEnd - pos);
                    if (ParameterModifiers.Contains(word))
                    {
                        pos = wEnd;
                        continue;
                    }
                }

                break;
            }

            return pos;
        }

        private static string NormalizeTypeForComparison(string typeText)
        {
            string s = CleanTypeName(typeText);
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }

            foreach (var mod in ParameterModifiers)
            {
                if (s.StartsWith(mod + " ", StringComparison.Ordinal))
                {
                    s = s.Substring(mod.Length + 1).TrimStart();
                }
            }

            s = StripTupleElementNames(s);
            s = CSharpSourceSanitizer.NormalizeTypeName(s);

            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (!char.IsWhiteSpace(c) && c != '?')
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        internal static string StripTupleElementNames(string typeText, int depth = 0)
        {
            if (depth >= MaxTupleNestingDepth)
            {
                return typeText;
            }

            int openParen = typeText.IndexOf('(');
            if (openParen < 0)
            {
                return typeText;
            }

            var sb = new StringBuilder(typeText.Length);
            int i = 0;
            while (i < typeText.Length)
            {
                if (typeText[i] == '(')
                {
                    int closeParen = CSharpLexer.SkipBalanced(typeText, i, typeText.Length, '(', ')') - 1;
                    if (closeParen > i && closeParen < typeText.Length && typeText[closeParen] == ')')
                    {
                        string inner = typeText.Substring(i + 1, closeParen - i - 1);
                        var elements = CSharpLexer.SplitTopLevelCommas(inner);
                        var normalizedElements = new List<string>(elements.Count);
                        foreach (var elem in elements)
                        {
                            string elemType = ExtractTupleElementType(elem);
                            normalizedElements.Add(StripTupleElementNames(CleanTypeName(elemType), depth + 1));
                        }
                        sb.Append('(').Append(string.Join(",", normalizedElements)).Append(')');
                        i = closeParen + 1;
                        continue;
                    }
                }

                sb.Append(typeText[i]);
                i++;
            }

            return sb.ToString();
        }

        private static string ExtractTupleElementType(string elem)
        {
            string trimmed = elem.Trim();
            if (string.IsNullOrEmpty(trimmed)) return trimmed;

            int nameStart = ReadIdentifierBackward(trimmed, 0, trimmed.Length);
            if (nameStart > 0)
            {
                string before = trimmed.Substring(0, nameStart).Trim();
                if (before.Length > 0 && IsBalancedTypeTokens(before))
                {
                    return before;
                }
            }
            return trimmed;
        }

        private static string CleanTypeName(string typeName)
        {
            return typeName.Trim().TrimEnd('?').Replace("global::", "").Replace("System.", "");
        }

        private static InterfaceMemberInfo FallbackMemberInfo(
            string memberName,
            string expectedParamTypes)
        {
            bool isIndexer = memberName.Equals("this", StringComparison.Ordinal) ||
                             TryExtractIndexerParamsFromMemberName(memberName, out _);

            string effectiveParams = expectedParamTypes;
            if (isIndexer && string.IsNullOrWhiteSpace(effectiveParams) &&
                TryExtractIndexerParamsFromMemberName(memberName, out string extractedIdxParams))
            {
                effectiveParams = extractedIdxParams;
            }

            var paramsWithNames = new List<string>();
            if (!string.IsNullOrWhiteSpace(effectiveParams))
            {
                var types = CSharpLexer.SplitTopLevelCommas(effectiveParams);
                int pNum = 1;
                foreach (var t in types)
                {
                    string cleanType = t.Trim();
                    if (!isIndexer && cleanType.Equals("CancellationToken", StringComparison.OrdinalIgnoreCase))
                    {
                        paramsWithNames.Add("CancellationToken cancellationToken = default");
                    }
                    else
                    {
                        paramsWithNames.Add($"{cleanType} param{pNum++}");
                    }
                }
            }

            string paramList = string.Join(", ", paramsWithNames);
            if (isIndexer)
            {
                return new InterfaceMemberInfo
                {
                    MemberName = "this",
                    ReturnType = "object",
                    ParameterList = paramList,
                    IsIndexer = true,
                    IsProperty = false,
                    HasGetter = true,
                    HasSetter = true
                };
            }

            bool isAsync = memberName.EndsWith("Async", StringComparison.OrdinalIgnoreCase);
            string returnType = isAsync ? "Task" : "void";

            return new InterfaceMemberInfo
            {
                MemberName = memberName,
                ReturnType = returnType,
                ParameterList = paramList,
                IsProperty = false
            };
        }

        private static string SubstituteParameterListTypes(
            string paramList,
            Dictionary<string, string> typeParamMap,
            HashSet<string>? shadowedTypeParams)
        {
            if (string.IsNullOrWhiteSpace(paramList) || typeParamMap.Count == 0)
            {
                return paramList;
            }

            string masked = CSharpLexer.MaskCommentsAndLiterals(paramList);
            var rawSlices = SplitCommaSlices(paramList, masked);
            if (rawSlices.Count == 0)
            {
                return paramList;
            }

            var rebuilt = new List<string>(rawSlices.Count);
            foreach (string rawParam in rawSlices)
            {
                rebuilt.Add(SubstituteSingleParameterType(rawParam, typeParamMap, shadowedTypeParams));
            }

            return string.Join(", ", rebuilt);
        }

        private static string SubstituteSingleParameterType(
            string rawParam,
            Dictionary<string, string> typeParamMap,
            HashSet<string>? shadowedTypeParams)
        {
            string masked = CSharpLexer.MaskCommentsAndLiterals(rawParam);
            int eqIdx = FindTopLevelEqualsIndex(masked, 0, masked.Length);
            int preDefaultEnd = eqIdx >= 0 ? eqIdx : rawParam.Length;
            int typeStart = SkipParameterAttributesAndModifiers(masked, 0, preDefaultEnd);
            int trimmedEnd = TrimRightIndex(masked, typeStart, preDefaultEnd);

            int paramNameStart = ReadIdentifierBackward(masked, typeStart, trimmedEnd);
            string prefix = rawParam.Substring(0, typeStart);

            if (paramNameStart > typeStart)
            {
                int typeEnd = TrimRightIndex(masked, typeStart, paramNameStart);
                string rawType = rawParam.Substring(typeStart, typeEnd - typeStart);
                string middleWs = rawParam.Substring(typeEnd, paramNameStart - typeEnd);
                if (middleWs.Length == 0)
                {
                    middleWs = " ";
                }

                string substitutedType = SubstituteTypeParameters(rawType, typeParamMap, shadowedTypeParams);
                string paramNameSlice = rawParam.Substring(paramNameStart, preDefaultEnd - paramNameStart);
                string defaultSlice = eqIdx >= 0
                    ? SubstituteDefaultTypeExpression(rawParam.Substring(eqIdx), typeParamMap, shadowedTypeParams)
                    : string.Empty;

                return prefix + substitutedType + middleWs + paramNameSlice + defaultSlice;
            }
            else
            {
                string rawType = rawParam.Substring(typeStart, trimmedEnd - typeStart);
                string substitutedType = SubstituteTypeParameters(rawType, typeParamMap, shadowedTypeParams);
                string suffix = rawParam.Substring(trimmedEnd);
                return prefix + substitutedType + suffix;
            }
        }

        private static string SubstituteDefaultTypeExpression(
            string defaultClause,
            Dictionary<string, string> typeParamMap,
            HashSet<string>? shadowedTypeParams)
        {
            // Only substitute inside 'default(T)' expressions; leave string/char/enum/identifier defaults untouched!
            if (!defaultClause.Contains("default", StringComparison.Ordinal))
            {
                return defaultClause;
            }

            string masked = CSharpLexer.MaskCommentsAndLiterals(defaultClause);
            var sb = new StringBuilder(defaultClause.Length);
            int i = 0;
            while (i < masked.Length)
            {
                if (CSharpLexer.IsIdentifierStart(masked[i]))
                {
                    int wEnd = CSharpLexer.ReadWord(masked, i, masked.Length);
                    if (masked.Substring(i, wEnd - i) == "default")
                    {
                        int ws = CSharpLexer.SkipWhitespace(masked, wEnd, masked.Length);
                        if (ws < masked.Length && masked[ws] == '(')
                        {
                            int closeParen = CSharpLexer.SkipBalanced(masked, ws, masked.Length, '(', ')') - 1;
                            if (closeParen > ws && closeParen < masked.Length && masked[closeParen] == ')')
                            {
                                string innerType = defaultClause.Substring(ws + 1, closeParen - ws - 1);
                                sb.Append(defaultClause, i, ws + 1 - i);
                                sb.Append(SubstituteTypeParameters(innerType, typeParamMap, shadowedTypeParams));
                                sb.Append(')');
                                i = closeParen + 1;
                                continue;
                            }
                        }
                    }
                }
                sb.Append(defaultClause[i]);
                i++;
            }

            return sb.ToString();
        }

        private static string SubstituteTypeParameters(
            string typeText,
            Dictionary<string, string> typeParamMap,
            HashSet<string>? shadowedTypeParams = null,
            int tupleDepth = 0)
        {
            if (string.IsNullOrEmpty(typeText) || typeParamMap.Count == 0)
            {
                return typeText;
            }

            var sb = new StringBuilder(typeText.Length + 16);
            int i = 0;
            int len = typeText.Length;

            while (i < len)
            {
                // Preserve tuple element names (e.g. '(T Value, int T)' -> '(Customer Value, int T)')
                if (typeText[i] == '(' && tupleDepth < MaxTupleNestingDepth)
                {
                    int prevNonWs = TrimRightIndex(typeText, 0, i) - 1;
                    bool isTuple = prevNonWs < 0 || (!char.IsLetterOrDigit(typeText[prevNonWs]) && typeText[prevNonWs] != '_' && typeText[prevNonWs] != '>');
                    if (isTuple)
                    {
                        int closeParen = CSharpLexer.SkipBalanced(typeText, i, len, '(', ')') - 1;
                        if (closeParen > i && closeParen < len && typeText[closeParen] == ')')
                        {
                            string inner = typeText.Substring(i + 1, closeParen - i - 1);
                            var elems = CSharpLexer.SplitTopLevelCommas(inner);
                            if (elems.Count >= 2)
                            {
                                sb.Append('(');
                                for (int e = 0; e < elems.Count; e++)
                                {
                                    if (e > 0) sb.Append(", ");
                                    sb.Append(SubstituteTupleElement(elems[e], typeParamMap, shadowedTypeParams, tupleDepth + 1));
                                }
                                sb.Append(')');
                                i = closeParen + 1;
                                continue;
                            }
                        }
                    }
                }

                if (CSharpLexer.IsIdentifierStart(typeText[i]))
                {
                    int tokenStart = i;
                    int tokenEnd = CSharpLexer.ReadWord(typeText, i, len);
                    string rawToken = typeText.Substring(tokenStart, tokenEnd - tokenStart);
                    string cleanToken = rawToken.TrimStart('@');

                    int prevIdx = TrimRightIndex(typeText, 0, tokenStart) - 1;
                    bool precededByMemberOrAliasOp = prevIdx >= 0 && (typeText[prevIdx] == '.' || typeText[prevIdx] == ':');

                    if (!precededByMemberOrAliasOp &&
                        (shadowedTypeParams == null || !shadowedTypeParams.Contains(cleanToken)) &&
                        typeParamMap.TryGetValue(cleanToken, out string? replacement))
                    {
                        sb.Append(replacement);
                    }
                    else
                    {
                        sb.Append(rawToken);
                    }

                    i = tokenEnd;
                    continue;
                }

                sb.Append(typeText[i]);
                i++;
            }

            return sb.ToString();
        }

        private static string SubstituteTupleElement(
            string elem,
            Dictionary<string, string> typeParamMap,
            HashSet<string>? shadowedTypeParams,
            int tupleDepth)
        {
            string trimmed = elem.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return trimmed;
            }

            int nameStart = ReadIdentifierBackward(trimmed, 0, trimmed.Length);
            if (nameStart > 0)
            {
                string before = trimmed.Substring(0, nameStart).TrimEnd();
                if (before.Length > 0 && IsBalancedTypeTokens(before))
                {
                    string elemName = trimmed.Substring(nameStart);
                    return SubstituteTypeParameters(before, typeParamMap, shadowedTypeParams, tupleDepth) + " " + elemName;
                }
            }

            return SubstituteTypeParameters(trimmed, typeParamMap, shadowedTypeParams, tupleDepth);
        }
    }
}
