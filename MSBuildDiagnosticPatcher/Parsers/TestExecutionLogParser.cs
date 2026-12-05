using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using MSBuildDiagnosticPatcher.Models;

namespace MSBuildDiagnosticPatcher.Parsers
{
    public class TestExecutionLogParser
    {
        private static readonly MSBuildLogParser SharedDiagnosticParser = new MSBuildLogParser();

        // Matches .NET runtime crashes: "Unhandled exception.", "Unhandled Exception:", "Stack overflow.", "Process terminated."
        private static readonly Regex UnhandledExceptionRegex = new Regex(
            @"^(?:(?:The\s+active\s+test\s+run\s+was\s+aborted\.\s*Reason:\s*)?(?:Testhost\s+process(?:\s+for\s+[^\r\n:]+)?\s+exited\s+with\s+error\s*:\s*|Test\s+host\s+process\s+crashed\s*:\s*))?(?<prefix>Unhandled\s+exception(?:\.|:)|Stack\s+overflow(?:\.|:)|Process\s+terminated(?:\.|:)|Process\s+is\s+terminated\s+due\s+to\s+StackOverflowException\.?)\s*(?<details>.*)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Matches trailing VSTest duration brackets such as [45 ms], [< 1 ms], [1 s], [1 m 23 s]
        private static readonly Regex DurationBracketRegex = new Regex(
            @"\s*\[(?:<\s*)?\d+(?:[.,]\d+)?\s*(?:ms|s|m|h|d)(?:\s+\d+(?:[.,]\d+)?\s*(?:ms|s|m|h|d))*\]$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Matches custom runner pass/skip or banner boundaries
        private static readonly Regex RunnerBoundaryRegex = new Regex(
            @"^(?:(?:\[PASS\]|PASS:|\[SKIP\]|SKIP:)\s+|===\s+.*===$|={5,}$|-{5,}$|Test Run Finished:|Test Suite Summary:|ALL TESTS PASSED|TEST SUITE FAILED|Build (?:FAILED|succeeded)\.|Time Elapsed\s+|\d+\s+(?:Warning|Error)\(s\)$|\[(?:INFO|WARN|WARNING|ERROR|SUCCESS|PATCH|Perf|Verify|Test Failures|Compiler Errors|Generated Candidate Patches)\])",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Matches CLR recursive stack repeat headers and dash dividers inside fatal crash stacks
        private static readonly Regex RepeatStackHeaderRegex = new Regex(
            @"^Repeat\s+\d+\s+times\s*:$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DashDividerRegex = new Regex(
            @"^-{5,}$",
            RegexOptions.Compiled);

        // Matches MSBuild parallel node prefixes (e.g. "  1>" or "  1:7>") on otherwise unindented lines
        private static readonly Regex ParallelNodePrefixRegex = new Regex(
            @"^\s*\d+(?::\d+)?>",
            RegexOptions.Compiled);

        // Matches compiler/MSBuild error/warning lines so top-level diagnostics terminate preceding crash/failure blocks cleanly
        private static readonly Regex CompilerDiagnosticBoundaryRegex = new Regex(
            @"(?:^|:\s*)(?:(?!fatal\s+error\b)[A-Za-z][A-Za-z0-9_\-]*\s+){0,3}(?:fatal error|error|warning)\s+[A-Za-z]{2,8}\d{3,5}[A-Za-z]?\s*:",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Extracts target method from a stack frame line: "at Namespace.Class.Method(..."
        private static readonly Regex StackFrameTargetRegex = new Regex(
            @"^at\s+(?<target>[^\(\s]+)",
            RegexOptions.Compiled);

        // Normalizes compiler-generated async/closure targets such as Namespace.Class.<Method>d__5.MoveNext
        private static readonly Regex GeneratedMemberRegex = new Regex(
            @"^(?<owner>.+?)\.(?:<>c(?:__DisplayClass\d+_\d+)?\.)?<+(?<method>[A-Za-z_][A-Za-z0-9_]*)>",
            RegexOptions.Compiled);

        // Strips leading "System.SomeException: " only when immediately wrapping "Assertion Failed:"
        private static readonly Regex LeadingExceptionBeforeAssertionRegex = new Regex(
            @"^(?:[A-Za-z_][A-Za-z0-9_.]*Exception\s*:\s*)+(?=Assertion\s+Failed\s*:)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        internal const int MaxFailureLookaheadLines = 4096;

        private enum VstestSection
        {
            None,
            ErrorMessage,
            StackTrace,
            Other
        }

        private struct LineLookahead
        {
            private List<(string Raw, string Clean)>? _buffer;
            private int _head;

            public bool TryRead(ref PeekableLineReader reader, out string rawLine, out string cleanLine)
            {
                if (_buffer != null && _head < _buffer.Count)
                {
                    var item = _buffer[_head++];
                    if (_head >= _buffer.Count)
                    {
                        _buffer.Clear();
                        _head = 0;
                    }

                    rawLine = item.Raw;
                    cleanLine = item.Clean;
                    return true;
                }

                return reader.TryRead(out rawLine, out cleanLine);
            }

            public bool TryPeek(ref PeekableLineReader reader, int offset, out string rawLine, out string cleanLine)
            {
                if (offset < 0 || offset >= MaxFailureLookaheadLines)
                {
                    rawLine = string.Empty;
                    cleanLine = string.Empty;
                    return false;
                }

                _buffer ??= new List<(string Raw, string Clean)>();
                if (_head >= MaxFailureLookaheadLines)
                {
                    _buffer.RemoveRange(0, _head);
                    _head = 0;
                }

                while ((_buffer.Count - _head) <= offset)
                {
                    if (!reader.TryRead(out string nextRaw, out string nextClean))
                    {
                        rawLine = string.Empty;
                        cleanLine = string.Empty;
                        return false;
                    }

                    _buffer.Add((nextRaw, nextClean));
                }

                var item = _buffer[_head + offset];
                rawLine = item.Raw;
                cleanLine = item.Clean;
                return true;
            }

            public void ConsumeOne()
            {
                if (_buffer != null && _head < _buffer.Count)
                {
                    _head++;
                    if (_head >= _buffer.Count)
                    {
                        _buffer.Clear();
                        _head = 0;
                    }
                }
            }
        }

        public List<TestFailure> ParseText(string logContent)
        {
            if (string.IsNullOrWhiteSpace(logContent))
            {
                return new List<TestFailure>();
            }

            using var reader = new StringReader(logContent);
            return ParseStream(reader);
        }

        public List<TestFailure> ParseStream(TextReader reader)
        {
            if (reader == null)
            {
                throw new ArgumentNullException(nameof(reader));
            }

            return LogStreamParser.Parse(reader, msbuildParser: null, this).TestFailures;
        }

        internal void ParseFromReader(ref PeekableLineReader lineReader, List<TestFailure> results)
        {
            var cursor = new LineLookahead();
            bool insidePatcherSummaryBanner = false;
            int bannerDividerCount = 0;

            while (cursor.TryRead(ref lineReader, out string rawLine, out string cleanLine))
            {
                if (cleanLine.Length == 0)
                {
                    continue;
                }

                if (cleanLine.Equals("MSBuild Log Diagnostic & Patch Generator Report", StringComparison.Ordinal))
                {
                    insidePatcherSummaryBanner = true;
                    bannerDividerCount = 0;
                    continue;
                }

                if (insidePatcherSummaryBanner)
                {
                    if (cleanLine.StartsWith("==========", StringComparison.Ordinal))
                    {
                        bannerDividerCount++;
                        if (bannerDividerCount >= 2)
                        {
                            insidePatcherSummaryBanner = false;
                        }
                    }
                    continue;
                }

                char firstChar = cleanLine[0];

                // 1. Custom runner pattern: "[FAIL] ..." or "FAIL: ..."
                if ((firstChar == '[' || firstChar == 'F' || firstChar == 'f') &&
                    TryParseCustomRunnerFailHeader(cleanLine, out string fullName, out string details))
                {
                    var (className, methodName) = SplitTestName(fullName);
                    var (message, stackTrace) = CollectExceptionMessageAndStackTrace(
                        ref cursor,
                        ref lineReader,
                        details,
                        isUnhandledCrash: false);

                    results.Add(new TestFailure
                    {
                        TestClass = className,
                        TestMethod = methodName,
                        AssertionFailureMessage = message,
                        StackTrace = stackTrace,
                        RawLine = rawLine
                    });
                    continue;
                }

                // 2. VSTest / dotnet test pattern: "Failed TestClass.TestMethod [12 ms]" or parameterized / [< 1 ms]
                if ((firstChar == 'F' || firstChar == 'f') && TryParseDotnetTestFailedHeader(cleanLine, out string vstestFullName))
                {
                    var failure = ParseDotnetTestFailure(ref cursor, ref lineReader, rawLine, vstestFullName);
                    results.Add(failure);
                    continue;
                }

                // 3. Unhandled .NET runtime crash pattern: "Unhandled exception.", "Stack overflow.", "Process terminated."
                if (firstChar == 'U' || firstChar == 'u' ||
                    firstChar == 'T' || firstChar == 't' ||
                    firstChar == 'S' || firstChar == 's' ||
                    firstChar == 'P' || firstChar == 'p')
                {
                    var crashMatch = UnhandledExceptionRegex.Match(cleanLine);
                    if (crashMatch.Success)
                    {
                        string prefix = crashMatch.Groups["prefix"].Value.Trim();
                        string crashDetails = crashMatch.Groups["details"].Value.Trim();
                        string initialHeader = string.IsNullOrEmpty(crashDetails) ? prefix : $"{prefix} {crashDetails}";

                        var (message, stackTrace) = CollectExceptionMessageAndStackTrace(
                            ref cursor,
                            ref lineReader,
                            initialHeader,
                            isUnhandledCrash: true);
                        var (crashClass, crashMethod) = ResolveCrashOrigin(stackTrace, prefix, crashDetails, message);

                        results.Add(new TestFailure
                        {
                            TestClass = crashClass,
                            TestMethod = crashMethod,
                            AssertionFailureMessage = message,
                            StackTrace = stackTrace,
                            RawLine = rawLine
                        });
                        continue;
                    }
                }

                lineReader.RecordDiagnostic(rawLine, cleanLine);
            }
        }

        private static TestFailure ParseDotnetTestFailure(
            ref LineLookahead cursor,
            ref PeekableLineReader lineReader,
            string rawHeaderLine,
            string fullName)
        {
            var (className, methodName) = SplitTestName(fullName);
            var errorLines = new List<string>();
            var stackLines = new List<string>();
            VstestSection section = VstestSection.None;
            int scannedLines = 0;

            while (scannedLines < MaxFailureLookaheadLines && cursor.TryPeek(ref lineReader, 0, out string lookAheadRaw, out string lookAhead))
            {
                if (IsVstestBlockBoundary(ref cursor, ref lineReader, lookAheadRaw, lookAhead, MaxFailureLookaheadLines - scannedLines))
                {
                    break;
                }

                if (lookAhead.StartsWith("Error Message:", StringComparison.OrdinalIgnoreCase))
                {
                    cursor.ConsumeOne();
                    scannedLines++;
                    section = VstestSection.ErrorMessage;
                    string inlineMsg = lookAhead.Substring("Error Message:".Length).Trim();
                    if (!string.IsNullOrEmpty(inlineMsg))
                    {
                        errorLines.Add(inlineMsg);
                    }
                    continue;
                }

                if (lookAhead.StartsWith("Stack Trace:", StringComparison.OrdinalIgnoreCase))
                {
                    cursor.ConsumeOne();
                    scannedLines++;
                    section = VstestSection.StackTrace;
                    string inlineFrame = lookAhead.Substring("Stack Trace:".Length).Trim();
                    if (!string.IsNullOrEmpty(inlineFrame))
                    {
                        stackLines.Add(inlineFrame);
                    }
                    continue;
                }

                if (lookAhead.StartsWith("Standard Output Messages:", StringComparison.OrdinalIgnoreCase) ||
                    lookAhead.StartsWith("Standard Error Messages:", StringComparison.OrdinalIgnoreCase))
                {
                    cursor.ConsumeOne();
                    scannedLines++;
                    section = VstestSection.Other;
                    continue;
                }

                if (section == VstestSection.ErrorMessage)
                {
                    cursor.ConsumeOne();
                    scannedLines++;
                    errorLines.Add(lookAhead);
                    continue;
                }

                if (section == VstestSection.StackTrace)
                {
                    if (string.IsNullOrWhiteSpace(lookAhead))
                    {
                        cursor.ConsumeOne();
                        scannedLines++;
                        continue;
                    }

                    if (IsStackFrameOrBoundaryLine(lookAhead) || IsInnerExceptionHeader(lookAhead))
                    {
                        cursor.ConsumeOne();
                        scannedLines++;
                        stackLines.Add(lookAhead);
                        continue;
                    }

                    break;
                }

                cursor.ConsumeOne();
                scannedLines++;
            }

            TrimBlankEdges(errorLines);
            string errorMessage = string.Join("\n", errorLines);
            string stackTrace = string.Join("\n", stackLines);

            return new TestFailure
            {
                TestClass = className,
                TestMethod = methodName,
                AssertionFailureMessage = string.IsNullOrWhiteSpace(errorMessage) ? "Test execution failed." : errorMessage,
                StackTrace = stackTrace,
                RawLine = rawHeaderLine
            };
        }

        private static (string Message, string StackTrace) CollectExceptionMessageAndStackTrace(
            ref LineLookahead cursor,
            ref PeekableLineReader lineReader,
            string initialDetails,
            bool isUnhandledCrash)
        {
            var messageLines = new List<string>();
            var stackLines = new List<string>();

            // Single-pass scan up to MaxFailureLookaheadLines before any true boundary,
            // tracking the last confirmed stack frame, inner exception header, or continuation line.
            int offset = 0;
            int lastConfirmedOffset = -1;
            int firstPendingTopLevelDiagOffset = -1;
            bool inMessagePhase = true;
            bool inCrashRepeatBlock = false;
            bool sawBlankGap = false;
            bool hasInitialDetails = !string.IsNullOrWhiteSpace(initialDetails);

            while (offset < MaxFailureLookaheadLines && cursor.TryPeek(ref lineReader, offset, out string peekRaw, out string peekClean))
            {
                if (string.IsNullOrEmpty(peekClean))
                {
                    sawBlankGap = true;
                    offset++;
                    continue;
                }

                if (IsInnerExceptionHeader(peekClean))
                {
                    firstPendingTopLevelDiagOffset = -1;
                    inMessagePhase = true;
                    lastConfirmedOffset = offset;
                    offset++;
                    continue;
                }

                if (IsStackFrameOrBoundaryLine(peekClean))
                {
                    firstPendingTopLevelDiagOffset = -1;
                    inMessagePhase = false;
                    lastConfirmedOffset = offset;
                    offset++;
                    continue;
                }

                if (isUnhandledCrash)
                {
                    if (RepeatStackHeaderRegex.IsMatch(peekClean))
                    {
                        firstPendingTopLevelDiagOffset = -1;
                        inMessagePhase = false;
                        inCrashRepeatBlock = true;
                        lastConfirmedOffset = offset;
                        offset++;
                        continue;
                    }

                    if (DashDividerRegex.IsMatch(peekClean))
                    {
                        if (inCrashRepeatBlock && firstPendingTopLevelDiagOffset < 0)
                        {
                            inMessagePhase = false;
                            lastConfirmedOffset = offset;
                        }
                        offset++;
                        continue;
                    }
                }

                if (IsNonDiagnosticBoundary(peekClean, isUnhandledCrash))
                {
                    break;
                }

                if (IsTopLevelCompilerDiagnosticCandidate(peekRaw, peekClean))
                {
                    if (firstPendingTopLevelDiagOffset < 0)
                    {
                        firstPendingTopLevelDiagOffset = offset;
                    }
                    offset++;
                    continue;
                }

                if (firstPendingTopLevelDiagOffset < 0)
                {
                    if (LooksLikeAssertionContinuation(peekClean) ||
                        (inMessagePhase && (isUnhandledCrash || (!hasInitialDetails && !sawBlankGap))))
                    {
                        lastConfirmedOffset = offset;
                    }
                }

                offset++;
            }

            if (firstPendingTopLevelDiagOffset >= 0 && lastConfirmedOffset >= firstPendingTopLevelDiagOffset)
            {
                lastConfirmedOffset = firstPendingTopLevelDiagOffset - 1;
            }

            if (hasInitialDetails)
            {
                string normalizedFirst = isUnhandledCrash
                    ? initialDetails.Trim()
                    : NormalizeFirstFailureLine(initialDetails);
                messageLines.Add(normalizedFirst);
            }

            bool inMessageSection = true;
            int consumeCount = lastConfirmedOffset + 1;
            for (int consumed = 0; consumed < consumeCount && cursor.TryPeek(ref lineReader, 0, out _, out string clean); consumed++)
            {
                cursor.ConsumeOne();

                if (string.IsNullOrEmpty(clean))
                {
                    if (inMessageSection && messageLines.Count > 0)
                    {
                        messageLines.Add(string.Empty);
                    }
                    continue;
                }

                if (IsInnerExceptionHeader(clean))
                {
                    messageLines.Add(clean);
                    if (stackLines.Count > 0)
                    {
                        stackLines.Add(clean);
                    }
                    inMessageSection = true;
                    continue;
                }

                if (IsStackFrameOrBoundaryLine(clean) ||
                    (isUnhandledCrash && (RepeatStackHeaderRegex.IsMatch(clean) || DashDividerRegex.IsMatch(clean))))
                {
                    inMessageSection = false;
                    stackLines.Add(clean);
                    continue;
                }

                messageLines.Add(clean);
                if (!inMessageSection && stackLines.Count > 0)
                {
                    stackLines.Add(clean);
                }
            }

            TrimBlankEdges(messageLines);

            string finalMessage = messageLines.Count > 0
                ? string.Join("\n", messageLines)
                : (isUnhandledCrash ? "Unhandled runtime exception." : "Assertion failed or unhandled exception.");

            return (finalMessage, string.Join("\n", stackLines));
        }

        private static bool LooksLikeAssertionContinuation(string cleanLine)
        {
            return cleanLine.StartsWith("Expected:", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("Actual:", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("But was:", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("Assert.", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("Assertion ", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("Message:", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("Difference:", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsStackFrameOrBoundaryLine(string cleanLine)
        {
            return cleanLine.StartsWith("at ", StringComparison.Ordinal) ||
                   cleanLine.StartsWith("--- End of ", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("----- Inner Stack Trace", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine == "<---";
        }

        private static bool IsInnerExceptionHeader(string cleanLine)
        {
            return cleanLine.StartsWith("--->", StringComparison.Ordinal) ||
                   cleanLine.StartsWith("---- ", StringComparison.Ordinal);
        }

        private static bool IsNewLogEntryOrBoundary(string rawLine, string cleanLine, bool isUnhandledCrash = false)
        {
            if (string.IsNullOrEmpty(cleanLine))
            {
                return false;
            }

            if (IsStackFrameOrBoundaryLine(cleanLine) || IsInnerExceptionHeader(cleanLine))
            {
                return false;
            }

            if (isUnhandledCrash && (RepeatStackHeaderRegex.IsMatch(cleanLine) || DashDividerRegex.IsMatch(cleanLine)))
            {
                return false;
            }

            return IsNonDiagnosticBoundary(cleanLine, isUnhandledCrash) ||
                   IsTopLevelCompilerDiagnosticCandidate(rawLine, cleanLine);
        }

        private static bool IsNonDiagnosticBoundary(string cleanLine, bool isUnhandledCrash)
        {
            if (isUnhandledCrash && DashDividerRegex.IsMatch(cleanLine))
            {
                return false;
            }

            return RunnerBoundaryRegex.IsMatch(cleanLine) ||
                   TryParseCustomRunnerFailHeader(cleanLine, out _, out _) ||
                   UnhandledExceptionRegex.IsMatch(cleanLine) ||
                   TryParseDotnetTestFailedHeader(cleanLine, out _) ||
                   IsVstestSummaryOrOutcomeLine(cleanLine) ||
                   cleanLine.Equals("MSBuild Log Diagnostic & Patch Generator Report", StringComparison.Ordinal);
        }

        private static bool IsVstestBlockBoundary(
            ref LineLookahead cursor,
            ref PeekableLineReader lineReader,
            string rawLine,
            string cleanLine,
            int remainingLookahead)
        {
            if (string.IsNullOrEmpty(cleanLine))
            {
                return false;
            }

            if (IsNonDiagnosticBoundary(cleanLine, isUnhandledCrash: false))
            {
                return true;
            }

            if (!IsTopLevelCompilerDiagnosticCandidate(rawLine, cleanLine))
            {
                return false;
            }

            // Ignore unindented diagnostic lines inside a VSTest failure block when followed by stack frames or VSTest subsections
            for (int k = 1; k < remainingLookahead && cursor.TryPeek(ref lineReader, k, out _, out string futureClean); k++)
            {
                if (string.IsNullOrEmpty(futureClean))
                {
                    continue;
                }

                if (futureClean.StartsWith("Stack Trace:", StringComparison.OrdinalIgnoreCase) ||
                    futureClean.StartsWith("Standard Output Messages:", StringComparison.OrdinalIgnoreCase) ||
                    futureClean.StartsWith("Standard Error Messages:", StringComparison.OrdinalIgnoreCase) ||
                    IsStackFrameOrBoundaryLine(futureClean) ||
                    IsInnerExceptionHeader(futureClean))
                {
                    return false;
                }

                if (IsNonDiagnosticBoundary(futureClean, isUnhandledCrash: false))
                {
                    break;
                }
            }

            return true;
        }

        private static bool IsTopLevelCompilerDiagnosticCandidate(string rawLine, string cleanLine)
        {
            if (string.IsNullOrEmpty(cleanLine))
            {
                return false;
            }

            char first = cleanLine[0];
            if (first == '"' || first == '\'' || first == '`' || first == '>')
            {
                return false;
            }

            if (LooksLikeAssertionContinuation(cleanLine))
            {
                return false;
            }

            string untrimmedClean = AnsiCleaner.StripEscapeSequences(rawLine);
            if (untrimmedClean.Length > 0 &&
                char.IsWhiteSpace(untrimmedClean[0]) &&
                !ParallelNodePrefixRegex.IsMatch(untrimmedClean))
            {
                return false;
            }

            if (!CompilerDiagnosticBoundaryRegex.IsMatch(cleanLine))
            {
                return false;
            }

            return SharedDiagnosticParser.ParseCleanedLine(rawLine, cleanLine) != null;
        }

        private static bool TryParseCustomRunnerFailHeader(string cleanLine, out string fullTestName, out string details)
        {
            fullTestName = string.Empty;
            details = string.Empty;

            int idx;
            if (cleanLine.StartsWith("[FAIL]", StringComparison.OrdinalIgnoreCase))
            {
                idx = 6;
            }
            else if (cleanLine.StartsWith("FAIL:", StringComparison.OrdinalIgnoreCase))
            {
                idx = 5;
            }
            else
            {
                return false;
            }

            if (idx >= cleanLine.Length || !char.IsWhiteSpace(cleanLine[idx]))
            {
                return false;
            }

            while (idx < cleanLine.Length && char.IsWhiteSpace(cleanLine[idx]))
            {
                idx++;
            }

            if (idx >= cleanLine.Length)
            {
                return false;
            }

            char startChar = cleanLine[idx];
            if (!char.IsLetter(startChar) && startChar != '_')
            {
                return false;
            }

            int nameStart = idx;
            int nameEnd = -1;
            int angleDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            char quoteChar = '\0';
            bool seenParenGroup = false;

            int p = nameStart;
            while (p < cleanLine.Length)
            {
                char c = cleanLine[p];

                if (quoteChar != '\0')
                {
                    if (c == '\\' && p + 1 < cleanLine.Length)
                    {
                        p += 2;
                        continue;
                    }

                    if (c == quoteChar)
                    {
                        quoteChar = '\0';
                    }

                    p++;
                    continue;
                }

                if (parenDepth > 0)
                {
                    if (c == '"' || c == '\'')
                    {
                        quoteChar = c;
                    }
                    else if (c == '(')
                    {
                        parenDepth++;
                    }
                    else if (c == ')')
                    {
                        parenDepth--;
                    }
                    else if (c == '[')
                    {
                        bracketDepth++;
                    }
                    else if (c == ']' && bracketDepth > 0)
                    {
                        bracketDepth--;
                    }

                    p++;
                    continue;
                }

                if (angleDepth > 0)
                {
                    if (c == '"' || c == '\'')
                    {
                        quoteChar = c;
                    }
                    else if (c == '<')
                    {
                        angleDepth++;
                    }
                    else if (c == '>')
                    {
                        angleDepth--;
                    }
                    else if (c == '(')
                    {
                        parenDepth++;
                    }
                    else if (c == '[')
                    {
                        bracketDepth++;
                    }
                    else if (c == ']')
                    {
                        if (bracketDepth == 0)
                        {
                            return false;
                        }
                        bracketDepth--;
                    }

                    p++;
                    continue;
                }

                if (char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '+' || c == '`')
                {
                    p++;
                    continue;
                }

                if (c == '<')
                {
                    angleDepth = 1;
                    p++;
                    continue;
                }

                if (c == '(')
                {
                    parenDepth = 1;
                    seenParenGroup = true;
                    p++;
                    continue;
                }

                if (char.IsWhiteSpace(c))
                {
                    int wsEnd = p;
                    while (wsEnd < cleanLine.Length && char.IsWhiteSpace(cleanLine[wsEnd]))
                    {
                        wsEnd++;
                    }

                    if (wsEnd < cleanLine.Length && cleanLine[wsEnd] == '(' && !seenParenGroup)
                    {
                        parenDepth = 1;
                        seenParenGroup = true;
                        p = wsEnd + 1;
                        continue;
                    }

                    nameEnd = p;
                    p = wsEnd;
                    break;
                }

                if (c == '-' || c == ':')
                {
                    nameEnd = p;
                    break;
                }

                return false;
            }

            if (quoteChar != '\0' || parenDepth != 0 || angleDepth != 0 || bracketDepth != 0)
            {
                return false;
            }

            if (nameEnd < 0)
            {
                nameEnd = cleanLine.Length;
            }

            string candidateName = cleanLine.Substring(nameStart, nameEnd - nameStart).Trim();
            if (candidateName.Length == 0 || candidateName[candidateName.Length - 1] == '.')
            {
                return false;
            }

            if (p >= cleanLine.Length)
            {
                fullTestName = candidateName;
                return true;
            }

            if (cleanLine[p] == '-' || cleanLine[p] == ':')
            {
                fullTestName = candidateName;
                details = cleanLine.Substring(p + 1).Trim();
                return true;
            }

            return false;
        }

        private static bool IsVstestSummaryOrOutcomeLine(string cleanLine)
        {
            return cleanLine.StartsWith("Passed ", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("Skipped ", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("Total tests:", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("Failed!", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("Passed!", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("Test Run Failed.", StringComparison.OrdinalIgnoreCase) ||
                   cleanLine.StartsWith("Test Run Successful.", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryParseDotnetTestFailedHeader(string cleanLine, out string fullTestName)
        {
            fullTestName = string.Empty;
            if (!cleanLine.StartsWith("Failed ", StringComparison.OrdinalIgnoreCase) || cleanLine.Length <= 7)
            {
                return false;
            }

            string rest = cleanLine.Substring(7).Trim();
            if (rest.Length == 0)
            {
                return false;
            }

            bool hasDuration = false;
            if (rest.EndsWith("]", StringComparison.Ordinal))
            {
                var durMatch = DurationBracketRegex.Match(rest);
                if (durMatch.Success)
                {
                    hasDuration = true;
                    rest = rest.Substring(0, durMatch.Index).TrimEnd();
                }
            }

            if (rest.Length == 0)
            {
                return false;
            }

            int openParen = FindFirstTopLevelParen(rest);
            if (openParen > 0)
            {
                if (!rest.EndsWith(")", StringComparison.Ordinal))
                {
                    return false;
                }

                string identifierPart = rest.Substring(0, openParen).TrimEnd();
                if (!IsValidTestIdentifier(identifierPart))
                {
                    return false;
                }

                fullTestName = rest;
                return true;
            }

            if (openParen < 0 && IsValidTestIdentifier(rest) && (rest.Contains('.') || hasDuration))
            {
                fullTestName = rest;
                return true;
            }

            return false;
        }

        private static int FindFirstTopLevelParen(string text)
        {
            int genericDepth = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '<')
                {
                    genericDepth++;
                }
                else if (c == '>' && genericDepth > 0)
                {
                    genericDepth--;
                }
                else if (c == '(' && genericDepth == 0)
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool IsValidTestIdentifier(string identifier)
        {
            if (string.IsNullOrEmpty(identifier))
            {
                return false;
            }

            char first = identifier[0];
            if (!char.IsLetter(first) && first != '_')
            {
                return false;
            }

            if (identifier[identifier.Length - 1] == '.')
            {
                return false;
            }

            int genericDepth = 0;
            for (int i = 0; i < identifier.Length; i++)
            {
                char c = identifier[i];
                if (c == '<')
                {
                    genericDepth++;
                }
                else if (c == '>')
                {
                    genericDepth--;
                    if (genericDepth < 0)
                    {
                        return false;
                    }
                }
                else if (genericDepth == 0)
                {
                    if (!(char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '+' || c == '`'))
                    {
                        return false;
                    }
                }
            }

            return genericDepth == 0;
        }

        private static (string ClassName, string MethodName) SplitTestName(string fullName)
        {
            if (string.IsNullOrWhiteSpace(fullName))
            {
                return (string.Empty, string.Empty);
            }

            int genericDepth = 0;
            int parenDepth = 0;
            int bracketDepth = 0;
            char quoteChar = '\0';
            int splitDot = -1;

            for (int i = 0; i < fullName.Length; i++)
            {
                char c = fullName[i];

                if (quoteChar != '\0')
                {
                    if (c == '\\' && i + 1 < fullName.Length)
                    {
                        i++;
                        continue;
                    }

                    if (c == quoteChar)
                    {
                        quoteChar = '\0';
                    }

                    continue;
                }

                if (parenDepth > 0)
                {
                    if (c == '"' || c == '\'')
                    {
                        quoteChar = c;
                    }
                    else if (c == '(')
                    {
                        parenDepth++;
                    }
                    else if (c == ')')
                    {
                        parenDepth--;
                    }

                    continue;
                }

                if (angleDepthOrBracket(c, ref genericDepth, ref parenDepth, ref bracketDepth, ref quoteChar))
                {
                    continue;
                }

                if (c == '(')
                {
                    parenDepth = 1;
                }
                else if (c == '.' && genericDepth == 0 && bracketDepth == 0)
                {
                    splitDot = i;
                }
            }

            if (splitDot > 0 && splitDot < fullName.Length - 1)
            {
                return (fullName.Substring(0, splitDot).Trim(), fullName.Substring(splitDot + 1).Trim());
            }

            return (fullName.Trim(), string.Empty);

            static bool angleDepthOrBracket(
                char ch,
                ref int genDepth,
                ref int parDepth,
                ref int brkDepth,
                ref char qChar)
            {
                if (genDepth > 0)
                {
                    if (ch == '"' || ch == '\'')
                    {
                        qChar = ch;
                    }
                    else if (ch == '<')
                    {
                        genDepth++;
                    }
                    else if (ch == '>')
                    {
                        genDepth--;
                    }
                    else if (ch == '(')
                    {
                        parDepth++;
                    }
                    else if (ch == '[')
                    {
                        brkDepth++;
                    }
                    else if (ch == ']' && brkDepth > 0)
                    {
                        brkDepth--;
                    }
                    return true;
                }

                if (ch == '<')
                {
                    genDepth = 1;
                    return true;
                }

                if (ch == '[')
                {
                    brkDepth++;
                    return true;
                }

                if (ch == ']' && brkDepth > 0)
                {
                    brkDepth--;
                    return true;
                }

                return false;
            }
        }

        private static string NormalizeFirstFailureLine(string rawDetails)
        {
            if (string.IsNullOrWhiteSpace(rawDetails))
            {
                return string.Empty;
            }

            string trimmed = rawDetails.Trim();
            string stripped = LeadingExceptionBeforeAssertionRegex.Replace(trimmed, string.Empty);
            return stripped.Trim();
        }

        private static (string ClassName, string MethodName) ResolveCrashOrigin(
            string stackTrace,
            string crashPrefix,
            string headerDetails,
            string fullMessage)
        {
            if (!string.IsNullOrWhiteSpace(stackTrace))
            {
                (string ClassName, string MethodName)? fallbackFrame = null;
                var stackLines = stackTrace.Split('\n');

                foreach (string line in stackLines)
                {
                    var match = StackFrameTargetRegex.Match(line.Trim());
                    if (!match.Success)
                    {
                        continue;
                    }

                    string rawTarget = match.Groups["target"].Value.Trim();
                    var parsed = ParseStackFrameTarget(rawTarget);
                    if (string.IsNullOrWhiteSpace(parsed.ClassName))
                    {
                        continue;
                    }

                    fallbackFrame ??= parsed;

                    bool isFrameworkFrame =
                        parsed.ClassName.StartsWith("System.", StringComparison.Ordinal) ||
                        parsed.ClassName.Equals("System", StringComparison.Ordinal) ||
                        parsed.ClassName.StartsWith("Microsoft.", StringComparison.Ordinal) ||
                        parsed.ClassName.EndsWith(".SynchronousSynchronizationContext", StringComparison.Ordinal);

                    if (!isFrameworkFrame)
                    {
                        return parsed;
                    }
                }

                if (fallbackFrame.HasValue)
                {
                    return fallbackFrame.Value;
                }
            }

            string exceptionType = ExtractLeadingExceptionType(headerDetails);
            if (string.IsNullOrEmpty(exceptionType) && !string.IsNullOrWhiteSpace(fullMessage))
            {
                int newlineIdx = fullMessage.IndexOf('\n');
                if (newlineIdx >= 0 && newlineIdx + 1 < fullMessage.Length)
                {
                    string secondLine = fullMessage.Substring(newlineIdx + 1).Split('\n')[0].Trim();
                    exceptionType = ExtractLeadingExceptionType(secondLine);
                }
            }

            if (crashPrefix.StartsWith("Stack overflow", StringComparison.OrdinalIgnoreCase) ||
                crashPrefix.Contains("StackOverflowException", StringComparison.OrdinalIgnoreCase))
            {
                return ("StackOverflow", string.IsNullOrEmpty(exceptionType) ? "StackOverflowException" : exceptionType);
            }

            if (crashPrefix.StartsWith("Process terminated", StringComparison.OrdinalIgnoreCase))
            {
                string fallbackMethod = !string.IsNullOrEmpty(exceptionType)
                    ? exceptionType
                    : (headerDetails.StartsWith("Assertion failed", StringComparison.OrdinalIgnoreCase)
                        ? "AssertionFailed"
                        : "FailFast");
                return ("ProcessTerminated", fallbackMethod);
            }

            return ("UnhandledException", string.IsNullOrEmpty(exceptionType) ? "ProcessCrash" : exceptionType);
        }

        private static (string ClassName, string MethodName) ParseStackFrameTarget(string target)
        {
            var generatedMatch = GeneratedMemberRegex.Match(target);
            if (generatedMatch.Success)
            {
                return (generatedMatch.Groups["owner"].Value, generatedMatch.Groups["method"].Value);
            }

            return SplitTestName(target);
        }

        private static string ExtractLeadingExceptionType(string details)
        {
            if (string.IsNullOrWhiteSpace(details))
            {
                return string.Empty;
            }

            int colonIdx = details.IndexOf(':');
            string candidate = (colonIdx > 0 ? details.Substring(0, colonIdx) : details).Trim().TrimEnd('.');
            if (candidate.Length > 0 && !candidate.Contains(' '))
            {
                return candidate;
            }

            return string.Empty;
        }

        private static void TrimBlankEdges(List<string> lines)
        {
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0]))
            {
                lines.RemoveAt(0);
            }

            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[lines.Count - 1]))
            {
                lines.RemoveAt(lines.Count - 1);
            }
        }
    }
}
