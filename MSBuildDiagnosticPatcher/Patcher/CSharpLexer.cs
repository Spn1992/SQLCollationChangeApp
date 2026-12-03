using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using MSBuildDiagnosticPatcher.Models;

namespace MSBuildDiagnosticPatcher.Patcher
{
    internal readonly struct ScannedSource
    {
        public string Original { get; }
        public string CommentStripped { get; }
        public string CommentsAndLiteralsMasked { get; }
        public bool[] LiteralMask { get; }

        public ScannedSource(
            string original,
            string commentStripped,
            string commentsAndLiteralsMasked,
            bool[] literalMask)
        {
            Original = original;
            CommentStripped = commentStripped;
            CommentsAndLiteralsMasked = commentsAndLiteralsMasked;
            LiteralMask = literalMask;
        }
    }

    internal readonly struct TypeScopeInfo
    {
        public string Name { get; }
        public string Kind { get; }
        public bool IsSealed { get; }
        public bool IsStruct { get; }
        public int OpenBraceIndex { get; }
        public int CloseBraceIndex { get; }

        public TypeScopeInfo(
            string name,
            string kind,
            bool isSealed,
            bool isStruct,
            int openBraceIndex,
            int closeBraceIndex)
        {
            Name = name;
            Kind = kind;
            IsSealed = isSealed;
            IsStruct = isStruct;
            OpenBraceIndex = openBraceIndex;
            CloseBraceIndex = closeBraceIndex;
        }
    }

    internal abstract class CSharpLexerScanBase
    {
        public static ScannedSource Scan(string source, bool preserveQuoteDelimiters)
        {
            return CSharpLexer.ScanCore(source, preserveQuoteDelimiters, recordScan: true);
        }
    }

    internal sealed class CSharpLexer : CSharpLexerScanBase
    {
        private CSharpLexer()
        {
        }

        private static readonly HashSet<string> TypeModifiers = new HashSet<string>(StringComparer.Ordinal)
        {
            "public", "private", "protected", "internal", "file",
            "new", "abstract", "sealed", "static", "readonly",
            "ref", "unsafe", "partial"
        };

        private static readonly HashSet<string> DisallowedTypeNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "where", "class", "struct", "record", "interface", "namespace", "default", "new",
            "public", "private", "protected", "internal", "sealed", "abstract", "static",
            "readonly", "ref", "unsafe", "partial", "void", "return", "in", "out"
        };

        [ThreadStatic]
        private static int _scanCount;

        internal static int ScanCount => _scanCount;

        internal static void ResetScanCount() => _scanCount = 0;

        public static ScannedSource Scan(string source)
        {
            return ScanCore(source, preserveQuoteDelimiters: true, recordScan: true);
        }

        internal static ScannedSource ScanCore(string source, bool preserveQuoteDelimiters, bool recordScan)
        {
            if (string.IsNullOrEmpty(source))
            {
                return new ScannedSource(string.Empty, string.Empty, string.Empty, Array.Empty<bool>());
            }

            if (recordScan)
            {
                _scanCount++;
            }

            char[] stripped = source.ToCharArray();
            char[] masked = source.ToCharArray();
            if (source[0] == '\uFEFF')
            {
                stripped[0] = ' ';
                masked[0] = ' ';
            }
            bool[] literalMask = new bool[source.Length];

            ScanRange(source, stripped, masked, literalMask, 0, source.Length, preserveQuoteDelimiters);

            return new ScannedSource(source, new string(stripped), new string(masked), literalMask);
        }

        internal const int MaxScopeNestingDepth = 64;

        private enum InterpolationKind : byte
        {
            Regular,
            Verbatim,
            Raw
        }

        private struct InterpolationFrame
        {
            public InterpolationKind Kind;
            public int LitStart;
            public int DollarCount;
            public int QuoteCount;
            public bool InHole;
            public int HoleBraceDepth;
        }

        public static string StripComments(string source)
        {
            return ScanCore(source, preserveQuoteDelimiters: true, recordScan: false).CommentStripped;
        }

        public static string MaskCommentsAndLiterals(string source, bool preserveQuoteDelimiters = true)
        {
            return ScanCore(source, preserveQuoteDelimiters, recordScan: false).CommentsAndLiteralsMasked;
        }

        private static void ScanRange(
            string src,
            char[] stripped,
            char[] masked,
            bool[] literalMask,
            int start,
            int end,
            bool preserveQuoteDelimiters = true)
        {
            int i = start;
            Stack<InterpolationFrame>? stack = null;

            while (i < end)
            {
                // When inside the literal body of an interpolated string (not inside an { expression } hole)
                if (stack != null && stack.Count > 0 && !stack.Peek().InHole)
                {
                    var top = stack.Peek();
                    switch (top.Kind)
                    {
                        case InterpolationKind.Verbatim:
                        {
                            if (src[i] == '"' && i + 1 < end && src[i + 1] == '"')
                            {
                                i += 2;
                                continue;
                            }
                            if ((src[i] == '{' && i + 1 < end && src[i + 1] == '{') ||
                                (src[i] == '}' && i + 1 < end && src[i + 1] == '}'))
                            {
                                i += 2;
                                continue;
                            }
                            if (src[i] == '{')
                            {
                                top = stack.Pop();
                                top.InHole = true;
                                top.HoleBraceDepth = 0;
                                stack.Push(top);
                                i++;
                                continue;
                            }
                            if (src[i] == '"')
                            {
                                i++;
                                stack.Pop();
                                if (stack.Count == 0)
                                {
                                    MaskLiteralSpan(src, masked, literalMask, top.LitStart, i, '"', preserveQuoteDelimiters);
                                }
                                continue;
                            }
                            i++;
                            continue;
                        }

                        case InterpolationKind.Raw:
                        {
                            if (src[i] == '"')
                            {
                                int closeQuotes = CountCharRun(src, i, end, '"');
                                i += closeQuotes;
                                if (closeQuotes >= top.QuoteCount)
                                {
                                    stack.Pop();
                                    if (stack.Count == 0)
                                    {
                                        MaskLiteralSpan(src, masked, literalMask, top.LitStart, i, '"', preserveQuoteDelimiters);
                                    }
                                }
                                continue;
                            }
                            if (src[i] == '{')
                            {
                                int openBraces = CountCharRun(src, i, end, '{');
                                i += openBraces;
                                if (openBraces >= top.DollarCount)
                                {
                                    top = stack.Pop();
                                    top.InHole = true;
                                    top.HoleBraceDepth = 0;
                                    stack.Push(top);
                                }
                                continue;
                            }
                            i++;
                            continue;
                        }

                        default: // InterpolationKind.Regular
                        {
                            if (src[i] == '\r' || src[i] == '\n')
                            {
                                stack.Pop();
                                if (stack.Count == 0)
                                {
                                    MaskLiteralSpan(src, masked, literalMask, top.LitStart, i, '"', preserveQuoteDelimiters);
                                }
                                continue;
                            }
                            if (src[i] == '\\' && i + 1 < end)
                            {
                                i += 2;
                                continue;
                            }
                            if ((src[i] == '{' && i + 1 < end && src[i + 1] == '{') ||
                                (src[i] == '}' && i + 1 < end && src[i + 1] == '}'))
                            {
                                i += 2;
                                continue;
                            }
                            if (src[i] == '{')
                            {
                                top = stack.Pop();
                                top.InHole = true;
                                top.HoleBraceDepth = 0;
                                stack.Push(top);
                                i++;
                                continue;
                            }
                            if (src[i] == '"')
                            {
                                i++;
                                stack.Pop();
                                if (stack.Count == 0)
                                {
                                    MaskLiteralSpan(src, masked, literalMask, top.LitStart, i, '"', preserveQuoteDelimiters);
                                }
                                continue;
                            }
                            i++;
                            continue;
                        }
                    }
                }

                char c = src[i];
                int currentDepth = stack?.Count ?? 0;

                // Handle interpolation hole brace tracking when inside an interpolated hole
                if (currentDepth > 0)
                {
                    var top = stack!.Peek();
                    if (c == '{')
                    {
                        top = stack.Pop();
                        top.HoleBraceDepth++;
                        stack.Push(top);
                        i++;
                        continue;
                    }

                    if (c == '}')
                    {
                        if (top.HoleBraceDepth == 0)
                        {
                            int closeRun = CountCharRun(src, i, end, '}');
                            if (closeRun >= top.DollarCount)
                            {
                                i += top.DollarCount;
                                top = stack.Pop();
                                top.InHole = false;
                                stack.Push(top);
                                continue;
                            }
                            i += closeRun;
                            continue;
                        }
                        else
                        {
                            top = stack.Pop();
                            top.HoleBraceDepth--;
                            stack.Push(top);
                        }
                        i++;
                        continue;
                    }
                }

                // 1. Single-line comment // or ///
                if (c == '/' && i + 1 < end && src[i + 1] == '/')
                {
                    while (i < end && src[i] != '\r' && src[i] != '\n')
                    {
                        stripped[i] = ' ';
                        masked[i] = ' ';
                        i++;
                    }
                    continue;
                }

                // 2. Multi-line block comment /* ... */
                if (c == '/' && i + 1 < end && src[i + 1] == '*')
                {
                    stripped[i] = ' ';
                    masked[i] = ' ';
                    stripped[i + 1] = ' ';
                    masked[i + 1] = ' ';
                    i += 2;

                    while (i < end)
                    {
                        if (src[i] == '*' && i + 1 < end && src[i + 1] == '/')
                        {
                            stripped[i] = ' ';
                            masked[i] = ' ';
                            stripped[i + 1] = ' ';
                            masked[i + 1] = ' ';
                            i += 2;
                            break;
                        }

                        if (src[i] != '\r' && src[i] != '\n')
                        {
                            stripped[i] = ' ';
                            masked[i] = ' ';
                        }
                        i++;
                    }
                    continue;
                }

                // 3. Character literal '...'
                if (c == '\'')
                {
                    int litStart = i;
                    i++;
                    while (i < end && src[i] != '\r' && src[i] != '\n')
                    {
                        if (src[i] == '\\' && i + 1 < end)
                        {
                            i += 2;
                            continue;
                        }
                        if (src[i] == '\'')
                        {
                            i++;
                            break;
                        }
                        i++;
                    }
                    if (currentDepth == 0)
                    {
                        MaskLiteralSpan(src, masked, literalMask, litStart, i, '\'', preserveQuoteDelimiters);
                    }
                    continue;
                }

                // 4. Interpolated verbatim strings $@"..." or @$"..."
                if ((c == '$' && i + 2 < end && src[i + 1] == '@' && src[i + 2] == '"') ||
                    (c == '@' && i + 2 < end && src[i + 1] == '$' && src[i + 2] == '"'))
                {
                    stack ??= new Stack<InterpolationFrame>();
                    stack.Push(new InterpolationFrame
                    {
                        Kind = InterpolationKind.Verbatim,
                        LitStart = i,
                        DollarCount = 1,
                        QuoteCount = 1,
                        InHole = false,
                        HoleBraceDepth = 0
                    });
                    i += 3;
                    continue;
                }

                // 5. Verbatim string @"..."
                if (c == '@' && i + 1 < end && src[i + 1] == '"')
                {
                    int litStart = i;
                    i += 2;
                    while (i < end)
                    {
                        if (src[i] == '"' && i + 1 < end && src[i + 1] == '"')
                        {
                            i += 2;
                            continue;
                        }
                        if (src[i] == '"')
                        {
                            i++;
                            break;
                        }
                        i++;
                    }
                    if (currentDepth == 0)
                    {
                        MaskLiteralSpan(src, masked, literalMask, litStart, i, '"', preserveQuoteDelimiters);
                    }
                    continue;
                }

                // 6. Raw / Interpolated Raw / Interpolated Regular / Regular strings starting with $* "+
                if (c == '$' || c == '"')
                {
                    int dollarCount = CountCharRun(src, i, end, '$');
                    int quoteStart = i + dollarCount;
                    int quoteCount = quoteStart < end ? CountCharRun(src, quoteStart, end, '"') : 0;

                    if (quoteCount >= 3)
                    {
                        if (dollarCount > 0)
                        {
                            stack ??= new Stack<InterpolationFrame>();
                            stack.Push(new InterpolationFrame
                            {
                                Kind = InterpolationKind.Raw,
                                LitStart = i,
                                DollarCount = dollarCount,
                                QuoteCount = quoteCount,
                                InHole = false,
                                HoleBraceDepth = 0
                            });
                            i = quoteStart + quoteCount;
                            continue;
                        }

                        // Non-interpolated raw string literal """..."""
                        int litStart = i;
                        i = quoteStart + quoteCount;
                        while (i < end)
                        {
                            if (src[i] == '"')
                            {
                                int closeQuotes = CountCharRun(src, i, end, '"');
                                i += closeQuotes;
                                if (closeQuotes >= quoteCount)
                                {
                                    break;
                                }
                                continue;
                            }
                            i++;
                        }
                        if (currentDepth == 0)
                        {
                            MaskLiteralSpan(src, masked, literalMask, litStart, i, '"', preserveQuoteDelimiters);
                        }
                        continue;
                    }

                    if (dollarCount == 1 && quoteCount > 0)
                    {
                        stack ??= new Stack<InterpolationFrame>();
                        stack.Push(new InterpolationFrame
                        {
                            Kind = InterpolationKind.Regular,
                            LitStart = i,
                            DollarCount = 1,
                            QuoteCount = 1,
                            InHole = false,
                            HoleBraceDepth = 0
                        });
                        i = quoteStart + 1;
                        continue;
                    }

                    if (dollarCount == 0 && quoteCount > 0)
                    {
                        // Regular string "..." (including "")
                        int litStart = i;
                        i++;
                        while (i < end && src[i] != '\r' && src[i] != '\n')
                        {
                            if (src[i] == '\\' && i + 1 < end)
                            {
                                i += 2;
                                continue;
                            }
                            if (src[i] == '"')
                            {
                                i++;
                                break;
                            }
                            i++;
                        }
                        if (currentDepth == 0)
                        {
                            MaskLiteralSpan(src, masked, literalMask, litStart, i, '"', preserveQuoteDelimiters);
                        }
                        continue;
                    }

                    if (dollarCount > 0)
                    {
                        i += dollarCount;
                        continue;
                    }
                }

                i++;
            }

            if (stack != null && stack.Count > 0)
            {
                while (stack.Count > 1)
                {
                    stack.Pop();
                }
                var outermost = stack.Pop();
                MaskLiteralSpan(src, masked, literalMask, outermost.LitStart, end, '"', preserveQuoteDelimiters);
            }
        }

