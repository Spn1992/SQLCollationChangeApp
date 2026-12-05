using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using MSBuildDiagnosticPatcher.Models;

namespace MSBuildDiagnosticPatcher.Parsers
{
    public class MSBuildLogParser
    {
        private const string FileOriginPattern =
            @"(?<file>(?:[a-zA-Z]:(?=[^\s:*?""<>|\x00-\x1F]))?[^\s:*?""<>|'\x00-\x1F][^:*?""<>|\r\n\x00-\x1F]*?)";

        private const string ProjectSuffixPattern =
            @"(?:\s+\[(?<project>(?:[a-zA-Z]:(?=[^\s:*?""<>|\x00-\x1F]))?(?=[^\s:*?""<>|\x00-\x1F])(?=.*(?:[/\\]|\.[\p{L}\p{N}]))(?:(?>[^:*?""<>|\[\]\r\n\x00-\x1F]+)|(?<pbr>\[)|(?<-pbr>\]))+(?(pbr)(?!))(?<!\[\]\s*))\])?\s*$";

        private static readonly Regex CompilerDiagnosticRegex = new Regex(
            @"^(?>\d+(?::\d+)?>\s*|)" + FileOriginPattern + @"\((?<line>\d+)(?:,(?<col>\d+)(?:,\d+){0,2})?\):\s*(?:(?!fatal\s+error\b)[a-zA-Z][a-zA-Z0-9_\-]*\s+){0,3}(?<severity>fatal error|error|warning|info)\s+(?<code>[A-Za-z]{1,8}\d{3,5}[a-zA-Z]?):\s*(?<message>.*?)" + ProjectSuffixPattern,
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex MSBuildErrorRegex = new Regex(
            @"^(?>\d+(?::\d+)?>\s*|)(?:(?!(?:[a-zA-Z][a-zA-Z0-9_\-]*\s+){0,3}(?:fatal error|error|warning|info|message)\s+[A-Za-z]{1,8}\d{3,5}[a-zA-Z]?\s*:)" + FileOriginPattern + @"\s*:\s*)?(?:(?!fatal\s+error\b)[a-zA-Z][a-zA-Z0-9_\-]*\s+){0,3}(?<severity>fatal error|error|warning|info)\s+(?<code>(?:CS|BC|FS|MSB|NETSDK|NU|MC|CA|SYSLIB|AD|IL|VSTHRD)\d{3,5}[a-zA-Z]?):\s*(?<message>.*?)" + ProjectSuffixPattern,
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public List<CompilerDiagnostic> ParseText(string logContent)
        {
            if (string.IsNullOrWhiteSpace(logContent))
            {
                return new List<CompilerDiagnostic>();
            }

            using var reader = new StringReader(logContent);
            return ParseStream(reader);
        }

        public List<CompilerDiagnostic> ParseStream(TextReader reader)
        {
            if (reader == null)
            {
                throw new ArgumentNullException(nameof(reader));
            }

            return LogStreamParser.Parse(reader, this, testParser: null).Diagnostics;
        }

        internal static (string FilePath, int LineNumber, int ColumnNumber, DiagnosticSeverity Severity, string Code, string Message, string ProjectPath) CreateDiagnosticKey(CompilerDiagnostic diagnostic)
        {
            return (
                NormalizePath(diagnostic.FilePath),
                diagnostic.LineNumber,
                diagnostic.ColumnNumber,
                diagnostic.Severity,
                (diagnostic.Code ?? string.Empty).Trim().ToUpperInvariant(),
                (diagnostic.Message ?? string.Empty).Trim(),
                NormalizePath(diagnostic.ProjectPath));
        }

        private static string NormalizePath(string? path)
        {
            return string.IsNullOrEmpty(path) ? string.Empty : path.Trim().Replace('\\', '/');
        }

        public CompilerDiagnostic? ParseLine(string rawLine)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                return null;
            }

            string cleanLine = AnsiCleaner.Clean(rawLine);
            return ParseCleanedLine(rawLine, cleanLine);
        }

