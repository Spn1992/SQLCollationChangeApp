using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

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

        public static string SanitizePreserveLength(string source)
        {
            return CSharpLexer.MaskCommentsAndLiterals(source, preserveQuoteDelimiters: false);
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

            string sanitized = CSharpLexer.MaskCommentsAndLiterals(parameterList, preserveQuoteDelimiters: false);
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

            string strippedTuples = rawType.IndexOf('(') >= 0
                ? InterfaceDefinitionResolver.StripTupleElementNames(rawType)
                : rawType;

            // Collapse whitespace and nullable annotations
            string t = Regex.Replace(strippedTuples, @"\s+", "");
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

        public static string BuildMemberIdentityKey(InterfaceMemberInfo member)
        {
            if (member.IsEvent)
            {
                return $"event:{member.MemberName.TrimStart('@')}";
            }

            if (member.IsIndexer)
            {
                var indexerNormTypes = ExtractNormalizedParameterTypes(member.ParameterList, hasParameterNames: true);
                return $"indexer:({string.Join(",", indexerNormTypes)})";
            }

            if (member.IsProperty)
            {
                return $"prop:{member.MemberName.TrimStart('@')}";
            }

            var normTypes = ExtractNormalizedParameterTypes(member.ParameterList, hasParameterNames: true);
            return $"method:{member.MemberName.TrimStart('@')}({string.Join(",", normTypes)})";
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
