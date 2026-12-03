using System;
using System.Text.RegularExpressions;

namespace MSBuildDiagnosticPatcher.Parsers
{
    public static class AnsiCleaner
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        public static readonly Regex AnsiRegex = new Regex(
            @"\x1B\[[^@-~]*[@-~]",
            RegexOptions.Compiled | RegexOptions.NonBacktracking,
            RegexTimeout);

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

            try
            {
                return AnsiRegex.Replace(input, string.Empty).Trim();
            }
            catch (RegexMatchTimeoutException)
            {
                return input.Trim();
            }
        }
    }
}
