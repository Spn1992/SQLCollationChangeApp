using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

[assembly: InternalsVisibleTo("MSBuildDiagnosticPatcher.Tests")]

namespace MSBuildDiagnosticPatcher.Patcher
{
    internal static class CSharpSourceSanitizer
    {
        private static readonly Dictionary<string, string> BuiltInTypeAliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Boolean"] = "bool",
            ["Byte"] = "byte",
            ["SByte"] = "sbyte",
            ["Char"] = "char",
            ["Decimal"] = "decimal",
            ["Double"] = "double",
            ["Single"] = "float",
            ["Int32"] = "int",
            ["UInt32"] = "uint",
            ["Int64"] = "long",
            ["UInt64"] = "ulong",
            ["Int16"] = "short",
            ["UInt16"] = "ushort",
            ["Object"] = "object",
            ["String"] = "string",
            ["Void"] = "void"
        };

        /// <summary>
        /// Replaces C# comments, preprocessor directives, string literals (including interpolated
        /// strings and their holes/format specifiers), and character literals with spaces while
        /// preserving exact string length and newline characters (\r and \n).
        /// </summary>
        public static string SanitizePreserveLength(string source)
        {
            if (string.IsNullOrEmpty(source))
            {
                return source;
            }

            char[] buf = source.ToCharArray();
            int i = 0;
            SanitizeCodeRange(source, buf, ref i, holeDollarCount: 0, outerIsVerbatim: false, outerQuoteCount: 0);
            return new string(buf);
        }

