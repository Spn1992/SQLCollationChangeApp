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
            "new", "unsafe", "virtual", "abstract", "static"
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
        private readonly Dictionary<string, (string BodyStripped, string BodyMasked, Dictionary<string, string>? TypeParamMap)> _interfaceBodyCache =
            new Dictionary<string, (string, string, Dictionary<string, string>?)>(StringComparer.OrdinalIgnoreCase);

        public void ClearCache()
        {
            lock (_cacheLock)
            {
                _filePathCache.Clear();
                _rootFileIndexCache.Clear();
                _fileContentCache.Clear();
                _scannedFileCache.Clear();
                _interfaceBodyCache.Clear();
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

            string? interfaceFile = FindInterfaceFile(interfaceName, contextFilePath, canonicalRoot);
            if (interfaceFile != null)
            {
                var scanned = GetOrScanFileContent(interfaceFile);
                if (scanned != null)
                {
                    var memberInfo = ExtractMemberFromScannedSource(
                        scanned.Value,
                        interfaceName,
                        memberName,
                        expectedParamTypes,
                        cacheKey: $"{interfaceFile}|{interfaceName}");
                    if (memberInfo != null)
                    {
                        return memberInfo;
                    }
                }
            }

            // Check contextFilePath when the file declares the interface alongside the implementing type,
            // only if contextFilePath is a .cs file confined within canonicalRoot
            if (!string.IsNullOrWhiteSpace(contextFilePath) &&
                PathBoundary.HasExtension(contextFilePath, ".cs") &&
                PathBoundary.TryResolveConfinedPath(contextFilePath, canonicalRoot, out string confinedContextPath) &&
                PathBoundary.HasExtension(confinedContextPath, ".cs"))
            {
                var contextScanned = GetOrScanFileContent(confinedContextPath);
                if (contextScanned != null && ContainsInterfaceDeclaration(contextScanned.Value.CommentsAndLiteralsMasked, interfaceName))
                {
                    var contextMember = ExtractMemberFromScannedSource(
                        contextScanned.Value,
                        interfaceName,
                        memberName,
                        expectedParamTypes,
                        cacheKey: $"{confinedContextPath}|{interfaceName}");
                    if (contextMember != null)
                    {
                        return contextMember;
                    }
                }
            }

            // Fallback: construct signature directly from diagnostic error if interface definition is not found
            return FallbackMemberInfo(memberName, expectedParamTypes);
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

            string? interfaceFile = FindInterfaceFile(interfaceName, contextFilePath, canonicalRoot);
            if (interfaceFile != null)
            {
                string? content = GetOrReadFileContent(interfaceFile);
                if (content != null)
                {
                    var members = ExtractRequiredMembersFromInterfaceSource(content, interfaceName);
                    if (members.Count > 0)
                    {
                        return members;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(contextFilePath) &&
                PathBoundary.HasExtension(contextFilePath, ".cs") &&
                PathBoundary.TryResolveConfinedPath(contextFilePath, canonicalRoot, out string confinedContextPath) &&
                PathBoundary.HasExtension(confinedContextPath, ".cs"))
            {
                var contextScanned = GetOrScanFileContent(contextFilePath);
                string? contextContent = GetOrReadFileContent(contextFilePath);
                if (contextScanned != null &&
                    contextContent != null &&
                    ContainsInterfaceDeclaration(contextScanned.Value.CommentsAndLiteralsMasked, interfaceName))
                {
                    return ExtractRequiredMembersFromInterfaceSource(contextContent, interfaceName);
                }
            }

            return new List<InterfaceMemberInfo>();
        }

        public List<InterfaceMemberInfo> ExtractRequiredMembersFromInterfaceSource(
            string sourceCode,
            string interfaceName)
        {
            var members = new List<InterfaceMemberInfo>();
            if (string.IsNullOrWhiteSpace(sourceCode) || string.IsNullOrWhiteSpace(interfaceName))
            {
                return members;
            }

            string shortName = GetShortInterfaceName(interfaceName);
            if (string.IsNullOrEmpty(shortName))
            {
                return members;
            }

            string sanitized = CSharpLexer.MaskCommentsAndLiterals(sourceCode, preserveQuoteDelimiters: false);
            var ifaceMatch = Regex.Match(sanitized, $@"\binterface\s+@?{Regex.Escape(shortName)}\b");
            if (!ifaceMatch.Success)
            {
                return members;
            }

            int openBrace = sanitized.IndexOf('{', ifaceMatch.Index);
            if (openBrace < 0)
            {
                return members;
            }

            int closeBrace = CSharpLexer.FindMatchingBrace(sanitized, openBrace);
            if (closeBrace < 0)
            {
                closeBrace = sanitized.Length;
            }

            var spans = CSharpSourceSanitizer.SplitTopLevelMemberSpans(sanitized, openBrace + 1, closeBrace);
            foreach (var (spanStart, spanEnd) in spans)
            {
                int declStart = CSharpSourceSanitizer.StripLeadingAttributes(sanitized, spanStart, spanEnd + 1);
                if (declStart > spanEnd)
                {
                    continue;
                }

                string sanDecl = sanitized.Substring(declStart, spanEnd - declStart + 1).Trim();
                string origDecl = sourceCode.Substring(declStart, spanEnd - declStart + 1).Trim();
                if (string.IsNullOrWhiteSpace(sanDecl))
                {
                    continue;
                }

                if (sanDecl.EndsWith(";", StringComparison.Ordinal))
                {
                    // Skip expression-bodied default interface members (e.g. void Foo() => Bar();)
                    if (HasTopLevelFatArrow(sanDecl))
                    {
                        continue;
                    }

                    int openParen = FindTopLevelChar(sanDecl, '(');
                    if (openParen < 0)
                    {
                        continue;
                    }

                    int closeParen = CSharpSourceSanitizer.FindMatchingParen(sanDecl, openParen);
                    if (closeParen < 0)
                    {
                        continue;
                    }

                    // Ensure only whitespace separates ')' and trailing ';'
                    string trailing = sanDecl.Substring(closeParen + 1, sanDecl.Length - closeParen - 2);
                    if (!string.IsNullOrWhiteSpace(trailing))
                    {
                        continue;
                    }

                    string headerSan = sanDecl.Substring(0, openParen).Trim();
                    string headerOrig = origDecl.Substring(0, openParen).Trim();

                    if (Regex.IsMatch(headerSan, @"\b(?:static|event|const|delegate|operator)\b"))
                    {
                        continue;
                    }

                    if (!TrySplitReturnTypeAndMemberName(headerOrig, out string returnType, out string mName))
                    {
                        continue;
                    }

                    string paramList = origDecl.Substring(openParen + 1, closeParen - openParen - 1).Trim();
                    members.Add(new InterfaceMemberInfo
                    {
                        MemberName = mName,
                        ReturnType = returnType,
                        ParameterList = paramList,
                        IsProperty = false
                    });
                }
                else if (sanDecl.EndsWith("}", StringComparison.Ordinal))
                {
                    int openAccBrace = FindTopLevelChar(sanDecl, '{');
                    if (openAccBrace < 0)
                    {
                        continue;
                    }

                    // If '(' appears before '{' at top level, this is a block-bodied default interface method
                    int openParen = FindTopLevelChar(sanDecl.Substring(0, openAccBrace), '(');
                    if (openParen >= 0)
                    {
                        continue;
                    }

                    string headerSan = sanDecl.Substring(0, openAccBrace).Trim();
                    string headerOrig = origDecl.Substring(0, openAccBrace).Trim();

                    // Skip static members, events, indexers, and nested types
                    if (Regex.IsMatch(headerSan, @"\b(?:static|event|class|struct|interface|enum|record)\b") ||
                        Regex.IsMatch(headerSan, @"\bthis\s*\["))
                    {
                        continue;
                    }

                    string sanAccessors = sanDecl.Substring(openAccBrace + 1, sanDecl.Length - openAccBrace - 2);
                    // Skip default property implementations (accessor bodies with '{' or '=>')
                    if (sanAccessors.Contains('{') || sanAccessors.Contains("=>", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    bool hasGetter = Regex.IsMatch(sanAccessors, @"\bget\s*;");
                    bool hasSetter = Regex.IsMatch(sanAccessors, @"\b(?:set|init)\s*;");
                    if (!hasGetter && !hasSetter)
                    {
                        continue;
                    }

                    if (!TrySplitReturnTypeAndMemberName(headerOrig, out string returnType, out string pName))
                    {
                        continue;
                    }

                    members.Add(new InterfaceMemberInfo
                    {
                        MemberName = pName,
                        ReturnType = returnType,
                        IsProperty = true,
                        HasGetter = hasGetter,
                        HasSetter = hasSetter
                    });
                }
            }

            return members;
        }

        private static bool HasTopLevelFatArrow(string sanitizedDecl)
        {
            int parenDepth = 0;
            int braceDepth = 0;
            int bracketDepth = 0;

            for (int i = 0; i < sanitizedDecl.Length - 1; i++)
            {
                char c = sanitizedDecl[i];
                if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '{') braceDepth++;
                else if (c == '}' && braceDepth > 0) braceDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == '=' && sanitizedDecl[i + 1] == '>' &&
                         parenDepth == 0 && braceDepth == 0 && bracketDepth == 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static int FindTopLevelChar(string sanitizedDecl, char target)
        {
            int parenDepth = 0;
            int braceDepth = 0;
            int bracketDepth = 0;

            for (int i = 0; i < sanitizedDecl.Length; i++)
            {
                char c = sanitizedDecl[i];
                if (c == target && parenDepth == 0 && braceDepth == 0 && bracketDepth == 0)
                {
                    return i;
                }
                if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '{') braceDepth++;
                else if (c == '}' && braceDepth > 0) braceDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
            }

            return -1;
        }

        private static bool TrySplitReturnTypeAndMemberName(
            string headerOrig,
            out string returnType,
            out string memberName)
        {
            returnType = string.Empty;
            memberName = string.Empty;

            // Strip interface member modifiers
            string cleaned = Regex.Replace(
                headerOrig.Trim(),
                @"^(?:(?:public|internal|protected|private|new|abstract|virtual|unsafe|partial)\s+)+",
                "");

            // Strip generic method type parameter list if present (e.g. QueryAsync<T>)
            if (cleaned.EndsWith(">", StringComparison.Ordinal))
            {
                int depth = 0;
                for (int i = cleaned.Length - 1; i >= 0; i--)
                {
                    if (cleaned[i] == '>') depth++;
                    else if (cleaned[i] == '<')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            cleaned = cleaned.Substring(0, i).TrimEnd();
                            break;
                        }
                    }
                }
            }

            var nameMatch = Regex.Match(cleaned, @"(?<=[\s>\?\)\]])(?<name>@?[A-Za-z_][A-Za-z0-9_]*)\s*$");
            if (!nameMatch.Success)
            {
                return false;
            }

            memberName = nameMatch.Groups["name"].Value.Trim();
            returnType = cleaned.Substring(0, nameMatch.Index).Trim();
            return !string.IsNullOrWhiteSpace(returnType) && !string.IsNullOrWhiteSpace(memberName);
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
            return ExtractMemberFromInterfaceSourceCore(sourceCode, interfaceName, memberName, expectedParamTypes, cacheKey: null);
        }

        private InterfaceMemberInfo? ExtractMemberFromInterfaceSourceCore(
            string sourceCode,
            string interfaceName,
            string memberName,
            string expectedParamTypes,
            string? cacheKey)
        {
            if (string.IsNullOrWhiteSpace(sourceCode) || string.IsNullOrWhiteSpace(memberName))
            {
                return null;
            }

            var scanned = CSharpLexer.Scan(sourceCode);
            return ExtractMemberFromScannedSource(scanned, interfaceName, memberName, expectedParamTypes, cacheKey);
        }

        private InterfaceMemberInfo? ExtractMemberFromScannedSource(
            ScannedSource scanned,
            string interfaceName,
            string memberName,
            string expectedParamTypes,
            string? cacheKey = null)
        {
            if (string.IsNullOrWhiteSpace(memberName))
            {
                return null;
            }

            (string bodyStripped, string bodyMasked, Dictionary<string, string>? typeParamMap) bodySlices =
                (string.Empty, string.Empty, null);
            bool foundCached = false;

            if (!string.IsNullOrEmpty(cacheKey))
            {
                lock (_cacheLock)
                {
                    if (_interfaceBodyCache.TryGetValue(cacheKey, out var cachedSlices))
                    {
                        bodySlices = cachedSlices;
                        foundCached = true;
                    }
                }
            }

            if (!foundCached)
            {
                bodySlices = ExtractInterfaceBodySlices(scanned, interfaceName);
                if (!string.IsNullOrEmpty(cacheKey))
                {
                    lock (_cacheLock)
                    {
                        _interfaceBodyCache[cacheKey] = bodySlices;
                    }
                }
            }

            var (bodyStripped, bodyMasked, typeParamMap) = bodySlices;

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
                            if (braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                            {
                                AddSliceIfNonEmpty(list, bodyStripped, bodyMasked, start, i + 1);
                                start = i + 1;
                            }
                        }
                        break;
                    case ';':
                        if (braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                        {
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

        private static int SkipAttributesAndMemberModifiers(string declMasked, out bool isEvent)
        {
            isEvent = false;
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
            string targetBaseMemberName,
            Dictionary<string, string>? typeParamMap,
            out InterfaceMemberInfo info)
        {
            info = null!;
            if (!declMasked.EndsWith(";", StringComparison.Ordinal))
            {
                return false;
            }

            int pos = SkipAttributesAndMemberModifiers(declMasked, out bool isEvent);
            if (isEvent || pos >= declMasked.Length - 1)
            {
                return false;
            }

            // Reject expression-bodied default interface methods ('=> ...;')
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

            if (cursor > pos && declMasked[cursor - 1] == '>')
            {
                int ltIdx = FindMatchingOpenAngle(declMasked, pos, cursor - 1);
                if (ltIdx > pos)
                {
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
            string cleanParsedName = parsedName.TrimStart('@');
            if (!cleanParsedName.Equals(targetBaseMemberName, StringComparison.Ordinal))
            {
                return false;
            }

            string rawReturnType = declStripped.Substring(pos, nameStart - pos);
            string returnType = FormatReturnType(rawReturnType);
            if (string.IsNullOrWhiteSpace(returnType) || !IsBalancedTypeTokens(returnType))
            {
                return false;
            }

            string rawParams = declStripped.Substring(openParen + 1, closeParen - openParen - 1);
            string paramList = CSharpLexer.CollapseWhitespacePreservingLiterals(rawParams);

            if (typeParamMap != null && typeParamMap.Count > 0)
            {
                returnType = SubstituteTypeParameters(returnType, typeParamMap);
                paramList = SubstituteTypeParameters(paramList, typeParamMap);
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
            string targetBaseMemberName,
            Dictionary<string, string>? typeParamMap,
            out InterfaceMemberInfo info)
        {
            info = null!;
            if (!declMasked.EndsWith("}", StringComparison.Ordinal))
            {
                return false;
            }

            int pos = SkipAttributesAndMemberModifiers(declMasked, out bool isEvent);
            if (isEvent || pos >= declMasked.Length - 1)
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
            string cleanParsedName = parsedName.TrimStart('@');
            if (!cleanParsedName.Equals(targetBaseMemberName, StringComparison.Ordinal))
            {
                return false;
            }

            string rawReturnType = declStripped.Substring(pos, nameStart - pos);
            string returnType = FormatReturnType(rawReturnType);
            if (string.IsNullOrWhiteSpace(returnType) || !IsBalancedTypeTokens(returnType))
            {
                return false;
            }

            string access = CSharpLexer.CollapseWhitespacePreservingLiterals(
                declStripped.Substring(openBrace + 1, closeBrace - openBrace - 1));

            bool hasGetter = Regex.IsMatch(access, @"\bget\b");
            bool hasSetter = Regex.IsMatch(access, @"\bset\b");
            bool hasInit = Regex.IsMatch(access, @"\binit\b");
            if (!hasGetter && !hasSetter && !hasInit)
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
                HasSetter = hasSetter || hasInit
            };
            return true;
        }

        private static string FormatReturnType(string rawReturnType)
        {
            string collapsed = CSharpLexer.CollapseWhitespacePreservingLiterals(rawReturnType);
            if (string.IsNullOrEmpty(collapsed))
            {
                return collapsed;
            }

            var sb = new StringBuilder(collapsed.Length);
            for (int i = 0; i < collapsed.Length; i++)
            {
                char c = collapsed[i];
                if (c == ' ')
                {
                    char prev = sb.Length > 0 ? sb[sb.Length - 1] : '\0';
                    char next = i + 1 < collapsed.Length ? collapsed[i + 1] : '\0';
                    if (prev == '<' || prev == '(' || prev == '[' || prev == '.' ||
                        next == '>' || next == ')' || next == ']' || next == ',' || next == '[' || next == '?')
                    {
                        continue;
                    }
                }
                sb.Append(c);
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

        private static (string BodyStripped, string BodyMasked, Dictionary<string, string>? TypeParamMap) ExtractInterfaceBodySlices(
            ScannedSource scanned,
            string interfaceName)
        {
            string shortName = GetShortInterfaceName(interfaceName);
            string stripped = scanned.CommentStripped;
            string masked = scanned.CommentsAndLiteralsMasked;

            if (string.IsNullOrEmpty(shortName))
            {
                return (stripped, masked, null);
            }

            var ifaceMatch = Regex.Match(masked, $@"\binterface\s+@?{Regex.Escape(shortName)}\b");
            if (!ifaceMatch.Success)
            {
                return (stripped, masked, null);
            }

            int afterName = ifaceMatch.Index + ifaceMatch.Length;
            afterName = CSharpLexer.SkipWhitespace(masked, afterName, masked.Length);

            List<string>? declaredTypeParams = null;
            if (afterName < masked.Length && masked[afterName] == '<')
            {
                int gtEnd = CSharpLexer.SkipBalanced(masked, afterName, masked.Length, '<', '>');
                if (gtEnd > afterName + 1)
                {
                    string rawParams = stripped.Substring(afterName + 1, gtEnd - afterName - 2);
                    declaredTypeParams = new List<string>();
                    foreach (var tp in CSharpLexer.SplitTopLevelCommas(rawParams))
                    {
                        // Strip variance modifiers 'in' / 'out'
                        string cleanTp = Regex.Replace(tp.Trim(), @"^(?:in|out)\s+", "");
                        if (cleanTp.Length > 0) declaredTypeParams.Add(cleanTp);
                    }
                }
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
                else if (c == '{' && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    openBrace = i;
                    break;
                }
            }

            if (openBrace < 0)
            {
                return (stripped, masked, null);
            }

            var typeParamMap = BuildInterfaceTypeArgumentMap(interfaceName, declaredTypeParams);

            int closeBrace = CSharpLexer.FindMatchingBrace(masked, openBrace);
            if (closeBrace > openBrace)
            {
                int len = closeBrace - openBrace - 1;
                return (stripped.Substring(openBrace + 1, len), masked.Substring(openBrace + 1, len), typeParamMap);
            }

            return (stripped.Substring(openBrace + 1), masked.Substring(openBrace + 1), typeParamMap);
        }

        private static Dictionary<string, string>? BuildInterfaceTypeArgumentMap(
            string interfaceName,
            List<string>? declaredTypeParams)
        {
            if (declaredTypeParams == null || declaredTypeParams.Count == 0)
            {
                return null;
            }

            // Extract last top-level <...> on interfaceName if present
            int lt = interfaceName.IndexOf('<');
            int gt = interfaceName.LastIndexOf('>');
            if (lt < 0 || gt <= lt)
            {
                return null;
            }

            var suppliedArgs = CSharpLexer.SplitTopLevelCommas(interfaceName.Substring(lt + 1, gt - lt - 1));
            if (suppliedArgs.Count != declaredTypeParams.Count)
            {
                return null;
            }

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < declaredTypeParams.Count; i++)
            {
                if (!declaredTypeParams[i].Equals(suppliedArgs[i], StringComparison.Ordinal))
                {
                    map[declaredTypeParams[i]] = suppliedArgs[i];
                }
            }

            return map.Count > 0 ? map : null;
        }

        private static string SubstituteTypeParameters(string text, Dictionary<string, string> typeParamMap)
        {
            string result = text;
            foreach (var kvp in typeParamMap)
            {
                result = Regex.Replace(result, $@"\b{Regex.Escape(kvp.Key)}\b", kvp.Value);
            }
            return result;
        }
    }
}
