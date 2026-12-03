using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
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
    }

    public class InterfaceDefinitionResolver
    {
        private static readonly Regex Cs0535OuterRegex = new Regex(
            @"^'(?<class>[^']+)'\s+does not implement interface member\s+'(?<memberSpec>[^']+)'",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly HashSet<string> MemberLeadingModifiers = new HashSet<string>(StringComparer.Ordinal)
        {
            "public", "protected", "internal", "private",
            "new", "unsafe", "virtual", "abstract", "partial"
        };

        private static readonly HashSet<string> ExcludedMemberKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "static", "event", "const", "delegate", "extern", "sealed",
            "class", "struct", "interface", "enum", "record"
        };

        private static readonly HashSet<string> ParameterModifiers = new HashSet<string>(StringComparer.Ordinal)
        {
            "ref", "out", "in", "params", "this", "scoped", "readonly"
        };

        internal const int MaxExpectedParamsLength = 4096;
        internal const int MaxTupleNestingDepth = 64;

        private readonly object _cacheLock = new object();
        private readonly Dictionary<string, string?> _filePathCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, string>> _rootFileIndexCache = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _fileContentCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ScannedSource> _scannedFileCache = new Dictionary<string, ScannedSource>(StringComparer.OrdinalIgnoreCase);

        public void ClearCache()
        {
            lock (_cacheLock)
            {
                _filePathCache.Clear();
                _rootFileIndexCache.Clear();
                _fileContentCache.Clear();
                _scannedFileCache.Clear();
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

            // Split memberSpec into head (Interface.Member) and optional (params) at angle depth 0
            int angleDepth = 0;
            int openParen = -1;
            for (int i = 0; i < memberSpec.Length; i++)
            {
                char c = memberSpec[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '(' && angleDepth == 0)
                {
                    openParen = i;
                    break;
                }
            }

            string head;
            string expectedParams = string.Empty;
            if (openParen >= 0)
            {
                if (!memberSpec.EndsWith(")", StringComparison.Ordinal))
                {
                    return null;
                }

                head = memberSpec.Substring(0, openParen).Trim();
                expectedParams = memberSpec.Substring(openParen + 1, memberSpec.Length - openParen - 2).Trim();
                if (expectedParams.Length > MaxExpectedParamsLength)
                {
                    return null;
                }
            }
            else
            {
                if (memberSpec.IndexOf(')') >= 0)
                {
                    return null;
                }

                head = memberSpec;
            }

            // Find last '.' at angle depth 0 separating InterfaceName and MemberName
            angleDepth = 0;
            int lastDot = -1;
            for (int i = 0; i < head.Length; i++)
            {
                char c = head[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '.' && angleDepth == 0)
                {
                    lastDot = i;
                }
            }

            if (lastDot <= 0 || lastDot >= head.Length - 1)
            {
                return null;
            }

            string interfaceName = head.Substring(0, lastDot).Trim();
            string memberName = head.Substring(lastDot + 1).Trim();

            if (!PathBoundary.IsValidTypeOrInterfaceName(interfaceName) ||
                !PathBoundary.IsValidMemberName(memberName) ||
                !PathBoundary.IsSafeParameterTypeList(expectedParams))
            {
                return null;
            }

            return (className, interfaceName, memberName, expectedParams);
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

            foreach (var candidateSource in EnumerateCandidateInterfaceSources(interfaceName, contextFilePath, canonicalRoot))
            {
                var memberInfo = ExtractMemberFromScannedSource(candidateSource, interfaceName, memberName, expectedParamTypes);
                if (memberInfo != null)
                {
                    return memberInfo;
                }
            }

            // Fallback: construct signature directly from diagnostic error if interface definition is not found
            return FallbackMemberInfo(memberName, expectedParamTypes);
        }

        private IEnumerable<ScannedSource> EnumerateCandidateInterfaceSources(
            string interfaceName,
            string contextFilePath,
            string canonicalRoot)
        {
            string? interfaceFile = FindInterfaceFile(interfaceName, contextFilePath, canonicalRoot);
            if (interfaceFile != null)
            {
                var scanned = GetOrScanFileContent(interfaceFile);
                if (scanned != null)
                {
                    yield return scanned.Value;
                }
            }

            // Check contextFilePath when the file declares the interface alongside the implementing type,
            // only if contextFilePath is a .cs file confined within canonicalRoot
            if (!string.IsNullOrWhiteSpace(contextFilePath) &&
                PathBoundary.HasExtension(contextFilePath, ".cs") &&
                PathBoundary.TryResolveConfinedPath(contextFilePath, canonicalRoot, out string confinedContextPath) &&
                PathBoundary.HasExtension(confinedContextPath, ".cs") &&
                (interfaceFile == null || !PathBoundary.PathsEqual(confinedContextPath, interfaceFile)))
            {
                var contextScanned = GetOrScanFileContent(confinedContextPath);
                if (contextScanned != null &&
                    ContainsInterfaceDeclaration(contextScanned.Value.CommentsAndLiteralsMasked, interfaceName))
                {
                    yield return contextScanned.Value;
                }
            }
        }

        private static bool ContainsInterfaceDeclaration(string maskedCode, string interfaceName)
        {
            string shortName = GetShortInterfaceName(interfaceName);
            if (string.IsNullOrEmpty(shortName))
            {
                return false;
            }

            return Regex.IsMatch(maskedCode, $@"(?<!@)\binterface\s+@?{Regex.Escape(shortName)}\b");
        }

        private static string GetShortInterfaceName(string interfaceName)
        {
            var segments = SplitQualifiedInterfaceSegments(interfaceName);
            if (segments.Count == 0)
            {
                return string.Empty;
            }

            string candidate = segments[segments.Count - 1].BaseName;
            return PathBoundary.IsValidCSharpIdentifier(candidate) ? candidate : string.Empty;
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

            var scanned = CSharpLexer.Scan(content);
            lock (_cacheLock)
            {
                _scannedFileCache[filePath] = scanned;
            }

            return scanned;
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

            foreach (var candidateSource in EnumerateCandidateInterfaceSources(interfaceName, contextFilePath, canonicalRoot))
            {
                var members = ExtractRequiredMembersFromScannedSource(candidateSource, interfaceName);
                if (members.Count > 0)
                {
                    return members;
                }
            }

            return new List<InterfaceMemberInfo>();
        }

        public List<InterfaceMemberInfo> ExtractRequiredMembersFromInterfaceSource(
            string sourceCode,
            string interfaceName)
        {
            if (string.IsNullOrWhiteSpace(sourceCode) || string.IsNullOrWhiteSpace(interfaceName))
            {
                return new List<InterfaceMemberInfo>();
            }

            var scanned = CSharpLexer.Scan(sourceCode);
            return ExtractRequiredMembersFromScannedSource(scanned, interfaceName);
        }

        private static List<InterfaceMemberInfo> ExtractRequiredMembersFromScannedSource(
            ScannedSource scanned,
            string interfaceName)
        {
            var members = new List<InterfaceMemberInfo>();
            if (string.IsNullOrWhiteSpace(interfaceName))
            {
                return members;
            }

            var (foundInterface, bodyStripped, bodyMasked, typeParamMap) = ExtractInterfaceBodySlices(scanned, interfaceName);
            if (!foundInterface)
            {
                return members;
            }

            var declarations = SplitInterfaceDeclarations(bodyStripped, bodyMasked);
            foreach (var (declStripped, declMasked) in declarations)
            {
                if (TryParseMethodDeclaration(declStripped, declMasked, targetBaseMemberName: null, typeParamMap, out var methodInfo))
                {
                    members.Add(methodInfo);
                }
                else if (TryParsePropertyDeclaration(declStripped, declMasked, targetBaseMemberName: null, typeParamMap, out var propInfo))
                {
                    members.Add(propInfo);
                }
            }

            return members;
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

            string diskContent = File.ReadAllText(filePath);
            lock (_cacheLock)
            {
                _fileContentCache[filePath] = diskContent;
            }
            return diskContent;
        }

        public string? FindInterfaceFile(string interfaceName, string contextFilePath, string? projectRoot)
        {
            if (!PathBoundary.TryNormalizeProjectRoot(projectRoot, out string canonicalRoot))
            {
                return null;
            }

            string shortName = GetShortInterfaceName(interfaceName);
            if (string.IsNullOrEmpty(shortName) || !PathBoundary.IsValidCSharpIdentifier(shortName))
            {
                return null;
            }

            string confinedContextKey = string.Empty;
            if (!string.IsNullOrWhiteSpace(contextFilePath) &&
                PathBoundary.TryResolveConfinedPath(contextFilePath, canonicalRoot, out string confinedContext))
            {
                confinedContextKey = confinedContext;
            }

            string cacheKey = $"{shortName}|{confinedContextKey}|{canonicalRoot}";

            lock (_cacheLock)
            {
                if (_filePathCache.TryGetValue(cacheKey, out var cachedPath))
                {
                    return cachedPath;
                }
            }

            string? resolvedPath = ResolveInterfaceFilePathInternal(shortName, confinedContextKey, canonicalRoot);

            lock (_cacheLock)
            {
                _filePathCache[cacheKey] = resolvedPath;
            }

            return resolvedPath;
        }

        private string? ResolveInterfaceFilePathInternal(string shortInterfaceName, string confinedContextFilePath, string canonicalRoot)
        {
            if (!PathBoundary.IsValidCSharpIdentifier(shortInterfaceName))
            {
                return null;
            }

            string fileName = $"{shortInterfaceName}.cs";

            // 1 & 2. Relative lookups around contextFilePath ONLY when confined within canonicalRoot
            if (!string.IsNullOrEmpty(confinedContextFilePath))
            {
                string? dir = Path.GetDirectoryName(confinedContextFilePath);
                if (!string.IsNullOrEmpty(dir) && PathBoundary.IsPathWithinRoot(dir, canonicalRoot))
                {
                    string sameDirRaw = Path.Combine(dir, fileName);
                    if (TryResolveExistingConfinedInterfaceFile(sameDirRaw, canonicalRoot, out string sameDirCandidate))
                    {
                        return sameDirCandidate;
                    }

                    // Only inspect parent / sibling Services/ if parent itself remains within canonicalRoot
                    if (!PathBoundary.PathsEqual(dir, canonicalRoot))
                    {
                        string? parent = Directory.GetParent(dir)?.FullName;
                        if (!string.IsNullOrEmpty(parent) &&
                            PathBoundary.TryResolveConfinedPath(parent, canonicalRoot, out string confinedParent))
                        {
                            string parentRaw = Path.Combine(confinedParent, fileName);
                            if (TryResolveExistingConfinedInterfaceFile(parentRaw, canonicalRoot, out string parentCandidate))
                            {
                                return parentCandidate;
                            }

                            string siblingRaw = Path.Combine(confinedParent, "Services", fileName);
                            if (TryResolveExistingConfinedInterfaceFile(siblingRaw, canonicalRoot, out string siblingCandidate))
                            {
                                return siblingCandidate;
                            }
                        }
                    }
                }
            }

            // 3. Search under canonicalRoot using per-root filtered C# file index while confining symlinks
            Dictionary<string, string> rootIndex = GetOrBuildRootFileIndex(canonicalRoot);
            return rootIndex.TryGetValue(fileName, out string? foundRootPath) ? foundRootPath : null;
        }

        private Dictionary<string, string> GetOrBuildRootFileIndex(string canonicalRoot)
        {
            lock (_cacheLock)
            {
                if (_rootFileIndexCache.TryGetValue(canonicalRoot, out var cachedIndex))
                {
                    return cachedIndex;
                }
            }

            var builtIndex = BuildRootFileIndex(canonicalRoot);

            lock (_cacheLock)
            {
                if (_rootFileIndexCache.TryGetValue(canonicalRoot, out var existingIndex))
                {
                    return existingIndex;
                }

                _rootFileIndexCache[canonicalRoot] = builtIndex;
                return builtIndex;
            }
        }

        private static Dictionary<string, string> BuildRootFileIndex(string canonicalRoot)
        {
            var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(canonicalRoot) || !Directory.Exists(canonicalRoot))
            {
                return index;
            }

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
                        index.TryAdd(csFileName, confinedFullPath);
                    }
                }
            }
            catch
            {
                // Ignore search permission exceptions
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

            var (foundInterface, bodyStripped, bodyMasked, typeParamMap) = ExtractInterfaceBodySlices(scanned, interfaceName);
            if (!foundInterface)
            {
                return null;
            }

            var declarations = SplitInterfaceDeclarations(bodyStripped, bodyMasked);
            string targetBaseMemberName = CSharpLexer.StripGenericArity(memberName).TrimStart('@');

            InterfaceMemberInfo? bestMethodMatch = null;

            foreach (var (declStripped, declMasked) in declarations)
            {
                if (TryParseMethodDeclaration(declStripped, declMasked, targetBaseMemberName, typeParamMap, out var methodInfo))
                {
                    if (MatchesParameterTypes(methodInfo.ParameterList, expectedParamTypes))
                    {
                        return methodInfo;
                    }
                    bestMethodMatch ??= methodInfo;
                }
            }

            if (bestMethodMatch != null)
            {
                return bestMethodMatch;
            }

            foreach (var (declStripped, declMasked) in declarations)
            {
                if (TryParsePropertyDeclaration(declStripped, declMasked, targetBaseMemberName, typeParamMap, out var propInfo))
                {
                    return propInfo;
                }
            }

            return null;
        }

        private static List<(string Stripped, string Masked)> SplitInterfaceDeclarations(string bodyStripped, string bodyMasked)
        {
            var list = new List<(string, string)>();
            int braceDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            bool awaitingSemicolon = false;
            int start = 0;

            for (int i = 0; i < bodyMasked.Length; i++)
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
                        braceDepth++;
                        break;
                    case '}':
                        if (braceDepth > 0)
                        {
                            braceDepth--;
                            if (braceDepth == 0 && parenDepth == 0 && bracketDepth == 0 && !awaitingSemicolon)
                            {
                                int nextIdx = CSharpLexer.SkipWhitespace(bodyMasked, i + 1, bodyMasked.Length);
                                if (nextIdx < bodyMasked.Length && bodyMasked[nextIdx] == '=')
                                {
                                    // Keep property initializer attached until its terminating ';'
                                    awaitingSemicolon = true;
                                    break;
                                }

                                AddSliceIfNonEmpty(list, bodyStripped, bodyMasked, start, i + 1);
                                start = i + 1;
                            }
                        }
                        break;
                    case ';':
                        if (braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                        {
                            awaitingSemicolon = false;
                            AddSliceIfNonEmpty(list, bodyStripped, bodyMasked, start, i + 1);
                            start = i + 1;
                        }
                        break;
                }
            }

            if (start < bodyMasked.Length)
            {
                AddSliceIfNonEmpty(list, bodyStripped, bodyMasked, start, bodyMasked.Length);
            }

            return list;
        }

        private static void AddSliceIfNonEmpty(
            List<(string, string)> list,
            string stripped,
            string masked,
            int start,
            int endExclusive)
        {
            while (start < endExclusive && char.IsWhiteSpace(masked[start])) start++;
            while (endExclusive > start && char.IsWhiteSpace(masked[endExclusive - 1])) endExclusive--;

            if (endExclusive > start)
            {
                list.Add((stripped.Substring(start, endExclusive - start), masked.Substring(start, endExclusive - start)));
            }
        }

        private static int SkipAttributesAndMemberModifiers(string declMasked, out bool isExcludedMember)
        {
            isExcludedMember = false;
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

                if (declMasked[pos] != '@' && CSharpLexer.IsIdentifierStart(declMasked[pos]))
                {
                    int wordEnd = CSharpLexer.ReadWord(declMasked, pos, len);
                    string word = declMasked.Substring(pos, wordEnd - pos);

                    if (ExcludedMemberKeywords.Contains(word))
                    {
                        isExcludedMember = true;
                        return wordEnd;
                    }

                    if (MemberLeadingModifiers.Contains(word))
                    {
                        pos = wordEnd;
                        continue;
                    }
                }

                break;
            }

            return pos;
        }

        private static bool TryParseMethodDeclaration(
            string declStripped,
            string declMasked,
            string? targetBaseMemberName,
            Dictionary<string, string>? typeParamMap,
            out InterfaceMemberInfo info)
        {
            info = null!;
            if (!declMasked.EndsWith(";", StringComparison.Ordinal))
            {
                return false;
            }

            int pos = SkipAttributesAndMemberModifiers(declMasked, out bool isExcludedMember);
            if (isExcludedMember || pos >= declMasked.Length - 1)
            {
                return false;
            }

            // Skip expression-bodied default interface members ('=>')
            int sigEnd = FindTopLevelArrowOrEnd(declMasked, pos, declMasked.Length - 1);
            if (sigEnd < declMasked.Length - 1)
            {
                return false;
            }

            // Collect all top-level (...) groups in [pos .. sigEnd)
            var parenGroups = new List<(int Open, int Close)>();
            int angleDepth = 0;
            int bracketDepth = 0;
            int parenDepth = 0;
            int currentOpenParen = -1;

            for (int i = pos; i < sigEnd; i++)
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
                        if (parenDepth == 0 && bracketDepth == 0 && angleDepth == 0)
                        {
                            currentOpenParen = i;
                        }
                        parenDepth++;
                        break;
                    case ')':
                        if (parenDepth > 0)
                        {
                            parenDepth--;
                            if (parenDepth == 0 && bracketDepth == 0 && angleDepth == 0 && currentOpenParen >= 0)
                            {
                                parenGroups.Add((currentOpenParen, i));
                                currentOpenParen = -1;
                            }
                        }
                        break;
                    case '{':
                    case '}':
                        if (parenDepth == 0 && bracketDepth == 0 && angleDepth == 0)
                        {
                            return false;
                        }
                        break;
                }
            }

            if (parenGroups.Count == 0)
            {
                return false;
            }

            // Find the parameter list (...) — normally the last top-level (...) unless a 'where T : new()' constraint follows it
            int paramGroupIdx = parenGroups.Count - 1;
            while (paramGroupIdx > 0)
            {
                int firstClose = parenGroups[0].Close;
                int thisOpen = parenGroups[paramGroupIdx].Open;
                string between = declMasked.Substring(firstClose + 1, thisOpen - firstClose - 1);
                if (Regex.IsMatch(between, @"(?<!@)\bwhere\s+@?[A-Za-z_][A-Za-z0-9_]*\s*:"))
                {
                    paramGroupIdx--;
                }
                else
                {
                    break;
                }
            }

            var (openParen, closeParen) = parenGroups[paramGroupIdx];

            // Verify trailing tokens after closeParen are only whitespace or 'where T : ...' constraints
            string trailing = declMasked.Substring(closeParen + 1, sigEnd - closeParen - 1).Trim();
            if (trailing.Length > 0 && !Regex.IsMatch(trailing, @"^where\s+@?[A-Za-z_][A-Za-z0-9_]*\s*:"))
            {
                return false;
            }

            // Walk backward before openParen for optional generic <T> and method identifier
            int cursor = TrimRightIndex(declMasked, pos, openParen);
            string methodTypeParams = string.Empty;
            HashSet<string>? shadowedTypeParams = null;

            if (cursor > pos && declMasked[cursor - 1] == '>')
            {
                int ltIdx = FindMatchingOpenAngle(declMasked, pos, cursor - 1);
                if (ltIdx > pos)
                {
                    string rawMethodTpStripped = declStripped.Substring(ltIdx + 1, cursor - ltIdx - 2);
                    string rawMethodTpMasked = declMasked.Substring(ltIdx + 1, cursor - ltIdx - 2);
                    var parsedMethodTps = ParseDeclaredTypeParameters(rawMethodTpStripped, rawMethodTpMasked);
                    if (parsedMethodTps.Count > 0)
                    {
                        shadowedTypeParams = new HashSet<string>(parsedMethodTps, StringComparer.Ordinal);
                    }

                    methodTypeParams = CSharpLexer.CollapseWhitespacePreservingLiterals(
                        declStripped.Substring(ltIdx, cursor - ltIdx));
                    cursor = TrimRightIndex(declMasked, pos, ltIdx);
                }
            }

            int nameStart = ReadIdentifierBackward(declMasked, pos, cursor);
            if (nameStart < 0 || nameStart >= cursor)
            {
                return false;
            }

            string parsedName = declStripped.Substring(nameStart, cursor - nameStart).Trim();
            if (parsedName.Equals("this", StringComparison.Ordinal))
            {
                return false;
            }

            string cleanParsedName = parsedName.TrimStart('@');
            if (targetBaseMemberName != null && !cleanParsedName.Equals(targetBaseMemberName, StringComparison.Ordinal))
            {
                return false;
            }

            string rawReturnMasked = declMasked.Substring(pos, nameStart - pos);
            if (Regex.IsMatch(rawReturnMasked, @"(?<!@)\b(?:operator|delegate|event|static|const|class|struct|interface|enum|record)\b"))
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
                returnType = SubstituteTypeParameters(returnType, typeParamMap, shadowedTypeParams);
                paramList = SubstituteTypeParameters(paramList, typeParamMap, shadowedTypeParams);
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

        private static bool TryParsePropertyDeclaration(
            string declStripped,
            string declMasked,
            string? targetBaseMemberName,
            Dictionary<string, string>? typeParamMap,
            out InterfaceMemberInfo info)
        {
            info = null!;
            if (!declMasked.EndsWith("}", StringComparison.Ordinal))
            {
                return false;
            }

            int pos = SkipAttributesAndMemberModifiers(declMasked, out bool isExcludedMember);
            if (isExcludedMember || pos >= declMasked.Length - 1)
            {
                return false;
            }

            // Locate top-level '{' of property accessors
            int angleDepth = 0;
            int bracketDepth = 0;
            int parenDepth = 0;
            int openBrace = -1;

            for (int i = pos; i < declMasked.Length; i++)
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
                            openBrace = i;
                        }
                        break;
                }
                if (openBrace >= 0) break;
            }

            if (openBrace <= pos)
            {
                return false;
            }

            int closeBrace = CSharpLexer.FindMatchingBrace(declMasked, openBrace);
            if (closeBrace != declMasked.Length - 1)
            {
                return false;
            }

            int cursor = TrimRightIndex(declMasked, pos, openBrace);
            int nameStart = ReadIdentifierBackward(declMasked, pos, cursor);
            if (nameStart < 0 || nameStart >= cursor)
            {
                return false;
            }

            string parsedName = declStripped.Substring(nameStart, cursor - nameStart).Trim();
            if (parsedName.Equals("this", StringComparison.Ordinal))
            {
                return false;
            }

            string cleanParsedName = parsedName.TrimStart('@');
            if (targetBaseMemberName != null && !cleanParsedName.Equals(targetBaseMemberName, StringComparison.Ordinal))
            {
                return false;
            }

            string rawReturnMasked = declMasked.Substring(pos, nameStart - pos);
            if (Regex.IsMatch(rawReturnMasked, @"(?<!@)\b(?:operator|delegate|event|static|const|class|struct|interface|enum|record)\b"))
            {
                return false;
            }

            string rawReturnType = declStripped.Substring(pos, nameStart - pos);
            string returnType = NormalizeReturnType(rawReturnType);
            if (string.IsNullOrWhiteSpace(returnType) || !IsBalancedTypeTokens(returnType))
            {
                return false;
            }

            if (!TryParsePropertyAccessors(declMasked, openBrace + 1, closeBrace, out bool hasGetter, out bool hasSetter))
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
                HasGetter = hasGetter,
                HasSetter = hasSetter
            };
            return true;
        }

        private static bool TryParsePropertyAccessors(
            string declMasked,
            int start,
            int endExclusive,
            out bool hasGetter,
            out bool hasSetter)
        {
            hasGetter = false;
            hasSetter = false;
            int pos = start;

            while (pos < endExclusive)
            {
                pos = CSharpLexer.SkipWhitespace(declMasked, pos, endExclusive);
                if (pos >= endExclusive)
                {
                    break;
                }

                while (pos < endExclusive && declMasked[pos] == '[')
                {
                    pos = CSharpLexer.SkipBalanced(declMasked, pos, endExclusive, '[', ']');
                    pos = CSharpLexer.SkipWhitespace(declMasked, pos, endExclusive);
                }

                while (pos < endExclusive && declMasked[pos] != '@' && CSharpLexer.IsIdentifierStart(declMasked[pos]))
                {
                    int modEnd = CSharpLexer.ReadWord(declMasked, pos, endExclusive);
                    string mod = declMasked.Substring(pos, modEnd - pos);
                    if (mod == "public" || mod == "protected" || mod == "internal" || mod == "private")
                    {
                        pos = CSharpLexer.SkipWhitespace(declMasked, modEnd, endExclusive);
                        continue;
                    }
                    break;
                }

                if (pos >= endExclusive || declMasked[pos] == '@' || !CSharpLexer.IsIdentifierStart(declMasked[pos]))
                {
                    return false;
                }

                int kwEnd = CSharpLexer.ReadWord(declMasked, pos, endExclusive);
                string keyword = declMasked.Substring(pos, kwEnd - pos);
                if (keyword != "get" && keyword != "set" && keyword != "init")
                {
                    return false;
                }

                pos = CSharpLexer.SkipWhitespace(declMasked, kwEnd, endExclusive);
                // Reject default property implementations whose accessors have '{ ... }' or '=> ...;' bodies
                if (pos >= endExclusive || declMasked[pos] != ';')
                {
                    return false;
                }

                if (keyword == "get")
                {
                    hasGetter = true;
                }
                else
                {
                    hasSetter = true;
                }

                pos++;
            }

            return hasGetter || hasSetter;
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

            var sb = new System.Text.StringBuilder(span.Length);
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
            if (typeText.EndsWith(".", StringComparison.Ordinal))
            {
                return false;
            }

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
                    case ':':
                        if (i + 1 >= typeText.Length || typeText[i + 1] != ':')
                        {
                            return false;
                        }
                        i++;
                        break;
                    case '=':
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
            var actualParams = CSharpLexer.SplitTopLevelCommas(actualParamList);

            if (expectedTypes.Count != actualParams.Count)
            {
                return false;
            }

            for (int i = 0; i < expectedTypes.Count; i++)
            {
                string expNorm = NormalizeTypeForComparison(expectedTypes[i]);
                string actRawType = ExtractParameterType(actualParams[i]);
                string actNorm = NormalizeTypeForComparison(actRawType);

                if (!expNorm.Equals(actNorm, StringComparison.OrdinalIgnoreCase) &&
                    !actualParams[i].Contains(CleanTypeName(expectedTypes[i]), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        internal static string ExtractParameterType(string paramDecl)
        {
            if (string.IsNullOrWhiteSpace(paramDecl))
            {
                return string.Empty;
            }

            string masked = CSharpLexer.MaskCommentsAndLiterals(paramDecl);

            // 1. Strip default value '= ...' at top level
            int angle = 0;
            int bracket = 0;
            int paren = 0;
            int eqIdx = -1;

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
                    eqIdx = i;
                    break;
                }
            }

            int end = eqIdx >= 0 ? eqIdx : paramDecl.Length;
            int pos = 0;

            // 2. Skip leading parameter attributes [...] and modifiers (ref, out, in, params, this, scoped)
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

            // 3. Remove trailing parameter identifier if followed by nothing else
            int trimmedEnd = TrimRightIndex(masked, pos, end);
            int paramNameStart = ReadIdentifierBackward(masked, pos, trimmedEnd);
            if (paramNameStart > pos)
            {
                return paramDecl.Substring(pos, paramNameStart - pos).Trim();
            }

            return paramDecl.Substring(pos, trimmedEnd - pos).Trim();
        }

        private static string NormalizeTypeForComparison(string typeText)
        {
            string s = CleanTypeName(typeText);
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }

            // Strip parameter modifiers if present in expected CS0535 type
            foreach (var mod in ParameterModifiers)
            {
                if (s.StartsWith(mod + " ", StringComparison.Ordinal))
                {
                    s = s.Substring(mod.Length + 1).TrimStart();
                }
            }

            // Normalize tuple element names recursively: (string Host, int Port)[] -> (string,int)[]
            s = StripTupleElementNames(s);

            // Remove all whitespace and '?' nullability markers for canonical comparison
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
                // Ensure 'before' is a non-empty valid type (e.g. "string" in "string Host", or "(int, int)" in "(int, int) Pair")
                if (before.Length > 0 && IsBalancedTypeTokens(before))
                {
                    return before;
                }
            }
            return trimmed;
        }

        private static string CleanTypeName(string typeName)
        {
            return typeName.Trim().TrimEnd('?').Replace("System.", "");
        }

        private static InterfaceMemberInfo FallbackMemberInfo(
            string memberName,
            string expectedParamTypes)
        {
            bool isAsync = memberName.EndsWith("Async", StringComparison.OrdinalIgnoreCase);
            string returnType = isAsync ? "Task" : "void";

            // Reconstruct parameter names from expected types using balanced comma splitting
            var paramsWithNames = new List<string>();
            if (!string.IsNullOrWhiteSpace(expectedParamTypes))
            {
                var types = CSharpLexer.SplitTopLevelCommas(expectedParamTypes);
                int pNum = 1;
                foreach (var t in types)
                {
                    string cleanType = t.Trim();
                    if (cleanType.Equals("CancellationToken", StringComparison.OrdinalIgnoreCase))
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
            return new InterfaceMemberInfo
            {
                MemberName = memberName,
                ReturnType = returnType,
                ParameterList = paramList,
                IsProperty = false
            };
        }

        private readonly struct QualifiedInterfaceSegment
        {
            public string BaseName { get; }
            public List<string>? TypeArgs { get; }
            public int ExplicitArity { get; }
            public bool HasExplicitArity { get; }

            public QualifiedInterfaceSegment(string baseName, List<string>? typeArgs, int explicitArity, bool hasExplicitArity)
            {
                BaseName = baseName;
                TypeArgs = typeArgs;
                ExplicitArity = explicitArity;
                HasExplicitArity = hasExplicitArity;
            }
        }

        private readonly struct EnclosingScopeEntry
        {
            public string Name { get; }
            public List<string>? DeclaredTypeParams { get; }
            public bool IsType { get; }

            public EnclosingScopeEntry(string name, List<string>? declaredTypeParams, bool isType)
            {
                Name = name;
                DeclaredTypeParams = declaredTypeParams;
                IsType = isType;
            }
        }

        private static List<QualifiedInterfaceSegment> SplitQualifiedInterfaceSegments(string interfaceName)
        {
            var segments = new List<QualifiedInterfaceSegment>();
            if (!PathBoundary.IsValidTypeOrInterfaceName(interfaceName))
            {
                return segments;
            }

            string s = interfaceName.Trim();
            if (s.StartsWith("global::", StringComparison.Ordinal))
            {
                s = s.Substring("global::".Length).TrimStart();
            }

            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            int segStart = 0;

            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if ((c == '.' || c == '+') && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    AddParsedInterfaceSegment(segments, s.Substring(segStart, i - segStart));
                    segStart = i + 1;
                }
            }

            if (segStart < s.Length)
            {
                AddParsedInterfaceSegment(segments, s.Substring(segStart));
            }

            return segments;
        }

        private static void AddParsedInterfaceSegment(List<QualifiedInterfaceSegment> segments, string rawSegment)
        {
            string seg = rawSegment.Trim();
            if (string.IsNullOrEmpty(seg))
            {
                return;
            }

            int openAngle = seg.IndexOf('<');
            if (openAngle >= 0 && seg.EndsWith(">", StringComparison.Ordinal))
            {
                string basePart = seg.Substring(0, openAngle).Trim();
                int backtick = basePart.IndexOf('`');
                if (backtick > 0)
                {
                    basePart = basePart.Substring(0, backtick);
                }

                string cleanBase = basePart.TrimStart('@');
                string innerArgs = seg.Substring(openAngle + 1, seg.Length - openAngle - 2);
                var typeArgs = CSharpLexer.SplitTopLevelCommas(innerArgs);
                segments.Add(new QualifiedInterfaceSegment(cleanBase, typeArgs, typeArgs.Count, hasExplicitArity: true));
                return;
            }

            int tick = seg.IndexOf('`');
            if (tick > 0 && int.TryParse(seg.Substring(tick + 1), out int arity))
            {
                string cleanBase = seg.Substring(0, tick).Trim().TrimStart('@');
                segments.Add(new QualifiedInterfaceSegment(cleanBase, null, arity, hasExplicitArity: true));
                return;
            }

            segments.Add(new QualifiedInterfaceSegment(seg.TrimStart('@'), null, 0, hasExplicitArity: false));
        }

        private static (bool FoundInterface, string BodyStripped, string BodyMasked, Dictionary<string, string>? TypeParamMap) ExtractInterfaceBodySlices(
            ScannedSource scanned,
            string interfaceName)
        {
            var segments = SplitQualifiedInterfaceSegments(interfaceName);
            if (segments.Count == 0)
            {
                return (false, string.Empty, string.Empty, null);
            }

            var leaf = segments[segments.Count - 1];
            string shortName = leaf.BaseName;
            if (string.IsNullOrEmpty(shortName) || !PathBoundary.IsValidCSharpIdentifier(shortName))
            {
                return (false, string.Empty, string.Empty, null);
            }

            string stripped = scanned.CommentStripped;
            string masked = scanned.CommentsAndLiteralsMasked;
            int requestedArity = leaf.ExplicitArity;

            var ifaceMatches = Regex.Matches(masked, $@"(?<!@)\binterface\s+@?{Regex.Escape(shortName)}\b");
            if (ifaceMatches.Count == 0)
            {
                return (false, string.Empty, string.Empty, null);
            }

            (string BodyStripped, string BodyMasked, Dictionary<string, string>? TypeParamMap)? fallbackSlice = null;

            foreach (Match ifaceMatch in ifaceMatches)
            {
                int afterName = CSharpLexer.SkipWhitespace(masked, ifaceMatch.Index + ifaceMatch.Length, masked.Length);
                List<string>? declaredTypeParams = null;

                if (afterName < masked.Length && masked[afterName] == '<')
                {
                    int gtEnd = CSharpLexer.SkipBalanced(masked, afterName, masked.Length, '<', '>');
                    if (gtEnd > afterName + 1 && masked[gtEnd - 1] == '>')
                    {
                        declaredTypeParams = ParseDeclaredTypeParameters(
                            stripped.Substring(afterName + 1, gtEnd - afterName - 2),
                            masked.Substring(afterName + 1, gtEnd - afterName - 2));
                        afterName = gtEnd;
                    }
                }

                int declaredArity = declaredTypeParams?.Count ?? 0;
                if (declaredArity != requestedArity)
                {
                    continue;
                }

                // Find opening '{' of interface body at angle/paren/bracket depth 0
                int angleDepth = 0;
                int parenDepth = 0;
                int bracketDepth = 0;
                int openBrace = -1;

                for (int i = afterName; i < masked.Length; i++)
                {
                    char c = masked[i];
                    if (c == '<') angleDepth++;
                    else if (c == '>' && angleDepth > 0) angleDepth--;
                    else if (c == '(') parenDepth++;
                    else if (c == ')' && parenDepth > 0) parenDepth--;
                    else if (c == '[') bracketDepth++;
                    else if (c == ']' && bracketDepth > 0) bracketDepth--;
                    else if (angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                    {
                        if (c == '{')
                        {
                            openBrace = i;
                            break;
                        }
                        if (c == ';')
                        {
                            break;
                        }
                    }
                }

                if (openBrace < 0)
                {
                    continue;
                }

                int closeBrace = CSharpLexer.FindMatchingBrace(masked, openBrace);
                string candidateStripped = closeBrace > openBrace
                    ? stripped.Substring(openBrace + 1, closeBrace - openBrace - 1)
                    : stripped.Substring(openBrace + 1);
                string candidateMasked = closeBrace > openBrace
                    ? masked.Substring(openBrace + 1, closeBrace - openBrace - 1)
                    : masked.Substring(openBrace + 1);

                var enclosingChain = BuildEnclosingScopeChain(stripped, masked, ifaceMatch.Index);

                if (segments.Count > 1)
                {
                    if (TryMatchEnclosingChainAndBuildTypeMap(
                        segments,
                        enclosingChain,
                        declaredTypeParams,
                        out var qualifiedTypeMap))
                    {
                        return (true, candidateStripped, candidateMasked, qualifiedTypeMap);
                    }

                    if (enclosingChain.Count == 0 && !HasAnyExplicitArityQualifier(segments))
                    {
                        var unscopedMap = BuildInterfaceTypeArgumentMap(leaf.TypeArgs, declaredTypeParams, null);
                        fallbackSlice ??= (candidateStripped, candidateMasked, unscopedMap);
                    }
                }
                else
                {
                    var typeParamMap = BuildInterfaceTypeArgumentMap(leaf.TypeArgs, declaredTypeParams, null);
                    bool nestedInsideOuterType = false;
                    for (int k = 0; k < enclosingChain.Count; k++)
                    {
                        if (enclosingChain[k].IsType)
                        {
                            nestedInsideOuterType = true;
                            break;
                        }
                    }

                    if (!nestedInsideOuterType)
                    {
                        return (true, candidateStripped, candidateMasked, typeParamMap);
                    }

                    fallbackSlice ??= (candidateStripped, candidateMasked, typeParamMap);
                }
            }

            if (fallbackSlice != null)
            {
                return (true, fallbackSlice.Value.BodyStripped, fallbackSlice.Value.BodyMasked, fallbackSlice.Value.TypeParamMap);
            }

            return (false, string.Empty, string.Empty, null);
        }

        private static bool HasAnyExplicitArityQualifier(List<QualifiedInterfaceSegment> segments)
        {
            for (int i = 0; i < segments.Count - 1; i++)
            {
                if (segments[i].HasExplicitArity)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryMatchEnclosingChainAndBuildTypeMap(
            List<QualifiedInterfaceSegment> segments,
            List<EnclosingScopeEntry> enclosingChain,
            List<string>? leafDeclaredTypeParams,
            out Dictionary<string, string>? typeParamMap)
        {
            typeParamMap = null;
            int qualifierCount = segments.Count - 1;
            if (enclosingChain.Count < qualifierCount)
            {
                return false;
            }

            Dictionary<string, string>? combinedMap = null;
            int offset = enclosingChain.Count - qualifierCount;

            for (int i = 0; i < qualifierCount; i++)
            {
                var qSeg = segments[i];
                var scope = enclosingChain[offset + i];

                if (!qSeg.BaseName.Equals(scope.Name, StringComparison.Ordinal))
                {
                    return false;
                }

                int scopeArity = scope.DeclaredTypeParams?.Count ?? 0;
                if (qSeg.HasExplicitArity)
                {
                    if (!scope.IsType || scopeArity != qSeg.ExplicitArity)
                    {
                        return false;
                    }

                    combinedMap = BuildInterfaceTypeArgumentMap(qSeg.TypeArgs, scope.DeclaredTypeParams, combinedMap);
                }
                else if (scope.IsType && scopeArity != 0)
                {
                    return false;
                }
            }

            var leaf = segments[segments.Count - 1];
            typeParamMap = BuildInterfaceTypeArgumentMap(leaf.TypeArgs, leafDeclaredTypeParams, combinedMap);
            return true;
        }

        private static List<EnclosingScopeEntry> BuildEnclosingScopeChain(string stripped, string masked, int targetIndex)
        {
            var chain = new List<EnclosingScopeEntry>();
            int headerStart = 0;
            int i = 0;

            while (i < targetIndex)
            {
                char c = masked[i];
                if (c == '[')
                {
                    i = CSharpLexer.SkipBalanced(masked, i, targetIndex, '[', ']');
                    continue;
                }

                if (c == '{')
                {
                    int close = CSharpLexer.FindMatchingBrace(masked, i);
                    if (close >= 0 && close < targetIndex)
                    {
                        i = close + 1;
                        headerStart = i;
                        continue;
                    }

                    AppendEnclosingHeaderEntries(chain, stripped, masked, headerStart, i);
                    i++;
                    headerStart = i;
                    continue;
                }

                if (c == ';')
                {
                    TryAppendFileScopedNamespace(chain, stripped, masked, headerStart, i);
                    i++;
                    headerStart = i;
                    continue;
                }

                if (c == '}')
                {
                    i++;
                    headerStart = i;
                    continue;
                }

                i++;
            }

            return chain;
        }

        private static void TryAppendFileScopedNamespace(
            List<EnclosingScopeEntry> chain,
            string stripped,
            string masked,
            int headerStart,
            int semicolonIndex)
        {
            int pos = CSharpLexer.SkipWhitespace(masked, headerStart, semicolonIndex);
            if (pos >= semicolonIndex || masked[pos] == '@' || !CSharpLexer.IsIdentifierStart(masked[pos]))
            {
                return;
            }

            int wordEnd = CSharpLexer.ReadWord(masked, pos, semicolonIndex);
            if (!masked.AsSpan(pos, wordEnd - pos).Equals("namespace", StringComparison.Ordinal))
            {
                return;
            }

            string rawNs = stripped.Substring(wordEnd, semicolonIndex - wordEnd).Trim();
            foreach (string part in rawNs.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                string clean = part.Trim().TrimStart('@');
                if (!string.IsNullOrEmpty(clean))
                {
                    chain.Add(new EnclosingScopeEntry(clean, null, isType: false));
                }
            }
        }

        private static void AppendEnclosingHeaderEntries(
            List<EnclosingScopeEntry> chain,
            string stripped,
            string masked,
            int headerStart,
            int openBraceIndex)
        {
            int pos = headerStart;
            while (pos < openBraceIndex)
            {
                pos = CSharpLexer.SkipWhitespace(masked, pos, openBraceIndex);
                if (pos >= openBraceIndex)
                {
                    return;
                }

                if (masked[pos] == '[')
                {
                    pos = CSharpLexer.SkipBalanced(masked, pos, openBraceIndex, '[', ']');
                    continue;
                }

                if (!CSharpLexer.IsIdentifierStart(masked[pos]))
                {
                    return;
                }

                bool isEscaped = masked[pos] == '@';
                int wordEnd = CSharpLexer.ReadWord(masked, pos, openBraceIndex);
                string word = masked.Substring(pos, wordEnd - pos);

                if (!isEscaped && word == "namespace")
                {
                    string rawNs = stripped.Substring(wordEnd, openBraceIndex - wordEnd).Trim();
                    foreach (string part in rawNs.Split('.', StringSplitOptions.RemoveEmptyEntries))
                    {
                        string clean = part.Trim().TrimStart('@');
                        if (!string.IsNullOrEmpty(clean))
                        {
                            chain.Add(new EnclosingScopeEntry(clean, null, isType: false));
                        }
                    }
                    return;
                }

                if (!isEscaped && (word == "class" || word == "struct" || word == "interface" || word == "record"))
                {
                    int afterKind = wordEnd;
                    if (word == "record")
                    {
                        int nextStart = CSharpLexer.SkipWhitespace(masked, afterKind, openBraceIndex);
                        if (nextStart < openBraceIndex && masked[nextStart] != '@' && CSharpLexer.IsIdentifierStart(masked[nextStart]))
                        {
                            int nextEnd = CSharpLexer.ReadWord(masked, nextStart, openBraceIndex);
                            string nextWord = masked.Substring(nextStart, nextEnd - nextStart);
                            if (nextWord == "class" || nextWord == "struct")
                            {
                                afterKind = nextEnd;
                            }
                        }
                    }

                    int nameStart = CSharpLexer.SkipWhitespace(masked, afterKind, openBraceIndex);
                    if (nameStart < openBraceIndex && CSharpLexer.IsIdentifierStart(masked[nameStart]))
                    {
                        int nameEnd = CSharpLexer.ReadWord(stripped, nameStart, openBraceIndex);
                        string typeName = stripped.Substring(nameStart, nameEnd - nameStart).Trim().TrimStart('@');
                        int afterTypeName = CSharpLexer.SkipWhitespace(masked, nameEnd, openBraceIndex);
                        List<string>? outerTypeParams = null;

                        if (afterTypeName < openBraceIndex && masked[afterTypeName] == '<')
                        {
                            int gtEnd = CSharpLexer.SkipBalanced(masked, afterTypeName, openBraceIndex, '<', '>');
                            if (gtEnd > afterTypeName + 1 && masked[gtEnd - 1] == '>')
                            {
                                outerTypeParams = ParseDeclaredTypeParameters(
                                    stripped.Substring(afterTypeName + 1, gtEnd - afterTypeName - 2),
                                    masked.Substring(afterTypeName + 1, gtEnd - afterTypeName - 2));
                            }
                        }

                        if (!string.IsNullOrEmpty(typeName))
                        {
                            chain.Add(new EnclosingScopeEntry(typeName, outerTypeParams, isType: true));
                        }
                    }
                    return;
                }

                pos = wordEnd;
            }
        }

        private static List<string> ParseDeclaredTypeParameters(string rawStripped, string rawMasked)
        {
            var result = new List<string>();
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            int start = 0;

            for (int i = 0; i <= rawMasked.Length; i++)
            {
                bool atEnd = i == rawMasked.Length;
                if (!atEnd)
                {
                    char c = rawMasked[i];
                    if (c == '<') angleDepth++;
                    else if (c == '>' && angleDepth > 0) angleDepth--;
                    else if (c == '(') parenDepth++;
                    else if (c == ')' && parenDepth > 0) parenDepth--;
                    else if (c == '[') bracketDepth++;
                    else if (c == ']' && bracketDepth > 0) bracketDepth--;
                    else if (c != ',' || angleDepth != 0 || parenDepth != 0 || bracketDepth != 0)
                    {
                        continue;
                    }
                    else
                    {
                        ExtractSingleDeclaredTypeParam(result, rawStripped, rawMasked, start, i);
                        start = i + 1;
                        continue;
                    }
                }
                else
                {
                    ExtractSingleDeclaredTypeParam(result, rawStripped, rawMasked, start, i);
                }
            }

            return result;
        }

        private static void ExtractSingleDeclaredTypeParam(
            List<string> result,
            string rawStripped,
            string rawMasked,
            int start,
            int endExclusive)
        {
            int pos = start;
            while (pos < endExclusive)
            {
                pos = CSharpLexer.SkipWhitespace(rawMasked, pos, endExclusive);
                if (pos >= endExclusive)
                {
                    return;
                }

                if (rawMasked[pos] == '[')
                {
                    pos = CSharpLexer.SkipBalanced(rawMasked, pos, endExclusive, '[', ']');
                    continue;
                }

                if (rawMasked[pos] != '@' && CSharpLexer.IsIdentifierStart(rawMasked[pos]))
                {
                    int modEnd = CSharpLexer.ReadWord(rawMasked, pos, endExclusive);
                    string mod = rawMasked.Substring(pos, modEnd - pos);
                    if (mod == "in" || mod == "out")
                    {
                        pos = modEnd;
                        continue;
                    }
                }

                break;
            }

            if (pos < endExclusive && CSharpLexer.IsIdentifierStart(rawMasked[pos]))
            {
                int idEnd = CSharpLexer.ReadWord(rawStripped, pos, endExclusive);
                string cleanName = rawStripped.Substring(pos, idEnd - pos).Trim().TrimStart('@');
                if (!string.IsNullOrEmpty(cleanName))
                {
                    result.Add(cleanName);
                }
            }
        }

        private static Dictionary<string, string>? BuildInterfaceTypeArgumentMap(
            List<string>? suppliedArgs,
            List<string>? declaredTypeParams,
            Dictionary<string, string>? existingMap)
        {
            Dictionary<string, string>? map = existingMap != null
                ? new Dictionary<string, string>(existingMap, StringComparer.Ordinal)
                : null;

            if (declaredTypeParams == null ||
                declaredTypeParams.Count == 0 ||
                suppliedArgs == null ||
                suppliedArgs.Count != declaredTypeParams.Count)
            {
                return map != null && map.Count > 0 ? map : null;
            }

            for (int i = 0; i < declaredTypeParams.Count; i++)
            {
                string paramName = declaredTypeParams[i];
                string argValue = suppliedArgs[i].Trim();

                if (paramName.Equals(argValue.TrimStart('@'), StringComparison.Ordinal))
                {
                    // If an inner type parameter has an identity mapping (T -> T), ensure any outer mapping for T does not leak
                    map?.Remove(paramName);
                    continue;
                }

                map ??= new Dictionary<string, string>(StringComparer.Ordinal);
                map[paramName] = argValue;
            }

            return map != null && map.Count > 0 ? map : null;
        }

        private static string SubstituteTypeParameters(
            string text,
            Dictionary<string, string> typeParamMap,
            HashSet<string>? shadowedTypeParams = null)
        {
            if (string.IsNullOrEmpty(text) || typeParamMap.Count == 0)
            {
                return text;
            }

            bool[]? literalMask = text.IndexOfAny(new[] { '"', '\'' }) >= 0
                ? CSharpLexer.Scan(text).LiteralMask
                : null;

            StringBuilder? sb = null;
            int lastCopied = 0;
            int i = 0;

            while (i < text.Length)
            {
                if (literalMask != null && literalMask[i])
                {
                    i++;
                    continue;
                }

                if (CSharpLexer.IsIdentifierStart(text[i]))
                {
                    int idEnd = CSharpLexer.ReadWord(text, i, text.Length);
                    string rawIdent = text.Substring(i, idEnd - i);
                    string cleanIdent = rawIdent.TrimStart('@');

                    if ((shadowedTypeParams == null || !shadowedTypeParams.Contains(cleanIdent)) &&
                        typeParamMap.TryGetValue(cleanIdent, out string? replacement) &&
                        IsSubstitutableTypeIdentifierPosition(text, literalMask, i))
                    {
                        sb ??= new StringBuilder(text.Length + 16);
                        sb.Append(text, lastCopied, i - lastCopied);
                        sb.Append(replacement);
                        lastCopied = idEnd;
                    }

                    i = idEnd;
                    continue;
                }

                i++;
            }

            if (sb == null)
            {
                return text;
            }

            sb.Append(text, lastCopied, text.Length - lastCopied);
            return sb.ToString();
        }

        private static bool IsSubstitutableTypeIdentifierPosition(string text, bool[]? literalMask, int identStart)
        {
            int prevIdx = identStart - 1;
            while (prevIdx >= 0 && char.IsWhiteSpace(text[prevIdx]))
            {
                prevIdx--;
            }

            if (prevIdx < 0 || (literalMask != null && literalMask[prevIdx]))
            {
                return true;
            }

            char prev = text[prevIdx];
            // Do not substitute member/qualified suffix identifiers after '.' or '::'
            if (prev == '.' || prev == ':')
            {
                return false;
            }

            // Do not substitute parameter or tuple element names immediately following another type suffix
            if (prev == '>' || prev == '?' || prev == ')' || prev == '*')
            {
                return false;
            }

            if (prev == ']')
            {
                return IsPrecedingBracketAttribute(text, literalMask, prevIdx);
            }

            // If preceded by an identifier word, only substitute when that word is a parameter modifier (e.g. ref, out, in, params)
            if (char.IsLetterOrDigit(prev) || prev == '_')
            {
                int wordStart = ReadIdentifierBackward(text, 0, prevIdx + 1);
                if (wordStart < 0 || text[wordStart] == '@')
                {
                    return false;
                }

                string prevWord = text.Substring(wordStart, prevIdx + 1 - wordStart);
                return ParameterModifiers.Contains(prevWord);
            }

            return true;
        }

        private static bool IsPrecedingBracketAttribute(string text, bool[]? literalMask, int closeBracketIdx)
        {
            int cur = closeBracketIdx;
            while (cur >= 0 && text[cur] == ']')
            {
                int depth = 0;
                int openIdx = -1;
                for (int i = cur; i >= 0; i--)
                {
                    if (literalMask != null && literalMask[i])
                    {
                        continue;
                    }

                    if (text[i] == ']') depth++;
                    else if (text[i] == '[')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            openIdx = i;
                            break;
                        }
                    }
                }

                if (openIdx < 0)
                {
                    return false;
                }

                cur = openIdx - 1;
                while (cur >= 0 && char.IsWhiteSpace(text[cur]))
                {
                    cur--;
                }
            }

            if (cur < 0)
            {
                return true;
            }

            char beforeAttr = text[cur];
            return beforeAttr == ',' || beforeAttr == '(';
        }
    }
}