        private static void SanitizeCodeRange(
            string source,
            char[] buf,
            ref int i,
            int holeDollarCount,
            bool outerIsVerbatim,
            int outerQuoteCount)
        {
            int n = source.Length;
            int braceDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;

            while (i < n)
            {
                // 0. Preprocessor directive line: #region, #if, #pragma, etc.
                if (source[i] == '#' && IsPreprocessorLineStart(source, i))
                {
                    while (i < n && source[i] != '\r' && source[i] != '\n')
                    {
                        buf[i++] = ' ';
                    }
                    continue;
                }

                // 1. Line comment: // ...
                if (source[i] == '/' && i + 1 < n && source[i + 1] == '/')
                {
                    while (i < n && source[i] != '\r' && source[i] != '\n')
                    {
                        buf[i++] = ' ';
                    }
                    continue;
                }

                // 2. Block comment: /* ... */
                if (source[i] == '/' && i + 1 < n && source[i + 1] == '*')
                {
                    buf[i++] = ' ';
                    buf[i++] = ' ';
                    while (i < n)
                    {
                        if (source[i] == '*' && i + 1 < n && source[i + 1] == '/')
                        {
                            buf[i++] = ' ';
                            buf[i++] = ' ';
                            break;
                        }
                        MaskCharPreserveNewline(buf, i);
                        i++;
                    }
                    continue;
                }

                // 3. String literals: "...", @"...", $"...", $@"...", @$"...", raw """...""", $"""...""", $$"""..."""
                if (TryGetStringLiteralPrefix(
                    source,
                    i,
                    out int prefixLen,
                    out bool isVerbatim,
                    out int quoteCount,
                    out int dollarCount))
                {
                    ConsumeStringLiteral(source, buf, ref i, prefixLen, isVerbatim, quoteCount, dollarCount);
                    continue;
                }

                // 4. Character literal: 'x' or '\x'
                if (source[i] == '\'')
                {
                    buf[i++] = ' ';
                    while (i < n && source[i] != '\r' && source[i] != '\n')
                    {
                        if (source[i] == '\\' && i + 1 < n && source[i + 1] != '\r' && source[i + 1] != '\n')
                        {
                            buf[i++] = ' ';
                            buf[i++] = ' ';
                            continue;
                        }
                        if (source[i] == '\'')
                        {
                            buf[i++] = ' ';
                            break;
                        }
                        buf[i++] = ' ';
                    }
                    continue;
                }

                // 5. Interpolation hole tracking when scanning inside { ... }
                if (holeDollarCount > 0)
                {
                    // Skip alias-qualified '::' (e.g. global::System.Math) so neither ':' starts a format specifier
                    if (source[i] == ':' && i + 1 < n && source[i + 1] == ':')
                    {
                        buf[i++] = ' ';
                        buf[i++] = ' ';
                        continue;
                    }

                    // Top-level ':' starts interpolation format specifier up to closing hole brace(s)
                    if (source[i] == ':' && braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                    {
                        buf[i++] = ' ';
                        ConsumeInterpolationFormatSpecifier(source, buf, ref i, holeDollarCount, outerIsVerbatim, outerQuoteCount);
                        return;
                    }

                    if (source[i] == '(')
                    {
                        parenDepth++;
                        buf[i++] = ' ';
                        continue;
                    }

                    if (source[i] == ')')
                    {
                        if (parenDepth > 0) parenDepth--;
                        buf[i++] = ' ';
                        continue;
                    }

                    if (source[i] == '[')
                    {
                        bracketDepth++;
                        buf[i++] = ' ';
                        continue;
                    }

                    if (source[i] == ']')
                    {
                        if (bracketDepth > 0) bracketDepth--;
                        buf[i++] = ' ';
                        continue;
                    }

                    if (source[i] == '{')
                    {
                        braceDepth++;
                        buf[i++] = ' ';
                        continue;
                    }

                    if (source[i] == '}')
                    {
                        if (braceDepth == 0)
                        {
                            int closeRun = CountCharRun(source, i, '}');
                            if (closeRun >= holeDollarCount)
                            {
                                for (int k = 0; k < holeDollarCount; k++)
                                {
                                    buf[i++] = ' ';
                                }
                                return;
                            }

                            for (int k = 0; k < closeRun; k++)
                            {
                                buf[i++] = ' ';
                            }
                            continue;
                        }

                        braceDepth--;
                        buf[i++] = ' ';
                        continue;
                    }

                    MaskCharPreserveNewline(buf, i);
                    i++;
                    continue;
                }

                i++;
            }
        }

        private static void ConsumeStringLiteral(
            string source,
            char[] buf,
            ref int i,
            int prefixLen,
            bool isVerbatim,
            int quoteCount,
            int dollarCount)
        {
            int n = source.Length;
            for (int p = 0; p < prefixLen; p++)
            {
                buf[i++] = ' ';
            }

            if (quoteCount >= 3)
            {
                // Raw or interpolated raw string literal: closes on >= quoteCount consecutive '"'
                while (i < n)
                {
                    if (source[i] == '"')
                    {
                        int run = CountCharRun(source, i, '"');
                        for (int q = 0; q < run; q++)
                        {
                            buf[i++] = ' ';
                        }
                        if (run >= quoteCount)
                        {
                            break;
                        }
                        continue;
                    }

                    if (dollarCount > 0 && source[i] == '{')
                    {
                        int openRun = CountCharRun(source, i, '{');
                        for (int b = 0; b < openRun; b++)
                        {
                            buf[i++] = ' ';
                        }
                        if (openRun >= dollarCount)
                        {
                            SanitizeCodeRange(source, buf, ref i, dollarCount, outerIsVerbatim: false, outerQuoteCount: quoteCount);
                        }
                        continue;
                    }

                    MaskCharPreserveNewline(buf, i);
                    i++;
                }
            }
            else if (isVerbatim)
            {
                // Verbatim or interpolated verbatim string literal: "" is escaped quote
                while (i < n)
                {
                    if (source[i] == '"')
                    {
                        if (i + 1 < n && source[i + 1] == '"')
                        {
                            buf[i++] = ' ';
                            buf[i++] = ' ';
                            continue;
                        }
                        buf[i++] = ' ';
                        break;
                    }

                    if (dollarCount > 0)
                    {
                        if ((source[i] == '{' && i + 1 < n && source[i + 1] == '{') ||
                            (source[i] == '}' && i + 1 < n && source[i + 1] == '}'))
                        {
                            buf[i++] = ' ';
                            buf[i++] = ' ';
                            continue;
                        }

                        if (source[i] == '{')
                        {
                            buf[i++] = ' ';
                            SanitizeCodeRange(source, buf, ref i, holeDollarCount: 1, outerIsVerbatim: true, outerQuoteCount: 1);
                            continue;
                        }
                    }

                    MaskCharPreserveNewline(buf, i);
                    i++;
                }
            }
            else
            {
                // Regular or single-line interpolated string literal: \" and \\ escaped
                while (i < n && source[i] != '\r' && source[i] != '\n')
                {
                    if (source[i] == '\\' && i + 1 < n && source[i + 1] != '\r' && source[i + 1] != '\n')
                    {
                        buf[i++] = ' ';
                        buf[i++] = ' ';
                        continue;
                    }

                    if (source[i] == '"')
                    {
                        buf[i++] = ' ';
                        break;
                    }

                    if (dollarCount > 0)
                    {
                        if ((source[i] == '{' && i + 1 < n && source[i + 1] == '{') ||
                            (source[i] == '}' && i + 1 < n && source[i + 1] == '}'))
                        {
                            buf[i++] = ' ';
                            buf[i++] = ' ';
                            continue;
                        }

                        if (source[i] == '{')
                        {
                            buf[i++] = ' ';
                            SanitizeCodeRange(source, buf, ref i, holeDollarCount: 1, outerIsVerbatim: false, outerQuoteCount: 1);
                            continue;
                        }
                    }

                    buf[i++] = ' ';
                }
            }
        }

        private static void ConsumeInterpolationFormatSpecifier(
            string source,
            char[] buf,
            ref int i,
            int dollarCount,
            bool outerIsVerbatim,
            int outerQuoteCount)
        {
            int n = source.Length;

            if (outerQuoteCount >= 3)
            {
                while (i < n)
                {
                    if (source[i] == '}')
                    {
                        int closeRun = CountCharRun(source, i, '}');
                        if (closeRun >= dollarCount)
                        {
                            for (int k = 0; k < dollarCount; k++)
                            {
                                buf[i++] = ' ';
                            }
                            return;
                        }

                        for (int k = 0; k < closeRun; k++)
                        {
                            buf[i++] = ' ';
                        }
                        continue;
                    }

                    if (source[i] == '"')
                    {
                        int qRun = CountCharRun(source, i, '"');
                        if (qRun >= outerQuoteCount)
                        {
                            // Malformed unclosed hole: let outer raw string loop consume closing quotes
                            return;
                        }

                        for (int q = 0; q < qRun; q++)
                        {
                            buf[i++] = ' ';
                        }
                        continue;
                    }

                    MaskCharPreserveNewline(buf, i);
                    i++;
                }
            }
            else if (outerIsVerbatim)
            {
                while (i < n)
                {
                    if (source[i] == '"')
                    {
                        if (i + 1 < n && source[i + 1] == '"')
                        {
                            buf[i++] = ' ';
                            buf[i++] = ' ';
                            continue;
                        }

                        // Malformed unclosed hole: let outer verbatim loop consume closing quote
                        return;
                    }

                    if (source[i] == '}')
                    {
                        buf[i++] = ' ';
                        return;
                    }

                    MaskCharPreserveNewline(buf, i);
                    i++;
                }
            }
            else
            {
                while (i < n && source[i] != '\r' && source[i] != '\n')
                {
                    if (source[i] == '\\' && i + 1 < n && source[i + 1] != '\r' && source[i + 1] != '\n')
                    {
                        buf[i++] = ' ';
                        buf[i++] = ' ';
                        continue;
                    }

                    if (source[i] == '}')
                    {
                        buf[i++] = ' ';
                        return;
                    }

                    if (source[i] == '"')
                    {
                        // Malformed unclosed hole: let outer regular string loop consume closing quote
                        return;
                    }

                    buf[i++] = ' ';
                }
            }
        }

        private static bool IsPreprocessorLineStart(string source, int hashIndex)
        {
            for (int k = hashIndex - 1; k >= 0; k--)
            {
                char ch = source[k];
                if (ch == '\r' || ch == '\n')
                {
                    return true;
                }
                if (!char.IsWhiteSpace(ch) && ch != '\uFEFF')
                {
                    return false;
                }
            }
            return true;
        }

        private static int CountCharRun(string source, int index, char target)
        {
            int count = 0;
            int n = source.Length;
            while (index + count < n && source[index + count] == target)
            {
                count++;
            }
            return count;
        }

        private static void MaskCharPreserveNewline(char[] buf, int index)
        {
            if (buf[index] != '\r' && buf[index] != '\n')
            {
                buf[index] = ' ';
            }
        }

        internal static bool TryGetStringLiteralPrefix(
            string source,
            int index,
            out int prefixLen,
            out bool isVerbatim,
            out int quoteCount,
            out int dollarCount)
        {
            prefixLen = 0;
            isVerbatim = false;
            quoteCount = 0;
            dollarCount = 0;

            int n = source.Length;
            int j = index;
            bool sawAt = false;

            while (j < n && (source[j] == '$' || source[j] == '@'))
            {
                if (source[j] == '@')
                {
                    if (sawAt) break;
                    sawAt = true;
                }
                else
                {
                    dollarCount++;
                }
                j++;
            }

            if (j >= n || source[j] != '"')
            {
                dollarCount = 0;
                return false;
            }

            if (sawAt && dollarCount > 1)
            {
                dollarCount = 0;
                return false;
            }

            int quotes = 0;
            while (j + quotes < n && source[j + quotes] == '"')
            {
                quotes++;
            }

            // Raw or interpolated raw string literals have >= 3 quotes and no '@' prefix.
            if (quotes >= 3 && !sawAt)
            {
                quoteCount = quotes;
                prefixLen = (j - index) + quotes;
                isVerbatim = false;
                return true;
            }

            if (dollarCount > 1)
            {
                dollarCount = 0;
                return false;
            }

            quoteCount = 1;
            isVerbatim = sawAt;
            prefixLen = (j - index) + 1;
            return true;
        }

        public static int FindMatchingBrace(string sanitized, int openBraceIndex)
        {
            if (openBraceIndex < 0 || openBraceIndex >= sanitized.Length || sanitized[openBraceIndex] != '{')
            {
                return -1;
            }

            int depth = 1;
            for (int i = openBraceIndex + 1; i < sanitized.Length; i++)
            {
                if (sanitized[i] == '{') depth++;
                else if (sanitized[i] == '}')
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

        public static int FindMatchingParen(string sanitized, int openParenIndex)
        {
            if (openParenIndex < 0 || openParenIndex >= sanitized.Length || sanitized[openParenIndex] != '(')
            {
                return -1;
            }

            int depth = 1;
            for (int i = openParenIndex + 1; i < sanitized.Length; i++)
            {
                if (sanitized[i] == '(') depth++;
                else if (sanitized[i] == ')')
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

        public static List<(int Start, int EndInclusive)> SplitTopLevelMemberSpans(
            string sanitized,
            int start,
            int endExclusive)
        {
            var spans = new List<(int Start, int EndInclusive)>();
            int parenDepth = 0;
            int braceDepth = 0;
            int bracketDepth = 0;
            int memberStart = start;

            for (int i = start; i < endExclusive; i++)
            {
                char c = sanitized[i];
                if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == '{') braceDepth++;
                else if (c == '}' && braceDepth > 0)
                {
                    braceDepth--;
                    if (braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                    {
                        int k = i + 1;
                        while (k < endExclusive && char.IsWhiteSpace(sanitized[k])) k++;
                        if (k < endExclusive && sanitized[k] == '=')
                        {
                            // Auto-property initializer: e.g. { get; set; } = new();
                            continue;
                        }
                        spans.Add((memberStart, i));
                        memberStart = i + 1;
                    }
                }
                else if (c == ';' && braceDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    spans.Add((memberStart, i));
                    memberStart = i + 1;
                }
            }

            return spans;
        }

        public static int StripLeadingAttributes(string sanitized, int start, int endExclusive)
        {
            int idx = start;
            while (idx < endExclusive)
            {
                while (idx < endExclusive && char.IsWhiteSpace(sanitized[idx])) idx++;
                if (idx >= endExclusive || sanitized[idx] != '[') break;

                int depth = 1;
                idx++;
                while (idx < endExclusive && depth > 0)
                {
                    if (sanitized[idx] == '[') depth++;
                    else if (sanitized[idx] == ']') depth--;
                    idx++;
                }
            }
            return idx;
        }

        public static List<string> ExtractNormalizedParameterTypes(string parameterList, bool hasParameterNames = true)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(parameterList))
            {
                return result;
            }

            string sanitized = SanitizePreserveLength(parameterList);
            var paramSpans = SplitAtTopLevelCommas(sanitized);

            foreach (var (start, length) in paramSpans)
            {
                string origSlice = parameterList.Substring(start, length);
                string sanSlice = sanitized.Substring(start, length);

                // Strip default value '= ...' at top level
                int eqIdx = FindTopLevelEquals(sanSlice);
                if (eqIdx >= 0)
                {
                    origSlice = origSlice.Substring(0, eqIdx);
                    sanSlice = sanSlice.Substring(0, eqIdx);
                }

                int attrEnd = StripLeadingAttributes(sanSlice, 0, sanSlice.Length);
                string clean = origSlice.Substring(attrEnd).Trim();
                if (string.IsNullOrWhiteSpace(clean))
                {
                    continue;
                }

                // Strip parameter modifiers
                clean = Regex.Replace(clean, @"^(?:(?:this|ref|out|in|params|scoped|readonly)\s+)+", "");

                string typePart = clean;
                if (hasParameterNames)
                {
                    var trailingNameMatch = Regex.Match(clean, @"(?<=[\s>\?\)\]])@?[A-Za-z_][A-Za-z0-9_]*\s*$");
                    if (trailingNameMatch.Success)
                    {
                        typePart = clean.Substring(0, trailingNameMatch.Index).Trim();
                    }
                }

                result.Add(NormalizeTypeName(typePart));
            }

            return result;
        }

        public static string NormalizeTypeName(string rawType)
        {
            if (string.IsNullOrWhiteSpace(rawType))
            {
                return string.Empty;
            }

            string tupleStripped = StripTupleElementNames(rawType);

            // Collapse whitespace and nullable annotations
            string t = Regex.Replace(tupleStripped, @"\s+", "");
            t = t.Replace("?", "");
            t = t.Replace("global::", "");

            // Strip namespace prefixes: e.g. System.Threading.CancellationToken -> CancellationToken
            t = Regex.Replace(t, @"\b(?:[A-Za-z_][A-Za-z0-9_]*\.)+([A-Za-z_][A-Za-z0-9_]*)", "$1");

            // Normalize CLR type names to C# keyword aliases
            t = Regex.Replace(t, @"\b[A-Za-z_][A-Za-z0-9_]*\b", match =>
            {
                return BuiltInTypeAliases.TryGetValue(match.Value, out string? alias) ? alias : match.Value;
            });

            return t;
        }

        private static string StripTupleElementNames(string rawType)
        {
            if (rawType.IndexOf('(') < 0)
            {
                return rawType;
            }

            var sb = new StringBuilder(rawType.Length);
            int i = 0;
            while (i < rawType.Length)
            {
                if (rawType[i] == '(')
                {
                    int closeParen = FindMatchingParen(rawType, i);
                    if (closeParen > i)
                    {
                        string inner = rawType.Substring(i + 1, closeParen - i - 1);
                        var elemSpans = SplitAtTopLevelCommas(inner);
                        sb.Append('(');
                        for (int e = 0; e < elemSpans.Count; e++)
                        {
                            if (e > 0) sb.Append(',');
                            string elem = inner.Substring(elemSpans[e].Start, elemSpans[e].Length).Trim();
                            var trailingName = Regex.Match(elem, @"(?<=[\s>\?\)\]])@?[A-Za-z_][A-Za-z0-9_]*\s*$");
                            if (trailingName.Success)
                            {
                                string candidateType = elem.Substring(0, trailingName.Index).Trim();
                                if (candidateType.Length > 0)
                                {
                                    elem = candidateType;
                                }
                            }
                            sb.Append(StripTupleElementNames(elem));
                        }
                        sb.Append(')');
                        i = closeParen + 1;
                        continue;
                    }
                }

                sb.Append(rawType[i]);
                i++;
            }

            return sb.ToString();
        }

        public static string BuildMemberIdentityKey(InterfaceMemberInfo member)
        {
            if (member.IsProperty)
            {
                return $"prop:{member.MemberName.TrimStart('@')}";
            }

            string methodName = NormalizeMethodNameWithArity(member.MemberName);
            var normTypes = ExtractNormalizedParameterTypes(member.ParameterList, hasParameterNames: true);
            return $"method:{methodName}({string.Join(",", normTypes)})";
        }

        internal static string NormalizeMethodNameWithArity(string rawMethodName)
        {
            string trimmed = rawMethodName.Trim();
            int lt = trimmed.IndexOf('<');
            if (lt > 0 && trimmed.EndsWith(">", StringComparison.Ordinal))
            {
                string baseName = trimmed.Substring(0, lt).Trim().TrimStart('@');
                string inner = trimmed.Substring(lt + 1, trimmed.Length - lt - 2);
                int arity = string.IsNullOrWhiteSpace(inner) ? 0 : SplitAtTopLevelCommas(inner).Count;
                return arity > 0 ? $"{baseName}`{arity}" : baseName;
            }

            return trimmed.TrimStart('@');
        }

        private static List<(int Start, int Length)> SplitAtTopLevelCommas(string sanitized)
        {
            var parts = new List<(int Start, int Length)>();
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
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
                else if (c == ',' && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    parts.Add((start, i - start));
                    start = i + 1;
                }
            }

            if (start <= sanitized.Length)
            {
                parts.Add((start, sanitized.Length - start));
            }

            return parts;
        }

        private static int FindTopLevelEquals(string sanitized)
        {
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;

            for (int i = 0; i < sanitized.Length; i++)
            {
                char c = sanitized[i];
                if (c == '<') angleDepth++;
                else if (c == '>' && angleDepth > 0) angleDepth--;
                else if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == '[') bracketDepth++;
                else if (c == ']' && bracketDepth > 0) bracketDepth--;
                else if (c == '=' && angleDepth == 0 && parenDepth == 0 && bracketDepth == 0)
                {
                    // Guard against '=>'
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
    }
}
