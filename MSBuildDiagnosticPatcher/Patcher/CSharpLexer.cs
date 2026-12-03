using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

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

    internal static class CSharpLexer
    {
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
            return ScanCore(source, preserveQuoteDelimiters: true, recordScanCount: true);
        }

        internal static ScannedSource ScanWithOptions(string source, bool preserveQuoteDelimiters)
        {
            return ScanCore(source, preserveQuoteDelimiters, recordScanCount: true);
        }

        private static ScannedSource ScanCore(string source, bool preserveQuoteDelimiters, bool recordScanCount)
        {
            if (string.IsNullOrEmpty(source))
            {
                return new ScannedSource(string.Empty, string.Empty, string.Empty, Array.Empty<bool>());
            }

            if (recordScanCount)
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
            return Scan(source).CommentStripped;
        }

        public static string MaskCommentsAndLiterals(string source, bool preserveQuoteDelimiters = true)
        {
            return ScanCore(source, preserveQuoteDelimiters, recordScanCount: false).CommentsAndLiteralsMasked;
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
            return FindMatchingBrace(masked.AsSpan(), openBraceIndex, limitExclusive);
        }

        public static int FindMatchingBrace(ReadOnlySpan<char> masked, int openBraceIndex, int limitExclusive = -1)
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

            var scanned = Scan(text);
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
            return TryFindTypeScopePooled(source, targetTypeName, out scopeInfo, out _);
        }

        public static bool TryFindTypeScopePooled(
            string source,
            string? targetTypeName,
            out TypeScopeInfo scopeInfo,
            out int lastMaskedCloseBrace)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                scopeInfo = default;
                lastMaskedCloseBrace = -1;
                return false;
            }

            _scanCount++;
            char[] rentedMasked = ArrayPool<char>.Shared.Rent(source.Length);
            try
            {
                source.AsSpan().CopyTo(rentedMasked);
                if (rentedMasked[0] == '\uFEFF')
                {
                    rentedMasked[0] = ' ';
                }
                ScanMaskedOnlyRange(source, rentedMasked, 0, source.Length);
                ReadOnlySpan<char> maskedSpan = rentedMasked.AsSpan(0, source.Length);
                lastMaskedCloseBrace = maskedSpan.LastIndexOf('}');
                return TryFindTypeScopeFromMaskedSpan(maskedSpan, targetTypeName, out scopeInfo);
            }
            finally
            {
                ArrayPool<char>.Shared.Return(rentedMasked);
            }
        }

        public static int FindLastMaskedCloseBrace(string source)
        {
            if (string.IsNullOrEmpty(source))
            {
                return -1;
            }

            char[] rentedMasked = ArrayPool<char>.Shared.Rent(source.Length);
            try
            {
                source.AsSpan().CopyTo(rentedMasked);
                if (rentedMasked[0] == '\uFEFF')
                {
                    rentedMasked[0] = ' ';
                }
                ScanMaskedOnlyRange(source, rentedMasked, 0, source.Length);
                return rentedMasked.AsSpan(0, source.Length).LastIndexOf('}');
            }
            finally
            {
                ArrayPool<char>.Shared.Return(rentedMasked);
            }
        }

        private static void ScanMaskedOnlyRange(
            string src,
            char[] masked,
            int start,
            int end)
        {
            int i = start;
            Stack<InterpolationFrame>? stack = null;

            while (i < end)
            {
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
                                    MaskSpanCharsOnly(src, masked, top.LitStart, i, '"');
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
                                        MaskSpanCharsOnly(src, masked, top.LitStart, i, '"');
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

                        default:
                        {
                            if (src[i] == '\r' || src[i] == '\n')
                            {
                                stack.Pop();
                                if (stack.Count == 0)
                                {
                                    MaskSpanCharsOnly(src, masked, top.LitStart, i, '"');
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
                                    MaskSpanCharsOnly(src, masked, top.LitStart, i, '"');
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

                if (c == '/' && i + 1 < end && src[i + 1] == '/')
                {
                    while (i < end && src[i] != '\r' && src[i] != '\n')
                    {
                        masked[i] = ' ';
                        i++;
                    }
                    continue;
                }

                if (c == '/' && i + 1 < end && src[i + 1] == '*')
                {
                    masked[i] = ' ';
                    masked[i + 1] = ' ';
                    i += 2;
                    while (i < end)
                    {
                        if (src[i] == '*' && i + 1 < end && src[i + 1] == '/')
                        {
                            masked[i] = ' ';
                            masked[i + 1] = ' ';
                            i += 2;
                            break;
                        }
                        if (src[i] != '\r' && src[i] != '\n')
                        {
                            masked[i] = ' ';
                        }
                        i++;
                    }
                    continue;
                }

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
                        MaskSpanCharsOnly(src, masked, litStart, i, '\'');
                    }
                    continue;
                }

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
                        MaskSpanCharsOnly(src, masked, litStart, i, '"');
                    }
                    continue;
                }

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
                            MaskSpanCharsOnly(src, masked, litStart, i, '"');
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
                            MaskSpanCharsOnly(src, masked, litStart, i, '"');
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
                MaskSpanCharsOnly(src, masked, outermost.LitStart, end, '"');
            }
        }

        private static void MaskSpanCharsOnly(string src, char[] masked, int start, int endExclusive, char delimiter)
        {
            if (endExclusive <= start) return;

            for (int k = start; k < endExclusive; k++)
            {
                if (src[k] != '\r' && src[k] != '\n')
                {
                    masked[k] = ' ';
                }
            }

            masked[start] = delimiter;
            if (endExclusive - 1 > start && src[endExclusive - 1] != '\r' && src[endExclusive - 1] != '\n')
            {
                masked[endExclusive - 1] = delimiter;
            }
        }

        public static bool TryFindTypeScopeFromMasked(string masked, string? targetTypeName, out TypeScopeInfo scopeInfo)
        {
            if (string.IsNullOrWhiteSpace(masked))
            {
                scopeInfo = default;
                return false;
            }

            return TryFindTypeScopeFromMaskedSpan(masked.AsSpan(), targetTypeName, out scopeInfo);
        }

        internal static bool TryFindTypeScopeFromMaskedSpan(ReadOnlySpan<char> masked, string? targetTypeName, out TypeScopeInfo scopeInfo)
        {
            scopeInfo = default;

            if (masked.IsEmpty)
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
            int segOffset = segments.Count > 1
                ? ConsumeMatchingNamespacePrefix(masked, segments, ref searchStart, ref searchEnd)
                : 0;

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
            ReadOnlySpan<char> masked,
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
            ReadOnlySpan<char> masked,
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
            ReadOnlySpan<char> masked,
            List<string> segments,
            ref int searchStart,
            ref int searchEnd)
        {
            int i = searchStart;
            while (i < searchEnd)
            {
                char c = masked[i];
                if (c == '[')
                {
                    i = SkipBalanced(masked, i, searchEnd, '[', ']');
                    continue;
                }

                if (IsIdentifierStart(c))
                {
                    int wordEnd = ReadWord(masked, i, searchEnd);
                    if (masked.Slice(i, wordEnd - i).SequenceEqual("namespace".AsSpan()))
                    {
                        int nsStart = SkipWhitespace(masked, wordEnd, searchEnd);
                        int pos = nsStart;
                        while (pos < searchEnd && (char.IsLetterOrDigit(masked[pos]) || masked[pos] == '_' || masked[pos] == '@' || masked[pos] == '.'))
                        {
                            pos++;
                        }

                        int termIdx = SkipWhitespace(masked, pos, searchEnd);
                        if (termIdx < searchEnd && (masked[termIdx] == '{' || masked[termIdx] == ';'))
                        {
                            string nsName = masked.Slice(nsStart, pos - nsStart).ToString().Trim();
                            var nsParts = nsName.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
                            if (nsParts.Length > 0 && nsParts.Length < segments.Count)
                            {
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
                                    if (masked[termIdx] == '{')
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
                        }
                    }

                    i = wordEnd;
                    continue;
                }

                i++;
            }

            return 0;
        }

        public static List<TypeScopeInfo> EnumerateChildTypeScopes(
            string masked,
            int rangeStart,
            int rangeEnd,
            bool allowNamespaceBlocks)
        {
            return EnumerateChildTypeScopes(masked.AsSpan(), rangeStart, rangeEnd, allowNamespaceBlocks);
        }

        public static List<TypeScopeInfo> EnumerateChildTypeScopes(
            ReadOnlySpan<char> masked,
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
                        ReadOnlySpan<char> word = masked.Slice(wordStart, wordEnd - wordStart);

                        if (allowNamespaceBlocks && word.SequenceEqual("namespace".AsSpan()))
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

                        if (word.SequenceEqual("class".AsSpan()) || word.SequenceEqual("struct".AsSpan()) || word.SequenceEqual("record".AsSpan()))
                        {
                            if (IsValidTypeDeclarationHeader(masked, boundStart, wordStart, out bool isSealed))
                            {
                                int afterKind = wordEnd;
                                string kind = word.SequenceEqual("class".AsSpan())
                                    ? "class"
                                    : (word.SequenceEqual("struct".AsSpan()) ? "struct" : "record");

                                if (kind == "record")
                                {
                                    int nextTokStart = SkipWhitespace(masked, afterKind, curEnd);
                                    if (nextTokStart < curEnd && IsIdentifierStart(masked[nextTokStart]))
                                    {
                                        int nextTokEnd = ReadWord(masked, nextTokStart, curEnd);
                                        ReadOnlySpan<char> nextWord = masked.Slice(nextTokStart, nextTokEnd - nextTokStart);
                                        if (nextWord.SequenceEqual("class".AsSpan()))
                                        {
                                            kind = "record class";
                                            afterKind = nextTokEnd;
                                        }
                                        else if (nextWord.SequenceEqual("struct".AsSpan()))
                                        {
                                            kind = "record struct";
                                            afterKind = nextTokEnd;
                                        }
                                    }
                                }

                                int nameStart = SkipWhitespace(masked, afterKind, curEnd);
                                if (nameStart < curEnd && IsIdentifierStart(masked[nameStart]))
                                {
                                    int nameEnd = ReadWord(masked, nameStart, curEnd);
                                    ReadOnlySpan<char> rawNameSpan = masked.Slice(nameStart, nameEnd - nameStart);
                                    bool startsWithAt = rawNameSpan[0] == '@';
                                    string cleanName = (startsWithAt ? rawNameSpan.Slice(1) : rawNameSpan).ToString();

                                    if (startsWithAt || !DisallowedTypeNames.Contains(cleanName))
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
            ReadOnlySpan<char> masked,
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
                ReadOnlySpan<char> word = masked.Slice(pos, end - pos);
                if (!IsTypeModifierWord(word))
                {
                    return false;
                }

                if (word.SequenceEqual("sealed".AsSpan()))
                {
                    isSealed = true;
                }

                pos = end;
            }

            return true;
        }

        private static bool IsTypeModifierWord(ReadOnlySpan<char> word)
        {
            return word.Length switch
            {
                3 => word.SequenceEqual("new".AsSpan()) || word.SequenceEqual("ref".AsSpan()),
                4 => word.SequenceEqual("file".AsSpan()),
                6 => word.SequenceEqual("public".AsSpan()) || word.SequenceEqual("sealed".AsSpan()) ||
                     word.SequenceEqual("static".AsSpan()) || word.SequenceEqual("unsafe".AsSpan()),
                7 => word.SequenceEqual("private".AsSpan()) || word.SequenceEqual("partial".AsSpan()),
                8 => word.SequenceEqual("internal".AsSpan()) || word.SequenceEqual("abstract".AsSpan()) ||
                     word.SequenceEqual("readonly".AsSpan()),
                9 => word.SequenceEqual("protected".AsSpan()),
                _ => false
            };
        }

        private static int FindTypeBodyDelimiter(ReadOnlySpan<char> masked, int start, int end)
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

        private static int FindNextTopLevelChar(ReadOnlySpan<char> masked, int start, int end, char target1, char target2)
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
            return SkipBalanced(masked.AsSpan(), start, end, open, close);
        }

        public static int SkipBalanced(ReadOnlySpan<char> masked, int start, int end, char open, char close)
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
            return SkipWhitespace(text.AsSpan(), pos, end);
        }

        public static int SkipWhitespace(ReadOnlySpan<char> text, int pos, int end)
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
            return ReadWord(text.AsSpan(), start, end);
        }

        public static int ReadWord(ReadOnlySpan<char> text, int start, int end)
        {
            int i = start;
            if (i < end && text[i] == '@') i++;
            while (i < end && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }
            return i;
        }
    }
}
