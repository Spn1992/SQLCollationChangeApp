using System;
using System.Collections.Generic;
using System.IO;
using MSBuildDiagnosticPatcher.Models;

namespace MSBuildDiagnosticPatcher.Parsers
{
    internal struct PeekableLineReader
    {
        private readonly TextReader _reader;
        private readonly MSBuildLogParser? _msbuildParser;
        private readonly List<CompilerDiagnostic>? _diagnostics;
        private readonly HashSet<(string FilePath, int LineNumber, int ColumnNumber, DiagnosticSeverity Severity, string Code, string Message, string ProjectPath)>? _seenDiagnosticKeys;

        public PeekableLineReader(
            TextReader reader,
            MSBuildLogParser? msbuildParser = null,
            List<CompilerDiagnostic>? diagnostics = null,
            HashSet<(string FilePath, int LineNumber, int ColumnNumber, DiagnosticSeverity Severity, string Code, string Message, string ProjectPath)>? seenDiagnosticKeys = null)
        {
            _reader = reader;
            _msbuildParser = msbuildParser;
            _diagnostics = diagnostics;
            _seenDiagnosticKeys = seenDiagnosticKeys ?? ((msbuildParser != null && diagnostics != null)
                ? new HashSet<(string FilePath, int LineNumber, int ColumnNumber, DiagnosticSeverity Severity, string Code, string Message, string ProjectPath)>()
                : null);
        }

        public bool TryRead(out string rawLine, out string cleanLine)
        {
            return ReadNextFromUnderlying(out rawLine, out cleanLine);
        }

        private bool ReadNextFromUnderlying(out string rawLine, out string cleanLine)
        {
            string? line = _reader.ReadLine();
            if (line == null)
            {
                rawLine = string.Empty;
                cleanLine = string.Empty;
                return false;
            }

            rawLine = line;
            cleanLine = AnsiCleaner.Clean(line);
            return true;
        }

        public void RecordDiagnostic(string rawLine, string cleanLine)
        {
            if (_msbuildParser != null && _diagnostics != null && _seenDiagnosticKeys != null && cleanLine.Length > 0)
            {
                var diag = _msbuildParser.ParseCleanedLine(rawLine, cleanLine);
                if (diag != null && _seenDiagnosticKeys.Add(MSBuildLogParser.CreateDiagnosticKey(diag)))
                {
                    _diagnostics.Add(diag);
                }
            }
        }
    }

    public static class LogStreamParser
    {
        public static (List<CompilerDiagnostic> Diagnostics, List<TestFailure> TestFailures) Parse(
            TextReader reader,
            MSBuildLogParser? msbuildParser,
            TestExecutionLogParser? testParser)
        {
            if (reader == null)
            {
                throw new ArgumentNullException(nameof(reader));
            }

            var diagnostics = new List<CompilerDiagnostic>();
            var testFailures = new List<TestFailure>();
            var seenKeys = msbuildParser != null
                ? new HashSet<(string FilePath, int LineNumber, int ColumnNumber, DiagnosticSeverity Severity, string Code, string Message, string ProjectPath)>()
                : null;

            var lineReader = new PeekableLineReader(
                reader,
                msbuildParser,
                msbuildParser != null ? diagnostics : null,
                seenKeys);

            if (testParser != null)
            {
                testParser.ParseFromReader(ref lineReader, testFailures);
            }
            else
            {
                while (lineReader.TryRead(out string rawLine, out string cleanLine))
                {
                    lineReader.RecordDiagnostic(rawLine, cleanLine);
                }
            }

            return (diagnostics, testFailures);
        }
    }
}
