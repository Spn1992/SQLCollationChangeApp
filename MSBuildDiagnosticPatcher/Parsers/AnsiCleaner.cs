using System;
using System.Text.RegularExpressions;

namespace MSBuildDiagnosticPatcher.Parsers
{
    public static class AnsiCleaner
    {
        public static readonly Regex AnsiRegex = new Regex(
            @"(?:\x1B\[[^@-~]*[@-~]|\x1B\](?:8|9)(?:;(?>[^\x07\x1B\x9C]*))?(?:\x07|\x1B\\|\x9C))",
            RegexOptions.Compiled);

        public static string StripEscapeSequences(string? input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return string.Empty;
            }

            if (input.IndexOf('\x1B') < 0)
            {
                return input;
            }

            return AnsiRegex.Replace(input, string.Empty);
        }

        public static string Clean(string? input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return string.Empty;
            }

            return StripEscapeSequences(input).Trim();
        }
    }
}