        private static void MaskLiteralSpan(
            string src,
            char[] masked,
            bool[] literalMask,
            int start,
            int endExclusive,
            char delimiter,
            bool preserveQuoteDelimiters = true)
        {
            if (endExclusive <= start) return;

            for (int k = start; k < endExclusive; k++)
            {
                literalMask[k] = true;
                if (src[k] != '\r' && src[k] != '\n')
                {
                    masked[k] = ' ';
                }
            }

            if (preserveQuoteDelimiters)
            {
                masked[start] = delimiter;
                if (endExclusive - 1 > start && src[endExclusive - 1] != '\r' && src[endExclusive - 1] != '\n')
                {
                    masked[endExclusive - 1] = delimiter;
                }
            }
        }

        private static int CountCharRun(string src, int index, int end, char target)
        {
            int count = 0;
            while (index + count < end && src[index + count] == target)
            {
                count++;
            }
            return count;
        }

        public static int FindMatchingBrace(string masked, int openBraceIndex, int limitExclusive = -1)
        {
            int end = limitExclusive < 0 || limitExclusive > masked.Length ? masked.Length : limitExclusive;
            if (openBraceIndex < 0 || openBraceIndex >= end || masked[openBraceIndex] != '{')
            {
                return -1;
            }

            int depth = 1;
            for (int i = openBraceIndex + 1; i < end; i++)
            {
                if (masked[i] == '{')
                {
                    depth++;
                }
                else if (masked[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        public static List<string> SplitTopLevelCommas(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return result;
            }

            string masked = MaskCommentsAndLiterals(text);
            int angleDepth = 0;
            int bracketDepth = 0;
            int parenDepth = 0;
            int braceDepth = 0;
            bool inDefaultValue = false;
            int start = 0;

            for (int i = 0; i < masked.Length; i++)
            {
                char c = masked[i];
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
                        if (braceDepth > 0) braceDepth--;
                        break;
                    case '=':
                        if (parenDepth == 0 && bracketDepth == 0 && braceDepth == 0 && angleDepth == 0)
                        {
                            inDefaultValue = true;
                        }
                        break;
                    case '<':
                        if (!inDefaultValue)
                        {
                            angleDepth++;
                        }
                        break;
                    case '>':
                        if (!inDefaultValue && angleDepth > 0)
                        {
                            angleDepth--;
                        }
                        break;
                    case ',':
                        if (angleDepth == 0 && bracketDepth == 0 && parenDepth == 0 && braceDepth == 0)
                        {
                            string item = text.Substring(start, i - start).Trim();
                            if (item.Length > 0)
                            {
                                result.Add(item);
                            }
                            start = i + 1;
                            inDefaultValue = false;
                        }
                        break;
                }
            }

            string tail = text.Substring(start).Trim();
            if (tail.Length > 0)
            {
                result.Add(tail);
            }

            return result;
        }

        public static string CollapseWhitespacePreservingLiterals(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            var scanned = ScanCore(text, preserveQuoteDelimiters: true, recordScan: false);
            bool[] literalMask = scanned.LiteralMask;
            var sb = new StringBuilder(text.Length);
            bool prevSpace = false;

            for (int i = 0; i < text.Length; i++)
            {
                if (literalMask[i])
                {
                    prevSpace = false;
                    sb.Append(text[i]);
                    continue;
                }

                if (char.IsWhiteSpace(text[i]))
                {
                    if (!prevSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
                else
                {
                    prevSpace = false;
                    sb.Append(text[i]);
                }
            }

            return sb.ToString().Trim();
        }

        public static List<string> SplitQualifiedTypeSegments(string typeName)
        {
            var segments = new List<string>();
            if (string.IsNullOrWhiteSpace(typeName))
            {
                return segments;
            }

            int angleDepth = 0;
            int start = 0;
            for (int i = 0; i < typeName.Length; i++)
            {
                char c = typeName[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '.' && angleDepth == 0)
                {
                    string seg = StripGenericArity(typeName.Substring(start, i - start).Trim());
                    if (seg.Length > 0) segments.Add(seg);
                    start = i + 1;
                }
            }

            string last = StripGenericArity(typeName.Substring(start).Trim());
            if (last.Length > 0)
            {
                segments.Add(last);
            }

            return segments;
        }

        public static string StripGenericArity(string identifier)
        {
            if (string.IsNullOrWhiteSpace(identifier))
            {
                return string.Empty;
            }

            int lt = identifier.IndexOf('<');
            if (lt >= 0)
            {
                identifier = identifier.Substring(0, lt);
            }
            int tick = identifier.IndexOf('`');
            if (tick >= 0)
            {
                identifier = identifier.Substring(0, tick);
            }
            return identifier.Trim();
        }

        public static bool TryFindTypeScope(string source, string? targetTypeName, out TypeScopeInfo scopeInfo)
        {
            var scanned = Scan(source);
            return TryFindTypeScopeFromMasked(scanned.CommentsAndLiteralsMasked, targetTypeName, out scopeInfo);
        }

        public static bool TryFindTypeScopeFromMasked(string masked, string? targetTypeName, out TypeScopeInfo scopeInfo)
        {
            scopeInfo = default;

            if (string.IsNullOrWhiteSpace(masked))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(targetTypeName))
            {
                var topTypes = EnumerateChildTypeScopes(masked, 0, masked.Length, allowNamespaceBlocks: true);
                if (topTypes.Count > 0)
                {
                    scopeInfo = topTypes[0];
                    return true;
                }
                return false;
            }

            var segments = SplitQualifiedTypeSegments(targetTypeName!);
            if (segments.Count == 0)
            {
                return false;
            }

            int searchStart = 0;
            int searchEnd = masked.Length;
            int segOffset = ConsumeMatchingNamespacePrefix(masked, segments, ref searchStart, ref searchEnd);

            for (int startIdx = segOffset; startIdx < segments.Count; startIdx++)
            {
                if (TryWalkTypeSegments(
                    masked,
                    segments,
                    startIdx,
                    searchStart,
                    searchEnd,
                    allowNamespaceAtRoot: startIdx == segOffset || segOffset == 0,
                    out scopeInfo))
                {
                    return true;
                }

                // If segments[startIdx] exists as an outer type in current scope, do not skip past it
                var candidateOuter = EnumerateChildTypeScopes(masked, searchStart, searchEnd, allowNamespaceBlocks: true);
                bool outerExists = false;
                foreach (var t in candidateOuter)
                {
                    if (t.Name.Equals(segments[startIdx], StringComparison.Ordinal))
                    {
                        outerExists = true;
                        break;
                    }
                }
                if (outerExists)
                {
                    break;
                }
            }

            // Fallback when caller passed a single unqualified leaf name (e.g. "Inner") for a nested type
            if (segments.Count == 1)
            {
                if (TryFindAnyDepthTypeScope(masked, segments[0], searchStart, searchEnd, out scopeInfo))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryWalkTypeSegments(
            string masked,
            List<string> segments,
            int startSegmentIndex,
            int rangeStart,
            int rangeEnd,
            bool allowNamespaceAtRoot,
            out TypeScopeInfo result)
        {
            result = default;
            int curStart = rangeStart;
            int curEnd = rangeEnd;
            TypeScopeInfo current = default;
            bool foundAny = false;

            for (int s = startSegmentIndex; s < segments.Count; s++)
            {
                string targetSeg = segments[s];
                bool allowNs = (s == startSegmentIndex) && allowNamespaceAtRoot;
                var children = EnumerateChildTypeScopes(masked, curStart, curEnd, allowNamespaceBlocks: allowNs);

                bool matched = false;
                foreach (var child in children)
                {
                    if (child.Name.Equals(targetSeg, StringComparison.Ordinal))
                    {
                        current = child;
                        curStart = child.OpenBraceIndex + 1;
                        curEnd = child.CloseBraceIndex;
                        matched = true;
                        foundAny = true;
                        break;
                    }
                }

                if (!matched)
                {
                    return false;
                }
            }

            if (foundAny)
            {
                result = current;
                return true;
            }

            return false;
        }

        private static bool TryFindAnyDepthTypeScope(
            string masked,
            string targetName,
            int start,
            int end,
            out TypeScopeInfo result)
        {
            var top = EnumerateChildTypeScopes(masked, start, end, allowNamespaceBlocks: true);
            if (top.Count == 0)
            {
                result = default;
                return false;
            }

            var worklist = new Stack<(TypeScopeInfo Scope, int Depth)>();
            for (int idx = top.Count - 1; idx >= 0; idx--)
            {
                worklist.Push((top[idx], 1));
            }

            while (worklist.Count > 0)
            {
                var (current, depth) = worklist.Pop();
                if (current.Name.Equals(targetName, StringComparison.Ordinal))
                {
                    result = current;
                    return true;
                }

                if (depth < MaxScopeNestingDepth && current.CloseBraceIndex > current.OpenBraceIndex + 1)
                {
                    var children = EnumerateChildTypeScopes(
                        masked,
                        current.OpenBraceIndex + 1,
                        current.CloseBraceIndex,
                        allowNamespaceBlocks: false);
                    for (int idx = children.Count - 1; idx >= 0; idx--)
                    {
                        worklist.Push((children[idx], depth + 1));
                    }
                }
            }

            result = default;
            return false;
        }

        private static int ConsumeMatchingNamespacePrefix(
            string masked,
            List<string> segments,
            ref int searchStart,
            ref int searchEnd)
        {
            var nsRegex = new Regex(@"\bnamespace\s+(?<ns>[A-Za-z_@\w\.]*)\s*(?<term>[{;])");
            var matches = nsRegex.Matches(masked, searchStart);

            foreach (Match m in matches)
            {
                if (m.Index >= searchEnd) break;
                string nsName = m.Groups["ns"].Value.Trim();
                var nsParts = nsName.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
                if (nsParts.Length == 0 || nsParts.Length >= segments.Count)
                {
                    continue;
                }

                bool prefixMatch = true;
                for (int k = 0; k < nsParts.Length; k++)
                {
                    if (!nsParts[k].Equals(segments[k], StringComparison.Ordinal))
                    {
                        prefixMatch = false;
                        break;
                    }
                }

                if (prefixMatch)
                {
                    string term = m.Groups["term"].Value;
                    int termIdx = m.Groups["term"].Index;
                    if (term == "{")
                    {
                        int closeBrace = FindMatchingBrace(masked, termIdx, searchEnd);
                        if (closeBrace > termIdx)
                        {
                            searchStart = termIdx + 1;
                            searchEnd = closeBrace;
                            return nsParts.Length;
                        }
                    }
                    else
                    {
                        searchStart = termIdx + 1;
                        return nsParts.Length;
                    }
                }
            }

            return 0;
        }

        public static List<TypeScopeInfo> EnumerateChildTypeScopes(
            string masked,
            int rangeStart,
            int rangeEnd,
            bool allowNamespaceBlocks)
        {
            var results = new List<TypeScopeInfo>();
            if (rangeStart >= rangeEnd)
            {
                return results;
            }

            var worklist = new Stack<(int BoundStart, int Pos, int End, int Depth)>();
            worklist.Push((rangeStart, rangeStart, rangeEnd, 0));

            while (worklist.Count > 0)
            {
                var (boundStart, i, curEnd, depth) = worklist.Pop();

                while (i < curEnd)
                {
                    char c = masked[i];

                    // Skip attributes [...] at current level
                    if (c == '[')
                    {
                        i = SkipBalanced(masked, i, curEnd, '[', ']');
                        continue;
                    }

                    // Skip unrelated blocks (e.g. method or property bodies)
                    if (c == '{')
                    {
                        int close = FindMatchingBrace(masked, i, curEnd);
                        i = close > i ? close + 1 : curEnd;
                        continue;
                    }

                    if (IsIdentifierStart(c))
                    {
                        int wordStart = i;
                        int wordEnd = ReadWord(masked, i, curEnd);
                        string word = masked.Substring(wordStart, wordEnd - wordStart);

                        if (allowNamespaceBlocks && word == "namespace")
                        {
                            int braceOrSemi = FindNextTopLevelChar(masked, wordEnd, curEnd, '{', ';');
                            if (braceOrSemi >= 0 && masked[braceOrSemi] == '{')
                            {
                                int nsClose = FindMatchingBrace(masked, braceOrSemi, curEnd);
                                if (nsClose > braceOrSemi)
                                {
                                    if (depth < MaxScopeNestingDepth)
                                    {
                                        if (nsClose + 1 < curEnd)
                                        {
                                            worklist.Push((boundStart, nsClose + 1, curEnd, depth));
                                        }
                                        worklist.Push((braceOrSemi + 1, braceOrSemi + 1, nsClose, depth + 1));
                                        break;
                                    }

                                    i = nsClose + 1;
                                    continue;
                                }
                            }
                            i = braceOrSemi >= 0 ? braceOrSemi + 1 : wordEnd;
                            continue;
                        }

                        if (word == "class" || word == "struct" || word == "record")
                        {
                            if (IsValidTypeDeclarationHeader(masked, boundStart, wordStart, out bool isSealed))
                            {
                                int afterKind = wordEnd;
                                string kind = word;

                                if (word == "record")
                                {
                                    int nextTokStart = SkipWhitespace(masked, afterKind, curEnd);
                                    if (nextTokStart < curEnd && IsIdentifierStart(masked[nextTokStart]))
                                    {
                                        int nextTokEnd = ReadWord(masked, nextTokStart, curEnd);
                                        string nextWord = masked.Substring(nextTokStart, nextTokEnd - nextTokStart);
                                        if (nextWord == "class" || nextWord == "struct")
                                        {
                                            kind = $"record {nextWord}";
                                            afterKind = nextTokEnd;
                                        }
                                    }
                                }

                                int nameStart = SkipWhitespace(masked, afterKind, curEnd);
                                if (nameStart < curEnd && IsIdentifierStart(masked[nameStart]))
                                {
                                    int nameEnd = ReadWord(masked, nameStart, curEnd);
                                    string rawName = masked.Substring(nameStart, nameEnd - nameStart);
                                    string cleanName = rawName.TrimStart('@');

                                    if (rawName.StartsWith("@", StringComparison.Ordinal) || !DisallowedTypeNames.Contains(cleanName))
                                    {
                                        int bodyDelim = FindTypeBodyDelimiter(masked, nameEnd, curEnd);
                                        if (bodyDelim >= 0 && masked[bodyDelim] == '{')
                                        {
                                            int closeBrace = FindMatchingBrace(masked, bodyDelim, curEnd);
                                            if (closeBrace > bodyDelim)
                                            {
                                                bool isStruct = kind == "struct" || kind == "record struct";

                                                results.Add(new TypeScopeInfo(
                                                    cleanName,
                                                    kind,
                                                    isSealed,
                                                    isStruct,
                                                    bodyDelim,
                                                    closeBrace));

                                                i = closeBrace + 1;
                                                continue;
                                            }
                                        }
                                        else if (bodyDelim >= 0 && masked[bodyDelim] == ';')
                                        {
                                            i = bodyDelim + 1;
                                            continue;
                                        }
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

            return results;
        }

        private static bool IsValidTypeDeclarationHeader(
            string masked,
            int boundStart,
            int keywordIndex,
            out bool isSealed)
        {
            isSealed = false;
            int headerStart = boundStart;

            for (int k = keywordIndex - 1; k >= boundStart; k--)
            {
                char ch = masked[k];
                if (ch == '{' || ch == '}' || ch == ';' || ch == ']')
                {
                    headerStart = k + 1;
                    break;
                }
            }

            int pos = headerStart;
            while (pos < keywordIndex)
            {
                pos = SkipWhitespace(masked, pos, keywordIndex);
                if (pos >= keywordIndex) break;

                if (!IsIdentifierStart(masked[pos]))
                {
                    return false;
                }

                int end = ReadWord(masked, pos, keywordIndex);
                string word = masked.Substring(pos, end - pos);
                if (!TypeModifiers.Contains(word))
                {
                    return false;
                }

                if (word.Equals("sealed", StringComparison.Ordinal))
                {
                    isSealed = true;
                }

                pos = end;
            }

            return true;
        }

        private static int FindTypeBodyDelimiter(string masked, int start, int end)
        {
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;

            for (int i = start; i < end; i++)
            {
                char c = masked[i];
                switch (c)
                {
                    case '<':
                        angleDepth++;
                        break;
                    case '>':
                        if (angleDepth > 0) angleDepth--;
                        break;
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
                    case ';':
                        if (angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                        {
                            return i;
                        }
                        break;
                }
            }

            return -1;
        }

        private static int FindNextTopLevelChar(string masked, int start, int end, char target1, char target2)
        {
            for (int i = start; i < end; i++)
            {
                if (masked[i] == target1 || masked[i] == target2)
                {
                    return i;
                }
            }
            return -1;
        }

        public static int SkipBalanced(string masked, int start, int end, char open, char close)
        {
            int depth = 0;
            for (int i = start; i < end; i++)
            {
                if (masked[i] == open) depth++;
                else if (masked[i] == close)
                {
                    depth--;
                    if (depth == 0) return i + 1;
                }
            }
            return end;
        }

        public static int SkipWhitespace(string text, int pos, int end)
        {
            while (pos < end && (char.IsWhiteSpace(text[pos]) || text[pos] == '\uFEFF'))
            {
                pos++;
            }
            return pos;
        }

        public static bool IsIdentifierStart(char c)
        {
            return char.IsLetter(c) || c == '_' || c == '@';
        }

        public static int ReadWord(string text, int start, int end)
        {
            int i = start;
            if (i < end && text[i] == '@') i++;
            while (i < end && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }
            return i;
        }

        private static readonly HashSet<string> CSharpReservedKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
            "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
            "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
            "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
            "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
            "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
            "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
            "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
            "void", "volatile", "while"
        };

        private static readonly HashSet<string> BuiltInTypeKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint",
            "nint", "nuint", "long", "ulong", "short", "ushort", "object", "string", "dynamic"
        };

        public static bool ContainsCommentsOutsideLiterals(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            var scanned = ScanCore(text, preserveQuoteDelimiters: true, recordScan: false);
            int start = text[0] == '\uFEFF' ? 1 : 0;
            for (int i = start; i < text.Length; i++)
            {
                if (scanned.CommentStripped[i] != text[i])
                {
                    return true;
                }

                if (!scanned.LiteralMask[i] &&
                    text[i] == '*' &&
                    i + 1 < text.Length &&
                    !scanned.LiteralMask[i + 1] &&
                    text[i + 1] == '/')
                {
                    return true;
                }
            }

            return false;
        }

        public static bool ContainsForbiddenSignatureSyntax(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((char.IsControl(c) && c != '\t' && c != '\r' && c != '\n') ||
                    c == '/' ||
                    c == '\\' ||
                    c == '*' ||
                    c == '"' ||
                    c == '\'' ||
                    c == ';' ||
                    c == '{' ||
                    c == '}' ||
                    c == '$' ||
                    c == '=' ||
                    c == '|')
                {
                    return true;
                }
            }

            return false;
        }

        public static bool HasBalancedSignatureDelimiters(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return true;
            }

            int angle = 0;
            int paren = 0;
            int bracket = 0;

            for (int i = 0; i < text.Length; i++)
            {
                switch (text[i])
                {
                    case '<':
                        angle++;
                        break;
                    case '>':
                        angle--;
                        if (angle < 0) return false;
                        break;
                    case '(':
                        paren++;
                        break;
                    case ')':
                        paren--;
                        if (paren < 0) return false;
                        break;
                    case '[':
                        bracket++;
                        break;
                    case ']':
                        bracket--;
                        if (bracket < 0) return false;
                        break;
                }
            }

            return angle == 0 && paren == 0 && bracket == 0;
        }

        public static bool IsValidIdentifier(string? identifier, bool allowBuiltInTypeKeyword = false)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return false;
            }

            string s = identifier!;
            bool isVerbatim = false;
            int start = 0;

            if (s[0] == '@')
            {
                if (s.Length < 2)
                {
                    return false;
                }
                isVerbatim = true;
                start = 1;
            }

            char first = s[start];
            if (!(char.IsLetter(first) || first == '_'))
            {
                return false;
            }

            for (int i = start + 1; i < s.Length; i++)
            {
                char c = s[i];
                if (!(char.IsLetterOrDigit(c) || c == '_'))
                {
                    return false;
                }
            }

            if (!isVerbatim && CSharpReservedKeywords.Contains(s))
            {
                return allowBuiltInTypeKeyword && BuiltInTypeKeywords.Contains(s);
            }

            return true;
        }

        private const int MaxTypeValidationWorkItems = 100_000;

        public static bool IsValidTypeName(
            string? typeText,
            bool allowVoid = false,
            bool allowRefReturn = false)
        {
            if (string.IsNullOrWhiteSpace(typeText))
            {
                return false;
            }

            string rootText = typeText!.Trim();
            if (ContainsForbiddenSignatureSyntax(rootText) || !HasBalancedSignatureDelimiters(rootText))
            {
                return false;
            }

            var worklist = new Stack<(string Text, bool AllowVoid, bool AllowRefReturn, bool IsTupleElement)>();
            worklist.Push((rootText, allowVoid, allowRefReturn, false));
            int processed = 0;

            while (worklist.Count > 0)
            {
                if (++processed > MaxTypeValidationWorkItems)
                {
                    return false;
                }

                var (rawItem, itemAllowVoid, itemAllowRefReturn, isTupleElement) = worklist.Pop();
                string s = rawItem.Trim();
                if (s.Length == 0)
                {
                    return false;
                }

                if (isTupleElement)
                {
                    int nameStart = ReadIdentifierBackwardSimple(s, 0, s.Length);
                    if (nameStart > 0 && nameStart < s.Length)
                    {
                        char preceding = s[nameStart - 1];
                        if (char.IsWhiteSpace(preceding) ||
                            preceding == '>' ||
                            preceding == ')' ||
                            preceding == ']' ||
                            preceding == '?')
                        {
                            string elemName = s.Substring(nameStart).Trim();
                            string elemType = s.Substring(0, nameStart).Trim();
                            if (!IsValidIdentifier(elemName, allowBuiltInTypeKeyword: false) || elemType.Length == 0)
                            {
                                return false;
                            }

                            worklist.Push((elemType, false, false, false));
                            continue;
                        }
                    }

                    worklist.Push((s, false, false, false));
                    continue;
                }

                if (!HasBalancedSignatureDelimiters(s))
                {
                    return false;
                }

                if (itemAllowRefReturn && s.StartsWith("ref", StringComparison.Ordinal) && s.Length > 3 && char.IsWhiteSpace(s[3]))
                {
                    string afterRef = s.Substring(3).TrimStart();
                    if (afterRef.StartsWith("readonly", StringComparison.Ordinal) &&
                        afterRef.Length > 8 &&
                        char.IsWhiteSpace(afterRef[8]))
                    {
                        afterRef = afterRef.Substring(8).TrimStart();
                    }

                    if (afterRef.Length == 0)
                    {
                        return false;
                    }

                    worklist.Push((afterRef, false, false, false));
                    continue;
                }

                if (s.Equals("void", StringComparison.Ordinal))
                {
                    if (!itemAllowVoid)
                    {
                        return false;
                    }
                    continue;
                }

                // Peel trailing '?' nullability markers and '[,]' array rank specifiers iteratively
                bool peeledAnySuffix = false;
                while (s.Length > 0)
                {
                    if (s[s.Length - 1] == '?')
                    {
                        peeledAnySuffix = true;
                        s = s.Substring(0, s.Length - 1).TrimEnd();
                        if (s.Length == 0 || s[s.Length - 1] == '?')
                        {
                            return false;
                        }
                        continue;
                    }

                    if (s[s.Length - 1] == ']')
                    {
                        int openBracket = FindMatchingOpenBracket(s, s.Length - 1);
                        if (openBracket <= 0)
                        {
                            return false;
                        }

                        // Array rank specifier may contain only commas and whitespace (never attributes or expressions)
                        for (int k = openBracket + 1; k < s.Length - 1; k++)
                        {
                            char rc = s[k];
                            if (rc != ',' && !char.IsWhiteSpace(rc))
                            {
                                return false;
                            }
                        }

                        peeledAnySuffix = true;
                        s = s.Substring(0, openBracket).TrimEnd();
                        if (s.Length == 0)
                        {
                            return false;
                        }
                        continue;
                    }

                    break;
                }

                if (s.Equals("void", StringComparison.Ordinal))
                {
                    if (!itemAllowVoid || peeledAnySuffix)
                    {
                        return false;
                    }
                    continue;
                }

                // Tuple type: (T1, T2) or (T1 Name1, T2 Name2)
                if (s[0] == '(')
                {
                    int closeParen = SkipBalanced(s, 0, s.Length, '(', ')') - 1;
                    if (closeParen != s.Length - 1)
                    {
                        return false;
                    }

                    string innerTuple = s.Substring(1, s.Length - 2);
                    if (!SplitTopLevelCommasStrict(innerTuple, out var elements) || elements.Count < 2)
                    {
                        return false;
                    }

                    for (int idx = elements.Count - 1; idx >= 0; idx--)
                    {
                        worklist.Push((elements[idx], false, false, true));
                    }
                    continue;
                }

                // Reject any stray '[' at root of non-tuple base type (blocks attributes)
                if (s[0] == '[')
                {
                    return false;
                }

                // Optional global:: alias qualifier
                if (s.StartsWith("global::", StringComparison.Ordinal))
                {
                    s = s.Substring("global::".Length).TrimStart();
                    if (s.Length == 0)
                    {
                        return false;
                    }
                }

                // Built-in C# type keyword (int, string, object, bool, decimal, nint, etc.)
                if (BuiltInTypeKeywords.Contains(s))
                {
                    continue;
                }

                // Split top-level '.' and '+' qualified/nested type segments
                if (!TrySplitTopLevelQualifiedSegments(s, out var segments) || segments.Count == 0)
                {
                    return false;
                }

                for (int segIdx = 0; segIdx < segments.Count; segIdx++)
                {
                    string seg = segments[segIdx];
                    int openAngle = seg.IndexOf('<');
                    if (openAngle < 0)
                    {
                        if (seg.IndexOf(':') >= 0 || seg.IndexOf('>') >= 0 || seg.IndexOf('(') >= 0 || seg.IndexOf(')') >= 0 || seg.IndexOf('[') >= 0 || seg.IndexOf(']') >= 0)
                        {
                            return false;
                        }

                        if (!IsValidIdentifier(seg, allowBuiltInTypeKeyword: false))
                        {
                            return false;
                        }
                    }
                    else
                    {
                        if (!seg.EndsWith(">", StringComparison.Ordinal))
                        {
                            return false;
                        }

                        string baseId = seg.Substring(0, openAngle).TrimEnd();
                        if (baseId.IndexOf(':') >= 0 || !IsValidIdentifier(baseId, allowBuiltInTypeKeyword: false))
                        {
                            return false;
                        }

                        string innerArgs = seg.Substring(openAngle + 1, seg.Length - openAngle - 2);
                        if (!SplitTopLevelCommasStrict(innerArgs, out var typeArgs) || typeArgs.Count == 0)
                        {
                            return false;
                        }

                        for (int argIdx = typeArgs.Count - 1; argIdx >= 0; argIdx--)
                        {
                            worklist.Push((typeArgs[argIdx], false, false, false));
                        }
                    }
                }
            }

            return true;
        }

        public static bool TrySplitTopLevelQualifiedSegments(string text, out List<string> segments)
        {
            segments = new List<string>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            int angle = 0;
            int paren = 0;
            int bracket = 0;
            int start = 0;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '<') angle++;
                else if (c == '>')
                {
                    angle--;
                    if (angle < 0) return false;
                }
                else if (c == '(') paren++;
                else if (c == ')')
                {
                    paren--;
                    if (paren < 0) return false;
                }
                else if (c == '[') bracket++;
                else if (c == ']')
                {
                    bracket--;
                    if (bracket < 0) return false;
                }
                else if ((c == '.' || c == '+') && angle == 0 && paren == 0 && bracket == 0)
                {
                    string seg = text.Substring(start, i - start).Trim();
                    if (string.IsNullOrEmpty(seg))
                    {
                        return false;
                    }
                    segments.Add(seg);
                    start = i + 1;
                }
            }

            if (angle != 0 || paren != 0 || bracket != 0 || start >= text.Length)
            {
                return false;
            }

            string tail = text.Substring(start).Trim();
            if (string.IsNullOrEmpty(tail))
            {
                return false;
            }

            segments.Add(tail);
            return true;
        }

        public static bool IsValidMemberName(string? memberName, bool allowMetadataArity = false)
        {
            if (string.IsNullOrWhiteSpace(memberName))
            {
                return false;
            }

            string s = memberName!.Trim();
            if (ContainsForbiddenSignatureSyntax(s) ||
                !HasBalancedSignatureDelimiters(s) ||
                s.IndexOf('.') >= 0 ||
                s.IndexOf(':') >= 0 ||
                s.IndexOf('+') >= 0 ||
                s.IndexOf('(') >= 0 ||
                s.IndexOf(')') >= 0 ||
                s.IndexOf('[') >= 0 ||
                s.IndexOf(']') >= 0 ||
                s.IndexOf('?') >= 0)
            {
                return false;
            }

            int openAngle = s.IndexOf('<');
            if (openAngle < 0)
            {
                if (s.IndexOf('>') >= 0)
                {
                    return false;
                }

                if (allowMetadataArity)
                {
                    int tick = s.IndexOf('`');
                    if (tick > 0 && tick < s.Length - 1)
                    {
                        for (int k = tick + 1; k < s.Length; k++)
                        {
                            if (!char.IsAsciiDigit(s[k]))
                            {
                                return false;
                            }
                        }
                        return IsValidIdentifier(s.Substring(0, tick), allowBuiltInTypeKeyword: false);
                    }
                }

                return IsValidIdentifier(s, allowBuiltInTypeKeyword: false);
            }

            if (!s.EndsWith(">", StringComparison.Ordinal))
            {
                return false;
            }

            string baseId = s.Substring(0, openAngle).TrimEnd();
            if (!IsValidIdentifier(baseId, allowBuiltInTypeKeyword: false))
            {
                return false;
            }

            string innerArgs = s.Substring(openAngle + 1, s.Length - openAngle - 2);
            if (!SplitTopLevelCommasStrict(innerArgs, out var typeArgs) || typeArgs.Count == 0)
            {
                return false;
            }

            foreach (string arg in typeArgs)
            {
                if (!IsValidTypeName(arg, allowVoid: false))
                {
                    return false;
                }
            }

            return true;
        }

        public static bool TryStripParameterModifiers(
            string text,
            out string normalizedModifiers,
            out string remainder)
        {
            normalizedModifiers = string.Empty;
            remainder = string.Empty;

            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var mods = new List<string>();
            int pos = 0;
            int len = text.Length;
            bool sawRefKind = false;

            while (pos < len)
            {
                pos = SkipWhitespace(text, pos, len);
                if (pos >= len || !char.IsLetter(text[pos]))
                {
                    break;
                }

                int wordEnd = ReadWord(text, pos, len);
                if (wordEnd >= len || !char.IsWhiteSpace(text[wordEnd]))
                {
                    break;
                }

                string word = text.Substring(pos, wordEnd - pos);
                if (word == "this" || word == "scoped" || word == "params")
                {
                    if (mods.Contains(word))
                    {
                        return false;
                    }
                    mods.Add(word);
                    pos = wordEnd;
                    continue;
                }

                if (word == "ref")
                {
                    if (sawRefKind)
                    {
                        return false;
                    }
                    sawRefKind = true;

                    int nextPos = SkipWhitespace(text, wordEnd, len);
                    if (nextPos < len && char.IsLetter(text[nextPos]))
                    {
                        int nextEnd = ReadWord(text, nextPos, len);
                        if (nextEnd < len &&
                            char.IsWhiteSpace(text[nextEnd]) &&
                            text.AsSpan(nextPos, nextEnd - nextPos).Equals("readonly", StringComparison.Ordinal))
                        {
                            mods.Add("ref readonly");
                            pos = nextEnd;
                            continue;
                        }
                    }

                    mods.Add("ref");
                    pos = wordEnd;
                    continue;
                }

                if (word == "out" || word == "in")
                {
                    if (sawRefKind)
                    {
                        return false;
                    }
                    sawRefKind = true;
                    mods.Add(word);
                    pos = wordEnd;
                    continue;
                }

                break;
            }

            remainder = text.Substring(pos).Trim();
            if (string.IsNullOrEmpty(remainder))
            {
                return false;
            }

            normalizedModifiers = mods.Count > 0 ? string.Join(" ", mods) : string.Empty;
            return true;
        }

        public static bool SplitTopLevelCommasStrict(string text, out List<string> items)
        {
            items = new List<string>();
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var scanned = ScanCore(text, preserveQuoteDelimiters: true, recordScan: false);
            string masked = scanned.CommentsAndLiteralsMasked;

            int angle = 0;
            int paren = 0;
            int bracket = 0;
            int brace = 0;
            bool inDefault = false;
            int start = 0;

            for (int i = 0; i < masked.Length; i++)
            {
                char c = masked[i];
                switch (c)
                {
                    case '(':
                        paren++;
                        break;
                    case ')':
                        paren--;
                        if (paren < 0) return false;
                        break;
                    case '[':
                        bracket++;
                        break;
                    case ']':
                        bracket--;
                        if (bracket < 0) return false;
                        break;
                    case '{':
                        brace++;
                        break;
                    case '}':
                        brace--;
                        if (brace < 0) return false;
                        break;
                    case '=':
                        if (paren == 0 && bracket == 0 && brace == 0 && angle == 0)
                        {
                            inDefault = true;
                        }
                        break;
                    case '<':
                        if (!inDefault) angle++;
                        break;
                    case '>':
                        if (!inDefault)
                        {
                            angle--;
                            if (angle < 0) return false;
                        }
                        break;
                    case ',':
                        if (angle == 0 && paren == 0 && bracket == 0 && brace == 0)
                        {
                            string part = text.Substring(start, i - start).Trim();
                            if (string.IsNullOrEmpty(part))
                            {
                                return false;
                            }
                            items.Add(part);
                            start = i + 1;
                            inDefault = false;
                        }
                        break;
                }
            }

            if (angle != 0 || paren != 0 || bracket != 0 || brace != 0 || start >= text.Length)
            {
                return false;
            }

            string tail = text.Substring(start).Trim();
            if (string.IsNullOrEmpty(tail))
            {
                return false;
            }

            items.Add(tail);
            return true;
        }

        public static bool IsValidExpectedParameterTypeList(string? expectedParams)
        {
            if (string.IsNullOrEmpty(expectedParams))
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(expectedParams))
            {
                return true;
            }

            if (ContainsForbiddenSignatureSyntax(expectedParams) || !HasBalancedSignatureDelimiters(expectedParams))
            {
                return false;
            }

            if (!SplitTopLevelCommasStrict(expectedParams!, out var items) || items.Count == 0)
            {
                return false;
            }

            foreach (string rawItem in items)
            {
                if (!TryStripParameterModifiers(rawItem, out _, out string typePart))
                {
                    return false;
                }

                if (!IsValidTypeName(typePart, allowVoid: false))
                {
                    return false;
                }
            }

            return true;
        }

        public static bool IsSafeDefaultLiteral(string? expression)
        {
            if (string.IsNullOrWhiteSpace(expression))
            {
                return false;
            }

            string s = expression!.Trim();
            if (ContainsCommentsOutsideLiterals(s))
            {
                return false;
            }

            if (s.Equals("null", StringComparison.Ordinal) ||
                s.Equals("default", StringComparison.Ordinal) ||
                s.Equals("true", StringComparison.Ordinal) ||
                s.Equals("false", StringComparison.Ordinal) ||
                s.Equals("CancellationToken.None", StringComparison.Ordinal) ||
                s.Equals("System.Threading.CancellationToken.None", StringComparison.Ordinal) ||
                s.Equals("global::System.Threading.CancellationToken.None", StringComparison.Ordinal) ||
                s.Equals("string.Empty", StringComparison.Ordinal) ||
                s.Equals("String.Empty", StringComparison.Ordinal) ||
                s.Equals("System.String.Empty", StringComparison.Ordinal) ||
                s.Equals("global::System.String.Empty", StringComparison.Ordinal))
            {
                return true;
            }

            // default(ValidType)
            if (s.StartsWith("default", StringComparison.Ordinal) && s.EndsWith(")", StringComparison.Ordinal))
            {
                string afterDefault = s.Substring("default".Length).TrimStart();
                if (afterDefault.Length >= 2 && afterDefault[0] == '(')
                {
                    int closeParen = SkipBalanced(afterDefault, 0, afterDefault.Length, '(', ')') - 1;
                    if (closeParen == afterDefault.Length - 1)
                    {
                        string innerType = afterDefault.Substring(1, afterDefault.Length - 2).Trim();
                        return IsValidTypeName(innerType, allowVoid: false);
                    }
                }
                return false;
            }

            if (IsSafeNumericLiteral(s))
            {
                return true;
            }

            // Plain non-interpolated character or string literal (no '$' interpolated strings)
            if (s.IndexOf('$') >= 0 && !StartsWithPlainStringOrCharQuote(s))
            {
                return false;
            }

            if (s[0] == '$')
            {
                return false;
            }

            if (s.Length >= 2 && (s.StartsWith("@$", StringComparison.Ordinal) || s.StartsWith("$@", StringComparison.Ordinal)))
            {
                return false;
            }

            return IsSingleNonInterpolatedStringOrCharLiteral(s);
        }

        private static bool StartsWithPlainStringOrCharQuote(string s)
        {
            return s.Length >= 2 && (s[0] == '"' || s[0] == '\'' || (s[0] == '@' && s[1] == '"'));
        }

        private static bool IsSingleNonInterpolatedStringOrCharLiteral(string s)
        {
            if (s.Length < 2)
            {
                return false;
            }

            char expectedQuote;
            int delimiterLength = 1;
            if (s[0] == '\'')
            {
                if (s.Length < 3 || s[s.Length - 1] != '\'' || s.IndexOf('\r') >= 0 || s.IndexOf('\n') >= 0)
                {
                    return false;
                }
                expectedQuote = '\'';
            }
            else if (s[0] == '"')
            {
                if (s[s.Length - 1] != '"')
                {
                    return false;
                }
                expectedQuote = '"';
                int leadingQuotes = 0;
                while (leadingQuotes < s.Length && s[leadingQuotes] == '"')
                {
                    leadingQuotes++;
                }
                if (leadingQuotes >= 3)
                {
                    if (s.Length < leadingQuotes * 2)
                    {
                        return false;
                    }
                    for (int q = 0; q < leadingQuotes; q++)
                    {
                        if (s[s.Length - 1 - q] != '"')
                        {
                            return false;
                        }
                    }
                    delimiterLength = leadingQuotes;
                }
            }
            else if (s[0] == '@' && s.Length >= 3 && s[1] == '"')
            {
                if (s[s.Length - 1] != '"')
                {
                    return false;
                }
                expectedQuote = '"';
            }
            else
            {
                return false;
            }

            var scanned = ScanCore(s, preserveQuoteDelimiters: true, recordScan: false);
            for (int i = 0; i < s.Length; i++)
            {
                if (!scanned.LiteralMask[i])
                {
                    return false;
                }
            }

            string masked = scanned.CommentsAndLiteralsMasked;
            if (masked[0] != expectedQuote || masked[s.Length - 1] != expectedQuote)
            {
                return false;
            }

            for (int i = 1; i < s.Length - 1; i++)
            {
                char mc = masked[i];
                if (mc != ' ' && mc != '\r' && mc != '\n')
                {
                    return false;
                }
            }

            // Ensure regular single-quote or single-double-quote literal wasn't left unterminated via trailing escape
            if (expectedQuote == '\'')
            {
                int backslashes = 0;
                for (int k = s.Length - 2; k >= 1 && s[k] == '\\'; k--)
                {
                    backslashes++;
                }
                if ((backslashes & 1) == 1)
                {
                    return false;
                }
            }
            else if (s[0] == '"' && !(s.Length >= 6 && s.StartsWith("\"\"\"", StringComparison.Ordinal)))
            {
                int backslashes = 0;
                for (int k = s.Length - 2; k >= 1 && s[k] == '\\'; k--)
                {
                    backslashes++;
                }
                if ((backslashes & 1) == 1)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsSafeNumericLiteral(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return false;
            }

            int i = 0;
            if (s[0] == '+' || s[0] == '-')
            {
                i = 1;
                while (i < s.Length && char.IsWhiteSpace(s[i]))
                {
                    i++;
                }
            }

            if (i >= s.Length)
            {
                return false;
            }

            // Hex literal: 0x...
            if (i + 2 <= s.Length && s[i] == '0' && (s[i + 1] == 'x' || s[i + 1] == 'X'))
            {
                i += 2;
                bool sawHex = false;
                while (i < s.Length && (Uri.IsHexDigit(s[i]) || s[i] == '_'))
                {
                    if (Uri.IsHexDigit(s[i])) sawHex = true;
                    i++;
                }
                return sawHex && IsValidIntegerTypeSuffix(s.AsSpan(i));
            }

            // Binary literal: 0b...
            if (i + 2 <= s.Length && s[i] == '0' && (s[i + 1] == 'b' || s[i + 1] == 'B'))
            {
                i += 2;
                bool sawBit = false;
                while (i < s.Length && (s[i] == '0' || s[i] == '1' || s[i] == '_'))
                {
                    if (s[i] == '0' || s[i] == '1') sawBit = true;
                    i++;
                }
                return sawBit && IsValidIntegerTypeSuffix(s.AsSpan(i));
            }

            bool sawDigit = false;
            bool sawDot = false;
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsAsciiDigit(c))
                {
                    sawDigit = true;
                    i++;
                }
                else if (c == '_' && sawDigit)
                {
                    i++;
                }
                else if (c == '.' && !sawDot)
                {
                    sawDot = true;
                    i++;
                }
                else
                {
                    break;
                }
            }

            if (!sawDigit)
            {
                return false;
            }

            // Optional scientific exponent e.g. 1e-5
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-'))
                {
                    i++;
                }
                bool sawExpDigit = false;
                while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == '_'))
                {
                    if (char.IsAsciiDigit(s[i])) sawExpDigit = true;
                    i++;
                }
                if (!sawExpDigit)
                {
                    return false;
                }
                return IsValidRealTypeSuffix(s.AsSpan(i));
            }

            ReadOnlySpan<char> suffix = s.AsSpan(i);
            if (sawDot)
            {
                return IsValidRealTypeSuffix(suffix);
            }

            return IsValidIntegerTypeSuffix(suffix) || IsValidRealTypeSuffix(suffix);
        }

