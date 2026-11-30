using System;

namespace MSBuildDiagnosticPatcher.Parsers
{
    public static class AnsiCleaner
    {
        public static string Clean(string? input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return string.Empty;
            }

            int len = input.Length;
            int firstDirty = -1;
            for (int idx = 0; idx < len; idx++)
            {
                if (NeedsStripping(input[idx]))
                {
                    firstDirty = idx;
                    break;
                }
            }

            if (firstDirty < 0)
            {
                return input.Trim();
            }

            Span<char> buffer = len <= 512 ? stackalloc char[len] : new char[len];
            input.AsSpan(0, firstDirty).CopyTo(buffer);

            int writePos = firstDirty;
            int i = firstDirty;
            while (i < len)
            {
                char c = input[i];

                if (c == '\x1B')
                {
                    i++;
                    if (i >= len)
                    {
                        break;
                    }

                    char next = input[i];
                    if (next == '[')
                    {
                        // 7-bit CSI: ESC [
                        i = SkipCsiBody(input, i + 1);
                    }
                    else if (next == ']' || next == 'P' || next == 'X' || next == '^' || next == '_')
                    {
                        // 7-bit OSC (]), DCS (P), SOS (X), PM (^), APC (_)
                        i = SkipControlStringBody(input, i + 1);
                    }
                    else if (next >= '\x21' && next <= '\x2F')
                    {
                        // ECMA-48 nF sequence: ESC + intermediate(s) (0x21..0x2F) + optional final byte (0x30..0x7E)
                        i++;
                        while (i < len && input[i] >= '\x21' && input[i] <= '\x2F')
                        {
                            i++;
                        }

                        if (i < len && input[i] >= '\x30' && input[i] <= '\x7E')
                        {
                            i++;
                        }
                    }
                    else if (next >= '\x30' && next <= '\x7E')
                    {
                        // Two-byte ESC sequence (Fp / Fe / Fs)
                        i++;
                    }

                    // Residual/bare ESC followed by space, C0, DEL, C1, or Unicode: only ESC was consumed.
                    continue;
                }

                if (c < '\x20')
                {
                    if (c == '\t')
                    {
                        buffer[writePos++] = c;
                    }

                    // Strip all C0 controls except horizontal tab (\t)
                    i++;
                    continue;
                }

                if (c < '\x7F')
                {
                    buffer[writePos++] = c;
                    i++;
                    continue;
                }

                if (c <= '\u009F')
                {
                    // Strip DEL (0x7F) and 8-bit C1 controls (0x80..0x9F)
                    i++;
                    if (c == '\u009B')
                    {
                        // 8-bit CSI
                        i = SkipCsiBody(input, i);
                    }
                    else if (c == '\u009D' || c == '\u0090' || c == '\u0098' || c == '\u009E' || c == '\u009F')
                    {
                        // 8-bit OSC (0x9D), DCS (0x90), SOS (0x98), PM (0x9E), APC (0x9F)
                        i = SkipControlStringBody(input, i);
                    }

                    continue;
                }

                buffer[writePos++] = c;
                i++;
            }

            int start = 0;
            while (start < writePos && char.IsWhiteSpace(buffer[start]))
            {
                start++;
            }

            int end = writePos;
            while (end > start && char.IsWhiteSpace(buffer[end - 1]))
            {
                end--;
            }

            return start >= end ? string.Empty : new string(buffer.Slice(start, end - start));
        }

        private static bool NeedsStripping(char c)
        {
            if (c < '\x20')
            {
                return c != '\t';
            }

            return c >= '\x7F' && c <= '\u009F';
        }

        private static int SkipCsiBody(string input, int i)
        {
            int len = input.Length;
            while (i < len)
            {
                char c = input[i];
                if (c >= '\x40' && c <= '\x7E')
                {
                    // Final byte (@ through ~) terminates CSI
                    return i + 1;
                }

                if (c >= '\x20' && c <= '\x3F')
                {
                    // Parameter (0x30..0x3F) or intermediate (0x20..0x2F) byte
                    i++;
                    continue;
                }

                if (c == '\x18' || c == '\x1A')
                {
                    // CAN (0x18) or SUB (0x1A) aborts CSI; consume control byte
                    return i + 1;
                }

                return i;
            }

            return i;
        }

        private static int SkipControlStringBody(string input, int i)
        {
            int len = input.Length;
            while (i < len)
            {
                char c = input[i];
                if (c == '\x07' || c == '\u009C')
                {
                    // BEL (0x07) or 8-bit ST (0x9C)
                    return i + 1;
                }

                if (c == '\x1B')
                {
                    // 7-bit ST (ESC \) terminates control string; any other ESC interrupts it and starts a new sequence
                    return (i + 1 < len && input[i + 1] == '\\') ? i + 2 : i;
                }

                if (c == '\r' || c == '\n')
                {
                    // Stop at end of line without consuming the line break
                    return i;
                }

                if (c == '\x18' || c == '\x1A')
                {
                    // CAN or SUB aborts control string
                    return i + 1;
                }

                i++;
            }

            return i;
        }
    }
}