        internal CompilerDiagnostic? ParseCleanedLine(string rawLine, string cleanLine)
        {
            if (cleanLine.Length == 0)
            {
                return null;
            }

            if (cleanLine.Contains("):", StringComparison.Ordinal))
            {
                var match = CompilerDiagnosticRegex.Match(cleanLine);
                if (match.Success)
                {
                    return CreateFromMatch(match, rawLine);
                }
            }

            if (HasMSBuildDiagnosticCode(cleanLine))
            {
                var msbMatch = MSBuildErrorRegex.Match(cleanLine);
                if (msbMatch.Success)
                {
                    return CreateFromMatch(msbMatch, rawLine);
                }
            }

            return null;
        }

        private static bool HasMSBuildDiagnosticCode(string line)
        {
            int searchFrom = 0;
            while (searchFrom < line.Length)
            {
                int codeColon = line.IndexOf(':', searchFrom);
                if (codeColon < 6)
                {
                    if (codeColon < 0)
                    {
                        return false;
                    }
                    searchFrom = codeColon + 1;
                    continue;
                }

                if (IsMSBuildDiagnosticCodeBeforeColon(line, codeColon))
                {
                    return true;
                }

                searchFrom = codeColon + 1;
            }

            return false;
        }

        private static bool IsMSBuildDiagnosticCodeBeforeColon(string line, int codeColon)
        {
            int idx = codeColon - 1;

            // Optional trailing ASCII letter on code (e.g. MSB4018A)
            if (idx >= 0 && IsAsciiLetter(line[idx]))
            {
                idx--;
            }

            // 3 to 5 digits
            int digits = 0;
            while (idx >= 0 && line[idx] >= '0' && line[idx] <= '9')
            {
                digits++;
                idx--;
            }

            if (digits < 3 || digits > 5)
            {
                return false;
            }

            // Prefix letters (CS, BC, FS, NU, MC, CA, MSB, NETSDK, SYSLIB, AD, IL, VSTHRD)
            int prefixEnd = idx + 1;
            while (idx >= 0 && IsAsciiLetter(line[idx]))
            {
                idx--;
            }

            int prefixStart = idx + 1;
            int prefixLen = prefixEnd - prefixStart;
            if (prefixLen < 2 || prefixLen > 6 || idx < 0 || !char.IsWhiteSpace(line[idx]))
            {
                return false;
            }

            ReadOnlySpan<char> prefix = line.AsSpan(prefixStart, prefixLen);
            return prefix.Equals("CS", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("BC", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("FS", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("NU", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("MC", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("CA", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("MSB", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("NETSDK", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("SYSLIB", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("AD", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("IL", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("VSTHRD", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAsciiLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        private static CompilerDiagnostic? CreateFromMatch(Match match, string rawLine)
        {
            string severityStr = match.Groups["severity"].Value.Trim();
            DiagnosticSeverity severity;
            if (severityStr.Equals("warning", StringComparison.OrdinalIgnoreCase))
            {
                severity = DiagnosticSeverity.Warning;
            }
            else if (severityStr.Equals("info", StringComparison.OrdinalIgnoreCase))
            {
                severity = DiagnosticSeverity.Info;
            }
            else if (severityStr.Equals("error", StringComparison.OrdinalIgnoreCase) ||
                     severityStr.Equals("fatal error", StringComparison.OrdinalIgnoreCase))
            {
                severity = DiagnosticSeverity.Error;
            }
            else
            {
                return null;
            }

            int line = int.TryParse(match.Groups["line"].Value, out int l) ? l : 0;
            int col = int.TryParse(match.Groups["col"].Value, out int c) ? c : 0;

            return new CompilerDiagnostic
            {
                FilePath = match.Groups["file"].Value.Trim(),
                LineNumber = line,
                ColumnNumber = col,
                Severity = severity,
                Code = match.Groups["code"].Value.Trim().ToUpperInvariant(),
                Message = match.Groups["message"].Value.Trim(),
                ProjectPath = match.Groups["project"].Value.Trim(),
                RawLine = rawLine
            };
        }
    }
}
