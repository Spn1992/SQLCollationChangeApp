using System;
using System.Text.RegularExpressions;

namespace MSBuildDiagnosticPatcher.Parsers
{
    public static partial class AnsiCleaner
    {
        public static readonly Regex AnsiRegex = CreateAnsiRegex();

        [GeneratedRegex(@"\x1B\[[^@-~]*[@-~]")]
        private static partial Regex CreateAnsiRegex();

        public static string Clean(string? input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return string.Empty;
            }

            if (input.IndexOf('\x1B') < 0)
            {
                return input.Trim();
            }

            return AnsiRegex.Replace(input, string.Empty).Trim();
        }
    }
}
