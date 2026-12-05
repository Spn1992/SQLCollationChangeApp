using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace MSBuildDiagnosticPatcher.Patcher
{
    internal static class PathBoundary
    {
        private const int MaxSymlinkHops = 40;

        internal static StringComparison PathComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        internal static StringComparer PathComparer =>
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        public static bool IsUncPath(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return false;
            }

            string trimmed = rawPath.Trim();
            if (trimmed.Length >= 2)
            {
                if (trimmed[0] == '\\' && trimmed[1] == '\\')
                {
                    // Covers \\server\share and \\?\UNC\server\share (as well as device paths)
                    return true;
                }

                if (trimmed[0] == '/' && trimmed[1] == '/' && (trimmed.Length == 2 || trimmed[2] != '/'))
                {
                    // Covers //server/share
                    return true;
                }
            }

            if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) && uri.IsUnc)
            {
                return true;
            }

            return false;
        }

        public static bool HasWindowsDrivePrefix(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return false;
            }

            string trimmed = rawPath.Trim();
            return trimmed.Length >= 3 &&
                   char.IsAsciiLetter(trimmed[0]) &&
                   trimmed[1] == ':' &&
                   (trimmed[2] == '\\' || trimmed[2] == '/');
        }

        public static bool HasExtension(string? path, string expectedExtension)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(expectedExtension))
            {
                return false;
            }

            string trimmed = path.Trim();
            if (trimmed.IndexOf('\0') >= 0)
            {
                return false;
            }

            // Normalize backslashes on non-Windows solely for extension inspection so "foo\bar.txt" is recognized
            string normalizedForExt = !OperatingSystem.IsWindows() ? trimmed.Replace('\\', '/') : trimmed;
            string ext = Path.GetExtension(normalizedForExt);
            return string.Equals(ext, expectedExtension, StringComparison.OrdinalIgnoreCase);
        }

        public static bool TryNormalizeProjectRoot(string? projectRoot, out string canonicalRoot)
        {
            return TryNormalizeProjectRoot(projectRoot, out canonicalRoot, out _);
        }

        public static bool TryNormalizeProjectRoot(string? projectRoot, out string canonicalRoot, out bool rootIsUnc)
        {
            canonicalRoot = string.Empty;
            rootIsUnc = false;

            try
            {
                string rawRoot = string.IsNullOrWhiteSpace(projectRoot)
                    ? Directory.GetCurrentDirectory()
                    : projectRoot.Trim();

                if (string.IsNullOrWhiteSpace(rawRoot) || rawRoot.IndexOf('\0') >= 0)
                {
                    return false;
                }

                bool rawIsUnc = IsUncPath(rawRoot);
                if (!OperatingSystem.IsWindows() && rawIsUnc)
                {
                    return false;
                }

                if (!OperatingSystem.IsWindows() && HasWindowsDrivePrefix(rawRoot))
                {
                    return false;
                }

                string fullRoot = Path.GetFullPath(rawRoot);
                if (!ResolveSymlinksAlongExistingSegments(fullRoot, out string resolvedRoot))
                {
                    return false;
                }

                canonicalRoot = TrimTrailingSeparatorsPreservingRoot(resolvedRoot);
                rootIsUnc = rawIsUnc || IsUncPath(canonicalRoot);
                return !string.IsNullOrEmpty(canonicalRoot);
            }
            catch
            {
                canonicalRoot = string.Empty;
                rootIsUnc = false;
                return false;
            }
        }

        public static bool TryResolveConfinedPath(string? rawPath, string canonicalRoot, out string confinedCanonicalPath)
        {
            confinedCanonicalPath = string.Empty;

            if (string.IsNullOrWhiteSpace(rawPath) || string.IsNullOrWhiteSpace(canonicalRoot))
            {
                return false;
            }

            string trimmed = rawPath.Trim();
            if (trimmed.IndexOf('\0') >= 0)
            {
                return false;
            }

            bool rootIsUnc = IsUncPath(canonicalRoot);
            if (!rootIsUnc && IsUncPath(trimmed))
            {
                return false;
            }

            if (!OperatingSystem.IsWindows() && HasWindowsDrivePrefix(trimmed))
            {
                return false;
            }

            try
            {
                string normalizedRoot = TrimTrailingSeparatorsPreservingRoot(canonicalRoot);
                string combined;
                if (Path.IsPathRooted(trimmed))
                {
                    combined = Path.GetFullPath(trimmed);
                }
                else
                {
                    string normalizedRel = NormalizeRelativeSeparators(trimmed);
                    if (Path.IsPathRooted(normalizedRel))
                    {
                        return false;
                    }
                    combined = Path.GetFullPath(Path.Combine(normalizedRoot, normalizedRel));
                }

                if (!rootIsUnc && IsUncPath(combined))
                {
                    return false;
                }

                if (!ResolveSymlinksAlongExistingSegments(combined, out string resolved))
                {
                    return false;
                }

                if (!rootIsUnc && IsUncPath(resolved))
                {
                    return false;
                }

                string normalizedCandidate = TrimTrailingSeparatorsPreservingRoot(resolved);
                if (!IsPathWithinRoot(normalizedCandidate, normalizedRoot))
                {
                    return false;
                }

                confinedCanonicalPath = normalizedCandidate;
                return true;
            }
            catch
            {
                confinedCanonicalPath = string.Empty;
                return false;
            }
        }

        public static bool IsPathWithinRoot(string candidateCanonical, string canonicalRoot)
        {
            if (string.IsNullOrWhiteSpace(candidateCanonical) || string.IsNullOrWhiteSpace(canonicalRoot))
            {
                return false;
            }

            bool rootIsUnc = IsUncPath(canonicalRoot);
            if (!rootIsUnc && IsUncPath(candidateCanonical))
            {
                return false;
            }

            string normRoot = TrimTrailingSeparatorsPreservingRoot(canonicalRoot);
            string normCandidate = TrimTrailingSeparatorsPreservingRoot(candidateCanonical);

            if (string.Equals(normCandidate, normRoot, PathComparison))
            {
                return true;
            }

            string rootWithSeparator = EndsWithDirectorySeparator(normRoot)
                ? normRoot
                : normRoot + Path.DirectorySeparatorChar;

            if (!normCandidate.StartsWith(rootWithSeparator, PathComparison))
            {
                return false;
            }

            try
            {
                string rel = Path.GetRelativePath(normRoot, normCandidate);
                if (string.IsNullOrEmpty(rel) || Path.IsPathRooted(rel))
                {
                    return false;
                }

                if (string.Equals(rel, "..", StringComparison.Ordinal) ||
                    rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                    rel.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
                {
                    return false;
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool PathsEqual(string pathA, string pathB)
        {
            string normA = TrimTrailingSeparatorsPreservingRoot(pathA);
            string normB = TrimTrailingSeparatorsPreservingRoot(pathB);
            return string.Equals(normA, normB, PathComparison);
        }

        internal static string NormalizeRelativeSeparators(string path)
        {
            if (!OperatingSystem.IsWindows() &&
                path.IndexOf('\\') >= 0 &&
                !HasWindowsDrivePrefix(path) &&
                !IsUncPath(path))
            {
                return path.Replace('\\', Path.DirectorySeparatorChar);
            }

            return path;
        }

        internal static bool ResolveSymlinksAlongExistingSegments(string fullPath, out string canonicalPath)
        {
            canonicalPath = string.Empty;
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                return false;
            }

            try
            {
                return ResolveSymlinksCore(Path.GetFullPath(fullPath), hopsRemaining: MaxSymlinkHops, out canonicalPath);
            }
            catch
            {
                canonicalPath = string.Empty;
                return false;
            }
        }

        private static bool ResolveSymlinksCore(string fullPath, int hopsRemaining, out string canonicalPath)
        {
            canonicalPath = string.Empty;
            if (hopsRemaining < 0)
            {
                return false;
            }

            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root))
            {
                return false;
            }

            string remainder = fullPath.Substring(root.Length);
            string[] segments = remainder.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);

            string current = root;
            for (int i = 0; i < segments.Length; i++)
            {
                current = Path.Combine(current, segments[i]);

                if (TryResolveSingleSymlinkTarget(current, out string? linkTargetFull))
                {
                    if (hopsRemaining == 0 || string.IsNullOrEmpty(linkTargetFull))
                    {
                        return false;
                    }

                    if (!OperatingSystem.IsWindows() && IsUncPath(linkTargetFull))
                    {
                        return false;
                    }

                    string rebuilt = linkTargetFull!;
                    for (int rest = i + 1; rest < segments.Length; rest++)
                    {
                        rebuilt = Path.Combine(rebuilt, segments[rest]);
                    }

                    return ResolveSymlinksCore(Path.GetFullPath(rebuilt), hopsRemaining - 1, out canonicalPath);
                }
            }

            canonicalPath = current;
            return true;
        }

        private static bool TryResolveSingleSymlinkTarget(string segmentPath, out string? resolvedTargetFullPath)
        {
            resolvedTargetFullPath = null;

            bool dirExists = Directory.Exists(segmentPath);
            bool fileExists = !dirExists && File.Exists(segmentPath);

            FileSystemInfo fsi = dirExists
                ? new DirectoryInfo(segmentPath)
                : new FileInfo(segmentPath);

            // Fast-path non-existent non-symlink segments without throwing first-chance exceptions
            if (!dirExists && !fileExists && fsi.LinkTarget == null)
            {
                return false;
            }

            // Check ResolveLinkTarget(returnFinalTarget: false) via FileSystemInfo.
            // Works for existing file symlinks, directory symlinks, and dangling symlinks alike.
            FileSystemInfo? targetInfo = null;
            try
            {
                targetInfo = fsi.ResolveLinkTarget(returnFinalTarget: false);
            }
            catch
            {
                if (fsi.LinkTarget != null)
                {
                    resolvedTargetFullPath = null;
                    return true; // Fail closed when a link exists but cannot be resolved
                }
                return false;
            }

            if (targetInfo == null)
            {
                if (fsi.LinkTarget == null)
                {
                    return false;
                }

                string rawLink = fsi.LinkTarget;
                if (IsUncPath(rawLink))
                {
                    resolvedTargetFullPath = rawLink;
                    return true;
                }

                string? parentDir = Path.GetDirectoryName(segmentPath);
                resolvedTargetFullPath = Path.IsPathRooted(rawLink) || string.IsNullOrEmpty(parentDir)
                    ? Path.GetFullPath(rawLink)
                    : Path.GetFullPath(Path.Combine(parentDir, NormalizeRelativeSeparators(rawLink)));
                return true;
            }

            // Use LinkTarget when relative to guarantee resolution relative to segmentPath's parent directory
            string? rawTarget = fsi.LinkTarget;
            if (!string.IsNullOrEmpty(rawTarget))
            {
                if (IsUncPath(rawTarget))
                {
                    resolvedTargetFullPath = rawTarget;
                    return true;
                }

                if (!Path.IsPathRooted(rawTarget))
                {
                    string? parentDir = Path.GetDirectoryName(segmentPath);
                    if (!string.IsNullOrEmpty(parentDir))
                    {
                        resolvedTargetFullPath = Path.GetFullPath(Path.Combine(parentDir, NormalizeRelativeSeparators(rawTarget)));
                        return true;
                    }
                }
            }

            resolvedTargetFullPath = targetInfo.FullName;
            return true;
        }

        private static string TrimTrailingSeparatorsPreservingRoot(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath))
            {
                return string.Empty;
            }

            string? pathRoot = Path.GetPathRoot(fullPath);
            if (!string.IsNullOrEmpty(pathRoot) && string.Equals(fullPath, pathRoot, PathComparison))
            {
                return fullPath;
            }

            string trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.IsNullOrEmpty(pathRoot) && trimmed.Length < pathRoot.Length)
            {
                return pathRoot;
            }

            return string.IsNullOrEmpty(trimmed) ? fullPath : trimmed;
        }

        private static bool EndsWithDirectorySeparator(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            char last = path[path.Length - 1];
            return last == Path.DirectorySeparatorChar || last == Path.AltDirectorySeparatorChar;
        }

        public static bool IsValidCSharpIdentifier(string? identifier)
        {
            if (string.IsNullOrWhiteSpace(identifier))
            {
                return false;
            }

            string s = identifier.Trim();
            if (s.Length != identifier.Length)
            {
                return false;
            }

            int start = 0;
            if (s[0] == '@')
            {
                start = 1;
                if (s.Length == 1)
                {
                    return false;
                }
            }

            char first = s[start];
            if (!IsIdentifierStartChar(first))
            {
                return false;
            }

            for (int i = start + 1; i < s.Length; i++)
            {
                if (!IsIdentifierPartChar(s[i]))
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsValidMemberName(string? memberName)
        {
            if (string.IsNullOrWhiteSpace(memberName))
            {
                return false;
            }

            string s = memberName.Trim();
            if (ContainsDisallowedTypeCharacters(s) || !ValidateColonsAreOnlyGlobalAlias(s))
            {
                return false;
            }

            // Support indexer member syntax: this[T1, T2] (including tuple, array, generic, and global:: types)
            if (s.StartsWith("this", StringComparison.Ordinal) && s.Length > 4)
            {
                int pos = 4;
                while (pos < s.Length && char.IsWhiteSpace(s[pos]))
                {
                    pos++;
                }

                if (pos < s.Length && s[pos] == '[')
                {
                    if (!s.EndsWith("]", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    // Ensure the opening '[' at pos matches the final ']' (reject e.g. "this[int][string]")
                    int bracketDepth = 0;
                    for (int i = pos; i < s.Length; i++)
                    {
                        if (s[i] == '[') bracketDepth++;
                        else if (s[i] == ']')
                        {
                            bracketDepth--;
                            if (bracketDepth == 0 && i != s.Length - 1)
                            {
                                return false;
                            }
                            if (bracketDepth < 0)
                            {
                                return false;
                            }
                        }
                    }

                    if (bracketDepth != 0)
                    {
                        return false;
                    }

                    string indexerParams = s.Substring(pos + 1, s.Length - pos - 2);
                    return ValidateBalancedTypeArgumentList(indexerParams);
                }
            }

            int openAngle = s.IndexOf('<');
            if (openAngle < 0)
            {
                if (s.IndexOf('>') >= 0 || s.IndexOf('.') >= 0 || s.IndexOf(':') >= 0)
                {
                    return false;
                }

                return IsValidCSharpIdentifier(s);
            }

            if (!s.EndsWith(">", StringComparison.Ordinal))
            {
                return false;
            }

            string baseId = s.Substring(0, openAngle).Trim();
            if (baseId.IndexOf('.') >= 0 || baseId.IndexOf(':') >= 0 || !IsValidCSharpIdentifier(baseId))
            {
                return false;
            }

            // Ensure '<' at openAngle matches the final '>' (reject e.g. "Foo<int>.Bar<string>")
            int angleDepth = 0;
            for (int i = openAngle; i < s.Length; i++)
            {
                if (s[i] == '<') angleDepth++;
                else if (s[i] == '>')
                {
                    angleDepth--;
                    if (angleDepth == 0 && i != s.Length - 1)
                    {
                        return false;
                    }
                    if (angleDepth < 0)
                    {
                        return false;
                    }
                }
            }

            if (angleDepth != 0)
            {
                return false;
            }

            string typeArgs = s.Substring(openAngle + 1, s.Length - openAngle - 2);
            return ValidateBalancedTypeArgumentList(typeArgs);
        }

        public static bool IsValidTypeOrInterfaceName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            string s = name.Trim();
            if (ContainsDisallowedTypeCharacters(s))
            {
                return false;
            }

            if (s.StartsWith("global::", StringComparison.Ordinal))
            {
                s = s.Substring("global::".Length);
                if (string.IsNullOrWhiteSpace(s))
                {
                    return false;
                }
            }

            // Reject any remaining ':' outside "global::" inside generic type arguments
            if (!ValidateColonsAreOnlyGlobalAlias(s))
            {
                return false;
            }

            // Split qualified segments at depth 0; reject leading/trailing/consecutive dots ("..", ".Foo", "Foo.")
            var segments = new List<string>();
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            int segStart = 0;

            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '<') angleDepth++;
                else if (c == '>')
                {
                    angleDepth--;
                    if (angleDepth < 0) return false;
                }
                else if (c == '(') parenDepth++;
                else if (c == ')')
                {
                    parenDepth--;
                    if (parenDepth < 0) return false;
                }
                else if (c == '[') bracketDepth++;
                else if (c == ']')
                {
                    bracketDepth--;
                    if (bracketDepth < 0) return false;
                }
                else if ((c == '.' || c == '+') && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    if (i == segStart)
                    {
                        return false;
                    }

                    segments.Add(s.Substring(segStart, i - segStart));
                    segStart = i + 1;
                }
            }

            if (angleDepth != 0 || parenDepth != 0 || bracketDepth != 0 || segStart >= s.Length)
            {
                return false;
            }

            segments.Add(s.Substring(segStart));

            foreach (string rawSeg in segments)
            {
                string seg = rawSeg.Trim();
                if (string.IsNullOrEmpty(seg))
                {
                    return false;
                }

                int openAngle = seg.IndexOf('<');
                string basePart = openAngle >= 0 ? seg.Substring(0, openAngle).Trim() : seg;

                // Support metadata arity suffix like IRepo`1 if present
                int backtick = basePart.IndexOf('`');
                if (backtick >= 0)
                {
                    if (backtick == 0 || backtick == basePart.Length - 1)
                    {
                        return false;
                    }
                    for (int k = backtick + 1; k < basePart.Length; k++)
                    {
                        if (!char.IsAsciiDigit(basePart[k]))
                        {
                            return false;
                        }
                    }
                    basePart = basePart.Substring(0, backtick);
                }

                if (!IsValidCSharpIdentifier(basePart))
                {
                    return false;
                }

                if (openAngle >= 0)
                {
                    if (!seg.EndsWith(">", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    string innerArgs = seg.Substring(openAngle + 1, seg.Length - openAngle - 2);
                    if (!ValidateBalancedTypeArgumentList(innerArgs))
                    {
                        return false;
                    }
                }
                else if (seg.IndexOf('>') >= 0)
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsSafeParameterTypeList(string? expectedParams)
        {
            if (string.IsNullOrEmpty(expectedParams))
            {
                return true;
            }

            if (ContainsDisallowedTypeCharacters(expectedParams) ||
                !ValidateColonsAreOnlyGlobalAlias(expectedParams) ||
                expectedParams.Contains("..", StringComparison.Ordinal))
            {
                return false;
            }

            int angle = 0;
            int paren = 0;
            int bracket = 0;
            for (int i = 0; i < expectedParams.Length; i++)
            {
                char c = expectedParams[i];
                if (c == '<') angle++;
                else if (c == '>') { if (--angle < 0) return false; }
                else if (c == '(') paren++;
                else if (c == ')') { if (--paren < 0) return false; }
                else if (c == '[') bracket++;
                else if (c == ']') { if (--bracket < 0) return false; }
            }

            return angle == 0 && paren == 0 && bracket == 0;
        }

        private static bool ValidateBalancedTypeArgumentList(string innerArgs)
        {
            if (string.IsNullOrWhiteSpace(innerArgs))
            {
                return false;
            }

            if (ContainsDisallowedTypeCharacters(innerArgs) ||
                !ValidateColonsAreOnlyGlobalAlias(innerArgs) ||
                innerArgs.Contains("..", StringComparison.Ordinal))
            {
                return false;
            }

            int angle = 0;
            int paren = 0;
            int bracket = 0;
            int itemStart = 0;
            bool itemHasIdentifier = false;

            for (int i = 0; i < innerArgs.Length; i++)
            {
                char c = innerArgs[i];
                if (IsIdentifierStartChar(c))
                {
                    itemHasIdentifier = true;
                }

                if (c == '<') angle++;
                else if (c == '>') { if (--angle < 0) return false; }
                else if (c == '(') paren++;
                else if (c == ')') { if (--paren < 0) return false; }
                else if (c == '[') bracket++;
                else if (c == ']') { if (--bracket < 0) return false; }
                else if (c == ',' && angle == 0 && paren == 0 && bracket == 0)
                {
                    if (i == itemStart || !itemHasIdentifier)
                    {
                        return false;
                    }
                    itemStart = i + 1;
                    itemHasIdentifier = false;
                }
            }

            return angle == 0 && paren == 0 && bracket == 0 && itemStart < innerArgs.Length && itemHasIdentifier;
        }

        private static bool ContainsDisallowedTypeCharacters(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsControl(c) ||
                    c == '/' ||
                    c == '\\' ||
                    c == '"' ||
                    c == '\'' ||
                    c == ';' ||
                    c == '{' ||
                    c == '}' ||
                    c == '|' ||
                    c == '*')
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ValidateColonsAreOnlyGlobalAlias(string text)
        {
            int idx = 0;
            while (idx < text.Length)
            {
                int colon = text.IndexOf(':', idx);
                if (colon < 0)
                {
                    return true;
                }

                // Must be preceded by "global" and followed by ':'
                if (colon < 6 ||
                    colon + 1 >= text.Length ||
                    text[colon + 1] != ':' ||
                    !text.AsSpan(colon - 6, 6).Equals("global", StringComparison.Ordinal))
                {
                    return false;
                }

                if (colon > 6 && IsIdentifierPartChar(text[colon - 7]))
                {
                    return false;
                }

                int afterAlias = colon + 2;
                if (afterAlias >= text.Length || (!IsIdentifierStartChar(text[afterAlias]) && text[afterAlias] != '@'))
                {
                    return false;
                }

                idx = afterAlias;
            }

            return true;
        }

        private static bool IsIdentifierStartChar(char c)
        {
            return char.IsLetter(c) || c == '_';
        }

        private static bool IsIdentifierPartChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_';
        }
    }
}