        private static bool IsValidIntegerTypeSuffix(ReadOnlySpan<char> suffix)
        {
            if (suffix.IsEmpty) return true;
            if (suffix.Length == 1)
            {
                char c = char.ToUpperInvariant(suffix[0]);
                return c == 'U' || c == 'L';
            }
            if (suffix.Length == 2)
            {
                char c0 = char.ToUpperInvariant(suffix[0]);
                char c1 = char.ToUpperInvariant(suffix[1]);
                return (c0 == 'U' && c1 == 'L') || (c0 == 'L' && c1 == 'U');
            }
            return false;
        }

        private static bool IsValidRealTypeSuffix(ReadOnlySpan<char> suffix)
        {
            if (suffix.IsEmpty) return true;
            if (suffix.Length == 1)
            {
                char c = char.ToUpperInvariant(suffix[0]);
                return c == 'F' || c == 'D' || c == 'M';
            }
            return false;
        }

        public static bool IsValidParameterDeclarationList(string? paramList)
        {
            if (string.IsNullOrWhiteSpace(paramList))
            {
                return true;
            }

            if (ContainsCommentsOutsideLiterals(paramList))
            {
                return false;
            }

            if (!SplitTopLevelCommasStrict(paramList!, out var declarations) || declarations.Count == 0)
            {
                return false;
            }

            foreach (string decl in declarations)
            {
                if (!IsValidSingleParameterDeclaration(decl))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsValidSingleParameterDeclaration(string decl)
        {
            if (string.IsNullOrWhiteSpace(decl))
            {
                return false;
            }

            string trimmed = decl.Trim();
            if (trimmed[0] == '[' || ContainsCommentsOutsideLiterals(trimmed))
            {
                return false;
            }

            var scanned = ScanCore(trimmed, preserveQuoteDelimiters: true, recordScan: false);
            string masked = scanned.CommentsAndLiteralsMasked;

            int angle = 0;
            int paren = 0;
            int bracket = 0;
            int brace = 0;
            int eqIdx = -1;

            for (int i = 0; i < masked.Length; i++)
            {
                char c = masked[i];
                switch (c)
                {
                    case '(':
                        paren++;
                        break;
                    case ')':
                        paren--;
                        if (paren < 0) return false;
                        break;
                    case '[':
                        bracket++;
                        break;
                    case ']':
                        bracket--;
                        if (bracket < 0) return false;
                        break;
                    case '{':
                        brace++;
                        break;
                    case '}':
                        brace--;
                        if (brace < 0) return false;
                        break;
                    case '<':
                        if (eqIdx < 0) angle++;
                        break;
                    case '>':
                        if (eqIdx < 0)
                        {
                            angle--;
                            if (angle < 0) return false;
                        }
                        break;
                    case '=':
                        if (paren == 0 && bracket == 0 && brace == 0 && angle == 0)
                        {
                            if (eqIdx >= 0)
                            {
                                // Reject multiple top-level '=' or '=='
                                return false;
                            }
                            eqIdx = i;
                        }
                        break;
                }
            }

            if (angle != 0 || paren != 0 || bracket != 0 || brace != 0)
            {
                return false;
            }

            string leftOfEquals;
            if (eqIdx >= 0)
            {
                string defaultExpr = trimmed.Substring(eqIdx + 1).Trim();
                if (!IsSafeDefaultLiteral(defaultExpr))
                {
                    return false;
                }
                leftOfEquals = trimmed.Substring(0, eqIdx).Trim();
            }
            else
            {
                leftOfEquals = trimmed;
            }

            if (!TryStripParameterModifiers(leftOfEquals, out _, out string typeAndName))
            {
                return false;
            }

            int nameStart = ReadIdentifierBackwardSimple(typeAndName, 0, typeAndName.Length);
            if (nameStart <= 0 || nameStart >= typeAndName.Length)
            {
                return false;
            }

            char beforeName = typeAndName[nameStart - 1];
            if (!char.IsWhiteSpace(beforeName) && beforeName != '>' && beforeName != ')' && beforeName != ']' && beforeName != '?')
            {
                return false;
            }

            string paramName = typeAndName.Substring(nameStart).Trim();
            string paramType = typeAndName.Substring(0, nameStart).Trim();

            return IsValidIdentifier(paramName, allowBuiltInTypeKeyword: false) &&
                   IsValidTypeName(paramType, allowVoid: false);
        }

        public static bool IsValidInterfaceMemberInfo(InterfaceMemberInfo? member)
        {
            if (member == null)
            {
                return false;
            }

            if (!IsValidMemberName(member.MemberName))
            {
                return false;
            }

            if (member.IsProperty)
            {
                if (!member.HasGetter && !member.HasSetter)
                {
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(member.ParameterList))
                {
                    return false;
                }

                return IsValidTypeName(member.ReturnType, allowVoid: false, allowRefReturn: true);
            }

            if (!IsValidTypeName(member.ReturnType, allowVoid: true, allowRefReturn: true))
            {
                return false;
            }

            return IsValidParameterDeclarationList(member.ParameterList);
        }

        private static readonly HashSet<string> AllowedMemberHeaderModifiers = new HashSet<string>(StringComparer.Ordinal)
        {
            "public", "private", "protected", "internal", "virtual", "override",
            "sealed", "static", "async", "new", "readonly", "partial", "required"
        };

        private static readonly HashSet<string> DisallowedMemberHeaderKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "class", "struct", "interface", "record", "enum", "event", "delegate",
            "namespace", "extern", "unsafe", "operator", "implicit", "explicit"
        };

        public static bool IsValidMemberDeclarationHeader(
            string? rawHeader,
            out bool isProperty,
            out string simpleMemberName,
            out string returnType,
            out string rawParamList)
        {
            isProperty = false;
            simpleMemberName = string.Empty;
            returnType = string.Empty;
            rawParamList = string.Empty;

            if (string.IsNullOrWhiteSpace(rawHeader) || ContainsCommentsOutsideLiterals(rawHeader))
            {
                return false;
            }

            string trimmedRaw = rawHeader!.Trim();
            if (trimmedRaw.Length == 0 || trimmedRaw[0] == '[')
            {
                return false;
            }

            var scanned = ScanCore(trimmedRaw, preserveQuoteDelimiters: false, recordScan: false);
            string trimmedMasked = scanned.CommentsAndLiteralsMasked;

            // Locate any top-level '(' (outside '<...>' and '[...]') that introduces a method parameter list
            // Note: tuple return types begin with '(' at the type position, whereas a method parameter list '('
            // has matching ')' at the end of the declaration (or immediately before 'where T : ...' constraints).
            string workingRaw = trimmedRaw;
            string workingMasked = trimmedMasked;

            if (!TryStripValidTrailingWhereClauses(ref workingRaw, ref workingMasked))
            {
                return false;
            }

            if (workingRaw.EndsWith(")", StringComparison.Ordinal))
            {
                int openParen = FindMatchingOpenParen(workingMasked, workingMasked.Length - 1);
                if (openParen <= 0)
                {
                    return false;
                }

                string beforeParenRaw = workingRaw.Substring(0, openParen).Trim();
                rawParamList = workingRaw.Substring(openParen + 1, workingRaw.Length - openParen - 2).Trim();

                if (ContainsForbiddenSignatureSyntax(beforeParenRaw) || !HasBalancedSignatureDelimiters(beforeParenRaw))
                {
                    return false;
                }

                if (!IsValidParameterDeclarationList(rawParamList))
                {
                    return false;
                }

                if (!TryStripLeadingMemberModifiers(beforeParenRaw, out string typeAndMethod))
                {
                    return false;
                }

                string genericAritySuffix = string.Empty;
                if (typeAndMethod.EndsWith(">", StringComparison.Ordinal))
                {
                    int openAngle = FindMatchingOpenAngle(typeAndMethod, typeAndMethod.Length - 1);
                    if (openAngle <= 0)
                    {
                        return false;
                    }

                    string typeParamText = typeAndMethod.Substring(openAngle + 1, typeAndMethod.Length - openAngle - 2);
                    if (!SplitTopLevelCommasStrict(typeParamText, out var methodTypeParams) || methodTypeParams.Count == 0)
                    {
                        return false;
                    }

                    foreach (string tp in methodTypeParams)
                    {
                        if (!IsValidIdentifier(tp.Trim(), allowBuiltInTypeKeyword: false))
                        {
                            return false;
                        }
                    }

                    genericAritySuffix = $"`{methodTypeParams.Count}";
                    typeAndMethod = typeAndMethod.Substring(0, openAngle).TrimEnd();
                }

                if (!TrySplitReturnTypeAndDeclaredMember(typeAndMethod, allowVoid: true, out returnType, out string methodId))
                {
                    return false;
                }

                isProperty = false;
                simpleMemberName = methodId + genericAritySuffix;
                return true;
            }

            // Property declaration header
            if (ContainsForbiddenSignatureSyntax(workingRaw) ||
                !HasBalancedSignatureDelimiters(workingRaw) ||
                workingRaw.EndsWith(">", StringComparison.Ordinal))
            {
                return false;
            }

            if (!TryStripLeadingMemberModifiers(workingRaw, out string typeAndProp))
            {
                return false;
            }

            if (!TrySplitReturnTypeAndDeclaredMember(typeAndProp, allowVoid: false, out returnType, out string propId))
            {
                return false;
            }

            isProperty = true;
            simpleMemberName = propId;
            return true;
        }

        public static bool TryValidateGeneratedMemberCode(
            string? generatedCode,
            out List<(string RawHeader, string MaskedHeader, string RawBlock, bool IsProperty, string SimpleMemberName, string ReturnType, string RawParamList)> validatedMembers)
        {
            validatedMembers = new List<(string, string, string, bool, string, string, string)>();
            if (string.IsNullOrWhiteSpace(generatedCode) || ContainsCommentsOutsideLiterals(generatedCode))
            {
                return false;
            }

            string code = generatedCode!;
            var scanned = ScanCore(code, preserveQuoteDelimiters: false, recordScan: false);
            string masked = scanned.CommentsAndLiteralsMasked;

            int n = masked.Length;
            int blockStart = 0;
            int braceDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            int headerEnd = -1;

            for (int i = 0; i < n; i++)
            {
                char c = masked[i];
                if (braceDepth == 0)
                {
                    if (c == '(')
                    {
                        parenDepth++;
                    }
                    else if (c == ')')
                    {
                        parenDepth--;
                        if (parenDepth < 0) return false;
                    }
                    else if (c == '[')
                    {
                        bracketDepth++;
                    }
                    else if (c == ']')
                    {
                        bracketDepth--;
                        if (bracketDepth < 0) return false;
                    }
                    else if (c == '}')
                    {
                        return false;
                    }
                    else if (c == '{')
                    {
                        if (parenDepth != 0 || bracketDepth != 0)
                        {
                            return false;
                        }
                        headerEnd = i;
                        braceDepth = 1;
                    }
                    else if (parenDepth == 0 && bracketDepth == 0 && c == ';')
                    {
                        string memberMasked = masked.Substring(blockStart, i - blockStart);
                        int arrowIdx = PatchGenerator.FindArrowOutsideParens(memberMasked);
                        if (arrowIdx <= 0)
                        {
                            // Reject empty statements, fields, abstract declarations, or injected top-level statements
                            return false;
                        }

                        string exprBodyRaw = code.Substring(blockStart + arrowIdx + 2, i - (blockStart + arrowIdx + 2)).Trim();
                        if (string.IsNullOrWhiteSpace(exprBodyRaw))
                        {
                            return false;
                        }

                        string rawHeader = code.Substring(blockStart, arrowIdx);
                        string maskedHeader = masked.Substring(blockStart, arrowIdx);
                        if (!IsValidMemberDeclarationHeader(rawHeader, out bool isProp, out string memberName, out string retType, out string paramList))
                        {
                            return false;
                        }

                        string rawBlock = code.Substring(blockStart, i - blockStart + 1).Trim();
                        validatedMembers.Add((rawHeader, maskedHeader, rawBlock, isProp, memberName, retType, paramList));
                        blockStart = i + 1;
                        headerEnd = -1;
                    }
                }
                else
                {
                    if (c == '(') parenDepth++;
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
                    else if (c == '{')
                    {
                        braceDepth++;
                    }
                    else if (c == '}')
                    {
                        braceDepth--;
                        if (braceDepth == 0)
                        {
                            if (parenDepth != 0 || bracketDepth != 0 || headerEnd <= blockStart)
                            {
                                return false;
                            }

                            string rawHeader = code.Substring(blockStart, headerEnd - blockStart);
                            string maskedHeader = masked.Substring(blockStart, headerEnd - blockStart);
                            if (!IsValidMemberDeclarationHeader(rawHeader, out bool isProp, out string memberName, out string retType, out string paramList))
                            {
                                return false;
                            }

                            if (isProp)
                            {
                                string propBodyMasked = masked.Substring(headerEnd + 1, i - headerEnd - 1);
                                if (!IsValidPropertyAccessorBlockBody(propBodyMasked))
                                {
                                    return false;
                                }
                            }

                            string rawBlock = code.Substring(blockStart, i - blockStart + 1).Trim();
                            validatedMembers.Add((rawHeader, maskedHeader, rawBlock, isProp, memberName, retType, paramList));
                            blockStart = i + 1;
                            headerEnd = -1;
                        }
                    }
                }
            }

            if (braceDepth != 0 || parenDepth != 0 || bracketDepth != 0 || validatedMembers.Count == 0)
            {
                return false;
            }

            // Reject any trailing unparsed tokens or statements after the final member declaration
            if (!string.IsNullOrWhiteSpace(code.Substring(blockStart)))
            {
                return false;
            }

            return true;
        }

        private static bool IsValidPropertyAccessorBlockBody(string maskedBody)
        {
            if (string.IsNullOrWhiteSpace(maskedBody))
            {
                return false;
            }

            int pos = 0;
            int len = maskedBody.Length;
            int accessorCount = 0;

            while (pos < len)
            {
                pos = SkipWhitespace(maskedBody, pos, len);
                if (pos >= len)
                {
                    break;
                }

                // Optional accessibility modifier(s) on accessor: private, protected, internal
                while (pos < len && char.IsLetter(maskedBody[pos]))
                {
                    int wEnd = ReadWord(maskedBody, pos, len);
                    string word = maskedBody.Substring(pos, wEnd - pos);
                    if ((word == "private" || word == "protected" || word == "internal") &&
                        wEnd < len && char.IsWhiteSpace(maskedBody[wEnd]))
                    {
                        pos = SkipWhitespace(maskedBody, wEnd, len);
                        continue;
                    }
                    break;
                }

                if (pos >= len || !char.IsLetter(maskedBody[pos]))
                {
                    return false;
                }

                int accEnd = ReadWord(maskedBody, pos, len);
                string accKeyword = maskedBody.Substring(pos, accEnd - pos);
                if (accKeyword != "get" && accKeyword != "set" && accKeyword != "init")
                {
                    return false;
                }

                accessorCount++;
                pos = SkipWhitespace(maskedBody, accEnd, len);
                if (pos >= len)
                {
                    return false;
                }

                if (maskedBody[pos] == ';')
                {
                    pos++;
                    continue;
                }

                if (maskedBody[pos] == '{')
                {
                    int closeBrace = SkipBalanced(maskedBody, pos, len, '{', '}') - 1;
                    if (closeBrace <= pos || closeBrace >= len || maskedBody[closeBrace] != '}')
                    {
                        return false;
                    }
                    pos = closeBrace + 1;
                    continue;
                }

                if (pos + 1 < len && maskedBody[pos] == '=' && maskedBody[pos + 1] == '>')
                {
                    pos += 2;
                    int exprStart = pos;
                    int bDepth = 0;
                    int pDepth = 0;
                    int kDepth = 0;
                    bool foundSemi = false;
                    while (pos < len)
                    {
                        char c = maskedBody[pos];
                        if (c == '{') bDepth++;
                        else if (c == '}')
                        {
                            bDepth--;
                            if (bDepth < 0) return false;
                        }
                        else if (c == '(') pDepth++;
                        else if (c == ')')
                        {
                            pDepth--;
                            if (pDepth < 0) return false;
                        }
                        else if (c == '[') kDepth++;
                        else if (c == ']')
                        {
                            kDepth--;
                            if (kDepth < 0) return false;
                        }
                        else if (c == ';' && bDepth == 0 && pDepth == 0 && kDepth == 0)
                        {
                            if (string.IsNullOrWhiteSpace(maskedBody.Substring(exprStart, pos - exprStart)))
                            {
                                return false;
                            }
                            foundSemi = true;
                            pos++;
                            break;
                        }
                        pos++;
                    }

                    if (!foundSemi)
                    {
                        return false;
                    }
                    continue;
                }

                return false;
            }

            return accessorCount > 0;
        }

        private static bool TryStripLeadingMemberModifiers(string text, out string remainder)
        {
            remainder = string.Empty;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int pos = 0;
            int len = text.Length;

            while (pos < len)
            {
                pos = SkipWhitespace(text, pos, len);
                if (pos >= len)
                {
                    return false;
                }

                if (!char.IsLetter(text[pos]) && text[pos] != '_' && text[pos] != '@')
                {
                    remainder = text.Substring(pos).Trim();
                    return remainder.Length > 0;
                }

                int wordEnd = ReadWord(text, pos, len);
                string word = text.Substring(pos, wordEnd - pos);

                if (DisallowedMemberHeaderKeywords.Contains(word))
                {
                    return false;
                }

                if (AllowedMemberHeaderModifiers.Contains(word) && wordEnd < len && char.IsWhiteSpace(text[wordEnd]))
                {
                    if (!seen.Add(word))
                    {
                        return false;
                    }
                    pos = wordEnd;
                    continue;
                }

                remainder = text.Substring(pos).Trim();
                return remainder.Length > 0;
            }

            return false;
        }

        private static bool TrySplitReturnTypeAndDeclaredMember(
            string typeAndMember,
            bool allowVoid,
            out string returnType,
            out string simpleMemberId)
        {
            returnType = string.Empty;
            simpleMemberId = string.Empty;

            int idStart = ReadIdentifierBackwardSimple(typeAndMember, 0, typeAndMember.Length);
            if (idStart <= 0 || idStart >= typeAndMember.Length)
            {
                return false;
            }

            string rawId = typeAndMember.Substring(idStart).Trim();
            if (!IsValidIdentifier(rawId, allowBuiltInTypeKeyword: false))
            {
                return false;
            }

            int splitPos = idStart;
            if (typeAndMember[splitPos - 1] == '.')
            {
                // Explicit interface implementation prefix: e.g. IFoo.Bar or Ns.IFoo<int>.Bar
                int cursor = splitPos - 1;
                int angleDepth = 0;
                int parenDepth = 0;
                int bracketDepth = 0;
                while (cursor > 0)
                {
                    char c = typeAndMember[cursor - 1];
                    if (c == '>') angleDepth++;
                    else if (c == '<')
                    {
                        angleDepth--;
                        if (angleDepth < 0) return false;
                    }
                    else if (c == ')') parenDepth++;
                    else if (c == '(')
                    {
                        parenDepth--;
                        if (parenDepth < 0) return false;
                    }
                    else if (c == ']') bracketDepth++;
                    else if (c == '[')
                    {
                        bracketDepth--;
                        if (bracketDepth < 0) return false;
                    }
                    else if (angleDepth == 0 && parenDepth == 0 && bracketDepth == 0 && char.IsWhiteSpace(c))
                    {
                        break;
                    }
                    cursor--;
                }

                if (cursor <= 0 || angleDepth != 0 || parenDepth != 0 || bracketDepth != 0)
                {
                    return false;
                }

                string explicitIface = typeAndMember.Substring(cursor, (splitPos - 1) - cursor).Trim();
                if (!IsValidTypeName(explicitIface, allowVoid: false))
                {
                    return false;
                }

                splitPos = cursor;
            }
            else
            {
                char sep = typeAndMember[splitPos - 1];
                if (!char.IsWhiteSpace(sep) && sep != '>' && sep != ')' && sep != ']' && sep != '?')
                {
                    return false;
                }
            }

            string candidateReturnType = typeAndMember.Substring(0, splitPos).Trim();
            if (!IsValidTypeName(candidateReturnType, allowVoid: allowVoid, allowRefReturn: true))
            {
                return false;
            }

            returnType = candidateReturnType;
            simpleMemberId = rawId.TrimStart('@');
            return true;
        }

        private static bool TryStripValidTrailingWhereClauses(ref string workingRaw, ref string workingMasked)
        {
            // Find last ')' at top-level (brace/bracket/angle/paren == 0)
            int angle = 0;
            int paren = 0;
            int bracket = 0;
            int lastTopCloseParen = -1;

            for (int i = 0; i < workingMasked.Length; i++)
            {
                char c = workingMasked[i];
                if (c == '(')
                {
                    paren++;
                }
                else if (c == ')')
                {
                    paren--;
                    if (paren < 0) return false;
                    if (paren == 0 && angle == 0 && bracket == 0)
                    {
                        lastTopCloseParen = i;
                    }
                }
                else if (paren == 0)
                {
                    if (c == '<') angle++;
                    else if (c == '>')
                    {
                        angle--;
                        if (angle < 0) return false;
                    }
                    else if (c == '[') bracket++;
                    else if (c == ']')
                    {
                        bracket--;
                        if (bracket < 0) return false;
                    }
                }
            }

            if (lastTopCloseParen < 0 || lastTopCloseParen == workingRaw.Length - 1)
            {
                return true;
            }

            string tailRaw = workingRaw.Substring(lastTopCloseParen + 1).Trim();
            if (!tailRaw.StartsWith("where", StringComparison.Ordinal) || tailRaw.Length <= 5 || !char.IsWhiteSpace(tailRaw[5]))
            {
                // Not a trailing generic where-clause (e.g. tuple property type '(int a, int b) Prop')
                return true;
            }

            if (ContainsForbiddenSignatureSyntax(tailRaw) || !HasBalancedSignatureDelimiters(tailRaw))
            {
                return false;
            }

            // Validate 'where T : c1, c2 [where U : ...]'
            int pos = 0;
            while (pos < tailRaw.Length)
            {
                pos = SkipWhitespace(tailRaw, pos, tailRaw.Length);
                if (pos >= tailRaw.Length) break;

                int wEnd = ReadWord(tailRaw, pos, tailRaw.Length);
                if (!tailRaw.AsSpan(pos, wEnd - pos).Equals("where", StringComparison.Ordinal))
                {
                    return false;
                }

                pos = SkipWhitespace(tailRaw, wEnd, tailRaw.Length);
                if (pos >= tailRaw.Length) return false;
                int tpEnd = ReadWord(tailRaw, pos, tailRaw.Length);
                string tp = tailRaw.Substring(pos, tpEnd - pos);
                if (!IsValidIdentifier(tp, allowBuiltInTypeKeyword: false))
                {
                    return false;
                }

                pos = SkipWhitespace(tailRaw, tpEnd, tailRaw.Length);
                if (pos >= tailRaw.Length || tailRaw[pos] != ':')
                {
                    return false;
                }
                pos++;

                // Read until next top-level 'where' keyword or end
                int clauseStart = pos;
                int cAngle = 0;
                int cParen = 0;
                int cBracket = 0;
                int clauseEnd = tailRaw.Length;
                while (pos < tailRaw.Length)
                {
                    char ch = tailRaw[pos];
                    if (ch == '<') cAngle++;
                    else if (ch == '>' && cAngle > 0) cAngle--;
                    else if (ch == '(') cParen++;
                    else if (ch == ')' && cParen > 0) cParen--;
                    else if (ch == '[') cBracket++;
                    else if (ch == ']' && cBracket > 0) cBracket--;
                    else if (cAngle == 0 && cParen == 0 && cBracket == 0 && char.IsLetter(ch) && (pos == 0 || char.IsWhiteSpace(tailRaw[pos - 1])))
                    {
                        int kwEnd = ReadWord(tailRaw, pos, tailRaw.Length);
                        if (tailRaw.AsSpan(pos, kwEnd - pos).Equals("where", StringComparison.Ordinal) &&
                            kwEnd < tailRaw.Length && char.IsWhiteSpace(tailRaw[kwEnd]))
                        {
                            clauseEnd = pos;
                            break;
                        }
                        pos = kwEnd;
                        continue;
                    }
                    pos++;
                }

                string constraintsBody = tailRaw.Substring(clauseStart, clauseEnd - clauseStart).Trim();
                if (!SplitTopLevelCommasStrict(constraintsBody, out var constraints) || constraints.Count == 0)
                {
                    return false;
                }

                foreach (string rawConstraint in constraints)
                {
                    string c = rawConstraint.Trim();
                    if (c == "class" || c == "class?" || c == "struct" || c == "notnull" || c == "unmanaged" || c == "default")
                    {
                        continue;
                    }
                    if (c.Replace(" ", "") == "new()")
                    {
                        continue;
                    }
                    if (!IsValidTypeName(c, allowVoid: false))
                    {
                        return false;
                    }
                }

                pos = clauseEnd;
            }

            workingRaw = workingRaw.Substring(0, lastTopCloseParen + 1).TrimEnd();
            workingMasked = workingMasked.Substring(0, lastTopCloseParen + 1).TrimEnd();
            return true;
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

        private static int FindMatchingOpenBracket(string text, int closeBracketIndex)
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

        private static int ReadIdentifierBackwardSimple(string text, int minIndex, int endExclusive)
        {
            int i = endExclusive;
            while (i > minIndex && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            {
                i--;
            }

            if (i == endExclusive)
            {
                return -1;
            }

            if (i > minIndex && text[i - 1] == '@')
            {
                i--;
            }

            return IsIdentifierStart(text[i]) ? i : -1;
        }
    }
}
