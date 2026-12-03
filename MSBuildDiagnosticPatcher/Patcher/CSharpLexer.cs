using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace MSBuildDiagnosticPatcher.Patcher
{
    public readonly struct ScannedSource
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

    public readonly struct TypeScopeInfo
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

    public static class CSharpLexer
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
            "bool", "byte", "sbyte", "char", "decimal", "double", "float",
            "int", "uint", "long", "ulong", "short", "ushort", "nint", "nuint",
            "object", "string", "dynamic"
        };

        private static readonly Regex SafeNumericLiteralRegex = new Regex(
            @"^[+-]?(?:0[xX][0-9a-fA-F]+(?:_[0-9a-fA-F]+)*(?:[uU][lL]?|[lL][uU]?)?|0[bB][01]+(?:_[01]+)*(?:[uU][lL]?|[lL][uU]?)?|(?:[0-9]+(?:_[0-9]+)*\.[0-9]+(?:_[0-9]+)*|\.[0-9]+(?:_[0-9]+)*)(?:[eE][+-]?[0-9]+(?:_[0-9]+)*)?[fFdDmM]?|[0-9]+(?:_[0-9]+)*[eE][+-]?[0-9]+(?:_[0-9]+)*[fFdDmM]?|[0-9]+(?:_[0-9]+)*(?:[uU][lL]?|[lL][uU]?|[fFdDmM])?)$",
            RegexOptions.Compiled);

        public static bool IsValidIdentifier(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string s = text.Trim();
            if (s.Length == 0)
            {
                return false;
            }

            bool isVerbatim = s[0] == '@';
            string core = isVerbatim ? s.Substring(1) : s;
            if (core.Length == 0)
            {
                return false;
            }

            if (!(char.IsLetter(core[0]) || core[0] == '_'))
            {
                return false;
            }

            for (int i = 1; i < core.Length; i++)
            {
                char c = core[i];
                if (!(char.IsLetterOrDigit(c) || c == '_'))
                {
                    return false;
                }
            }

            if (!isVerbatim && CSharpReservedKeywords.Contains(core))
            {
                return false;
            }

            return true;
        }

        public static bool IsValidMemberName(string? text, bool allowGenericTypeParameters = false)
        {
            if (string.IsNullOrWhiteSpace(text) || !HasStrictlyBalancedTypeDelimiters(text))
            {
                return false;
            }

            string s = text.Trim();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '.' || c == ':' || c == '(' || c == ')' || c == '[' || c == ']' || c == '?')
                {
                    return false;
                }
            }

            int ltIdx = s.IndexOf('<');
            if (ltIdx < 0)
            {
                if (s.IndexOf('>') >= 0 || s.IndexOf(',') >= 0)
                {
                    return false;
                }
                return IsValidIdentifier(s);
            }

            if (!allowGenericTypeParameters)
            {
                return false;
            }

            if (ltIdx == 0 || s[s.Length - 1] != '>' || SkipBalanced(s, ltIdx, s.Length, '<', '>') != s.Length)
            {
                return false;
            }

            string baseName = s.Substring(0, ltIdx).Trim();
            if (!IsValidIdentifier(baseName))
            {
                return false;
            }

            string inner = s.Substring(ltIdx + 1, s.Length - ltIdx - 2);
            if (!TrySplitTopLevelCharStrict(inner, ',', out var typeParams) || typeParams.Count == 0)
            {
                return false;
            }

            foreach (string tp in typeParams)
            {
                if (!IsValidIdentifier(tp))
                {
                    return false;
                }
            }

            return true;
        }

        private const int MaxTypeValidationDepth = 512;

        public static bool IsValidTypeName(string? text, bool allowVoid = false)
        {
            if (string.IsNullOrWhiteSpace(text) || !HasStrictlyBalancedTypeDelimiters(text))
            {
                return false;
            }

            return IsValidTypeNameCore(text, allowVoid, depth: 0);
        }

        private static bool IsValidTypeNameCore(string? text, bool allowVoid, int depth)
        {
            if (depth > MaxTypeValidationDepth || string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string s = text.Trim();
            if (s.Length == 0)
            {
                return false;
            }

            if (s.Equals("void", StringComparison.Ordinal))
            {
                return allowVoid;
            }

            // Strip at most one outer '?' nullability marker
            if (s[s.Length - 1] == '?')
            {
                s = s.Substring(0, s.Length - 1).TrimEnd();
                if (s.Length == 0 || s[s.Length - 1] == '?' || s.Equals("void", StringComparison.Ordinal))
                {
                    return false;
                }
            }

            // Peel trailing array rank specifiers: [], [,], [,,], jagged [][]
            if (s[s.Length - 1] == ']')
            {
                int openBracket = FindMatchingOpenDelimiterBackward(s, s.Length - 1, '[', ']');
                if (openBracket <= 0)
                {
                    return false;
                }

                for (int i = openBracket + 1; i < s.Length - 1; i++)
                {
                    char rc = s[i];
                    if (rc != ',' && rc != ' ' && rc != '\t')
                    {
                        return false;
                    }
                }

                string elementType = s.Substring(0, openBracket).TrimEnd();
                return IsValidTypeNameCore(elementType, allowVoid: false, depth + 1);
            }

            // Value tuple type: (T1, T2) or (T1 Name1, T2 Name2)
            if (s[0] == '(')
            {
                if (s[s.Length - 1] != ')' || SkipBalanced(s, 0, s.Length, '(', ')') != s.Length)
                {
                    return false;
                }

                string inner = s.Substring(1, s.Length - 2);
                if (!TrySplitTopLevelCharStrict(inner, ',', out var tupleElements) || tupleElements.Count < 2)
                {
                    return false;
                }

                foreach (string rawElem in tupleElements)
                {
                    string elem = rawElem.Trim();
                    if (elem.Length == 0)
                    {
                        return false;
                    }

                    if (IsValidTypeNameCore(elem, allowVoid: false, depth + 1))
                    {
                        continue;
                    }

                    if (TrySplitTrailingIdentifier(elem, out string elemType, out string elemName) &&
                        IsValidIdentifier(elemName) &&
                        IsValidTypeNameCore(elemType, allowVoid: false, depth + 1))
                    {
                        continue;
                    }

                    return false;
                }

                return true;
            }

            // Built-in C# primitive / keyword type aliases (only valid when unqualified)
            if (BuiltInTypeKeywords.Contains(s))
            {
                return true;
            }

            // Optional alias:: prefix (e.g., global::System.String)
            int colonIdx = FindTopLevelChar(s, ':');
            if (colonIdx >= 0)
            {
                if (colonIdx == 0 || colonIdx + 2 >= s.Length || s[colonIdx + 1] != ':')
                {
                    return false;
                }

                string alias = s.Substring(0, colonIdx).Trim();
                if (!alias.Equals("global", StringComparison.Ordinal) && !IsValidIdentifier(alias))
                {
                    return false;
                }

                s = s.Substring(colonIdx + 2).TrimStart();
                if (s.Length == 0 || FindTopLevelChar(s, ':') >= 0 || BuiltInTypeKeywords.Contains(s))
                {
                    return false;
                }
            }

            // Qualified segments separated by '.' at top level
            if (!TrySplitTopLevelCharStrict(s, '.', out var segments) || segments.Count == 0)
            {
                return false;
            }

            foreach (string rawSeg in segments)
            {
                string seg = rawSeg.Trim();
                if (seg.Length == 0)
                {
                    return false;
                }

                // Disallow stray top-level parens, brackets, commas, or '?' inside a named segment
                if (FindTopLevelChar(seg, '(') >= 0 ||
                    FindTopLevelChar(seg, '[') >= 0 ||
                    FindTopLevelChar(seg, ',') >= 0 ||
                    FindTopLevelChar(seg, '?') >= 0 ||
                    FindTopLevelChar(seg, ':') >= 0)
                {
                    return false;
                }

                int ltIdx = FindTopLevelChar(seg, '<');
                if (ltIdx < 0)
                {
                    if (!IsValidIdentifier(seg))
                    {
                        return false;
                    }
                }
                else
                {
                    if (ltIdx == 0 || seg[seg.Length - 1] != '>' || SkipBalanced(seg, ltIdx, seg.Length, '<', '>') != seg.Length)
                    {
                        return false;
                    }

                    string baseId = seg.Substring(0, ltIdx).Trim();
                    if (!IsValidIdentifier(baseId))
                    {
                        return false;
                    }

                    string genericInner = seg.Substring(ltIdx + 1, seg.Length - ltIdx - 2);
                    if (!TrySplitTopLevelCharStrict(genericInner, ',', out var genericArgs) || genericArgs.Count == 0)
                    {
                        return false;
                    }

                    foreach (string arg in genericArgs)
                    {
                        if (!IsValidTypeNameCore(arg, allowVoid: false, depth + 1))
                        {
                            return false;
                        }
                    }
                }
            }

            return true;
        }

        public static bool IsValidCs0535ParameterTypeList(string? expectedParamTypes)
        {
            return TryParseCs0535ParameterTypeList(expectedParamTypes, out _);
        }

        public static bool TryParseCs0535ParameterTypeList(
            string? expectedParamTypes,
            out List<(string Modifiers, string TypeName)> parsedParameters)
        {
            parsedParameters = new List<(string Modifiers, string TypeName)>();
            if (string.IsNullOrWhiteSpace(expectedParamTypes))
            {
                return true;
            }

            if (!HasStrictlyBalancedTypeDelimiters(expectedParamTypes))
            {
                return false;
            }

            if (!TrySplitTopLevelCharStrict(expectedParamTypes, ',', out var rawItems) || rawItems.Count == 0)
            {
                return false;
            }

            foreach (string rawItem in rawItems)
            {
                if (!TryParseCs0535ParameterType(rawItem, out string modifiers, out string cleanType))
                {
                    parsedParameters.Clear();
                    return false;
                }
                parsedParameters.Add((modifiers, cleanType));
            }

            return true;
        }

        public static bool TryParseCs0535ParameterType(
            string? rawParamType,
            out string modifiers,
            out string cleanType)
        {
            modifiers = string.Empty;
            cleanType = string.Empty;

            if (string.IsNullOrWhiteSpace(rawParamType) || !HasStrictlyBalancedTypeDelimiters(rawParamType))
            {
                return false;
            }

            string s = rawParamType.Trim();
            if (!TryConsumeParameterModifiers(s, allowThisModifier: false, out modifiers, out string remainder))
            {
                return false;
            }

            if (!IsValidTypeName(remainder, allowVoid: false))
            {
                return false;
            }

            cleanType = CollapseHorizontalSpaces(remainder);
            return true;
        }

        public static bool IsValidDefaultLiteral(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string s = text.Trim();
            if (s.Length == 0 || s.IndexOf('\r') >= 0 || s.IndexOf('\n') >= 0)
            {
                return false;
            }

            if (s.Equals("default", StringComparison.Ordinal) ||
                s.Equals("null", StringComparison.Ordinal) ||
                s.Equals("true", StringComparison.Ordinal) ||
                s.Equals("false", StringComparison.Ordinal))
            {
                return true;
            }

            // default(ValidType)
            if (s.StartsWith("default", StringComparison.Ordinal))
            {
                string afterDefault = s.Substring(7).TrimStart();
                if (afterDefault.Length >= 3 &&
                    afterDefault[0] == '(' &&
                    afterDefault[afterDefault.Length - 1] == ')' &&
                    HasStrictlyBalancedTypeDelimiters(afterDefault) &&
                    SkipBalanced(afterDefault, 0, afterDefault.Length, '(', ')') == afterDefault.Length)
                {
                    string innerType = afterDefault.Substring(1, afterDefault.Length - 2);
                    return IsValidTypeName(innerType, allowVoid: false);
                }
                return false;
            }

            // Numeric literal (int, uint, long, ulong, float, double, decimal, hex, binary)
            if (SafeNumericLiteralRegex.IsMatch(s))
            {
                return true;
            }

            // Single non-interpolated character literal '...'
            if (s[0] == '\'' && s[s.Length - 1] == '\'' && s.Length >= 3)
            {
                return IsSingleClosedCharLiteral(s);
            }

            // Single non-interpolated string literal "..." or @"..." (rejecting $"...", $@"...", raw """...""")
            if (s[0] == '"' && s[s.Length - 1] == '"' && s.Length >= 2)
            {
                if (s.Length >= 3 && s[1] == '"' && s[2] == '"')
                {
                    return false;
                }
                return IsSingleClosedRegularStringLiteral(s);
            }

            if (s.StartsWith("@\"", StringComparison.Ordinal) && s[s.Length - 1] == '"' && s.Length >= 3)
            {
                return IsSingleClosedVerbatimStringLiteral(s);
            }

            return false;
        }

        public static bool IsValidParameterDeclarationList(string? parameterList)
        {
            return TryNormalizeAndValidateParameterDeclarationList(parameterList, out _);
        }

        public static bool TryNormalizeAndValidateParameterDeclarationList(
            string? parameterList,
            out string normalizedParameterList)
        {
            normalizedParameterList = string.Empty;
            if (string.IsNullOrWhiteSpace(parameterList))
            {
                return true;
            }

            // Reject any embedded comments, newlines inside non-verbatim tokens, or unclosed literals
            var scanned = ScanCore(parameterList, preserveQuoteDelimiters: true);
            if (!string.Equals(scanned.Original, scanned.CommentStripped, StringComparison.Ordinal))
            {
                return false;
            }

            string masked = scanned.CommentsAndLiteralsMasked;
            if (!HasBalancedMaskedDelimitersAndNoForbiddenTokens(masked, scanned.LiteralMask))
            {
                return false;
            }

            if (!TrySplitMaskedTopLevelCommasStrict(parameterList, masked, out var rawSegments) || rawSegments.Count == 0)
            {
                return false;
            }

            var normalizedParts = new List<string>(rawSegments.Count);
            bool isFirstParam = true;

            foreach (var (segRaw, segMasked) in rawSegments)
            {
                if (!TryValidateSingleParameterDeclaration(segRaw, segMasked, allowThisModifier: isFirstParam, out string normalizedParam))
                {
                    normalizedParameterList = string.Empty;
                    return false;
                }
                normalizedParts.Add(normalizedParam);
                isFirstParam = false;
            }

            normalizedParameterList = string.Join(", ", normalizedParts);
            return true;
        }

        private static bool TryValidateSingleParameterDeclaration(
            string rawSegment,
            string maskedSegment,
            bool allowThisModifier,
            out string normalizedParam)
        {
            normalizedParam = string.Empty;

            int eqIdx = -1;
            int angle = 0;
            int paren = 0;
            int bracket = 0;

            for (int i = 0; i < maskedSegment.Length; i++)
            {
                char c = maskedSegment[i];
                if (c == '<') angle++;
                else if (c == '>' && angle > 0) angle--;
                else if (c == '(') paren++;
                else if (c == ')' && paren > 0) paren--;
                else if (c == '[') bracket++;
                else if (c == ']' && bracket > 0) bracket--;
                else if (c == '=' && angle == 0 && paren == 0 && bracket == 0)
                {
                    if (eqIdx >= 0)
                    {
                        return false;
                    }

                    // Reject compound operators ==, !=, <=, >=, =>, +=, etc.
                    if (i == 0 || i + 1 >= maskedSegment.Length)
                    {
                        return false;
                    }
                    char prev = maskedSegment[i - 1];
                    char next = maskedSegment[i + 1];
                    if (prev == '=' || prev == '!' || prev == '<' || prev == '>' ||
                        prev == '+' || prev == '-' || prev == '*' || prev == '/' ||
                        prev == '%' || prev == '&' || prev == '|' || prev == '^' || prev == '?' ||
                        next == '=' || next == '>')
                    {
                        return false;
                    }

                    eqIdx = i;
                }
            }

            string declPart = (eqIdx >= 0 ? rawSegment.Substring(0, eqIdx) : rawSegment).Trim();
            string? defaultPart = eqIdx >= 0 ? rawSegment.Substring(eqIdx + 1).Trim() : null;

            if (declPart.Length == 0)
            {
                return false;
            }

            if (defaultPart != null && !IsValidDefaultLiteral(defaultPart))
            {
                return false;
            }

            if (!HasStrictlyBalancedTypeDelimiters(declPart))
            {
                return false;
            }

            if (!TryConsumeParameterModifiers(declPart, allowThisModifier, out string modifiers, out string typeAndName))
            {
                return false;
            }

            if (!TrySplitTrailingIdentifier(typeAndName, out string paramType, out string paramName))
            {
                return false;
            }

            if (!IsValidTypeName(paramType, allowVoid: false) || !IsValidIdentifier(paramName))
            {
                return false;
            }

            string cleanType = CollapseHorizontalSpaces(paramType);
            var sb = new StringBuilder();
            if (modifiers.Length > 0)
            {
                sb.Append(modifiers).Append(' ');
            }
            sb.Append(cleanType).Append(' ').Append(paramName.Trim());
            if (defaultPart != null)
            {
                sb.Append(" = ").Append(defaultPart);
            }

            normalizedParam = sb.ToString();
            return true;
        }

        private static bool TryConsumeParameterModifiers(
            string text,
            bool allowThisModifier,
            out string normalizedModifiers,
            out string remainder)
        {
            normalizedModifiers = string.Empty;
            remainder = text.Trim();

            var mods = new List<string>();
            bool seenThis = false;
            bool seenScoped = false;
            bool seenParams = false;
            bool seenByRef = false;

            int pos = 0;
            while (pos < remainder.Length)
            {
                pos = SkipWhitespace(remainder, pos, remainder.Length);
                if (pos >= remainder.Length)
                {
                    break;
                }

                // Verbatim @identifier is never a modifier keyword
                if (remainder[pos] == '@' || !(char.IsLetter(remainder[pos]) || remainder[pos] == '_'))
                {
                    break;
                }

                int wordEnd = ReadWord(remainder, pos, remainder.Length);
                // A modifier must be followed by whitespace (not '<', '.', '[', '?', '::', or end-of-string)
                if (wordEnd >= remainder.Length || !char.IsWhiteSpace(remainder[wordEnd]))
                {
                    break;
                }

                string word = remainder.Substring(pos, wordEnd - pos);
                if (word.Equals("this", StringComparison.Ordinal))
                {
                    if (!allowThisModifier || seenThis || seenScoped || seenParams || seenByRef)
                    {
                        return false;
                    }
                    seenThis = true;
                    mods.Add("this");
                    pos = wordEnd;
                    continue;
                }

                if (word.Equals("scoped", StringComparison.Ordinal))
                {
                    if (seenScoped || seenParams || seenByRef)
                    {
                        return false;
                    }
                    seenScoped = true;
                    mods.Add("scoped");
                    pos = wordEnd;
                    continue;
                }

                if (word.Equals("params", StringComparison.Ordinal))
                {
                    if (seenParams || seenByRef || seenScoped)
                    {
                        return false;
                    }
                    seenParams = true;
                    mods.Add("params");
                    pos = wordEnd;
                    continue;
                }

                if (word.Equals("ref", StringComparison.Ordinal))
                {
                    if (seenByRef || seenParams)
                    {
                        return false;
                    }
                    seenByRef = true;
                    int nextPos = SkipWhitespace(remainder, wordEnd, remainder.Length);
                    if (nextPos < remainder.Length && remainder[nextPos] != '@' && char.IsLetter(remainder[nextPos]))
                    {
                        int nextEnd = ReadWord(remainder, nextPos, remainder.Length);
                        string nextWord = remainder.Substring(nextPos, nextEnd - nextPos);
                        if (nextWord.Equals("readonly", StringComparison.Ordinal) &&
                            nextEnd < remainder.Length &&
                            char.IsWhiteSpace(remainder[nextEnd]))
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

                if (word.Equals("out", StringComparison.Ordinal) || word.Equals("in", StringComparison.Ordinal))
                {
                    if (seenByRef || seenParams)
                    {
                        return false;
                    }
                    seenByRef = true;
                    mods.Add(word);
                    pos = wordEnd;
                    continue;
                }

                if (word.Equals("readonly", StringComparison.Ordinal))
                {
                    // Standalone 'readonly' without preceding 'ref' is not a valid C# parameter modifier
                    return false;
                }

                break;
            }

            remainder = remainder.Substring(pos).Trim();
            if (remainder.Length == 0)
            {
                return false;
            }

            normalizedModifiers = string.Join(" ", mods);
            return true;
        }

        private static bool HasStrictlyBalancedTypeDelimiters(string text)
        {
            var stack = new Stack<char>();
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '.' || c == ':' ||
                    c == ',' || c == '?' || char.IsWhiteSpace(c))
                {
                    continue;
                }

                switch (c)
                {
                    case '<':
                    case '(':
                    case '[':
                        stack.Push(c);
                        break;
                    case '>':
                        if (stack.Count == 0 || stack.Pop() != '<') return false;
                        break;
                    case ')':
                        if (stack.Count == 0 || stack.Pop() != '(') return false;
                        break;
                    case ']':
                        if (stack.Count == 0 || stack.Pop() != '[') return false;
                        break;
                    default:
                        return false;
                }
            }

            return stack.Count == 0;
        }

        private static bool HasBalancedMaskedDelimitersAndNoForbiddenTokens(string masked, bool[] literalMask)
        {
            var stack = new Stack<char>();
            for (int i = 0; i < masked.Length; i++)
            {
                if (i < literalMask.Length && literalMask[i])
                {
                    continue;
                }

                char c = masked[i];
                switch (c)
                {
                    case '{':
                    case '}':
                    case ';':
                    case '"':
                    case '\'':
                    case '$':
                    case '`':
                    case '\\':
                        return false;
                    case '=':
                        if (i + 1 < masked.Length && masked[i + 1] == '>')
                        {
                            return false;
                        }
                        break;
                    case '<':
                    case '(':
                    case '[':
                        stack.Push(c);
                        break;
                    case '>':
                        if (stack.Count == 0 || stack.Pop() != '<') return false;
                        break;
                    case ')':
                        if (stack.Count == 0 || stack.Pop() != '(') return false;
                        break;
                    case ']':
                        if (stack.Count == 0 || stack.Pop() != '[') return false;
                        break;
                }
            }

            return stack.Count == 0;
        }

        private static bool TrySplitMaskedTopLevelCommasStrict(
            string raw,
            string masked,
            out List<(string Raw, string Masked)> segments)
        {
            segments = new List<(string, string)>();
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
                    string segRaw = raw.Substring(start, i - start).Trim();
                    string segMask = masked.Substring(start, i - start).Trim();
                    if (segRaw.Length == 0)
                    {
                        segments.Clear();
                        return false;
                    }
                    segments.Add((segRaw, segMask));
                    start = i + 1;
                }
            }

            if (angle != 0 || paren != 0 || bracket != 0)
            {
                segments.Clear();
                return false;
            }

            string tailRaw = raw.Substring(start).Trim();
            string tailMask = masked.Substring(start).Trim();
            if (tailRaw.Length == 0)
            {
                segments.Clear();
                return false;
            }

            segments.Add((tailRaw, tailMask));
            return true;
        }

        private static bool TrySplitTopLevelCharStrict(string text, char separator, out List<string> parts)
        {
            parts = new List<string>();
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
                else if (c == separator && angle == 0 && paren == 0 && bracket == 0)
                {
                    string item = text.Substring(start, i - start).Trim();
                    if (item.Length == 0)
                    {
                        parts.Clear();
                        return false;
                    }
                    parts.Add(item);
                    start = i + 1;
                }
            }

            if (angle != 0 || paren != 0 || bracket != 0)
            {
                parts.Clear();
                return false;
            }

            string tail = text.Substring(start).Trim();
            if (tail.Length == 0)
            {
                parts.Clear();
                return false;
            }

            parts.Add(tail);
            return true;
        }

        private static int FindTopLevelChar(string text, char target)
        {
            int angle = 0;
            int paren = 0;
            int bracket = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == target && angle == 0 && paren == 0 && bracket == 0)
                {
                    return i;
                }
                if (c == '<') angle++;
                else if (c == '>' && angle > 0) angle--;
                else if (c == '(') paren++;
                else if (c == ')' && paren > 0) paren--;
                else if (c == '[') bracket++;
                else if (c == ']' && bracket > 0) bracket--;
            }
            return -1;
        }

        private static int FindMatchingOpenDelimiterBackward(string text, int closeIndex, char openChar, char closeChar)
        {
            int depth = 0;
            for (int i = closeIndex; i >= 0; i--)
            {
                if (text[i] == closeChar) depth++;
                else if (text[i] == openChar)
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static bool TrySplitTrailingIdentifier(string text, out string prefixType, out string identifier)
        {
            prefixType = string.Empty;
            identifier = string.Empty;

            string s = text.Trim();
            if (s.Length == 0)
            {
                return false;
            }

            int i = s.Length;
            while (i > 0 && (char.IsLetterOrDigit(s[i - 1]) || s[i - 1] == '_'))
            {
                i--;
            }

            if (i == s.Length)
            {
                return false;
            }

            if (i > 0 && s[i - 1] == '@')
            {
                i--;
            }

            if (i <= 0)
            {
                return false;
            }

            // Require a valid separator between type and identifier (whitespace, '>', ']', ')', or '?')
            char boundary = s[i - 1];
            if (!char.IsWhiteSpace(boundary) && boundary != '>' && boundary != ']' && boundary != ')' && boundary != '?')
            {
                return false;
            }

            prefixType = s.Substring(0, i).Trim();
            identifier = s.Substring(i).Trim();
            return prefixType.Length > 0 && identifier.Length > 0;
        }

        private static string CollapseHorizontalSpaces(string text)
        {
            var sb = new StringBuilder(text.Length);
            bool prevSpace = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c))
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
                    sb.Append(c);
                }
            }
            return sb.ToString().Trim();
        }

        private static bool IsSingleClosedCharLiteral(string s)
        {
            if (s.Length < 3 || s[0] != '\'' || s[s.Length - 1] != '\'')
            {
                return false;
            }

            string inner = s.Substring(1, s.Length - 2);
            if (inner.Length == 1)
            {
                return inner[0] != '\'' && inner[0] != '\\' && inner[0] != '\r' && inner[0] != '\n';
            }

            if (inner[0] != '\\')
            {
                return false;
            }

            if (inner.Length == 2)
            {
                char esc = inner[1];
                return esc == '\'' || esc == '"' || esc == '\\' || esc == '0' ||
                       esc == 'a' || esc == 'b' || esc == 'f' || esc == 'n' ||
                       esc == 'r' || esc == 't' || esc == 'v';
            }

            if (inner[1] == 'x' && inner.Length >= 3 && inner.Length <= 6)
            {
                return AreAllHexDigits(inner, 2, inner.Length);
            }

            if (inner[1] == 'u' && inner.Length == 6)
            {
                return AreAllHexDigits(inner, 2, 6);
            }

            if (inner[1] == 'U' && inner.Length == 10)
            {
                return AreAllHexDigits(inner, 2, 10);
            }

            return false;
        }

        private static bool AreAllHexDigits(string s, int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                char c = s[i];
                bool isHex = (c >= '0' && c <= '9') ||
                             (c >= 'a' && c <= 'f') ||
                             (c >= 'A' && c <= 'F');
                if (!isHex)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsSingleClosedRegularStringLiteral(string s)
        {
            int i = 1;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '\r' || c == '\n')
                {
                    return false;
                }
                if (c == '\\')
                {
                    if (i + 1 >= s.Length)
                    {
                        return false;
                    }
                    i += 2;
                    continue;
                }
                if (c == '"')
                {
                    return i == s.Length - 1;
                }
                i++;
            }
            return false;
        }

        private static bool IsSingleClosedVerbatimStringLiteral(string s)
        {
            int i = 2;
            while (i < s.Length)
            {
                if (s[i] == '"')
                {
                    if (i + 1 < s.Length && s[i + 1] == '"')
                    {
                        i += 2;
                        continue;
                    }
                    return i == s.Length - 1;
                }
                i++;
            }
            return false;
        }

        [ThreadStatic]
        private static int _scanCount;

        internal static int ScanCount => _scanCount;

        internal static void ResetScanCount() => _scanCount = 0;

        public static ScannedSource Scan(string source)
        {
            return Scan(source, preserveQuoteDelimiters: true);
        }

        public static ScannedSource Scan(string source, bool preserveQuoteDelimiters)
        {
            if (string.IsNullOrEmpty(source))
            {
                return new ScannedSource(string.Empty, string.Empty, string.Empty, Array.Empty<bool>());
            }

            _scanCount++;
            return ScanCore(source, preserveQuoteDelimiters);
        }

        private static ScannedSource ScanCore(string source, bool preserveQuoteDelimiters)
        {
            if (string.IsNullOrEmpty(source))
            {
                return new ScannedSource(string.Empty, string.Empty, string.Empty, Array.Empty<bool>());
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
            return ScanCore(source, preserveQuoteDelimiters).CommentsAndLiteralsMasked;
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

            var scanned = ScanCore(text, preserveQuoteDelimiters: true);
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
    }
}
