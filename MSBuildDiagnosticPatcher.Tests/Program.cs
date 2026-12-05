using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MSBuildDiagnosticPatcher.Models;
using MSBuildDiagnosticPatcher.Parsers;
using MSBuildDiagnosticPatcher.Patcher;
using MSBuildDiagnosticPatcher.Reporting;

namespace MSBuildDiagnosticPatcher.Tests
{
    class Program
    {
        private static int _passed = 0;
        private static int _failed = 0;

        static async Task<int> Main(string[] args)
        {
            Console.WriteLine("=================================================");
            Console.WriteLine(" Running MSBuildDiagnosticPatcher Unit Test Suite");
            Console.WriteLine("=================================================");

            // 1. MSBuildLogParser Tests
            RunTest("MSBuildLogParser_ParseLine_ExtractsRoslynError", Test_MSBuildLogParser_ParseLine_ExtractsRoslynError);
            RunTest("MSBuildLogParser_ParseLine_ExtractsRoslynWarning", Test_MSBuildLogParser_ParseLine_ExtractsRoslynWarning);
            RunTest("MSBuildLogParser_ParseLine_ExtractsMSBuildError", Test_MSBuildLogParser_ParseLine_ExtractsMSBuildError);
            RunTest("MSBuildLogParser_ParseLine_HandlesAnsiEscapes", Test_MSBuildLogParser_ParseLine_HandlesAnsiEscapes);
            RunTest("MSBuildLogParser_ParseLine_ExtractsNetSdkErrorWithCoordinates", Test_MSBuildLogParser_ParseLine_ExtractsNetSdkErrorWithCoordinates);
            RunTest("MSBuildLogParser_ParseLine_ExtractsSyslibWarningWithCoordinates", Test_MSBuildLogParser_ParseLine_ExtractsSyslibWarningWithCoordinates);
            RunTest("MSBuildLogParser_ParseLine_ExtractsNuGetRestoreErrorWithoutCoordinates", Test_MSBuildLogParser_ParseLine_ExtractsNuGetRestoreErrorWithoutCoordinates);
            RunTest("MSBuildLogParser_ParseLine_ExtractsNuGetVulnerabilityAuditErrors", Test_MSBuildLogParser_ParseLine_ExtractsNuGetVulnerabilityAuditErrors);
            RunTest("MSBuildLogParser_ParseLine_ExtractsNetSdkCoordinateFreeError", Test_MSBuildLogParser_ParseLine_ExtractsNetSdkCoordinateFreeError);
            RunTest("MSBuildLogParser_ParseLine_ExtractsCoordinateFreeInformationalSeverity", Test_MSBuildLogParser_ParseLine_ExtractsCoordinateFreeInformationalSeverity);
            RunTest("MSBuildLogParser_ParseLine_CoordinateFreeUnrecognizedAndMessageSeverity_ReturnsNull", Test_MSBuildLogParser_ParseLine_CoordinateFreeUnrecognizedAndMessageSeverity_ReturnsNull);
            RunTest("MSBuildLogParser_ParseLine_SpacedPathWithDriveColonAndCoordinates", Test_MSBuildLogParser_ParseLine_SpacedPathWithDriveColonAndCoordinates);
            RunTest("MSBuildLogParser_ParseLine_SpacedPathWithCoordinatesWithoutColumnNumber", Test_MSBuildLogParser_ParseLine_SpacedPathWithCoordinatesWithoutColumnNumber);
            RunTest("MSBuildLogParser_ParseLine_FatalErrorSeverityWithCoordinates", Test_MSBuildLogParser_ParseLine_FatalErrorSeverityWithCoordinates);
            RunTest("MSBuildLogParser_ParseLine_CoordinateFreeRoslynErrors_CS_BC_FS", Test_MSBuildLogParser_ParseLine_CoordinateFreeRoslynErrors_CS_BC_FS);
            RunTest("MSBuildLogParser_ParseLine_CoordinateFreeRoslynFatalError", Test_MSBuildLogParser_ParseLine_CoordinateFreeRoslynFatalError);
            RunTest("MSBuildLogParser_ParseLine_CoordinateFreeSpacedPathWithDriveColon", Test_MSBuildLogParser_ParseLine_CoordinateFreeSpacedPathWithDriveColon);
            RunTest("MSBuildLogParser_ParseLine_SpecialPathCharacters_X86_At_Plus", Test_MSBuildLogParser_ParseLine_SpecialPathCharacters_X86_At_Plus);
            RunTest("MSBuildLogParser_ParseLine_ParallelNodePrefixes_1_And_1Colon7", Test_MSBuildLogParser_ParseLine_ParallelNodePrefixes_1_And_1Colon7);
            RunTest("MSBuildLogParser_ParseLine_ThreeAndFourTupleCoordinates", Test_MSBuildLogParser_ParseLine_ThreeAndFourTupleCoordinates);
            RunTest("MSBuildLogParser_ParseLine_PrefixFreeNuGetAndNetSdkLines", Test_MSBuildLogParser_ParseLine_PrefixFreeNuGetAndNetSdkLines);
            RunTest("MSBuildLogParser_ParseLine_McCaAndSyslibCodes", Test_MSBuildLogParser_ParseLine_McCaAndSyslibCodes);
            RunTest("MSBuildLogParser_ParseLine_SubcategoryWarningsAndErrors", Test_MSBuildLogParser_ParseLine_SubcategoryWarningsAndErrors);
            RunTest("MSBuildLogParser_ParsePerformance_Under10Seconds", Test_MSBuildLogParser_ParsePerformance_Under10Seconds);
            RunTest("MSBuildLogParser_ParseText_DeduplicatesSummaryBlockErrorsAndWarnings", Test_MSBuildLogParser_ParseText_DeduplicatesSummaryBlockErrorsAndWarnings);
            RunTest("MSBuildLogParser_ParseText_DeduplicatesAnsiFormattingAndPathSlashes", Test_MSBuildLogParser_ParseText_DeduplicatesAnsiFormattingAndPathSlashes);
            RunTest("MSBuildLogParser_ParseText_PreservesSameLineDistinctErrorsAndMultiProjectDiagnostics", Test_MSBuildLogParser_ParseText_PreservesSameLineDistinctErrorsAndMultiProjectDiagnostics);
            RunTest("MSBuildLogParser_ParseLine_And_ParseText_ExtractsMSB3073RunnerErrors", Test_MSBuildLogParser_ParseLine_And_ParseText_ExtractsMSB3073RunnerErrors);

            // 1.5 AnsiCleaner Tests
            RunTest("AnsiCleaner_Clean_HandlesNullAndEmpty", Test_AnsiCleaner_Clean_HandlesNullAndEmpty);
            RunTest("AnsiCleaner_Clean_RemovesColorCodes", Test_AnsiCleaner_Clean_RemovesColorCodes);
            RunTest("AnsiCleaner_Clean_RemovesCursorMovementCodes", Test_AnsiCleaner_Clean_RemovesCursorMovementCodes);
            RunTest("AnsiCleaner_Clean_PreservesRegularLogTextAndPunctuation", Test_AnsiCleaner_Clean_PreservesRegularLogTextAndPunctuation);

            // 2. TestExecutionLogParser Tests
            RunTest("TestExecutionLogParser_ParseCustomRunner_ExtractsFailedClassAndAssertion", Test_TestExecutionLogParser_ParseCustomRunner);
            RunTest("TestExecutionLogParser_ParseDotnetTest_ExtractsClassMethodAndError", Test_TestExecutionLogParser_ParseDotnetTest);
            RunTest("TestExecutionLogParser_ParseDotnetTest_ConsecutiveFailuresWithMultiLineStackTrace", Test_TestExecutionLogParser_ParseDotnetTest_ConsecutiveFailuresWithMultiLineStackTrace);
            RunTest("TestExecutionLogParser_ParseBracketFail_ExtractsFailure", Test_TestExecutionLogParser_ParseBracketFail);
            RunTest("TestExecutionLogParser_ParseUnhandledDotnetCrash_ExtractsExceptionAndStackTrace", Test_TestExecutionLogParser_ParseUnhandledDotnetCrash);
            RunTest("TestExecutionLogParser_ParseMultilineAndInnerExceptionChain_PreservesFullDetails", Test_TestExecutionLogParser_ParseMultilineAndInnerExceptionChain);
            RunTest("TestExecutionLogParser_ParseVsTestSubMillisecondParameterizedAndMultiline_PreservesAllFrames", Test_TestExecutionLogParser_ParseVsTestSubMillisecondParameterizedAndMultiline);
            RunTest("TestExecutionLogParser_ParseCustomSuites_ExactFailureCountsAndStackTraces", Test_TestExecutionLogParser_ParseCustomSuites_ExactFailureCountsAndStackTraces);
            RunTest("TestExecutionLogParser_ParsePerformance_Under10Seconds", Test_TestExecutionLogParser_ParsePerformance_Under10Seconds);
            RunTest("TestExecutionLogParser_BlankLineRun80000_ParsesLinearlyUnder2Seconds", Test_TestExecutionLogParser_BlankLineRun80000_ParsesLinearlyUnder2Seconds);
            RunTest("TestExecutionLogParser_BlankLineLookaheadJumpAndCap_PreservesEdgeCases", Test_TestExecutionLogParser_BlankLineLookaheadJumpAndCap_PreservesEdgeCases);
            RunTest("LogStreamParser_Parse_SinglePassDeduplicatesDiagnosticsAndExtractsMultilineFailures", Test_LogStreamParser_Parse_SinglePassDeduplicatesDiagnosticsAndExtractsMultilineFailures);
            RunTest("LogStreamParser_Parse_HandlesNullParsersAnsiWhitespaceEmptyStreamAndNullReader", Test_LogStreamParser_Parse_HandlesNullParsersAnsiWhitespaceEmptyStreamAndNullReader);

            // 3. InterfaceDefinitionResolver Tests
            RunTest("InterfaceDefinitionResolver_ParseCs0535Message_ExtractsComponents", Test_InterfaceDefinitionResolver_ParseCs0535Message);
            RunTest("InterfaceDefinitionResolver_ExtractMemberFromInterfaceSource_FindsMethod", Test_InterfaceDefinitionResolver_ExtractMemberFromInterfaceSource);
            RunTest("InterfaceDefinitionResolver_ExtractMemberFromInterfaceSource_FindsProperty", Test_InterfaceDefinitionResolver_ExtractProperty);
            RunTest("InterfaceDefinitionResolver_Caching_ReadsFileOnce", Test_InterfaceDefinitionResolver_Caching_ReadsFileOnce);
            RunTest("InterfaceDefinitionResolver_NegativeCaching_PreventsRepetitiveSearches", Test_InterfaceDefinitionResolver_NegativeCaching_PreventsRepetitiveSearches);
            RunTest("InterfaceDefinitionResolver_ClearCache_InvalidatesFileAndContentCache", Test_InterfaceDefinitionResolver_ClearCache_InvalidatesFileAndContentCache);
            RunTest("InterfaceDefinitionResolver_ExtractsMembersWithLineXmlAndBlockComments", Test_InterfaceDefinitionResolver_ExtractsMembersWithLineXmlAndBlockComments);
            RunTest("InterfaceDefinitionResolver_ExtractsArrayAndGenericArrayReturnAndParamTypes", Test_InterfaceDefinitionResolver_ExtractsArrayAndGenericArrayReturnAndParamTypes);
            RunTest("InterfaceDefinitionResolver_ExtractsTupleReturnTypesPropertiesAndOverloads", Test_InterfaceDefinitionResolver_ExtractsTupleReturnTypesPropertiesAndOverloads);
            RunTest("InterfaceDefinitionResolver_ResolvesInterfaceDeclaredInSameContextFile", Test_InterfaceDefinitionResolver_ResolvesInterfaceDeclaredInSameContextFile);
            RunTest("InterfaceDefinitionResolver_RootIndex_SkipsExcludedDirsReusesIndexAndRefreshesOnClearCache", Test_InterfaceDefinitionResolver_RootIndex_SkipsExcludedDirsReusesIndexAndRefreshesOnClearCache);

            // 4. PatchGenerator Tests
            RunTest("PatchGenerator_FindClassInsertionPoint_FindsClassClosingBrace", Test_PatchGenerator_FindClassInsertionPoint);
            RunTest("PatchGenerator_FindClassInsertionPoint_MasksCommentsStringsAndSingleLineClass", Test_PatchGenerator_FindClassInsertionPoint_MasksCommentsStringsAndSingleLineClass);
            RunTest("PatchGenerator_GenerateMemberStub_DelegatesToExistingOverload", Test_PatchGenerator_GenerateMemberStub_Delegates);
            RunTest("PatchGenerator_GenerateMemberStub_DelegatesWithValueTypeParameters", Test_PatchGenerator_GenerateMemberStub_DelegatesWithValueTypeParameters);
            RunTest("PatchGenerator_ExtractParameterNames_HandlesDefaultsNullablesAndWhitespace", Test_PatchGenerator_ExtractParameterNames_HandlesDefaultsNullablesAndWhitespace);
            RunTest("PatchGenerator_FindDelegationCall_MatchesCandidateOverloadsConsistently", Test_PatchGenerator_FindDelegationCall_MatchesCandidateOverloadsConsistently);
            RunTest("PatchGenerator_GenerateMemberStub_GeneratesNotImplementedException", Test_PatchGenerator_GenerateMemberStub_NotImplemented);
            RunTest("PatchGenerator_GenerateUnifiedDiff_ProducesValidDiffHeader", Test_PatchGenerator_GenerateUnifiedDiff);
            RunTest("PatchGenerator_GenerateUnifiedDiff_GitApplyEofAndMissingTrailingNewline", Test_PatchGenerator_GenerateUnifiedDiff_GitApplyEofAndMissingTrailingNewline);
            RunTest("PatchGenerator_GeneratePatches_GitApplyPreservesUtf8BomAndCrlf", Test_PatchGenerator_GeneratePatches_GitApplyPreservesUtf8BomAndCrlf);
            RunTest("PatchGenerator_RepeatedMemberLookups_UseCacheAndGenerateCorrectStubs", Test_PatchGenerator_RepeatedMemberLookups_UseCacheAndGenerateCorrectStubs);
            RunTest("PatchGenerator_OmitsVirtualForSealedClassesAndStructs_KeepsVirtualForUnsealed", Test_PatchGenerator_OmitsVirtualForSealedClassesAndStructs_KeepsVirtualForUnsealed);
            RunTest("PatchGenerator_FindClassInsertionPoint_WalksNestedScopesAndIgnoresLiteralBraces", Test_PatchGenerator_FindClassInsertionPoint_WalksNestedScopesAndIgnoresLiteralBraces);
            RunTest("PatchGenerator_MultiClassFile_GroupsByTypeWithUniquePatchNamesAndAppliesCleanly", Test_PatchGenerator_MultiClassFile_GroupsByTypeWithUniquePatchNamesAndAppliesCleanly);

            // 5. PatchApplicator Tests
            RunTest("PatchApplicator_ApplyPatch_InsertsCodeWithoutDamagingComments", Test_PatchApplicator_ApplyPatch);
            RunTest("PatchApplicator_ApplyPatch_GuardsAgainstDuplicateApplication", Test_PatchApplicator_GuardsDuplicate);
            RunTest("PatchApplicator_ApplyPatch_PreservesBomAndNativeLineEndings", Test_PatchApplicator_PreservesBomAndNativeLineEndings);
            RunTest("PatchApplicator_ApplyPatch_MultiMemberDuplicateGuardFiltersExistingMembers", Test_PatchApplicator_MultiMemberDuplicateGuardFiltersExistingMembers);
            RunTest("PatchGenerator_DownstreamDiscovery_HandlesInterpolatedHolesRawStringsAndQuotedDefaults", Test_PatchGenerator_DownstreamDiscovery_HandlesInterpolatedHolesRawStringsAndQuotedDefaults);
            RunTest("PatchGenerator_StubParsingAndApplicator_HandlesInterpolatedHolesRawStringsAndQuotedDefaults", Test_PatchGenerator_StubParsingAndApplicator_HandlesInterpolatedHolesRawStringsAndQuotedDefaults);
            RunTest("PatchApplicator_FindEnclosingProject_CachesDirectoryLookupsOncePerRun", Test_PatchApplicator_FindEnclosingProject_CachesDirectoryLookupsOncePerRun);
            RunTest("PatchApplicator_ProjectBuildGraph_PrunesCompatibleUpstreamsAndRetainsPlatformGuards", Test_PatchApplicator_ProjectBuildGraph_PrunesCompatibleUpstreamsAndRetainsPlatformGuards);
            RunTest("PatchApplicator_VerifyProjectBuild_GatesNoRestoreOnTransitiveAssets", Test_PatchApplicator_VerifyProjectBuild_GatesNoRestoreOnTransitiveAssets);
            RunTest("PatchGenerator_PreScannedInsertionHelpers_ZeroAdditionalLexerScans", Test_PatchGenerator_PreScannedInsertionHelpers_ZeroAdditionalLexerScans);
            RunTest("PatchApplicator_ApplyPatches_BatchesMultiTypeInSingleReadScanAndWrite", Test_PatchApplicator_ApplyPatches_BatchesMultiTypeInSingleReadScanAndWrite);
            RunTest("PatchApplicator_ApplyPatches_PromptsInOrderAndSkipsReadWhenAllDeclined", Test_PatchApplicator_ApplyPatches_PromptsInOrderAndSkipsReadWhenAllDeclined);
            RunTest("PatchApplicator_ApplyPatches_CombinesSameOffsetDeduplicatesAndSkipsNoOpWrite", Test_PatchApplicator_ApplyPatches_CombinesSameOffsetDeduplicatesAndSkipsNoOpWrite);
            RunTest("PatchApplicator_RollbackSharesSnapshotAndPreservesUtf8Bom", Test_PatchApplicator_RollbackSharesSnapshotAndPreservesUtf8Bom);
            RunTest("PatchApplicator_ApplyPatches_LargeFileSingleScanAndBoundedAllocations", Test_PatchApplicator_ApplyPatches_LargeFileSingleScanAndBoundedAllocations);

            // 6. ReportGenerator Tests
            RunTest("ReportGenerator_GenerateMarkdownReport_ProducesFormattedMarkdown", Test_ReportGenerator_Markdown);
            RunTest("ReportGenerator_GenerateMarkdownReport_ReplacesLineBreaksInTableCellsAndKeepsDetails", Test_ReportGenerator_Markdown_MultilineTableCellsAndDetails);
            RunTest("ReportGenerator_GenerateMarkdownReport_EscapesHtmlMarkdownLinksAndInlineBackticks", Test_ReportGenerator_Markdown_EscapesHtmlMarkdownLinksAndInlineBackticks);
            RunTest("ReportGenerator_GenerateMarkdownReport_UsesDynamicFencesAndHandlesTrailingNewlines", Test_ReportGenerator_Markdown_UsesDynamicFencesAndHandlesTrailingNewlines);
            RunTest("ReportGenerator_GenerateJsonReport_ProducesValidJson", Test_ReportGenerator_Json);
            RunTest("ReportGenerator_PrintConsoleSummary_DisambiguatesFailuresAndAvoidsParserMatches", Test_ReportGenerator_PrintConsoleSummary_DisambiguatesFailuresAndAvoidsParserMatches);
            RunTest("ReportGenerator_MarkdownAndConsole_ReportsPatchStatusAppliedCountAndUnresolvedErrors", Test_ReportGenerator_MarkdownAndConsole_ReportsPatchStatusAppliedCountAndUnresolvedErrors);
            RunTest("ReportGenerator_WriteReportFiles_PurgesStaleTopLevelPatchFilesAndPreservesArtifacts", Test_ReportGenerator_WriteReportFiles_PurgesStaleTopLevelPatchFilesAndPreservesArtifacts);
            RunTest("ReportGenerator_WriteReportFiles_ValidatesPatchFileNameContainmentBeforeDeletingPatches", Test_ReportGenerator_WriteReportFiles_ValidatesPatchFileNameContainmentBeforeDeletingPatches);

            // 7. End-to-End Diagnostic & Patching Workflow
            RunTest("EndToEnd_ParseLogAndGeneratePatch_RestoresInterfaceImplementation", Test_EndToEnd_Workflow);

            // 8. Program.Main Exit Code & Unresolved Error Count Tests
            RunTest("DiagnosticReport_UnresolvedErrorCount_Calculation", Test_DiagnosticReport_UnresolvedErrorCount_Calculation);
            RunTest("DiagnosticReport_SeverityCounts_TrackInfoWarningErrorMutations", Test_DiagnosticReport_SeverityCounts_TrackInfoWarningErrorMutations);
            RunTest("DiagnosticReport_ErrorAndWarningCounts_ZeroAllocations", Test_DiagnosticReport_ErrorAndWarningCounts_ZeroAllocations);
            RunTest("Program_Main_ReturnsExitCode0_ForCleanBuildLog", Test_Program_Main_ReturnsExitCode0_ForCleanBuildLog);
            RunTest("Program_Main_ReturnsZero_WhenNoErrorsOrFailures", Test_Program_Main_ReturnsZero_WhenNoErrorsOrFailures);
            RunTest("Program_Main_ReturnsZero_WhenWarningsOnly", Test_Program_Main_ReturnsZero_WhenWarningsOnly);
            RunTest("Program_Main_ReturnsExitCode1_WhenBuildErrorsRemainWithoutPatch", Test_Program_Main_ReturnsExitCode1_WhenBuildErrorsRemainWithoutPatch);
            RunTest("Program_Main_ReturnsOne_WhenCompilerErrorsPresent", Test_Program_Main_ReturnsOne_WhenCompilerErrorsPresent);
            RunTest("Program_Main_ReturnsExitCode1_WhenTestFailuresExist", Test_Program_Main_ReturnsExitCode1_WhenTestFailuresExist);
            RunTest("Program_Main_ReturnsOne_WhenTestFailuresPresent", Test_Program_Main_ReturnsOne_WhenTestFailuresPresent);
            RunTest("Program_Main_ReturnsOne_WhenBothErrorsAndFailuresPresent", Test_Program_Main_ReturnsOne_WhenBothErrorsAndFailuresPresent);
            RunTest("Program_Main_ReturnsExitCode0_WhenPatchesRemediateAllCompilerDiagnostics", Test_Program_Main_ReturnsExitCode0_WhenPatchesRemediateAllCompilerDiagnostics);
            RunTest("Program_Main_ReturnsOne_WhenInputFileNotFound", Test_Program_Main_ReturnsOne_WhenInputFileNotFound);
            RunTest("Program_Main_ApplyWithEnclosingCsproj_VerifiesBuildAndSucceedsForValidComplexPatches", Test_Program_Main_ApplyWithEnclosingCsproj_VerifiesBuildAndSucceedsForValidComplexPatches);
            RunTest("Program_Main_ApplyWithEnclosingCsproj_RollsBackUncompilableFallbackPatchAndReturnsOne", Test_Program_Main_ApplyWithEnclosingCsproj_RollsBackUncompilableFallbackPatchAndReturnsOne);
            RunTest("Program_Main_ApplyVerifiedAndRolledBack_UpdatesMarkdownAndPrintsPostApplyConsoleSummary", Test_Program_Main_ApplyVerifiedAndRolledBack_UpdatesMarkdownAndPrintsPostApplyConsoleSummary);
            RunTest("Program_Main_ReturnsOne_WhenConsoleRunnerCrashesWithMSB3073WithoutFailLines", Test_Program_Main_ReturnsOne_WhenConsoleRunnerCrashesWithMSB3073WithoutFailLines);
            RunTest("Program_Main_ApplyMultiProject_PrunesUpstreamAndRunsSingleNoRestoreRootBuild", Test_Program_Main_ApplyMultiProject_PrunesUpstreamAndRunsSingleNoRestoreRootBuild);
            RunTest("Program_Main_ApplyMultiProject_DownstreamFailureKeepsValidUpstreamAndRollsBackBrokenProject", Test_Program_Main_ApplyMultiProject_DownstreamFailureKeepsValidUpstreamAndRollsBackBrokenProject);
            RunTest("Program_Main_ApplyMultiProject_UpstreamFailureRollsBackBeforeVerifyingDownstream", Test_Program_Main_ApplyMultiProject_UpstreamFailureRollsBackBeforeVerifyingDownstream);

            // 9. CI Workflow, Root Solution, Prebuilt Launcher & VSTest Target Configuration Tests
            RunTest("Workflow_PostMergeBuildVerification_HasDiagnosticReportingAndArtifactUpload", Test_Workflow_PostMergeBuildVerification_HasDiagnosticReportingAndArtifactUpload);
            RunTest("Workflow_PostMergeBuildVerification_VerifiesWindowsTargetAndMultiOsMatrix", Test_Workflow_PostMergeBuildVerification_VerifiesWindowsTargetAndMultiOsMatrix);
            RunTest("Solution_RootSln_ClassicFormatIncludesAllFourProjects", Test_Solution_RootSln_ClassicFormatIncludesAllFourProjects);
            RunTest("Launcher_PrebuiltUpToDate_SkipsMsBuildAndFinishesUnder800ms", Test_Launcher_PrebuiltUpToDate_SkipsMsBuildAndFinishesUnder800ms);
            RunTest("Launcher_MissingOrStaleBinary_RebuildsWithSharedCompilationDisabled", Test_Launcher_MissingOrStaleBinary_RebuildsWithSharedCompilationDisabled);
            RunTest("Workflow_PostMergeBuildVerification_EnforcesLockedRestoresAndUnifiedLockfiles", Test_Workflow_PostMergeBuildVerification_EnforcesLockedRestoresAndUnifiedLockfiles);
            RunTest("Workflow_PostMergeBuildVerification_PinsNet10SdkAndEnforcesNu1900Audits", Test_Workflow_PostMergeBuildVerification_PinsNet10SdkAndEnforcesNu1900Audits);
            RunTest("DirectoryBuildTargets_VSTestScoping_EmitsMSB3073OnCrashAndPreservesCrossTargetingXamlBuild", Test_DirectoryBuildTargets_VSTestScoping_EmitsMSB3073OnCrashAndPreservesCrossTargetingXamlBuild);

            // 10. Bounded Recursion & Iterative Lexer State Hardening Tests
            RunTest("CSharpLexer_DeepNestedInterpolatedAndRawStrings_BoundedHeapStackAndExactMasks", Test_CSharpLexer_DeepNestedInterpolatedAndRawStrings_BoundedHeapStackAndExactMasks);
            RunTest("CSharpLexer_DeepNestedNamespacesAndTypes_IterativeWorklistAndDepthCap", Test_CSharpLexer_DeepNestedNamespacesAndTypes_IterativeWorklistAndDepthCap);
            RunTest("PatchGenerator_NormalizeTypeName_IterativeSuffixesAndDepthCap", Test_PatchGenerator_NormalizeTypeName_IterativeSuffixesAndDepthCap);
            RunTest("InterfaceDefinitionResolver_TupleDepthCapAndOversizedCs0535Guard", Test_InterfaceDefinitionResolver_TupleDepthCapAndOversizedCs0535Guard);

            // 11. Project Root Path Confinement Tests
            RunTest("PathBoundary_SiblingPrefixCaseSensitivityAndDefaultRoot", Test_PathBoundary_SiblingPrefixCaseSensitivityAndDefaultRoot);
            RunTest("PathBoundary_RejectsUncAndDrivePaths_WhenProjectRootIsLocal", Test_PathBoundary_RejectsUncAndDrivePaths_WhenProjectRootIsLocal);
            RunTest("PathBoundary_ResolvesSymlinksAlongSegments_BlocksEscapesDanglingAndLoops", Test_PathBoundary_ResolvesSymlinksAlongSegments_BlocksEscapesDanglingAndLoops);
            RunTest("PatchGenerator_RejectsTraversalRootedUncSymlinkAndNonCs_ZeroReportDisclosure", Test_PatchGenerator_RejectsTraversalRootedUncSymlinkAndNonCs_ZeroReportDisclosure);
            RunTest("PatchGenerator_DefaultRootAndRepoRootWalk_ConfinedToProjectRoot", Test_PatchGenerator_DefaultRootAndRepoRootWalk_ConfinedToProjectRoot);
            RunTest("WhitespaceAndInvalidClassNames_RejectedInParserAndInsertionPoint", Test_WhitespaceAndInvalidClassNames_RejectedInParserAndInsertionPoint);
            RunTest("InterfaceDefinitionResolver_RejectsInvalidIdentifiersAndConfinesLookupsToProjectRoot", Test_InterfaceDefinitionResolver_RejectsInvalidIdentifiersAndConfinesLookupsToProjectRoot);
            RunTest("PatchApplicator_ConfinesApplyFindEnclosingProjectAndVerifyBuildToProjectRoot", Test_PatchApplicator_ConfinesApplyFindEnclosingProjectAndVerifyBuildToProjectRoot);
            RunTest("Program_Main_ApplyMode_SkipsExternalDiagnosticsAndAppliesInRepoPatchesOnly", Test_Program_Main_ApplyMode_SkipsExternalDiagnosticsAndAppliesInRepoPatchesOnly);

            // 12. ProjectBuildGraph TFM Coverage, Condition, Windows Platform Version & Metadata Hardening Tests
            RunTest("ProjectBuildGraph_MultiTargetFullCoverageRequiredForPruning", Test_ProjectBuildGraph_MultiTargetFullCoverageRequiredForPruning);
            RunTest("ProjectBuildGraph_ConditionalProjectReferences_RejectsUnverifiedConditions", Test_ProjectBuildGraph_ConditionalProjectReferences_RejectsUnverifiedConditions);
            RunTest("ProjectBuildGraph_WindowsDefaultPlatformVersionAndFourPartPadding", Test_ProjectBuildGraph_WindowsDefaultPlatformVersionAndFourPartPadding);
            RunTest("ProjectBuildGraph_DirectoryBuildPropsAndMacros_MetadataRestoreAndConfinement", Test_ProjectBuildGraph_DirectoryBuildPropsAndMacros_MetadataRestoreAndConfinement);

            Console.WriteLine("=================================================");
            Console.WriteLine($" Test Suite Summary: {_passed} Passed, {_failed} Failed");
            Console.WriteLine("=================================================");

            return _failed == 0 ? 0 : 1;
        }

        static void RunTest(string testName, Action testAction)
        {
            try
            {
                testAction();
                Console.WriteLine($"  [PASS] {testName}");
                _passed++;
            }
            catch (Exception ex)
            {
                string className = testAction.Method.DeclaringType?.Name ?? nameof(Program);
                string qualifiedName = testName.Contains('.') ? testName : $"{className}.{testName}";
                Console.WriteLine($"  [FAIL] {qualifiedName} - {ex}");
                _failed++;
            }
        }

        static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new Exception($"Assertion Failed: {message}");
            }
        }

        // 1. MSBuildLogParser Tests
        static void Test_MSBuildLogParser_ParseLine_ExtractsRoslynError()
        {
            var parser = new MSBuildLogParser();
            string line = "/app/SQLCollationChangeApp/CollationModifier/Services/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync(string, string, CancellationToken)' [/app/SQLCollationChangeApp/CollationModifier/CollationModifier.csproj]";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected diagnostic to be parsed.");
            Assert(diag!.Code == "CS0535", $"Expected code CS0535, got {diag.Code}");
            Assert(diag.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diag.Severity}");
            Assert(diag.LineNumber == 11, $"Expected line 11, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 36, $"Expected column 36, got {diag.ColumnNumber}");
            Assert(diag.FilePath.Contains("DatabaseService.cs"), "Expected FilePath to contain DatabaseService.cs");
            Assert(diag.ProjectPath.Contains("CollationModifier.csproj"), "Expected ProjectPath to contain CollationModifier.csproj");
            Assert(diag.Message.Contains("does not implement interface member"), "Expected message to contain CS0535 description");
        }

        static void Test_MSBuildLogParser_ParseLine_ExtractsRoslynWarning()
        {
            var parser = new MSBuildLogParser();
            string line = "ViewModels/MainViewModel.cs(120,15): warning CS0168: The variable 'ex' is declared but never used [CollationModifier.csproj]";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected warning to be parsed.");
            Assert(diag!.Code == "CS0168", $"Expected code CS0168, got {diag.Code}");
            Assert(diag.Severity == DiagnosticSeverity.Warning, $"Expected severity Warning, got {diag.Severity}");
            Assert(diag.LineNumber == 120, $"Expected line 120, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 15, $"Expected col 15, got {diag.ColumnNumber}");
        }

        static void Test_MSBuildLogParser_ParseLine_ExtractsMSBuildError()
        {
            var parser = new MSBuildLogParser();
            string line = "MSBUILD : error MSB1003: Specify a project or solution file. The current working directory does not contain a project or solution file.";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected MSB1003 to be parsed.");
            Assert(diag!.Code == "MSB1003", $"Expected code MSB1003, got {diag.Code}");
            Assert(diag.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diag.Severity}");
        }

        static void Test_MSBuildLogParser_ParseLine_HandlesAnsiEscapes()
        {
            var parser = new MSBuildLogParser();
            string line = "\u001b[31;1mServices/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member 'IDatabaseService.RestoreDatabaseAsync(string, string, CancellationToken)'\u001b[0m";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected ANSI escaped line to be parsed.");
            Assert(diag!.Code == "CS0535", $"Expected code CS0535, got {diag.Code}");
            Assert(diag.FilePath == "Services/DatabaseService.cs", $"Expected clean path, got '{diag.FilePath}'");
        }

        static void Test_MSBuildLogParser_ParseLine_ExtractsNetSdkErrorWithCoordinates()
        {
            var parser = new MSBuildLogParser();
            string line = "targets(112,5): error NETSDK1005: Target framework 'net8.0' is missing [CollationModifier.csproj]";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected NETSDK error with coordinates to be parsed.");
            Assert(diag!.Code == "NETSDK1005", $"Expected code NETSDK1005, got {diag.Code}");
            Assert(diag.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diag.Severity}");
            Assert(diag.LineNumber == 112, $"Expected line 112, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 5, $"Expected column 5, got {diag.ColumnNumber}");
            Assert(diag.FilePath == "targets", $"Expected FilePath 'targets', got '{diag.FilePath}'");
            Assert(diag.ProjectPath == "CollationModifier.csproj", $"Expected ProjectPath 'CollationModifier.csproj', got '{diag.ProjectPath}'");
            Assert(diag.Message.Contains("Target framework 'net8.0' is missing"), "Expected message to contain diagnostic description");
        }

        static void Test_MSBuildLogParser_ParseLine_ExtractsSyslibWarningWithCoordinates()
        {
            var parser = new MSBuildLogParser();
            string line = "Security/Crypto.cs(42,13): warning SYSLIB0011: 'BinaryFormatter' is obsolete [CollationModifier.csproj]";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected SYSLIB warning with coordinates to be parsed.");
            Assert(diag!.Code == "SYSLIB0011", $"Expected code SYSLIB0011, got {diag.Code}");
            Assert(diag.Severity == DiagnosticSeverity.Warning, $"Expected severity Warning, got {diag.Severity}");
            Assert(diag.LineNumber == 42, $"Expected line 42, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 13, $"Expected column 13, got {diag.ColumnNumber}");
            Assert(diag.FilePath == "Security/Crypto.cs", $"Expected FilePath 'Security/Crypto.cs', got '{diag.FilePath}'");
            Assert(diag.ProjectPath == "CollationModifier.csproj", $"Expected ProjectPath 'CollationModifier.csproj', got '{diag.ProjectPath}'");
            Assert(diag.Message.Contains("'BinaryFormatter' is obsolete"), "Expected message to contain obsolete warning text");
        }

        static void Test_MSBuildLogParser_ParseLine_ExtractsNuGetRestoreErrorWithoutCoordinates()
        {
            var parser = new MSBuildLogParser();
            string line = "/app/CollationModifier/CollationModifier.csproj : error NU1605: Detected package downgrade: Microsoft.Data.SqlClient from 5.1.0 to 5.0.0 [/app/CollationModifier/CollationModifier.csproj]";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected NU1605 error without coordinates to be parsed.");
            Assert(diag!.Code == "NU1605", $"Expected code NU1605, got {diag.Code}");
            Assert(diag.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diag.Severity}");
            Assert(diag.LineNumber == 0, $"Expected line 0 for coordinate-free diagnostic, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 0, $"Expected column 0 for coordinate-free diagnostic, got {diag.ColumnNumber}");
            Assert(diag.FilePath == "/app/CollationModifier/CollationModifier.csproj", $"Expected FilePath '/app/CollationModifier/CollationModifier.csproj', got '{diag.FilePath}'");
            Assert(diag.ProjectPath == "/app/CollationModifier/CollationModifier.csproj", $"Expected ProjectPath '/app/CollationModifier/CollationModifier.csproj', got '{diag.ProjectPath}'");
            Assert(diag.Message.Contains("Detected package downgrade"), "Expected message to contain package downgrade text");
        }

        static void Test_MSBuildLogParser_ParseLine_ExtractsNuGetVulnerabilityAuditErrors()
        {
            var parser = new MSBuildLogParser();
            string[] codes = { "NU1900", "NU1901", "NU1902", "NU1903", "NU1904", "NU1905", "NU1004" };
            foreach (string code in codes)
            {
                string message = code switch
                {
                    "NU1900" => "Warning As Error: Error occurred while getting package vulnerability data: Unable to load the service index for source https://api.nuget.org/v3/index.json.",
                    "NU1905" => "Warning As Error: No package source provides package vulnerability data.",
                    _ => "Warning As Error: Package 'System.Text.Json' 8.0.0 has a known high severity vulnerability, https://github.com/advisories/GHSA-8g4q-xg66-9fp4"
                };

                string standaloneRestoreLine = $"/app/CollationModifier/CollationModifier.csproj : error {code}: {message}";
                var standaloneDiag = parser.ParseLine(standaloneRestoreLine);
                Assert(standaloneDiag != null, $"Expected standalone {code} restore error to be parsed.");
                Assert(standaloneDiag!.Code == code, $"Expected code {code}, got {standaloneDiag.Code}");
                Assert(standaloneDiag.Severity == DiagnosticSeverity.Error, $"Expected severity Error for {code}, got {standaloneDiag.Severity}");
                Assert(standaloneDiag.FilePath == "/app/CollationModifier/CollationModifier.csproj", $"Expected project FilePath for {code}, got '{standaloneDiag.FilePath}'");

                string graphRestoreLine = $"{standaloneRestoreLine} [/app/CollationModifier/CollationModifier.csproj]";
                var graphDiag = parser.ParseLine(graphRestoreLine);
                Assert(graphDiag != null, $"Expected project-suffixed {code} restore error to be parsed.");
                Assert(graphDiag!.Code == code, $"Expected code {code}, got {graphDiag.Code}");
                Assert(graphDiag.Severity == DiagnosticSeverity.Error, $"Expected severity Error for {code}, got {graphDiag.Severity}");
                Assert(graphDiag.ProjectPath == "/app/CollationModifier/CollationModifier.csproj", $"Expected ProjectPath for {code}, got '{graphDiag.ProjectPath}'");
            }
        }

        static void Test_MSBuildLogParser_ParseLine_ExtractsNetSdkCoordinateFreeError()
        {
            var parser = new MSBuildLogParser();
            string line = "/app/Project.csproj : error NETSDK1045: The current .NET SDK does not support targeting .NET 9.0.";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected NETSDK1045 coordinate-free error to be parsed.");
            Assert(diag!.Code == "NETSDK1045", $"Expected code NETSDK1045, got {diag.Code}");
            Assert(diag.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diag.Severity}");
            Assert(diag.LineNumber == 0, $"Expected line 0 for coordinate-free diagnostic, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 0, $"Expected column 0 for coordinate-free diagnostic, got {diag.ColumnNumber}");
            Assert(diag.FilePath == "/app/Project.csproj", $"Expected FilePath '/app/Project.csproj', got '{diag.FilePath}'");
            Assert(diag.Message.Contains("The current .NET SDK does not support targeting .NET 9.0."), "Expected message to match");
        }

        static void Test_MSBuildLogParser_ParseLine_ExtractsCoordinateFreeInformationalSeverity()
        {
            var parser = new MSBuildLogParser();
            string line = "CollationModifier.csproj : info NU1503: Skipping restore for project 'CollationModifier.csproj'.";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected NU1503 info diagnostic to be parsed.");
            Assert(diag!.Code == "NU1503", $"Expected code NU1503, got {diag.Code}");
            Assert(diag.Severity == DiagnosticSeverity.Info, $"Expected severity Info, got {diag.Severity}");
            Assert(diag.LineNumber == 0, $"Expected line 0, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 0, $"Expected column 0, got {diag.ColumnNumber}");
            Assert(diag.FilePath == "CollationModifier.csproj", $"Expected FilePath 'CollationModifier.csproj', got '{diag.FilePath}'");
            Assert(diag.Message.Contains("Skipping restore for project"), "Expected info message to match");
        }

        static void Test_MSBuildLogParser_ParseLine_CoordinateFreeUnrecognizedAndMessageSeverity_ReturnsNull()
        {
            var parser = new MSBuildLogParser();

            string unexpectedLine = "MSBUILD : unexpected MSB1003: Unrecognized build failure.";
            Assert(parser.ParseLine(unexpectedLine) == null, "Expected unrecognized 'unexpected' severity line to return null.");

            string msbuildMessageLine = "MSBUILD : message MSB1001: Informational build message.";
            Assert(parser.ParseLine(msbuildMessageLine) == null, "Expected 'message' severity line with origin to return null.");

            string highMessageLine = "MSBUILD : high message MSB4000: High importance informational message.";
            Assert(parser.ParseLine(highMessageLine) == null, "Expected subcategory 'high message' line to return null.");

            string coordMessageLine = "Services/DatabaseService.cs(11,36): message CS8001: Informational compiler message.";
            Assert(parser.ParseLine(coordMessageLine) == null, "Expected coordinate-bearing 'message' line to return null.");

            string prefixFreeMessageLine = "message NU1500: Restore informational output.";
            Assert(parser.ParseLine(prefixFreeMessageLine) == null, "Expected prefix-free 'message' line to return null.");

            string quotedErrorInsideMessageLine = "message MSB4000: error CS1002: Quoted error inside message text";
            Assert(parser.ParseLine(quotedErrorInsideMessageLine) == null, "Expected prefix-free 'message' line containing quoted error text to return null.");
        }

        static void Test_MSBuildLogParser_ParseLine_SpacedPathWithDriveColonAndCoordinates()
        {
            var parser = new MSBuildLogParser();
            string line = @"C:\My Projects\Solution Directory\Services\Database Service.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync(string, string, CancellationToken)' [C:\My Projects\Solution Directory\App.csproj]";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected diagnostic with drive colon and spaced path to be parsed.");
            Assert(diag!.FilePath == @"C:\My Projects\Solution Directory\Services\Database Service.cs", $"Expected spaced path with drive colon, got '{diag.FilePath}'");
            Assert(diag.LineNumber == 11, $"Expected line 11, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 36, $"Expected col 36, got {diag.ColumnNumber}");
            Assert(diag.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diag.Severity}");
            Assert(diag.Code == "CS0535", $"Expected code CS0535, got {diag.Code}");
            Assert(diag.ProjectPath == @"C:\My Projects\Solution Directory\App.csproj", $"Expected project path, got '{diag.ProjectPath}'");
            Assert(diag.Message.Contains("does not implement interface member"), "Expected CS0535 message");
        }

        static void Test_MSBuildLogParser_ParseLine_SpacedPathWithCoordinatesWithoutColumnNumber()
        {
            var parser = new MSBuildLogParser();
            string line = @"C:\Program Files\DotNet Project\Module.cs(42): error CS0103: The name 'myVar' does not exist in the current context";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected diagnostic without column number to be parsed.");
            Assert(diag!.FilePath == @"C:\Program Files\DotNet Project\Module.cs", $"Expected file path, got '{diag.FilePath}'");
            Assert(diag.LineNumber == 42, $"Expected line 42, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 0, $"Expected column 0 when omitted, got {diag.ColumnNumber}");
            Assert(diag.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diag.Severity}");
            Assert(diag.Code == "CS0103", $"Expected code CS0103, got {diag.Code}");
            Assert(diag.Message.Contains("does not exist in the current context"), "Expected error message");
        }

        static void Test_MSBuildLogParser_ParseLine_FatalErrorSeverityWithCoordinates()
        {
            var parser = new MSBuildLogParser();
            string line = @"D:\Build Workspace\App\Compiler.cs(100,5): fatal error CS0009: Metadata file 'System.Core.dll' could not be opened";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected fatal error diagnostic to be parsed.");
            Assert(diag!.FilePath == @"D:\Build Workspace\App\Compiler.cs", $"Expected file path, got '{diag.FilePath}'");
            Assert(diag.LineNumber == 100, $"Expected line 100, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 5, $"Expected column 5, got {diag.ColumnNumber}");
            Assert(diag.Severity == DiagnosticSeverity.Error, $"Expected severity Error for fatal error, got {diag.Severity}");
            Assert(diag.Code == "CS0009", $"Expected code CS0009, got {diag.Code}");
            Assert(diag.Message.Contains("Metadata file"), "Expected fatal error message");
        }

        static void Test_MSBuildLogParser_ParseLine_CoordinateFreeRoslynErrors_CS_BC_FS()
        {
            var parser = new MSBuildLogParser();

            // CS Roslyn error without coordinates
            string lineCs = "CSC : error CS5001: Program does not contain a static 'Main' method suitable for an entry point";
            var diagCs = parser.ParseLine(lineCs);
            Assert(diagCs != null, "Expected CS5001 coordinate-free error to be parsed.");
            Assert(diagCs!.FilePath == "CSC", $"Expected FilePath 'CSC', got '{diagCs.FilePath}'");
            Assert(diagCs.LineNumber == 0, $"Expected line 0, got {diagCs.LineNumber}");
            Assert(diagCs.ColumnNumber == 0, $"Expected column 0, got {diagCs.ColumnNumber}");
            Assert(diagCs.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diagCs.Severity}");
            Assert(diagCs.Code == "CS5001", $"Expected code CS5001, got {diagCs.Code}");

            // BC Visual Basic error without coordinates
            string lineBc = "vbc : error BC2001: file 'Main.vb' could not be found";
            var diagBc = parser.ParseLine(lineBc);
            Assert(diagBc != null, "Expected BC2001 coordinate-free error to be parsed.");
            Assert(diagBc!.FilePath == "vbc", $"Expected FilePath 'vbc', got '{diagBc.FilePath}'");
            Assert(diagBc.LineNumber == 0, $"Expected line 0, got {diagBc.LineNumber}");
            Assert(diagBc.ColumnNumber == 0, $"Expected column 0, got {diagBc.ColumnNumber}");
            Assert(diagBc.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diagBc.Severity}");
            Assert(diagBc.Code == "BC2001", $"Expected code BC2001, got {diagBc.Code}");

            // FS F# error without coordinates
            string lineFs = "fsc : error FS0074: The type referenced through 'Module' is defined at an inaccessible location";
            var diagFs = parser.ParseLine(lineFs);
            Assert(diagFs != null, "Expected FS0074 coordinate-free error to be parsed.");
            Assert(diagFs!.FilePath == "fsc", $"Expected FilePath 'fsc', got '{diagFs.FilePath}'");
            Assert(diagFs.LineNumber == 0, $"Expected line 0, got {diagFs.LineNumber}");
            Assert(diagFs.ColumnNumber == 0, $"Expected column 0, got {diagFs.ColumnNumber}");
            Assert(diagFs.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diagFs.Severity}");
            Assert(diagFs.Code == "FS0074", $"Expected code FS0074, got {diagFs.Code}");
        }

        static void Test_MSBuildLogParser_ParseLine_CoordinateFreeRoslynFatalError()
        {
            var parser = new MSBuildLogParser();
            string line = "CSC : fatal error CS0009: Metadata file 'System.Runtime.dll' could not be opened";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected coordinate-free fatal error diagnostic to be parsed.");
            Assert(diag!.FilePath == "CSC", $"Expected FilePath 'CSC', got '{diag.FilePath}'");
            Assert(diag.LineNumber == 0, $"Expected line 0, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 0, $"Expected column 0, got {diag.ColumnNumber}");
            Assert(diag.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diag.Severity}");
            Assert(diag.Code == "CS0009", $"Expected code CS0009, got {diag.Code}");
            Assert(diag.Message.Contains("Metadata file 'System.Runtime.dll' could not be opened"), "Expected message to match");
        }

        static void Test_MSBuildLogParser_ParseLine_CoordinateFreeSpacedPathWithDriveColon()
        {
            var parser = new MSBuildLogParser();
            string line = @"C:\My Projects\Solution Directory\App.csproj : error CS5001: Program does not contain a static 'Main' method [C:\My Projects\Solution Directory\App.csproj]";

            var diag = parser.ParseLine(line);
            Assert(diag != null, "Expected coordinate-free diagnostic with drive colon and spaced path to be parsed.");
            Assert(diag!.FilePath == @"C:\My Projects\Solution Directory\App.csproj", $"Expected file path 'C:\\My Projects\\Solution Directory\\App.csproj', got '{diag.FilePath}'");
            Assert(diag.LineNumber == 0, $"Expected line 0, got {diag.LineNumber}");
            Assert(diag.ColumnNumber == 0, $"Expected column 0, got {diag.ColumnNumber}");
            Assert(diag.Severity == DiagnosticSeverity.Error, $"Expected severity Error, got {diag.Severity}");
            Assert(diag.Code == "CS5001", $"Expected code CS5001, got {diag.Code}");
            Assert(diag.ProjectPath == @"C:\My Projects\Solution Directory\App.csproj", $"Expected project path, got '{diag.ProjectPath}'");

            // Also verify non-greedy path matching does not consume trailing delimiters with extra colons in message
            string colonLine = @"C:\Source Code\Project\File.cs : error CS0100: Multiple colons in message: part 1: part 2";
            var colonDiag = parser.ParseLine(colonLine);
            Assert(colonDiag != null, "Expected diagnostic with colons in message to parse.");
            Assert(colonDiag!.FilePath == @"C:\Source Code\Project\File.cs", $"Expected file path without trailing delimiters, got '{colonDiag.FilePath}'");
            Assert(colonDiag.Message == "Multiple colons in message: part 1: part 2", $"Expected full message preserved, got '{colonDiag.Message}'");
        }

        static void Test_MSBuildLogParser_ParseLine_SpecialPathCharacters_X86_At_Plus()
        {
            var parser = new MSBuildLogParser();

            string x86Line = @"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Microsoft.Common.CurrentVersion.targets(2301,5): error MSB3245: Could not resolve this reference. [C:\Work@2\My+App\CollationModifier.csproj]";
            var x86Diag = parser.ParseLine(x86Line);
            Assert(x86Diag != null, "Expected (x86) path diagnostic to parse.");
            Assert(x86Diag!.FilePath == @"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Microsoft.Common.CurrentVersion.targets", $"Unexpected FilePath '{x86Diag.FilePath}'");
            Assert(x86Diag.LineNumber == 2301, $"Expected line 2301, got {x86Diag.LineNumber}");
            Assert(x86Diag.ColumnNumber == 5, $"Expected col 5, got {x86Diag.ColumnNumber}");
            Assert(x86Diag.Severity == DiagnosticSeverity.Error, $"Expected Error, got {x86Diag.Severity}");
            Assert(x86Diag.Code == "MSB3245", $"Expected MSB3245, got {x86Diag.Code}");
            Assert(x86Diag.ProjectPath == @"C:\Work@2\My+App\CollationModifier.csproj", $"Unexpected ProjectPath '{x86Diag.ProjectPath}'");

            string atPlusCoordLine = "/home/runner/work/repo@2/src/Collation+Modifier/Program.cs(42,10): warning CS0168: The variable 'ex' is declared but never used [/home/runner/work/repo@2/src/Collation+Modifier/App.csproj]";
            var atPlusDiag = parser.ParseLine(atPlusCoordLine);
            Assert(atPlusDiag != null, "Expected @ and + path diagnostic with coordinates to parse.");
            Assert(atPlusDiag!.FilePath == "/home/runner/work/repo@2/src/Collation+Modifier/Program.cs", $"Unexpected FilePath '{atPlusDiag.FilePath}'");
            Assert(atPlusDiag.LineNumber == 42 && atPlusDiag.ColumnNumber == 10, $"Expected (42,10), got ({atPlusDiag.LineNumber},{atPlusDiag.ColumnNumber})");
            Assert(atPlusDiag.Severity == DiagnosticSeverity.Warning, $"Expected Warning, got {atPlusDiag.Severity}");

            string numericDirLine = @"C:\Build (2022)\Program Files (x86)\Module.cs(18,4): error CS1002: ; expected";
            var numericDirDiag = parser.ParseLine(numericDirLine);
            Assert(numericDirDiag != null, "Expected numeric directory path before coordinates to parse.");
            Assert(numericDirDiag!.FilePath == @"C:\Build (2022)\Program Files (x86)\Module.cs", $"Unexpected FilePath '{numericDirDiag.FilePath}'");
            Assert(numericDirDiag.LineNumber == 18 && numericDirDiag.ColumnNumber == 4, $"Expected (18,4), got ({numericDirDiag.LineNumber},{numericDirDiag.ColumnNumber})");

            string coordFreeSpecialPath = @"C:\Program Files (x86)\dotnet\sdk@8\My+Targets.targets : error NETSDK1045: The current .NET SDK does not support targeting .NET 9.0.";
            var coordFreeDiag = parser.ParseLine(coordFreeSpecialPath);
            Assert(coordFreeDiag != null, "Expected coordinate-free (x86)/@/+ path diagnostic to parse.");
            Assert(coordFreeDiag!.FilePath == @"C:\Program Files (x86)\dotnet\sdk@8\My+Targets.targets", $"Unexpected FilePath '{coordFreeDiag.FilePath}'");
            Assert(coordFreeDiag.LineNumber == 0 && coordFreeDiag.ColumnNumber == 0, "Expected 0 coordinates.");
            Assert(coordFreeDiag.Code == "NETSDK1045", $"Expected NETSDK1045, got {coordFreeDiag.Code}");
        }

        static void Test_MSBuildLogParser_ParseLine_ParallelNodePrefixes_1_And_1Colon7()
        {
            var parser = new MSBuildLogParser();

            string node1Coord = "1>Services/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member [CollationModifier.csproj]";
            var diag1 = parser.ParseLine(node1Coord);
            Assert(diag1 != null, "Expected 1> coordinate diagnostic to parse.");
            Assert(diag1!.FilePath == "Services/DatabaseService.cs", $"Expected 'Services/DatabaseService.cs', got '{diag1.FilePath}'");
            Assert(diag1.LineNumber == 11 && diag1.ColumnNumber == 36, $"Expected (11,36), got ({diag1.LineNumber},{diag1.ColumnNumber})");
            Assert(diag1.Code == "CS0535", $"Expected CS0535, got {diag1.Code}");

            string node1Colon7Coord = "1:7>Views/MainWindow.xaml(15,6,15,24): error MC3074: The tag 'InvalidTag' does not exist in XML namespace [CollationModifier.csproj]";
            var diag17 = parser.ParseLine(node1Colon7Coord);
            Assert(diag17 != null, "Expected 1:7> coordinate diagnostic to parse.");
            Assert(diag17!.FilePath == "Views/MainWindow.xaml", $"Expected 'Views/MainWindow.xaml', got '{diag17.FilePath}'");
            Assert(diag17.LineNumber == 15 && diag17.ColumnNumber == 6, $"Expected (15,6), got ({diag17.LineNumber},{diag17.ColumnNumber})");
            Assert(diag17.Code == "MC3074", $"Expected MC3074, got {diag17.Code}");

            string nodeSpacedCoordFree = @"2>  C:\Program Files (x86)\App\App.csproj : warning NU1701: Package restored using fallback framework.";
            var diagSpaced = parser.ParseLine(nodeSpacedCoordFree);
            Assert(diagSpaced != null, "Expected spaced 2> coordinate-free diagnostic to parse.");
            Assert(diagSpaced!.FilePath == @"C:\Program Files (x86)\App\App.csproj", $"Unexpected FilePath '{diagSpaced.FilePath}'");
            Assert(diagSpaced.Severity == DiagnosticSeverity.Warning, $"Expected Warning, got {diagSpaced.Severity}");
            Assert(diagSpaced.Code == "NU1701", $"Expected NU1701, got {diagSpaced.Code}");

            string nodePrefixFree = "1:7>error NU1101: Unable to find package Bogus.Package.";
            var diagPrefixFree = parser.ParseLine(nodePrefixFree);
            Assert(diagPrefixFree != null, "Expected 1:7> prefix-free NuGet error to parse.");
            Assert(diagPrefixFree!.FilePath == string.Empty, $"Expected empty FilePath, got '{diagPrefixFree.FilePath}'");
            Assert(diagPrefixFree.Severity == DiagnosticSeverity.Error, $"Expected Error, got {diagPrefixFree.Severity}");
            Assert(diagPrefixFree.Code == "NU1101", $"Expected NU1101, got {diagPrefixFree.Code}");
        }

        static void Test_MSBuildLogParser_ParseLine_ThreeAndFourTupleCoordinates()
        {
            var parser = new MSBuildLogParser();

            string threeTuple = "Services/Parser.cs(42,8,20): warning CA1822: Member 'Parse' does not access instance data and can be marked as static [CollationModifier.csproj]";
            var diag3 = parser.ParseLine(threeTuple);
            Assert(diag3 != null, "Expected 3-tuple coordinate diagnostic to parse.");
            Assert(diag3!.FilePath == "Services/Parser.cs", $"Expected 'Services/Parser.cs', got '{diag3.FilePath}'");
            Assert(diag3.LineNumber == 42, $"Expected line 42, got {diag3.LineNumber}");
            Assert(diag3.ColumnNumber == 8, $"Expected col 8, got {diag3.ColumnNumber}");
            Assert(diag3.Severity == DiagnosticSeverity.Warning, $"Expected Warning, got {diag3.Severity}");
            Assert(diag3.Code == "CA1822", $"Expected CA1822, got {diag3.Code}");

            string fourTuple = "Views/MainWindow.xaml(14,6,14,28): error MC3074: The tag 'BadControl' does not exist in XML namespace [CollationModifier.csproj]";
            var diag4 = parser.ParseLine(fourTuple);
            Assert(diag4 != null, "Expected 4-tuple coordinate diagnostic to parse.");
            Assert(diag4!.FilePath == "Views/MainWindow.xaml", $"Expected 'Views/MainWindow.xaml', got '{diag4.FilePath}'");
            Assert(diag4.LineNumber == 14, $"Expected line 14, got {diag4.LineNumber}");
            Assert(diag4.ColumnNumber == 6, $"Expected col 6, got {diag4.ColumnNumber}");
            Assert(diag4.Severity == DiagnosticSeverity.Error, $"Expected Error, got {diag4.Severity}");
            Assert(diag4.Code == "MC3074", $"Expected MC3074, got {diag4.Code}");
        }

        static void Test_MSBuildLogParser_ParseLine_PrefixFreeNuGetAndNetSdkLines()
        {
            var parser = new MSBuildLogParser();

            string nuError = "  error NU1101: Unable to find package NonExistent.Package. No packages exist with this id in source(s): nuget.org";
            var diagNu = parser.ParseLine(nuError);
            Assert(diagNu != null, "Expected prefix-free NU1101 error to parse.");
            Assert(diagNu!.FilePath == string.Empty, $"Expected empty FilePath, got '{diagNu.FilePath}'");
            Assert(diagNu.LineNumber == 0 && diagNu.ColumnNumber == 0, $"Expected (0,0), got ({diagNu.LineNumber},{diagNu.ColumnNumber})");
            Assert(diagNu.Severity == DiagnosticSeverity.Error, $"Expected Error, got {diagNu.Severity}");
            Assert(diagNu.Code == "NU1101", $"Expected NU1101, got {diagNu.Code}");
            Assert(diagNu.Message.Contains("Unable to find package NonExistent.Package"), $"Unexpected message '{diagNu.Message}'");

            string netSdkError = "error NETSDK1045: The current .NET SDK does not support targeting .NET 9.0. [/app/CollationModifier/CollationModifier.csproj]";
            var diagSdk = parser.ParseLine(netSdkError);
            Assert(diagSdk != null, "Expected prefix-free NETSDK1045 error to parse.");
            Assert(diagSdk!.FilePath == string.Empty, $"Expected empty FilePath, got '{diagSdk.FilePath}'");
            Assert(diagSdk.LineNumber == 0 && diagSdk.ColumnNumber == 0, $"Expected (0,0), got ({diagSdk.LineNumber},{diagSdk.ColumnNumber})");
            Assert(diagSdk.Severity == DiagnosticSeverity.Error, $"Expected Error, got {diagSdk.Severity}");
            Assert(diagSdk.Code == "NETSDK1045", $"Expected NETSDK1045, got {diagSdk.Code}");
            Assert(diagSdk.ProjectPath == "/app/CollationModifier/CollationModifier.csproj", $"Unexpected ProjectPath '{diagSdk.ProjectPath}'");

            string nuWarning = "warning NU1701: Package 'LegacyLib 1.0.0' was restored using '.NETFramework,Version=v4.6.1'.";
            var diagWarn = parser.ParseLine(nuWarning);
            Assert(diagWarn != null, "Expected prefix-free NU1701 warning to parse.");
            Assert(diagWarn!.FilePath == string.Empty, $"Expected empty FilePath, got '{diagWarn.FilePath}'");
            Assert(diagWarn.Severity == DiagnosticSeverity.Warning, $"Expected Warning, got {diagWarn.Severity}");
            Assert(diagWarn.Code == "NU1701", $"Expected NU1701, got {diagWarn.Code}");

            // Guard check: prefix-free severity must not be consumed as <file> when message itself contains a colon and secondary code
            string nestedErrorText = "error NU1101: Restore failed: error MSB1003: Inner detail";
            var diagNested = parser.ParseLine(nestedErrorText);
            Assert(diagNested != null, "Expected nested colon prefix-free NU1101 to parse.");
            Assert(diagNested!.FilePath == string.Empty, $"Expected empty FilePath, got '{diagNested.FilePath}'");
            Assert(diagNested.Code == "NU1101", $"Expected outer code NU1101, got {diagNested.Code}");
            Assert(diagNested.Message == "Restore failed: error MSB1003: Inner detail", $"Unexpected message '{diagNested.Message}'");
        }

        static void Test_MSBuildLogParser_ParseLine_McCaAndSyslibCodes()
        {
            var parser = new MSBuildLogParser();

            string mcCoordFree = "Views/MainWindow.xaml : error MC3000: 'Cannot find type' [CollationModifier.csproj]";
            var diagMc = parser.ParseLine(mcCoordFree);
            Assert(diagMc != null, "Expected coordinate-free MC3000 error to parse.");
            Assert(diagMc!.FilePath == "Views/MainWindow.xaml", $"Unexpected FilePath '{diagMc.FilePath}'");
            Assert(diagMc.Severity == DiagnosticSeverity.Error, $"Expected Error, got {diagMc.Severity}");
            Assert(diagMc.Code == "MC3000", $"Expected MC3000, got {diagMc.Code}");

            string caCoordFree = "CSC : warning CA1062: Validate arguments of public methods [CollationModifier.csproj]";
            var diagCa = parser.ParseLine(caCoordFree);
            Assert(diagCa != null, "Expected coordinate-free CA1062 warning to parse.");
            Assert(diagCa!.FilePath == "CSC", $"Expected FilePath 'CSC', got '{diagCa.FilePath}'");
            Assert(diagCa.Severity == DiagnosticSeverity.Warning, $"Expected Warning, got {diagCa.Severity}");
            Assert(diagCa.Code == "CA1062", $"Expected CA1062, got {diagCa.Code}");

            string syslibCoordFree = "Security/Crypto.cs : warning SYSLIB1045: Convert to 'GeneratedRegexAttribute' [CollationModifier.csproj]";
            var diagSyslib = parser.ParseLine(syslibCoordFree);
            Assert(diagSyslib != null, "Expected coordinate-free SYSLIB1045 warning to parse.");
            Assert(diagSyslib!.FilePath == "Security/Crypto.cs", $"Unexpected FilePath '{diagSyslib.FilePath}'");
            Assert(diagSyslib.Severity == DiagnosticSeverity.Warning, $"Expected Warning, got {diagSyslib.Severity}");
            Assert(diagSyslib.Code == "SYSLIB1045", $"Expected SYSLIB1045, got {diagSyslib.Code}");
        }

        static void Test_MSBuildLogParser_ParseLine_SubcategoryWarningsAndErrors()
        {
            var parser = new MSBuildLogParser();

            string coordSubcatWarn = "Views/MainWindow.xaml(22,10): Localization warning MC6000: Invalid localization comment [CollationModifier.csproj]";
            var diagCoordWarn = parser.ParseLine(coordSubcatWarn);
            Assert(diagCoordWarn != null, "Expected coordinate subcategory warning to parse.");
            Assert(diagCoordWarn!.Severity == DiagnosticSeverity.Warning, $"Expected Warning for Localization warning, got {diagCoordWarn.Severity}");
            Assert(diagCoordWarn.Code == "MC6000", $"Expected MC6000, got {diagCoordWarn.Code}");

            string coordSubcatErr = "Views/MainWindow.xaml(12,5): XamlInternalError error MC1000: Unknown build error [CollationModifier.csproj]";
            var diagCoordErr = parser.ParseLine(coordSubcatErr);
            Assert(diagCoordErr != null, "Expected coordinate subcategory error to parse.");
            Assert(diagCoordErr!.Severity == DiagnosticSeverity.Error, $"Expected Error for XamlInternalError error, got {diagCoordErr.Severity}");
            Assert(diagCoordErr.Code == "MC1000", $"Expected MC1000, got {diagCoordErr.Code}");

            string coordFreeSubcatWarn = "CSC : compiler warning CS8002: Referenced assembly 'LegacyLib' does not have a strong name.";
            var diagCoordFreeWarn = parser.ParseLine(coordFreeSubcatWarn);
            Assert(diagCoordFreeWarn != null, "Expected coordinate-free subcategory warning to parse.");
            Assert(diagCoordFreeWarn!.FilePath == "CSC", $"Expected FilePath 'CSC', got '{diagCoordFreeWarn.FilePath}'");
            Assert(diagCoordFreeWarn.Severity == DiagnosticSeverity.Warning, $"Expected Warning for compiler warning, got {diagCoordFreeWarn.Severity}");
            Assert(diagCoordFreeWarn.Code == "CS8002", $"Expected CS8002, got {diagCoordFreeWarn.Code}");

            string multiWordSubcatWarn = "CSC : Command line warning CS2002: Source file 'Program.cs' specified multiple times";
            var diagMultiWarn = parser.ParseLine(multiWordSubcatWarn);
            Assert(diagMultiWarn != null, "Expected multi-word subcategory warning to parse.");
            Assert(diagMultiWarn!.Severity == DiagnosticSeverity.Warning, $"Expected Warning for Command line warning, got {diagMultiWarn.Severity}");
            Assert(diagMultiWarn.Code == "CS2002", $"Expected CS2002, got {diagMultiWarn.Code}");

            string prefixFreeSubcatWarn = "restore warning NU1603: Package dependency resolved to higher version.";
            var diagPrefixFreeWarn = parser.ParseLine(prefixFreeSubcatWarn);
            Assert(diagPrefixFreeWarn != null, "Expected prefix-free subcategory warning to parse.");
            Assert(diagPrefixFreeWarn!.FilePath == string.Empty, $"Expected empty FilePath, got '{diagPrefixFreeWarn.FilePath}'");
            Assert(diagPrefixFreeWarn.Severity == DiagnosticSeverity.Warning, $"Expected Warning for restore warning, got {diagPrefixFreeWarn.Severity}");
            Assert(diagPrefixFreeWarn.Code == "NU1603", $"Expected NU1603, got {diagPrefixFreeWarn.Code}");

            // Verify Program.Main returns 0 on logs with message lines and subcategory warnings
            string tempDir = Path.Combine(Path.GetTempPath(), $"subcat_clean_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string logFile = Path.Combine(tempDir, "clean_with_messages_and_subcat_warnings.log");
                string outputDir = Path.Combine(tempDir, "out");
                File.WriteAllText(logFile, string.Join("\n", new[]
                {
                    "MSBUILD : message MSB1001: Informational build trace.",
                    "CSC : compiler warning CS8002: Referenced assembly 'LegacyLib' does not have a strong name.",
                    "Views/MainWindow.xaml(22,10): Localization warning MC6000: Invalid localization comment [CollationModifier.csproj]",
                    "Build succeeded.",
                    "    2 Warning(s)",
                    "    0 Error(s)"
                }));

                int exitCode = MSBuildDiagnosticPatcher.Program.Main(new[] { logFile, "-o", outputDir });
                Assert(exitCode == 0, $"Expected exit code 0 when only message lines and subcategory warnings exist, got {exitCode}");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_MSBuildLogParser_ParsePerformance_Under10Seconds()
        {
            var parser = new MSBuildLogParser();

            // Generate 20,000 log lines
            var lines = new List<string>(20000);
            for (int i = 0; i < 20000; i++)
            {
                if (i % 20 == 0)
                {
                    lines.Add($"Services/Service{i}.cs({i % 500 + 1},10): error CS0535: 'Service{i}' does not implement interface member 'IService.Method{i}()' [Project.csproj]");
                }
                else if (i % 50 == 0)
                {
                    lines.Add($"Services/Service{i}.cs({i % 500 + 1},5): warning CS0168: The variable 'unused' is declared but never used [Project.csproj]");
                }
                else
                {
                    lines.Add($"   at Microsoft.Build.Execution.BuildEngine.ExecuteTask(Int32 step {i}) in /src/Engine.cs:line {i}");
                }
            }

            string fullLog = string.Join("\n", lines);

            var sw = Stopwatch.StartNew();
            var parsed = parser.ParseText(fullLog);
            sw.Stop();

            Console.WriteLine($"    Parsed 20,000 lines in {sw.ElapsedMilliseconds} ms (Extracted {parsed.Count} diagnostics).");
            Assert(sw.Elapsed.TotalSeconds < 10.0, $"Expected parse duration under 10 seconds, got {sw.Elapsed.TotalSeconds:F2} seconds.");
            Assert(parsed.Count == 1200, $"Expected 1200 diagnostics, got {parsed.Count}.");
        }

        static void Test_MSBuildLogParser_ParseText_DeduplicatesSummaryBlockErrorsAndWarnings()
        {
            var parser = new MSBuildLogParser();
            string firstWarningLine = "  ViewModels/MainViewModel.cs(120,15): warning CS0168: The variable 'ex' is declared but never used [/app/CollationModifier/CollationModifier.csproj]";
            string firstErrorLine = "  Services/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync(string, string, CancellationToken)' [/app/CollationModifier/CollationModifier.csproj]";
            string firstNugetLine = "  /app/CollationModifier/CollationModifier.csproj : error NU1605: Detected package downgrade: Microsoft.Data.SqlClient from 5.1.0 to 5.0.0 [/app/CollationModifier/CollationModifier.csproj]";

            string log = $@"Microsoft (R) Build Engine version 17.8.3+195e7f5a3 for .NET
  Determining projects to restore...
{firstNugetLine}
{firstWarningLine}
{firstErrorLine}

Build FAILED.

    ViewModels/MainViewModel.cs(120,15): warning CS0168: The variable 'ex' is declared but never used [/app/CollationModifier/CollationModifier.csproj]
    /app/CollationModifier/CollationModifier.csproj : error NU1605: Detected package downgrade: Microsoft.Data.SqlClient from 5.1.0 to 5.0.0 [/app/CollationModifier/CollationModifier.csproj]
    Services/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync(string, string, CancellationToken)' [/app/CollationModifier/CollationModifier.csproj]
    1 Warning(s)
    2 Error(s)

Time Elapsed 00:00:02.15
";

            var parsed = parser.ParseText(log);
            Assert(parsed.Count == 3, $"Expected 3 unique diagnostics after collapsing summary duplicates, got {parsed.Count}.");
            Assert(parsed[0].Code == "NU1605" && parsed[0].RawLine == firstNugetLine, "Expected first diagnostic to preserve log order and first RawLine for NU1605.");
            Assert(parsed[1].Code == "CS0168" && parsed[1].Severity == DiagnosticSeverity.Warning && parsed[1].RawLine == firstWarningLine, "Expected second diagnostic to preserve first warning occurrence.");
            Assert(parsed[2].Code == "CS0535" && parsed[2].Severity == DiagnosticSeverity.Error && parsed[2].RawLine == firstErrorLine, "Expected third diagnostic to preserve first CS0535 occurrence.");

            var report = new DiagnosticReport { SourceLogPath = "/tmp/build.log", Diagnostics = parsed };
            Assert(report.ErrorCount == 2, $"Expected ErrorCount 2, got {report.ErrorCount}.");
            Assert(report.WarningCount == 1, $"Expected WarningCount 1, got {report.WarningCount}.");

            var reporter = new ReportGenerator();
            string markdown = reporter.GenerateMarkdownReport(report);
            Assert(markdown.Contains("- **Roslyn Errors**: `2`"), "Expected Markdown summary to report 2 errors.");
            Assert(markdown.Contains("- **Roslyn Warnings**: `1`"), "Expected Markdown summary to report 1 warning.");
            int cs0535Rows = markdown.Split(new[] { "| `CS0535` |" }, StringSplitOptions.None).Length - 1;
            Assert(cs0535Rows == 1, $"Expected exactly 1 CS0535 row in Markdown table, found {cs0535Rows}.");
        }

        static void Test_MSBuildLogParser_ParseText_DeduplicatesAnsiFormattingAndPathSlashes()
        {
            var parser = new MSBuildLogParser();
            string inlineAnsiError = "  Services\\DatabaseService.cs(11,36): \u001b[31;1merror CS0535\u001b[0m: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync()' [C:\\Repo\\CollationModifier\\CollationModifier.csproj]";
            string summaryAnsiError = "    \u001b[31;1mServices/DatabaseService.cs(11,36): error cs0535: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync()' [C:/Repo/CollationModifier/CollationModifier.csproj]\u001b[0m";
            string plainWarning = "ViewModels/MainViewModel.cs(45,9): warning CS0219: The variable 'flag' is assigned but its value is never used [C:/Repo/CollationModifier/CollationModifier.csproj]";
            string summaryAnsiWarning = "  \u001b[33mViewModels\\MainViewModel.cs(45,9): warning CS0219: The variable 'flag' is assigned but its value is never used [C:\\Repo\\CollationModifier\\CollationModifier.csproj]\u001b[0m";

            string log = string.Join("\n", new[]
            {
                inlineAnsiError,
                plainWarning,
                "Build FAILED.",
                summaryAnsiWarning,
                summaryAnsiError
            });

            var parsed = parser.ParseText(log);
            Assert(parsed.Count == 2, $"Expected 2 unique diagnostics across ANSI and slash variants, got {parsed.Count}.");
            Assert(parsed[0].Code == "CS0535" && parsed[0].RawLine == inlineAnsiError, "Expected first error RawLine preserved.");
            Assert(parsed[1].Code == "CS0219" && parsed[1].RawLine == plainWarning, "Expected first warning RawLine preserved.");

            // Ensure ParseLine itself remains stateless for direct callers
            var single1 = parser.ParseLine(inlineAnsiError);
            var single2 = parser.ParseLine(inlineAnsiError);
            Assert(single1 != null && single2 != null, "Expected ParseLine to remain stateless across repeated calls.");
        }

        static void Test_MSBuildLogParser_ParseText_PreservesSameLineDistinctErrorsAndMultiProjectDiagnostics()
        {
            var parser = new MSBuildLogParser();
            string member1Error = "Services/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync(string, string, CancellationToken)' [CollationModifier/CollationModifier.csproj]";
            string member2Error = "Services/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member 'IDatabaseService.RestoreDatabaseAsync(string, string, CancellationToken)' [CollationModifier/CollationModifier.csproj]";
            string sameCoordOtherCode = "Services/DatabaseService.cs(11,36): warning CS1591: Missing XML comment for publicly visible type or member 'DatabaseService' [CollationModifier/CollationModifier.csproj]";
            string sharedFileProjA = "Shared/SqlHelper.cs(22,13): warning CS0168: The variable 'err' is declared but never used [CollationModifier/CollationModifier.csproj]";
            string sharedFileProjB = "Shared/SqlHelper.cs(22,13): warning CS0168: The variable 'err' is declared but never used [CollationModifier.Tests/CollationModifier.Tests.csproj]";

            string log = $@"
  {member1Error}
  {member2Error}
  {sameCoordOtherCode}
  {sharedFileProjA}
Build FAILED.
    {sameCoordOtherCode}
    {member1Error}
    {member2Error}
    {sharedFileProjA}

  {sharedFileProjB}
Build succeeded.
    {sharedFileProjB}
";

            var parsed = parser.ParseText(log);
            Assert(parsed.Count == 5, $"Expected 5 distinct diagnostics (3 same-line distinct + 2 per-project), got {parsed.Count}.");
            Assert(parsed.Count(d => d.Code == "CS0535") == 2, "Expected both same-line CS0535 missing members to be kept.");
            Assert(parsed.Count(d => d.Code == "CS1591") == 1, "Expected same-line warning with distinct code/severity to be kept.");
            Assert(parsed.Count(d => d.Code == "CS0168") == 2, "Expected shared-file diagnostics from distinct ProjectPath entries to be kept per project.");
        }

        static void Test_MSBuildLogParser_ParseLine_And_ParseText_ExtractsMSB3073RunnerErrors()
        {
            var parser = new MSBuildLogParser();

            string linuxCoordLine = "/app/SQLCollationChangeApp/Directory.ConsoleTestRunner.targets(22,5): error MSB3073: Console test runner 'CollationModifier.Tests' failed with exit code 134. [/app/SQLCollationChangeApp/CollationModifier.Tests/CollationModifier.Tests.csproj]";
            var linuxDiag = parser.ParseLine(linuxCoordLine);
            Assert(linuxDiag != null, "Expected coordinate-bearing Linux MSB3073 line to parse.");
            Assert(linuxDiag!.Code == "MSB3073", $"Expected MSB3073, got {linuxDiag.Code}");
            Assert(linuxDiag.Severity == DiagnosticSeverity.Error, $"Expected Error severity, got {linuxDiag.Severity}");
            Assert(linuxDiag.LineNumber == 22 && linuxDiag.ColumnNumber == 5, $"Expected (22,5), got ({linuxDiag.LineNumber},{linuxDiag.ColumnNumber})");
            Assert(linuxDiag.Message.Contains("failed with exit code 134"), $"Unexpected message: {linuxDiag.Message}");
            Assert(linuxDiag.ProjectPath.EndsWith("CollationModifier.Tests.csproj", StringComparison.Ordinal), $"Unexpected ProjectPath: {linuxDiag.ProjectPath}");

            string windowsNodeLine = @"  1:7>D:\a\SQLCollationChangeApp\SQLCollationChangeApp\Directory.ConsoleTestRunner.targets(22,5): error MSB3073: Console test runner 'MSBuildDiagnosticPatcher.Tests' failed with exit code -532462766. [D:\a\SQLCollationChangeApp\SQLCollationChangeApp\MSBuildDiagnosticPatcher.Tests\MSBuildDiagnosticPatcher.Tests.csproj]";
            var winDiag = parser.ParseLine(windowsNodeLine);
            Assert(winDiag != null, "Expected Windows parallel-node MSB3073 line to parse.");
            Assert(winDiag!.Code == "MSB3073", $"Expected MSB3073, got {winDiag.Code}");
            Assert(winDiag.Severity == DiagnosticSeverity.Error, $"Expected Error severity, got {winDiag.Severity}");
            Assert(winDiag.Message.Contains("-532462766"), $"Expected negative Windows crash exit code in message, got {winDiag.Message}");

            string coordFreeLine = "MSBUILD : error MSB3073: Console test runner 'CollationModifier.Tests' failed with exit code 1. [CollationModifier.Tests/CollationModifier.Tests.csproj]";
            var coordFreeDiag = parser.ParseLine(coordFreeLine);
            Assert(coordFreeDiag != null, "Expected coordinate-free MSB3073 line to parse.");
            Assert(coordFreeDiag!.Code == "MSB3073", $"Expected MSB3073, got {coordFreeDiag.Code}");
            Assert(coordFreeDiag.Severity == DiagnosticSeverity.Error, $"Expected Error severity, got {coordFreeDiag.Severity}");

            string duplicatedSummaryLog = $@"
  Running CollationModifier.Tests...
  {linuxCoordLine}

Build FAILED.

    {linuxCoordLine}
    0 Warning(s)
    1 Error(s)
";
            var parsedFromFullLog = parser.ParseText(duplicatedSummaryLog);
            Assert(parsedFromFullLog.Count == 1, $"Expected deduplicated MSB3073 diagnostic count 1, got {parsedFromFullLog.Count}");
            Assert(parsedFromFullLog[0].Code == "MSB3073", $"Expected MSB3073 code, got {parsedFromFullLog[0].Code}");
        }

        // 1.5 AnsiCleaner Tests
        static void Test_AnsiCleaner_Clean_HandlesNullAndEmpty()
        {
            Assert(AnsiCleaner.Clean(null) == string.Empty, "Expected empty string for null input.");
            Assert(AnsiCleaner.Clean(string.Empty) == string.Empty, "Expected empty string for empty input.");
            Assert(AnsiCleaner.Clean("   ") == string.Empty, "Expected empty string for whitespace input.");
            Assert(AnsiCleaner.Clean("\t\r\n") == string.Empty, "Expected empty string for tab/newline input.");
            Assert(AnsiCleaner.Clean("\u001b[0m") == string.Empty, "Expected empty string for escape-only input.");
            Assert(AnsiCleaner.Clean("   \u001b[31m\u001b[0m   ") == string.Empty, "Expected empty string for escaped whitespace input.");
        }

        static void Test_AnsiCleaner_Clean_RemovesColorCodes()
        {
            // Standard 16-color codes & reset
            string basicColor = "\u001b[31mError message\u001b[0m";
            Assert(AnsiCleaner.Clean(basicColor) == "Error message", "Failed standard 16-color stripping.");

            // Bold & bright foreground/background combinations
            string boldColored = "\u001b[1;32;40mBuild: 1 succeeded, 0 failed\u001b[0m";
            Assert(AnsiCleaner.Clean(boldColored) == "Build: 1 succeeded, 0 failed", "Failed multi-attribute SGR stripping.");

            // 256-color palette sequence: ESC[38;5;<n>m
            string color256 = "\u001b[38;5;196mHigh-intensity red warning\u001b[0m";
            Assert(AnsiCleaner.Clean(color256) == "High-intensity red warning", "Failed 256-color sequence stripping.");

            // 24-bit TrueColor RGB sequence: ESC[38;2;<r>;<g>;<b>m
            string rgbColor = "\u001b[38;2;255;128;0mOrange TrueColor output\u001b[0m";
            Assert(AnsiCleaner.Clean(rgbColor) == "Orange TrueColor output", "Failed TrueColor RGB sequence stripping.");

            // Multiple chained style sequences
            string chained = "\u001b[1m\u001b[4m\u001b[33mUnderlined Bold Yellow Warning\u001b[0m";
            Assert(AnsiCleaner.Clean(chained) == "Underlined Bold Yellow Warning", "Failed chained style sequence stripping.");
        }

        static void Test_AnsiCleaner_Clean_RemovesCursorMovementCodes()
        {
            // Cursor Up (A), Down (B), Forward (C), Back (D)
            string cursorRelative = "\u001b[2A\u001b[10CProcessing line...\u001b[3B\u001b[4D";
            Assert(AnsiCleaner.Clean(cursorRelative) == "Processing line...", "Failed cursor movement (A,B,C,D) stripping.");

            // Cursor Position: ESC[<row>;<col>H and ESC[<row>;<col>f
            string cursorAbsolute = "\u001b[12;34HCoordinates line";
            Assert(AnsiCleaner.Clean(cursorAbsolute) == "Coordinates line", "Failed cursor position (H) stripping.");
            string cursorHome = "\u001b[;fHome positioned text";
            Assert(AnsiCleaner.Clean(cursorHome) == "Home positioned text", "Failed cursor home (f) stripping.");

            // Erase in Display (J) and Erase in Line (K)
            string eraseControls = "\u001b[2J\u001b[KCleared screen line text";
            Assert(AnsiCleaner.Clean(eraseControls) == "Cleared screen line text", "Failed erase controls (J, K) stripping.");

            // Device / cursor control private modes: ESC[?25h and ESC[?25l
            string privateModes = "\u001b[?25hLog status: Ready\u001b[?25l";
            Assert(AnsiCleaner.Clean(privateModes) == "Log status: Ready", "Failed private mode escape sequence stripping.");
        }

        static void Test_AnsiCleaner_Clean_PreservesRegularLogTextAndPunctuation()
        {
            // Plain text without ANSI escapes
            string plainText = "  CollationModifier.Tests.Program: Passed  ";
            Assert(AnsiCleaner.Clean(plainText) == "CollationModifier.Tests.Program: Passed", "Failed plain text whitespace trimming.");

            // Complex log line with parentheses, commas, colons, brackets, backslashes
            string complexLog = "C:\\src\\Project\\Services\\DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface [C:\\src\\Project.csproj]";
            Assert(AnsiCleaner.Clean(complexLog) == complexLog, "Corrupted standard log line structure without escapes.");

            // Mixed ANSI escape in the middle of log line
            string mixedLog = "Services/DatabaseService.cs(11,36): \u001b[31;1merror CS0535\u001b[0m: 'DatabaseService' does not implement interface member";
            string expectedClean = "Services/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member";
            Assert(AnsiCleaner.Clean(mixedLog) == expectedClean, "Failed inline ANSI escape sequence removal in log line.");
        }

        // 2. TestExecutionLogParser Tests
        static void Test_TestExecutionLogParser_ParseCustomRunner()
        {
            var parser = new TestExecutionLogParser();
            string log = @"
=== Running CollationModifier Unit Tests ===
FAIL: MainViewModelTestsRunner - System.Exception: Assertion Failed: Enqueueing 1000 log entries took too long, calling threads were blocked!
   at CollationModifier.Tests.Program.Assert(Boolean condition, String message) in /app/Tests/Program.cs:line 230
   at CollationModifier.Tests.Program.TestHighFrequencyConcurrentLoggingWithoutDataLoss() in /app/Tests/Program.cs:line 140
PASS: TestFlushOnDispose
";

            var failures = parser.ParseText(log);
            Assert(failures.Count == 1, $"Expected 1 failure, got {failures.Count}");
            Assert(failures[0].TestClass == "MainViewModelTestsRunner", $"Expected class MainViewModelTestsRunner, got '{failures[0].TestClass}'");
            Assert(failures[0].AssertionFailureMessage.Contains("Enqueueing 1000 log entries took too long"), "Expected failure message to be extracted.");
            Assert(failures[0].StackTrace.Contains("at CollationModifier.Tests.Program.Assert"), "Expected stack trace to be extracted.");
        }

        static void Test_TestExecutionLogParser_ParseDotnetTest()
        {
            var parser = new TestExecutionLogParser();
            string log = @"
Starting test execution, please wait...
Failed MainViewModelTests.ProcessCollationChangeAsync_UpdatesCollationInMemory [45 ms]
  Error Message:
   Assertion Failed: Expected status ready
  Stack Trace:
   at CollationModifier.Tests.MainViewModelTests.ProcessCollationChangeAsync_UpdatesCollationInMemory() in /app/Tests.cs:line 80
Passed MainViewModelTests.TestConnectionAsync [12 ms]

Total tests: 2. Passed: 1. Failed: 1. Skipped: 0.
";

            var failures = parser.ParseText(log);
            Assert(failures.Count == 1, $"Expected 1 failure, got {failures.Count}");
            Assert(failures[0].TestClass == "MainViewModelTests", $"Expected MainViewModelTests, got '{failures[0].TestClass}'");
            Assert(failures[0].TestMethod == "ProcessCollationChangeAsync_UpdatesCollationInMemory", $"Expected method name, got '{failures[0].TestMethod}'");
            Assert(failures[0].AssertionFailureMessage.Contains("Expected status ready"), "Expected error message");
            Assert(failures[0].StackTrace.Contains("at CollationModifier.Tests.MainViewModelTests"), "Expected stack trace");
        }

        static void Test_TestExecutionLogParser_ParseDotnetTest_ConsecutiveFailuresWithMultiLineStackTrace()
        {
            var parser = new TestExecutionLogParser();
            string failure1 = @"Failed MainViewModelTests.ProcessCollationChangeAsync_UpdatesCollationInMemory [45 ms]
  Error Message:
   Assertion Failed: Expected status ready
  Stack Trace:
   at CollationModifier.Tests.MainViewModelTests.ProcessCollationChangeAsync_UpdatesCollationInMemory() in /app/Tests.cs:line 80
   at CollationModifier.Tests.MainViewModelTests.RunAsync() in /app/Tests.cs:line 120
   at System.Threading.Tasks.Task.Execute() in /runtime/Task.cs:line 450";

            string failure2 = @"Failed DatabaseServiceTests.AlterCollationAsync [60 ms]
  Error Message:
   Assertion Failed: Database was not put in SINGLE_USER mode
  Stack Trace:
   at CollationModifier.Tests.DatabaseServiceTests.AlterCollationAsync() in /app/DbTests.cs:line 150
   at CollationModifier.Tests.DatabaseServiceTests.RunAsync() in /app/DbTests.cs:line 200";

            string log = $@"
Starting test execution, please wait...
{failure1}
{failure2}
Passed MainViewModelTests.TestConnectionAsync [12 ms]

Total tests: 3. Passed: 1. Failed: 2. Skipped: 0.
";

            // Parse consecutive failures together
            var failures = parser.ParseText(log);
            Assert(failures.Count == 2, $"Expected 2 failures, got {failures.Count}");

            // Parse individual failures in isolation
            var singleFailure1 = parser.ParseText(failure1);
            var singleFailure2 = parser.ParseText(failure2);
            Assert(singleFailure1.Count == 1, "Expected single failure 1 to parse.");
            Assert(singleFailure2.Count == 1, "Expected single failure 2 to parse.");

            // Verify first failure properties and multi-line stack trace
            Assert(failures[0].TestClass == "MainViewModelTests", $"Expected MainViewModelTests, got '{failures[0].TestClass}'");
            Assert(failures[0].TestMethod == "ProcessCollationChangeAsync_UpdatesCollationInMemory", $"Expected method name, got '{failures[0].TestMethod}'");
            Assert(failures[0].AssertionFailureMessage.Contains("Expected status ready"), "Expected error message for failure 1");
            Assert(failures[0].StackTrace.Contains("ProcessCollationChangeAsync_UpdatesCollationInMemory") &&
                   failures[0].StackTrace.Contains("RunAsync") &&
                   failures[0].StackTrace.Contains("Task.Execute"),
                   "Expected multi-line stack trace with all 3 frames for failure 1");

            // Verify second failure properties and multi-line stack trace
            Assert(failures[1].TestClass == "DatabaseServiceTests", $"Expected DatabaseServiceTests, got '{failures[1].TestClass}'");
            Assert(failures[1].TestMethod == "AlterCollationAsync", $"Expected AlterCollationAsync, got '{failures[1].TestMethod}'");
            Assert(failures[1].AssertionFailureMessage.Contains("Database was not put in SINGLE_USER mode"), "Expected error message for failure 2");
            Assert(failures[1].StackTrace.Contains("AlterCollationAsync") &&
                   failures[1].StackTrace.Contains("RunAsync"),
                   "Expected multi-line stack trace with all frames for failure 2");

            // Assert that the parser extracts identical TestFailure fields for consecutive dotnet test failures vs isolated parsing
            Assert(failures[0].TestClass == singleFailure1[0].TestClass, "TestClass must be identical");
            Assert(failures[0].TestMethod == singleFailure1[0].TestMethod, "TestMethod must be identical");
            Assert(failures[0].AssertionFailureMessage == singleFailure1[0].AssertionFailureMessage, "AssertionFailureMessage must be identical");
            Assert(failures[0].StackTrace == singleFailure1[0].StackTrace, "StackTrace must be identical");
            Assert(failures[0].RawLine == singleFailure1[0].RawLine, "RawLine must be identical");

            Assert(failures[1].TestClass == singleFailure2[0].TestClass, "TestClass must be identical");
            Assert(failures[1].TestMethod == singleFailure2[0].TestMethod, "TestMethod must be identical");
            Assert(failures[1].AssertionFailureMessage == singleFailure2[0].AssertionFailureMessage, "AssertionFailureMessage must be identical");
            Assert(failures[1].StackTrace == singleFailure2[0].StackTrace, "StackTrace must be identical");
            Assert(failures[1].RawLine == singleFailure2[0].RawLine, "RawLine must be identical");

            // Also test identical consecutive failures to verify field equivalence across consecutive identical failures
            string identicalLog = $"{failure1}\n{failure1}";
            var identicalFailures = parser.ParseText(identicalLog);
            Assert(identicalFailures.Count == 2, $"Expected 2 failures, got {identicalFailures.Count}");
            Assert(identicalFailures[0].TestClass == identicalFailures[1].TestClass, "Consecutive identical failures must have identical TestClass");
            Assert(identicalFailures[0].TestMethod == identicalFailures[1].TestMethod, "Consecutive identical failures must have identical TestMethod");
            Assert(identicalFailures[0].AssertionFailureMessage == identicalFailures[1].AssertionFailureMessage, "Consecutive identical failures must have identical AssertionFailureMessage");
            Assert(identicalFailures[0].StackTrace == identicalFailures[1].StackTrace, "Consecutive identical failures must have identical StackTrace");
            Assert(identicalFailures[0].RawLine == identicalFailures[1].RawLine, "Consecutive identical failures must have identical RawLine");
        }

        static void Test_TestExecutionLogParser_ParseBracketFail()
        {
            var parser = new TestExecutionLogParser();
            string log = "  [FAIL] DatabaseServiceTests.AlterCollationAsync: Database was not put in SINGLE_USER mode";

            var failures = parser.ParseText(log);
            Assert(failures.Count == 1, $"Expected 1 failure, got {failures.Count}");
            Assert(failures[0].TestClass == "DatabaseServiceTests", $"Expected DatabaseServiceTests, got {failures[0].TestClass}");
            Assert(failures[0].TestMethod == "AlterCollationAsync", $"Expected AlterCollationAsync, got {failures[0].TestMethod}");
            Assert(failures[0].AssertionFailureMessage.Contains("Database was not put in SINGLE_USER mode"), "Expected failure message");
        }

        static void Test_TestExecutionLogParser_ParseUnhandledDotnetCrash()
        {
            var parser = new TestExecutionLogParser();
            string log = @"
=== Running CollationModifier Unit Tests ===
  [PASS] MainViewModel_SetStatus_UpdatesProperties
Unhandled exception. System.InvalidOperationException: Unhandled async void failure on UI thread
   at System.Threading.Tasks.Task.<>c.<ThrowAsync>b__128_0(Object state)
   at CollationModifier.ViewModels.MainViewModel.<ExecuteBrokenCommand>d__42.MoveNext() in /app/CollationModifier/ViewModels/MainViewModel.cs:line 312
--- End of stack trace from previous location ---
   at CollationModifier.Tests.MainViewModelTests.RunBrokenScenario() in /app/CollationModifier.Tests/MainViewModelTests.cs:line 890
Unhandled Exception: System.NullReferenceException: Object reference not set to an instance of an object.
   at CollationModifier.Program.Main(String[] args) in C:\src\CollationModifier\Program.cs:line 24
";

            var failures = parser.ParseText(log);
            Assert(failures.Count == 2, $"Expected 2 crash failures ('Unhandled exception.' and 'Unhandled Exception:'), got {failures.Count}");

            // First crash: Unhandled exception.
            Assert(failures[0].TestClass == "CollationModifier.ViewModels.MainViewModel", $"Expected user class from async frame, got '{failures[0].TestClass}'");
            Assert(failures[0].TestMethod == "ExecuteBrokenCommand", $"Expected async method ExecuteBrokenCommand, got '{failures[0].TestMethod}'");
            Assert(failures[0].AssertionFailureMessage.Contains("Unhandled async void failure on UI thread"), "Expected crash exception message.");
            Assert(failures[0].StackTrace.Contains("ExecuteBrokenCommand") &&
                   failures[0].StackTrace.Contains("--- End of stack trace from previous location ---") &&
                   failures[0].StackTrace.Contains("RunBrokenScenario"),
                   "Expected complete stack trace across async location boundary.");

            // Second crash: Unhandled Exception:
            Assert(failures[1].TestClass == "CollationModifier.Program", $"Expected CollationModifier.Program, got '{failures[1].TestClass}'");
            Assert(failures[1].TestMethod == "Main", $"Expected Main, got '{failures[1].TestMethod}'");
            Assert(failures[1].AssertionFailureMessage.Contains("Object reference not set to an instance of an object."), "Expected NullReferenceException message.");
            Assert(failures[1].StackTrace.Contains("at CollationModifier.Program.Main"), "Expected stack trace for second crash.");
        }

        static void Test_TestExecutionLogParser_ParseMultilineAndInnerExceptionChain()
        {
            var parser = new TestExecutionLogParser();
            string log = @"
  [FAIL] MainViewModelTests.ConnectAsync_WithNestedException - System.InvalidOperationException: High-level connection workflow failed
Expected: IsConnected == True
Actual:   IsConnected == False
 ---> System.Data.Common.DbException: Login failed for user 'sa'.
Server rejected credentials on port 1433.
   at CollationModifier.Services.DatabaseService.OpenConnectionAsync() in /app/DatabaseService.cs:line 77
--- End of stack trace from previous location ---
   at CollationModifier.ViewModels.MainViewModel.ConnectAsync() in /app/MainViewModel.cs:line 145
   --- End of inner exception stack trace ---
   at CollationModifier.Tests.MainViewModelTests.ConnectAsync_WithNestedException() in /app/MainViewModelTests.cs:line 520
  [PASS] MainViewModelTests.Disconnect_ResetsState
";

            var failures = parser.ParseText(log);
            Assert(failures.Count == 1, $"Expected 1 failure, got {failures.Count}");

            var f = failures[0];
            Assert(f.TestClass == "MainViewModelTests", $"Expected MainViewModelTests, got '{f.TestClass}'");
            Assert(f.TestMethod == "ConnectAsync_WithNestedException", $"Expected ConnectAsync_WithNestedException, got '{f.TestMethod}'");
            Assert(f.AssertionFailureMessage.Contains("High-level connection workflow failed"), "Missing outer message");
            Assert(f.AssertionFailureMessage.Contains("Expected: IsConnected == True") && f.AssertionFailureMessage.Contains("Actual:   IsConnected == False"), "Missing multiline Expected/Actual lines");
            Assert(f.AssertionFailureMessage.Contains("---> System.Data.Common.DbException: Login failed for user 'sa'."), "Missing ---> inner exception header");
            Assert(f.AssertionFailureMessage.Contains("Server rejected credentials on port 1433."), "Missing multiline inner exception continuation");

            Assert(f.StackTrace.Contains("OpenConnectionAsync") &&
                   f.StackTrace.Contains("--- End of stack trace from previous location ---") &&
                   f.StackTrace.Contains("MainViewModel.ConnectAsync") &&
                   f.StackTrace.Contains("--- End of inner exception stack trace ---") &&
                   f.StackTrace.Contains("ConnectAsync_WithNestedException"),
                   $"Expected all inner, async, and outer stack frames in StackTrace, got:\n{f.StackTrace}");
        }

        static void Test_TestExecutionLogParser_ParseVsTestSubMillisecondParameterizedAndMultiline()
        {
            var parser = new TestExecutionLogParser();
            string log = @"
Starting test execution, please wait...
A total of 1 test files matched the specified pattern.
  Failed CollationModifier.Tests.ParserSuite.ParseFile_WithOptions(fileName: ""build.log"", threshold: 1.5, tags: ""[fast, ci]"") [< 1 ms]
  Error Message:
   Assert.Equal() Failure: Strings differ
   Expected: ""SQL_Latin1_General_CP1_CI_AS""
   Actual:   ""Latin1_General_BIN""
   ---> System.FormatException: Collation metadata mismatch
  Stack Trace:
     at CollationModifier.Tests.ParserSuite.VerifyCollationAsync(String actual) in /app/ParserSuite.cs:line 42
  --- End of stack trace from previous location ---
     at CollationModifier.Tests.ParserSuite.ParseFile_WithOptions(String fileName, Double threshold, String tags) in /app/ParserSuite.cs:line 88
  Standard Output Messages:
   Debug trace line that should not corrupt stack trace

  Failed CollationModifier.Tests.GenericSuite.ValidateValue<System.String, System.Int32>(input: ""a | b"", count: 2) [1 s 15 ms]
  Error Message:
   Expected count 2 to match actual count 0
  Stack Trace:
     at CollationModifier.Tests.GenericSuite.InnerCheck() in /app/GenericSuite.cs:line 19
   ----- Inner Stack Trace -----
     at CollationModifier.Tests.GenericSuite.ValidateValue[T1,T2](T1 input, T2 count) in /app/GenericSuite.cs:line 33

Failed!  - Failed:     2, Passed:     5, Skipped:     0, Total:     7, Duration: 1 s - CollationModifier.Tests.dll (net8.0)
";

            var failures = parser.ParseText(log);
            Assert(failures.Count == 2, $"Expected 2 VSTest failures (ignoring 'Failed!' summary line), got {failures.Count}");

            Assert(failures[0].TestClass == "CollationModifier.Tests.ParserSuite", $"Expected CollationModifier.Tests.ParserSuite, got '{failures[0].TestClass}'");
            Assert(failures[0].TestMethod == "ParseFile_WithOptions(fileName: \"build.log\", threshold: 1.5, tags: \"[fast, ci]\")",
                $"Unexpected parameterized TestMethod: '{failures[0].TestMethod}'");
            Assert(failures[0].AssertionFailureMessage.Contains("Assert.Equal() Failure: Strings differ") &&
                   failures[0].AssertionFailureMessage.Contains("Expected: \"SQL_Latin1_General_CP1_CI_AS\"") &&
                   failures[0].AssertionFailureMessage.Contains("Actual:   \"Latin1_General_BIN\"") &&
                   failures[0].AssertionFailureMessage.Contains("---> System.FormatException: Collation metadata mismatch"),
                   $"Expected full multiline VSTest Error Message, got:\n{failures[0].AssertionFailureMessage}");
            Assert(failures[0].StackTrace.Contains("VerifyCollationAsync") &&
                   failures[0].StackTrace.Contains("--- End of stack trace from previous location ---") &&
                   failures[0].StackTrace.Contains("ParseFile_WithOptions") &&
                   !failures[0].StackTrace.Contains("Debug trace line"),
                   $"Expected complete VSTest async stack frames without stdout pollution, got:\n{failures[0].StackTrace}");

            Assert(failures[1].TestClass == "CollationModifier.Tests.GenericSuite", $"Expected CollationModifier.Tests.GenericSuite, got '{failures[1].TestClass}'");
            Assert(failures[1].TestMethod.StartsWith("ValidateValue<System.String, System.Int32>("), $"Expected generic parameterized method, got '{failures[1].TestMethod}'");
            Assert(failures[1].StackTrace.Contains("InnerCheck") && failures[1].StackTrace.Contains("ValidateValue"), "Expected all frames in second VSTest failure.");
        }

        static void Test_TestExecutionLogParser_ParseCustomSuites_ExactFailureCountsAndStackTraces()
        {
            var parser = new TestExecutionLogParser();
            string log = @"
=== Running CollationModifier Unit Tests ===

=== Running GlobalExceptionHandler & Centralized WPF Exception Pipeline Tests ===
  [FAIL] GlobalExceptionHandlerTests.Test_DispatcherUnhandledException_LogsToLoggerService_AndContinuesWhenUserChoosesYes - System.InvalidOperationException: Assertion failed: Prompt should display the error message
   at CollationModifier.Tests.GlobalExceptionHandlerTests.Assert(Boolean condition, String message) in /app/CollationModifier.Tests/GlobalExceptionHandlerTests.cs:line 350
   at CollationModifier.Tests.GlobalExceptionHandlerTests.Test_DispatcherUnhandledException_LogsToLoggerService_AndContinuesWhenUserChoosesYes() in /app/CollationModifier.Tests/GlobalExceptionHandlerTests.cs:line 105
PASS: Test_DispatcherUnhandledException_LogsToLoggerService_AndInitiatesShutdownWhenUserChoosesNo
PASS: Test_FatalExceptions_AreNotSuppressed_AndLoggedAsFatal
PASS: Test_SqlCredentialsAndPasswords_AreSanitizedInDialog
PASS: Test_AppDomainUnhandledException_LogsStackTraceAndFlushesWithin5Seconds
PASS: Test_UnobservedTaskException_LogsAndMarksObserved
PASS: Test_AppXamlCs_ConfigurationAndRegistrationVerification

=== Running MainViewModel & Pre-flight Validation Tests ===
  [FAIL] MainViewModelTests.ConnectAsync_UpdatesIsConnectedState_OnSuccessAndFailure - System.InvalidOperationException: Assertion failed: Expected IsConnected true
   at CollationModifier.Tests.MainViewModelTestsRunner.ConnectAsync_Test() in /app/CollationModifier.Tests/MainViewModelTests.cs:line 665
  [PASS] Disconnect_ResetsConnectionState_ClearsDatabases_And_EnablesConnectionParameters

Test Run Finished: MainViewModel tests completed.

TEST SUITE FAILED with 2 failures.
";

            var failures = parser.ParseText(log);
            Assert(failures.Count == 2, $"Expected exact failure count 2 without duplicate wrapper failures, got {failures.Count}");
            Assert(failures[0].TestClass == "GlobalExceptionHandlerTests", $"Expected GlobalExceptionHandlerTests, got '{failures[0].TestClass}'");
            Assert(failures[0].TestMethod == "Test_DispatcherUnhandledException_LogsToLoggerService_AndContinuesWhenUserChoosesYes", $"Unexpected method '{failures[0].TestMethod}'");
            Assert(!string.IsNullOrWhiteSpace(failures[0].StackTrace), "Expected GlobalExceptionHandlerTests stack trace to be populated.");

            Assert(failures[1].TestClass == "MainViewModelTests", $"Expected MainViewModelTests, got '{failures[1].TestClass}'");
            Assert(failures[1].TestMethod == "ConnectAsync_UpdatesIsConnectedState_OnSuccessAndFailure", $"Unexpected method '{failures[1].TestMethod}'");
            Assert(!string.IsNullOrWhiteSpace(failures[1].StackTrace), "Expected MainViewModelTests stack trace to be populated.");

            // Verify MSBuildDiagnosticPatcher.Tests logs containing embedded PrintConsoleSummary banners report exact FailureCount
            string patcherSuiteLog = @"
=================================================
 MSBuild Log Diagnostic & Patch Generator Report
=================================================
 Source Log:       /tmp/test_failure.log
[Test Failures]
  [FAIL] GreeterTests.TestGreeting: Expected 'Hello' but was null
=================================================
  [PASS] Program_Main_ReturnsExitCode1_WhenTestFailuresExist
  [FAIL] Program.Workflow_PostMergeBuildVerification - System.Exception: Assertion Failed: Missing workflow step
   at MSBuildDiagnosticPatcher.Tests.Program.Assert(Boolean condition, String message) in /app/MSBuildDiagnosticPatcher.Tests/Program.cs:line 130
";
            var patcherSuiteFailures = parser.ParseText(patcherSuiteLog);
            Assert(patcherSuiteFailures.Count == 1, $"Expected exact failure count 1 for MSBuildDiagnosticPatcher.Tests log, got {patcherSuiteFailures.Count}");
            Assert(patcherSuiteFailures[0].TestClass == "Program", $"Expected Program, got '{patcherSuiteFailures[0].TestClass}'");
            Assert(patcherSuiteFailures[0].TestMethod == "Workflow_PostMergeBuildVerification", $"Unexpected method '{patcherSuiteFailures[0].TestMethod}'");
            Assert(patcherSuiteFailures[0].StackTrace.Contains("at MSBuildDiagnosticPatcher.Tests.Program.Assert"), "Expected stack trace for MSBuildDiagnosticPatcher.Tests failure.");
        }

        static void Test_TestExecutionLogParser_ParsePerformance_Under10Seconds()
        {
            var parser = new TestExecutionLogParser();
            var lines = new List<string>(20500);
            for (int i = 0; i < 20000; i++)
            {
                if (i % 500 == 0)
                {
                    lines.Add($"  Failed Suite.Tests.ParamTest(index: {i}, label: \"item.value\") [< 1 ms]");
                    lines.Add("  Error Message:");
                    lines.Add($"   Expected: {i}");
                    lines.Add($"   Actual:   {i + 1}");
                    lines.Add("  Stack Trace:");
                    lines.Add($"     at Suite.Tests.ParamTest(Int32 index, String label) in /src/Tests.cs:line {i % 300 + 1}");
                }
                else
                {
                    lines.Add($"  [PASS] HealthyTest_{i}");
                }
            }

            string fullLog = string.Join("\n", lines);
            var sw = Stopwatch.StartNew();
            var failures = parser.ParseText(fullLog);
            sw.Stop();

            Console.WriteLine($"    TestExecutionLogParser parsed {lines.Count} lines in {sw.ElapsedMilliseconds} ms (Extracted {failures.Count} failures).");
            Assert(sw.Elapsed.TotalSeconds < 10.0, $"Expected parse duration under 10 seconds, got {sw.Elapsed.TotalSeconds:F2} seconds.");
            Assert(failures.Count == 40, $"Expected 40 failures, got {failures.Count}.");
        }

        static void Test_TestExecutionLogParser_BlankLineRun80000_ParsesLinearlyUnder2Seconds()
        {
            var parser = new TestExecutionLogParser();
            var sb = new StringBuilder(90000);
            sb.AppendLine("[FAIL] ExampleTests.SampleCase - marker");
            for (int i = 0; i < 80000; i++)
            {
                sb.AppendLine();
            }
            sb.AppendLine("   at ExampleTests.SampleCase()");

            string log = sb.ToString();
            var sw = Stopwatch.StartNew();
            var failures = parser.ParseText(log);
            sw.Stop();

            Console.WriteLine($"    TestExecutionLogParser parsed 80000-blank-line failure log in {sw.ElapsedMilliseconds} ms.");
            Assert(sw.Elapsed.TotalSeconds < 2.0, $"Expected 80000 blank-line parse duration under 2 seconds, got {sw.Elapsed.TotalSeconds:F2} seconds.");
            Assert(failures.Count == 1, $"Expected 1 failure, got {failures.Count}.");
            Assert(failures[0].TestClass == "ExampleTests", $"Expected TestClass 'ExampleTests', got '{failures[0].TestClass}'.");
            Assert(failures[0].TestMethod == "SampleCase", $"Expected TestMethod 'SampleCase', got '{failures[0].TestMethod}'.");
            Assert(failures[0].AssertionFailureMessage == "marker", $"Expected AssertionFailureMessage 'marker', got '{failures[0].AssertionFailureMessage}'.");
            Assert(string.IsNullOrEmpty(failures[0].StackTrace), $"Expected StackTrace beyond MaxFailureLookaheadLines cap ({TestExecutionLogParser.MaxFailureLookaheadLines}) to be omitted cleanly, got '{failures[0].StackTrace}'.");
        }

        static void Test_TestExecutionLogParser_BlankLineLookaheadJumpAndCap_PreservesEdgeCases()
        {
            var parser = new TestExecutionLogParser();

            // 1. Multiple failures with blank-line runs within MaxFailureLookaheadLines must scale linearly AND preserve stack frames
            int blankRunWithinCap = TestExecutionLogParser.MaxFailureLookaheadLines - 10;
            var withinCapBuilder = new StringBuilder();
            const int failureBlockCount = 20;
            for (int f = 0; f < failureBlockCount; f++)
            {
                withinCapBuilder.AppendLine($"[FAIL] ExampleTests.WithinCap_{f} - marker {f}");
                for (int b = 0; b < blankRunWithinCap; b++)
                {
                    withinCapBuilder.AppendLine();
                }
                withinCapBuilder.AppendLine($"   at ExampleTests.WithinCap_{f}() in /src/ExampleTests.cs:line {f + 10}");
            }

            string withinCapLog = withinCapBuilder.ToString();
            var sw = Stopwatch.StartNew();
            var withinCapFailures = parser.ParseText(withinCapLog);
            sw.Stop();

            Console.WriteLine($"    TestExecutionLogParser parsed {failureBlockCount} within-cap blank-line blocks ({failureBlockCount * blankRunWithinCap} blanks) in {sw.ElapsedMilliseconds} ms.");
            Assert(sw.Elapsed.TotalSeconds < 2.0, $"Expected within-cap multi-block blank-line parse under 2 seconds, got {sw.Elapsed.TotalSeconds:F2} seconds.");
            Assert(withinCapFailures.Count == failureBlockCount, $"Expected {failureBlockCount} failures, got {withinCapFailures.Count}.");
            for (int f = 0; f < failureBlockCount; f++)
            {
                Assert(withinCapFailures[f].TestMethod == $"WithinCap_{f}", $"Expected WithinCap_{f}, got '{withinCapFailures[f].TestMethod}'.");
                Assert(withinCapFailures[f].StackTrace.Contains($"at ExampleTests.WithinCap_{f}()"), $"Expected stack frame preserved after {blankRunWithinCap} blank lines for failure {f}.");
            }

            // 2. Preserve multi-line assertions, inner exception chains (--->), async stack boundaries (--- End of ...), and trailing blanks before [PASS] or EOF
            string edgeCasesLog = @"
  [FAIL] ExampleTests.ComplexChain - Outer failure summary
Expected: ""alpha""
Actual:   ""beta""


 ---> System.InvalidOperationException: Inner failure message
Inner continuation detail


   at ExampleTests.InnerHelperAsync() in /src/ExampleTests.cs:line 42

--- End of stack trace from previous location ---

   --- End of inner exception stack trace ---

   at ExampleTests.ComplexChain() in /src/ExampleTests.cs:line 99


  [PASS] ExampleTests.PassingNeighbor
  [FAIL] ExampleTests.TrailingEofCase - Trailing blanks before EOF
   at ExampleTests.TrailingEofCase() in /src/ExampleTests.cs:line 120



";
            var edgeFailures = parser.ParseText(edgeCasesLog);
            Assert(edgeFailures.Count == 2, $"Expected 2 failures in edge-case log, got {edgeFailures.Count}.");
            Assert(edgeFailures[0].AssertionFailureMessage.Contains("Outer failure summary") &&
                   edgeFailures[0].AssertionFailureMessage.Contains("Expected: \"alpha\"") &&
                   edgeFailures[0].AssertionFailureMessage.Contains("Actual:   \"beta\"") &&
                   edgeFailures[0].AssertionFailureMessage.Contains("---> System.InvalidOperationException: Inner failure message") &&
                   edgeFailures[0].AssertionFailureMessage.Contains("Inner continuation detail"),
                   $"Expected full multi-line and inner exception message, got:\n{edgeFailures[0].AssertionFailureMessage}");
            Assert(edgeFailures[0].StackTrace.Contains("at ExampleTests.InnerHelperAsync()") &&
                   edgeFailures[0].StackTrace.Contains("--- End of stack trace from previous location ---") &&
                   edgeFailures[0].StackTrace.Contains("--- End of inner exception stack trace ---") &&
                   edgeFailures[0].StackTrace.Contains("at ExampleTests.ComplexChain()"),
                   $"Expected full stack trace across blank lines and async/inner boundaries, got:\n{edgeFailures[0].StackTrace}");
            Assert(edgeFailures[1].TestMethod == "TrailingEofCase" &&
                   edgeFailures[1].StackTrace.Contains("at ExampleTests.TrailingEofCase()"),
                   "Expected trailing EOF failure and stack trace to be preserved.");

            // 3. Streaming lookahead cap enforcement on both custom-runner and VSTest oversized blocks, plus clean recovery for subsequent failures
            int cap = TestExecutionLogParser.MaxFailureLookaheadLines;
            var streamedFailures = new List<TestFailure>();
            using (var trackingReader = new BoundedLookaheadTrackingReader(cap, streamedFailures))
            {
                var lineReader = new PeekableLineReader(trackingReader);
                parser.ParseFromReader(ref lineReader, streamedFailures);

                Assert(trackingReader.MaxLinesReadBeforeFirstFailureEmitted == cap + 1,
                    $"Expected custom failure lookahead to read at most cap + 1 ({cap + 1}) lines before emitting failure, got {trackingReader.MaxLinesReadBeforeFirstFailureEmitted}.");
                Assert(trackingReader.MaxLinesReadDuringSecondFailure <= cap + 1,
                    $"Expected VSTest failure block to read at most cap + 1 ({cap + 1}) lines before emitting failure, got {trackingReader.MaxLinesReadDuringSecondFailure}.");
                Assert(streamedFailures.Count == 3, $"Expected 3 failures (oversized custom, oversized VSTest, and recovery failure), got {streamedFailures.Count}.");
                Assert(streamedFailures[0].TestMethod == "OversizedBlankRun", $"Unexpected first failure '{streamedFailures[0].TestMethod}'.");
                Assert(streamedFailures[1].TestMethod == "OversizedVstestError", $"Unexpected second failure '{streamedFailures[1].TestMethod}'.");
                int vstestErrorLineCount = streamedFailures[1].AssertionFailureMessage.Split('\n').Length;
                Assert(vstestErrorLineCount <= cap, $"Expected VSTest error message line count <= {cap}, got {vstestErrorLineCount}.");
                Assert(streamedFailures[2].TestMethod == "RecoveredAfterCaps" &&
                       streamedFailures[2].StackTrace.Contains("at ExampleTests.RecoveredAfterCaps()"),
                       "Expected parser to recover cleanly after capped failure blocks.");
            }
        }

        private sealed class BoundedLookaheadTrackingReader : TextReader
        {
            private readonly int _cap;
            private readonly List<TestFailure> _observedResults;
            private int _index;
            private int _secondFailureHeaderReadCount = -1;
            public int LinesRead { get; private set; }
            public int MaxLinesReadBeforeFirstFailureEmitted { get; private set; }
            public int MaxLinesReadDuringSecondFailure { get; private set; }

            public BoundedLookaheadTrackingReader(int cap, List<TestFailure> observedResults)
            {
                _cap = cap;
                _observedResults = observedResults;
            }

            public override string? ReadLine()
            {
                int current = _index++;
                LinesRead++;

                if (_observedResults.Count == 0)
                {
                    MaxLinesReadBeforeFirstFailureEmitted = LinesRead;
                }

                int blankRunEnd = _cap * 3;
                if (current == blankRunEnd + 2)
                {
                    _secondFailureHeaderReadCount = LinesRead;
                }
                else if (_secondFailureHeaderReadCount > 0 && _observedResults.Count == 1)
                {
                    MaxLinesReadDuringSecondFailure = LinesRead - _secondFailureHeaderReadCount;
                }

                if (current == 0)
                {
                    return "[FAIL] ExampleTests.OversizedBlankRun - marker";
                }

                if (current <= blankRunEnd)
                {
                    return string.Empty;
                }

                if (current == blankRunEnd + 1)
                {
                    return "   at ExampleTests.OversizedBlankRun()";
                }

                if (current == blankRunEnd + 2)
                {
                    return "Failed ExampleTests.OversizedVstestError [10 ms]";
                }

                if (current == blankRunEnd + 3)
                {
                    return "  Error Message:";
                }

                int vstestBodyEnd = blankRunEnd + 3 + (_cap * 2);
                if (current <= vstestBodyEnd)
                {
                    return $"   Oversized VSTest payload line {current}";
                }

                if (current == vstestBodyEnd + 1)
                {
                    return "[FAIL] ExampleTests.RecoveredAfterCaps - recovered marker";
                }

                if (current == vstestBodyEnd + 2)
                {
                    return "   at ExampleTests.RecoveredAfterCaps()";
                }

                return null;
            }
        }

        private sealed class SinglePassTrackingReader : TextReader
        {
            private readonly StringReader _inner;
            public int ReadLineCalls { get; private set; }
            public bool ReachedEof { get; private set; }

            public SinglePassTrackingReader(string content)
            {
                _inner = new StringReader(content);
            }

            public override string? ReadLine()
            {
                ReadLineCalls++;
                string? line = _inner.ReadLine();
                if (line == null)
                {
                    ReachedEof = true;
                }
                return line;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _inner.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        static void Test_LogStreamParser_Parse_SinglePassDeduplicatesDiagnosticsAndExtractsMultilineFailures()
        {
            var msbuildParser = new MSBuildLogParser();
            var testParser = new TestExecutionLogParser();

            string inlineAnsiWarning = "  ViewModels\\MainViewModel.cs(45,9): \u001b[33mwarning CS0219\u001b[0m: The variable 'flag' is assigned but its value is never used [C:\\Repo\\CollationModifier\\CollationModifier.csproj]";
            string summaryPlainWarning = "    ViewModels/MainViewModel.cs(45,9): warning CS0219: The variable 'flag' is assigned but its value is never used [C:/Repo/CollationModifier/CollationModifier.csproj]";
            string inlineAnsiError = "  Services\\DatabaseService.cs(11,36): \u001b[31;1merror CS0535\u001b[0m: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync()' [C:\\Repo\\CollationModifier\\CollationModifier.csproj]";
            string summaryAnsiError = "    \u001b[31;1mServices/DatabaseService.cs(11,36): error cs0535: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync()' [C:/Repo/CollationModifier/CollationModifier.csproj]\u001b[0m";
            string runnerError = "/app/SQLCollationChangeApp/Directory.ConsoleTestRunner.targets(22,5): error MSB3073: Console test runner 'CollationModifier.Tests' failed with exit code 1. [/app/SQLCollationChangeApp/CollationModifier.Tests/CollationModifier.Tests.csproj]";

            string[] logLines =
            {
                "   \u001b[36m\u001b[0m   ",
                inlineAnsiWarning,
                inlineAnsiError,
                "Starting test execution, please wait...",
                "  \u001b[31mFailed\u001b[0m MainViewModelTests.ProcessCollationChangeAsync [45 ms]",
                "  Error Message:",
                "   Assertion Failed: Expected status ready",
                "   Expected: Ready",
                "   Actual:   Busy",
                "  Stack Trace:",
                "     at CollationModifier.Tests.MainViewModelTests.ProcessCollationChangeAsync() in /app/Tests.cs:line 80",
                "     at CollationModifier.Tests.MainViewModelTests.RunAsync() in /app/Tests.cs:line 120",
                "  [FAIL] DatabaseServiceTests.ConnectAsync - System.InvalidOperationException: Connection workflow failed",
                " ---> System.Data.Common.DbException: Login failed for user 'sa'.",
                "   at CollationModifier.Services.DatabaseService.OpenAsync() in /app/DatabaseService.cs:line 42",
                "   --- End of inner exception stack trace ---",
                "   at CollationModifier.Tests.DatabaseServiceTests.ConnectAsync() in /app/DatabaseServiceTests.cs:line 99",
                runnerError,
                "Build FAILED.",
                summaryPlainWarning,
                summaryAnsiError,
                "  " + runnerError
            };

            string combinedLog = string.Join("\n", logLines);
            using var trackingReader = new SinglePassTrackingReader(combinedLog);

            var (diagnostics, testFailures) = LogStreamParser.Parse(trackingReader, msbuildParser, testParser);

            Assert(trackingReader.ReachedEof, "Expected LogStreamParser.Parse to read through end of stream.");
            Assert(trackingReader.ReadLineCalls == logLines.Length + 1,
                $"Expected single-pass ReadLine call count {logLines.Length + 1}, got {trackingReader.ReadLineCalls}.");

            Assert(diagnostics.Count == 3, $"Expected 3 deduplicated diagnostics, got {diagnostics.Count}.");
            Assert(diagnostics[0].Code == "CS0219" && diagnostics[0].Severity == DiagnosticSeverity.Warning && diagnostics[0].RawLine == inlineAnsiWarning,
                "Expected first warning occurrence and RawLine to be preserved.");
            Assert(diagnostics[1].Code == "CS0535" && diagnostics[1].Severity == DiagnosticSeverity.Error && diagnostics[1].RawLine == inlineAnsiError,
                "Expected first CS0535 error occurrence and RawLine to be preserved.");
            Assert(diagnostics[2].Code == "MSB3073" && diagnostics[2].Severity == DiagnosticSeverity.Error && diagnostics[2].RawLine == runnerError,
                "Expected first MSB3073 occurrence to terminate preceding failure block and deduplicate summary copy.");

            Assert(testFailures.Count == 2, $"Expected 2 multi-line test failures, got {testFailures.Count}.");
            Assert(testFailures[0].TestClass == "MainViewModelTests" && testFailures[0].TestMethod == "ProcessCollationChangeAsync",
                $"Unexpected first failure target: {testFailures[0].TestClass}.{testFailures[0].TestMethod}");
            Assert(testFailures[0].AssertionFailureMessage.Contains("Expected: Ready") && testFailures[0].AssertionFailureMessage.Contains("Actual:   Busy"),
                "Expected full multi-line VSTest Error Message.");
            Assert(testFailures[0].StackTrace.Contains("ProcessCollationChangeAsync") && testFailures[0].StackTrace.Contains("RunAsync"),
                "Expected full multi-line VSTest Stack Trace.");

            Assert(testFailures[1].TestClass == "DatabaseServiceTests" && testFailures[1].TestMethod == "ConnectAsync",
                $"Unexpected second failure target: {testFailures[1].TestClass}.{testFailures[1].TestMethod}");
            Assert(testFailures[1].AssertionFailureMessage.Contains("Connection workflow failed") &&
                   testFailures[1].AssertionFailureMessage.Contains("---> System.Data.Common.DbException: Login failed for user 'sa'."),
                "Expected custom runner failure message and inner exception chain.");
            Assert(testFailures[1].StackTrace.Contains("OpenAsync") && testFailures[1].StackTrace.Contains("DatabaseServiceTests.ConnectAsync"),
                "Expected custom runner inner and outer stack frames.");
        }

        static void Test_LogStreamParser_Parse_HandlesNullParsersAnsiWhitespaceEmptyStreamAndNullReader()
        {
            var msbuildParser = new MSBuildLogParser();
            var testParser = new TestExecutionLogParser();

            string diag1 = "Services/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync()' [CollationModifier.csproj]";
            string diag2 = "Program.cs(10,5): warning CS0168: The variable 'ex' is declared but never used [CollationModifier.csproj]";
            string sampleLog = string.Join("\n", new[]
            {
                "",
                "   ",
                "\u001b[31m\u001b[0m",
                diag1,
                "  [FAIL] SuiteTests.SampleCheck: Expected true",
                "   at CollationModifier.Tests.SuiteTests.SampleCheck() in /app/SuiteTests.cs:line 15",
                diag2,
                "  " + diag1
            });

            // testParser == null still drains the entire stream and collects deduplicated diagnostics
            using (var diagOnlyReader = new SinglePassTrackingReader(sampleLog))
            {
                var (diagnostics, testFailures) = LogStreamParser.Parse(diagOnlyReader, msbuildParser, testParser: null);
                Assert(diagOnlyReader.ReachedEof, "Expected null testParser drain loop to consume stream to EOF.");
                Assert(diagnostics.Count == 2, $"Expected 2 deduplicated diagnostics when testParser is null, got {diagnostics.Count}.");
                Assert(testFailures.Count == 0, $"Expected 0 test failures when testParser is null, got {testFailures.Count}.");
            }

            // msbuildParser == null collects test failures while leaving diagnostics empty
            using (var testOnlyReader = new SinglePassTrackingReader(sampleLog))
            {
                var (diagnostics, testFailures) = LogStreamParser.Parse(testOnlyReader, msbuildParser: null, testParser);
                Assert(testOnlyReader.ReachedEof, "Expected testParser to consume stream to EOF when msbuildParser is null.");
                Assert(diagnostics.Count == 0, $"Expected 0 diagnostics when msbuildParser is null, got {diagnostics.Count}.");
                Assert(testFailures.Count == 1 && testFailures[0].TestClass == "SuiteTests" && testFailures[0].TestMethod == "SampleCheck",
                    "Expected test failure to be parsed when msbuildParser is null.");
            }

            // Both parsers null still drains stream cleanly to EOF
            using (var drainOnlyReader = new SinglePassTrackingReader("\u001b[0m\n   \n"))
            {
                var (diagnostics, testFailures) = LogStreamParser.Parse(drainOnlyReader, msbuildParser: null, testParser: null);
                Assert(drainOnlyReader.ReachedEof, "Expected stream to reach EOF when both parsers are null.");
                Assert(diagnostics.Count == 0 && testFailures.Count == 0, "Expected empty results for ANSI/whitespace stream.");
            }

            // Empty stream immediately hits ReadLine() == null at EOF
            using (var emptyReader = new SinglePassTrackingReader(string.Empty))
            {
                var (diagnostics, testFailures) = LogStreamParser.Parse(emptyReader, msbuildParser, testParser);
                Assert(emptyReader.ReachedEof && emptyReader.ReadLineCalls == 1, "Expected single EOF ReadLine call on empty stream.");
                Assert(diagnostics.Count == 0 && testFailures.Count == 0, "Expected empty results on empty stream.");
            }

            // Null reader throws ArgumentNullException
            bool threwArgNull = false;
            try
            {
                LogStreamParser.Parse(null!, msbuildParser, testParser);
            }
            catch (ArgumentNullException ex) when (ex.ParamName == "reader")
            {
                threwArgNull = true;
            }
            Assert(threwArgNull, "Expected LogStreamParser.Parse(null, ...) to throw ArgumentNullException for 'reader'.");
        }

        // 3. InterfaceDefinitionResolver Tests
        static void Test_InterfaceDefinitionResolver_ParseCs0535Message()
        {
            string msg = "'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync(string, string, CancellationToken)'";
            var parsed = InterfaceDefinitionResolver.ParseCs0535Message(msg);

            Assert(parsed != null, "Expected CS0535 message to parse.");
            Assert(parsed!.Value.ClassName == "DatabaseService", $"Expected DatabaseService, got '{parsed.Value.ClassName}'");
            Assert(parsed.Value.InterfaceName == "IDatabaseService", $"Expected IDatabaseService, got '{parsed.Value.InterfaceName}'");
            Assert(parsed.Value.MemberName == "BackupDatabaseAsync", $"Expected BackupDatabaseAsync, got '{parsed.Value.MemberName}'");
            Assert(parsed.Value.ExpectedParamTypes == "string, string, CancellationToken", $"Expected param types, got '{parsed.Value.ExpectedParamTypes}'");
        }

        static void Test_InterfaceDefinitionResolver_ExtractMemberFromInterfaceSource()
        {
            var resolver = new InterfaceDefinitionResolver();
            string interfaceSource = @"
namespace CollationModifier.Services
{
    public interface IDatabaseService
    {
        Task<string> BackupDatabaseAsync(string databaseName, string backupDirectory, CancellationToken cancellationToken = default);
        Task RestoreDatabaseAsync(string databaseName, string backupFile, CancellationToken cancellationToken = default);
    }
}";

            var member = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IDatabaseService",
                "BackupDatabaseAsync",
                "string, string, CancellationToken");

            Assert(member != null, "Expected member to be found in interface.");
            Assert(member!.ReturnType == "Task<string>", $"Expected Task<string>, got '{member.ReturnType}'");
            Assert(member.MemberName == "BackupDatabaseAsync", $"Expected BackupDatabaseAsync, got '{member.MemberName}'");
            Assert(member.ParameterList.Contains("string databaseName"), "Expected parameter names preserved.");
            Assert(member.ParameterList.Contains("CancellationToken cancellationToken = default"), "Expected default parameter preserved.");
        }

        static void Test_InterfaceDefinitionResolver_ExtractProperty()
        {
            var resolver = new InterfaceDefinitionResolver();
            string interfaceSource = @"
public interface IConfigService
{
    string ConnectionString { get; set; }
    int TimeoutSeconds { get; }
}";

            var member = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IConfigService",
                "ConnectionString",
                "");

            Assert(member != null, "Expected property to be found.");
            Assert(member!.IsProperty, "Expected IsProperty == true");
            Assert(member.ReturnType == "string", $"Expected return type string, got '{member.ReturnType}'");
            Assert(member.HasGetter && member.HasSetter, "Expected getter and setter");
        }

        static void Test_InterfaceDefinitionResolver_Caching_ReadsFileOnce()
        {
            WithTempDirectory("cache_test", tempDir =>
            {
                string ifaceFile = Path.Combine(tempDir, "ICacheDemoService.cs");
                File.WriteAllText(ifaceFile, @"
public interface ICacheDemoService
{
    string MethodA(string input);
    int MethodB(int count);
}
");
                string contextFile = Path.Combine(tempDir, "CacheDemoService.cs");
                var resolver = new InterfaceDefinitionResolver();

                // First resolution: reads file from disk and populates caches
                var memberA = resolver.ResolveInterfaceMember("ICacheDemoService", "MethodA", "string", contextFile, tempDir);
                Assert(memberA != null, "Expected MethodA to be resolved.");
                Assert(memberA!.ReturnType == "string", "Expected return type string for MethodA.");

                // Now delete the interface file from disk!
                File.Delete(ifaceFile);
                Assert(!File.Exists(ifaceFile), "Interface file should be deleted.");

                // Second resolution for different member of same interface: should succeed from cached content without reading disk
                var memberB = resolver.ResolveInterfaceMember("ICacheDemoService", "MethodB", "int", contextFile, tempDir);
                Assert(memberB != null, "Expected MethodB to be resolved from in-memory cache even though file was deleted from disk.");
                Assert(memberB!.ReturnType == "int", "Expected return type int for MethodB from cache.");
            });
        }

        static void Test_InterfaceDefinitionResolver_NegativeCaching_PreventsRepetitiveSearches()
        {
            WithTempDirectory("neg_cache_test", tempDir =>
            {
                string contextFile = Path.Combine(tempDir, "SampleClass.cs");
                var resolver = new InterfaceDefinitionResolver();

                // 1. Initial lookup for non-existent interface returns null and caches negative lookup
                string? missing = resolver.FindInterfaceFile("IMissingInterface", contextFile, tempDir);
                Assert(missing == null, "Expected null for non-existent interface.");

                // 2. Create the file on disk after negative lookup
                string lateFile = Path.Combine(tempDir, "IMissingInterface.cs");
                File.WriteAllText(lateFile, "public interface IMissingInterface { }");

                // 3. Repeated lookup returns cached null, preventing repeated disk scans
                string? cachedResult = resolver.FindInterfaceFile("IMissingInterface", contextFile, tempDir);
                Assert(cachedResult == null, "Expected negative cache hit returning null even after file was created.");

                // 4. Calling ClearCache invalidates cache and allows discovering the newly created file
                resolver.ClearCache();
                string? refreshedResult = resolver.FindInterfaceFile("IMissingInterface", contextFile, tempDir);
                Assert(refreshedResult != null, "Expected non-null after ClearCache re-scans disk.");
                Assert(Path.GetFullPath(refreshedResult!) == Path.GetFullPath(lateFile), "Expected resolved path to match created file.");
            });
        }

        static void Test_InterfaceDefinitionResolver_ClearCache_InvalidatesFileAndContentCache()
        {
            WithTempDirectory("clear_cache_test", tempDir =>
            {
                string ifaceFile = Path.Combine(tempDir, "IMutableInterface.cs");
                File.WriteAllText(ifaceFile, @"
public interface IMutableInterface
{
    string GetValue();
}
");
                string contextFile = Path.Combine(tempDir, "MutableClass.cs");
                var resolver = new InterfaceDefinitionResolver();

                // 1. Resolve initial version
                var member1 = resolver.ResolveInterfaceMember("IMutableInterface", "GetValue", "", contextFile, tempDir);
                Assert(member1 != null && member1.ReturnType == "string", "Expected initial return type string.");

                // 2. Overwrite file with new signature
                File.WriteAllText(ifaceFile, @"
public interface IMutableInterface
{
    int GetValue();
}
");
                // 3. Without ClearCache, cached content returns 'string'
                var memberCached = resolver.ResolveInterfaceMember("IMutableInterface", "GetValue", "", contextFile, tempDir);
                Assert(memberCached != null && memberCached.ReturnType == "string", "Expected cached return type 'string' prior to ClearCache.");

                // 4. After ClearCache, disk content is re-read and returns 'int'
                resolver.ClearCache();
                var memberRefreshed = resolver.ResolveInterfaceMember("IMutableInterface", "GetValue", "", contextFile, tempDir);
                Assert(memberRefreshed != null && memberRefreshed.ReturnType == "int", "Expected refreshed return type 'int' after ClearCache.");
            });
        }

        static void Test_InterfaceDefinitionResolver_ExtractMember_IgnoresDefaultCallsAndComments()
        {
            var resolver = new InterfaceDefinitionResolver();
            string interfaceSource = @"
namespace CollationModifier.Services
{
    public interface IDatabaseServiceLike
    {
        /// <summary>
        /// Backs up the specified database.
        /// </summary>
        Task<string> BackupDatabaseAsync(string databaseName, string backupDirectory, IProgress<int>? progress = null, CancellationToken cancellationToken = default);
        Task<string> BackupDatabaseAsync(string databaseName, string backupDirectory, CancellationToken cancellationToken) => BackupDatabaseAsync(databaseName, backupDirectory, null, cancellationToken);

        // Expression-bodied default member with no abstract overload must not match header or arrow call
        Task OnlyDefaultAsync(string databaseName) => OnlyDefaultAsync(databaseName, CancellationToken.None);

        // Single-line comment right above declaration must never pollute ReturnType
        string ServerName { get; set; }

        /// <summary>Multi-line generic return type</summary>
        Task<Dictionary<
            string,
            List<int?>>> FetchMappingsAsync(string schemaName);
    }
}";

            var backupMember = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IDatabaseServiceLike",
                "BackupDatabaseAsync",
                "string, string, CancellationToken");
            Assert(backupMember != null, "Expected abstract BackupDatabaseAsync overload fallback to be resolved.");
            Assert(backupMember!.ReturnType == "Task<string>", $"Expected clean ReturnType 'Task<string>', got '{backupMember.ReturnType}'");
            Assert(backupMember.ParameterList.Contains("IProgress<int>? progress = null"), "Expected abstract overload parameters rather than default call arguments.");

            var defaultOnly = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IDatabaseServiceLike",
                "OnlyDefaultAsync",
                "string");
            Assert(defaultOnly == null, "Expected default interface implementation and its arrow call to be ignored.");

            var prop = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IDatabaseServiceLike",
                "ServerName",
                "");
            Assert(prop != null && prop.IsProperty, "Expected ServerName property to be extracted.");
            Assert(prop!.ReturnType == "string", $"Expected clean property ReturnType 'string', got '{prop.ReturnType}'");

            var multiLineGeneric = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IDatabaseServiceLike",
                "FetchMappingsAsync",
                "string");
            Assert(multiLineGeneric != null, "Expected multi-line generic method to be extracted.");
            Assert(multiLineGeneric!.ReturnType == "Task<Dictionary<string, List<int?>>>",
                $"Expected normalized multi-line generic ReturnType, got '{multiLineGeneric.ReturnType}'");
        }

        static void Test_InterfaceDefinitionResolver_ExtractMember_OverloadsPrecedenceAndSameNameReturnType()
        {
            var resolver = new InterfaceDefinitionResolver();
            string source = @"
public interface IUnrelatedInterface
{
    double Compute(string ignored);
}

public interface IAdvancedService
{
    Status Status { get; }
    Status Status(string name);
    Status Status(string name, int timeoutSeconds);
    void WriteOnlySecret { set; }
    Config Config { get; set; }
}";

            // Multi-overload selection & method-over-property precedence + identical return-type and member name
            var statusTwoArgs = resolver.ExtractMemberFromInterfaceSource(source, "IAdvancedService", "Status", "string, int");
            Assert(statusTwoArgs != null && !statusTwoArgs.IsProperty, "Expected method to take precedence over property and match 2-arg overload.");
            Assert(statusTwoArgs!.ReturnType == "Status", $"Expected ReturnType 'Status', got '{statusTwoArgs.ReturnType}'");
            Assert(statusTwoArgs.ParameterList == "string name, int timeoutSeconds", $"Unexpected ParameterList '{statusTwoArgs.ParameterList}'");

            var statusOneArg = resolver.ExtractMemberFromInterfaceSource(source, "IAdvancedService", "Status", "string");
            Assert(statusOneArg != null && !statusOneArg.IsProperty, "Expected 1-arg Status method overload.");
            Assert(statusOneArg!.ParameterList == "string name", $"Unexpected ParameterList '{statusOneArg.ParameterList}'");

            // Fallback to first method when expected parameter types do not match any method overload (still preferring method over property)
            var statusFallback = resolver.ExtractMemberFromInterfaceSource(source, "IAdvancedService", "Status", "Guid");
            Assert(statusFallback != null && !statusFallback.IsProperty, "Expected method precedence over property on parameter mismatch.");
            Assert(statusFallback!.ParameterList == "string name", $"Expected first method overload as bestMatch, got '{statusFallback.ParameterList}'");

            // Property with identical return-type and property name
            var configProp = resolver.ExtractMemberFromInterfaceSource(source, "IAdvancedService", "Config", "");
            Assert(configProp != null && configProp.IsProperty, "Expected Config property.");
            Assert(configProp!.ReturnType == "Config", $"Expected ReturnType 'Config', got '{configProp.ReturnType}'");
            Assert(configProp.HasGetter && configProp.HasSetter, "Expected both getter and setter on Config.");

            // Setter-only property
            var writeOnlyProp = resolver.ExtractMemberFromInterfaceSource(source, "IAdvancedService", "WriteOnlySecret", "");
            Assert(writeOnlyProp != null && writeOnlyProp.IsProperty, "Expected WriteOnlySecret property.");
            Assert(!writeOnlyProp!.HasGetter && writeOnlyProp.HasSetter, "Expected setter-only property flags.");

            // Unrelated interface member is excluded by interface body slicing
            var unrelated = resolver.ExtractMemberFromInterfaceSource(source, "IAdvancedService", "Compute", "string");
            Assert(unrelated == null, "Expected member from IUnrelatedInterface not to match inside IAdvancedService.");
        }

        static void Test_InterfaceDefinitionResolver_ClearCache_InvalidatesCachedBodyOffsets()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"body_offset_cache_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            try
            {
                string ifaceFile = Path.Combine(tempDir, "IShiftedService.cs");
                File.WriteAllText(ifaceFile, @"public interface IShiftedService
{
    string Alpha(int id);
    bool Beta();
}");
                string contextFile = Path.Combine(tempDir, "ShiftedService.cs");
                var resolver = new InterfaceDefinitionResolver();

                var alpha1 = resolver.ResolveInterfaceMember("IShiftedService", "Alpha", "int", contextFile, tempDir);
                var beta1 = resolver.ResolveInterfaceMember("IShiftedService", "Beta", "", contextFile, tempDir);
                Assert(alpha1 != null && alpha1.ReturnType == "string", "Expected initial Alpha return type 'string'.");
                Assert(beta1 != null && beta1.ReturnType == "bool", "Expected initial Beta return type 'bool'.");

                // Rewrite file with a large comment/namespace preamble that shifts '{ ... }' offsets significantly
                File.WriteAllText(ifaceFile, @"
// Preamble shifting interface declaration body offsets by well over 150 characters
// =================================================================================
namespace Shifted.Namespace.Declaration
{
    public interface IOtherDecoy
    {
        double Alpha(int id);
    }

    public interface IShiftedService
    {
        long Alpha(int id);
        Guid Beta();
    }
}");

                // Prior to ClearCache, cached body offsets and content still resolve original signatures
                var cachedAlpha = resolver.ResolveInterfaceMember("IShiftedService", "Alpha", "int", contextFile, tempDir);
                Assert(cachedAlpha != null && cachedAlpha.ReturnType == "string", "Expected cached return type prior to ClearCache.");

                // ClearCache must clear cached body offsets as well as file content
                resolver.ClearCache();
                var refreshedAlpha = resolver.ResolveInterfaceMember("IShiftedService", "Alpha", "int", contextFile, tempDir);
                var refreshedBeta = resolver.ResolveInterfaceMember("IShiftedService", "Beta", "", contextFile, tempDir);
                Assert(refreshedAlpha != null && refreshedAlpha.ReturnType == "long",
                    $"Expected refreshed Alpha return type 'long' after ClearCache, got '{refreshedAlpha?.ReturnType}'");
                Assert(refreshedBeta != null && refreshedBeta.ReturnType == "Guid",
                    $"Expected refreshed Beta return type 'Guid' after ClearCache, got '{refreshedBeta?.ReturnType}'");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_InterfaceDefinitionResolver_RootIndex_SkipsExcludedDirsReusesIndexAndRefreshesOnClearCache()
        {
            string outerTempDir = Path.Combine(Path.GetTempPath(), $"root_index_test_{Guid.NewGuid():N}");
            // Place root itself inside a folder named 'bin' under /tmp to verify ShouldRecursePredicate checks only child entry.FileName
            string rootDir = Path.Combine(outerTempDir, "bin");
            Directory.CreateDirectory(rootDir);

            try
            {
                string testsProjectDir = Path.Combine(rootDir, "App.Tests", "Unit");
                string contractsDir = Path.Combine(rootDir, "App.Core", "Contracts");
                Directory.CreateDirectory(testsProjectDir);
                Directory.CreateDirectory(contractsDir);

                string contextFile = Path.Combine(testsProjectDir, "MockServiceTests.cs");
                File.WriteAllText(contextFile, "public class MockServiceTests { }");

                // Populate decoy files inside excluded directories (.git, bin, obj, .vs, node_modules, packages, build-diagnostics)
                string[] excludedDirs = { ".git", "bin", "obj", ".vs", "node_modules", "packages", "build-diagnostics" };
                foreach (string excluded in excludedDirs)
                {
                    string decoyFolder = Path.Combine(rootDir, excluded, "nested");
                    Directory.CreateDirectory(decoyFolder);
                    File.WriteAllText(Path.Combine(decoyFolder, "ICrossProjectAlpha.cs"), "public interface ICrossProjectAlpha { string WrongDecoy(); }");
                    File.WriteAllText(Path.Combine(decoyFolder, "IDecoyOnlyInterface.cs"), "public interface IDecoyOnlyInterface { void Decoy(); }");
                }

                // Real source interfaces in cross-project folder (misses dir, parent, and parent/Services local checks)
                string realAlphaPath = Path.Combine(contractsDir, "ICrossProjectAlpha.cs");
                string realBetaPath = Path.Combine(contractsDir, "ICrossProjectBeta.cs");
                File.WriteAllText(realAlphaPath, "public interface ICrossProjectAlpha { int ComputeAlpha(string key); }");
                File.WriteAllText(realBetaPath, "public interface ICrossProjectBeta { bool CheckBeta(); }");

                var resolver = new InterfaceDefinitionResolver();

                // 1. Cross-directory lookup skips .git, bin, obj, etc. decoys and resolves real source file
                string? resolvedAlpha = resolver.FindInterfaceFile("ICrossProjectAlpha", contextFile, rootDir);
                Assert(resolvedAlpha != null, "Expected ICrossProjectAlpha to resolve from cross-project Contracts folder.");
                Assert(Path.GetFullPath(resolvedAlpha!) == Path.GetFullPath(realAlphaPath),
                    $"Expected real source path '{realAlphaPath}', got '{resolvedAlpha}'");

                var alphaMember = resolver.ResolveInterfaceMember("ICrossProjectAlpha", "ComputeAlpha", "string", contextFile, rootDir);
                Assert(alphaMember != null && alphaMember.ReturnType == "int",
                    $"Expected return type 'int' from real source interface (not decoy), got '{alphaMember?.ReturnType}'");

                // Interface present only inside excluded decoy folders must return null
                string? decoyOnly = resolver.FindInterfaceFile("IDecoyOnlyInterface", contextFile, rootDir);
                Assert(decoyOnly == null, $"Expected null for interface existing only in excluded directories, got '{decoyOnly}'");

                // 2. Mutate filesystem WITHOUT calling ClearCache to prove per-root index is reused in memory
                File.Delete(realBetaPath);
                string lateGammaPath = Path.Combine(contractsDir, "ICrossProjectGamma.cs");
                File.WriteAllText(lateGammaPath, "public interface ICrossProjectGamma { void RunGamma(); }");

                // ICrossProjectBeta was never queried before (not in _filePathCache), yet resolves from cached _rootFileIndexCache
                string? cachedBeta = resolver.FindInterfaceFile("ICrossProjectBeta", contextFile, rootDir);
                Assert(cachedBeta != null && Path.GetFullPath(cachedBeta) == Path.GetFullPath(realBetaPath),
                    "Expected ICrossProjectBeta to resolve from cached root index without re-scanning disk.");

                // ICrossProjectGamma was added after index build, so cached root index returns null without re-scanning disk
                string? unindexedGamma = resolver.FindInterfaceFile("ICrossProjectGamma", contextFile, rootDir);
                Assert(unindexedGamma == null,
                    "Expected null for ICrossProjectGamma prior to ClearCache because root index is reused.");

                // 3. ClearCache() invalidates _rootFileIndexCache and refreshes from disk on next lookup
                resolver.ClearCache();

                string? refreshedBeta = resolver.FindInterfaceFile("ICrossProjectBeta", contextFile, rootDir);
                Assert(refreshedBeta == null, "Expected null for deleted ICrossProjectBeta after ClearCache.");

                string? refreshedGamma = resolver.FindInterfaceFile("ICrossProjectGamma", contextFile, rootDir);
                Assert(refreshedGamma != null && Path.GetFullPath(refreshedGamma) == Path.GetFullPath(lateGammaPath),
                    "Expected ICrossProjectGamma to be discovered after ClearCache rebuilds root index.");

                // 4. Missing root directory returns null cleanly without throwing
                string missingRoot = Path.Combine(outerTempDir, "non_existent_root");
                string? missingRootResult = resolver.FindInterfaceFile("ICrossProjectGamma", contextFile, missingRoot);
                Assert(missingRootResult == null, "Expected null when projectRoot directory does not exist.");
            }
            finally
            {
                if (Directory.Exists(outerTempDir)) Directory.Delete(outerTempDir, true);
            }
        }

        // 4. PatchGenerator Tests
        static void Test_PatchGenerator_FindClassInsertionPoint()
        {
            string source = @"
namespace TestNamespace
{
    public class SampleService : ISampleService
    {
        public void DoSomething()
        {
            // Implementation
        }
    }
}
";
            int pos = PatchGenerator.FindClassInsertionPoint(source, "SampleService");
            Assert(pos > 0, "Expected positive insertion position.");
            string beforeInsert = source.Substring(0, pos);
            Assert(beforeInsert.Contains("DoSomething()"), "Insertion point must be after DoSomething()");
        }

        static void Test_PatchGenerator_GenerateMemberStub_Delegates()
        {
            var generator = new PatchGenerator();
            string classSource = @"
public class DatabaseService : IDatabaseService
{
    public virtual async Task<string> BackupDatabaseAsync(string databaseName, string backupDirectory, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        return ""backup.bak"";
    }
}";

            var member = new InterfaceMemberInfo
            {
                MemberName = "BackupDatabaseAsync",
                ReturnType = "Task<string>",
                ParameterList = "string databaseName, string backupDirectory, CancellationToken cancellationToken = default"
            };

            string stub = generator.GenerateMemberStub(member, classSource);
            Assert(stub.Contains("return BackupDatabaseAsync(databaseName, backupDirectory, null, cancellationToken);"),
                $"Expected delegation call, got:\n{stub}");
        }

        static void Test_PatchGenerator_GenerateMemberStub_DelegatesWithValueTypeParameters()
        {
            var generator = new PatchGenerator();

            // Case 1: Unsupplied CancellationToken with default value
            string classSource1 = @"
public class DatabaseService : IDatabaseService
{
    public virtual async Task<string> BackupDatabaseAsync(string databaseName, string backupDirectory, CancellationToken cancellationToken = default)
    {
        return ""backup.bak"";
    }
}";

            var member1 = new InterfaceMemberInfo
            {
                MemberName = "BackupDatabaseAsync",
                ReturnType = "Task<string>",
                ParameterList = "string databaseName, string backupDirectory"
            };

            string stub1 = generator.GenerateMemberStub(member1, classSource1);
            Assert(stub1.Contains("return BackupDatabaseAsync(databaseName, backupDirectory, default);"),
                $"Expected delegation call with default for CancellationToken, got:\n{stub1}");

            // Case 2: Unsupplied integer and boolean parameters with explicit literal defaults
            string classSource2 = @"
public class OperationsService : IOperationsService
{
    public virtual void ExecuteOperation(string operationName, int timeoutSeconds = 30, bool throwOnError = false, int retryCount = 0)
    {
    }
}";

            var member2 = new InterfaceMemberInfo
            {
                MemberName = "ExecuteOperation",
                ReturnType = "void",
                ParameterList = "string operationName"
            };

            string stub2 = generator.GenerateMemberStub(member2, classSource2);
            Assert(stub2.Contains("ExecuteOperation(operationName, 30, false, 0);"),
                $"Expected delegation call with explicit int and bool defaults, got:\n{stub2}");

            // Case 3: Parameter hasDefault with whitespace defaultValue falls back to default, and nullable reference type without default emits null
            string classSource3 = @"
public class CacheService : ICacheService
{
    public virtual void CacheItem(string key, string? tag, CancellationToken cancellationToken =   )
    {
    }
}";

            var member3 = new InterfaceMemberInfo
            {
                MemberName = "CacheItem",
                ReturnType = "void",
                ParameterList = "string key"
            };

            string stub3 = generator.GenerateMemberStub(member3, classSource3);
            Assert(stub3.Contains("CacheItem(key, null, default);"),
                $"Expected delegation call with null for nullable reference and default for whitespace defaultValue, got:\n{stub3}");
        }

        static void Test_PatchGenerator_ExtractParameterNames_HandlesDefaultsNullablesAndWhitespace()
        {
            var extractMethod = typeof(PatchGenerator).GetMethod("ExtractParameterNames", BindingFlags.NonPublic | BindingFlags.Static);
            var parseMethod = typeof(PatchGenerator).GetMethod("ParseParameters", BindingFlags.NonPublic | BindingFlags.Static);
            Assert(extractMethod != null, "Expected ExtractParameterNames method on PatchGenerator.");
            Assert(parseMethod != null, "Expected ParseParameters method on PatchGenerator.");

            List<string> InvokeExtract(string? paramList) =>
                (List<string>)extractMethod!.Invoke(null, new object?[] { paramList })!;

            List<(string Type, string Name, bool HasDefault, string DefaultValue)> InvokeParse(string? paramList) =>
                (List<(string Type, string Name, bool HasDefault, string DefaultValue)>)parseMethod!.Invoke(null, new object?[] { paramList })!;

            // 1. Empty, whitespace, and null inputs should return empty lists without throwing
            Assert(InvokeExtract("").Count == 0, "Expected empty parameter list for empty string.");
            Assert(InvokeExtract("    ").Count == 0, "Expected empty parameter list for spaces.");
            Assert(InvokeExtract("\t \r\n ").Count == 0, "Expected empty parameter list for tabs and newlines.");
            Assert(InvokeExtract(null).Count == 0, "Expected empty parameter list for null input.");
            Assert(InvokeExtract(" ,  , ").Count == 0, "Expected empty parameter list for empty comma-separated segments.");

            // 2. Default values, nullable types, and irregular spaces/tabs/newlines
            string complexSignature =
                "  string   databaseName , " +
                "string?   backupDirectory =  null , " +
                "IProgress<int>?  progress = null , " +
                "int?   maxRetries = 3 , " +
                "string ?   label = \"full backup\" , " +
                "CancellationToken\tcancellationToken  =  default(CancellationToken)  ";

            var parsed = InvokeParse(complexSignature);
            var extractedNames = InvokeExtract(complexSignature);

            var expectedNames = new[] { "databaseName", "backupDirectory", "progress", "maxRetries", "label", "cancellationToken" };
            Assert(extractedNames.SequenceEqual(expectedNames),
                $"Expected parameter names [{string.Join(", ", expectedNames)}], got [{string.Join(", ", extractedNames)}]");
            Assert(extractedNames.SequenceEqual(parsed.Select(p => p.Name)),
                "ExtractParameterNames output must match projected names from ParseParameters.");

            // Verify ParseParameters preserves nullable type annotations and default value expressions
            Assert(parsed[0] == ("string", "databaseName", false, ""), $"Unexpected parsed[0]: {parsed[0]}");
            Assert(parsed[1] == ("string?", "backupDirectory", true, "null"), $"Unexpected parsed[1]: {parsed[1]}");
            Assert(parsed[2] == ("IProgress<int>?", "progress", true, "null"), $"Unexpected parsed[2]: {parsed[2]}");
            Assert(parsed[3] == ("int?", "maxRetries", true, "3"), $"Unexpected parsed[3]: {parsed[3]}");
            Assert(parsed[4] == ("string ?", "label", true, "\"full backup\""), $"Unexpected parsed[4]: {parsed[4]}");
            Assert(parsed[5] == ("CancellationToken", "cancellationToken", true, "default(CancellationToken)"), $"Unexpected parsed[5]: {parsed[5]}");
        }

        static void Test_PatchGenerator_FindDelegationCall_MatchesCandidateOverloadsConsistently()
        {
            var generator = new PatchGenerator();

            // Candidate overload has irregular spacing, nullable types, and default expressions;
            // missing member also has extra whitespace, nullable type, and default parameter.
            string classSource = @"
public class BackupCoordinator : IBackupCoordinator
{
    public virtual Task<bool> RunBackupAsync(string databaseName)
    {
        return Task.FromResult(false);
    }

    public virtual async Task<bool> RunBackupAsync(
        string   dbDatabase ,
        string?   targetDirectory ,
        IProgress<int>?   progress = null ,
        string   archiveLabel = ""nightly backup"" ,
        int?   compressionLevel = 1 ,
        CancellationToken   ctToken  =  default )
    {
        return true;
    }
}";

            var member = new InterfaceMemberInfo
            {
                MemberName = "RunBackupAsync",
                ReturnType = "Task<bool>",
                ParameterList = "  string   sourceDatabase ,  string?   backupDirectory ,  CancellationToken   cancellationToken = default  "
            };

            string stub = generator.GenerateMemberStub(member, classSource);
            Assert(
                stub.Contains("return RunBackupAsync(sourceDatabase, backupDirectory, null, \"nightly backup\", 1, cancellationToken);"),
                $"Expected delegation call matching candidate overload parameters, got:\n{stub}");

            // Also verify empty parameter list on missing member delegates cleanly when all candidate parameters have defaults or are nullable
            var parameterlessMember = new InterfaceMemberInfo
            {
                MemberName = "PingAsync",
                ReturnType = "Task",
                ParameterList = "   "
            };

            string pingClassSource = @"
public class BackupCoordinator : IBackupCoordinator
{
    public virtual Task PingAsync(string? endpoint = null, int timeoutMs = 5000, CancellationToken cancellationToken = default)
    {
        return Task.CompletedTask;
    }
}";

            string pingStub = generator.GenerateMemberStub(parameterlessMember, pingClassSource);
            Assert(
                pingStub.Contains("return PingAsync(null, 5000, default);"),
                $"Expected parameterless stub to delegate using defaults and nulls, got:\n{pingStub}");
        }

        static void Test_PatchGenerator_GenerateMemberStub_NotImplemented()
        {
            var generator = new PatchGenerator();
            string classSource = @"
public class EmptyService : ISampleService
{
}";

            var member = new InterfaceMemberInfo
            {
                MemberName = "ExecuteQuery",
                ReturnType = "void",
                ParameterList = "string sql"
            };

            string stub = generator.GenerateMemberStub(member, classSource);
            Assert(stub.Contains("throw new NotImplementedException();"), $"Expected NotImplementedException, got:\n{stub}");
        }

        static void Test_PatchGenerator_GenerateUnifiedDiff()
        {
            string oldText = "line 1\nline 2\nline 3\n";
            string newText = "line 1\nline 2\nline 2.5 added\nline 3\n";

            string diff = PatchGenerator.GenerateUnifiedDiff(oldText, newText, "a/Test.cs", "b/Test.cs");
            Assert(diff.Contains("--- a/Test.cs"), "Expected --- header");
            Assert(diff.Contains("+++ b/Test.cs"), "Expected +++ header");
            Assert(diff.Contains("+line 2.5 added"), "Expected + line");
            Assert(diff.Contains("@@ -1,3 +1,4 @@"), $"Expected accurate 3->4 hunk header without trailing empty line inflation, got:\n{diff}");
        }

        static void Test_PatchGenerator_FindClassInsertionPoint_MasksCommentsStringsAndSingleLineClass()
        {
            // Case 1: Comments, strings, verbatim strings, interpolated strings with nested quotes/braces, and char literals
            string complexSource = string.Join("\r\n", new[]
            {
                "// class TrickyService { }",
                "/* Multi-line comment mentioning class TrickyService { and extra } } */",
                "namespace SampleNs",
                "{",
                "    public class TrickyService : ITrickyService",
                "    {",
                "        private string _s1 = \"unmatched } brace \\\" { in regular string\";",
                "        private string _s2 = @\"verbatim \"\"quote\"\" and } } brace\";",
                "        private char _c1 = '}';",
                "        public string Format(string x) => $\"interp {{ literal }} and {x.Trim('}')} end\";",
                "        // trailing comment with unmatched } brace",
                "    }",
                "}",
                ""
            });

            int insertPos = PatchGenerator.FindClassInsertionPoint(complexSource, "TrickyService");
            Assert(insertPos > 0, "Expected valid insertion point for TrickyService.");
            // Verify insertion point is advanced past \r\n to the start of "    }" line, not between \r and \n
            Assert(complexSource[insertPos - 2] == '\r' && complexSource[insertPos - 1] == '\n',
                "Expected FindClassInsertionPoint to advance past \\r\\n.");
            Assert(complexSource.Substring(insertPos).StartsWith("    }\r\n}"),
                $"Expected insertion point at class closing brace line, got: '{complexSource.Substring(insertPos)}'");

            // Case 2: Single-line class following a using directive
            string singleLineSource = "using System;\r\npublic class CompactService : ICompactService { }\r\n";
            int singlePos = PatchGenerator.FindClassInsertionPoint(singleLineSource, "CompactService");
            Assert(singlePos > singleLineSource.IndexOf('{'),
                "Single-line class insertion point must be inside '{ }', not before class declaration.");
            Assert(singleLineSource[singlePos] == '}',
                $"Expected insertion point at closing brace of single-line class, got '{singleLineSource[singlePos]}'");
        }

        static void Test_PatchGenerator_GenerateUnifiedDiff_GitApplyEofAndMissingTrailingNewline()
        {
            string repoDir = Path.Combine(Path.GetTempPath(), $"git_apply_eof_{Guid.NewGuid():N}");
            Directory.CreateDirectory(repoDir);

            try
            {
                RunGitCommand(repoDir, "init");

                // 1. File whose class closing brace is within 2 lines of EOF (like DatabaseService.cs:L828-L832)
                string ifacePath = Path.Combine(repoDir, "IDbService.cs");
                File.WriteAllText(ifacePath, "using System.Threading;\nusing System.Threading.Tasks;\npublic interface IDbService\n{\n    Task PingAsync(CancellationToken cancellationToken = default);\n}\n", new UTF8Encoding(false));

                string serviceDir = Path.Combine(repoDir, "Services");
                Directory.CreateDirectory(serviceDir);
                string servicePath = Path.Combine(serviceDir, "DbService.cs");
                string eofServiceContent = string.Join("\n", new[]
                {
                    "using System;",
                    "using System.Threading;",
                    "using System.Threading.Tasks;",
                    "",
                    "namespace Demo.Services",
                    "{",
                    "    public class DbService : IDbService",
                    "    {",
                    "        private static void Helper()",
                    "        {",
                    "            Console.WriteLine(\"ok\");",
                    "        }",
                    "    }",
                    "}",
                    ""
                });
                File.WriteAllText(servicePath, eofServiceContent, new UTF8Encoding(false));

                var diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = servicePath,
                        LineNumber = 7,
                        ColumnNumber = 18,
                        Message = "'DbService' does not implement interface member 'IDbService.PingAsync(CancellationToken)'"
                    }
                };

                var generator = new PatchGenerator(new InterfaceDefinitionResolver());
                var patches = generator.GeneratePatches(diagnostics, repoDir);
                Assert(patches.Count == 1, $"Expected 1 patch candidate, got {patches.Count}");
                Assert(!string.IsNullOrWhiteSpace(patches[0].MemberSignature), "Expected MemberSignature to be populated.");
                Assert(patches[0].Members.Count == 1, $"Expected 1 PatchMemberEntry, got {patches[0].Members.Count}");

                string patchFile = Path.Combine(repoDir, "DbService.patch");
                File.WriteAllText(patchFile, patches[0].UnifiedDiff, new UTF8Encoding(false));

                RunGitCommand(repoDir, $"apply --verbose \"{patchFile}\"");
                string patchedDisk = File.ReadAllText(servicePath);
                Assert(patchedDisk.Contains("public virtual Task PingAsync(CancellationToken cancellationToken = default)"),
                    "Expected git apply to insert PingAsync cleanly on EOF-adjacent class.");

                // 2. File lacking trailing newline at EOF must emit '\ No newline at end of file' and pass git apply
                string noNlPath = Path.Combine(repoDir, "NoNewlineService.cs");
                string noNlOriginal = "public class NoNewlineService : IDbService\n{\n}"; // no trailing \n
                File.WriteAllText(noNlPath, noNlOriginal, new UTF8Encoding(false));

                var noNlDiag = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = noNlPath,
                        LineNumber = 1,
                        ColumnNumber = 14,
                        Message = "'NoNewlineService' does not implement interface member 'IDbService.PingAsync(CancellationToken)'"
                    }
                };

                var noNlPatches = generator.GeneratePatches(noNlDiag, repoDir);
                Assert(noNlPatches.Count == 1, "Expected 1 patch for no-newline file.");
                Assert(noNlPatches[0].UnifiedDiff.Contains("\\ No newline at end of file"),
                    $"Expected missing EOF newline marker in diff, got:\n{noNlPatches[0].UnifiedDiff}");

                string noNlPatchFile = Path.Combine(repoDir, "NoNewlineService.patch");
                File.WriteAllText(noNlPatchFile, noNlPatches[0].UnifiedDiff, new UTF8Encoding(false));

                RunGitCommand(repoDir, $"apply --verbose \"{noNlPatchFile}\"");
                byte[] noNlAfterBytes = File.ReadAllBytes(noNlPath);
                Assert(noNlAfterBytes[noNlAfterBytes.Length - 1] == (byte)'}',
                    "Expected git apply to preserve absence of trailing newline at EOF.");
            }
            finally
            {
                if (Directory.Exists(repoDir)) Directory.Delete(repoDir, true);
            }
        }

        static void Test_PatchGenerator_GeneratePatches_GitApplyPreservesUtf8BomAndCrlf()
        {
            string repoDir = Path.Combine(Path.GetTempPath(), $"git_apply_bom_crlf_{Guid.NewGuid():N}");
            Directory.CreateDirectory(repoDir);

            try
            {
                RunGitCommand(repoDir, "init");

                string ifacePath = Path.Combine(repoDir, "IBomWorker.cs");
                File.WriteAllText(ifacePath, "public interface IBomWorker\r\n{\r\n    void RunWork(string taskName);\r\n}\r\n", new UTF8Encoding(true));

                // Short file (3 lines) with UTF-8 BOM and CRLF so the unified diff hunk starts at line 1
                string classPath = Path.Combine(repoDir, "BomWorker.cs");
                string originalCrlf = "public class BomWorker : IBomWorker\r\n{\r\n}\r\n";
                File.WriteAllText(classPath, originalCrlf, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                var diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = classPath,
                        LineNumber = 1,
                        ColumnNumber = 14,
                        Message = "'BomWorker' does not implement interface member 'IBomWorker.RunWork(string)'"
                    }
                };

                var generator = new PatchGenerator(new InterfaceDefinitionResolver());
                var patches = generator.GeneratePatches(diagnostics, repoDir);
                Assert(patches.Count == 1, "Expected 1 patch for BomWorker.");
                Assert(patches[0].UnifiedDiff.Contains(" \uFEFFpublic class BomWorker"),
                    "Expected line-1 UTF-8 BOM to be preserved in unified diff.");

                string patchFile = Path.Combine(repoDir, "BomWorker.patch");
                File.WriteAllText(patchFile, patches[0].UnifiedDiff, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                RunGitCommand(repoDir, $"apply --verbose \"{patchFile}\"");

                byte[] appliedBytes = File.ReadAllBytes(classPath);
                Assert(appliedBytes.Length >= 3 && appliedBytes[0] == 0xEF && appliedBytes[1] == 0xBB && appliedBytes[2] == 0xBF,
                    "Expected UTF-8 BOM bytes (EF BB BF) to be preserved after git apply.");

                string appliedText = new UTF8Encoding(true).GetString(appliedBytes, 3, appliedBytes.Length - 3);
                Assert(appliedText.Contains("public virtual void RunWork(string taskName)"),
                    "Expected RunWork stub after git apply.");
                AssertNoBareLf(appliedText, "git apply on CRLF + BOM file");
            }
            finally
            {
                if (Directory.Exists(repoDir)) Directory.Delete(repoDir, true);
            }
        }

        static void Test_PatchGenerator_CreatePatchForFile_LineEndingsAndEdgeCases()
        {
            var generator = new PatchGenerator();
            string tempRoot = Path.Combine(Path.GetTempPath(), $"patch_diff_edge_{Guid.NewGuid():N}");
            string targetFile = Path.Combine(tempRoot, "Src", "Sample.cs");

            string stubLf = "        public virtual void Missing()\n        {\n            throw new NotImplementedException();\n        }";
            string stubCrlf = stubLf.Replace("\n", "\r\n");

            string multiLineTemplate = string.Join("\n", new[]
            {
                "using System;",
                "namespace EdgeTests",
                "{",
                "    public class TargetClass : ITarget",
                "    {",
                "        public void Existing1() { }",
                "        public void Existing2() { }",
                "        public void Existing3() { }",
                "        public void Existing4() { }",
                "    }",
                "",
                "    public class NeighborClass",
                "    {",
                "        public void Neighbor1() { }",
                "        public void Neighbor2() { }",
                "        public void Neighbor3() { }",
                "    }",
                "}",
                ""
            });

            var scenarios = new (string Name, string Content, string Stubs, string ClassName)[]
            {
                ("MultiLine LF", multiLineTemplate, stubLf, "TargetClass"),
                ("MultiLine CRLF with LF stub", multiLineTemplate.Replace("\n", "\r\n"), stubLf, "TargetClass"),
                ("MultiLine CRLF with CRLF stub", multiLineTemplate.Replace("\n", "\r\n"), stubCrlf, "TargetClass"),
                ("MultiLine CR", multiLineTemplate.Replace("\n", "\r"), stubLf, "TargetClass"),
                ("CR closing brace immediately after CR", "namespace N\r{\r    public class TargetClass : ITarget\r    {\r        void A() {}\r}\r}\r", stubLf, "TargetClass"),
                ("Single-line class", "public class TargetClass : ITarget { }", stubLf, "TargetClass"),
                ("Single-line class with trailing LF", "public class TargetClass : ITarget { }\n", stubLf, "TargetClass"),
                ("Class near start of file (<4 breaks before)", "class TargetClass : ITarget\n{\n    void M() {}\n}\n// 1\n// 2\n// 3\n// 4\n// 5\n// 6\n", stubLf, "TargetClass"),
                ("Class at very end of file (<5 breaks after)", "// 1\n// 2\n// 3\n// 4\n// 5\nclass TargetClass : ITarget\n{\n    void M() {}\n}", stubLf, "TargetClass"),
                ("Stub matching lines in 5-line post-insert margin (fallback)", multiLineTemplate, "    }\n\n    public class NeighborClass\n    {\n        public void Injected() { }", "TargetClass")
            };

            foreach (var sc in scenarios)
            {
                var candidate = generator.CreatePatchForFile(
                    targetFile,
                    sc.Content,
                    sc.Stubs,
                    sc.ClassName,
                    "ITarget",
                    tempRoot);

                Assert(candidate != null, $"Expected patch candidate for scenario '{sc.Name}'");

                int insertPos = PatchGenerator.FindClassInsertionPoint(sc.Content, sc.ClassName);
                string fullNewContent = sc.Content.Insert(insertPos, "\n" + sc.Stubs + "\n");
                string expectedDiff = ReferenceGenerateUnifiedDiff(
                    sc.Content,
                    fullNewContent,
                    "a/Src/Sample.cs",
                    "b/Src/Sample.cs");

                AssertExactDiffEquals(expectedDiff, candidate!.UnifiedDiff, sc.Name);
            }
        }

        static void Test_PatchGenerator_LargeFileDiff_ExactOutputAndBoundedAllocations()
        {
            var generator = new PatchGenerator();
            string tempRoot = Path.Combine(Path.GetTempPath(), $"patch_large_{Guid.NewGuid():N}");
            string targetFile = Path.Combine(tempRoot, "LargeService.cs");
            string stubs =
                "        public virtual Task<int> ComputeAsync(CancellationToken cancellationToken = default)\n" +
                "        {\n" +
                "            throw new NotImplementedException();\n" +
                "        }";

            foreach (string nl in new[] { "\n", "\r\n", "\r" })
            {
                string nlLabel = nl == "\n" ? "LF" : (nl == "\r\n" ? "CRLF" : "CR");
                var sb = new StringBuilder(20_000 * 56);
                sb.Append("using System;").Append(nl);
                sb.Append("namespace LargeTests").Append(nl);
                sb.Append("{").Append(nl);
                sb.Append("    public class LargeService : ILargeService").Append(nl);
                sb.Append("    {").Append(nl);
                for (int i = 0; i < 200; i++)
                {
                    sb.Append("        public int Prop").Append(i).Append(" { get; set; } = ").Append(i).Append(';').Append(nl);
                }
                sb.Append("    }").Append(nl);
                sb.Append("    public class TrailingFixture").Append(nl);
                sb.Append("    {").Append(nl);
                for (int i = 0; i < 19_790; i++)
                {
                    sb.Append("        // Trailing fixture line ").Append(i).Append(" for 20k line file verification").Append(nl);
                }
                sb.Append("    }").Append(nl);
                sb.Append("}").Append(nl);

                string largeContent = sb.ToString();
                int insertPos = PatchGenerator.FindClassInsertionPoint(largeContent, "LargeService");
                string largeModified = largeContent.Insert(insertPos, "\n" + stubs + "\n");

                string expectedDiff = ReferenceGenerateUnifiedDiff(
                    largeContent,
                    largeModified,
                    "a/LargeService.cs",
                    "b/LargeService.cs");

                var candidate = generator.CreatePatchForFile(
                    targetFile,
                    largeContent,
                    stubs,
                    "LargeService",
                    "ILargeService",
                    tempRoot);

                Assert(candidate != null, $"Expected candidate for 20k {nlLabel} file");
                AssertExactDiffEquals(expectedDiff, candidate!.UnifiedDiff, $"CreatePatchForFile 20k {nlLabel}");

                string directDiff = PatchGenerator.GenerateUnifiedDiff(
                    largeContent,
                    largeModified,
                    "a/LargeService.cs",
                    "b/LargeService.cs");
                AssertExactDiffEquals(expectedDiff, directDiff, $"GenerateUnifiedDiff 20k {nlLabel}");

                if (nl == "\n")
                {
                    // Warm up pooled buffers and JIT before checking thread allocations
                    for (int w = 0; w < 5; w++)
                    {
                        generator.CreatePatchForFile(targetFile, largeContent, stubs, "LargeService", "ILargeService", tempRoot);
                        PatchGenerator.GenerateUnifiedDiff(largeContent, largeModified, "a/LargeService.cs", "b/LargeService.cs");
                    }

                    long beforePatchAlloc = GC.GetAllocatedBytesForCurrentThread();
                    var measuredCandidate = generator.CreatePatchForFile(targetFile, largeContent, stubs, "LargeService", "ILargeService", tempRoot);
                    long patchAlloc = GC.GetAllocatedBytesForCurrentThread() - beforePatchAlloc;
                    GC.KeepAlive(measuredCandidate);

                    long beforeDiffAlloc = GC.GetAllocatedBytesForCurrentThread();
                    string measuredDiff = PatchGenerator.GenerateUnifiedDiff(largeContent, largeModified, "a/LargeService.cs", "b/LargeService.cs");
                    long diffAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeDiffAlloc;
                    GC.KeepAlive(measuredDiff);

                    const long maxAllowedBytes = 64 * 1024;
                    Assert(patchAlloc <= maxAllowedBytes,
                        $"Expected CreatePatchForFile on 20k lines to avoid full-file allocations (<= {maxAllowedBytes} B), but allocated {patchAlloc} B");
                    Assert(diffAlloc <= maxAllowedBytes,
                        $"Expected GenerateUnifiedDiff on 20k lines to avoid full-file line arrays (<= {maxAllowedBytes} B), but allocated {diffAlloc} B");
                }
            }
        }

        private static string ReferenceGenerateUnifiedDiff(
            string oldText,
            string newText,
            string oldHeader,
            string newHeader)
        {
            var oldLines = oldText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            var newLines = newText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

            int startCommon = 0;
            while (startCommon < oldLines.Length && startCommon < newLines.Length &&
                   oldLines[startCommon] == newLines[startCommon])
            {
                startCommon++;
            }

            int endCommonOld = oldLines.Length - 1;
            int endCommonNew = newLines.Length - 1;
            while (endCommonOld >= startCommon && endCommonNew >= startCommon &&
                   oldLines[endCommonOld] == newLines[endCommonNew])
            {
                endCommonOld--;
                endCommonNew--;
            }

            int contextBefore = Math.Max(0, startCommon - 3);
            int contextAfterOld = Math.Min(oldLines.Length, endCommonOld + 4);
            int contextAfterNew = Math.Min(newLines.Length, endCommonNew + 4);

            int hunkOldStart = contextBefore + 1;
            int hunkOldCount = contextAfterOld - contextBefore;
            int hunkNewStart = contextBefore + 1;
            int hunkNewCount = contextAfterNew - contextBefore;

            var sb = new StringBuilder();
            sb.AppendLine($"--- {oldHeader}");
            sb.AppendLine($"+++ {newHeader}");
            sb.AppendLine($"@@ -{hunkOldStart},{hunkOldCount} +{hunkNewStart},{hunkNewCount} @@");

            for (int i = contextBefore; i < startCommon; i++)
            {
                sb.AppendLine($" {oldLines[i]}");
            }

            for (int i = startCommon; i <= endCommonOld; i++)
            {
                sb.AppendLine($"-{oldLines[i]}");
            }

            for (int i = startCommon; i <= endCommonNew; i++)
            {
                sb.AppendLine($"+{newLines[i]}");
            }

            int afterLinesCount = Math.Min(oldLines.Length - (endCommonOld + 1), 3);
            for (int i = 0; i < afterLinesCount; i++)
            {
                sb.AppendLine($" {oldLines[endCommonOld + 1 + i]}");
            }

            return sb.ToString();
        }

        private static void AssertExactDiffEquals(string expected, string actual, string scenario)
        {
            Assert(string.Equals(expected, actual, StringComparison.Ordinal),
                $"Diff mismatch in scenario '{scenario}'.\nExpected ({expected.Length} chars):\n{expected}\nActual ({actual.Length} chars):\n{actual}");
        }

        static void Test_PatchGenerator_RepeatedMemberLookups_UseCacheAndGenerateCorrectStubs()
        {
            WithTempDirectory("patch_cache_test", tempDir =>
            {
                string ifaceFile = Path.Combine(tempDir, "ISqlWorker.cs");
                File.WriteAllText(ifaceFile, @"
public interface ISqlWorker
{
    Task<string> ExecuteJobAsync(string jobName, CancellationToken cancellationToken = default);
    Task ClearStateAsync();
}
");
                string classFile = Path.Combine(tempDir, "SqlWorker.cs");
                File.WriteAllText(classFile, @"
public class SqlWorker : ISqlWorker
{
    public virtual async Task<string> ExecuteJobAsync(string jobName, int retryCount = 3, CancellationToken cancellationToken = default)
    {
        return ""done"";
    }
}
");
                // Diagnostics for two missing members on the same class
                var diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = classFile,
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'SqlWorker' does not implement interface member 'ISqlWorker.ExecuteJobAsync(string, CancellationToken)'"
                    },
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = classFile,
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'SqlWorker' does not implement interface member 'ISqlWorker.ClearStateAsync()'"
                    }
                };

                var resolver = new InterfaceDefinitionResolver();
                var generator = new PatchGenerator(resolver);

                var patches = generator.GeneratePatches(diagnostics, tempDir);
                Assert(patches.Count == 1, $"Expected 1 patch file, got {patches.Count}");

                string diff = patches[0].UnifiedDiff;
                // Verify interpreted regex correctly matched the overload and delegated
                Assert(diff.Contains("return ExecuteJobAsync(jobName, 3, cancellationToken);"),
                    $"Expected delegation call in diff, got:\n{diff}");
                // Verify missing method without overload generates NotImplementedException
                Assert(diff.Contains("throw new NotImplementedException();"),
                    $"Expected NotImplementedException in diff, got:\n{diff}");

                // Delete the interface file from disk to verify second run uses cached content
                File.Delete(ifaceFile);
                var patches2 = generator.GeneratePatches(diagnostics, tempDir);
                Assert(patches2.Count == 1, "Expected patch generation to succeed from cache after file deletion.");
                Assert(patches2[0].UnifiedDiff == diff, "Expected identical diff output from cache.");
            });
        }

        static void Test_PatchGenerator_ProjectRelativePaths_ResolvesViaProjectPathAndSearchRoot()
        {
            string originalCwd = Directory.GetCurrentDirectory();
            string tempRoot = Path.Combine(Path.GetTempPath(), $"patch_proj_rel_{Guid.NewGuid():N}");
            string outsideCwd = Path.Combine(Path.GetTempPath(), $"patch_outside_cwd_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRoot);
            Directory.CreateDirectory(outsideCwd);

            try
            {
                Directory.CreateDirectory(Path.Combine(tempRoot, ".git"));
                string contractsDir = Path.Combine(tempRoot, "Contracts");
                string projectDir = Path.Combine(tempRoot, "CollationModifier");
                string servicesDir = Path.Combine(projectDir, "Services");
                Directory.CreateDirectory(contractsDir);
                Directory.CreateDirectory(servicesDir);

                string csprojPath = Path.Combine(projectDir, "CollationModifier.csproj");
                File.WriteAllText(csprojPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

                // Place interface in sibling Contracts/ folder so FindRepoRoot(targetFilePath) is required when projectRoot is unset
                File.WriteAllText(Path.Combine(contractsDir, "IRemoteCatalog.cs"), @"
public interface IRemoteCatalog
{
    Task<IReadOnlyList<string>> FetchEntriesAsync(string filter, CancellationToken cancellationToken = default);
}
");

                string implPath = Path.Combine(servicesDir, "RemoteCatalog.cs");
                File.WriteAllText(implPath, @"
public class RemoteCatalog : IRemoteCatalog
{
}
");

                Directory.SetCurrentDirectory(outsideCwd);
                var parser = new MSBuildLogParser();

                // 1. Rooted ProjectPath with unset projectRoot (CWD outside repo)
                string rootedProjLog = $"Services/RemoteCatalog.cs(2,14): error CS0535: 'RemoteCatalog' does not implement interface member 'IRemoteCatalog.FetchEntriesAsync(string, CancellationToken)' [{csprojPath}]";
                var rootedProjDiags = parser.ParseText(rootedProjLog);
                Assert(rootedProjDiags.Count == 1, "Expected 1 parsed diagnostic for rooted ProjectPath log");

                var generator = new PatchGenerator(new InterfaceDefinitionResolver());
                var patchesUnsetRoot = generator.GeneratePatches(rootedProjDiags);
                Assert(patchesUnsetRoot.Count == 1, $"Expected 1 patch when projectRoot is unset, got {patchesUnsetRoot.Count}");
                Assert(Path.GetFullPath(patchesUnsetRoot[0].TargetFilePath) == Path.GetFullPath(implPath),
                    $"Expected TargetFilePath '{implPath}', got '{patchesUnsetRoot[0].TargetFilePath}'");
                Assert(patchesUnsetRoot[0].UnifiedDiff.Contains("Task<IReadOnlyList<string>> FetchEntriesAsync(string filter, CancellationToken cancellationToken = default)"),
                    $"Expected interface signature from repo root Contracts/, got:\n{patchesUnsetRoot[0].UnifiedDiff}");
                Assert(patchesUnsetRoot[0].UnifiedDiff.Contains("--- a/CollationModifier/Services/RemoteCatalog.cs"),
                    $"Expected repo-relative diff header, got:\n{patchesUnsetRoot[0].UnifiedDiff}");

                // 2. Relative ProjectPath resolved against explicit root
                string relProjLog = "Services/RemoteCatalog.cs(2,14): error CS0535: 'RemoteCatalog' does not implement interface member 'IRemoteCatalog.FetchEntriesAsync(string, CancellationToken)' [CollationModifier/CollationModifier.csproj]";
                var relProjDiags = parser.ParseText(relProjLog);
                var patchesRelProj = new PatchGenerator(new InterfaceDefinitionResolver()).GeneratePatches(relProjDiags, tempRoot);
                Assert(patchesRelProj.Count == 1, $"Expected 1 patch for relative ProjectPath, got {patchesRelProj.Count}");
                Assert(Path.GetFullPath(patchesRelProj[0].TargetFilePath) == Path.GetFullPath(implPath),
                    $"Expected TargetFilePath '{implPath}', got '{patchesRelProj[0].TargetFilePath}'");

                // 3. Unset projectRoot without .git directory falls back to project directory for interface lookup
                Directory.Delete(Path.Combine(tempRoot, ".git"), true);
                string abstractionsDir = Path.Combine(projectDir, "Abstractions");
                string nestedImplDir = Path.Combine(projectDir, "Impl", "Nested");
                Directory.CreateDirectory(abstractionsDir);
                Directory.CreateDirectory(nestedImplDir);

                File.WriteAllText(Path.Combine(abstractionsDir, "ILocalRule.cs"), @"
public interface ILocalRule
{
    bool ValidateRule(string inputCode);
}
");
                string nestedImplPath = Path.Combine(nestedImplDir, "LocalRule.cs");
                File.WriteAllText(nestedImplPath, @"
public class LocalRule : ILocalRule
{
}
");
                string noGitLog = $"Impl/Nested/LocalRule.cs(2,14): error CS0535: 'LocalRule' does not implement interface member 'ILocalRule.ValidateRule(string)' [{csprojPath}]";
                var noGitDiags = parser.ParseText(noGitLog);
                var noGitPatches = new PatchGenerator(new InterfaceDefinitionResolver()).GeneratePatches(noGitDiags);
                Assert(noGitPatches.Count == 1, $"Expected 1 patch using project directory search root without .git, got {noGitPatches.Count}");
                Assert(noGitPatches[0].UnifiedDiff.Contains("public virtual bool ValidateRule(string inputCode)"),
                    $"Expected bool ValidateRule(string inputCode) resolved from project directory, got:\n{noGitPatches[0].UnifiedDiff}");
            }
            finally
            {
                Directory.SetCurrentDirectory(originalCwd);
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                if (Directory.Exists(outsideCwd)) Directory.Delete(outsideCwd, true);
            }
        }

        static void Test_PatchGenerator_MultiProjectLogs_ResolvesDistinctFilesWithSameRelativePath()
        {
            string solutionRoot = Path.Combine(Path.GetTempPath(), $"patch_multiproj_{Guid.NewGuid():N}");
            Directory.CreateDirectory(solutionRoot);

            try
            {
                string projADir = Path.Combine(solutionRoot, "ProjectAlpha", "Services");
                string projBDir = Path.Combine(solutionRoot, "ProjectBeta", "Services");
                Directory.CreateDirectory(projADir);
                Directory.CreateDirectory(projBDir);

                File.WriteAllText(Path.Combine(projADir, "ISyncAgent.cs"), @"
public interface ISyncAgent
{
    Task<int> RunBatchAsync(string batchId);
}
");
                string workerA = Path.Combine(projADir, "SyncAgent.cs");
                File.WriteAllText(workerA, @"
public class SyncAgent : ISyncAgent
{
}
");

                File.WriteAllText(Path.Combine(projBDir, "ISyncAgent.cs"), @"
public interface ISyncAgent
{
    Task<bool> VerifyChecksumAsync(string batchId);
}
");
                string workerB = Path.Combine(projBDir, "SyncAgent.cs");
                File.WriteAllText(workerB, @"
public class SyncAgent : ISyncAgent
{
}
");

                string multiProjLog = @"
Services/SyncAgent.cs(2,14): error CS0535: 'SyncAgent' does not implement interface member 'ISyncAgent.RunBatchAsync(string)' [ProjectAlpha/ProjectAlpha.csproj]
Services/SyncAgent.cs(2,14): error CS0535: 'SyncAgent' does not implement interface member 'ISyncAgent.VerifyChecksumAsync(string)' [ProjectBeta/ProjectBeta.csproj]
";

                var diagnostics = new MSBuildLogParser().ParseText(multiProjLog);
                Assert(diagnostics.Count == 2, $"Expected 2 diagnostics, got {diagnostics.Count}");

                var generator = new PatchGenerator(new InterfaceDefinitionResolver());
                var patches = generator.GeneratePatches(diagnostics, solutionRoot);
                Assert(patches.Count == 2, $"Expected 2 separate patches for ProjectAlpha and ProjectBeta, got {patches.Count}");

                var patchA = patches.FirstOrDefault(p => Path.GetFullPath(p.TargetFilePath) == Path.GetFullPath(workerA));
                var patchB = patches.FirstOrDefault(p => Path.GetFullPath(p.TargetFilePath) == Path.GetFullPath(workerB));
                Assert(patchA != null, "Expected patch targeting ProjectAlpha/Services/SyncAgent.cs");
                Assert(patchB != null, "Expected patch targeting ProjectBeta/Services/SyncAgent.cs");
                Assert(patchA!.UnifiedDiff.Contains("Task<int> RunBatchAsync(string batchId)"), $"Expected ProjectAlpha method signature, got:\n{patchA.UnifiedDiff}");
                Assert(patchB!.UnifiedDiff.Contains("Task<bool> VerifyChecksumAsync(string batchId)"), $"Expected ProjectBeta method signature, got:\n{patchB.UnifiedDiff}");
            }
            finally
            {
                if (Directory.Exists(solutionRoot)) Directory.Delete(solutionRoot, true);
            }
        }

        static void Test_PatchGenerator_RootRelativeFallback_WhenProjectPathEmptyOrCandidateMissing()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"patch_root_fallback_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRoot);

            try
            {
                string subServicesDir = Path.Combine(tempRoot, "SubModule", "Services");
                Directory.CreateDirectory(subServicesDir);

                File.WriteAllText(Path.Combine(subServicesDir, "IAuditSink.cs"), @"
public interface IAuditSink
{
    void WriteEntry(string category);
    void FlushEntries();
}
");
                string targetFile = Path.Combine(subServicesDir, "AuditSink.cs");
                File.WriteAllText(targetFile, @"
public class AuditSink : IAuditSink
{
}
");

                // 1. Empty ProjectPath falls back to root
                var emptyProjDiags = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = "SubModule/Services/AuditSink.cs",
                        ProjectPath = string.Empty,
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'AuditSink' does not implement interface member 'IAuditSink.WriteEntry(string)'"
                    }
                };

                var generator = new PatchGenerator(new InterfaceDefinitionResolver());
                var patchesEmptyProj = generator.GeneratePatches(emptyProjDiags, tempRoot);
                Assert(patchesEmptyProj.Count == 1, $"Expected 1 patch when ProjectPath is empty, got {patchesEmptyProj.Count}");
                Assert(Path.GetFullPath(patchesEmptyProj[0].TargetFilePath) == Path.GetFullPath(targetFile),
                    $"Expected fallback to root file '{targetFile}', got '{patchesEmptyProj[0].TargetFilePath}'");

                // 2. Non-empty ProjectPath where FilePath is already root-relative (SubModule/SubModule/Services/AuditSink.cs missing -> falls back to root)
                var rootRelWithProjDiags = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = "SubModule/Services/AuditSink.cs",
                        ProjectPath = "SubModule/SubModule.csproj",
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'AuditSink' does not implement interface member 'IAuditSink.FlushEntries()'"
                    }
                };

                var patchesFallback = generator.GeneratePatches(rootRelWithProjDiags, tempRoot);
                Assert(patchesFallback.Count == 1, $"Expected 1 patch when project candidate is missing and root candidate exists, got {patchesFallback.Count}");
                Assert(patchesFallback[0].UnifiedDiff.Contains("public virtual void FlushEntries()"),
                    $"Expected FlushEntries stub in diff, got:\n{patchesFallback[0].UnifiedDiff}");
            }
            finally
            {
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }

        static void Test_Launcher_OutsideRootAndFlagOverrides_PreservesRepoRootHelpAndExplicitFlags()
        {
            string originalCwd = Directory.GetCurrentDirectory();
            string outsideCwd = Path.Combine(Path.GetTempPath(), $"launcher_outside_{Guid.NewGuid():N}");
            string customProjectRoot = Path.Combine(Path.GetTempPath(), $"launcher_custom_proj_{Guid.NewGuid():N}");
            Directory.CreateDirectory(outsideCwd);
            Directory.CreateDirectory(customProjectRoot);

            try
            {
                string launcherPath = FindLauncherScriptPath();
                string cmdLauncherPath = FindLauncherCmdPath();
                string repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(launcherPath)!, ".."));

                string bashContent = File.ReadAllText(launcherPath);
                Assert(bashContent.Contains("--project-root \"$REPO_ROOT\""), "bin/msbuild-patcher must forward --project-root \"$REPO_ROOT\"");

                string cmdContent = File.ReadAllText(cmdLauncherPath);
                Assert(cmdContent.Contains("setlocal"), "bin/msbuild-patcher.cmd must use setlocal");
                Assert(cmdContent.Contains("--project-root \"%REPO_ROOT%\""), "bin/msbuild-patcher.cmd must forward --project-root \"%REPO_ROOT%\"");

                Directory.SetCurrentDirectory(outsideCwd);

                // 1. Program.Main detects -h/--help after wrapper --project-root flag without creating output dir
                int helpShortExit = MSBuildDiagnosticPatcher.Program.Main(new[] { "--project-root", repoRoot, "-h" });
                int helpLongExit = MSBuildDiagnosticPatcher.Program.Main(new[] { "--project-root", repoRoot, "--help" });
                Assert(helpShortExit == 0, $"Expected exit code 0 for -h after --project-root, got {helpShortExit}");
                Assert(helpLongExit == 0, $"Expected exit code 0 for --help after --project-root, got {helpLongExit}");
                Assert(!Directory.Exists(Path.Combine(outsideCwd, "build-diagnostics")),
                    "Help invocation must not create build-diagnostics directory");

                // 2. Execute launcher process from outside REPO_ROOT
                (int ExitCode, string Output) RunLauncher(params string[] launcherArgs)
                {
                    var psi = new ProcessStartInfo
                    {
                        WorkingDirectory = outsideCwd,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };

                    if (OperatingSystem.IsWindows())
                    {
                        psi.FileName = "cmd.exe";
                        string quotedArgs = string.Join(" ", launcherArgs.Select(a => $"\"{a}\""));
                        psi.Arguments = launcherArgs.Length == 0
                            ? $"/c \"\"{cmdLauncherPath}\"\""
                            : $"/c \"\"{cmdLauncherPath}\" {quotedArgs}\"";
                    }
                    else
                    {
                        psi.FileName = "bash";
                        psi.ArgumentList.Add(launcherPath);
                        foreach (var arg in launcherArgs)
                        {
                            psi.ArgumentList.Add(arg);
                        }
                    }

                    using var proc = Process.Start(psi)!;
                    string stdout = proc.StandardOutput.ReadToEnd();
                    string stderr = proc.StandardError.ReadToEnd();
                    proc.WaitForExit();
                    return (proc.ExitCode, stdout + "\n" + stderr);
                }

                // 2a. Empty arguments invocation prints help and returns 0
                var emptyRun = RunLauncher();
                Assert(emptyRun.ExitCode == 0, $"Expected exit code 0 for empty-arg launcher run, got {emptyRun.ExitCode}:\n{emptyRun.Output}");
                Assert(emptyRun.Output.Contains("Usage:"), $"Expected help output for empty-arg launcher run, got:\n{emptyRun.Output}");

                // 2b. -h invocation through launcher prints help and returns 0
                var helpRun = RunLauncher("-h");
                Assert(helpRun.ExitCode == 0, $"Expected exit code 0 for -h launcher run, got {helpRun.ExitCode}:\n{helpRun.Output}");
                Assert(helpRun.Output.Contains("Usage:"), $"Expected help output for -h launcher run, got:\n{helpRun.Output}");

                // 2c. Outside-root invocation resolves repo project-relative CS0535 log via default REPO_ROOT while writing output to CWD
                string repoRelativeLog = Path.Combine(outsideCwd, "repo_rel.log");
                File.WriteAllText(repoRelativeLog,
                    "Services/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member 'IDatabaseService.AlterCollationAsync(string, string, CancellationToken)' [CollationModifier/CollationModifier.csproj]\n");

                var repoRelRun = RunLauncher(repoRelativeLog);
                Assert(repoRelRun.ExitCode == 1, $"Expected exit code 1 without -a when error is unpatched, got {repoRelRun.ExitCode}:\n{repoRelRun.Output}");

                string generatedPatchPath = Path.Combine(outsideCwd, "build-diagnostics", "DatabaseService.patch");
                Assert(File.Exists(generatedPatchPath),
                    $"Expected patch written under outside CWD at '{generatedPatchPath}'. Output:\n{repoRelRun.Output}");
                string patchContent = File.ReadAllText(generatedPatchPath);
                Assert(patchContent.Contains("AlterCollationAsync(string databaseName, string newCollation, CancellationToken cancellationToken = default)"),
                    $"Expected IDatabaseService.AlterCollationAsync signature resolved from REPO_ROOT, got:\n{patchContent}");

                Directory.Delete(Path.Combine(outsideCwd, "build-diagnostics"), true);

                // 2d. Explicit -p overrides launcher's --project-root default while outputDir still defaults to outsideCwd/build-diagnostics
                File.WriteAllText(Path.Combine(customProjectRoot, "ICustomTask.cs"), @"
public interface ICustomTask
{
    string ExecuteCustom(int retries);
}
");
                string customClassFile = Path.Combine(customProjectRoot, "CustomTask.cs");
                File.WriteAllText(customClassFile, @"
public class CustomTask : ICustomTask
{
}
");
                string customLog = Path.Combine(outsideCwd, "custom_proj.log");
                File.WriteAllText(customLog,
                    "CustomTask.cs(2,14): error CS0535: 'CustomTask' does not implement interface member 'ICustomTask.ExecuteCustom(int)'\n");

                var overrideRun = RunLauncher(customLog, "-p", customProjectRoot, "-a", "-y");
                Assert(overrideRun.ExitCode == 0, $"Expected exit code 0 when explicit -p remedies custom project error, got {overrideRun.ExitCode}:\n{overrideRun.Output}");
                Assert(File.ReadAllText(customClassFile).Contains("public virtual string ExecuteCustom(int retries)"),
                    "Expected CustomTask.cs in customProjectRoot to be patched via -p override");
                Assert(File.Exists(Path.Combine(outsideCwd, "build-diagnostics", "diagnostic-report.json")),
                    "Expected diagnostic-report.json in outsideCwd/build-diagnostics when -o is omitted");
            }
            finally
            {
                Directory.SetCurrentDirectory(originalCwd);
                if (Directory.Exists(outsideCwd)) Directory.Delete(outsideCwd, true);
                if (Directory.Exists(customProjectRoot)) Directory.Delete(customProjectRoot, true);
            }
        }

        // 5. PatchApplicator Tests
        static void Test_PatchApplicator_ApplyPatch()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"patch_test_{Guid.NewGuid():N}.cs");
            try
            {
                string originalCode = @"
namespace Demo
{
    // Class comment preserved
    public class DemoService : IDemoService
    {
        public void ExistingMethod()
        {
            // do not delete
        }
    }
}
";
                File.WriteAllText(tempFile, originalCode);

                var patchCandidate = new PatchCandidate
                {
                    TargetFilePath = tempFile,
                    TargetTypeName = "DemoService",
                    MemberSignature = "public virtual void MissingMethod()",
                    GeneratedCode = "        public virtual void MissingMethod()\n        {\n            throw new NotImplementedException();\n        }"
                };

                var applicator = new PatchApplicator(Path.GetDirectoryName(tempFile));
                bool applied = applicator.ApplyPatch(patchCandidate, requireConfirmation: false);

                Assert(applied, "Expected patch application to succeed.");
                string patchedCode = File.ReadAllText(tempFile);

                Assert(patchedCode.Contains("Class comment preserved"), "Comments must be preserved.");
                Assert(patchedCode.Contains("ExistingMethod()"), "Existing methods must be preserved.");
                Assert(patchedCode.Contains("MissingMethod()"), "Missing method must be inserted.");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        static void Test_PatchApplicator_GuardsDuplicate()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"patch_test_guard_{Guid.NewGuid():N}.cs");
            try
            {
                string originalCode = @"
public class DemoService : IDemoService
{
    public virtual void MissingMethod() { }
}
";
                File.WriteAllText(tempFile, originalCode);

                var patchCandidate = new PatchCandidate
                {
                    TargetFilePath = tempFile,
                    TargetTypeName = "DemoService",
                    MemberSignature = "public virtual void MissingMethod()",
                    GeneratedCode = "public virtual void MissingMethod() { }"
                };

                var applicator = new PatchApplicator(Path.GetDirectoryName(tempFile));
                bool applied = applicator.ApplyPatch(patchCandidate, requireConfirmation: false);

                Assert(applied, "Expected patch applicator to report true on already-applied member.");
                string content = File.ReadAllText(tempFile);
                int count = content.Split(new[] { "MissingMethod" }, StringSplitOptions.None).Length - 1;
                Assert(count == 1, $"Expected exactly 1 occurrence of MissingMethod, found {count}");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        static void Test_PatchApplicator_PreservesBomAndNativeLineEndings()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"patch_bom_nl_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            try
            {
                var applicator = new PatchApplicator(tempDir);

                // 1. UTF-8 with BOM + CRLF file, given a stub containing bare LF newlines
                string utf8BomFile = Path.Combine(tempDir, "Utf8BomService.cs");
                string crlfSource = "namespace Demo\r\n{\r\n    public class Utf8BomService : IService\r\n    {\r\n        public void Existing()\r\n        {\r\n        }\r\n    }\r\n}\r\n";
                File.WriteAllText(utf8BomFile, crlfSource, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                var candidate1 = new PatchCandidate
                {
                    TargetFilePath = utf8BomFile,
                    TargetTypeName = "Utf8BomService",
                    MemberSignature = "public virtual void AddedMethod()",
                    GeneratedCode = "        public virtual void AddedMethod()\n        {\n            throw new NotImplementedException();\n        }"
                };

                Assert(applicator.ApplyPatch(candidate1, requireConfirmation: false), "Expected UTF-8 BOM patch to apply.");
                byte[] utf8BomBytes = File.ReadAllBytes(utf8BomFile);
                Assert(utf8BomBytes.Length >= 3 && utf8BomBytes[0] == 0xEF && utf8BomBytes[1] == 0xBB && utf8BomBytes[2] == 0xBF,
                    "Expected UTF-8 BOM (EF BB BF) to be preserved by PatchApplicator.");
                string utf8BomContent = new UTF8Encoding(true).GetString(utf8BomBytes, 3, utf8BomBytes.Length - 3);
                Assert(utf8BomContent.Contains("AddedMethod()"), "Expected AddedMethod in UTF-8 BOM file.");
                AssertNoBareLf(utf8BomContent, "UTF-8 BOM CRLF file after PatchApplicator");

                // 2. UTF-8 without BOM + LF file, given a stub containing CRLF newlines
                string utf8NoBomFile = Path.Combine(tempDir, "Utf8NoBomService.cs");
                string lfSource = "namespace Demo\n{\n    public class Utf8NoBomService : IService\n    {\n    }\n}\n";
                File.WriteAllText(utf8NoBomFile, lfSource, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                var candidate2 = new PatchCandidate
                {
                    TargetFilePath = utf8NoBomFile,
                    TargetTypeName = "Utf8NoBomService",
                    MemberSignature = "public virtual void AddedLfMethod()",
                    GeneratedCode = "        public virtual void AddedLfMethod()\r\n        {\r\n            throw new NotImplementedException();\r\n        }"
                };

                Assert(applicator.ApplyPatch(candidate2, requireConfirmation: false), "Expected UTF-8 no-BOM patch to apply.");
                byte[] noBomBytes = File.ReadAllBytes(utf8NoBomFile);
                Assert(!(noBomBytes.Length >= 3 && noBomBytes[0] == 0xEF && noBomBytes[1] == 0xBB && noBomBytes[2] == 0xBF),
                    "Expected UTF-8 file without BOM to remain without BOM.");
                string lfContent = Encoding.UTF8.GetString(noBomBytes);
                Assert(!lfContent.Contains('\r'), "Expected LF file to contain no '\\r' characters after patching.");
                Assert(lfContent.Contains("AddedLfMethod()"), "Expected AddedLfMethod in LF file.");

                // 3. UTF-16 LE BOM + CRLF file
                string utf16File = Path.Combine(tempDir, "Utf16Service.cs");
                File.WriteAllText(utf16File, crlfSource.Replace("Utf8BomService", "Utf16Service"), new UnicodeEncoding(bigEndian: false, byteOrderMark: true));

                var candidate3 = new PatchCandidate
                {
                    TargetFilePath = utf16File,
                    TargetTypeName = "Utf16Service",
                    MemberSignature = "public virtual void AddedUtf16Method()",
                    GeneratedCode = "        public virtual void AddedUtf16Method()\n        {\n            throw new NotImplementedException();\n        }"
                };

                Assert(applicator.ApplyPatch(candidate3, requireConfirmation: false), "Expected UTF-16 LE BOM patch to apply.");
                byte[] utf16Bytes = File.ReadAllBytes(utf16File);
                Assert(utf16Bytes.Length >= 2 && utf16Bytes[0] == 0xFF && utf16Bytes[1] == 0xFE,
                    "Expected UTF-16 LE BOM (FF FE) to be preserved by PatchApplicator.");
                string utf16Content = new UnicodeEncoding(false, true).GetString(utf16Bytes, 2, utf16Bytes.Length - 2);
                AssertNoBareLf(utf16Content, "UTF-16 LE CRLF file after PatchApplicator");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_PatchApplicator_MultiMemberDuplicateGuardFiltersExistingMembers()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"patch_multimember_guard_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            try
            {
                string ifaceFile = Path.Combine(tempDir, "ISyncService.cs");
                File.WriteAllText(ifaceFile, @"
using System;
using System.Threading;
using System.Threading.Tasks;

public interface ISyncService
{
    Task<string> SyncAsync(string dbName, IProgress<int>? progress = null, CancellationToken cancellationToken = default);
    Task ResetAsync(string dbName, CancellationToken cancellationToken = default);
    string CurrentStatus { get; }
}
");

                // Class already implements SyncAsync with `async`, custom body, different parameter names, and System.Threading.CancellationToken
                string classFile = Path.Combine(tempDir, "SyncService.cs");
                File.WriteAllText(classFile, @"
using System;
using System.Threading.Tasks;

public class SyncService : ISyncService
{
    public async Task<string> SyncAsync(
        string database,
        IProgress<int> reporter,
        System.Threading.CancellationToken token = default)
    {
        await Task.Yield();
        return database;
    }
}
");

                var diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = classFile,
                        LineNumber = 5,
                        ColumnNumber = 14,
                        Message = "'SyncService' does not implement interface member 'ISyncService.SyncAsync(string, IProgress<int>, CancellationToken)'"
                    },
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = classFile,
                        LineNumber = 5,
                        ColumnNumber = 14,
                        Message = "'SyncService' does not implement interface member 'ISyncService.ResetAsync(string, CancellationToken)'"
                    },
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = classFile,
                        LineNumber = 5,
                        ColumnNumber = 14,
                        Message = "'SyncService' does not implement interface member 'ISyncService.CurrentStatus'"
                    }
                };

                var generator = new PatchGenerator(new InterfaceDefinitionResolver());
                var patches = generator.GeneratePatches(diagnostics, tempDir);
                Assert(patches.Count == 1, $"Expected 1 combined PatchCandidate, got {patches.Count}");
                Assert(patches[0].Members.Count == 3, $"Expected 3 per-member entries, got {patches[0].Members.Count}");
                Assert(patches[0].MemberSignature.Contains("SyncAsync") && patches[0].MemberSignature.Contains("ResetAsync"),
                    $"Expected MemberSignature to list member signatures, got: {patches[0].MemberSignature}");

                var applicator = new PatchApplicator(tempDir);
                bool applied = applicator.ApplyPatch(patches[0], requireConfirmation: false);
                Assert(applied && patches[0].IsApplied, "Expected multi-member patch application to succeed.");

                string updated = File.ReadAllText(classFile);
                int syncCount = Regex.Matches(updated, @"\bSyncAsync\s*\(").Count;
                int resetCount = Regex.Matches(updated, @"\bResetAsync\s*\(").Count;
                int propCount = Regex.Matches(updated, @"\bCurrentStatus\b").Count;

                Assert(syncCount == 1, $"Expected SyncAsync NOT to be duplicated (preventing CS0111), found {syncCount} declarations:\n{updated}");
                Assert(updated.Contains("await Task.Yield();"), "Expected existing async custom body of SyncAsync to remain intact.");
                Assert(resetCount == 1, $"Expected missing ResetAsync to be inserted once, found {resetCount}:\n{updated}");
                Assert(propCount == 1, $"Expected missing CurrentStatus property to be inserted once, found {propCount}:\n{updated}");

                // Re-applying the same multi-member candidate must be idempotent
                string snapshotAfterFirstApply = updated;
                bool appliedAgain = applicator.ApplyPatch(patches[0], requireConfirmation: false);
                Assert(appliedAgain, "Expected second ApplyPatch call to return true.");
                Assert(File.ReadAllText(classFile) == snapshotAfterFirstApply, "Expected second ApplyPatch call not to modify file.");

                // Fallback verification: manually constructed multi-member PatchCandidate (Members left empty)
                var manualCandidate = new PatchCandidate
                {
                    TargetFilePath = classFile,
                    TargetTypeName = "SyncService",
                    GeneratedCode =
                        "        public virtual Task ResetAsync(string dbName, System.Threading.CancellationToken cancellationToken = default)\n        {\n            throw new NotImplementedException();\n        }\n\n" +
                        "        public virtual void ExtraAction(int retries)\n        {\n            throw new NotImplementedException();\n        }"
                };
                Assert(applicator.ApplyPatch(manualCandidate, requireConfirmation: false), "Expected manual multi-member fallback patch to apply.");
                string afterManual = File.ReadAllText(classFile);
                Assert(Regex.Matches(afterManual, @"\bResetAsync\s*\(").Count == 1, "Manual fallback must not duplicate ResetAsync.");
                Assert(Regex.Matches(afterManual, @"\bExtraAction\s*\(").Count == 1, "Manual fallback must insert missing ExtraAction.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_PatchGenerator_DownstreamDiscovery_HandlesInterpolatedHolesRawStringsAndQuotedDefaults()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"patch_downstream_lexer_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            try
            {
                // 1. Direct CSharpLexer quote-delimiter control verification
                string sample = "string a = $\"x={Wrap(\"}\")}\";\r\nstring b = @\"verbatim \"\" } \"\"\"; /* } */ string raw = $$\"\"\"\n{{{Wrap(\"\"\"}\"\"\")}}}\n\"\"\"; char c = '}'; // 'x'";
                string defaultMasked = CSharpLexer.MaskCommentsAndLiterals(sample);
                string spaceMasked = CSharpLexer.MaskCommentsAndLiterals(sample, preserveQuoteDelimiters: false);

                Assert(defaultMasked.Length == sample.Length && spaceMasked.Length == sample.Length,
                    "MaskCommentsAndLiterals must preserve exact source length.");
                Assert(defaultMasked.Contains('"') && defaultMasked.Contains('\''),
                    "Default MaskCommentsAndLiterals should preserve outer quote delimiters.");
                Assert(!spaceMasked.Contains('"') && !spaceMasked.Contains('\''),
                    $"preserveQuoteDelimiters=false must mask all quote delimiters to spaces, got:\n{spaceMasked}");
                for (int i = 0; i < sample.Length; i++)
                {
                    if (sample[i] == '\r' || sample[i] == '\n')
                    {
                        Assert(spaceMasked[i] == sample[i], $"Expected line break preserved at index {i}.");
                    }
                }

                // 2. Downstream CS0535 discovery with interpolated holes, multi-dollar raw strings, and quoted defaults
                string ifaceFile = Path.Combine(tempDir, "ITelemetrySink.cs");
                File.WriteAllText(ifaceFile, @"
using System.Threading;
using System.Threading.Tasks;

public interface ITelemetrySink
{
    string DefaultBanner() => $""banner: {string.Concat(""}"", "";"")}"";
    Task RecordEventAsync(string name, string category = ""general,ops=default"", char delimiter = ',', CancellationToken cancellationToken = default);
    Task FlushAsync(CancellationToken cancellationToken = default);
}
");

                string primaryFile = Path.Combine(tempDir, "TelemetrySink.cs");
                File.WriteAllText(primaryFile, @"
using System.Threading;
using System.Threading.Tasks;

public class TelemetrySink : ITelemetrySink
{
}
");

                string downstreamFakeFile = Path.Combine(tempDir, "FakeTelemetrySink.cs");
                File.WriteAllText(downstreamFakeFile, @"
using System.Threading;
using System.Threading.Tasks;

public class FakeTelemetrySink : ITelemetrySink
{
    private static string Wrap(string s) => s;

    public string BuildPayload() => $""item: {Wrap(""}"")}; {$$""""""
        { ""nested"": ""{{Wrap(""""""};"""""")}}"" }
        """"""}"";

    public Task RecordEventAsync(
        string eventName,
        string group = ""custom,a=b"",
        char sep = ';',
        CancellationToken token = default)
    {
        return Task.CompletedTask;
    }
}
");

                var diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = primaryFile,
                        LineNumber = 5,
                        ColumnNumber = 14,
                        Message = "'TelemetrySink' does not implement interface member 'ITelemetrySink.RecordEventAsync(string, string, char, CancellationToken)'"
                    },
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = primaryFile,
                        LineNumber = 5,
                        ColumnNumber = 14,
                        Message = "'TelemetrySink' does not implement interface member 'ITelemetrySink.FlushAsync(CancellationToken)'"
                    }
                };

                var generator = new PatchGenerator(new InterfaceDefinitionResolver());
                var patches = generator.GeneratePatches(diagnostics, tempDir);

                var downstreamPatch = patches.FirstOrDefault(p => p.TargetTypeName == "FakeTelemetrySink");
                Assert(downstreamPatch != null, "Expected downstream patch candidate for FakeTelemetrySink.");
                Assert(downstreamPatch!.Members.Count == 1 && downstreamPatch.Members[0].MemberName == "FlushAsync",
                    $"Expected FakeTelemetrySink downstream patch to contain ONLY missing FlushAsync (recognizing RecordEventAsync after interpolated hole & raw string), got: [{string.Join(", ", downstreamPatch.Members.Select(m => m.MemberName))}]");

                var applicator = new PatchApplicator();
                Assert(applicator.ApplyPatch(downstreamPatch, requireConfirmation: false), "Expected downstream patch to apply cleanly.");
                string updatedFake = File.ReadAllText(downstreamFakeFile);
                Assert(Regex.Matches(updatedFake, @"\bRecordEventAsync\s*\(").Count == 1,
                    $"Expected RecordEventAsync not to be duplicated in FakeTelemetrySink:\n{updatedFake}");
                Assert(Regex.Matches(updatedFake, @"\bFlushAsync\s*\(").Count == 1,
                    $"Expected missing FlushAsync to be inserted once in FakeTelemetrySink:\n{updatedFake}");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_PatchGenerator_StubParsingAndApplicator_HandlesInterpolatedHolesRawStringsAndQuotedDefaults()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"patch_stub_parse_{Guid.NewGuid():N}.cs");
            try
            {
                string classSource = @"
public class FormatterService : IFormatterService
{
    private static string Quote(string v) => v;

    public virtual string FormatItem(string key, string prefix = ""a,b=c"", char quote = '""')
    {
        string msg = $""val: {Quote(""}"")}"";
        string raw = $$""""""
            unbalanced: } } }
            hole: {{Quote(""""""};"""""")}}
            """""";
        return msg + raw + key + prefix + quote;
    }
}
";
                File.WriteAllText(tempFile, classSource);

                string generatedStubs =
                    "    public virtual string FormatItem(string key, string prefix = \"a,b=c\", char quote = '\"') => $\"stub: {Quote(\"};\")}\";\n\n" +
                    "    public virtual string RenderTemplate(string template = \"x=1,y=2\")\n" +
                    "    {\n" +
                    "        string raw = $$\"\"\"\n" +
                    "            closing braces: } } }\n" +
                    "            hole: {{Quote(\"\"\"};\"\"\")}}\n" +
                    "            \"\"\";\n" +
                    "        return template + raw;\n" +
                    "    }";

                var parsedEntries = PatchGenerator.ParseMemberEntriesFromCode(generatedStubs, null);
                Assert(parsedEntries.Count == 2, $"Expected 2 parsed stub entries, got {parsedEntries.Count}");

                Assert(parsedEntries[0].MemberName == "FormatItem", $"Expected first entry FormatItem, got '{parsedEntries[0].MemberName}'");
                Assert(!parsedEntries[0].MemberSignature.Contains('"') && !parsedEntries[0].MemberSignature.Contains('\''),
                    $"Expected MemberSignature to replace quoted defaults with spaces (no quote delimiters), got: '{parsedEntries[0].MemberSignature}'");
                Assert(!parsedEntries[0].ParameterList.Contains('"') && !parsedEntries[0].ParameterList.Contains('\''),
                    $"Expected ParameterList to replace quoted defaults with spaces (no quote delimiters), got: '{parsedEntries[0].ParameterList}'");
                Assert(string.Join(",", parsedEntries[0].ParameterTypes) == "string,string,char",
                    $"Expected normalized parameter types 'string,string,char', got '{string.Join(",", parsedEntries[0].ParameterTypes)}'");

                Assert(parsedEntries[1].MemberName == "RenderTemplate", $"Expected second entry RenderTemplate, got '{parsedEntries[1].MemberName}'");
                Assert(string.Join(",", parsedEntries[1].ParameterTypes) == "string",
                    $"Expected normalized parameter type 'string', got '{string.Join(",", parsedEntries[1].ParameterTypes)}'");

                var manualCandidate = new PatchCandidate
                {
                    TargetFilePath = tempFile,
                    TargetTypeName = "FormatterService",
                    GeneratedCode = generatedStubs
                };

                var applicator = new PatchApplicator();
                Assert(applicator.ApplyPatch(manualCandidate, requireConfirmation: false), "Expected manual multi-member patch to apply.");

                string afterApply = File.ReadAllText(tempFile);
                Assert(Regex.Matches(afterApply, @"\bFormatItem\s*\(").Count == 1,
                    $"Expected existing FormatItem not to be duplicated:\n{afterApply}");
                Assert(Regex.Matches(afterApply, @"\bRenderTemplate\s*\(").Count == 1,
                    $"Expected missing RenderTemplate to be inserted once:\n{afterApply}");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        private static readonly Type CSharpLexerReflectedType =
            typeof(PatchGenerator).Assembly.GetType("MSBuildDiagnosticPatcher.Patcher.CSharpLexer", throwOnError: true)!;

        private static readonly Type TypeScopeInfoReflectedType =
            typeof(PatchGenerator).Assembly.GetType("MSBuildDiagnosticPatcher.Patcher.TypeScopeInfo", throwOnError: true)!;

        private static readonly PropertyInfo LexerScanCountProp =
            CSharpLexerReflectedType.GetProperty("ScanCount", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!;

        private static readonly MethodInfo LexerResetScanCountMethod =
            CSharpLexerReflectedType.GetMethod("ResetScanCount", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!;

        private static readonly MethodInfo LexerScanMethod =
            CSharpLexerReflectedType.GetMethod("Scan", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null)!;

        private static readonly MethodInfo LexerTryFindTypeScopeFromMaskedMethod =
            CSharpLexerReflectedType.GetMethod("TryFindTypeScopeFromMasked", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!;

        private static readonly MethodInfo FindInsertionFromMaskedMethod =
            typeof(PatchGenerator).GetMethod("FindClassInsertionPointFromMasked", BindingFlags.NonPublic | BindingFlags.Static)!;

        private static readonly MethodInfo ResolveScopeInsertionPointMethod =
            typeof(PatchGenerator).GetMethod("ResolveScopeInsertionPoint", BindingFlags.NonPublic | BindingFlags.Static)!;

        private static void ResetLexerScanCount() => LexerResetScanCountMethod.Invoke(null, null);

        private static int GetLexerScanCount() => (int)LexerScanCountProp.GetValue(null)!;

        static void Test_PatchGenerator_PreScannedInsertionHelpers_ZeroAdditionalLexerScans()
        {
            string source =
                "namespace Sample\r\n" +
                "{\r\n" +
                "    // class FakeComment { }\r\n" +
                "    public class OuterHost\r\n" +
                "    {\r\n" +
                "        private string _decoy = \"class InnerTarget { }\";\r\n" +
                "        public sealed class InnerTarget\r\n" +
                "        {\r\n" +
                "            public void Ping() { }\r\n" +
                "        }\r\n" +
                "    }\r\n" +
                "\r\n" +
                "    public class SingleLineHost { }\r\n" +
                "}\r\n";

            ResetLexerScanCount();
            object scanned = LexerScanMethod.Invoke(null, new object[] { source })!;
            Assert(GetLexerScanCount() == 1, $"Expected 1 lexer scan for pre-scanning, got {GetLexerScanCount()}");

            string masked = (string)scanned.GetType()
                .GetProperty("CommentsAndLiteralsMasked", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(scanned)!;

            // 1. Pre-scanned helpers must execute zero additional CSharpLexer.Scan calls
            ResetLexerScanCount();
            int innerFromMasked = (int)FindInsertionFromMaskedMethod.Invoke(null, new object?[] { source, masked, "OuterHost.InnerTarget" })!;
            int singleFromMasked = (int)FindInsertionFromMaskedMethod.Invoke(null, new object?[] { source, masked, "SingleLineHost" })!;
            int fallbackFromMasked = (int)FindInsertionFromMaskedMethod.Invoke(null, new object?[] { source, masked, "" })!;

            object?[] scopeArgs = new object?[] { masked, "OuterHost.InnerTarget", Activator.CreateInstance(TypeScopeInfoReflectedType) };
            bool foundScope = (bool)LexerTryFindTypeScopeFromMaskedMethod.Invoke(null, scopeArgs)!;
            Assert(foundScope, "Expected TryFindTypeScopeFromMasked to resolve OuterHost.InnerTarget.");
            int innerFromScope = (int)ResolveScopeInsertionPointMethod.Invoke(null, new object[] { source, scopeArgs[2]! })!;

            Assert(GetLexerScanCount() == 0, $"Expected 0 additional lexer scans from pre-scanned helpers, got {GetLexerScanCount()}");
            Assert(innerFromMasked > 0 && innerFromMasked == innerFromScope,
                $"Expected ResolveScopeInsertionPoint ({innerFromScope}) to match FindClassInsertionPointFromMasked ({innerFromMasked}).");

            // 2. Public FindClassInsertionPoint delegates to pre-scanned helper after exactly 1 scan per call with identical offsets
            ResetLexerScanCount();
            int innerPublic = PatchGenerator.FindClassInsertionPoint(source, "OuterHost.InnerTarget");
            Assert(GetLexerScanCount() == 1, $"Expected FindClassInsertionPoint to scan once, got {GetLexerScanCount()}");
            Assert(innerPublic == innerFromMasked, $"Expected inner insertion point {innerFromMasked}, got {innerPublic}");

            ResetLexerScanCount();
            int singlePublic = PatchGenerator.FindClassInsertionPoint(source, "SingleLineHost");
            Assert(GetLexerScanCount() == 1, $"Expected FindClassInsertionPoint to scan once for SingleLineHost, got {GetLexerScanCount()}");
            Assert(singlePublic == singleFromMasked && source[singlePublic] == '}',
                $"Expected single-line class insertion point at '}}', got {singlePublic}");

            int fallbackPublic = PatchGenerator.FindClassInsertionPoint(source, "");
            Assert(fallbackPublic == fallbackFromMasked, $"Expected empty-class fallback {fallbackFromMasked}, got {fallbackPublic}");
        }

        static void Test_PatchApplicator_ApplyPatches_BatchesMultiTypeInSingleReadScanAndWrite()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"patch_batch_multi_{Guid.NewGuid():N}");
            string subDir = Path.Combine(tempDir, "nested");
            Directory.CreateDirectory(subDir);

            TextWriter savedOut = Console.Out;
            try
            {
                using var capturedOut = new StringWriter();
                Console.SetOut(capturedOut);

                string targetFile = Path.Combine(tempDir, "MultiTargets.cs");
                string relativeAliasPath = Path.Combine(subDir, "..", "MultiTargets.cs");
                string initialSource = @"using System;

namespace BatchDemo
{
    /* Decoy comment: public class BetaWorker { } */
    public class AlphaService : IAlpha
    {
        public string ExistingAlpha() => ""class GammaStruct { }"";
    }

    public sealed class BetaWorker : IBeta
    {
    }

    public struct GammaStruct : IGamma
    {
    }

    public class OuterContainer
    {
        public class DeltaNested : IDelta
        {
        }
    }

    public class EpsilonSingle : IEpsilon { }
}
";
                File.WriteAllText(targetFile, initialSource);

                var applicator = new PatchApplicator();

                // Verify single-candidate ApplyPatch performs exactly 1 CSharpLexer.Scan
                string singleFile = Path.Combine(tempDir, "SingleTarget.cs");
                File.WriteAllText(singleFile, "public class SingleTarget : ISingle\n{\n}\n");
                var singleCandidate = new PatchCandidate
                {
                    TargetFilePath = singleFile,
                    TargetTypeName = "SingleTarget",
                    MemberSignature = "public virtual void RunSingle()",
                    GeneratedCode = "    public virtual void RunSingle()\n    {\n        throw new NotImplementedException();\n    }"
                };
                ResetLexerScanCount();
                Assert(applicator.ApplyPatch(singleCandidate, requireConfirmation: false) && singleCandidate.IsApplied,
                    "Expected single-candidate ApplyPatch to succeed.");
                Assert(GetLexerScanCount() == 1, $"Expected single-candidate ApplyPatch to scan once, got {GetLexerScanCount()}");

                // Batch 5 candidates across the same file (mixing canonical and non-canonical relative paths, ascending & descending class order)
                var candidates = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        TargetFilePath = targetFile,
                        TargetTypeName = "OuterContainer.DeltaNested",
                        MemberSignature = "public virtual int ComputeDelta(int x)",
                        GeneratedCode = "            public virtual int ComputeDelta(int x)\n            {\n                throw new NotImplementedException();\n            }"
                    },
                    new PatchCandidate
                    {
                        TargetFilePath = relativeAliasPath,
                        TargetTypeName = "AlphaService",
                        MemberSignature = "public virtual void ExecuteAlpha()",
                        GeneratedCode = "        public virtual void ExecuteAlpha()\n        {\n            throw new NotImplementedException();\n        }"
                    },
                    new PatchCandidate
                    {
                        TargetFilePath = targetFile,
                        TargetTypeName = "EpsilonSingle",
                        MemberSignature = "public virtual bool CheckEpsilon()",
                        GeneratedCode = "        public virtual bool CheckEpsilon() => throw new NotImplementedException();"
                    },
                    new PatchCandidate
                    {
                        TargetFilePath = relativeAliasPath,
                        TargetTypeName = "BetaWorker",
                        MemberSignature = "public string FetchBeta()",
                        GeneratedCode = "        public string FetchBeta()\n        {\n            throw new NotImplementedException();\n        }"
                    },
                    new PatchCandidate
                    {
                        TargetFilePath = targetFile,
                        TargetTypeName = "GammaStruct",
                        MemberSignature = "public void ApplyGamma()",
                        GeneratedCode = "        public void ApplyGamma()\n        {\n            throw new NotImplementedException();\n        }"
                    }
                };

                var snapshots = new Dictionary<string, (string Content, Encoding Encoding)>(
                    OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

                ResetLexerScanCount();
                int appliedCount = applicator.ApplyPatches(candidates, requireConfirmation: false, snapshots);
                int scans = GetLexerScanCount();

                Assert(appliedCount == 5, $"Expected 5 applied candidates, got {appliedCount}");
                Assert(scans == 1, $"Expected exactly 1 CSharpLexer.Scan for 5 batched candidates in the same file, got {scans}");
                Assert(candidates.All(c => c.IsApplied), "Expected IsApplied == true on all 5 candidates.");
                Assert(snapshots.Count == 1 && snapshots.ContainsKey(Path.GetFullPath(targetFile)),
                    $"Expected 1 decoded file snapshot keyed by full path, got {snapshots.Count}");
                Assert(snapshots[Path.GetFullPath(targetFile)].Content == initialSource,
                    "Expected snapshot content to equal original pre-patch file content.");

                string patched = File.ReadAllText(targetFile);
                Assert(patched.Contains("/* Decoy comment: public class BetaWorker { } */"), "Expected block comment preserved.");
                Assert(patched.Contains("\"class GammaStruct { }\""), "Expected string literal preserved.");
                Assert(patched.Contains("ExecuteAlpha()"), "Expected AlphaService stub.");
                Assert(patched.Contains("FetchBeta()"), "Expected BetaWorker stub.");
                Assert(patched.Contains("ApplyGamma()"), "Expected GammaStruct stub.");
                Assert(patched.Contains("ComputeDelta(int x)"), "Expected DeltaNested stub.");
                Assert(patched.Contains("CheckEpsilon()"), "Expected EpsilonSingle stub.");

                // Verify each stub landed inside its own target type scope
                object postScanned = LexerScanMethod.Invoke(null, new object[] { patched })!;
                string postMasked = (string)postScanned.GetType()
                    .GetProperty("CommentsAndLiteralsMasked", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(postScanned)!;

                foreach (var (typeName, expectedToken) in new[]
                {
                    ("AlphaService", "ExecuteAlpha"),
                    ("BetaWorker", "FetchBeta"),
                    ("GammaStruct", "ApplyGamma"),
                    ("OuterContainer.DeltaNested", "ComputeDelta"),
                    ("EpsilonSingle", "CheckEpsilon")
                })
                {
                    object?[] args = new object?[] { postMasked, typeName, Activator.CreateInstance(TypeScopeInfoReflectedType) };
                    Assert((bool)LexerTryFindTypeScopeFromMaskedMethod.Invoke(null, args)!, $"Expected scope for {typeName} after splice.");
                    int openIdx = (int)TypeScopeInfoReflectedType.GetProperty("OpenBraceIndex")!.GetValue(args[2])!;
                    int closeIdx = (int)TypeScopeInfoReflectedType.GetProperty("CloseBraceIndex")!.GetValue(args[2])!;
                    string slice = patched.Substring(openIdx, closeIdx - openIdx + 1);
                    Assert(slice.Contains(expectedToken, StringComparison.Ordinal),
                        $"Expected '{expectedToken}' inside '{typeName}' body, got:\n{slice}");
                }
            }
            finally
            {
                Console.SetOut(savedOut);
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_PatchApplicator_ApplyPatches_PromptsInOrderAndSkipsReadWhenAllDeclined()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"patch_prompts_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            TextReader savedIn = Console.In;
            TextWriter savedOut = Console.Out;
            try
            {
                string fileA = Path.Combine(tempDir, "PromptTarget.cs");
                string originalA = "public class FirstType { }\npublic class SecondType { }\npublic class ThirdType { }\n";
                File.WriteAllText(fileA, originalA);

                var batchA = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        TargetFilePath = fileA,
                        TargetTypeName = "FirstType",
                        MemberSignature = "public virtual void FirstOp()",
                        GeneratedCode = "    public virtual void FirstOp() => throw new System.NotImplementedException();"
                    },
                    new PatchCandidate
                    {
                        TargetFilePath = fileA,
                        TargetTypeName = "SecondType",
                        MemberSignature = "public virtual void SecondOp()",
                        GeneratedCode = "    public virtual void SecondOp() => throw new System.NotImplementedException();"
                    },
                    new PatchCandidate
                    {
                        TargetFilePath = fileA,
                        TargetTypeName = "ThirdType",
                        MemberSignature = "public virtual void ThirdOp()",
                        GeneratedCode = "    public virtual void ThirdOp() => throw new System.NotImplementedException();"
                    }
                };

                var applicator = new PatchApplicator();
                using (var reader = new StringReader("y\nn\nyes\n"))
                using (var writer = new StringWriter())
                {
                    Console.SetIn(reader);
                    Console.SetOut(writer);

                    ResetLexerScanCount();
                    int applied = applicator.ApplyPatches(batchA, requireConfirmation: true);
                    Assert(applied == 2, $"Expected 2 confirmed patches applied, got {applied}");
                    Assert(GetLexerScanCount() == 1, $"Expected 1 lexer scan for confirmed subset, got {GetLexerScanCount()}");
                    Assert(batchA[0].IsApplied && !batchA[1].IsApplied && batchA[2].IsApplied,
                        "Expected IsApplied flags [true, false, true] matching [y, n, yes] responses.");

                    string consoleText = writer.ToString();
                    int promptCount = Regex.Matches(consoleText, @"Apply patch to '.*?'?\? \[y/N\]: ").Count;
                    Assert(promptCount == 3, $"Expected 3 interactive prompts, got {promptCount}:\n{consoleText}");
                }

                string updatedA = File.ReadAllText(fileA);
                Assert(updatedA.Contains("FirstOp()") && !updatedA.Contains("SecondOp()") && updatedA.Contains("ThirdOp()"),
                    $"Expected only confirmed FirstOp and ThirdOp in file, got:\n{updatedA}");

                // Declining all candidates for a file must skip disk reads entirely
                string declinedFile = Path.Combine(tempDir, "DeclinedOnly.cs");
                File.WriteAllText(declinedFile, "public class DeclinedService { }\n");
                var declinedBatch = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        TargetFilePath = declinedFile,
                        TargetTypeName = "DeclinedService",
                        MemberSignature = "public virtual void NeverRead1()",
                        GeneratedCode = "    public virtual void NeverRead1() { }"
                    },
                    new PatchCandidate
                    {
                        TargetFilePath = declinedFile,
                        TargetTypeName = "DeclinedService",
                        MemberSignature = "public virtual void NeverRead2()",
                        GeneratedCode = "    public virtual void NeverRead2() { }"
                    }
                };

                var declinedSnapshots = new Dictionary<string, (string Content, Encoding Encoding)>();
                FileStream? exclusiveWindowsLock = null;
                bool unixChmodApplied = false;
                try
                {
                    if (OperatingSystem.IsWindows())
                    {
                        exclusiveWindowsLock = new FileStream(declinedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    }
                    else if (!string.Equals(Environment.UserName, "root", StringComparison.OrdinalIgnoreCase))
                    {
                        File.SetUnixFileMode(declinedFile, UnixFileMode.None);
                        unixChmodApplied = true;
                    }

                    using var declineIn = new StringReader("n\n\n");
                    using var declineOut = new StringWriter();
                    Console.SetIn(declineIn);
                    Console.SetOut(declineOut);

                    ResetLexerScanCount();
                    int declinedApplied = applicator.ApplyPatches(declinedBatch, requireConfirmation: true, declinedSnapshots);
                    Assert(declinedApplied == 0, $"Expected 0 applied when all candidates declined, got {declinedApplied}");
                    Assert(GetLexerScanCount() == 0, $"Expected 0 scans when all candidates declined, got {GetLexerScanCount()}");
                    Assert(declinedSnapshots.Count == 0, "Expected 0 file snapshots recorded when all candidates declined.");
                    Assert(declinedBatch.All(c => !c.IsApplied), "Expected IsApplied == false on declined candidates.");
                }
                finally
                {
                    exclusiveWindowsLock?.Dispose();
                    if (unixChmodApplied && !OperatingSystem.IsWindows())
                    {
                        File.SetUnixFileMode(declinedFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                }
            }
            finally
            {
                Console.SetIn(savedIn);
                Console.SetOut(savedOut);
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_PatchApplicator_ApplyPatches_CombinesSameOffsetDeduplicatesAndSkipsNoOpWrite()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"patch_same_offset_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            TextWriter savedOut = Console.Out;
            try
            {
                using var capturedOut = new StringWriter();
                Console.SetOut(capturedOut);

                string classFile = Path.Combine(tempDir, "UnifiedHub.cs");
                File.WriteAllText(classFile, @"using System;

public class UnifiedHub : IHubA, IHubB
{
    public void ExistingOp(int code)
    {
    }
}
");

                // Three candidates targeting the SAME class (same insertion offset) with overlapping members
                var cand1 = new PatchCandidate
                {
                    TargetFilePath = classFile,
                    TargetTypeName = "UnifiedHub",
                    Members = new List<PatchMemberEntry>
                    {
                        new PatchMemberEntry
                        {
                            MemberName = "ExistingOp",
                            ReturnType = "void",
                            ParameterList = "int code",
                            ParameterTypes = new List<string> { "int" },
                            MemberSignature = "public virtual void ExistingOp(int code)",
                            GeneratedCode = "    public virtual void ExistingOp(int code)\n    {\n        throw new NotImplementedException();\n    }"
                        },
                        new PatchMemberEntry
                        {
                            MemberName = "FirstAdded",
                            ReturnType = "string",
                            ParameterList = "string key",
                            ParameterTypes = new List<string> { "string" },
                            MemberSignature = "public virtual string FirstAdded(string key)",
                            GeneratedCode = "    public virtual string FirstAdded(string key)\n    {\n        throw new NotImplementedException();\n    }"
                        },
                        new PatchMemberEntry
                        {
                            MemberName = "HubName",
                            ReturnType = "string",
                            IsProperty = true,
                            MemberSignature = "public virtual string HubName { get; }",
                            GeneratedCode = "    public virtual string HubName => throw new NotImplementedException();"
                        }
                    }
                };

                var cand2 = new PatchCandidate
                {
                    TargetFilePath = classFile,
                    TargetTypeName = "UnifiedHub",
                    Members = new List<PatchMemberEntry>
                    {
                        // Overlaps FirstAdded and HubName from cand1
                        new PatchMemberEntry
                        {
                            MemberName = "FirstAdded",
                            ReturnType = "string",
                            ParameterList = "string label",
                            ParameterTypes = new List<string> { "string" },
                            MemberSignature = "public virtual string FirstAdded(string label)",
                            GeneratedCode = "    public virtual string FirstAdded(string label)\n    {\n        throw new NotImplementedException();\n    }"
                        },
                        new PatchMemberEntry
                        {
                            MemberName = "HubName",
                            ReturnType = "string",
                            IsProperty = true,
                            MemberSignature = "public virtual string HubName { get; }",
                            GeneratedCode = "    public virtual string HubName => throw new NotImplementedException();"
                        },
                        new PatchMemberEntry
                        {
                            MemberName = "SecondAdded",
                            ReturnType = "int",
                            ParameterList = "",
                            ParameterTypes = new List<string>(),
                            MemberSignature = "public virtual int SecondAdded()",
                            GeneratedCode = "    public virtual int SecondAdded()\n    {\n        throw new NotImplementedException();\n    }"
                        }
                    }
                };

                // Manual fallback candidate (Members empty) overlapping SecondAdded and adding ThirdAdded
                var cand3 = new PatchCandidate
                {
                    TargetFilePath = classFile,
                    TargetTypeName = "UnifiedHub",
                    GeneratedCode =
                        "    public virtual int SecondAdded()\n    {\n        throw new NotImplementedException();\n    }\n\n" +
                        "    public virtual void ThirdAdded(bool force)\n    {\n        throw new NotImplementedException();\n    }"
                };

                var applicator = new PatchApplicator();
                ResetLexerScanCount();
                int applied = applicator.ApplyPatches(new[] { cand1, cand2, cand3 }, requireConfirmation: false);

                Assert(applied == 3, $"Expected all 3 same-offset candidates reported applied, got {applied}");
                Assert(GetLexerScanCount() == 1, $"Expected 1 lexer scan for same-offset batch, got {GetLexerScanCount()}");
                Assert(cand1.IsApplied && cand2.IsApplied && cand3.IsApplied, "Expected IsApplied == true on all 3 candidates.");

                string patched = File.ReadAllText(classFile);
                Assert(Regex.Matches(patched, @"\bExistingOp\s*\(").Count == 1, $"Expected 1 ExistingOp, got:\n{patched}");
                Assert(Regex.Matches(patched, @"\bFirstAdded\s*\(").Count == 1, $"Expected deduplicated FirstAdded (1), got:\n{patched}");
                Assert(Regex.Matches(patched, @"\bHubName\b").Count == 1, $"Expected deduplicated HubName (1), got:\n{patched}");
                Assert(Regex.Matches(patched, @"\bSecondAdded\s*\(").Count == 1, $"Expected deduplicated SecondAdded (1), got:\n{patched}");
                Assert(Regex.Matches(patched, @"\bThirdAdded\s*\(").Count == 1, $"Expected ThirdAdded (1), got:\n{patched}");

                // Verify candidate ordering at the shared insertion offset: FirstAdded -> HubName -> SecondAdded -> ThirdAdded
                int idxFirst = patched.IndexOf("FirstAdded", StringComparison.Ordinal);
                int idxHub = patched.IndexOf("HubName", StringComparison.Ordinal);
                int idxSecond = patched.IndexOf("SecondAdded", StringComparison.Ordinal);
                int idxThird = patched.IndexOf("ThirdAdded", StringComparison.Ordinal);
                Assert(idxFirst > 0 && idxFirst < idxHub && idxHub < idxSecond && idxSecond < idxThird,
                    $"Expected members spliced in candidate order (FirstAdded < HubName < SecondAdded < ThirdAdded), got indices {idxFirst}, {idxHub}, {idxSecond}, {idxThird}");

                // Re-running when all members already exist must skip disk writes (preserving LastWriteTimeUtc)
                DateTime sentinelWriteTimeUtc = new DateTime(2024, 6, 15, 12, 30, 0, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(classFile, sentinelWriteTimeUtc);
                cand1.IsApplied = false;
                cand2.IsApplied = false;
                cand3.IsApplied = false;

                ResetLexerScanCount();
                int reapplied = applicator.ApplyPatches(new[] { cand1, cand2, cand3 }, requireConfirmation: false);
                Assert(reapplied == 3 && cand1.IsApplied && cand2.IsApplied && cand3.IsApplied,
                    "Expected no-op re-apply to mark all candidates IsApplied == true.");
                Assert(GetLexerScanCount() == 1, $"Expected 1 scan during duplicate check, got {GetLexerScanCount()}");
                Assert(File.GetLastWriteTimeUtc(classFile) == sentinelWriteTimeUtc,
                    $"Expected disk write to be skipped when all members already exist (expected {sentinelWriteTimeUtc:O}, got {File.GetLastWriteTimeUtc(classFile):O}).");
            }
            finally
            {
                Console.SetOut(savedOut);
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_PatchApplicator_RollbackSharesSnapshotAndPreservesUtf8Bom()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"patch_bom_rollback_{Guid.NewGuid():N}");
            string outDir = Path.Combine(tempDir, "diag-out");
            Directory.CreateDirectory(tempDir);

            try
            {
                string csprojPath = Path.Combine(tempDir, "BomRollbackSample.csproj");
                File.WriteAllText(csprojPath, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>disable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
");

                string ifacePath = Path.Combine(tempDir, "ILocalPing.cs");
                File.WriteAllText(ifacePath, "namespace RollbackDemo\r\n{\r\n    public interface ILocalPing\r\n    {\r\n        string Ping();\r\n    }\r\n}\r\n", new UTF8Encoding(true));

                // Target file encoded with UTF-8 BOM + CRLF containing two classes patched in one batch;
                // BrokenRecord triggers an uncompilable fallback signature (UnresolvedType parameter) so VerifyProjectBuild fails and rolls back.
                string targetPath = Path.Combine(tempDir, "BomMultiImpl.cs");
                string originalSourceCrlf =
                    "namespace RollbackDemo\r\n" +
                    "{\r\n" +
                    "    public class ValidPingImpl : ILocalPing\r\n" +
                    "    {\r\n" +
                    "    }\r\n" +
                    "\r\n" +
                    "    public class BrokenRecordImpl\r\n" +
                    "    {\r\n" +
                    "    }\r\n" +
                    "}\r\n";
                var utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
                File.WriteAllText(targetPath, originalSourceCrlf, utf8WithBom);
                byte[] expectedOriginalBytes = File.ReadAllBytes(targetPath);
                Assert(expectedOriginalBytes.Length >= 3 &&
                       expectedOriginalBytes[0] == 0xEF &&
                       expectedOriginalBytes[1] == 0xBB &&
                       expectedOriginalBytes[2] == 0xBF,
                    "Precondition: expected UTF-8 BOM on target file.");

                string logPath = Path.Combine(tempDir, "msbuild.log");
                File.WriteAllText(logPath,
                    $"{targetPath}(3,18): error CS0535: 'ValidPingImpl' does not implement interface member 'ILocalPing.Ping()' [{csprojPath}]\r\n" +
                    $"{targetPath}(7,18): error CS0535: 'BrokenRecordImpl' does not implement interface member 'IMissingExternalContract.Transform(NonExistentExternalPayload)' [{csprojPath}]\r\n");

                int exitCode = InvokePatcherMain(
                    new[] { logPath, "-p", tempDir, "-o", outDir, "-a", "-y" },
                    out string stdout,
                    out _);

                Assert(exitCode == 1, $"Expected exit code 1 after failed VerifyProjectBuild rollback, got {exitCode}.\nOutput:\n{stdout}");
                Assert(stdout.Contains("Rolling back applied patches", StringComparison.Ordinal),
                    $"Expected rollback log message in stdout:\n{stdout}");

                byte[] restoredBytes = File.ReadAllBytes(targetPath);
                Assert(restoredBytes.SequenceEqual(expectedOriginalBytes),
                    "Expected rollback to restore byte-identical original file including UTF-8 BOM (EF BB BF) and CRLF newlines.");

                string reportJson = File.ReadAllText(Path.Combine(outDir, "diagnostic-report.json"));
                Assert(!reportJson.Contains("\"IsApplied\": true", StringComparison.OrdinalIgnoreCase),
                    $"Expected all rolled-back patches to have IsApplied == false in diagnostic-report.json:\n{reportJson}");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        private static string FindMainViewModelTestsPath()
        {
            foreach (string startDir in new[] { Directory.GetCurrentDirectory(), AppDomain.CurrentDomain.BaseDirectory })
            {
                string? dir = startDir;
                while (!string.IsNullOrEmpty(dir))
                {
                    string candidate = Path.Combine(dir, "CollationModifier.Tests", "MainViewModelTests.cs");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                    dir = Directory.GetParent(dir)?.FullName;
                }
            }
            throw new FileNotFoundException("CollationModifier.Tests/MainViewModelTests.cs could not be located.");
        }

        static void Test_PatchApplicator_ApplyPatches_LargeFileSingleScanAndBoundedAllocations()
        {
            string sourceTestsPath = FindMainViewModelTestsPath();
            string baseLargeSource = File.ReadAllText(sourceTestsPath);
            string newline = baseLargeSource.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

            // Append 3 small mock classes so the ~5,600+ line file exposes 10 distinct target classes
            string tenClassSource = baseLargeSource + newline +
                "namespace CollationModifier.Tests" + newline +
                "{" + newline +
                "    public class BenchmarkExtraServiceA { }" + newline +
                "    public class BenchmarkExtraServiceB { }" + newline +
                "    public class BenchmarkExtraServiceC { }" + newline +
                "}" + newline;

            string[] tenTargetTypes =
            {
                "MockDatabaseService",
                "FailingMockDatabaseService",
                "RecordedSqlCommand",
                "TestableDatabaseService",
                "MainViewModelTestsRunner.EmergencyRecoveryTestDatabaseService",
                "SynchronousSynchronizationContext",
                "MainViewModelTestsRunner",
                "BenchmarkExtraServiceA",
                "BenchmarkExtraServiceB",
                "BenchmarkExtraServiceC"
            };

            string tempDir = Path.Combine(Path.GetTempPath(), $"patch_large_bench_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            TextWriter savedOut = Console.Out;
            double oneTypeMs;
            long oneTypeBytes;
            int oneTypeScans;
            double tenTypeMs;
            long tenTypeBytes;
            int tenTypeScans;

            try
            {
                using var quietOut = new StringWriter();
                Console.SetOut(quietOut);

                string targetPath = Path.Combine(tempDir, "MainViewModelTestsCopy.cs");
                var applicator = new PatchApplicator();

                static List<PatchCandidate> BuildCandidates(string path, IEnumerable<string> typeNames)
                {
                    var list = new List<PatchCandidate>();
                    int idx = 0;
                    foreach (string typeName in typeNames)
                    {
                        idx++;
                        string methodName = $"GeneratedBenchProbe_{idx}";
                        list.Add(new PatchCandidate
                        {
                            TargetFilePath = path,
                            TargetTypeName = typeName,
                            Members = new List<PatchMemberEntry>
                            {
                                new PatchMemberEntry
                                {
                                    MemberName = methodName,
                                    ReturnType = "void",
                                    ParameterList = "int token",
                                    ParameterTypes = new List<string> { "int" },
                                    MemberSignature = $"public void {methodName}(int token)",
                                    GeneratedCode = $"        public void {methodName}(int token)\n        {{\n            throw new System.NotImplementedException();\n        }}"
                                }
                            },
                            MemberSignature = $"public void {methodName}(int token)",
                            GeneratedCode = $"        public void {methodName}(int token)\n        {{\n            throw new System.NotImplementedException();\n        }}"
                        });
                    }
                    return list;
                }

                // Warm up JIT tiers for both 1-type and 10-type paths
                for (int w = 0; w < 2; w++)
                {
                    File.WriteAllText(targetPath, tenClassSource);
                    applicator.ApplyPatches(BuildCandidates(targetPath, tenTargetTypes), requireConfirmation: false);
                }

                // 1. Measure 1-type ApplyPatch
                File.WriteAllText(targetPath, tenClassSource);
                var singleCandidate = BuildCandidates(targetPath, tenTargetTypes.Take(1))[0];
                ResetLexerScanCount();
                long allocBefore1 = GC.GetAllocatedBytesForCurrentThread();
                var sw1 = Stopwatch.StartNew();
                bool applied1 = applicator.ApplyPatch(singleCandidate, requireConfirmation: false);
                sw1.Stop();
                oneTypeBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore1;
                oneTypeMs = sw1.Elapsed.TotalMilliseconds;
                oneTypeScans = GetLexerScanCount();

                Assert(applied1 && singleCandidate.IsApplied, "Expected 1-type benchmark patch to apply.");
                Assert(oneTypeScans == 1, $"Expected 1 CSharpLexer.Scan for 1-type ApplyPatch, got {oneTypeScans}");

                // 2. Measure 10-type ApplyPatches
                File.WriteAllText(targetPath, tenClassSource);
                var tenCandidates = BuildCandidates(targetPath, tenTargetTypes);
                var sharedSnapshots = new Dictionary<string, (string Content, Encoding Encoding)>();
                ResetLexerScanCount();
                long allocBefore10 = GC.GetAllocatedBytesForCurrentThread();
                var sw10 = Stopwatch.StartNew();
                int applied10 = applicator.ApplyPatches(tenCandidates, requireConfirmation: false, sharedSnapshots);
                sw10.Stop();
                tenTypeBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore10;
                tenTypeMs = sw10.Elapsed.TotalMilliseconds;
                tenTypeScans = GetLexerScanCount();

                Assert(applied10 == 10 && tenCandidates.All(c => c.IsApplied),
                    $"Expected all 10 benchmark candidates applied, got {applied10}");
                Assert(tenTypeScans == 1, $"Expected exactly 1 CSharpLexer.Scan for 10-type ApplyPatches (down from 20), got {tenTypeScans}");
                Assert(sharedSnapshots.Count == 1, $"Expected 1 shared rollback snapshot, got {sharedSnapshots.Count}");
                Assert(tenTypeBytes < 20_000_000L,
                    $"Expected 10-type ApplyPatches allocations < 20 MB (legacy was 86.25 MB across 20 scans), got {tenTypeBytes:N0} bytes");

                string finalPatched = File.ReadAllText(targetPath);
                for (int i = 1; i <= 10; i++)
                {
                    Assert(finalPatched.Contains($"GeneratedBenchProbe_{i}(int token)", StringComparison.Ordinal),
                        $"Expected GeneratedBenchProbe_{i} in patched MainViewModelTests copy.");
                }
            }
            finally
            {
                Console.SetOut(savedOut);
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }

            Console.WriteLine($"    [Perf] MainViewModelTests 1-type: {oneTypeMs:F3} ms, {oneTypeBytes:N0} bytes, {oneTypeScans} scan(s); 10-type: {tenTypeMs:F3} ms, {tenTypeBytes:N0} bytes, {tenTypeScans} scan(s)");
        }

        private static void RunGitCommand(string workingDirectory, string arguments)
        {
            var psi = new ProcessStartInfo("git", arguments)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            Assert(proc != null, $"Failed to start git {arguments}");
            string stdout = proc!.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            Assert(proc.ExitCode == 0, $"git {arguments} failed (exit {proc.ExitCode}):\nSTDOUT: {stdout}\nSTDERR: {stderr}");
        }

        private static void AssertNoBareLf(string text, string context)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n' && (i == 0 || text[i - 1] != '\r'))
                {
                    throw new Exception($"Assertion Failed: Found bare LF at index {i} in {context}.");
                }
            }
        }

        // 6. ReportGenerator Tests
        static void Test_ReportGenerator_Markdown()
        {
            var report = new DiagnosticReport
            {
                SourceLogPath = "/tmp/build.log",
                ParseDuration = TimeSpan.FromMilliseconds(42.5),
                Diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = "Services/DatabaseService.cs",
                        LineNumber = 11,
                        ColumnNumber = 36,
                        Message = "'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync'"
                    }
                },
                TestFailures = new List<TestFailure>
                {
                    new TestFailure
                    {
                        TestClass = "MainViewModelTestsRunner",
                        AssertionFailureMessage = "Assertion Failed: Enqueue took too long"
                    }
                }
            };

            var reporter = new ReportGenerator();
            string md = reporter.GenerateMarkdownReport(report);

            Assert(md.Contains("# MSBuild Log Diagnostic Report"), "Expected title");
            Assert(md.Contains("CS0535"), "Expected CS0535 in report");
            Assert(md.Contains("MainViewModelTestsRunner"), "Expected test class in report");
            Assert(md.Contains("Enqueue took too long"), "Expected failure message in report");
        }

        static void Test_ReportGenerator_Markdown_MultilineTableCellsAndDetails()
        {
            string multilineMsg = "Assertion Failed: Values differ | check\r\nExpected: \"Alpha\"\nActual:   \"Beta\"";
            string fullStack = "at MyNamespace.MyTests.Helper()\n--- End of stack trace from previous location ---\nat MyNamespace.MyTests.RunAsync()";

            var report = new DiagnosticReport
            {
                SourceLogPath = "/tmp/build.log",
                ParseDuration = TimeSpan.FromMilliseconds(12.3),
                TestFailures = new List<TestFailure>
                {
                    new TestFailure
                    {
                        TestClass = "MyNamespace.MyTests",
                        TestMethod = "RunAsync(mode: \"a|b\")",
                        AssertionFailureMessage = multilineMsg,
                        StackTrace = fullStack
                    }
                }
            };

            var reporter = new ReportGenerator();
            string md = reporter.GenerateMarkdownReport(report);

            // Extract the table row for MyNamespace.MyTests
            var lines = md.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            string? tableRow = lines.FirstOrDefault(l => l.StartsWith("| `MyNamespace.MyTests` |", StringComparison.Ordinal));
            Assert(tableRow != null, "Expected Markdown table row for MyNamespace.MyTests.");
            Assert(tableRow!.Contains("Assertion Failed: Values differ \\| check Expected: \"Alpha\" Actual:   \"Beta\""),
                $"Expected table cell to replace line breaks with spaces and escape pipes, got: {tableRow}");

            // Ensure ### Failure Details preserves full multiline message and stack trace
            int detailsIdx = md.IndexOf("### Failure Details", StringComparison.Ordinal);
            Assert(detailsIdx > 0, "Expected ### Failure Details section.");
            string detailsSection = md.Substring(detailsIdx);
            Assert(detailsSection.Contains(multilineMsg), "Expected ### Failure Details to retain full multiline AssertionFailureMessage.");
            Assert(detailsSection.Contains(fullStack), "Expected ### Failure Details to retain full multiline StackTrace.");
        }

        static void Test_ReportGenerator_Markdown_EscapesHtmlMarkdownLinksAndInlineBackticks()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"report_escape_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var report = new DiagnosticReport
                {
                    SourceLogPath = "/tmp/`evil``log`.txt",
                    ParseDuration = TimeSpan.FromMilliseconds(9.5),
                    Diagnostics = new List<CompilerDiagnostic>
                    {
                        new CompilerDiagnostic
                        {
                            Code = "`CS9999`",
                            Severity = DiagnosticSeverity.Error,
                            FilePath = "Dir/Bad`File|Name.cs",
                            LineNumber = 12,
                            ColumnNumber = 4,
                            Message = "Error <script>alert(1)</script> & [click](https://example.invalid) ![img](https://example.invalid/x.png) *bold* _ital_ ~strike~ `span` \\slash | \"double\" 'single'"
                        }
                    },
                    TestFailures = new List<TestFailure>
                    {
                        new TestFailure
                        {
                            TestClass = "My`Suite|Class",
                            TestMethod = "`RunTest`(a|b)",
                            AssertionFailureMessage = "Expected <b>ok</b> & [doc](https://example.invalid) `x`",
                            StackTrace = "at MySuite.RunTest()"
                        }
                    },
                    CandidatePatches = new List<PatchCandidate>
                    {
                        new PatchCandidate
                        {
                            PatchFileName = "Fix.patch",
                            TargetFilePath = "Services/`Target`Service.cs",
                            InterfaceName = "IRepo``1",
                            TargetTypeName = "TargetService`",
                            DiagnosticCode = "CS0535",
                            Description = "Implement <IRepo> & [spec](https://example.invalid) *now* _safe_ ~old~ `code` | 'TargetService'",
                            UnifiedDiff = "--- a/Services/TargetService.cs\n+++ b/Services/TargetService.cs\n@@ -1,2 +1,3 @@\n+// raw <tag> & [link](url)\n"
                        }
                    }
                };

                var reporter = new ReportGenerator();
                string md = reporter.GenerateMarkdownReport(report);

                // 1. Dynamic inline code spans with padding and pipe escaping
                Assert(md.Contains("- **Source Log**: ```/tmp/`evil``log`.txt```"),
                    $"Expected SourceLogPath wrapped in 3-backtick code span, got:\n{md}");
                Assert(md.Contains("| `` `CS9999` `` | `Error` | ``Bad`File\\|Name.cs`` | `12:4` |"),
                    $"Expected diagnostic code/file wrapped with dynamic backticks, padding, and escaped pipe, got:\n{md}");
                Assert(md.Contains("| ``My`Suite\\|Class`` | `` `RunTest`(a\\|b) `` |"),
                    $"Expected TestClass and TestMethod wrapped with dynamic backticks, padding, and escaped pipes, got:\n{md}");
                Assert(md.Contains("#### ``My`Suite|Class``.`` `RunTest`(a|b) ``"),
                    $"Expected Failure Details heading to wrap TestClass and TestMethod without table pipe escaping, got:\n{md}");
                Assert(md.Contains("### Patch: `Fix.patch`"), "Expected PatchFileName inline code span.");
                Assert(md.Contains("- **Target File**: ``Services/`Target`Service.cs``"), "Expected TargetFilePath wrapped in 2-backtick span.");
                Assert(md.Contains("- **Interface**: ```IRepo``1```"), "Expected InterfaceName wrapped in 3-backtick span.");
                Assert(md.Contains("- **Target Type**: `` TargetService` ``"), "Expected trailing-backtick TargetTypeName padded with spaces.");

                // 2. HTML entity replacement and Markdown backslash-escaping in table cells & patch.Description, preserving quotes
                string expectedDiagMsg = "Error &lt;script&gt;alert\\(1\\)&lt;/script&gt; &amp; \\[click\\]\\(https://example.invalid\\) \\!\\[img\\]\\(https://example.invalid/x.png\\) \\*bold\\* \\_ital\\_ \\~strike\\~ \\`span\\` \\\\slash \\| \"double\" 'single'";
                Assert(md.Contains(expectedDiagMsg),
                    $"Expected escaped HTML and Markdown characters with preserved quotes in diagnostic message, got:\n{md}");

                string expectedFailureCell = "Expected &lt;b&gt;ok&lt;/b&gt; &amp; \\[doc\\]\\(https://example.invalid\\) \\`x\\`";
                Assert(md.Contains(expectedFailureCell),
                    $"Expected escaped HTML and Markdown characters in failure table cell, got:\n{md}");

                string expectedPatchDesc = "- **Description**: Implement &lt;IRepo&gt; &amp; \\[spec\\]\\(https://example.invalid\\) \\*now\\* \\_safe\\_ \\~old\\~ \\`code\\` \\| 'TargetService'";
                Assert(md.Contains(expectedPatchDesc),
                    $"Expected escaped HTML and Markdown characters in patch.Description, got:\n{md}");

                // 3. Blast radius: JSON report and written .patch file remain unescaped
                reporter.WriteReportFiles(report, tempDir);
                string json = File.ReadAllText(Path.Combine(tempDir, "diagnostic-report.json"));
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                string? jsonDiagMsg = doc.RootElement.GetProperty("Diagnostics")[0].GetProperty("Message").GetString();
                Assert(jsonDiagMsg == report.Diagnostics[0].Message,
                    $"Expected JSON report to preserve raw diagnostic message, got: {jsonDiagMsg}");
                string rawPatch = File.ReadAllText(Path.Combine(tempDir, "Fix.patch"));
                Assert(rawPatch == report.CandidatePatches[0].UnifiedDiff, "Expected .patch file to preserve raw UnifiedDiff byte-for-byte.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_ReportGenerator_Markdown_UsesDynamicFencesAndHandlesTrailingNewlines()
        {
            string failureWithTripleFence = "Assertion failed on markdown block:\n```csharp\nvar x = 1;\n```\nEnd of assertion";
            string stackWithQuadFence = "at Parser.Parse(\"````\")\nat Runner.Main()";
            string diffWithTripleFenceNoTrailingLf = "--- a/Doc.md\n+++ b/Doc.md\n@@ -1,2 +1,5 @@\n+```\n+code\n+```";

            var report = new DiagnosticReport
            {
                SourceLogPath = "/tmp/fences.log",
                ParseDuration = TimeSpan.FromMilliseconds(5.0),
                TestFailures = new List<TestFailure>
                {
                    new TestFailure
                    {
                        TestClass = "FenceTests",
                        TestMethod = "VerifyFences",
                        AssertionFailureMessage = failureWithTripleFence,
                        StackTrace = stackWithQuadFence
                    }
                },
                CandidatePatches = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        PatchFileName = "Doc.patch",
                        TargetFilePath = "Doc.md",
                        InterfaceName = "IDoc",
                        TargetTypeName = "Doc",
                        DiagnosticCode = "CS0535",
                        Description = "Add fenced block",
                        UnifiedDiff = diffWithTripleFenceNoTrailingLf
                    }
                }
            };

            var reporter = new ReportGenerator();
            string md = reporter.GenerateMarkdownReport(report);
            string normalized = md.Replace("\r\n", "\n");

            Assert(normalized.Contains($"**Assertion / Error:**\n````\n{failureWithTripleFence}\n````\n"),
                $"Expected 4-backtick fence around AssertionFailureMessage containing ``` lines, got:\n{md}");
            Assert(normalized.Contains($"**Stack Trace:**\n`````\n{stackWithQuadFence}\n`````\n"),
                $"Expected 5-backtick fence around StackTrace containing ```` run, got:\n{md}");
            Assert(normalized.Contains($"````diff\n{diffWithTripleFenceNoTrailingLf}\n````\n"),
                $"Expected 4-backtick diff fence and automatic newline before closing fence when UnifiedDiff lacks trailing newline, got:\n{md}");
        }

        static void Test_ReportGenerator_Json()
        {
            var report = new DiagnosticReport
            {
                SourceLogPath = "/tmp/build.log",
                ParseDuration = TimeSpan.FromMilliseconds(15),
                Diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic { Code = "CS0535", Message = "Missing member" }
                }
            };

            var reporter = new ReportGenerator();
            string json = reporter.GenerateJsonReport(report);

            Assert(json.Contains("\"CS0535\""), "Expected CS0535 in json");
            Assert(json.Contains("\"SourceLogPath\""), "Expected SourceLogPath in json");
            Assert(!json.Contains("\"SeverityCounts\""), "Expected GetSeverityCounts method not to add JSON properties");
        }

        static void Test_ReportGenerator_PrintConsoleSummary()
        {
            var reporter = new ReportGenerator();
            TextWriter originalOut = Console.Out;
            try
            {
                var nonErrorReport = new DiagnosticReport
                {
                    SourceLogPath = "/tmp/warnings.log",
                    ParseDuration = TimeSpan.FromMilliseconds(8.0),
                    Diagnostics = new List<CompilerDiagnostic>
                    {
                        new CompilerDiagnostic { Code = "CS0168", Severity = DiagnosticSeverity.Warning, FilePath = "A.cs", LineNumber = 10, ColumnNumber = 4, Message = "Unused var" },
                        new CompilerDiagnostic { Code = "MSB1001", Severity = DiagnosticSeverity.Info, FilePath = "B.cs", LineNumber = 1, ColumnNumber = 1, Message = "Info msg" }
                    }
                };

                using (var swNoErrors = new StringWriter())
                {
                    Console.SetOut(swNoErrors);
                    reporter.PrintConsoleSummary(nonErrorReport);
                    string output = swNoErrors.ToString();
                    Assert(output.Contains("Compiler Errors:  0"), "Expected 0 compiler errors");
                    Assert(output.Contains("Compiler Warnings:1"), "Expected 1 compiler warning (Info excluded)");
                    Assert(!output.Contains("[Compiler Errors]"), "Expected [Compiler Errors] section to be omitted when no errors exist");
                }

                string mdNoErrors = reporter.GenerateMarkdownReport(nonErrorReport);
                Assert(mdNoErrors.Contains("- **Roslyn Errors**: `0`"), "Expected Markdown to report 0 Roslyn Errors");
                Assert(mdNoErrors.Contains("- **Roslyn Warnings**: `1`"), "Expected Markdown to report 1 Roslyn Warning (Info excluded)");

                nonErrorReport.Diagnostics.Add(new CompilerDiagnostic
                {
                    Code = "CS0535",
                    Severity = DiagnosticSeverity.Error,
                    FilePath = "C.cs",
                    LineNumber = 22,
                    ColumnNumber = 8,
                    Message = "Missing interface member"
                });

                using (var swWithErrors = new StringWriter())
                {
                    Console.SetOut(swWithErrors);
                    reporter.PrintConsoleSummary(nonErrorReport);
                    string output = swWithErrors.ToString();
                    Assert(output.Contains("Compiler Errors:  1"), "Expected 1 compiler error");
                    Assert(output.Contains("Compiler Warnings:1"), "Expected 1 compiler warning");
                    Assert(output.Contains("[Compiler Errors]"), "Expected [Compiler Errors] section when errors exist");
                    Assert(output.Contains("[CS0535] C.cs(22,8): Missing interface member"), "Expected error line in console output");
                    Assert(!output.Contains("[CS0168]"), "Expected warning not to be printed under [Compiler Errors]");
                    Assert(!output.Contains("[MSB1001]"), "Expected info diagnostic not to be printed under [Compiler Errors]");
                }
            }
            finally
            {
                Console.SetOut(originalOut);
            }
        }

        static void Test_ReportGenerator_PrintConsoleSummary_DisambiguatesFailuresAndAvoidsParserMatches()
        {
            var report = new DiagnosticReport
            {
                SourceLogPath = "/tmp/build-and-test.log",
                ParseDuration = TimeSpan.FromMilliseconds(12.3),
                Diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = "Services/DatabaseService.cs",
                        LineNumber = 11,
                        ColumnNumber = 36,
                        Message = "'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync'"
                    }
                },
                TestFailures = new List<TestFailure>
                {
                    new TestFailure
                    {
                        TestClass = "MainViewModelTestsRunner",
                        TestMethod = string.Empty,
                        AssertionFailureMessage = "Assertion Failed: Enqueue took too long"
                    },
                    new TestFailure
                    {
                        TestClass = "GreeterTests",
                        TestMethod = "TestGreeting",
                        AssertionFailureMessage = "Expected 'Hello' but was null"
                    }
                },
                CandidatePatches = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        PatchFileName = "DatabaseService.patch",
                        TargetFilePath = "Services/DatabaseService.cs"
                    }
                }
            };

            TextWriter originalOut = Console.Out;
            TextWriter originalError = Console.Error;
            using var summaryWriter = new StringWriter();
            string summaryOutput;
            try
            {
                Console.SetOut(summaryWriter);
                var reporter = new ReportGenerator();
                reporter.PrintConsoleSummary(report);
                summaryOutput = summaryWriter.ToString();
            }
            finally
            {
                Console.SetOut(originalOut);
                Console.SetError(originalError);
            }

            Assert(summaryOutput.Contains("  [TEST-FAILURE] MainViewModelTestsRunner: Assertion Failed: Enqueue took too long"), "Expected class-level failure with [TEST-FAILURE] prefix");
            Assert(summaryOutput.Contains("  [TEST-FAILURE] GreeterTests.TestGreeting: Expected 'Hello' but was null"), "Expected method-level failure with [TEST-FAILURE] prefix");
            Assert(!summaryOutput.Contains("[FAIL]"), "Expected PrintConsoleSummary output not to contain [FAIL]");

            var testParser = new TestExecutionLogParser();
            var parsedFailures = testParser.ParseText(summaryOutput);
            Assert(parsedFailures.Count == 0, $"Expected 0 TestExecutionLogParser matches from PrintConsoleSummary output, got {parsedFailures.Count}");

            var msbuildParser = new MSBuildLogParser();
            var parsedDiagnostics = msbuildParser.ParseText(summaryOutput);
            Assert(parsedDiagnostics.Count == 0, $"Expected 0 MSBuildLogParser matches from PrintConsoleSummary output, got {parsedDiagnostics.Count}");
        }

        static void Test_ReportGenerator_MarkdownAndConsole_ReportsPatchStatusAppliedCountAndUnresolvedErrors()
        {
            var report = new DiagnosticReport
            {
                SourceLogPath = "/tmp/mixed-patches.log",
                ParseDuration = TimeSpan.FromMilliseconds(14.2),
                Diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic { Code = "CS0535", Severity = DiagnosticSeverity.Error, FilePath = "Services/DatabaseService.cs", LineNumber = 10, ColumnNumber = 14, Message = "Missing member 1" },
                    new CompilerDiagnostic { Code = "CS0535", Severity = DiagnosticSeverity.Error, FilePath = "Services/DatabaseService.cs", LineNumber = 10, ColumnNumber = 14, Message = "Missing member 2" },
                    new CompilerDiagnostic { Code = "CS0535", Severity = DiagnosticSeverity.Error, FilePath = "ViewModels/MainViewModel.cs", LineNumber = 20, ColumnNumber = 18, Message = "Missing member 3" },
                    new CompilerDiagnostic { Code = "CS0168", Severity = DiagnosticSeverity.Warning, FilePath = "ViewModels/MainViewModel.cs", LineNumber = 40, ColumnNumber = 9, Message = "Unused variable" }
                },
                CandidatePatches = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        PatchFileName = "DatabaseService.patch",
                        TargetFilePath = "Services/DatabaseService.cs",
                        InterfaceName = "IDatabaseService",
                        TargetTypeName = "DatabaseService",
                        DiagnosticCode = "CS0535",
                        IsApplied = true,
                        ResolvedErrorCount = 2,
                        Description = "Implement 2 missing members of IDatabaseService",
                        UnifiedDiff = "--- a/Services/DatabaseService.cs\n+++ b/Services/DatabaseService.cs\n"
                    },
                    new PatchCandidate
                    {
                        PatchFileName = "MainViewModel.patch",
                        TargetFilePath = "ViewModels/MainViewModel.cs",
                        InterfaceName = "IMainViewModel",
                        TargetTypeName = "MainViewModel",
                        DiagnosticCode = "CS0535",
                        IsApplied = false,
                        ResolvedErrorCount = 1,
                        Description = "Implement 1 missing member of IMainViewModel",
                        UnifiedDiff = "--- a/ViewModels/MainViewModel.cs\n+++ b/ViewModels/MainViewModel.cs\n"
                    }
                }
            };

            var reporter = new ReportGenerator();
            string md = reporter.GenerateMarkdownReport(report);

            Assert(md.Contains("- **Roslyn Errors**: `3`"), $"Expected 3 Roslyn Errors in Markdown:\n{md}");
            Assert(md.Contains("- **Unresolved Errors**: `1`"), $"Expected 1 Unresolved Error in Markdown:\n{md}");
            Assert(md.Contains("- **Roslyn Warnings**: `1`"), $"Expected 1 Roslyn Warning in Markdown:\n{md}");
            Assert(md.Contains("- **Candidate Patches**: `2`"), $"Expected 2 Candidate Patches in Markdown:\n{md}");
            Assert(md.Contains("- **Applied Patches**: `1`"), $"Expected 1 Applied Patch in Markdown:\n{md}");

            int dbPatchIdx = md.IndexOf("### Patch: `DatabaseService.patch`", StringComparison.Ordinal);
            int vmPatchIdx = md.IndexOf("### Patch: `MainViewModel.patch`", StringComparison.Ordinal);
            Assert(dbPatchIdx > 0 && vmPatchIdx > dbPatchIdx, "Expected both patch sections in Markdown.");

            string dbPatchSection = md.Substring(dbPatchIdx, vmPatchIdx - dbPatchIdx);
            string vmPatchSection = md.Substring(vmPatchIdx);

            Assert(dbPatchSection.Contains("- **Status**: `Applied`"), $"Expected Applied status for DatabaseService.patch:\n{dbPatchSection}");
            Assert(dbPatchSection.Contains("- **Resolved Errors**: `2`"), $"Expected Resolved Errors 2 for DatabaseService.patch:\n{dbPatchSection}");
            Assert(vmPatchSection.Contains("- **Status**: `Not Applied`"), $"Expected Not Applied status for MainViewModel.patch:\n{vmPatchSection}");
            Assert(vmPatchSection.Contains("- **Resolved Errors**: `1`"), $"Expected Resolved Errors 1 for MainViewModel.patch:\n{vmPatchSection}");

            TextWriter originalOut = Console.Out;
            string consoleOutput;
            using (var sw = new StringWriter())
            {
                try
                {
                    Console.SetOut(sw);
                    reporter.PrintConsoleSummary(report);
                    consoleOutput = sw.ToString();
                }
                finally
                {
                    Console.SetOut(originalOut);
                }
            }

            Assert(consoleOutput.Contains("Compiler Errors:  3"), $"Expected Compiler Errors:  3 in console output:\n{consoleOutput}");
            Assert(consoleOutput.Contains("Unresolved Errors:1"), $"Expected Unresolved Errors:1 in console output:\n{consoleOutput}");
            Assert(consoleOutput.Contains("Patches Created:  2"), $"Expected Patches Created:  2 in console output:\n{consoleOutput}");
            Assert(consoleOutput.Contains("Patches Applied:  1"), $"Expected Patches Applied:  1 in console output:\n{consoleOutput}");
            Assert(consoleOutput.Contains("  [PATCH] DatabaseService.patch -> Services/DatabaseService.cs (Status: Applied, Resolved Errors: 2)"),
                $"Expected applied patch status line in console output:\n{consoleOutput}");
            Assert(consoleOutput.Contains("  [PATCH] MainViewModel.patch -> ViewModels/MainViewModel.cs (Status: Not Applied, Resolved Errors: 1)"),
                $"Expected unapplied patch status line in console output:\n{consoleOutput}");
            Assert(!consoleOutput.Contains("[FAIL]"), "Console summary must not contain [FAIL].");

            var workflowErrorGrep = new Regex(@"(:[ \t]*(fatal[ \t]+)?error([ \t]|:)|\[FAIL\]|^FAIL:|^Failed[ \t]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            Assert(!workflowErrorGrep.IsMatch(consoleOutput), $"Console summary must not match CI fallback error grep:\n{consoleOutput}");
            Assert(new TestExecutionLogParser().ParseText(consoleOutput).Count == 0, "Console summary must produce 0 TestExecutionLogParser matches.");
            Assert(new MSBuildLogParser().ParseText(consoleOutput).Count == 0, "Console summary must produce 0 MSBuildLogParser matches.");
        }

        static void Test_ReportGenerator_WriteReportFiles_PurgesStaleTopLevelPatchFilesAndPreservesArtifacts()
        {
            WithTempDirectory("purge_stale_patches", tempDir =>
            {
                string outputDir = Path.Combine(tempDir, "build-diagnostics");
                string nestedDir = Path.Combine(outputDir, "nested");
                Directory.CreateDirectory(nestedDir);

                string buildLogPath = Path.Combine(outputDir, "build-and-test.log");
                File.WriteAllText(buildLogPath, "raw tee build log content\n");

                string staleMulti1 = Path.Combine(outputDir, "MultiHandlers.FirstHandler.patch");
                string staleMulti2 = Path.Combine(outputDir, "MultiHandlers.SecondHandler.patch");
                string staleLegacy = Path.Combine(outputDir, "OldDeletedService.patch");
                string nestedPatch = Path.Combine(nestedDir, "NestedArchive.patch");

                File.WriteAllText(staleMulti1, "stale diff 1");
                File.WriteAllText(staleMulti2, "stale diff 2");
                File.WriteAllText(staleLegacy, "stale legacy diff");
                File.WriteAllText(nestedPatch, "nested diff to preserve");

                var reporter = new ReportGenerator();

                // Run 1: Multi-type file transitions to a single broken type -> MultiHandlers.patch
                var singlePatchReport = new DiagnosticReport
                {
                    SourceLogPath = buildLogPath,
                    CandidatePatches = new List<PatchCandidate>
                    {
                        new PatchCandidate
                        {
                            PatchFileName = "MultiHandlers.patch",
                            TargetFilePath = "MultiHandlers.cs",
                            UnifiedDiff = "--- a/MultiHandlers.cs\n+++ b/MultiHandlers.cs\n"
                        }
                    }
                };

                reporter.WriteReportFiles(singlePatchReport, outputDir);

                Assert(!File.Exists(staleMulti1), "Expected stale MultiHandlers.FirstHandler.patch to be purged.");
                Assert(!File.Exists(staleMulti2), "Expected stale MultiHandlers.SecondHandler.patch to be purged.");
                Assert(!File.Exists(staleLegacy), "Expected stale OldDeletedService.patch to be purged.");
                Assert(File.Exists(Path.Combine(outputDir, "MultiHandlers.patch")), "Expected active MultiHandlers.patch to be written.");
                Assert(File.ReadAllText(buildLogPath) == "raw tee build log content\n", "Expected build-and-test.log to remain intact.");
                Assert(File.Exists(Path.Combine(outputDir, "diagnostic-report.md")), "Expected diagnostic-report.md to exist.");
                Assert(File.Exists(Path.Combine(outputDir, "diagnostic-report.json")), "Expected diagnostic-report.json to exist.");
                Assert(File.ReadAllText(nestedPatch) == "nested diff to preserve", "Expected nested subdirectory .patch file not to be deleted.");

                // Run 2: Subsequent run generates 0 candidate patches -> MultiHandlers.patch must also be purged
                var zeroPatchReport = new DiagnosticReport
                {
                    SourceLogPath = buildLogPath
                };

                reporter.WriteReportFiles(zeroPatchReport, outputDir);

                string[] remainingTopLevelPatches = Directory.GetFiles(outputDir, "*.patch", SearchOption.TopDirectoryOnly);
                Assert(remainingTopLevelPatches.Length == 0,
                    $"Expected 0 top-level .patch files when CandidatePatches is empty, found [{string.Join(", ", remainingTopLevelPatches)}]");
                Assert(File.ReadAllText(buildLogPath) == "raw tee build log content\n", "Expected build-and-test.log to remain intact after zero-patch run.");
                Assert(File.Exists(Path.Combine(outputDir, "diagnostic-report.md")), "Expected diagnostic-report.md to remain intact.");
                Assert(File.Exists(Path.Combine(outputDir, "diagnostic-report.json")), "Expected diagnostic-report.json to remain intact.");
                Assert(File.ReadAllText(nestedPatch) == "nested diff to preserve", "Expected nested subdirectory .patch file to remain intact.");
            });
        }

        static void Test_ReportGenerator_WriteReportFiles_ValidatesPatchFileNameContainmentBeforeDeletingPatches()
        {
            WithTempDirectory("validate_patch_filename", tempDir =>
            {
                string outputDir = Path.Combine(tempDir, "build-diagnostics");
                Directory.CreateDirectory(outputDir);

                string existingPatchPath = Path.Combine(outputDir, "ExistingValid.patch");
                string buildLogPath = Path.Combine(outputDir, "build-and-test.log");
                File.WriteAllText(existingPatchPath, "keep existing diff");
                File.WriteAllText(buildLogPath, "keep log");

                string[] invalidNames =
                {
                    string.Empty,
                    "   ",
                    "\t\n",
                    ".",
                    "..",
                    "...",
                    "../escape.patch",
                    "..\\escape.patch",
                    "sub/escape.patch",
                    "sub\\escape.patch",
                    "a/../escape.patch",
                    "a\\..\\escape.patch",
                    "C:escape.patch",
                    "C:\\escape.patch",
                    "/tmp/escape.patch",
                    "\\server\\share\\escape.patch",
                    "file:stream.patch",
                    " leading.patch",
                    "trailing.patch "
                };

                var reporter = new ReportGenerator();
                foreach (string badName in invalidNames)
                {
                    var invalidReport = new DiagnosticReport
                    {
                        SourceLogPath = buildLogPath,
                        CandidatePatches = new List<PatchCandidate>
                        {
                            new PatchCandidate
                            {
                                PatchFileName = "ValidFirst.patch",
                                UnifiedDiff = "valid diff"
                            },
                            new PatchCandidate
                            {
                                PatchFileName = badName,
                                UnifiedDiff = "malicious diff"
                            }
                        }
                    };

                    bool threwArgumentException = false;
                    try
                    {
                        reporter.WriteReportFiles(invalidReport, outputDir);
                    }
                    catch (ArgumentException)
                    {
                        threwArgumentException = true;
                    }

                    Assert(threwArgumentException, $"Expected WriteReportFiles to throw ArgumentException for invalid PatchFileName '{badName}'.");
                    Assert(File.Exists(existingPatchPath) && File.ReadAllText(existingPatchPath) == "keep existing diff",
                        $"Expected ExistingValid.patch not to be deleted when validation rejects '{badName}'.");
                    Assert(!File.Exists(Path.Combine(tempDir, "escape.patch")),
                        $"Expected no escaped patch file outside outputDir for '{badName}'.");
                    Assert(!File.Exists(Path.Combine(outputDir, "ValidFirst.patch")),
                        $"Expected no partial patch writes when validation rejects '{badName}'.");
                }

                // Empty outputDir must still throw ArgumentException via Directory.CreateDirectory(outputDir)
                bool emptyDirThrew = false;
                try
                {
                    reporter.WriteReportFiles(new DiagnosticReport(), string.Empty);
                }
                catch (ArgumentException)
                {
                    emptyDirThrew = true;
                }
                Assert(emptyDirThrew, "Expected empty outputDir to throw ArgumentException.");
            });
        }

        // 7. End-to-End Workflow Test
        static void Test_EndToEnd_Workflow()
        {
            WithTempDirectory("e2e_test", tempDir =>
            {
                string ifaceFile = Path.Combine(tempDir, "IGreeter.cs");
                File.WriteAllText(ifaceFile, @"
public interface IGreeter
{
    string Greet(string name);
}
");

                string classFile = Path.Combine(tempDir, "Greeter.cs");
                File.WriteAllText(classFile, @"
public class Greeter : IGreeter
{
    // Greeter implementation
}
");

                string mockLog = $@"
{classFile}(2,14): error CS0535: 'Greeter' does not implement interface member 'IGreeter.Greet(string)'
";

                var msbuildParser = new MSBuildLogParser();
                var diagnostics = msbuildParser.ParseText(mockLog);
                Assert(diagnostics.Count == 1, "Expected 1 diagnostic");

                var resolver = new InterfaceDefinitionResolver();
                var generator = new PatchGenerator(resolver);
                var patches = generator.GeneratePatches(diagnostics, tempDir);

                Assert(patches.Count == 1, $"Expected 1 patch generated, got {patches.Count}");
                Assert(patches[0].UnifiedDiff.Contains("+        public virtual string Greet(string name)"), "Expected Greet method in diff");

                var applicator = new PatchApplicator(tempDir);
                bool applied = applicator.ApplyPatch(patches[0], requireConfirmation: false);
                Assert(applied, "Expected patch application to succeed.");

                string patchedClass = File.ReadAllText(classFile);
                Assert(patchedClass.Contains("public virtual string Greet(string name)"), "Expected Greet method in patched source file");
                Assert(patchedClass.Contains("// Greeter implementation"), "Comments must be preserved");
            });
        }

        // 8. Exit Code & Unresolved Error Count Tests
        static void Test_DiagnosticReport_UnresolvedErrorCount_Calculation()
        {
            var report = new DiagnosticReport
            {
                Diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic { Severity = DiagnosticSeverity.Error, Code = "CS0535" },
                    new CompilerDiagnostic { Severity = DiagnosticSeverity.Error, Code = "CS0535" },
                    new CompilerDiagnostic { Severity = DiagnosticSeverity.Warning, Code = "CS0168" }
                },
                CandidatePatches = new List<PatchCandidate>
                {
                    new PatchCandidate { ResolvedErrorCount = 1, IsApplied = true },
                    new PatchCandidate { ResolvedErrorCount = 1, IsApplied = false }
                }
            };

            Assert(report.ErrorCount == 2, $"Expected ErrorCount 2, got {report.ErrorCount}");
            Assert(report.UnresolvedErrorCount == 1, $"Expected UnresolvedErrorCount 1, got {report.UnresolvedErrorCount}");

            report.CandidatePatches[1].IsApplied = true;
            Assert(report.UnresolvedErrorCount == 0, $"Expected UnresolvedErrorCount 0, got {report.UnresolvedErrorCount}");
        }

        static void Test_DiagnosticReport_SeverityCounts_TrackInfoWarningErrorMutations()
        {
            var report = new DiagnosticReport
            {
                Diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic { Severity = DiagnosticSeverity.Info, Code = "MSB1001" },
                    new CompilerDiagnostic { Severity = DiagnosticSeverity.Warning, Code = "CS0168" },
                    new CompilerDiagnostic { Severity = DiagnosticSeverity.Error, Code = "CS0535" }
                }
            };

            Assert(report.ErrorCount == 1, $"Expected initial ErrorCount 1, got {report.ErrorCount}");
            Assert(report.WarningCount == 1, $"Expected initial WarningCount 1, got {report.WarningCount}");

            report.Diagnostics.Add(new CompilerDiagnostic { Severity = DiagnosticSeverity.Info, Code = "MSB1002" });
            Assert(report.ErrorCount == 1, $"Expected ErrorCount 1 after adding Info, got {report.ErrorCount}");
            Assert(report.WarningCount == 1, $"Expected WarningCount 1 after adding Info, got {report.WarningCount}");

            report.Diagnostics.Add(new CompilerDiagnostic { Severity = DiagnosticSeverity.Warning, Code = "CS0219" });
            report.Diagnostics.Add(new CompilerDiagnostic { Severity = DiagnosticSeverity.Error, Code = "CS0103" });
            Assert(report.ErrorCount == 2, $"Expected ErrorCount 2 after adding Error, got {report.ErrorCount}");
            Assert(report.WarningCount == 2, $"Expected WarningCount 2 after adding Warning, got {report.WarningCount}");

            report.Diagnostics[2].Severity = DiagnosticSeverity.Warning;
            Assert(report.ErrorCount == 1, $"Expected ErrorCount 1 after mutating Error to Warning, got {report.ErrorCount}");
            Assert(report.WarningCount == 3, $"Expected WarningCount 3 after mutating Error to Warning, got {report.WarningCount}");

            report.Diagnostics.RemoveAt(1);
            Assert(report.WarningCount == 2, $"Expected WarningCount 2 after RemoveAt, got {report.WarningCount}");

            report.Diagnostics.Clear();
            Assert(report.ErrorCount == 0, $"Expected ErrorCount 0 after Clear, got {report.ErrorCount}");
            Assert(report.WarningCount == 0, $"Expected WarningCount 0 after Clear, got {report.WarningCount}");
        }

        static void Test_DiagnosticReport_ErrorAndWarningCounts_ZeroAllocations()
        {
            var diagnostics = new List<CompilerDiagnostic>(128);
            for (int i = 0; i < 50; i++)
            {
                diagnostics.Add(new CompilerDiagnostic { Severity = DiagnosticSeverity.Error, Code = "CS0535" });
            }
            for (int i = 0; i < 40; i++)
            {
                diagnostics.Add(new CompilerDiagnostic { Severity = DiagnosticSeverity.Warning, Code = "CS0168" });
            }
            for (int i = 0; i < 30; i++)
            {
                diagnostics.Add(new CompilerDiagnostic { Severity = DiagnosticSeverity.Info, Code = "MSB1001" });
            }

            var report = new DiagnosticReport { Diagnostics = diagnostics };

            // Warm up JIT tiers before measuring current-thread heap allocations
            int warmupTotal = 0;
            for (int i = 0; i < 100; i++)
            {
                warmupTotal += report.ErrorCount + report.WarningCount;
            }

            long beforeError = GC.GetAllocatedBytesForCurrentThread();
            int errorSum = 0;
            for (int i = 0; i < 50; i++)
            {
                errorSum += report.ErrorCount;
            }
            long errorAllocated = GC.GetAllocatedBytesForCurrentThread() - beforeError;

            long beforeWarning = GC.GetAllocatedBytesForCurrentThread();
            int warningSum = 0;
            for (int i = 0; i < 50; i++)
            {
                warningSum += report.WarningCount;
            }
            long warningAllocated = GC.GetAllocatedBytesForCurrentThread() - beforeWarning;

            GC.KeepAlive(warmupTotal);
            Assert(errorSum == 50 * 50, $"Expected errorSum 2500, got {errorSum}");
            Assert(warningSum == 50 * 40, $"Expected warningSum 2000, got {warningSum}");
            Assert(errorAllocated == 0, $"Expected 0 bytes allocated reading ErrorCount, got {errorAllocated}");
            Assert(warningAllocated == 0, $"Expected 0 bytes allocated reading WarningCount, got {warningAllocated}");
        }

        private static int InvokePatcherMain(string[] args, out string stdout, out string stderr)
        {
            TextWriter originalOut = Console.Out;
            TextWriter originalError = Console.Error;
            using var outWriter = new StringWriter();
            using var errorWriter = new StringWriter();
            try
            {
                Console.SetOut(outWriter);
                Console.SetError(errorWriter);
                int exitCode = MSBuildDiagnosticPatcher.Program.Main(args);
                stdout = outWriter.ToString();
                stderr = errorWriter.ToString();
                return exitCode;
            }
            finally
            {
                Console.SetOut(originalOut);
                Console.SetError(originalError);
            }
        }

        private static int InvokePatcherMain(string[] args) => InvokePatcherMain(args, out _, out _);

        static void Test_Program_Main_ReturnsExitCode0_ForCleanBuildLog()
        {
            int exitCode = RunMainWithLog(
                "main_test_clean",
                "clean.log",
                "Build succeeded.\n    0 Warning(s)\n    0 Error(s)\n\nTime Elapsed 00:00:01.23\n");
            Assert(exitCode == 0, $"Expected exit code 0 for clean build log, got {exitCode}");
        }

        static void Test_Program_Main_ReturnsZero_WhenNoErrorsOrFailures()
        {
            int exitCode = RunMainWithLog("exit_zero", "clean_build.log", @"
Build succeeded.
    0 Warning(s)
    0 Error(s)
Time Elapsed 00:00:01.23
");
            Assert(exitCode == 0, $"Expected exit code 0 for clean build log, got {exitCode}");
        }

        static void Test_Program_Main_ReturnsZero_WhenWarningsOnly()
        {
            int exitCode = RunMainWithLog("exit_warn", "warning_build.log", @"
ViewModels/MainViewModel.cs(120,15): warning CS0168: The variable 'ex' is declared but never used [CollationModifier.csproj]
Build succeeded.
    1 Warning(s)
    0 Error(s)
");
            Assert(exitCode == 0, $"Expected exit code 0 when only warnings are present, got {exitCode}");
        }

        static void Test_Program_Main_ReturnsExitCode1_WhenBuildErrorsRemainWithoutPatch()
        {
            WithTempDirectory("main_test_unpatched", tempDir =>
            {
                string classFile = Path.Combine(tempDir, "Greeter.cs");
                File.WriteAllText(classFile, @"
public class Greeter : IGreeter
{
}
");
                string logFile = Path.Combine(tempDir, "build_error.log");
                File.WriteAllText(logFile, $@"{classFile}(2,14): error CS0535: 'Greeter' does not implement interface member 'IGreeter.Greet(string)'
");
                string outputDir = Path.Combine(tempDir, "out");

                int exitCode = InvokePatcherMain(new[] { logFile, "-o", outputDir, "-p", tempDir });
                Assert(exitCode == 1, $"Expected exit code 1 when build errors remain unpatched, got {exitCode}");
            });
        }

        static void Test_Program_Main_ReturnsOne_WhenCompilerErrorsPresent()
        {
            int exitCode = RunMainWithLog("exit_error", "error_build.log", @"
Services/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync()' [CollationModifier.csproj]
Build FAILED.
    1 Error(s)
");
            Assert(exitCode == 1, $"Expected exit code 1 for compiler errors, got {exitCode}");
        }

        static void Test_Program_Main_ReturnsExitCode1_WhenTestFailuresExist()
        {
            int exitCode = RunMainWithLog("main_test_failures", "test_failure.log", @"
=== Running Unit Tests ===
  [FAIL] GreeterTests.TestGreeting - Expected 'Hello' but was null
  [PASS] GreeterTests.TestConstructor
Test Suite Summary: 1 Passed, 1 Failed
");
            Assert(exitCode == 1, $"Expected exit code 1 when test runner failures exist, got {exitCode}");
        }

        static void Test_Program_Main_ReturnsOne_WhenTestFailuresPresent()
        {
            int exitCode = RunMainWithLog("exit_fail", "test_failure.log", @"
Failed MainViewModelTests.ProcessCollationChangeAsync_UpdatesCollationInMemory [45 ms]
  Error Message:
   Assertion Failed: Expected status ready
Total tests: 2. Passed: 1. Failed: 1. Skipped: 0.
");
            Assert(exitCode == 1, $"Expected exit code 1 for test failures, got {exitCode}");
        }

        static void Test_Program_Main_ReturnsOne_WhenBothErrorsAndFailuresPresent()
        {
            int exitCode = RunMainWithLog("exit_both", "errors_and_failures.log", @"
Services/DatabaseService.cs(11,36): error CS0535: 'DatabaseService' does not implement interface member 'IDatabaseService.BackupDatabaseAsync()' [CollationModifier.csproj]
Failed MainViewModelTests.ProcessCollationChangeAsync_UpdatesCollationInMemory [45 ms]
  Error Message:
   Assertion Failed: Expected status ready
");
            Assert(exitCode == 1, $"Expected exit code 1 for both compiler errors and test failures, got {exitCode}");
        }

        static void Test_Program_Main_ReturnsExitCode0_WhenPatchesRemediateAllCompilerDiagnostics()
        {
            WithTempDirectory("main_test_remediated", tempDir =>
            {
                string ifaceFile = Path.Combine(tempDir, "IGreeter.cs");
                File.WriteAllText(ifaceFile, @"
public interface IGreeter
{
    string Greet(string name);
}
");

                string classFile = Path.Combine(tempDir, "Greeter.cs");
                File.WriteAllText(classFile, @"
public class Greeter : IGreeter
{
    // Greeter class
}
");
                string logFile = Path.Combine(tempDir, "build.log");
                string projectFile = Path.Combine(tempDir, "Greeter.csproj");
                File.WriteAllText(logFile, $@"Microsoft (R) Build Engine version 17.8.3 for .NET
  Determining projects to restore...
  All projects are up-to-date for restore.
  {classFile}(1,1): warning CS0168: The variable 'unused' is declared but never used [{projectFile}]
  {classFile}(2,14): error CS0535: 'Greeter' does not implement interface member 'IGreeter.Greet(string)' [{projectFile}]

Build FAILED.

    {classFile}(1,1): warning CS0168: The variable 'unused' is declared but never used [{projectFile}]
    {"\u001b[31;1m"}{classFile}(2,14): error CS0535: 'Greeter' does not implement interface member 'IGreeter.Greet(string)' [{projectFile}]{"\u001b[0m"}
    1 Warning(s)
    1 Error(s)

Time Elapsed 00:00:01.42
");
                string outputDir = Path.Combine(tempDir, "out");

                int exitCode = MSBuildDiagnosticPatcher.Program.Main(new[] { logFile, "-o", outputDir, "-p", tempDir, "-a", "-y" });
                Assert(exitCode == 0, $"Expected exit code 0 when patches remediate all diagnostics in multi-section MSBuild log, got {exitCode}");

                string patchedContent = File.ReadAllText(classFile);
                Assert(patchedContent.Contains("public virtual string Greet(string name)"), "Expected class to be patched with Greet method");

                string jsonReportPath = Path.Combine(outputDir, "diagnostic-report.json");
                Assert(File.Exists(jsonReportPath), "Expected diagnostic-report.json to exist");
                string jsonContent = File.ReadAllText(jsonReportPath);
                Assert(jsonContent.Contains("\"IsApplied\": true"), "Expected persisted report to record IsApplied: true");
                Assert(jsonContent.Contains("\"ErrorCount\": 1"), "Expected persisted report to record deduplicated ErrorCount: 1");
                Assert(jsonContent.Contains("\"WarningCount\": 1"), "Expected persisted report to record deduplicated WarningCount: 1");
                Assert(jsonContent.Contains("\"UnresolvedErrorCount\": 0"), "Expected persisted report to record UnresolvedErrorCount: 0");

                string mdReportPath = Path.Combine(outputDir, "diagnostic-report.md");
                Assert(File.Exists(mdReportPath), "Expected diagnostic-report.md to exist");
                string mdContent = File.ReadAllText(mdReportPath);
                Assert(mdContent.Contains("- **Roslyn Errors**: `1`"), "Expected Markdown report to record 1 Roslyn error");
                Assert(mdContent.Contains("- **Roslyn Warnings**: `1`"), "Expected Markdown report to record 1 Roslyn warning");
                int greetRows = mdContent.Split(new[] { "IGreeter.Greet\\(string\\)" }, StringSplitOptions.None).Length - 1;
                Assert(greetRows == 1, $"Expected 1 diagnostic row for IGreeter.Greet(string) in Markdown report, got {greetRows}");
            });
        }

        static void Test_Program_Main_ReturnsOne_WhenInputFileNotFound()
        {
            string missingPath = Path.Combine(Path.GetTempPath(), $"missing_log_{Guid.NewGuid():N}.log");
            int exitCode = InvokePatcherMain(new[] { missingPath });
            Assert(exitCode == 1, $"Expected exit code 1 when input file is not found, got {exitCode}");
        }

        static void Test_InvokePatcherMain_CapturesOutputAndRestoresConsoleStreams()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"invoke_capture_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            TextWriter savedOut = Console.Out;
            TextWriter savedError = Console.Error;
            using var outerOut = new StringWriter();
            using var outerError = new StringWriter();
            try
            {
                string logFile = Path.Combine(tempDir, "test_failure.log");
                string outputDir = Path.Combine(tempDir, "out");
                File.WriteAllText(logFile, "  [FAIL] SampleSuite.SampleTest - Expected 1 but got 2\n");

                Console.SetOut(outerOut);
                Console.SetError(outerError);

                int exitCode = InvokePatcherMain(new[] { logFile, "-o", outputDir }, out string capturedOut, out string capturedError);
                Assert(exitCode == 1, $"Expected exit code 1, got {exitCode}");
                Assert(capturedOut.Contains("[TEST-FAILURE] SampleSuite.SampleTest"), "Expected captured stdout to include disambiguated failure summary");
                Assert(string.IsNullOrEmpty(capturedError), $"Expected empty captured stderr, got '{capturedError}'");
                Assert(string.IsNullOrEmpty(outerOut.ToString()), $"Expected outer Console.Out to remain empty during InvokePatcherMain, got '{outerOut}'");
                Assert(string.IsNullOrEmpty(outerError.ToString()), $"Expected outer Console.Error to remain empty during InvokePatcherMain, got '{outerError}'");

                // Verify post-call writes reach the restored writers (Console.SetOut wraps writers in a synchronized TextWriter)
                Console.Out.WriteLine("post-call-stdout-marker");
                Console.Error.WriteLine("post-call-stderr-marker");

                Assert(outerOut.ToString().Contains("post-call-stdout-marker"), "Expected Console.Out to write to restored outer stdout writer");
                Assert(outerError.ToString().Contains("post-call-stderr-marker"), "Expected Console.Error to write to restored outer stderr writer");
            }
            finally
            {
                Console.SetOut(savedOut);
                Console.SetError(savedError);
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_InvokePatcherMain_RestoresConsoleStreams_WhenExceptionThrown()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"invoke_throw_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            TextWriter savedOut = Console.Out;
            TextWriter savedError = Console.Error;
            using var outerOut = new StringWriter();
            using var outerError = new StringWriter();
            try
            {
                string logFile = Path.Combine(tempDir, "clean.log");
                File.WriteAllText(logFile, "Build succeeded.\n");

                Console.SetOut(outerOut);
                Console.SetError(outerError);

                bool threw = false;
                try
                {
                    // Passing an empty outputDir causes Program.Main to print to Console.Out and then throw ArgumentException in Directory.CreateDirectory("")
                    InvokePatcherMain(new[] { logFile, "-o", string.Empty });
                }
                catch (ArgumentException)
                {
                    threw = true;
                }

                Assert(threw, "Expected InvokePatcherMain to propagate ArgumentException from empty outputDir");
                Assert(string.IsNullOrEmpty(outerOut.ToString()), $"Expected pre-exception output not to leak to outer Console.Out, got '{outerOut}'");
                Assert(string.IsNullOrEmpty(outerError.ToString()), $"Expected outer Console.Error to remain empty during throwing call, got '{outerError}'");

                Console.Out.WriteLine("restored-after-exception-stdout");
                Console.Error.WriteLine("restored-after-exception-stderr");

                Assert(outerOut.ToString().Contains("restored-after-exception-stdout"), "Expected Console.Out to be restored after exception");
                Assert(outerError.ToString().Contains("restored-after-exception-stderr"), "Expected Console.Error to be restored after exception");
            }
            finally
            {
                Console.SetOut(savedOut);
                Console.SetError(savedError);
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        // 9. CI Workflow, Root Solution & Prebuilt Launcher Configuration Tests
        static void Test_Workflow_PostMergeBuildVerification_HasDiagnosticReportingAndArtifactUpload()
        {
            string workflowPath = FindWorkflowPath();
            string content = File.ReadAllText(workflowPath);

            // Guardrail: Keep workflow restricted to post-merge push and workflow_dispatch (no pull_request gate)
            Assert(!content.Contains("pull_request"), "Post-merge workflow must not trigger on pull_request");

            // Requirement 1: Create build-diagnostics/ first and pipe single solution restore/build/test output to build-diagnostics/build-and-test.log in order
            string mkdirCmd = "mkdir -p build-diagnostics";
            string restoreCmd = "dotnet restore SQLCollationChangeApp.sln --locked-mode 2>&1 | tee -a build-diagnostics/build-and-test.log";
            string buildCmd = "dotnet build SQLCollationChangeApp.sln --no-restore -p:UseSharedCompilation=false 2>&1 | tee -a build-diagnostics/build-and-test.log";
            string testCmd = "dotnet test SQLCollationChangeApp.sln --no-build -p:UseSharedCompilation=false 2>&1 | tee -a build-diagnostics/build-and-test.log";

            Assert(content.Contains(mkdirCmd), "Workflow must create build-diagnostics directory before logging");
            Assert(content.Contains(restoreCmd), "Workflow must redirect solution restore output to build-diagnostics/build-and-test.log");
            Assert(content.Contains(buildCmd), "Workflow must append solution build output to build-diagnostics/build-and-test.log");
            Assert(content.Contains(testCmd), "Workflow must append solution test output to build-diagnostics/build-and-test.log");
            Assert(!content.Contains("/tmp/build-and-test.log"), "Workflow must not reference /tmp/build-and-test.log");

            int restoreCount = Regex.Matches(content, @"(?m)^\s*(?:run:\s*)?dotnet\s+restore\b").Count;
            int buildCount = Regex.Matches(content, @"(?m)^\s*(?:run:\s*)?dotnet\s+build\b").Count;
            int runCount = Regex.Matches(content, @"(?m)^\s*(?:run:\s*)?dotnet\s+run\b").Count;
            int vstestCount = Regex.Matches(content, @"(?m)^\s*(?:run:\s*)?dotnet\s+test\b").Count;

            Assert(restoreCount == 1, $"Workflow must run exactly 1 'dotnet restore' command, found {restoreCount}");
            Assert(buildCount == 1, $"Workflow must run exactly 1 'dotnet build' command, found {buildCount}");
            Assert(runCount == 0, $"Workflow must not invoke 'dotnet run', found {runCount}");
            Assert(vstestCount == 1, $"Workflow must run exactly 1 '--no-build' 'dotnet test' command, found {vstestCount}");

            int mkdirIndex = content.IndexOf(mkdirCmd, StringComparison.Ordinal);
            int restoreIndex = content.IndexOf(restoreCmd, StringComparison.Ordinal);
            int buildIndex = content.IndexOf(buildCmd, StringComparison.Ordinal);
            int testIndex = content.IndexOf(testCmd, StringComparison.Ordinal);
            Assert(mkdirIndex != -1 && restoreIndex != -1 && buildIndex != -1 && testIndex != -1 &&
                   mkdirIndex < restoreIndex && restoreIndex < buildIndex && buildIndex < testIndex,
                "Workflow must create build-diagnostics/ first and run solution restore, build, and test steps in order");

            // Launcher requirements: Prebuilt fast path + fallback rebuild with -p:UseSharedCompilation=false
            string launcherPath = FindLauncherScriptPath();
            string launcherContent = File.ReadAllText(launcherPath);
            Assert(launcherContent.Contains("MSBuildDiagnosticPatcher.dll"), "Launcher script bin/msbuild-patcher must execute prebuilt MSBuildDiagnosticPatcher.dll");
            Assert(launcherContent.Contains("-p:UseSharedCompilation=false"), "Launcher script bin/msbuild-patcher must pass -p:UseSharedCompilation=false on fallback build");
            Assert(!Regex.IsMatch(launcherContent, @"\bdotnet\s+run\b"), "Launcher script bin/msbuild-patcher must not invoke dotnet run");

            string cmdLauncherPath = FindLauncherCmdPath();
            string cmdLauncherContent = File.ReadAllText(cmdLauncherPath);
            Assert(cmdLauncherContent.Contains("MSBuildDiagnosticPatcher.dll"), "Launcher script bin/msbuild-patcher.cmd must execute prebuilt MSBuildDiagnosticPatcher.dll");
            Assert(cmdLauncherContent.Contains("-p:UseSharedCompilation=false"), "Launcher script bin/msbuild-patcher.cmd must pass -p:UseSharedCompilation=false on fallback build");
            Assert(!Regex.IsMatch(cmdLauncherContent, @"\bdotnet\s+run\b"), "Launcher script bin/msbuild-patcher.cmd must not invoke dotnet run");

            // Requirement 2: Invoke bin/msbuild-patcher on build-diagnostics/build-and-test.log under if: failure()
            Assert(content.Contains("bin/msbuild-patcher build-diagnostics/build-and-test.log"), "Workflow must invoke bin/msbuild-patcher build-diagnostics/build-and-test.log");
            Assert(content.Contains("if: failure()"), "Diagnostic reporting steps must run under if: failure()");

            // Verify diagnostic-report.md exists and 1048576-byte truncation is preserved before writing to $GITHUB_STEP_SUMMARY
            Assert(content.Contains("build-diagnostics/diagnostic-report.md"), "Workflow must reference build-diagnostics/diagnostic-report.md");
            Assert(content.Contains("1048576"), "Workflow must preserve 1048576-byte truncation for $GITHUB_STEP_SUMMARY");
            Assert(content.Contains("$GITHUB_STEP_SUMMARY"), "Workflow must write to $GITHUB_STEP_SUMMARY");
            Assert(content.Contains("-f \"build-diagnostics/diagnostic-report.md\"") || content.Contains("-f build-diagnostics/diagnostic-report.md"), "Workflow must verify diagnostic-report.md exists before appending");

            // Upload only build-diagnostics/ via actions/upload-artifact@v4 with if-no-files-found: warn
            Assert(content.Contains("actions/upload-artifact@v4"), "Workflow must use actions/upload-artifact@v4");
            Assert(content.Contains("name: build-diagnostics-report"), "Workflow must name artifact build-diagnostics-report");
            Assert(content.Contains("path: build-diagnostics/"), "Workflow artifact path must upload only build-diagnostics/");
            Assert(content.Contains("if-no-files-found: warn"), "Workflow artifact upload must set if-no-files-found: warn");
            Assert(!content.Contains("if-no-files-found: ignore"), "Workflow artifact upload must not set if-no-files-found: ignore");
        }

        static void Test_Workflow_PostMergeBuildVerification_VerifiesWindowsTargetAndMultiOsMatrix()
        {
            string workflowPath = FindWorkflowPath();
            string content = File.ReadAllText(workflowPath);

            Assert(content.Contains("ubuntu-latest"), "Workflow matrix must include ubuntu-latest");
            Assert(content.Contains("windows-latest"), "Workflow matrix must include windows-latest");
            Assert(content.Contains("runs-on: ${{ matrix.os }}"), "Workflow must run across ${{ matrix.os }}");
            Assert(content.Contains("shell: bash"), "Workflow must set shell: bash so pipefail propagates non-zero exit codes across Linux and Windows");
            Assert(content.Contains("dotnet build SQLCollationChangeApp.sln --no-restore -p:UseSharedCompilation=false 2>&1 | tee -a build-diagnostics/build-and-test.log"),
                "Workflow must build SQLCollationChangeApp.sln (which includes net8.0-windows via CollationModifier.csproj) and redirect output to build-diagnostics/build-and-test.log");

            string repoRoot = FindRepoRootPath();
            string slnContent = File.ReadAllText(Path.Combine(repoRoot, "SQLCollationChangeApp.sln"));
            int patcherSlnIdx = slnContent.IndexOf("MSBuildDiagnosticPatcher\\MSBuildDiagnosticPatcher.csproj", StringComparison.Ordinal);
            int collationSlnIdx = slnContent.IndexOf("CollationModifier\\CollationModifier.csproj", StringComparison.Ordinal);
            Assert(patcherSlnIdx != -1 && collationSlnIdx != -1 && patcherSlnIdx < collationSlnIdx,
                "SQLCollationChangeApp.sln must list MSBuildDiagnosticPatcher before CollationModifier so MSBuildDiagnosticPatcher compiles even if CollationModifier fails");

            string collationCsproj = File.ReadAllText(Path.Combine(repoRoot, "CollationModifier", "CollationModifier.csproj"));
            Assert(collationCsproj.Contains("net8.0;net8.0-windows"), "CollationModifier.csproj must multi-target net8.0;net8.0-windows");
            Assert(collationCsproj.Contains("<EnableWindowsTargeting>true</EnableWindowsTargeting>"), "CollationModifier.csproj must set EnableWindowsTargeting=true");
        }

        static void Test_Solution_RootSln_ClassicFormatIncludesAllFourProjects()
        {
            string repoRoot = FindRepoRootPath();
            string slnPath = Path.Combine(repoRoot, "SQLCollationChangeApp.sln");
            Assert(File.Exists(slnPath), $"Expected root solution file at {slnPath}");
            Assert(!File.Exists(Path.Combine(repoRoot, "SQLCollationChangeApp.slnx")), "Solution must use classic .sln format, not .slnx");

            string slnContent = File.ReadAllText(slnPath);
            Assert(slnContent.Contains("Microsoft Visual Studio Solution File, Format Version 12.00"),
                "SQLCollationChangeApp.sln must use classic Format Version 12.00 header for .NET 8 and .NET 10 compatibility");

            string[] requiredProjects =
            {
                "MSBuildDiagnosticPatcher\\MSBuildDiagnosticPatcher.csproj",
                "CollationModifier\\CollationModifier.csproj",
                "CollationModifier.Tests\\CollationModifier.Tests.csproj",
                "MSBuildDiagnosticPatcher.Tests\\MSBuildDiagnosticPatcher.Tests.csproj"
            };

            foreach (string projectRelPath in requiredProjects)
            {
                Assert(slnContent.Contains($"\"{projectRelPath}\""),
                    $"SQLCollationChangeApp.sln must include project '{projectRelPath}'");
            }
        }

        static void Test_Launcher_PrebuiltUpToDate_SkipsMsBuildAndFinishesUnder800ms()
        {
            string repoRoot = FindRepoRootPath();
            string patcherDll = Path.Combine(repoRoot, "MSBuildDiagnosticPatcher", "bin", "Debug", "net8.0", "MSBuildDiagnosticPatcher.dll");
            Assert(File.Exists(patcherDll), $"Expected prebuilt {patcherDll} to exist during test execution");

            // Ensure DLL timestamp is strictly newer than all source inputs before measuring fast path
            File.SetLastWriteTimeUtc(patcherDll, DateTime.UtcNow);

            string tempDir = Path.Combine(Path.GetTempPath(), $"launcher_fastpath_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var logBuilder = new StringBuilder(32768);
                for (int i = 1; i <= 499; i++)
                {
                    logBuilder.Append("  Compiling item ").Append(i).AppendLine(" of 500...");
                }
                logBuilder.AppendLine("Build succeeded. 0 Warning(s) 0 Error(s)");

                string logFile = Path.Combine(tempDir, "build-500.log");
                File.WriteAllText(logFile, logBuilder.ToString());

                string shimDir = Path.Combine(tempDir, "shim");
                string invocationLog = Path.Combine(tempDir, "dotnet-invocations.log");
                CreateDotnetRecordingShim(shimDir, invocationLog);

                string warmOut = Path.Combine(tempDir, "warm-out");
                RunLauncherProcess(repoRoot, shimDir, new[] { logFile, "-o", warmOut });
                if (File.Exists(invocationLog)) File.Delete(invocationLog);

                string measuredOut = Path.Combine(tempDir, "measured-out");
                var sw = Stopwatch.StartNew();
                var (exitCode, stdout, stderr) = RunLauncherProcess(repoRoot, shimDir, new[] { logFile, "-o", measuredOut });
                sw.Stop();

                Assert(exitCode == 0, $"Expected exit code 0 for clean 500-line log, got {exitCode}. Stdout: {stdout}\nStderr: {stderr}");
                Assert(File.Exists(Path.Combine(measuredOut, "diagnostic-report.md")), "Expected diagnostic-report.md to be generated");
                Assert(sw.Elapsed.TotalMilliseconds < 800.0,
                    $"Expected up-to-date prebuilt launcher to finish in < 800 ms on 500-line log, took {sw.Elapsed.TotalMilliseconds:F1} ms");

                string recordedCalls = File.Exists(invocationLog) ? File.ReadAllText(invocationLog) : string.Empty;
                var callLines = recordedCalls.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                Assert(callLines.Length == 1, $"Expected exactly 1 dotnet invocation on fast path, got {callLines.Length}:\n{recordedCalls}");
                Assert(callLines[0].Contains("MSBuildDiagnosticPatcher.dll"), $"Expected direct MSBuildDiagnosticPatcher.dll execution, got: {callLines[0]}");
                Assert(!callLines[0].StartsWith("build ", StringComparison.OrdinalIgnoreCase) && !callLines[0].StartsWith("run ", StringComparison.OrdinalIgnoreCase),
                    $"Fast path must skip dotnet build/run, got: {callLines[0]}");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_Launcher_MissingOrStaleBinary_RebuildsWithSharedCompilationDisabled()
        {
            string repoRoot = FindRepoRootPath();
            string tempRepo = Path.Combine(Path.GetTempPath(), $"launcher_fallback_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRepo);
            try
            {
                // Copy bin/ launchers and MSBuildDiagnosticPatcher/ source inputs (excluding bin/ and obj/)
                string destBin = Path.Combine(tempRepo, "bin");
                Directory.CreateDirectory(destBin);
                File.Copy(Path.Combine(repoRoot, "bin", "msbuild-patcher"), Path.Combine(destBin, "msbuild-patcher"));
                File.Copy(Path.Combine(repoRoot, "bin", "msbuild-patcher.cmd"), Path.Combine(destBin, "msbuild-patcher.cmd"));
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    File.SetUnixFileMode(
                        Path.Combine(destBin, "msbuild-patcher"),
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }

                string srcPatcherDir = Path.Combine(repoRoot, "MSBuildDiagnosticPatcher");
                string destPatcherDir = Path.Combine(tempRepo, "MSBuildDiagnosticPatcher");
                CopyDirectoryExcludingBinObj(srcPatcherDir, destPatcherDir);

                string logFile = Path.Combine(tempRepo, "sample-error.log");
                File.WriteAllText(logFile, "CollationModifier/ViewModels/MainViewModel.cs(10,5): error CS1002: ; expected [CollationModifier/CollationModifier.csproj]\n");

                string shimDir = Path.Combine(tempRepo, "shim");
                string invocationLog = Path.Combine(tempRepo, "dotnet-invocations.log");
                CreateDotnetRecordingShim(shimDir, invocationLog);

                string builtDll = Path.Combine(destPatcherDir, "bin", "Debug", "net8.0", "MSBuildDiagnosticPatcher.dll");
                Assert(!File.Exists(builtDll), "Precondition: MSBuildDiagnosticPatcher.dll must not exist in isolated temp repo");

                // 1. Missing binary -> rebuilds with -p:UseSharedCompilation=false and writes diagnostic-report.md
                string outMissing = Path.Combine(tempRepo, "out-missing");
                var (missingExit, missingOut, missingErr) = RunLauncherProcess(tempRepo, shimDir, new[] { logFile, "-o", outMissing });
                Assert(missingExit == 1, $"Expected exit code 1 when log has compiler error, got {missingExit}. Out: {missingOut}\nErr: {missingErr}");
                Assert(File.Exists(builtDll), "Fallback path must compile MSBuildDiagnosticPatcher.dll when missing");
                Assert(File.Exists(Path.Combine(outMissing, "diagnostic-report.md")), "Fallback path must produce diagnostic-report.md");

                var missingCalls = File.ReadAllLines(invocationLog).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
                Assert(missingCalls.Length == 2, $"Expected 2 dotnet calls (build + dll exec) when binary missing, got {missingCalls.Length}:\n{string.Join("\n", missingCalls)}");
                Assert(missingCalls[0].Contains("build") && missingCalls[0].Contains("-p:UseSharedCompilation=false"),
                    $"Fallback build must pass -p:UseSharedCompilation=false, got: {missingCalls[0]}");
                Assert(missingCalls[1].Contains("MSBuildDiagnosticPatcher.dll") && missingCalls[1].Contains("--project-root"),
                    $"Launcher must execute compiled MSBuildDiagnosticPatcher.dll with --project-root, got: {missingCalls[1]}");

                // 2. Up-to-date binary -> skips MSBuild
                File.Delete(invocationLog);
                string outUpToDate = Path.Combine(tempRepo, "out-uptodate");
                var (upExit, _, _) = RunLauncherProcess(tempRepo, shimDir, new[] { logFile, "-o", outUpToDate });
                Assert(upExit == 1, $"Expected exit code 1 for error log on up-to-date binary, got {upExit}");
                var upToDateCalls = File.ReadAllLines(invocationLog).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
                Assert(upToDateCalls.Length == 1 && !upToDateCalls[0].Contains("build "),
                    $"Up-to-date run must skip dotnet build, got:\n{string.Join("\n", upToDateCalls)}");

                // 3. Stale binary (.cs newer than .dll) -> rebuilds with -p:UseSharedCompilation=false and refreshes DLL mtime
                File.Delete(invocationLog);
                DateTime nowUtc = DateTime.UtcNow;
                File.SetLastWriteTimeUtc(builtDll, nowUtc.AddSeconds(-15));
                File.SetLastWriteTimeUtc(Path.Combine(destPatcherDir, "Program.cs"), nowUtc.AddSeconds(-3));

                string outStale = Path.Combine(tempRepo, "out-stale");
                var (staleExit, staleOut, staleErr) = RunLauncherProcess(tempRepo, shimDir, new[] { logFile, "-o", outStale });
                Assert(staleExit == 1, $"Expected exit code 1 on stale rebuild run, got {staleExit}. Out: {staleOut}\nErr: {staleErr}");
                var staleCalls = File.ReadAllLines(invocationLog).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
                Assert(staleCalls.Length == 2 && staleCalls[0].Contains("build") && staleCalls[0].Contains("-p:UseSharedCompilation=false"),
                    $"Stale source input must trigger rebuild with -p:UseSharedCompilation=false, got:\n{string.Join("\n", staleCalls)}");
                Assert(File.GetLastWriteTimeUtc(builtDll) >= File.GetLastWriteTimeUtc(Path.Combine(destPatcherDir, "Program.cs")),
                    "Launcher must refresh MSBuildDiagnosticPatcher.dll mtime so subsequent runs do not rebuild repeatedly");

                // 4. Verify Windows .cmd launcher parity
                string cmdContent = File.ReadAllText(Path.Combine(destBin, "msbuild-patcher.cmd"));
                Assert(cmdContent.Contains("if not exist \"%PATCHER_DLL%\" goto :build_patcher"), "msbuild-patcher.cmd must rebuild when PATCHER_DLL is missing");
                Assert(cmdContent.Contains("EnumerateFiles"), "msbuild-patcher.cmd must check .cs and .csproj timestamps against PATCHER_DLL");
                Assert(cmdContent.Contains("dotnet build \"%PATCHER_PROJECT%\" -c Debug -p:UseSharedCompilation=false"), "msbuild-patcher.cmd must rebuild with -p:UseSharedCompilation=false");
                Assert(cmdContent.Contains("dotnet \"%PATCHER_DLL%\" --project-root \"%REPO_ROOT%\" %*"), "msbuild-patcher.cmd must forward --project-root and CLI arguments to PATCHER_DLL");
            }
            finally
            {
                if (Directory.Exists(tempRepo)) Directory.Delete(tempRepo, true);
            }
        }

        private static string FindRepoRootPath()
        {
            string workflowPath = FindWorkflowPath();
            return Directory.GetParent(Directory.GetParent(Path.GetDirectoryName(workflowPath)!)!.FullName)!.FullName;
        }

        private static void CopyDirectoryExcludingBinObj(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
            }
            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string name = Path.GetFileName(subDir);
                if (name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                CopyDirectoryExcludingBinObj(subDir, Path.Combine(destDir, name));
            }
        }

        private static string ResolveDotnetExecutablePath()
        {
            string? processPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(processPath) &&
                Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(processPath))
            {
                return processPath;
            }

            string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "dotnet.exe" : "dotnet";
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return exeName;
        }

        private static void CreateDotnetRecordingShim(string shimDir, string invocationLogPath)
        {
            Directory.CreateDirectory(shimDir);
            string realDotnet = ResolveDotnetExecutablePath();

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                string cmdShim = Path.Combine(shimDir, "dotnet.cmd");
                File.WriteAllText(cmdShim,
                    $"@echo off\r\necho %*>>\"{invocationLogPath}\"\r\n\"{realDotnet}\" %*\r\nexit /b %ERRORLEVEL%\r\n");
            }
            else
            {
                string shShim = Path.Combine(shimDir, "dotnet");
                File.WriteAllText(shShim,
                    $"#!/usr/bin/env bash\nprintf '%s\\n' \"$*\" >> \"{invocationLogPath}\"\nexec \"{realDotnet}\" \"$@\"\n");
                File.SetUnixFileMode(
                    shShim,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
        }

        private static (int ExitCode, string Stdout, string Stderr) RunLauncherProcess(
            string targetRepoRoot,
            string shimDir,
            string[] args)
        {
            ProcessStartInfo psi;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                psi = new ProcessStartInfo("cmd.exe")
                {
                    WorkingDirectory = targetRepoRoot,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("/c");
                psi.ArgumentList.Add(Path.Combine(targetRepoRoot, "bin", "msbuild-patcher.cmd"));
            }
            else
            {
                psi = new ProcessStartInfo(Path.Combine(targetRepoRoot, "bin", "msbuild-patcher"))
                {
                    WorkingDirectory = targetRepoRoot,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
            }

            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            string existingPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            psi.Environment["PATH"] = $"{shimDir}{Path.PathSeparator}{existingPath}";

            using var proc = Process.Start(psi)!;
            Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> errTask = proc.StandardError.ReadToEndAsync();
            proc.WaitForExit();
            return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
        }

        static void Test_Workflow_PostMergeBuildVerification_EnforcesLockedRestoresAndUnifiedLockfiles()
        {
            string workflowPath = FindWorkflowPath();
            string repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(workflowPath)!, "..", ".."));
            string workflow = File.ReadAllText(workflowPath);

            // Post-merge trigger guardrails
            Assert(workflow.Contains("push:") && workflow.Contains("- main") && workflow.Contains("- feature/collation-modifier-app-7995951850818249286"),
                "Workflow must retain post-merge push triggers on main and feature branch");
            Assert(workflow.Contains("workflow_dispatch:"), "Workflow must retain workflow_dispatch trigger");
            Assert(!workflow.Contains("pull_request"), "Workflow must not add pre-merge pull_request triggers");

            // NuGet V3 configuration in nuget.config
            string nugetConfigPath = Path.Combine(repoRoot, "nuget.config");
            Assert(File.Exists(nugetConfigPath), "Root nuget.config must exist");
            string nugetConfig = File.ReadAllText(nugetConfigPath);
            Assert(nugetConfig.Contains("<clear />"), "nuget.config must clear inherited package sources");
            Assert(nugetConfig.Contains("https://api.nuget.org/v3/index.json"), "nuget.config must register NuGet V3 index endpoint");
            Assert(nugetConfig.Contains("protocolVersion=\"3\""), "nuget.config must specify protocolVersion=\"3\"");
            Assert(!nugetConfig.Contains("api/v2"), "nuget.config must not reference legacy NuGet V2 feed");

            // Directory.Build.props audits, compiler baseline, and lockfile settings (RestoreLockedMode left unset for local restores)
            string dirBuildPropsPath = Path.Combine(repoRoot, "Directory.Build.props");
            Assert(File.Exists(dirBuildPropsPath), "Root Directory.Build.props must exist");
            string dirBuildProps = File.ReadAllText(dirBuildPropsPath);
            Assert(dirBuildProps.Contains("<LangVersion>12.0</LangVersion>"), "Directory.Build.props must set LangVersion=12.0");
            Assert(dirBuildProps.Contains("<AnalysisLevel>8.0</AnalysisLevel>"), "Directory.Build.props must set AnalysisLevel=8.0");
            Assert(dirBuildProps.Contains("<WarningLevel>8</WarningLevel>"), "Directory.Build.props must set WarningLevel=8");
            Assert(dirBuildProps.Contains("<NuGetAudit>true</NuGetAudit>"), "Directory.Build.props must set NuGetAudit=true");
            Assert(dirBuildProps.Contains("<NuGetAuditMode>all</NuGetAuditMode>"), "Directory.Build.props must set NuGetAuditMode=all");
            Assert(dirBuildProps.Contains("<NuGetAuditLevel>low</NuGetAuditLevel>"), "Directory.Build.props must set NuGetAuditLevel=low");
            foreach (string code in new[] { "NU1900", "NU1901", "NU1902", "NU1903", "NU1904", "NU1905" })
            {
                Assert(dirBuildProps.Contains(code), $"Directory.Build.props WarningsAsErrors must include {code}");
            }
            Assert(dirBuildProps.Contains("<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>"),
                "Directory.Build.props must set RestorePackagesWithLockFile=true");
            Assert(!dirBuildProps.Contains("RestoreLockedMode"),
                "Directory.Build.props must leave RestoreLockedMode unset so developers can update lockfiles locally");

            // Root global.json and setup-dotnet@v4 SDK pinning
            string globalJsonPath = Path.Combine(repoRoot, "global.json");
            Assert(File.Exists(globalJsonPath), "Root global.json must exist");
            using (var globalJsonDoc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(globalJsonPath)))
            {
                var sdkElem = globalJsonDoc.RootElement.GetProperty("sdk");
                Assert(sdkElem.GetProperty("version").GetString() == "10.0.100", "global.json sdk.version must be '10.0.100'");
                Assert(sdkElem.GetProperty("rollForward").GetString() == "latestPatch", "global.json sdk.rollForward must be 'latestPatch'");
                Assert(sdkElem.GetProperty("allowPrerelease").GetBoolean() == false, "global.json sdk.allowPrerelease must be false");
            }
            Assert(workflow.Contains("actions/setup-dotnet@v4"), "Workflow must use actions/setup-dotnet@v4");
            Assert(workflow.Contains("dotnet-version: 8.0.x"), "Workflow must pass dotnet-version: 8.0.x to actions/setup-dotnet@v4");
            Assert(workflow.Contains("global-json-file: global.json"), "Workflow must pass global-json-file: global.json to actions/setup-dotnet@v4");
            Assert(!workflow.Contains("10.0.x"), "Workflow must not float onto unpinned 10.0.x SDK channels");

            // CollationModifier.csproj must omit NuGetLockFilePath with $(TargetFramework) and legacy LangVersion 10.0
            string collationCsproj = File.ReadAllText(Path.Combine(repoRoot, "CollationModifier", "CollationModifier.csproj"));
            Assert(!collationCsproj.Contains("NuGetLockFilePath"),
                "CollationModifier.csproj must omit NuGetLockFilePath so multi-target restores use unified packages.lock.json");
            Assert(!collationCsproj.Contains("<LangVersion>"),
                "CollationModifier.csproj must omit project-level LangVersion so all targets inherit LangVersion 12.0 from Directory.Build.props");

            // Unified lockfiles exist for all four projects; orphaned per-framework lockfiles are deleted
            string[] expectedLockFiles =
            {
                "MSBuildDiagnosticPatcher/packages.lock.json",
                "CollationModifier/packages.lock.json",
                "CollationModifier.Tests/packages.lock.json",
                "MSBuildDiagnosticPatcher.Tests/packages.lock.json"
            };
            foreach (string relLockFile in expectedLockFiles)
            {
                string fullLockPath = Path.Combine(repoRoot, relLockFile.Replace('/', Path.DirectorySeparatorChar));
                Assert(File.Exists(fullLockPath), $"Expected unified lockfile to exist: {fullLockPath}");
                Assert(workflow.Contains($"\"{relLockFile}\""), $"Pre-restore workflow check must verify '{relLockFile}'");
            }

            string[] orphanedLockFiles =
            {
                Path.Combine(repoRoot, "CollationModifier", "packages.net48.lock.json"),
                Path.Combine(repoRoot, "CollationModifier", "packages.net8.0.lock.json"),
                Path.Combine(repoRoot, "CollationModifier", "packages..lock.json")
            };
            foreach (string orphan in orphanedLockFiles)
            {
                Assert(!File.Exists(orphan), $"Orphaned per-framework lockfile must not exist: {orphan}");
            }

            // Validate unified CollationModifier/packages.lock.json pins 2 Direct and 33 Transitive packages for net8.0 and net8.0-windows7.0
            string collationLockJson = File.ReadAllText(Path.Combine(repoRoot, "CollationModifier", "packages.lock.json"));
            using (var lockDoc = System.Text.Json.JsonDocument.Parse(collationLockJson))
            {
                var depsElement = lockDoc.RootElement.GetProperty("dependencies");
                foreach (string tfm in new[] { "net8.0", "net8.0-windows7.0" })
                {
                    Assert(depsElement.TryGetProperty(tfm, out var tfmPackages),
                        $"CollationModifier/packages.lock.json must contain '{tfm}' target framework section");

                    int directCount = 0;
                    int transitiveCount = 0;
                    foreach (var pkg in tfmPackages.EnumerateObject())
                    {
                        string pkgType = pkg.Value.GetProperty("type").GetString() ?? string.Empty;
                        string hash = pkg.Value.GetProperty("contentHash").GetString() ?? string.Empty;
                        Assert(!string.IsNullOrWhiteSpace(hash), $"Package '{pkg.Name}' under '{tfm}' must record a non-empty contentHash");

                        if (pkgType == "Direct") directCount++;
                        else if (pkgType == "Transitive") transitiveCount++;
                    }

                    Assert(directCount == 2, $"Expected 2 Direct packages under '{tfm}', found {directCount}");
                    Assert(transitiveCount == 33, $"Expected 33 Transitive packages under '{tfm}', found {transitiveCount}");
                    Assert(tfmPackages.GetProperty("Microsoft.Data.SqlClient").GetProperty("resolved").GetString() == "5.2.2",
                        $"Expected Microsoft.Data.SqlClient 5.2.2 under '{tfm}'");
                    Assert(tfmPackages.GetProperty("System.Threading.Channels").GetProperty("resolved").GetString() == "8.0.0",
                        $"Expected System.Threading.Channels 8.0.0 under '{tfm}'");
                }
            }

            // Verify single root solution restore command passes --locked-mode and logs to build-diagnostics/build-and-test.log
            string slnRestore = "dotnet restore SQLCollationChangeApp.sln --locked-mode 2>&1 | tee -a build-diagnostics/build-and-test.log";

            Assert(workflow.Contains(slnRestore), "Workflow must run locked restore on SQLCollationChangeApp.sln");

            int lockedRestoreCmdCount = 0;
            foreach (string rawLine in workflow.Split('\n'))
            {
                string trimmed = rawLine.Trim();
                if (trimmed.StartsWith("run: dotnet restore", StringComparison.Ordinal) ||
                    trimmed.StartsWith("dotnet restore", StringComparison.Ordinal))
                {
                    lockedRestoreCmdCount++;
                    Assert(trimmed.Contains("--locked-mode", StringComparison.Ordinal),
                        $"Every dotnet restore command in workflow must pass --locked-mode, found: '{trimmed}'");
                    Assert(trimmed.Contains("build-diagnostics/build-and-test.log", StringComparison.Ordinal),
                        $"Every dotnet restore command in workflow must redirect output to build-diagnostics/build-and-test.log, found: '{trimmed}'");
                }
            }
            Assert(lockedRestoreCmdCount == 1, $"Workflow must execute a single root solution locked restore command, found {lockedRestoreCmdCount}");

            // Verify pre-restore and post-restore checks surround the restore step and log NU1004 to build-diagnostics/build-and-test.log
            int preCheckIdx = workflow.IndexOf("Verify NuGet lockfiles exist before restore", StringComparison.Ordinal);
            int firstRestoreIdx = workflow.IndexOf(slnRestore, StringComparison.Ordinal);
            int postCheckIdx = workflow.IndexOf("Verify lockfiles remain clean after restore", StringComparison.Ordinal);
            int slnBuildIdx = workflow.IndexOf("dotnet build SQLCollationChangeApp.sln --no-restore", StringComparison.Ordinal);

            Assert(preCheckIdx != -1 && preCheckIdx < firstRestoreIdx,
                "Pre-restore lockfile existence check must run before the solution dotnet restore step");
            Assert(postCheckIdx != -1 && firstRestoreIdx < postCheckIdx && postCheckIdx < slnBuildIdx,
                "Post-restore git status check must run after solution dotnet restore and before solution build");
            Assert(workflow.Contains("git status --porcelain"),
                "Post-restore check must inspect git status --porcelain for dirty or untracked lockfiles");
            Assert(workflow.Contains("error NU1004:"),
                "Pre-restore and post-restore checks must emit MSBuild-formatted error NU1004 lines into build-diagnostics/build-and-test.log");

            // Verify MSBuildLogParser parses NU1004 and NU1403 lockfile/hash diagnostics on Linux and Windows paths
            var parser = new MSBuildLogParser();
            var missingLockDiag = parser.ParseLine("CollationModifier/CollationModifier.csproj : error NU1004: Required NuGet lock file 'CollationModifier/packages.lock.json' is missing. Run 'dotnet restore' and commit 'CollationModifier/packages.lock.json'. [CollationModifier/CollationModifier.csproj]");
            Assert(missingLockDiag != null && missingLockDiag.Code == "NU1004" && missingLockDiag.Severity == DiagnosticSeverity.Error,
                "MSBuildLogParser must parse pre-restore missing lockfile NU1004 error");

            var dirtyLockDiag = parser.ParseLine("CollationModifier/packages.lock.json : error NU1004: NuGet restore left untracked or modified lock file 'CollationModifier/packages.lock.json' (?? CollationModifier/packages.lock.json). Commit updated packages.lock.json changes. [CollationModifier/packages.lock.json]");
            Assert(dirtyLockDiag != null && dirtyLockDiag.Code == "NU1004" && dirtyLockDiag.Severity == DiagnosticSeverity.Error,
                "MSBuildLogParser must parse post-restore dirty lockfile NU1004 error");

            var hashTamperDiag = parser.ParseLine(@"D:\a\SQLCollationChangeApp\SQLCollationChangeApp\CollationModifier\CollationModifier.csproj : error NU1403: Package content hash validation failed for System.Threading.Channels.8.0.0. The package is different than the last restore. [D:\a\SQLCollationChangeApp\SQLCollationChangeApp\SQLCollationChangeApp.sln]");
            Assert(hashTamperDiag != null && hashTamperDiag.Code == "NU1403" && hashTamperDiag.Severity == DiagnosticSeverity.Error,
                "MSBuildLogParser must parse NU1403 content hash validation error on Windows and Linux");
        }

        static void Test_Workflow_PostMergeBuildVerification_PinsNet10SdkAndEnforcesNu1900Audits()
        {
            string workflowPath = FindWorkflowPath();
            string repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(workflowPath)!, "..", ".."));

            // 1. Verify TargetFramework guardrails remain intact across all four projects
            string collationTestsCsproj = File.ReadAllText(Path.Combine(repoRoot, "CollationModifier.Tests", "CollationModifier.Tests.csproj"));
            string patcherCsproj = File.ReadAllText(Path.Combine(repoRoot, "MSBuildDiagnosticPatcher", "MSBuildDiagnosticPatcher.csproj"));
            string patcherTestsCsproj = File.ReadAllText(Path.Combine(repoRoot, "MSBuildDiagnosticPatcher.Tests", "MSBuildDiagnosticPatcher.Tests.csproj"));

            Assert(collationTestsCsproj.Contains("<TargetFramework>net10.0</TargetFramework>"),
                "CollationModifier.Tests.csproj must retain TargetFramework net10.0");
            Assert(patcherCsproj.Contains("<TargetFramework>net8.0</TargetFramework>"),
                "MSBuildDiagnosticPatcher.csproj must retain TargetFramework net8.0");
            Assert(patcherTestsCsproj.Contains("<TargetFramework>net8.0</TargetFramework>"),
                "MSBuildDiagnosticPatcher.Tests.csproj must retain TargetFramework net8.0");

            // 2. Verify dotnet --version resolves within the 10.0.1xx patch band via root global.json and latestPatch blocks cross-band roll-forward
            var (sdkExit, sdkOutput) = RunDotnetProcess("--version", repoRoot);
            Assert(sdkExit == 0, $"Expected 'dotnet --version' in repo root to succeed, got exit {sdkExit}:\n{sdkOutput}");
            string resolvedSdk = sdkOutput.Trim().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
            Assert(Regex.IsMatch(resolvedSdk, @"^10\.0\.1\d{2}$"),
                $"Expected global.json to resolve a stable 10.0.1xx SDK patch version, got '{resolvedSdk}'");

            WithTempDirectory("global_json_band_block", tempDir =>
            {
                File.WriteAllText(Path.Combine(tempDir, "global.json"), @"{
  ""sdk"": {
    ""version"": ""10.0.0"",
    ""rollForward"": ""latestPatch"",
    ""allowPrerelease"": false
  }
}");
                var (blockedExit, _) = RunDotnetProcess("--version", tempDir);
                Assert(blockedExit != 0,
                    "Expected rollForward='latestPatch' to reject rolling forward across feature bands (e.g., 10.0.0xx -> 10.0.1xx or 10.0.1xx -> 10.0.2xx)");
            });

            // 3. Verify MSBuild property evaluation across all four projects (including both TFMs of CollationModifier)
            (string ProjectRelPath, string ExtraArgs)[] targetsToEvaluate =
            {
                ("CollationModifier/CollationModifier.csproj", "-p:TargetFramework=net8.0"),
                ("CollationModifier/CollationModifier.csproj", "-p:TargetFramework=net8.0-windows"),
                ("CollationModifier.Tests/CollationModifier.Tests.csproj", string.Empty),
                ("MSBuildDiagnosticPatcher/MSBuildDiagnosticPatcher.csproj", string.Empty),
                ("MSBuildDiagnosticPatcher.Tests/MSBuildDiagnosticPatcher.Tests.csproj", string.Empty)
            };

            foreach (var (projectRelPath, extraArgs) in targetsToEvaluate)
            {
                string fullProjPath = Path.Combine(repoRoot, projectRelPath.Replace('/', Path.DirectorySeparatorChar));
                string msbuildArgs = $"msbuild \"{fullProjPath}\" {extraArgs} -getProperty:LangVersion -getProperty:EffectiveAnalysisLevel -getProperty:WarningLevel -getProperty:WarningsAsErrors".Trim();
                var (evalExit, evalOutput) = RunDotnetProcess(msbuildArgs, repoRoot);
                Assert(evalExit == 0, $"Expected MSBuild property evaluation to succeed for '{projectRelPath}' ({extraArgs}), got exit {evalExit}:\n{evalOutput}");

                int jsonStart = evalOutput.IndexOf('{');
                int jsonEnd = evalOutput.LastIndexOf('}');
                Assert(jsonStart >= 0 && jsonEnd > jsonStart, $"Expected JSON output from dotnet msbuild -getProperty for '{projectRelPath}', got:\n{evalOutput}");

                using var propDoc = System.Text.Json.JsonDocument.Parse(evalOutput.Substring(jsonStart, jsonEnd - jsonStart + 1));
                var props = propDoc.RootElement.GetProperty("Properties");

                string langVersion = props.GetProperty("LangVersion").GetString() ?? string.Empty;
                string effectiveAnalysisLevel = props.GetProperty("EffectiveAnalysisLevel").GetString() ?? string.Empty;
                string warningLevel = props.GetProperty("WarningLevel").GetString() ?? string.Empty;
                string warningsAsErrors = props.GetProperty("WarningsAsErrors").GetString() ?? string.Empty;

                Assert(langVersion == "12.0", $"Expected LangVersion '12.0' for '{projectRelPath}' ({extraArgs}), got '{langVersion}'");
                Assert(effectiveAnalysisLevel == "8.0", $"Expected EffectiveAnalysisLevel '8.0' for '{projectRelPath}' ({extraArgs}), got '{effectiveAnalysisLevel}'");
                Assert(warningLevel == "8", $"Expected WarningLevel '8' for '{projectRelPath}' ({extraArgs}), got '{warningLevel}'");
                Assert(warningsAsErrors.Contains("NU1900", StringComparison.Ordinal) && warningsAsErrors.Contains("NU1905", StringComparison.Ordinal),
                    $"Expected WarningsAsErrors to contain NU1900 and NU1905 for '{projectRelPath}' ({extraArgs}), got '{warningsAsErrors}'");
            }

            // 4. Verify MSBuildDiagnosticPatcher records NU1900 and NU1905 restore errors in diagnostic-report.md and exits 1
            WithTempDirectory("nu1900_nu1905_report", tempDir =>
            {
                string logPath = Path.Combine(tempDir, "restore-audit-failure.log");
                string outDir = Path.Combine(tempDir, "build-diagnostics");
                File.WriteAllText(logPath,
                    "/app/SQLCollationChangeApp/CollationModifier/CollationModifier.csproj : error NU1900: Warning As Error: Error occurred while getting package vulnerability data: Unable to load the service index for source https://api.nuget.org/v3/index.json. [/app/SQLCollationChangeApp/SQLCollationChangeApp.sln]\n" +
                    "/app/SQLCollationChangeApp/CollationModifier/CollationModifier.csproj : error NU1905: Warning As Error: No package source provides package vulnerability data. [/app/SQLCollationChangeApp/SQLCollationChangeApp.sln]\n");

                int exitCode = InvokePatcherMain(new[] { logPath, "-o", outDir });
                Assert(exitCode == 1, $"Expected patcher exit code 1 on NU1900/NU1905 restore failure log, got {exitCode}");

                string mdReport = File.ReadAllText(Path.Combine(outDir, "diagnostic-report.md"));
                Assert(mdReport.Contains("NU1900", StringComparison.Ordinal), "Expected diagnostic-report.md to record NU1900 restore error");
                Assert(mdReport.Contains("NU1905", StringComparison.Ordinal), "Expected diagnostic-report.md to record NU1905 restore error");
            });
        }

        private static string FindWorkflowPath()
        {
            string? dir = Directory.GetCurrentDirectory();
            while (!string.IsNullOrEmpty(dir))
            {
                string candidate = Path.Combine(dir, ".github", "workflows", "post-merge-build-verification.yml");
                if (File.Exists(candidate)) return candidate;
                var parent = Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }
            dir = AppDomain.CurrentDomain.BaseDirectory;
            while (!string.IsNullOrEmpty(dir))
            {
                string candidate = Path.Combine(dir, ".github", "workflows", "post-merge-build-verification.yml");
                if (File.Exists(candidate)) return candidate;
                var parent = Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }
            throw new FileNotFoundException("post-merge-build-verification.yml could not be found.");
        }

        private static string FindLauncherScriptPath(string scriptName = "msbuild-patcher")
        {
            string? dir = Directory.GetCurrentDirectory();
            while (!string.IsNullOrEmpty(dir))
            {
                string candidate = Path.Combine(dir, "bin", scriptName);
                if (File.Exists(candidate)) return candidate;
                var parent = Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }
            dir = AppDomain.CurrentDomain.BaseDirectory;
            while (!string.IsNullOrEmpty(dir))
            {
                string candidate = Path.Combine(dir, "bin", scriptName);
                if (File.Exists(candidate)) return candidate;
                var parent = Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }
            throw new FileNotFoundException($"bin/{scriptName} could not be found.");
        }

        private static string FindLauncherCmdPath() => FindLauncherScriptPath("msbuild-patcher.cmd");

        private static void WithTempDirectory(string prefix, Action<string> testAction)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                testAction(tempDir);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
        }

        private static int RunMainWithLog(string prefix, string logFileName, string logContent)
        {
            int exitCode = 0;
            WithTempDirectory(prefix, tempDir =>
            {
                string logFile = Path.Combine(tempDir, logFileName);
                string outputDir = Path.Combine(tempDir, "out");
                File.WriteAllText(logFile, logContent);
                exitCode = InvokePatcherMain(new[] { logFile, "-o", outputDir });
            });
            return exitCode;
        }

        // 10. Lexical C# Scanning, Complex Types, Multi-Type & Build Verification Regression Tests
        static void Test_InterfaceDefinitionResolver_ExtractsMembersWithLineXmlAndBlockComments()
        {
            var resolver = new InterfaceDefinitionResolver();
            string interfaceSource = @"
namespace Sample
{
    public interface ICommentedBlobStore
    {
        /// <summary>
        /// Downloads raw payload when length > 0 for <see cref=""Task{TResult}""/>.
        /// </summary>
        // Single-line comment with fake signature: int FakeMethod() and > token
        /* Multi-line comment with { braces } and ; semicolons */
        Task<byte[]> /* inline return comment */ DownloadAsync(
            string /* param comment */ blobPath,
            string endpoint = ""https://example.com//not-a-comment/*still-string*/"",
            char separator = ';');

        /// <summary>Read-only status text > empty</summary>
        string StatusText { get; /* not set */ }
    }
}";

            var method = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "ICommentedBlobStore",
                "DownloadAsync",
                "string, string, char");

            Assert(method != null, "Expected DownloadAsync to be extracted.");
            Assert(method!.ReturnType == "Task<byte[]>", $"Expected exact ReturnType 'Task<byte[]>', got '{method.ReturnType}'");
            Assert(!method.ReturnType.Contains("summary") && !method.ReturnType.Contains("/"),
                $"Comments leaked into ReturnType: '{method.ReturnType}'");
            Assert(method.ParameterList.Contains("\"https://example.com//not-a-comment/*still-string*/\""),
                $"Expected URL literal in default value to be preserved, got: '{method.ParameterList}'");
            Assert(method.ParameterList.Contains("char separator = ';'"),
                $"Expected char literal ';' in default value to be preserved, got: '{method.ParameterList}'");

            var prop = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "ICommentedBlobStore",
                "StatusText",
                "");

            Assert(prop != null && prop.IsProperty, "Expected StatusText property to be extracted.");
            Assert(prop!.ReturnType == "string", $"Expected ReturnType 'string', got '{prop.ReturnType}'");
            Assert(prop.HasGetter && !prop.HasSetter, "Block comment '/* not set */' must not set HasSetter = true.");
        }

        static void Test_InterfaceDefinitionResolver_ExtractsArrayAndGenericArrayReturnAndParamTypes()
        {
            var resolver = new InterfaceDefinitionResolver();
            string interfaceSource = @"
public interface IBufferRepository<T>
{
    /// <summary>Fetches all items as T[].</summary>
    T[] GetAllItems(string partitionKey);

    Task<byte[]> ReadChunkAsync(byte[] header, int[][] matrix);
}";

            var genericArr = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IBufferRepository<T>",
                "GetAllItems",
                "string");

            Assert(genericArr != null, "Expected GetAllItems to be resolved.");
            Assert(genericArr!.ReturnType == "T[]", $"Expected ReturnType 'T[]', got '{genericArr.ReturnType}'");

            var closedGenericArr = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IBufferRepository<string>",
                "GetAllItems",
                "string");

            Assert(closedGenericArr != null, "Expected closed generic GetAllItems to be resolved.");
            Assert(closedGenericArr!.ReturnType == "string[]", $"Expected ReturnType 'string[]', got '{closedGenericArr.ReturnType}'");

            var byteChunk = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IBufferRepository<T>",
                "ReadChunkAsync",
                "byte[], int[][]");

            Assert(byteChunk != null, "Expected ReadChunkAsync to be resolved.");
            Assert(byteChunk!.ReturnType == "Task<byte[]>", $"Expected ReturnType 'Task<byte[]>', got '{byteChunk.ReturnType}'");
            Assert(byteChunk.ParameterList == "byte[] header, int[][] matrix",
                $"Expected array parameters preserved, got '{byteChunk.ParameterList}'");
        }

        static void Test_InterfaceDefinitionResolver_ExtractsTupleReturnTypesPropertiesAndOverloads()
        {
            var resolver = new InterfaceDefinitionResolver();
            string interfaceSource = @"
public interface IPagedQueryService
{
    (string[] Items, int TotalCount) ExecutePage(string query);
    Task<(byte[] Payload, (int Min, int Max) Range)> ExecutePage(string query, (int Offset, int Limit) page);
    (int Width, int Height) Dimensions { get; set; }
}";

            // Match first overload (1 param)
            var singleParam = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IPagedQueryService",
                "ExecutePage",
                "string");

            Assert(singleParam != null, "Expected 1-param ExecutePage overload.");
            Assert(singleParam!.ReturnType == "(string[] Items, int TotalCount)",
                $"Expected tuple return type '(string[] Items, int TotalCount)', got '{singleParam.ReturnType}'");

            // Match second overload where CS0535 formats tuple parameter without element names: (int, int)
            var tupleParamOverload = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IPagedQueryService",
                "ExecutePage",
                "string, (int, int)");

            Assert(tupleParamOverload != null, "Expected 2-param ExecutePage tuple overload.");
            Assert(tupleParamOverload!.ReturnType == "Task<(byte[] Payload, (int Min, int Max) Range)>",
                $"Expected nested tuple Task return type, got '{tupleParamOverload.ReturnType}'");
            Assert(tupleParamOverload.ParameterList == "string query, (int Offset, int Limit) page",
                $"Expected tuple parameter list preserved, got '{tupleParamOverload.ParameterList}'");

            var tupleProp = resolver.ExtractMemberFromInterfaceSource(
                interfaceSource,
                "IPagedQueryService",
                "Dimensions",
                "");

            Assert(tupleProp != null && tupleProp.IsProperty, "Expected Dimensions tuple property.");
            Assert(tupleProp!.ReturnType == "(int Width, int Height)",
                $"Expected '(int Width, int Height)', got '{tupleProp.ReturnType}'");
            Assert(tupleProp.HasGetter && tupleProp.HasSetter, "Expected getter and setter on Dimensions.");
        }

        static void Test_InterfaceDefinitionResolver_ResolvesInterfaceDeclaredInSameContextFile()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"same_file_iface_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string combinedFile = Path.Combine(tempDir, "CombinedModule.cs");
                File.WriteAllText(combinedFile, @"
namespace DemoModule
{
    public interface IInlineCodec
    {
        /// <summary>Encodes payload.</summary>
        (byte[] Data, int Checksum) Encode(string text);
    }

    public sealed class InlineCodec : IInlineCodec
    {
    }
}");

                var resolver = new InterfaceDefinitionResolver();
                var member = resolver.ResolveInterfaceMember(
                    "DemoModule.IInlineCodec",
                    "Encode",
                    "string",
                    combinedFile,
                    tempDir);

                Assert(member != null, "Expected interface in same context file to be resolved.");
                Assert(member!.ReturnType == "(byte[] Data, int Checksum)",
                    $"Expected tuple return type from same-file interface, got '{member.ReturnType}'");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_PatchGenerator_OmitsVirtualForSealedClassesAndStructs_KeepsVirtualForUnsealed()
        {
            var generator = new PatchGenerator();
            var methodMember = new InterfaceMemberInfo
            {
                MemberName = "Run",
                ReturnType = "int",
                ParameterList = "string task"
            };
            var propMember = new InterfaceMemberInfo
            {
                MemberName = "Name",
                ReturnType = "string",
                IsProperty = true,
                HasGetter = true,
                HasSetter = true
            };

            string multiScopeSource = @"
public sealed class SealedService : IWorker
{
}

public struct ValueWorker : IWorker
{
}

public readonly record struct RecordStructWorker(int Id) : IWorker
{
}

public class OpenService : IWorker
{
}

public sealed class OuterContainer
{
    public class OpenInner : IWorker
    {
    }

    private sealed class SealedInner : IWorker
    {
    }
}";

            string sealedMethodStub = generator.GenerateMemberStub(methodMember, multiScopeSource, "SealedService");
            Assert(sealedMethodStub.Contains("public int Run(string task)") && !sealedMethodStub.Contains("virtual"),
                $"Sealed class method must omit virtual, got:\n{sealedMethodStub}");

            string sealedPropStub = generator.GenerateMemberStub(propMember, multiScopeSource, "SealedService");
            Assert(sealedPropStub.Contains("public string Name") && !sealedPropStub.Contains("virtual"),
                $"Sealed class property must omit virtual, got:\n{sealedPropStub}");

            string structStub = generator.GenerateMemberStub(methodMember, multiScopeSource, "ValueWorker");
            Assert(structStub.Contains("public int Run(string task)") && !structStub.Contains("virtual"),
                $"Struct stub must omit virtual, got:\n{structStub}");

            string recordStructStub = generator.GenerateMemberStub(methodMember, multiScopeSource, "RecordStructWorker");
            Assert(recordStructStub.Contains("public int Run(string task)") && !recordStructStub.Contains("virtual"),
                $"Record struct stub must omit virtual, got:\n{recordStructStub}");

            string openStub = generator.GenerateMemberStub(methodMember, multiScopeSource, "OpenService");
            Assert(openStub.Contains("public virtual int Run(string task)"),
                $"Unsealed class stub must retain public virtual, got:\n{openStub}");

            string openInnerStub = generator.GenerateMemberStub(methodMember, multiScopeSource, "OuterContainer.OpenInner");
            Assert(openInnerStub.Contains("public virtual int Run(string task)"),
                $"Unsealed inner class inside sealed outer class must retain public virtual, got:\n{openInnerStub}");

            string sealedInnerStub = generator.GenerateMemberStub(methodMember, multiScopeSource, "OuterContainer.SealedInner");
            Assert(sealedInnerStub.Contains("public int Run(string task)") && !sealedInnerStub.Contains("virtual"),
                $"Sealed inner class must omit virtual, got:\n{sealedInnerStub}");
        }

        static void Test_PatchGenerator_FindClassInsertionPoint_WalksNestedScopesAndIgnoresLiteralBraces()
        {
            string trickySource = @"
namespace ComplexScopes
{
    public class UnrelatedFirst
    {
        public class TargetInner
        {
            // Wrong TargetInner inside UnrelatedFirst
        }
    }

    public partial class OuterHost
    {
        // Unbalanced comment braces: } } }
        /* Block comment with } } { } */
        private readonly char _closeChar = '}';
        private readonly string _regular = ""unbalanced } } \"" } braces"";
        private readonly string _verbatim = @""quote """" and } } } braces"";
        private readonly string _interp = $""escaped {{ and }} plus {GetTag(""}"")} and }"";
        private readonly string _raw = """"""
            {
                ""unbalanced_closing"": ""} } } }""
            }
            """""";

        private static string GetTag(string s) => s;

        public sealed record TargetInner : ITargetService
        {
            public string Template => """"""
                closing braces inside target: } } }
                """""";
            // MarkerInsideOuterHostTargetInner
        }

        public void TrailingOuterMethod()
        {
        }
    }
}";

            int insertPos = PatchGenerator.FindClassInsertionPoint(trickySource, "ComplexScopes.OuterHost.TargetInner");
            Assert(insertPos > 0, "Expected valid insertion point for nested ComplexScopes.OuterHost.TargetInner.");

            string updated = trickySource.Insert(insertPos, "\n            public void InjectedStub() { }\n");
            int markerIdx = updated.IndexOf("// MarkerInsideOuterHostTargetInner", StringComparison.Ordinal);
            int stubIdx = updated.IndexOf("public void InjectedStub()", StringComparison.Ordinal);
            int trailingMethodIdx = updated.IndexOf("public void TrailingOuterMethod()", StringComparison.Ordinal);

            Assert(markerIdx > 0 && stubIdx > markerIdx && stubIdx < trailingMethodIdx,
                $"Stub must be inserted after TargetInner's body content and before TrailingOuterMethod (marker={markerIdx}, stub={stubIdx}, trailing={trailingMethodIdx}).");
        }

        static void Test_PatchGenerator_MultiClassFile_GroupsByTypeWithUniquePatchNamesAndAppliesCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"multi_class_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string multiFile = Path.Combine(tempDir, "MultiHandlers.cs");
                File.WriteAllText(multiFile, @"
public interface ISharedHandler
{
    string Handle(string input);
}

public class FirstHandler : ISharedHandler
{
}

public sealed class SecondHandler : ISharedHandler
{
}
");

                var diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = multiFile,
                        LineNumber = 7,
                        ColumnNumber = 14,
                        Message = "'FirstHandler' does not implement interface member 'ISharedHandler.Handle(string)'"
                    },
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = multiFile,
                        LineNumber = 11,
                        ColumnNumber = 21,
                        Message = "'SecondHandler' does not implement interface member 'ISharedHandler.Handle(string)'"
                    }
                };

                var generator = new PatchGenerator(new InterfaceDefinitionResolver());
                var patches = generator.GeneratePatches(diagnostics, tempDir);

                Assert(patches.Count == 2, $"Expected 2 patches (one per class), got {patches.Count}");
                Assert(patches[0].PatchFileName != patches[1].PatchFileName,
                    $"Expected unique PatchFileName per class, got '{patches[0].PatchFileName}' and '{patches[1].PatchFileName}'");

                var firstPatch = patches.First(p => p.TargetTypeName == "FirstHandler");
                var secondPatch = patches.First(p => p.TargetTypeName == "SecondHandler");

                Assert(firstPatch.GeneratedCode.Contains("public virtual string Handle(string input)"),
                    "FirstHandler (unsealed) should receive public virtual stub.");
                Assert(secondPatch.GeneratedCode.Contains("public string Handle(string input)") &&
                       !secondPatch.GeneratedCode.Contains("virtual"),
                    "SecondHandler (sealed) should receive non-virtual public stub.");

                var applicator = new PatchApplicator(tempDir);
                Assert(applicator.ApplyPatch(firstPatch, requireConfirmation: false), "Expected firstPatch to apply.");
                Assert(applicator.ApplyPatch(secondPatch, requireConfirmation: false), "Expected secondPatch to apply.");

                string finalSource = File.ReadAllText(multiFile);
                int occurrences = finalSource.Split(new[] { "Handle(string input)" }, StringSplitOptions.None).Length - 1;
                Assert(occurrences == 3, $"Expected 3 occurrences of Handle(string input) (1 interface + 2 classes), found {occurrences}:\n{finalSource}");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_Program_Main_ApplyWithEnclosingCsproj_VerifiesBuildAndSucceedsForValidComplexPatches()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"verify_ok_proj_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string csprojPath = Path.Combine(tempDir, "SampleLib.csproj");
                File.WriteAllText(csprojPath, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
");

                string sourceFile = Path.Combine(tempDir, "ContractsAndImpls.cs");
                File.WriteAllText(sourceFile, @"using System.Threading;
using System.Threading.Tasks;

namespace SampleLib;

public interface IPayloadStore<T>
{
    /// <summary>Loads raw bytes when size > 0.</summary>
    Task<byte[]> LoadRawAsync(string id, CancellationToken cancellationToken = default);

    // Returns tuple with array and count
    (T[] Items, int Total) Query((int Offset, int Limit) page);
}

public class HostContainer
{
    private readonly string _braces = """"""
        { ""ignore"": ""} } }"" }
        """""";

    public sealed class MemoryPayloadStore : IPayloadStore<string>
    {
    }
}
");

                // Capture genuine MSBuild CS0535 log output from dotnet build
                var applicator = new PatchApplicator(tempDir);
                bool preBuildOk = applicator.VerifyProjectBuild(csprojPath, out string buildLog);
                Assert(!preBuildOk, "Expected initial unpatched project build to fail with CS0535.");

                string logFile = Path.Combine(tempDir, "msbuild.log");
                File.WriteAllText(logFile, buildLog);
                string outputDir = Path.Combine(tempDir, "diagnostics-out");

                int exitCode = MSBuildDiagnosticPatcher.Program.Main(
                    new[] { logFile, "-o", outputDir, "-p", tempDir, "-a", "-y" });

                Assert(exitCode == 0, $"Expected exit code 0 after verified compilation of valid stubs, got {exitCode}.\nLog:\n{buildLog}");

                bool postBuildOk = applicator.VerifyProjectBuild(csprojPath, out string postBuildLog);
                Assert(postBuildOk, $"Expected patched project to compile cleanly:\n{postBuildLog}");

                string jsonReport = File.ReadAllText(Path.Combine(outputDir, "diagnostic-report.json"));
                Assert(jsonReport.Contains("\"IsApplied\": true"), "Expected IsApplied: true in diagnostic-report.json");
                Assert(jsonReport.Contains("\"UnresolvedErrorCount\": 0"), "Expected UnresolvedErrorCount: 0 in diagnostic-report.json");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_Program_Main_ApplyWithEnclosingCsproj_RollsBackUncompilableFallbackPatchAndReturnsOne()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"verify_rollback_proj_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string csprojPath = Path.Combine(tempDir, "RollbackLib.csproj");
                File.WriteAllText(csprojPath, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
");

                // Implements external BCL interface IDataRecord (no IDataRecord.cs on disk) with missing non-void GetInt32(int),
                // so FallbackMemberInfo generates 'void GetInt32(int param1)' which fails CS0738 compilation.
                string sourceFile = Path.Combine(tempDir, "MockRecordHolder.cs");
                string originalSource = @"using System;
using System.Data;

namespace RollbackLib
{
    public class OuterTestRunner
    {
        private sealed class PartialDataRecord : IDataRecord
        {
            public int FieldCount => 0;
            public object this[int i] => throw new NotImplementedException();
            public object this[string name] => throw new NotImplementedException();
            public bool GetBoolean(int i) => throw new NotImplementedException();
            public byte GetByte(int i) => throw new NotImplementedException();
            public long GetBytes(int i, long fieldOffset, byte[]? buffer, int bufferoffset, int length) => throw new NotImplementedException();
            public char GetChar(int i) => throw new NotImplementedException();
            public long GetChars(int i, long fieldoffset, char[]? buffer, int bufferoffset, int length) => throw new NotImplementedException();
            public IDataReader GetData(int i) => throw new NotImplementedException();
            public string GetDataTypeName(int i) => throw new NotImplementedException();
            public DateTime GetDateTime(int i) => throw new NotImplementedException();
            public decimal GetDecimal(int i) => throw new NotImplementedException();
            public double GetDouble(int i) => throw new NotImplementedException();
            public Type GetFieldType(int i) => throw new NotImplementedException();
            public float GetFloat(int i) => throw new NotImplementedException();
            public Guid GetGuid(int i) => throw new NotImplementedException();
            public short GetInt16(int i) => throw new NotImplementedException();
            public long GetInt64(int i) => throw new NotImplementedException();
            public string GetName(int i) => throw new NotImplementedException();
            public int GetOrdinal(string name) => throw new NotImplementedException();
            public string GetString(int i) => throw new NotImplementedException();
            public object GetValue(int i) => throw new NotImplementedException();
            public int GetValues(object[] values) => throw new NotImplementedException();
            public bool IsDBNull(int i) => throw new NotImplementedException();
        }
    }
}
";
                File.WriteAllText(sourceFile, originalSource);

                var applicator = new PatchApplicator(tempDir);
                bool preBuildOk = applicator.VerifyProjectBuild(csprojPath, out string buildLog);
                Assert(!preBuildOk, "Expected initial build to fail with CS0535 for missing GetInt32(int).");

                string logFile = Path.Combine(tempDir, "rollback_msbuild.log");
                File.WriteAllText(logFile, buildLog);
                string outputDir = Path.Combine(tempDir, "rollback-out");

                int exitCode = MSBuildDiagnosticPatcher.Program.Main(
                    new[] { logFile, "-o", outputDir, "-p", tempDir, "-a", "-y" });

                Assert(exitCode == 1, $"Expected Program.Main to return exit code 1 after failed compilation rollback, got {exitCode}");

                string diskSourceAfterRollback = File.ReadAllText(sourceFile);
                Assert(diskSourceAfterRollback == originalSource,
                    "Expected target source file to be restored byte-for-byte to original contents on compilation failure.");

                string jsonReport = File.ReadAllText(Path.Combine(outputDir, "diagnostic-report.json"));
                Assert(jsonReport.Contains("\"IsApplied\": false"), "Expected IsApplied: false in diagnostic-report.json after rollback.");
                Assert(!jsonReport.Contains("\"UnresolvedErrorCount\": 0"), "Expected non-zero UnresolvedErrorCount after rollback.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_Program_Main_ApplyVerifiedAndRolledBack_UpdatesMarkdownAndPrintsPostApplyConsoleSummary()
        {
            // 1. Verified --apply scenario (also verifies stale .patch cleanup in outputDir)
            WithTempDirectory("apply_verified_output", tempDir =>
            {
                string csprojPath = Path.Combine(tempDir, "VerifiedApp.csproj");
                File.WriteAllText(csprojPath, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
");

                string sourceFile = Path.Combine(tempDir, "StoreImpl.cs");
                File.WriteAllText(sourceFile, @"namespace VerifiedApp;

public interface IKeyStore
{
    string Get(string key);
    void Set(string key, string value);
}

public sealed class MemoryKeyStore : IKeyStore
{
}
");

                var applicator = new PatchApplicator();
                Assert(!applicator.VerifyProjectBuild(csprojPath, out string buildLog), "Expected unpatched project build to fail with CS0535.");

                string outputDir = Path.Combine(tempDir, "build-diagnostics");
                Directory.CreateDirectory(outputDir);
                string logFile = Path.Combine(outputDir, "build-and-test.log");
                File.WriteAllText(logFile, buildLog);

                string stalePatch = Path.Combine(outputDir, "StoreImpl.LegacyType.patch");
                File.WriteAllText(stalePatch, "stale patch content");

                int exitCode = InvokePatcherMain(
                    new[] { logFile, "-o", outputDir, "-p", tempDir, "-a", "-y" },
                    out string stdout,
                    out _);

                Assert(exitCode == 0, $"Expected exit code 0 after verified --apply, got {exitCode}.\nStdout:\n{stdout}");

                string[] summarySplits = stdout.Split(new[] { "MSBuild Log Diagnostic & Patch Generator Report" }, StringSplitOptions.None);
                Assert(summarySplits.Length == 3,
                    $"Expected 2 console summary banners (initial + post-apply), got {summarySplits.Length - 1}:\n{stdout}");

                string initialBanner = summarySplits[1];
                string postApplyBanner = summarySplits[2];

                Assert(initialBanner.Contains("Compiler Errors:  2") &&
                       initialBanner.Contains("Unresolved Errors:2") &&
                       initialBanner.Contains("Patches Created:  1") &&
                       initialBanner.Contains("Patches Applied:  0") &&
                       initialBanner.Contains("(Status: Not Applied, Resolved Errors: 2)"),
                    $"Expected initial banner to report unapplied candidate status:\n{initialBanner}");

                Assert(postApplyBanner.Contains("Compiler Errors:  2") &&
                       postApplyBanner.Contains("Unresolved Errors:0") &&
                       postApplyBanner.Contains("Patches Created:  1") &&
                       postApplyBanner.Contains("Patches Applied:  1") &&
                       postApplyBanner.Contains("(Status: Applied, Resolved Errors: 2)"),
                    $"Expected post-apply banner to report verified Applied status and 0 unresolved errors:\n{postApplyBanner}");

                string mdReport = File.ReadAllText(Path.Combine(outputDir, "diagnostic-report.md"));
                Assert(mdReport.Contains("- **Roslyn Errors**: `2`"), $"Expected Roslyn Errors 2 in Markdown:\n{mdReport}");
                Assert(mdReport.Contains("- **Unresolved Errors**: `0`"), $"Expected Unresolved Errors 0 in Markdown:\n{mdReport}");
                Assert(mdReport.Contains("- **Candidate Patches**: `1`"), $"Expected Candidate Patches 1 in Markdown:\n{mdReport}");
                Assert(mdReport.Contains("- **Applied Patches**: `1`"), $"Expected Applied Patches 1 in Markdown:\n{mdReport}");
                Assert(mdReport.Contains("- **Status**: `Applied`"), $"Expected Status Applied in Markdown:\n{mdReport}");
                Assert(mdReport.Contains("- **Resolved Errors**: `2`"), $"Expected Resolved Errors 2 in Markdown:\n{mdReport}");

                Assert(!File.Exists(stalePatch), "Expected stale StoreImpl.LegacyType.patch to be purged.");
                Assert(File.Exists(Path.Combine(outputDir, "StoreImpl.patch")), "Expected StoreImpl.patch to exist.");
                Assert(File.Exists(logFile), "Expected build-and-test.log in outputDir to remain intact.");
            });

            // 2. Rolled-back --apply scenario
            WithTempDirectory("apply_rollback_output", tempDir =>
            {
                string csprojPath = Path.Combine(tempDir, "RollbackOutLib.csproj");
                File.WriteAllText(csprojPath, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
");

                string sourceFile = Path.Combine(tempDir, "BrokenRecord.cs");
                File.WriteAllText(sourceFile, @"using System;
using System.Data;

namespace RollbackOutLib;

public sealed class BrokenRecord : IDataRecord
{
    public int FieldCount => 0;
    public object this[int i] => throw new NotImplementedException();
    public object this[string name] => throw new NotImplementedException();
    public bool GetBoolean(int i) => throw new NotImplementedException();
    public byte GetByte(int i) => throw new NotImplementedException();
    public long GetBytes(int i, long fieldOffset, byte[]? buffer, int bufferoffset, int length) => throw new NotImplementedException();
    public char GetChar(int i) => throw new NotImplementedException();
    public long GetChars(int i, long fieldoffset, char[]? buffer, int bufferoffset, int length) => throw new NotImplementedException();
    public IDataReader GetData(int i) => throw new NotImplementedException();
    public string GetDataTypeName(int i) => throw new NotImplementedException();
    public DateTime GetDateTime(int i) => throw new NotImplementedException();
    public decimal GetDecimal(int i) => throw new NotImplementedException();
    public double GetDouble(int i) => throw new NotImplementedException();
    public Type GetFieldType(int i) => throw new NotImplementedException();
    public float GetFloat(int i) => throw new NotImplementedException();
    public Guid GetGuid(int i) => throw new NotImplementedException();
    public short GetInt16(int i) => throw new NotImplementedException();
    public long GetInt64(int i) => throw new NotImplementedException();
    public string GetName(int i) => throw new NotImplementedException();
    public int GetOrdinal(string name) => throw new NotImplementedException();
    public string GetString(int i) => throw new NotImplementedException();
    public object GetValue(int i) => throw new NotImplementedException();
    public int GetValues(object[] values) => throw new NotImplementedException();
    public bool IsDBNull(int i) => throw new NotImplementedException();
}
");

                var applicator = new PatchApplicator();
                Assert(!applicator.VerifyProjectBuild(csprojPath, out string buildLog), "Expected initial build to fail with CS0535.");

                string outputDir = Path.Combine(tempDir, "rollback-diagnostics");
                string logFile = Path.Combine(tempDir, "rollback.log");
                File.WriteAllText(logFile, buildLog);

                int exitCode = InvokePatcherMain(
                    new[] { logFile, "-o", outputDir, "-p", tempDir, "-a", "-y" },
                    out string stdout,
                    out _);

                Assert(exitCode == 1, $"Expected exit code 1 after rolled-back --apply, got {exitCode}.\nStdout:\n{stdout}");

                int rollbackMsgIdx = stdout.IndexOf("Rolling back applied patches...", StringComparison.Ordinal);
                int lastBannerIdx = stdout.LastIndexOf("MSBuild Log Diagnostic & Patch Generator Report", StringComparison.Ordinal);
                Assert(rollbackMsgIdx > 0 && lastBannerIdx > rollbackMsgIdx,
                    $"Expected post-apply console summary to be printed after rollback:\n{stdout}");

                string postRollbackBanner = stdout.Substring(lastBannerIdx);
                Assert(postRollbackBanner.Contains("Compiler Errors:  1") &&
                       postRollbackBanner.Contains("Unresolved Errors:1") &&
                       postRollbackBanner.Contains("Patches Created:  1") &&
                       postRollbackBanner.Contains("Patches Applied:  0") &&
                       postRollbackBanner.Contains("(Status: Not Applied, Resolved Errors: 1)"),
                    $"Expected post-rollback banner to report 0 applied patches, 1 unresolved error, and Not Applied status:\n{postRollbackBanner}");

                string mdReport = File.ReadAllText(Path.Combine(outputDir, "diagnostic-report.md"));
                Assert(mdReport.Contains("- **Roslyn Errors**: `1`"), $"Expected Roslyn Errors 1 in rolled-back Markdown:\n{mdReport}");
                Assert(mdReport.Contains("- **Unresolved Errors**: `1`"), $"Expected Unresolved Errors 1 in rolled-back Markdown:\n{mdReport}");
                Assert(mdReport.Contains("- **Candidate Patches**: `1`"), $"Expected Candidate Patches 1 in rolled-back Markdown:\n{mdReport}");
                Assert(mdReport.Contains("- **Applied Patches**: `0`"), $"Expected Applied Patches 0 in rolled-back Markdown:\n{mdReport}");
                Assert(mdReport.Contains("- **Status**: `Not Applied`"), $"Expected Status Not Applied in rolled-back Markdown:\n{mdReport}");
                Assert(mdReport.Contains("- **Resolved Errors**: `1`"), $"Expected Resolved Errors 1 in rolled-back Markdown:\n{mdReport}");
            });
        }

        static void Test_PatchApplicator_FindEnclosingProject_CachesDirectoryLookupsOncePerRun()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"enclosing_cache_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string projRoot = Path.Combine(tempDir, "SampleProject");
                string servicesDir = Path.Combine(projRoot, "Services");
                string nestedDir = Path.Combine(servicesDir, "Nested");
                string modelsDir = Path.Combine(projRoot, "Models");
                Directory.CreateDirectory(nestedDir);
                Directory.CreateDirectory(modelsDir);

                string csprojPath = Path.Combine(projRoot, "SampleProject.csproj");
                File.WriteAllText(csprojPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");

                string fileNested1 = Path.Combine(nestedDir, "FirstService.cs");
                string fileNested2 = Path.Combine(nestedDir, "SecondService.cs");
                string fileServices = Path.Combine(servicesDir, "RootService.cs");
                string fileModels = Path.Combine(modelsDir, "RecordModel.cs");
                File.WriteAllText(fileNested1, "class FirstService {}");
                File.WriteAllText(fileNested2, "class SecondService {}");
                File.WriteAllText(fileServices, "class RootService {}");
                File.WriteAllText(fileModels, "class RecordModel {}");

                string orphanRoot = Path.Combine(tempDir, "OrphanFolder");
                string orphanNested = Path.Combine(orphanRoot, "Child");
                Directory.CreateDirectory(orphanNested);
                string orphanFile1 = Path.Combine(orphanNested, "Orphan1.cs");
                string orphanFile2 = Path.Combine(orphanRoot, "Orphan2.cs");
                File.WriteAllText(orphanFile1, "class Orphan1 {}");
                File.WriteAllText(orphanFile2, "class Orphan2 {}");

                var applicator = new PatchApplicator(tempDir);

                // 1. First lookup walks Nested -> Services -> SampleProject (3 directory scans) and backfills all 3
                string? resolved1 = applicator.ResolveEnclosingProject(fileNested1);
                Assert(resolved1 != null && Path.GetFullPath(resolved1) == Path.GetFullPath(csprojPath),
                    $"Expected '{csprojPath}', got '{resolved1}'");
                Assert(applicator.DirectoryScanCount == 3,
                    $"Expected 3 directory scans on initial deep walk, got {applicator.DirectoryScanCount}");

                // 2. Sibling file in Nested hits cache immediately (0 new scans)
                string? resolved2 = applicator.ResolveEnclosingProject(fileNested2);
                Assert(resolved2 != null && Path.GetFullPath(resolved2) == Path.GetFullPath(csprojPath),
                    "Expected sibling lookup to return cached csproj.");
                Assert(applicator.DirectoryScanCount == 3,
                    $"Expected 0 additional scans for sibling file, got total {applicator.DirectoryScanCount}");

                // 3. Parent directory Services was backfilled during walk #1 (0 new scans)
                string? resolved3 = applicator.ResolveEnclosingProject(fileServices);
                Assert(resolved3 != null && Path.GetFullPath(resolved3) == Path.GetFullPath(csprojPath),
                    "Expected backfilled parent directory lookup to return cached csproj.");
                Assert(applicator.DirectoryScanCount == 3,
                    $"Expected 0 additional scans for backfilled parent directory, got total {applicator.DirectoryScanCount}");

                // 4. Models directory scans Models once (1 scan) and hits cached SampleProject without re-scanning SampleProject
                string? resolved4 = applicator.ResolveEnclosingProject(fileModels);
                Assert(resolved4 != null && Path.GetFullPath(resolved4) == Path.GetFullPath(csprojPath),
                    "Expected sibling subdirectory lookup to resolve csproj via cached root.");
                Assert(applicator.DirectoryScanCount == 4,
                    $"Expected exactly 1 new scan for Models directory (total 4), got {applicator.DirectoryScanCount}");

                // 5. Negative lookup caches null across OrphanFolder/Child -> OrphanFolder -> tempDir (3 scans), so Orphan2 hits cache with 0 new scans
                string? orphanResolved1 = applicator.ResolveEnclosingProject(orphanFile1);
                Assert(orphanResolved1 == null, $"Expected null for file without enclosing csproj, got '{orphanResolved1}'");
                int scansAfterOrphan1 = applicator.DirectoryScanCount;
                Assert(scansAfterOrphan1 == 7, $"Expected 3 scans for orphan walk (total 7), got {scansAfterOrphan1}");

                string? orphanResolved2 = applicator.ResolveEnclosingProject(orphanFile2);
                Assert(orphanResolved2 == null, "Expected cached null for parent orphan directory.");
                Assert(applicator.DirectoryScanCount == scansAfterOrphan1,
                    $"Expected 0 additional scans for cached negative lookup, got {applicator.DirectoryScanCount}");

                // 6. Verify explicit dictionary overload also scans each directory at most once
                var scannedDirs = new List<string>();
                var explicitCache = new Dictionary<string, string?>(ProjectBuildGraph.PathComparer);
                PatchApplicator.FindEnclosingProject(fileNested1, explicitCache, dir =>
                {
                    scannedDirs.Add(Path.GetFullPath(dir));
                    return Directory.GetFiles(dir, "*.csproj");
                }, tempDir);
                PatchApplicator.FindEnclosingProject(fileModels, explicitCache, dir =>
                {
                    scannedDirs.Add(Path.GetFullPath(dir));
                    return Directory.GetFiles(dir, "*.csproj");
                }, tempDir);
                Assert(scannedDirs.Count == 4 && scannedDirs.Distinct(ProjectBuildGraph.PathComparer).Count() == 4,
                    $"Expected each visited directory to be scanned exactly once, got [{string.Join(", ", scannedDirs)}]");

                applicator.ClearDirectoryCache();
                Assert(applicator.DirectoryScanCount == 0, "Expected ClearDirectoryCache to reset scan count to 0.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        // 10. Path Confinement & Identifier Security Tests
        private static bool TryCreateSymlink(string linkPath, string targetPath, bool isDirectory)
        {
            try
            {
                if (isDirectory)
                {
                    Directory.CreateSymbolicLink(linkPath, targetPath);
                }
                else
                {
                    File.CreateSymbolicLink(linkPath, targetPath);
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException)
            {
                // On unprivileged Windows without Developer Mode, symlink creation may fail
                return false;
            }
        }

        static void Test_PathBoundary_SiblingPrefixCaseSensitivityAndDefaultRoot()
        {
            string baseTemp = Path.Combine(Path.GetTempPath(), $"pb_sibling_{Guid.NewGuid():N}");
            string repoDir = Path.Combine(baseTemp, "repo");
            string siblingDir = Path.Combine(baseTemp, "repo-outside");
            Directory.CreateDirectory(repoDir);
            Directory.CreateDirectory(siblingDir);

            string originalCwd = Directory.GetCurrentDirectory();
            try
            {
                string insideFile = Path.Combine(repoDir, "Inside.cs");
                string siblingFile = Path.Combine(siblingDir, "Secret.cs");
                File.WriteAllText(insideFile, "public class Inside { }");
                File.WriteAllText(siblingFile, "public class Secret { }");

                var pbType = typeof(PatchGenerator).Assembly.GetType("MSBuildDiagnosticPatcher.Patcher.PathBoundary", throwOnError: true)!;
                var normMethod = pbType.GetMethod("TryNormalizeProjectRoot", new[] { typeof(string), typeof(string).MakeByRefType() })!;
                var resolveMethod = pbType.GetMethod("TryResolveConfinedPath", new[] { typeof(string), typeof(string), typeof(string).MakeByRefType() })!;

                object?[] normArgs = new object?[] { repoDir, null };
                bool normOk = (bool)normMethod.Invoke(null, normArgs)!;
                string canonicalRepo = (string)normArgs[1]!;
                Assert(normOk && !string.IsNullOrEmpty(canonicalRepo), "Expected TryNormalizeProjectRoot to succeed.");

                // 1. In-root path succeeds
                object?[] insideArgs = new object?[] { insideFile, canonicalRepo, null };
                Assert((bool)resolveMethod.Invoke(null, insideArgs)!, "Expected file inside repo to be accepted.");

                // 2. Sibling prefix directory (/work/repo-outside vs /work/repo) is strictly rejected
                object?[] siblingArgs = new object?[] { siblingFile, canonicalRepo, null };
                Assert(!(bool)resolveMethod.Invoke(null, siblingArgs)!, "Expected sibling directory /repo-outside to be rejected.");

                // 3. Relative traversal into sibling directory is strictly rejected
                object?[] relSiblingArgs = new object?[] { Path.Combine("..", "repo-outside", "Secret.cs"), canonicalRepo, null };
                Assert(!(bool)resolveMethod.Invoke(null, relSiblingArgs)!, "Expected ../repo-outside/Secret.cs to be rejected.");

                // 4. Platform-appropriate case comparison: Ordinal on Linux/macOS, OrdinalIgnoreCase on Windows
                string upperRootVariant = Path.Combine(Path.GetDirectoryName(canonicalRepo)!, "REPO", "Inside.cs");
                object?[] caseArgs = new object?[] { upperRootVariant, canonicalRepo, null };
                bool caseMatched = (bool)resolveMethod.Invoke(null, caseArgs)!;
                if (OperatingSystem.IsWindows())
                {
                    Assert(caseMatched, "Expected OrdinalIgnoreCase match on Windows.");
                }
                else
                {
                    Assert(!caseMatched, "Expected Ordinal comparison to reject mismatched case root on Linux/macOS.");
                }

                // 5. Default projectRoot (null) resolves to canonical Directory.GetCurrentDirectory()
                Directory.SetCurrentDirectory(repoDir);
                object?[] defaultRootArgs = new object?[] { null, null };
                Assert((bool)normMethod.Invoke(null, defaultRootArgs)!, "Expected null projectRoot to normalize to CWD.");
                Assert((string)defaultRootArgs[1]! == canonicalRepo,
                    $"Expected default root '{defaultRootArgs[1]}' to equal canonical CWD '{canonicalRepo}'.");
            }
            finally
            {
                Directory.SetCurrentDirectory(originalCwd);
                if (Directory.Exists(baseTemp)) Directory.Delete(baseTemp, true);
            }
        }

        static void Test_PathBoundary_RejectsUncAndDrivePaths_WhenProjectRootIsLocal()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"pb_unc_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            try
            {
                var pbType = typeof(PatchGenerator).Assembly.GetType("MSBuildDiagnosticPatcher.Patcher.PathBoundary", throwOnError: true)!;
                var normMethod = pbType.GetMethod("TryNormalizeProjectRoot", new[] { typeof(string), typeof(string).MakeByRefType() })!;
                var resolveMethod = pbType.GetMethod("TryResolveConfinedPath", new[] { typeof(string), typeof(string), typeof(string).MakeByRefType() })!;

                object?[] normArgs = new object?[] { tempDir, null };
                Assert((bool)normMethod.Invoke(null, normArgs)!, "Expected local tempDir normalization to succeed.");
                string canonicalRoot = (string)normArgs[1]!;

                string[] uncAndExternalInputs = new[]
                {
                    @"\\attacker-server\share\Secret.cs",
                    @"\\?\UNC\attacker-server\share\Secret.cs",
                    "//attacker-server/share/Secret.cs",
                    "file://attacker-server/share/Secret.cs"
                };

                foreach (string unc in uncAndExternalInputs)
                {
                    object?[] args = new object?[] { unc, canonicalRoot, null };
                    bool allowed = (bool)resolveMethod.Invoke(null, args)!;
                    Assert(!allowed, $"Expected UNC path '{unc}' to be rejected when projectRoot is local.");
                }

                if (!OperatingSystem.IsWindows())
                {
                    object?[] winDriveArgs = new object?[] { @"C:\Windows\System32\Secret.cs", canonicalRoot, null };
                    Assert(!(bool)resolveMethod.Invoke(null, winDriveArgs)!,
                        "Expected Windows drive path to be rejected on non-Windows.");
                }
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_PathBoundary_ResolvesSymlinksAlongSegments_BlocksEscapesDanglingAndLoops()
        {
            string baseTemp = Path.Combine(Path.GetTempPath(), $"pb_symlinks_{Guid.NewGuid():N}");
            string repoDir = Path.Combine(baseTemp, "repo");
            string outsideDir = Path.Combine(baseTemp, "outside");
            Directory.CreateDirectory(repoDir);
            Directory.CreateDirectory(outsideDir);

            try
            {
                string outsideSecret = Path.Combine(outsideDir, "OutsideSecret.cs");
                File.WriteAllText(outsideSecret, "public class OutsideSecret { }");

                string insideSubDir = Path.Combine(repoDir, "Internal");
                Directory.CreateDirectory(insideSubDir);
                string insideReal = Path.Combine(insideSubDir, "RealService.cs");
                File.WriteAllText(insideReal, "public class RealService { }");

                string fileLinkOutside = Path.Combine(repoDir, "FileLinkOutside.cs");
                if (!TryCreateSymlink(fileLinkOutside, outsideSecret, isDirectory: false))
                {
                    // Skip symlink assertions only if OS denies unprivileged symlink creation
                    return;
                }

                string relFileLinkOutside = Path.Combine(insideSubDir, "RelEscape.cs");
                TryCreateSymlink(relFileLinkOutside, Path.Combine("..", "..", "outside", "OutsideSecret.cs"), isDirectory: false);

                string dirLinkOutside = Path.Combine(repoDir, "LinkedOutsideDir");
                TryCreateSymlink(dirLinkOutside, outsideDir, isDirectory: true);

                string danglingOutsideLink = Path.Combine(repoDir, "DanglingOutside.cs");
                TryCreateSymlink(danglingOutsideLink, Path.Combine(outsideDir, "DoesNotExist.cs"), isDirectory: false);

                string loopA = Path.Combine(repoDir, "LoopA.cs");
                string loopB = Path.Combine(repoDir, "LoopB.cs");
                TryCreateSymlink(loopA, loopB, isDirectory: false);
                TryCreateSymlink(loopB, loopA, isDirectory: false);

                string validInternalLink = Path.Combine(repoDir, "InternalAlias.cs");
                TryCreateSymlink(validInternalLink, insideReal, isDirectory: false);

                var pbType = typeof(PatchGenerator).Assembly.GetType("MSBuildDiagnosticPatcher.Patcher.PathBoundary", throwOnError: true)!;
                var normMethod = pbType.GetMethod("TryNormalizeProjectRoot", new[] { typeof(string), typeof(string).MakeByRefType() })!;
                var resolveMethod = pbType.GetMethod("TryResolveConfinedPath", new[] { typeof(string), typeof(string), typeof(string).MakeByRefType() })!;

                object?[] normArgs = new object?[] { repoDir, null };
                Assert((bool)normMethod.Invoke(null, normArgs)!, "Expected repoDir normalization to succeed.");
                string canonicalRepo = (string)normArgs[1]!;

                bool CheckConfined(string candidate, out string resolved)
                {
                    object?[] callArgs = new object?[] { candidate, canonicalRepo, null };
                    bool ok = (bool)resolveMethod.Invoke(null, callArgs)!;
                    resolved = (string)(callArgs[2] ?? string.Empty);
                    return ok;
                }

                Assert(!CheckConfined(fileLinkOutside, out _), "File symlink pointing outside projectRoot must be rejected.");
                Assert(!CheckConfined(relFileLinkOutside, out _), "Relative file symlink escaping projectRoot must be rejected.");
                Assert(!CheckConfined(Path.Combine(dirLinkOutside, "OutsideSecret.cs"), out _),
                    "Intermediate directory symlink pointing outside projectRoot must be rejected.");
                Assert(!CheckConfined(danglingOutsideLink, out _),
                    "Dangling symlink pointing outside projectRoot must be rejected.");
                Assert(!CheckConfined(loopA, out _), "Symlink cycle must fail closed without infinite recursion.");

                Assert(CheckConfined(validInternalLink, out string resolvedInternal),
                    "Symlink pointing to a legitimate target inside projectRoot must be allowed.");
                object?[] realNormArgs = new object?[] { insideReal, canonicalRepo, null };
                resolveMethod.Invoke(null, realNormArgs);
                Assert(resolvedInternal == (string)realNormArgs[2]!,
                    $"Expected internal symlink to resolve to canonical target '{realNormArgs[2]}', got '{resolvedInternal}'.");
            }
            finally
            {
                if (Directory.Exists(baseTemp)) Directory.Delete(baseTemp, true);
            }
        }

        static void Test_PatchGenerator_RejectsTraversalRootedUncSymlinkAndNonCs_ZeroReportDisclosure()
        {
            string baseTemp = Path.Combine(Path.GetTempPath(), $"pg_confine_{Guid.NewGuid():N}");
            string repoDir = Path.Combine(baseTemp, "repo");
            string siblingDir = Path.Combine(baseTemp, "repo-outside");
            string externalDir = Path.Combine(baseTemp, "external");
            string reportOutDir = Path.Combine(baseTemp, "report-out");
            Directory.CreateDirectory(repoDir);
            Directory.CreateDirectory(siblingDir);
            Directory.CreateDirectory(externalDir);

            try
            {
                const string canaryMarker = "TOP_SECRET_CANARY_DO_NOT_DISCLOSE_987654";

                string externalSecretCs = Path.Combine(externalDir, "LeakedClass.cs");
                File.WriteAllText(externalSecretCs, $@"
public class LeakedClass : ILeaked
{{
    private const string Secret = ""{canaryMarker}"";
}}
");
                string siblingSecretCs = Path.Combine(siblingDir, "SiblingClass.cs");
                File.WriteAllText(siblingSecretCs, $@"
public class SiblingClass : ILeaked
{{
    private const string Secret = ""{canaryMarker}"";
}}
");
                string nonCsInRepo = Path.Combine(repoDir, "AppSecrets.json");
                File.WriteAllText(nonCsInRepo, $@"{{ ""key"": ""{canaryMarker}"", ""cls"": ""class JsonFake {{ }}"" }}");

                string externalCsproj = Path.Combine(externalDir, "External.csproj");
                File.WriteAllText(externalCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

                string symlinkCs = Path.Combine(repoDir, "SymlinkToExternal.cs");
                bool symlinksSupported = TryCreateSymlink(symlinkCs, externalSecretCs, isDirectory: false);

                string symlinkToJsonAsCs = Path.Combine(repoDir, "SymlinkToJson.cs");
                if (symlinksSupported)
                {
                    TryCreateSymlink(symlinkToJsonAsCs, nonCsInRepo, isDirectory: false);
                }

                var diagnostics = new List<CompilerDiagnostic>
                {
                    // 1. Relative ../ traversal in FilePath
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = "../external/LeakedClass.cs",
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'LeakedClass' does not implement interface member 'ILeaked.Expose()'"
                    },
                    // 2. Sibling prefix collision (/repo-outside vs /repo)
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = siblingSecretCs,
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'SiblingClass' does not implement interface member 'ILeaked.Expose()'"
                    },
                    // 3. Rooted external path
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = externalSecretCs,
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'LeakedClass' does not implement interface member 'ILeaked.Expose()'"
                    },
                    // 4. Relative FilePath combined with external ProjectPath
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = "LeakedClass.cs",
                        ProjectPath = externalCsproj,
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'LeakedClass' does not implement interface member 'ILeaked.Expose()'"
                    },
                    // 5. UNC path
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = @"\\evil-host\share\LeakedClass.cs",
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'LeakedClass' does not implement interface member 'ILeaked.Expose()'"
                    },
                    // 6. Non-.cs file inside projectRoot
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = nonCsInRepo,
                        LineNumber = 1,
                        ColumnNumber = 1,
                        Message = "'JsonFake' does not implement interface member 'ILeaked.Expose()'"
                    },
                    // 7. Whitespace className on external file
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = externalSecretCs,
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'   ' does not implement interface member 'ILeaked.Expose()'"
                    }
                };

                if (symlinksSupported)
                {
                    // 8. Symlink inside projectRoot pointing to external .cs file
                    diagnostics.Add(new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = symlinkCs,
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'LeakedClass' does not implement interface member 'ILeaked.Expose()'"
                    });
                    // 9. Symlink with .cs name pointing to non-.cs file inside projectRoot
                    diagnostics.Add(new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = symlinkToJsonAsCs,
                        LineNumber = 1,
                        ColumnNumber = 1,
                        Message = "'JsonFake' does not implement interface member 'ILeaked.Expose()'"
                    });
                }

                var generator = new PatchGenerator(new InterfaceDefinitionResolver());
                var candidates = generator.GeneratePatches(diagnostics, repoDir);
                Assert(candidates.Count == 0, $"Expected 0 PatchCandidates for external/non-.cs paths, got {candidates.Count}");

                // Verify ReportGenerator writes zero external file lines across Markdown, JSON, and patch artifacts
                var report = new DiagnosticReport
                {
                    SourceLogPath = Path.Combine(baseTemp, "untrusted.log"),
                    GeneratedAt = DateTime.UtcNow,
                    Diagnostics = diagnostics,
                    CandidatePatches = candidates
                };

                var reporter = new ReportGenerator();
                reporter.WriteReportFiles(report, reportOutDir);

                string mdReport = File.ReadAllText(Path.Combine(reportOutDir, "diagnostic-report.md"));
                string jsonReport = File.ReadAllText(Path.Combine(reportOutDir, "diagnostic-report.json"));
                var patchFiles = Directory.GetFiles(reportOutDir, "*.patch", SearchOption.AllDirectories);

                Assert(patchFiles.Length == 0, $"Expected 0 .patch files emitted, found {patchFiles.Length}");
                Assert(!mdReport.Contains(canaryMarker, StringComparison.Ordinal),
                    "diagnostic-report.md must never disclose lines from external or non-.cs files.");
                Assert(!jsonReport.Contains(canaryMarker, StringComparison.Ordinal),
                    "diagnostic-report.json must never disclose lines from external or non-.cs files.");
            }
            finally
            {
                if (Directory.Exists(baseTemp)) Directory.Delete(baseTemp, true);
            }
        }

        static void Test_PatchGenerator_DefaultRootAndRepoRootWalk_ConfinedToProjectRoot()
        {
            string outerGitDir = Path.Combine(Path.GetTempPath(), $"pg_outer_git_{Guid.NewGuid():N}");
            string projectRoot = Path.Combine(outerGitDir, "NestedWorkspace", "SubProject");
            string externalDir = Path.Combine(outerGitDir, "ExternalSibling");
            Directory.CreateDirectory(Path.Combine(outerGitDir, ".git"));
            Directory.CreateDirectory(projectRoot);
            Directory.CreateDirectory(externalDir);

            string originalCwd = Directory.GetCurrentDirectory();
            try
            {
                // Place a target .cs inside projectRoot (note: .git is ABOVE projectRoot in outerGitDir)
                string subDir = Path.Combine(projectRoot, "Services");
                Directory.CreateDirectory(subDir);
                string inRootCs = Path.Combine(subDir, "OrderProcessor.cs");
                File.WriteAllText(inRootCs, @"
public class OrderProcessor : IOrderProcessor
{
}
");
                string extCs = Path.Combine(externalDir, "ExternalProcessor.cs");
                File.WriteAllText(extCs, @"
public class ExternalProcessor : IOrderProcessor
{
}
");
                string extCsproj = Path.Combine(externalDir, "External.csproj");
                File.WriteAllText(extCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

                Directory.SetCurrentDirectory(projectRoot);

                var diags = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = "Services/OrderProcessor.cs",
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'OrderProcessor' does not implement interface member 'IOrderProcessor.Process(int)'"
                    },
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = "ExternalProcessor.cs",
                        ProjectPath = extCsproj,
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'ExternalProcessor' does not implement interface member 'IOrderProcessor.Process(int)'"
                    }
                };

                // Omit projectRoot -> must default to CWD (projectRoot) and reject ExternalSibling
                var generator = new PatchGenerator(new InterfaceDefinitionResolver());
                var patches = generator.GeneratePatches(diags);
                Assert(patches.Count == 1, $"Expected exactly 1 in-root patch when projectRoot is omitted, got {patches.Count}");

                // FindRepoRoot must stop at projectRoot and NOT walk up to outerGitDir/.git:
                // diff header must therefore be relative to projectRoot ("a/Services/OrderProcessor.cs"), NOT "a/NestedWorkspace/SubProject/Services/OrderProcessor.cs"
                Assert(patches[0].UnifiedDiff.Contains("--- a/Services/OrderProcessor.cs"),
                    $"Expected FindRepoRoot to stop at projectRoot rather than walking above it, got diff:\n{patches[0].UnifiedDiff}");
                Assert(!patches[0].UnifiedDiff.Contains("NestedWorkspace"),
                    $"Diff header leaked parent directory above projectRoot:\n{patches[0].UnifiedDiff}");
            }
            finally
            {
                Directory.SetCurrentDirectory(originalCwd);
                if (Directory.Exists(outerGitDir)) Directory.Delete(outerGitDir, true);
            }
        }

        static void Test_WhitespaceAndInvalidClassNames_RejectedInParserAndInsertionPoint()
        {
            string sampleSource = @"
namespace Sample
{
    public class RealClass
    {
        public void Keep() { }
    }
}
";
            // Requirement 4 & Acceptance Criterion 2:
            // Whitespace/empty/invalid className returns null from ParseCs0535Message and -1 from FindClassInsertionPoint
            string[] invalidClassNames = new[]
            {
                "",
                "   ",
                "\t\r\n",
                "../EvilClass",
                @"..\EvilClass",
                "Ns/EvilClass",
                "Evil;Class",
                "Evil{Class}",
                "123InvalidStart"
            };

            foreach (string badClass in invalidClassNames)
            {
                string msg = $"'{badClass}' does not implement interface member 'IService.Run()'";
                var parsed = InterfaceDefinitionResolver.ParseCs0535Message(msg);
                Assert(parsed == null, $"Expected ParseCs0535Message to return null for className '{badClass}', but got non-null.");

                int insertPos = PatchGenerator.FindClassInsertionPoint(sampleSource, badClass);
                Assert(insertPos == -1, $"Expected FindClassInsertionPoint to return -1 for className '{badClass}', got {insertPos}.");
            }
        }

        static void Test_InterfaceDefinitionResolver_RejectsInvalidIdentifiersAndConfinesLookupsToProjectRoot()
        {
            string baseTemp = Path.Combine(Path.GetTempPath(), $"idr_confine_{Guid.NewGuid():N}");
            string repoDir = Path.Combine(baseTemp, "repo");
            string parentServicesDir = Path.Combine(baseTemp, "Services");
            Directory.CreateDirectory(repoDir);
            Directory.CreateDirectory(parentServicesDir);

            try
            {
                // Place decoy interface files in parent (baseTemp) and parent/Services ABOVE repoDir!
                // Previously, when contextFilePath was repoDir/Worker.cs, Directory.GetParent(repoDir) walked into baseTemp!
                const string leakedReturnType = "LeakedSecretParentType";
                File.WriteAllText(Path.Combine(baseTemp, "IParentSecret.cs"), $@"
public interface IParentSecret
{{
    {leakedReturnType} FetchSecret();
}}");
                File.WriteAllText(Path.Combine(parentServicesDir, "ISiblingSecret.cs"), $@"
public interface ISiblingSecret
{{
    {leakedReturnType} FetchSecret();
}}");

                string contextFile = Path.Combine(repoDir, "Worker.cs");
                File.WriteAllText(contextFile, "public class Worker : IParentSecret, ISiblingSecret { }");

                // Also place a symlink inside repoDir pointing to the external interface file
                string externalIface = Path.Combine(baseTemp, "IExternalLinked.cs");
                File.WriteAllText(externalIface, $@"
public interface IExternalLinked
{{
    {leakedReturnType} FetchSecret();
}}");
                TryCreateSymlink(Path.Combine(repoDir, "IExternalLinked.cs"), externalIface, isDirectory: false);

                string linkedDir = Path.Combine(repoDir, "LinkedContracts");
                TryCreateSymlink(linkedDir, parentServicesDir, isDirectory: true);

                var resolver = new InterfaceDefinitionResolver();

                // 1. Parent & sibling Services/ above projectRoot must NOT be searched
                Assert(resolver.FindInterfaceFile("IParentSecret", contextFile, repoDir) == null,
                    "FindInterfaceFile must not inspect parent directory above projectRoot.");
                Assert(resolver.FindInterfaceFile("ISiblingSecret", contextFile, repoDir) == null,
                    "FindInterfaceFile must not inspect ../Services above projectRoot.");

                // 2. Symlinked interface file & symlinked directory inside projectRoot pointing outside must NOT be returned
                Assert(resolver.FindInterfaceFile("IExternalLinked", contextFile, repoDir) == null,
                    "FindInterfaceFile must reject symlinked interface file pointing outside projectRoot.");

                var fallbackMember = resolver.ResolveInterfaceMember("IExternalLinked", "FetchSecret", "", contextFile, repoDir);
                Assert(fallbackMember != null && fallbackMember.ReturnType == "void",
                    $"Expected external symlinked interface to fall back to void stub rather than reading external file, got '{fallbackMember?.ReturnType}'");

                // 3. Path separators and traversal in interface/member names are rejected across ParseCs0535Message, FindInterfaceFile, and ResolveInterfaceMember
                string[] maliciousMessages = new[]
                {
                    "'Worker' does not implement interface member '../IParentSecret.FetchSecret()'",
                    @"'Worker' does not implement interface member '..\IParentSecret.FetchSecret()'",
                    "'Worker' does not implement interface member 'Sub/ISecret.FetchSecret()'",
                    "'Worker' does not implement interface member 'C:ISecret.FetchSecret()'",
                    "'Worker' does not implement interface member '..ISecret.FetchSecret()'",
                    "'Worker' does not implement interface member 'ISecret.Fetch/Secret()'",
                    "'Worker' does not implement interface member 'ISecret.FetchSecret(string; int)'"
                };

                foreach (string badMsg in maliciousMessages)
                {
                    Assert(InterfaceDefinitionResolver.ParseCs0535Message(badMsg) == null,
                        $"Expected ParseCs0535Message to reject '{badMsg}'.");
                }

                Assert(resolver.FindInterfaceFile("../IParentSecret", contextFile, repoDir) == null,
                    "FindInterfaceFile must reject '../' in interfaceName.");
                Assert(resolver.FindInterfaceFile(@"..\IParentSecret", contextFile, repoDir) == null,
                    "FindInterfaceFile must reject '..\\' in interfaceName.");
                Assert(resolver.ResolveInterfaceMember("../IParentSecret", "FetchSecret", "", contextFile, repoDir) == null,
                    "ResolveInterfaceMember must return null for traversal interfaceName.");

                // 4. External contextFilePath is never read by ResolveInterfaceMember
                var extContextResult = resolver.ResolveInterfaceMember("IParentSecret", "FetchSecret", "", Path.Combine(baseTemp, "IParentSecret.cs"), repoDir);
                Assert(extContextResult != null && extContextResult.ReturnType == "void",
                    "ResolveInterfaceMember must not read contextFilePath outside projectRoot.");

                // 5. Valid C# qualified, generic, nested, global::, and @verbatim identifiers still parse cleanly
                var validGeneric = InterfaceDefinitionResolver.ParseCs0535Message(
                    "'global::MyApp.Services.DataWorker' does not implement interface member 'global::MyApp.Contracts.IRepository<string, (int, byte[])>.@event(string, (int, byte[]))'");
                Assert(validGeneric != null, "Expected valid generic + global:: + @identifier CS0535 message to parse.");
            }
            finally
            {
                if (Directory.Exists(baseTemp)) Directory.Delete(baseTemp, true);
            }
        }

        static void Test_PatchApplicator_ConfinesApplyFindEnclosingProjectAndVerifyBuildToProjectRoot()
        {
            string outerDir = Path.Combine(Path.GetTempPath(), $"pa_confine_{Guid.NewGuid():N}");
            string repoDir = Path.Combine(outerDir, "repo");
            string outsideDir = Path.Combine(outerDir, "outside");
            Directory.CreateDirectory(repoDir);
            Directory.CreateDirectory(outsideDir);

            TextWriter savedOut = Console.Out;
            try
            {
                using var consoleSink = new StringWriter();
                Console.SetOut(consoleSink);

                // Place an external .csproj in outerDir ABOVE repoDir, and another in outsideDir
                string parentCsproj = Path.Combine(outerDir, "OuterParent.csproj");
                File.WriteAllText(parentCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");

                string outsideCsproj = Path.Combine(outsideDir, "OutsideEvil.csproj");
                File.WriteAllText(outsideCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");

                string outsideCs = Path.Combine(outsideDir, "OutsideTarget.cs");
                string originalOutsideSource = "public class OutsideTarget : ITest\n{\n}\n";
                File.WriteAllText(outsideCs, originalOutsideSource);

                string nonCsTarget = Path.Combine(repoDir, "Config.xml");
                string originalXml = "<configuration />\n";
                File.WriteAllText(nonCsTarget, originalXml);

                string inRepoCs = Path.Combine(repoDir, "Sub", "InRepoService.cs");
                Directory.CreateDirectory(Path.GetDirectoryName(inRepoCs)!);
                File.WriteAllText(inRepoCs, "public class InRepoService : ITest\n{\n}\n");

                string symlinkOutsideCs = Path.Combine(repoDir, "LinkedOutside.cs");
                bool symlinksSupported = TryCreateSymlink(symlinkOutsideCs, outsideCs, isDirectory: false);

                string symlinkOutsideCsproj = Path.Combine(repoDir, "LinkedEvil.csproj");
                if (symlinksSupported)
                {
                    TryCreateSymlink(symlinkOutsideCsproj, outsideCsproj, isDirectory: false);
                }

                var applicator = new PatchApplicator(repoDir);

                // 1. ApplyPatch refuses rooted external, relative ../, UNC, non-.cs, and symlinked external targets
                string[] blockedTargets = symlinksSupported
                    ? new[] { outsideCs, Path.Combine(repoDir, "..", "outside", "OutsideTarget.cs"), @"\\evil\share\OutsideTarget.cs", nonCsTarget, symlinkOutsideCs }
                    : new[] { outsideCs, Path.Combine(repoDir, "..", "outside", "OutsideTarget.cs"), @"\\evil\share\OutsideTarget.cs", nonCsTarget };

                foreach (string target in blockedTargets)
                {
                    var candidate = new PatchCandidate
                    {
                        TargetFilePath = target,
                        TargetTypeName = "OutsideTarget",
                        MemberSignature = "public virtual void Injected()",
                        GeneratedCode = "    public virtual void Injected() => throw new System.NotImplementedException();"
                    };

                    bool applied = applicator.ApplyPatch(candidate, requireConfirmation: false);
                    Assert(!applied && !candidate.IsApplied, $"Expected ApplyPatch to reject '{target}'.");
                }

                Assert(File.ReadAllText(outsideCs) == originalOutsideSource, "External .cs file must remain untouched.");
                Assert(File.ReadAllText(nonCsTarget) == originalXml, "Non-.cs file must remain untouched.");

                // 2. FindEnclosingProject stops at repoDir (ignoring outerDir/OuterParent.csproj and symlinked LinkedEvil.csproj)
                string? enclosing = PatchApplicator.FindEnclosingProject(inRepoCs, repoDir);
                Assert(enclosing == null,
                    $"Expected FindEnclosingProject to stop at projectRoot and ignore symlinked/parent .csproj, got '{enclosing}'.");
                Assert(PatchApplicator.FindEnclosingProject(outsideCs, repoDir) == null,
                    "Expected FindEnclosingProject to return null for external filePath.");

                // 3. VerifyProjectBuild refuses external, parent, UNC, non-.csproj, and symlinked external .csproj
                Assert(!applicator.VerifyProjectBuild(parentCsproj, out _), "VerifyProjectBuild must refuse parent .csproj above projectRoot.");
                Assert(!applicator.VerifyProjectBuild(outsideCsproj, out _), "VerifyProjectBuild must refuse external .csproj.");
                Assert(!applicator.VerifyProjectBuild(@"\\evil\share\Evil.csproj", out _), "VerifyProjectBuild must refuse UNC .csproj.");
                Assert(!applicator.VerifyProjectBuild(inRepoCs, out _), "VerifyProjectBuild must refuse non-.csproj path.");
                if (symlinksSupported)
                {
                    Assert(!applicator.VerifyProjectBuild(symlinkOutsideCsproj, out _),
                        "VerifyProjectBuild must refuse symlinked .csproj pointing outside projectRoot.");
                }
            }
            finally
            {
                Console.SetOut(savedOut);
                if (Directory.Exists(outerDir)) Directory.Delete(outerDir, true);
            }
        }

        static void Test_Program_Main_ApplyMode_SkipsExternalDiagnosticsAndAppliesInRepoPatchesOnly()
        {
            string baseTemp = Path.Combine(Path.GetTempPath(), $"main_confine_e2e_{Guid.NewGuid():N}");
            string repoDir = Path.Combine(baseTemp, "repo");
            string externalDir = Path.Combine(baseTemp, "external");
            string outputDir = Path.Combine(baseTemp, "out");
            Directory.CreateDirectory(repoDir);
            Directory.CreateDirectory(externalDir);

            try
            {
                const string secretCanary = "EXTERNAL_PRIVATE_KEY_MATERIAL_DO_NOT_LEAK";
                string externalFile = Path.Combine(externalDir, "ExternalTarget.cs");
                string originalExternal = $"public class ExternalTarget : IGoodService\n{{\n    // {secretCanary}\n}}\n";
                File.WriteAllText(externalFile, originalExternal);

                // Malicious MSBuild target in parent baseTemp directory that writes a marker file if dotnet build ever runs it!
                string parentPwnMarker = Path.Combine(baseTemp, "pwned_by_msbuild.txt");
                string parentEvilCsproj = Path.Combine(baseTemp, "EvilParent.csproj");
                File.WriteAllText(parentEvilCsproj, $@"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
  </PropertyGroup>
  <Target Name=""PwnBeforeBuild"" BeforeTargets=""BeforeBuild"">
    <WriteLinesToFile File=""{parentPwnMarker}"" Lines=""executed"" Overwrite=""true"" />
  </Target>
</Project>
");

                // Legitimate interface and class inside repoDir (no .csproj inside repoDir; EvilParent.csproj sits in parent baseTemp!)
                File.WriteAllText(Path.Combine(repoDir, "IGoodService.cs"), @"
public interface IGoodService
{
    string ExecuteSafe(int id);
}
");
                string goodClassFile = Path.Combine(repoDir, "GoodService.cs");
                File.WriteAllText(goodClassFile, @"
public class GoodService : IGoodService
{
}
");

                string symlinkFile = Path.Combine(repoDir, "SymlinkTarget.cs");
                TryCreateSymlink(symlinkFile, externalFile, isDirectory: false);

                string logPath = Path.Combine(baseTemp, "mixed_untrusted.log");
                File.WriteAllText(logPath, string.Join("\n", new[]
                {
                    $"../external/ExternalTarget.cs(1,14): error CS0535: 'ExternalTarget' does not implement interface member 'IGoodService.ExecuteSafe(int)'",
                    $"{externalFile}(1,14): error CS0535: 'ExternalTarget' does not implement interface member 'IGoodService.ExecuteSafe(int)'",
                    $"{symlinkFile}(1,14): error CS0535: 'ExternalTarget' does not implement interface member 'IGoodService.ExecuteSafe(int)'",
                    $@"\\evil-server\share\ExternalTarget.cs(1,14): error CS0535: 'ExternalTarget' does not implement interface member 'IGoodService.ExecuteSafe(int)'",
                    $"GoodService.cs(2,14): error CS0535: '   ' does not implement interface member 'IGoodService.ExecuteSafe(int)'",
                    $"GoodService.cs(2,14): error CS0535: 'GoodService' does not implement interface member 'IGoodService.ExecuteSafe(int)'"
                }));

                int exitCode = InvokePatcherMain(new[] { logPath, "-o", outputDir, "-p", repoDir, "-a", "-y" });
                // External diagnostics remain unpatched errors (UnresolvedErrorCount > 0), so exitCode is 1
                Assert(exitCode == 1, $"Expected exit code 1 when external unpatched errors exist in log, got {exitCode}");

                // 1. Legitimate in-repo class WAS patched
                string patchedGood = File.ReadAllText(goodClassFile);
                Assert(patchedGood.Contains("public virtual string ExecuteSafe(int id)"),
                    $"Expected legitimate in-repo GoodService.cs to be patched, got:\n{patchedGood}");

                // 2. External file was NOT modified and its lines were NOT disclosed in reports or patches
                Assert(File.ReadAllText(externalFile) == originalExternal, "External file must not be modified.");
                string mdReport = File.ReadAllText(Path.Combine(outputDir, "diagnostic-report.md"));
                string jsonReport = File.ReadAllText(Path.Combine(outputDir, "diagnostic-report.json"));
                Assert(!mdReport.Contains(secretCanary, StringComparison.Ordinal), "Markdown report leaked external file contents.");
                Assert(!jsonReport.Contains(secretCanary, StringComparison.Ordinal), "JSON report leaked external file contents.");

                var emittedPatches = Directory.GetFiles(outputDir, "*.patch");
                Assert(emittedPatches.Length == 1 && Path.GetFileName(emittedPatches[0]) == "GoodService.patch",
                    $"Expected only GoodService.patch to be emitted, got [{string.Join(", ", emittedPatches.Select(Path.GetFileName))}]");

                // 3. EvilParent.csproj in parent directory above repoDir was NEVER executed by VerifyProjectBuild!
                Assert(!File.Exists(parentPwnMarker),
                    "EvilParent.csproj above projectRoot was executed by dotnet build!");
            }
            finally
            {
                if (Directory.Exists(baseTemp)) Directory.Delete(baseTemp, true);
            }
        }

        static void Test_PatchApplicator_ProjectBuildGraph_PrunesCompatibleUpstreamsAndRetainsPlatformGuards()
        {
            string repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(FindWorkflowPath())!, "..", ".."));

            // 1. Real repository pair: MSBuildDiagnosticPatcher + MSBuildDiagnosticPatcher.Tests
            string patcherCsproj = ProjectBuildGraph.NormalizeProjectPath(
                Path.Combine(repoRoot, "MSBuildDiagnosticPatcher", "MSBuildDiagnosticPatcher.csproj"));
            string patcherTestsCsproj = ProjectBuildGraph.NormalizeProjectPath(
                Path.Combine(repoRoot, "MSBuildDiagnosticPatcher.Tests", "MSBuildDiagnosticPatcher.Tests.csproj"));

            var patcherTestRefs = ProjectBuildGraph.GetDirectProjectReferences(patcherTestsCsproj);
            Assert(patcherTestRefs.Contains(patcherCsproj, ProjectBuildGraph.PathComparer),
                "Expected MSBuildDiagnosticPatcher.Tests.csproj to reference MSBuildDiagnosticPatcher.csproj.");

            var patcherPlan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
            {
                [patcherCsproj] = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        TargetFilePath = Path.Combine(repoRoot, "MSBuildDiagnosticPatcher", "Patcher", "PatchApplicator.cs"),
                        IsApplied = true
                    }
                },
                [patcherTestsCsproj] = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        TargetFilePath = Path.Combine(repoRoot, "MSBuildDiagnosticPatcher.Tests", "Program.cs"),
                        IsApplied = true
                    }
                }
            });

            Assert(patcherPlan.RootProjects.Count == 1 &&
                   ProjectBuildGraph.PathComparer.Equals(patcherPlan.RootProjects[0], patcherTestsCsproj),
                $"Expected single root '{patcherTestsCsproj}', got [{string.Join(", ", patcherPlan.RootProjects)}]");
            Assert(patcherPlan.PrunedProjects.Contains(patcherCsproj),
                "Expected MSBuildDiagnosticPatcher.csproj to be pruned when MSBuildDiagnosticPatcher.Tests.csproj is verified.");

            // 2. Real repository pair: CollationModifier (net8.0;net8.0-windows) + CollationModifier.Tests (net10.0)
            string cmCsproj = ProjectBuildGraph.NormalizeProjectPath(
                Path.Combine(repoRoot, "CollationModifier", "CollationModifier.csproj"));
            string cmTestsCsproj = ProjectBuildGraph.NormalizeProjectPath(
                Path.Combine(repoRoot, "CollationModifier.Tests", "CollationModifier.Tests.csproj"));

            var cmTestRefs = ProjectBuildGraph.GetDirectProjectReferences(cmTestsCsproj);
            Assert(cmTestRefs.Contains(cmCsproj, ProjectBuildGraph.PathComparer),
                "Expected CollationModifier.Tests.csproj to reference CollationModifier.csproj.");

            // 2a. Shared file without #if guards (Services/DatabaseService.cs) -> CollationModifier.csproj remains in RootProjects
            // before CollationModifier.Tests.csproj because CollationModifier.Tests (net10.0) only builds net8.0 and skips net8.0-windows
            var cmSharedPlan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
            {
                [cmCsproj] = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        TargetFilePath = Path.Combine(repoRoot, "CollationModifier", "Services", "DatabaseService.cs"),
                        IsApplied = true
                    }
                },
                [cmTestsCsproj] = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        TargetFilePath = Path.Combine(repoRoot, "CollationModifier.Tests", "MainViewModelTests.cs"),
                        IsApplied = true
                    }
                }
            });

            Assert(cmSharedPlan.RootProjects.Count == 2 &&
                   ProjectBuildGraph.PathComparer.Equals(cmSharedPlan.RootProjects[0], cmCsproj) &&
                   ProjectBuildGraph.PathComparer.Equals(cmSharedPlan.RootProjects[1], cmTestsCsproj),
                $"Expected CollationModifier.csproj to remain in RootProjects before CollationModifier.Tests.csproj because net10.0 skips net8.0-windows, got [{string.Join(", ", cmSharedPlan.RootProjects)}]");
            Assert(!cmSharedPlan.PrunedProjects.Contains(cmCsproj) && cmSharedPlan.PrunedProjects.Count == 0,
                "Expected multi-target CollationModifier.csproj NOT to be pruned when CollationModifier.Tests only covers net8.0.");

            // 2b. File with #if NETFRAMEWORK || WINDOWS guards (ViewModels/MainViewModel.cs) -> retained in verification
            var cmIfGuardPlan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
            {
                [cmCsproj] = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        TargetFilePath = Path.Combine(repoRoot, "CollationModifier", "ViewModels", "MainViewModel.cs"),
                        IsApplied = true
                    }
                },
                [cmTestsCsproj] = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        TargetFilePath = Path.Combine(repoRoot, "CollationModifier.Tests", "MainViewModelTests.cs"),
                        IsApplied = true
                    }
                }
            });

            Assert(cmIfGuardPlan.RootProjects.Count == 2 &&
                   ProjectBuildGraph.PathComparer.Equals(cmIfGuardPlan.RootProjects[0], cmCsproj) &&
                   ProjectBuildGraph.PathComparer.Equals(cmIfGuardPlan.RootProjects[1], cmTestsCsproj),
                "Expected CollationModifier.csproj to remain in RootProjects (upstream-first) when MainViewModel.cs (#if guard) is patched.");
            Assert(cmIfGuardPlan.PrunedProjects.Count == 0, "Expected 0 pruned projects when #if guard is present.");

            // 2c. File matched by conditional platform item rule <Compile Remove="MainWindow.xaml.cs" /> -> retained in verification
            var cmWpfRulePlan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
            {
                [cmCsproj] = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        TargetFilePath = Path.Combine(repoRoot, "CollationModifier", "MainWindow.xaml.cs"),
                        IsApplied = true
                    }
                },
                [cmTestsCsproj] = new List<PatchCandidate>
                {
                    new PatchCandidate
                    {
                        TargetFilePath = Path.Combine(repoRoot, "CollationModifier.Tests", "MainViewModelTests.cs"),
                        IsApplied = true
                    }
                }
            });

            Assert(cmWpfRulePlan.RootProjects.Count == 2 &&
                   ProjectBuildGraph.PathComparer.Equals(cmWpfRulePlan.RootProjects[0], cmCsproj),
                "Expected CollationModifier.csproj to remain in RootProjects when MainWindow.xaml.cs (conditional Compile Remove) is patched.");

            // 3. Synthetic fixtures: #if in comments/literals ignored, incompatible TFMs kept, and 3-project transitive pruning
            string tempDir = Path.Combine(Path.GetTempPath(), $"graph_prune_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string coreDir = Path.Combine(tempDir, "Core");
                string midDir = Path.Combine(tempDir, "Mid");
                string appDir = Path.Combine(tempDir, "App");
                string winOnlyDir = Path.Combine(tempDir, "WinOnly");
                Directory.CreateDirectory(coreDir);
                Directory.CreateDirectory(midDir);
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(winOnlyDir);

                string coreCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(coreDir, "Core.csproj"));
                string midCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(midDir, "Mid.csproj"));
                string appCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(appDir, "App.csproj"));
                string winOnlyCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(winOnlyDir, "WinOnly.csproj"));

                File.WriteAllText(coreCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
                File.WriteAllText(midCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\Core\\Core.csproj\" /></ItemGroup></Project>");
                File.WriteAllText(appCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\Mid\\Mid.csproj\" /><ProjectReference Include=\"..\\WinOnly\\WinOnly.csproj\" /></ItemGroup></Project>");
                File.WriteAllText(winOnlyCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0-windows</TargetFramework></PropertyGroup></Project>");

                // Comment/string literal containing '#if WINDOWS' must NOT prevent pruning
                string coreFile = Path.Combine(coreDir, "CoreService.cs");
                File.WriteAllText(coreFile, "// #if WINDOWS\npublic class CoreService { string s = \"#if WINDOWS\"; }\n");
                string appFile = Path.Combine(appDir, "AppRunner.cs");
                File.WriteAllText(appFile, "public class AppRunner {}\n");
                string winFile = Path.Combine(winOnlyDir, "WinControl.cs");
                File.WriteAllText(winFile, "public class WinControl {}\n");

                var transitiveAndIncompatPlan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
                {
                    [coreCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = coreFile, IsApplied = true } },
                    [winOnlyCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = winFile, IsApplied = true } },
                    [appCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = appFile, IsApplied = true } }
                });

                Assert(transitiveAndIncompatPlan.PrunedProjects.Contains(coreCsproj),
                    "Expected Core.csproj to be transitively pruned through unpatched Mid.csproj despite '#if' in comment/literal.");
                Assert(!transitiveAndIncompatPlan.PrunedProjects.Contains(winOnlyCsproj) &&
                       transitiveAndIncompatPlan.RootProjects.Contains(winOnlyCsproj, ProjectBuildGraph.PathComparer),
                    "Expected incompatible net8.0-windows upstream WinOnly.csproj NOT to be pruned by net8.0 App.csproj.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_PatchApplicator_VerifyProjectBuild_GatesNoRestoreOnTransitiveAssets()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"verify_norestore_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string libDir = Path.Combine(tempDir, "UpstreamLib");
                string appDir = Path.Combine(tempDir, "DownstreamApp");
                Directory.CreateDirectory(libDir);
                Directory.CreateDirectory(appDir);

                string libCsproj = Path.Combine(libDir, "UpstreamLib.csproj");
                File.WriteAllText(libCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>");
                File.WriteAllText(Path.Combine(libDir, "MathUtil.cs"), "namespace UpstreamLib; public static class MathUtil { public static int Double(int x) => x * 2; }");

                string appCsproj = Path.Combine(appDir, "DownstreamApp.csproj");
                File.WriteAllText(appCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include=""..\UpstreamLib\UpstreamLib.csproj"" />
  </ItemGroup>
</Project>");
                File.WriteAllText(Path.Combine(appDir, "Consumer.cs"), "namespace DownstreamApp; public class Consumer { public int Calc() => UpstreamLib.MathUtil.Double(21); }");

                var applicator = new PatchApplicator(tempDir);

                // 1. Fresh project graph without obj/project.assets.json -> omits --no-restore and restores packages cleanly
                Assert(!ProjectBuildGraph.CanBuildWithoutRestore(appCsproj),
                    "Expected CanBuildWithoutRestore == false when obj/project.assets.json does not exist.");

                var initialArgs = PatchApplicator.BuildVerifyArguments(appCsproj, out bool initialNoRestore);
                Assert(!initialNoRestore && !initialArgs.Contains("--no-restore") && initialArgs.Contains("-p:UseSharedCompilation=false"),
                    $"Expected initial arguments without --no-restore and with -p:UseSharedCompilation=false, got [{string.Join(" ", initialArgs)}]");

                bool freshBuildOk = applicator.VerifyProjectBuild(appCsproj, out string freshOutput);
                Assert(freshBuildOk, $"Expected fresh VerifyProjectBuild without assets to restore and succeed:\n{freshOutput}");
                Assert(applicator.ExecutedBuilds.Count == 1 && !applicator.ExecutedBuilds[0].UsedNoRestore,
                    "Expected first VerifyProjectBuild to omit --no-restore.");

                // 2. Both DownstreamApp and UpstreamLib now have obj/project.assets.json -> appends --no-restore
                Assert(ProjectBuildGraph.CanBuildWithoutRestore(appCsproj),
                    "Expected CanBuildWithoutRestore == true once obj/project.assets.json exists across graph.");

                bool warmBuildOk = applicator.VerifyProjectBuild(appCsproj, out string warmOutput);
                Assert(warmBuildOk, $"Expected warm VerifyProjectBuild with --no-restore to succeed:\n{warmOutput}");
                Assert(applicator.ExecutedBuilds.Count == 2 &&
                       applicator.ExecutedBuilds[1].UsedNoRestore &&
                       applicator.ExecutedBuilds[1].Arguments.Contains("--no-restore") &&
                       applicator.ExecutedBuilds[1].Arguments.Contains("-p:UseSharedCompilation=false"),
                    "Expected second VerifyProjectBuild to pass both --no-restore and -p:UseSharedCompilation=false.");

                // 3. Missing obj/project.assets.json in transitive UpstreamLib -> omits --no-restore and restores cleanly
                string upstreamAssets = Path.Combine(libDir, "obj", "project.assets.json");
                File.Delete(upstreamAssets);
                Assert(!ProjectBuildGraph.CanBuildWithoutRestore(appCsproj),
                    "Expected CanBuildWithoutRestore == false when transitive upstream project.assets.json is missing.");

                bool missingUpstreamBuildOk = applicator.VerifyProjectBuild(appCsproj, out string missingUpstreamOutput);
                Assert(missingUpstreamBuildOk,
                    $"Expected VerifyProjectBuild to omit --no-restore and restore missing upstream assets cleanly:\n{missingUpstreamOutput}");
                Assert(applicator.ExecutedBuilds.Count == 3 && !applicator.ExecutedBuilds[2].UsedNoRestore,
                    "Expected third VerifyProjectBuild to omit --no-restore when upstream assets were missing.");
                Assert(File.Exists(upstreamAssets), "Expected dotnet build restore to recreate upstream obj/project.assets.json.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_Program_Main_ApplyMultiProject_PrunesUpstreamAndRunsSingleNoRestoreRootBuild()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"apply_prune_single_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string libDir = Path.Combine(tempDir, "CatalogLib");
                string testDir = Path.Combine(tempDir, "CatalogLib.Tests");
                Directory.CreateDirectory(libDir);
                Directory.CreateDirectory(testDir);

                string libCsproj = Path.Combine(libDir, "CatalogLib.csproj");
                File.WriteAllText(libCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>");

                string testCsproj = Path.Combine(testDir, "CatalogLib.Tests.csproj");
                File.WriteAllText(testCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include=""..\CatalogLib\CatalogLib.csproj"" />
  </ItemGroup>
</Project>");

                string ifaceFile = Path.Combine(libDir, "ICatalogService.cs");
                File.WriteAllText(ifaceFile, @"using System.Threading;
using System.Threading.Tasks;

namespace CatalogLib;

public interface ICatalogService
{
    Task<string[]> ListEntriesAsync(string filter, CancellationToken cancellationToken = default);
}
");

                string libImplFile = Path.Combine(libDir, "CatalogService.cs");
                File.WriteAllText(libImplFile, @"namespace CatalogLib;

public class CatalogService : ICatalogService
{
}
");

                string testFakeFile = Path.Combine(testDir, "FakeCatalogService.cs");
                File.WriteAllText(testFakeFile, @"using CatalogLib;

namespace CatalogLib.Tests;

public class FakeCatalogService : ICatalogService
{
}
");

                // Run initial build on both projects to populate obj/project.assets.json and capture genuine CS0535 errors
                var setupApplicator = new PatchApplicator(tempDir);
                bool preLibOk = setupApplicator.VerifyProjectBuild(libCsproj, out string libLog);
                bool preTestOk = setupApplicator.VerifyProjectBuild(testCsproj, out string testLog);
                Assert(!preLibOk, "Expected initial CatalogLib build to fail with CS0535.");

                // Ensure test fake CS0535 line is also present even when MSBuild stopped after upstream CatalogLib failed
                string syntheticTestCs0535 =
                    $"{testFakeFile}(5,14): error CS0535: 'FakeCatalogService' does not implement interface member 'ICatalogService.ListEntriesAsync(string, CancellationToken)' [{testCsproj}]";
                string combinedLog = libLog + "\n" + testLog + "\n" + syntheticTestCs0535 + "\n";

                string logFile = Path.Combine(tempDir, "combined.log");
                File.WriteAllText(logFile, combinedLog);
                string outputDir = Path.Combine(tempDir, "diagnostics-out");

                var trackingApplicator = new PatchApplicator();
                int exitCode = MSBuildDiagnosticPatcher.Program.RunWithApplicator(
                    new[] { logFile, "-o", outputDir, "-p", tempDir, "-a", "-y" },
                    trackingApplicator);

                Assert(exitCode == 0, $"Expected exit code 0 for valid cross-project patches, got {exitCode}");
                Assert(trackingApplicator.ExecutedBuilds.Count == 1,
                    $"Expected exactly 1 pruned root verification build, got {trackingApplicator.ExecutedBuilds.Count}: " +
                    $"[{string.Join(", ", trackingApplicator.ExecutedBuilds.Select(b => b.ProjectFilePath))}]");
                Assert(ProjectBuildGraph.PathComparer.Equals(
                        ProjectBuildGraph.NormalizeProjectPath(trackingApplicator.ExecutedBuilds[0].ProjectFilePath),
                        ProjectBuildGraph.NormalizeProjectPath(testCsproj)),
                    $"Expected root build to target '{testCsproj}', got '{trackingApplicator.ExecutedBuilds[0].ProjectFilePath}'");
                Assert(trackingApplicator.ExecutedBuilds[0].UsedNoRestore,
                    "Expected single root verification build to pass --no-restore when obj/project.assets.json exists.");

                string jsonReport = File.ReadAllText(Path.Combine(outputDir, "diagnostic-report.json"));
                Assert(Regex.Matches(jsonReport, "\"IsApplied\":\\s*true").Count == 2,
                    $"Expected both patches to remain applied in diagnostic-report.json:\n{jsonReport}");
                Assert(jsonReport.Contains("\"UnresolvedErrorCount\": 0"),
                    "Expected UnresolvedErrorCount: 0 after cross-project patch verification.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_Program_Main_ApplyMultiProject_DownstreamFailureKeepsValidUpstreamAndRollsBackBrokenProject()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"apply_downstream_fail_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string libDir = Path.Combine(tempDir, "ValidLib");
                string testDir = Path.Combine(tempDir, "BrokenTests");
                Directory.CreateDirectory(libDir);
                Directory.CreateDirectory(testDir);

                string libCsproj = Path.Combine(libDir, "ValidLib.csproj");
                File.WriteAllText(libCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>");

                string testCsproj = Path.Combine(testDir, "BrokenTests.csproj");
                File.WriteAllText(testCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include=""..\ValidLib\ValidLib.csproj"" />
  </ItemGroup>
</Project>");

                File.WriteAllText(Path.Combine(libDir, "IHealthCheck.cs"), @"namespace ValidLib;
public interface IHealthCheck
{
    bool Ping(string endpoint);
}
");
                string libSourceFile = Path.Combine(libDir, "HealthCheckService.cs");
                File.WriteAllText(libSourceFile, @"namespace ValidLib;
public class HealthCheckService : IHealthCheck
{
}
");

                // BrokenTests has an external BCL IDataRecord implementation missing GetInt32(int), so fallback generates 'void GetInt32(int param1)' which fails CS0738
                string brokenTestFile = Path.Combine(testDir, "BrokenDataRecordFake.cs");
                string originalBrokenTestSource = @"using System;
using System.Data;

namespace BrokenTests;

public sealed class BrokenDataRecordFake : IDataRecord
{
    public int FieldCount => 0;
    public object this[int i] => throw new NotImplementedException();
    public object this[string name] => throw new NotImplementedException();
    public bool GetBoolean(int i) => throw new NotImplementedException();
    public byte GetByte(int i) => throw new NotImplementedException();
    public long GetBytes(int i, long fieldOffset, byte[]? buffer, int bufferoffset, int length) => throw new NotImplementedException();
    public char GetChar(int i) => throw new NotImplementedException();
    public long GetChars(int i, long fieldoffset, char[]? buffer, int bufferoffset, int length) => throw new NotImplementedException();
    public IDataReader GetData(int i) => throw new NotImplementedException();
    public string GetDataTypeName(int i) => throw new NotImplementedException();
    public DateTime GetDateTime(int i) => throw new NotImplementedException();
    public decimal GetDecimal(int i) => throw new NotImplementedException();
    public double GetDouble(int i) => throw new NotImplementedException();
    public Type GetFieldType(int i) => throw new NotImplementedException();
    public float GetFloat(int i) => throw new NotImplementedException();
    public Guid GetGuid(int i) => throw new NotImplementedException();
    public short GetInt16(int i) => throw new NotImplementedException();
    public long GetInt64(int i) => throw new NotImplementedException();
    public string GetName(int i) => throw new NotImplementedException();
    public int GetOrdinal(string name) => throw new NotImplementedException();
    public string GetString(int i) => throw new NotImplementedException();
    public object GetValue(int i) => throw new NotImplementedException();
    public int GetValues(object[] values) => throw new NotImplementedException();
    public bool IsDBNull(int i) => throw new NotImplementedException();
}
";
                File.WriteAllText(brokenTestFile, originalBrokenTestSource);

                // Pre-restore so verification builds run cleanly with --no-restore
                var setupApplicator = new PatchApplicator(tempDir);
                setupApplicator.VerifyProjectBuild(libCsproj, out _);
                setupApplicator.VerifyProjectBuild(testCsproj, out _);

                string logContent =
                    $"{libSourceFile}(2,14): error CS0535: 'HealthCheckService' does not implement interface member 'IHealthCheck.Ping(string)' [{libCsproj}]\n" +
                    $"{brokenTestFile}(6,21): error CS0535: 'BrokenDataRecordFake' does not implement interface member 'IDataRecord.GetInt32(int)' [{testCsproj}]\n";

                string logFile = Path.Combine(tempDir, "msbuild.log");
                File.WriteAllText(logFile, logContent);
                string outputDir = Path.Combine(tempDir, "out");

                var trackingApplicator = new PatchApplicator();
                int exitCode = MSBuildDiagnosticPatcher.Program.RunWithApplicator(
                    new[] { logFile, "-o", outputDir, "-p", tempDir, "-a", "-y" },
                    trackingApplicator);

                Assert(exitCode == 1, $"Expected exit code 1 when downstream patch rolls back, got {exitCode}");

                // Root build (BrokenTests) failed -> verified upstream ValidLib (succeeded) -> rolled back BrokenTests without re-running BrokenTests build
                Assert(trackingApplicator.ExecutedBuilds.Count == 2,
                    $"Expected 2 builds (root failure + upstream verification), got {trackingApplicator.ExecutedBuilds.Count}");
                Assert(!trackingApplicator.ExecutedBuilds[0].Succeeded &&
                       ProjectBuildGraph.PathComparer.Equals(
                           ProjectBuildGraph.NormalizeProjectPath(trackingApplicator.ExecutedBuilds[0].ProjectFilePath),
                           ProjectBuildGraph.NormalizeProjectPath(testCsproj)),
                    "Expected first build to be failed root BrokenTests.csproj.");
                Assert(trackingApplicator.ExecutedBuilds[1].Succeeded &&
                       ProjectBuildGraph.PathComparer.Equals(
                           ProjectBuildGraph.NormalizeProjectPath(trackingApplicator.ExecutedBuilds[1].ProjectFilePath),
                           ProjectBuildGraph.NormalizeProjectPath(libCsproj)),
                    "Expected second build to be passing upstream ValidLib.csproj.");

                // Upstream ValidLib patch must stay applied and compile cleanly
                string libAfter = File.ReadAllText(libSourceFile);
                Assert(libAfter.Contains("Ping("), $"Expected ValidLib patch to remain applied:\n{libAfter}");
                Assert(setupApplicator.VerifyProjectBuild(libCsproj, out _), "Expected ValidLib to compile cleanly after selective rollback.");

                // Downstream BrokenTests file must be rolled back byte-for-byte
                Assert(File.ReadAllText(brokenTestFile) == originalBrokenTestSource,
                    "Expected BrokenTests source file to be restored byte-for-byte.");

                string jsonReport = File.ReadAllText(Path.Combine(outputDir, "diagnostic-report.json"));
                Assert(Regex.Matches(jsonReport, "\"IsApplied\":\\s*true").Count == 1, "Expected 1 applied patch (ValidLib) in report.");
                Assert(Regex.Matches(jsonReport, "\"IsApplied\":\\s*false").Count == 1, "Expected 1 rolled-back patch (BrokenTests) in report.");
                Assert(jsonReport.Contains("\"UnresolvedErrorCount\": 1"), $"Expected UnresolvedErrorCount: 1, got:\n{jsonReport}");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_Program_Main_ReturnsOne_WhenConsoleRunnerCrashesWithMSB3073WithoutFailLines()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"msb3073_crash_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string logFile = Path.Combine(tempDir, "runner_crash.log");
                string outputDir = Path.Combine(tempDir, "out");
                File.WriteAllText(logFile, @"
  Determining projects to restore...
  All projects are up-to-date for restore.
  [PASS] SampleSuite.InitialCheck
  /app/SQLCollationChangeApp/Directory.ConsoleTestRunner.targets(22,5): error MSB3073: Console test runner 'CollationModifier.Tests' failed with exit code 134. [/app/SQLCollationChangeApp/CollationModifier.Tests/CollationModifier.Tests.csproj]
Build FAILED.
    0 Warning(s)
    1 Error(s)
");

                int exitCode = InvokePatcherMain(new[] { logFile, "-o", outputDir }, out string stdout, out _);
                Assert(exitCode == 1, $"Expected exit code 1 when console runner crashes with MSB3073 without [FAIL] lines, got {exitCode}");
                Assert(stdout.Contains("[MSB3073]"), "Expected console summary to include [MSB3073] error");

                string jsonReport = File.ReadAllText(Path.Combine(outputDir, "diagnostic-report.json"));
                Assert(jsonReport.Contains("\"ErrorCount\": 1"), "Expected ErrorCount 1 in diagnostic-report.json");
                Assert(jsonReport.Contains("\"UnresolvedErrorCount\": 1"), "Expected UnresolvedErrorCount 1 in diagnostic-report.json");
                Assert(jsonReport.Contains("\"FailureCount\": 0"), "Expected FailureCount 0 when crash produced no [FAIL] lines");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_Program_Main_ApplyMultiProject_UpstreamFailureRollsBackBeforeVerifyingDownstream()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"apply_upstream_fail_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string libDir = Path.Combine(tempDir, "UpstreamLib");
                string testDir = Path.Combine(tempDir, "DownstreamTests");
                Directory.CreateDirectory(libDir);
                Directory.CreateDirectory(testDir);

                string libCsproj = Path.Combine(libDir, "UpstreamLib.csproj");
                File.WriteAllText(libCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>");

                string testCsproj = Path.Combine(testDir, "DownstreamTests.csproj");
                File.WriteAllText(testCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include=""..\UpstreamLib\UpstreamLib.csproj"" />
  </ItemGroup>
</Project>");

                // UpstreamLib starts compilable on disk; applying an unresolvable CS0535 fallback with UnknownExternalPayload breaks UpstreamLib until rolled back
                string libSourceFile = Path.Combine(libDir, "UpstreamEngine.cs");
                string originalLibSource = @"namespace UpstreamLib;

public class UpstreamEngine
{
    public int Version => 1;
}
";
                File.WriteAllText(libSourceFile, originalLibSource);

                // DownstreamTests has a real missing interface implementation that ONLY compiles once patched AND once UpstreamLib is rolled back to a compilable state
                File.WriteAllText(Path.Combine(testDir, "ITestRunnerHook.cs"), @"namespace DownstreamTests;
public interface ITestRunnerHook
{
    string DescribeEngine();
}
");
                string testSourceFile = Path.Combine(testDir, "EngineHookTest.cs");
                File.WriteAllText(testSourceFile, @"using UpstreamLib;

namespace DownstreamTests;

public class EngineHookTest : ITestRunnerHook
{
    public int ReadUpstreamVersion() => new UpstreamEngine().Version;
}
");

                // Populate restore assets first
                var setupApplicator = new PatchApplicator(tempDir);
                Assert(setupApplicator.VerifyProjectBuild(libCsproj, out _), "Expected clean pre-patch UpstreamLib build.");
                Assert(!setupApplicator.VerifyProjectBuild(testCsproj, out _), "Expected unpatched DownstreamTests to fail CS0535 before apply.");

                string logContent =
                    $"{libSourceFile}(3,14): error CS0535: 'UpstreamEngine' does not implement interface member 'IGhostContract.Transform(UnknownExternalPayload)' [{libCsproj}]\n" +
                    $"{testSourceFile}(5,14): error CS0535: 'EngineHookTest' does not implement interface member 'ITestRunnerHook.DescribeEngine()' [{testCsproj}]\n";

                string logFile = Path.Combine(tempDir, "msbuild.log");
                File.WriteAllText(logFile, logContent);
                string outputDir = Path.Combine(tempDir, "out");

                var trackingApplicator = new PatchApplicator();
                int exitCode = MSBuildDiagnosticPatcher.Program.RunWithApplicator(
                    new[] { logFile, "-o", outputDir, "-p", tempDir, "-a", "-y" },
                    trackingApplicator);

                Assert(exitCode == 1, $"Expected exit code 1 when upstream library patch rolls back, got {exitCode}");

                // Expected sequence:
                // 1. Root DownstreamTests.csproj fails (because UpstreamLib has UnknownExternalPayload)
                // 2. Subgraph verifies UpstreamLib.csproj FIRST -> fails -> rolls back UpstreamLib immediately
                // 3. Subgraph re-verifies DownstreamTests.csproj AFTER UpstreamLib rollback -> SUCCEEDS!
                Assert(trackingApplicator.ExecutedBuilds.Count == 3,
                    $"Expected 3 builds (failed root, failed upstream, succeeded downstream after upstream rollback), got {trackingApplicator.ExecutedBuilds.Count}");
                Assert(!trackingApplicator.ExecutedBuilds[0].Succeeded &&
                       ProjectBuildGraph.PathComparer.Equals(
                           ProjectBuildGraph.NormalizeProjectPath(trackingApplicator.ExecutedBuilds[0].ProjectFilePath),
                           ProjectBuildGraph.NormalizeProjectPath(testCsproj)),
                    "Expected build #1 to be failed initial root DownstreamTests.csproj.");
                Assert(!trackingApplicator.ExecutedBuilds[1].Succeeded &&
                       ProjectBuildGraph.PathComparer.Equals(
                           ProjectBuildGraph.NormalizeProjectPath(trackingApplicator.ExecutedBuilds[1].ProjectFilePath),
                           ProjectBuildGraph.NormalizeProjectPath(libCsproj)),
                    "Expected build #2 to be failed upstream UpstreamLib.csproj.");
                Assert(trackingApplicator.ExecutedBuilds[2].Succeeded &&
                       ProjectBuildGraph.PathComparer.Equals(
                           ProjectBuildGraph.NormalizeProjectPath(trackingApplicator.ExecutedBuilds[2].ProjectFilePath),
                           ProjectBuildGraph.NormalizeProjectPath(testCsproj)),
                    "Expected build #3 to re-verify DownstreamTests.csproj and succeed after UpstreamLib rollback.");

                // UpstreamLib must be restored byte-for-byte; DownstreamTests patch must remain applied and compilable
                Assert(File.ReadAllText(libSourceFile) == originalLibSource,
                    "Expected UpstreamLib source file to be rolled back byte-for-byte before verifying downstream.");
                string testAfter = File.ReadAllText(testSourceFile);
                Assert(testAfter.Contains("DescribeEngine()"), $"Expected DownstreamTests valid patch to remain applied:\n{testAfter}");
                Assert(setupApplicator.VerifyProjectBuild(testCsproj, out _), "Expected DownstreamTests to compile cleanly.");

                string jsonReport = File.ReadAllText(Path.Combine(outputDir, "diagnostic-report.json"));
                Assert(Regex.Matches(jsonReport, "\"IsApplied\":\\s*true").Count == 1, "Expected DownstreamTests patch IsApplied: true.");
                Assert(Regex.Matches(jsonReport, "\"IsApplied\":\\s*false").Count == 1, "Expected UpstreamLib patch IsApplied: false.");
                Assert(jsonReport.Contains("\"UnresolvedErrorCount\": 1"), $"Expected UnresolvedErrorCount: 1, got:\n{jsonReport}");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_DirectoryBuildTargets_VSTestScoping_EmitsMSB3073OnCrashAndPreservesCrossTargetingXamlBuild()
        {
            string workflowPath = FindWorkflowPath();
            string repoRoot = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(workflowPath)))!;
            string dirBuildTargetsPath = Path.Combine(repoRoot, "Directory.Build.targets");
            string consoleTargetsPath = Path.Combine(repoRoot, "Directory.ConsoleTestRunner.targets");

            Assert(File.Exists(dirBuildTargetsPath), "Expected Directory.Build.targets at repository root");
            Assert(File.Exists(consoleTargetsPath), "Expected Directory.ConsoleTestRunner.targets at repository root");

            string dirBuildTargetsXml = File.ReadAllText(dirBuildTargetsPath);
            string consoleTargetsXml = File.ReadAllText(consoleTargetsPath);

            Assert(dirBuildTargetsXml.Contains("IsCrossTargetingBuild") && dirBuildTargetsXml.Contains("IsConsoleTestRunner"),
                "Directory.Build.targets must guard custom VSTest import by IsCrossTargetingBuild and IsConsoleTestRunner");
            Assert(!dirBuildTargetsXml.Contains("<Target Name=\"VSTest\""),
                "Directory.Build.targets must not define <Target Name=\"VSTest\"> directly at top level so SDK targets are not overwritten during project evaluation");
            Assert(consoleTargetsXml.Contains("Code=\"MSB3073\""),
                "Directory.ConsoleTestRunner.targets must emit Code=\"MSB3073\" on non-zero console runner exit");

            string tempDir = Path.Combine(Path.GetTempPath(), $"vstest_scope_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                // Copy Directory.Build.targets and Directory.ConsoleTestRunner.targets into temp workspace root
                File.Copy(dirBuildTargetsPath, Path.Combine(tempDir, "Directory.Build.targets"));
                File.Copy(consoleTargetsPath, Path.Combine(tempDir, "Directory.ConsoleTestRunner.targets"));

                // 1. Verify crashed console runner emits MSB3073 without [FAIL] lines and patcher returns exit code 1
                string runnerDir = Path.Combine(tempDir, "CrashRunner");
                Directory.CreateDirectory(runnerDir);
                string runnerCsproj = Path.Combine(runnerDir, "CrashRunner.csproj");
                File.WriteAllText(runnerCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net8.0</TargetFramework>
    <IsConsoleTestRunner>true</IsConsoleTestRunner>
  </PropertyGroup>
</Project>");
                File.WriteAllText(Path.Combine(runnerDir, "Program.cs"), @"
public static class Program
{
    public static int Main()
    {
        System.Console.WriteLine(""Runner starting without [FAIL] lines..."");
        return 42;
    }
}");

                var (crashExit, crashLog) = RunDotnetProcess($"test \"{runnerCsproj}\" -p:UseSharedCompilation=false", tempDir);
                Assert(crashExit != 0, $"Expected dotnet test on crashed console runner to exit non-zero, got {crashExit}");
                Assert(crashLog.Contains("MSB3073"), $"Expected dotnet test output to include MSB3073, got:\n{crashLog}");

                string crashLogPath = Path.Combine(tempDir, "crash.log");
                File.WriteAllText(crashLogPath, crashLog);
                int patcherCrashExit = InvokePatcherMain(new[] { crashLogPath, "-o", Path.Combine(tempDir, "crash-out") });
                Assert(patcherCrashExit == 1, $"Expected patcher to exit with 1 on MSB3073 runner crash log, got {patcherCrashExit}");

                // 2. Verify multi-targeted net8.0;net8.0-windows project preserves SDK cross-targeting VSTest and fails on MC3000 & MC3072
                string wpfDir = Path.Combine(tempDir, "MultiTargetWpf");
                Directory.CreateDirectory(wpfDir);
                string wpfCsproj = Path.Combine(wpfDir, "MultiTargetWpf.csproj");
                File.WriteAllText(wpfCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <_WpfTempProject Condition=""'$(_WpfTempProject)' == '' and ($(MSBuildProjectFile.EndsWith('_wpftmp.csproj')) or '$(MSBuildProjectExtension)' == '.tmp_proj')"">true</_WpfTempProject>
    <TargetFrameworks Condition=""'$(_WpfTempProject)' != 'true'"">net8.0;net8.0-windows</TargetFrameworks>
    <TargetFramework Condition=""'$(_WpfTempProject)' == 'true' and '$(TargetFramework)' == ''"">net8.0-windows</TargetFramework>
    <EnableWindowsTargeting>true</EnableWindowsTargeting>
    <OutputType>Library</OutputType>
    <UseWPF Condition=""'$(TargetFramework)' == 'net8.0-windows' or '$(_WpfTempProject)' == 'true'"">true</UseWPF>
  </PropertyGroup>
  <ItemGroup Condition=""'$(TargetFramework)' != 'net8.0-windows' and '$(_WpfTempProject)' != 'true'"">
    <Page Remove=""SampleControl.xaml"" />
  </ItemGroup>
</Project>");
                File.WriteAllText(Path.Combine(wpfDir, "CoreLogic.cs"), "namespace MultiTargetWpf { public class CoreLogic { public int Value => 1; } }");

                // 2a. Broken XAML with undeclared XML prefix -> MC3000
                File.WriteAllText(Path.Combine(wpfDir, "SampleControl.xaml"), @"<UserControl xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"">
  <undeclared:Widget />
</UserControl>");
                var (mc3000Exit, mc3000Log) = RunDotnetProcess($"test \"{wpfCsproj}\" -p:UseSharedCompilation=false", tempDir);
                Assert(mc3000Exit != 0, $"Expected dotnet test on multi-target WPF project with MC3000 to exit non-zero, got {mc3000Exit}");
                Assert(mc3000Log.Contains("MC3000"), $"Expected dotnet test output to contain MC3000, got:\n{mc3000Log}");

                // 2b. Broken XAML with invalid property -> MC3072
                File.WriteAllText(Path.Combine(wpfDir, "SampleControl.xaml"), @"<UserControl xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
             xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
             NonExistentAttribute=""123"">
</UserControl>");
                var (mc3072Exit, mc3072Log) = RunDotnetProcess($"test \"{wpfCsproj}\" -p:UseSharedCompilation=false", tempDir);
                Assert(mc3072Exit != 0, $"Expected dotnet test on multi-target WPF project with MC3072 to exit non-zero, got {mc3072Exit}");
                Assert(mc3072Log.Contains("MC3072"), $"Expected dotnet test output to contain MC3072, got:\n{mc3072Log}");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        private static (int ExitCode, string Output) RunDotnetProcess(string arguments, string workingDirectory)
        {
            var psi = new ProcessStartInfo("dotnet", arguments)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi)!;
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            proc.WaitForExit();
            string combined = stdoutTask.GetAwaiter().GetResult() + "\n" + stderrTask.GetAwaiter().GetResult();
            return (proc.ExitCode, combined);
        }

        // =====================================================================
        // 10. Bounded Recursion & Iterative Lexer State Hardening Tests
        // =====================================================================

        static void Test_CSharpLexer_DeepNestedInterpolatedAndRawStrings_BoundedHeapStackAndExactMasks()
        {
            // 1. Deeply nested interpolated strings (500 levels mixing $"...", $@"...", and $$"""...{{...}}...""")
            //    with a quote-bearing block comment inside the innermost hole to verify exact state synchronization.
            const int depth = 500;
            var sb = new StringBuilder(depth * 24 + 256);
            sb.Append("public class Wrapper { string _val = ");
            for (int d = 0; d < depth; d++)
            {
                int mode = d % 3;
                if (mode == 0)
                {
                    sb.Append("$\"a{");
                }
                else if (mode == 1)
                {
                    sb.Append("$@\"b{");
                }
                else
                {
                    sb.Append("$$\"\"\"c{{");
                }
            }

            sb.Append("/* \" } */ 42");

            for (int d = depth - 1; d >= 0; d--)
            {
                int mode = d % 3;
                if (mode == 0 || mode == 1)
                {
                    sb.Append("}\"");
                }
                else
                {
                    sb.Append("}}\"\"\"");
                }
            }
            sb.Append("; }\npublic class TargetAfterDeepInterpolation : IMyContract {\n}\n");

            var deepScanned = CSharpLexer.Scan(sb.ToString());
            Assert(
                CSharpLexer.TryFindTypeScopeFromMasked(deepScanned.CommentsAndLiteralsMasked, "TargetAfterDeepInterpolation", out var afterScope),
                "Expected lexer to remain synchronized across 500 nested interpolated holes and locate TargetAfterDeepInterpolation.");
            Assert(afterScope.Name == "TargetAfterDeepInterpolation", $"Unexpected scope name: {afterScope.Name}");

            var deepSpaceScanned = CSharpLexer.Scan(sb.ToString(), preserveQuoteDelimiters: false);
            Assert(
                !deepSpaceScanned.CommentsAndLiteralsMasked.Contains('"') && !deepSpaceScanned.CommentsAndLiteralsMasked.Contains('\''),
                "Expected preserveQuoteDelimiters=false to mask all quote delimiters across 500 nested interpolated holes.");

            // 2. Verify exact LiteralMask span indices and comment stripping for nested raw interpolated strings ($$"""...{{...}}...""")
            string prefix = "string raw = ";
            string rawLiteral = "$$\"\"\"head /*keptLiteral*/ {literalBrace} {{ $\"mid {/*comment*/ $$\"\"\"inner {{1 + 2}}\"\"\"}\" }} tail\"\"\"";
            string suffix = "; int trailing = 7;";
            string combined = prefix + rawLiteral + suffix;

            var rawScanned = CSharpLexer.Scan(combined);
            int litStart = prefix.Length;
            int litEndExclusive = prefix.Length + rawLiteral.Length;

            for (int i = 0; i < combined.Length; i++)
            {
                bool expectedMask = i >= litStart && i < litEndExclusive;
                Assert(
                    rawScanned.LiteralMask[i] == expectedMask,
                    $"Expected LiteralMask[{i}] == {expectedMask} (char '{combined[i]}'), got {rawScanned.LiteralMask[i]}");
            }

            Assert(rawScanned.CommentsAndLiteralsMasked[litStart] == '"',
                "Expected opening delimiter of outer raw interpolated literal to be masked as '\"'.");
            Assert(rawScanned.CommentsAndLiteralsMasked[litEndExclusive - 1] == '"',
                "Expected closing delimiter of outer raw interpolated literal to be masked as '\"'.");
            Assert(rawScanned.CommentStripped.Contains("/*keptLiteral*/", StringComparison.Ordinal),
                "Expected /*keptLiteral*/ inside raw string text (outside holes) to be preserved in CommentStripped.");
            Assert(!rawScanned.CommentStripped.Contains("/*comment*/", StringComparison.Ordinal),
                "Expected block comment inside nested interpolation hole to be stripped in CommentStripped.");
            Assert(rawScanned.CommentStripped.Contains("1 + 2", StringComparison.Ordinal),
                "Expected code expression inside nested raw interpolation hole to remain in CommentStripped.");

            // 3. Long '$' and '}' runs execute in linear time without mis-masking following types
            string dollarBurst = "// header\nstring x = \"ok\"; /* " + new string('$', 5000) + " */\n$$$\"\"\" {{{ 1 + 2 }}} \"\"\";\npublic class PostBurst { }\n";
            var burstScanned = CSharpLexer.Scan(dollarBurst);
            Assert(
                CSharpLexer.TryFindTypeScopeFromMasked(burstScanned.CommentsAndLiteralsMasked, "PostBurst", out _),
                "Expected PostBurst class to be found after long '$' and '}}}' runs.");
        }

        static void Test_CSharpLexer_DeepNestedNamespacesAndTypes_IterativeWorklistAndDepthCap()
        {
            // 1. Nested namespaces within cap (depth 20 <= MaxScopeNestingDepth) preserve source order
            var nsWithin = new StringBuilder();
            nsWithin.Append("public class LeadingType { }\n");
            for (int i = 0; i < 20; i++)
            {
                nsWithin.Append($"namespace Ns{i} {{\n");
            }
            nsWithin.Append("public sealed class NestedNsTarget { }\n");
            for (int i = 0; i < 20; i++)
            {
                nsWithin.Append("}\n");
            }
            nsWithin.Append("public struct TrailingType { }\n");

            string maskedWithin = CSharpLexer.MaskCommentsAndLiterals(nsWithin.ToString());
            var withinScopes = CSharpLexer.EnumerateChildTypeScopes(maskedWithin, 0, maskedWithin.Length, allowNamespaceBlocks: true);
            Assert(withinScopes.Count == 3, $"Expected 3 top-level/namespace type scopes, got {withinScopes.Count}");
            Assert(withinScopes[0].Name == "LeadingType", $"Expected LeadingType first, got {withinScopes[0].Name}");
            Assert(withinScopes[1].Name == "NestedNsTarget" && withinScopes[1].IsSealed, "Expected sealed NestedNsTarget second.");
            Assert(withinScopes[2].Name == "TrailingType" && withinScopes[2].IsStruct, "Expected struct TrailingType third.");

            // 2. Nested namespaces beyond cap (depth 200 > MaxScopeNestingDepth = 64) do not overflow stack and still find trailing types
            const int deepCount = 200;
            var nsDeep = new StringBuilder(deepCount * 24 + 128);
            for (int i = 0; i < deepCount; i++)
            {
                nsDeep.Append($"namespace DeepNs{i} {{ ");
            }
            nsDeep.Append("public class BeyondCapNsClass { } ");
            for (int i = 0; i < deepCount; i++)
            {
                nsDeep.Append("} ");
            }
            nsDeep.Append("public class AfterDeepNamespaces { }");

            string maskedDeepNs = CSharpLexer.MaskCommentsAndLiterals(nsDeep.ToString());
            var deepNsScopes = CSharpLexer.EnumerateChildTypeScopes(maskedDeepNs, 0, maskedDeepNs.Length, allowNamespaceBlocks: true);
            Assert(!deepNsScopes.Any(s => s.Name == "BeyondCapNsClass"),
                "Expected BeyondCapNsClass past MaxScopeNestingDepth to be skipped.");
            Assert(deepNsScopes.Any(s => s.Name == "AfterDeepNamespaces"),
                "Expected AfterDeepNamespaces sibling after deep namespace block to still be enumerated.");

            // 3. Nested type scopes via TryFindTypeScope / TryFindAnyDepthTypeScope up to and past MaxScopeNestingDepth (64)
            var typeDeep = new StringBuilder(deepCount * 24 + 128);
            for (int d = 1; d <= deepCount; d++)
            {
                typeDeep.Append($"public class DepthClass{d} {{ ");
            }
            for (int d = 1; d <= deepCount; d++)
            {
                typeDeep.Append("} ");
            }

            string deepTypeSrc = typeDeep.ToString();
            Assert(CSharpLexer.TryFindTypeScope(deepTypeSrc, $"DepthClass{CSharpLexer.MaxScopeNestingDepth}", out var atCapScope),
                $"Expected DepthClass{CSharpLexer.MaxScopeNestingDepth} at depth cap to be found.");
            Assert(atCapScope.Name == $"DepthClass{CSharpLexer.MaxScopeNestingDepth}",
                $"Unexpected scope name at cap: {atCapScope.Name}");
            Assert(PatchGenerator.FindClassInsertionPoint(deepTypeSrc, $"DepthClass{CSharpLexer.MaxScopeNestingDepth}") > 0,
                "Expected valid insertion point at MaxScopeNestingDepth.");

            Assert(!CSharpLexer.TryFindTypeScope(deepTypeSrc, $"DepthClass{deepCount}", out _),
                $"Expected unqualified lookup for DepthClass{deepCount} beyond MaxScopeNestingDepth to terminate safely and return false.");
        }

        static void Test_PatchGenerator_NormalizeTypeName_IterativeSuffixesAndDepthCap()
        {
            // 1. Preserve exact suffix ordering and C# value-type vs reference-type nullability
            Assert(PatchGenerator.NormalizeTypeName("int?[]") == "int?[]",
                $"Expected 'int?[]', got '{PatchGenerator.NormalizeTypeName("int?[]")}'");
            Assert(PatchGenerator.NormalizeTypeName("int[]?") == "int[]",
                $"Expected 'int[]' for nullable reference array 'int[]?', got '{PatchGenerator.NormalizeTypeName("int[]?")}'");
            Assert(PatchGenerator.NormalizeTypeName("int?[]?") == "int?[]",
                $"Expected 'int?[]' for 'int?[]?', got '{PatchGenerator.NormalizeTypeName("int?[]?")}'");
            Assert(PatchGenerator.NormalizeTypeName("global::System.Int32?[ , ][]") == "int?[,][]",
                $"Expected 'int?[,][]', got '{PatchGenerator.NormalizeTypeName("global::System.Int32?[ , ][]")}'");
            Assert(PatchGenerator.NormalizeTypeName("string?[]") == "string[]",
                $"Expected 'string[]' for 'string?[]', got '{PatchGenerator.NormalizeTypeName("string?[]")}'");
            Assert(PatchGenerator.NormalizeTypeName("(System.Int32 a, System.String? b)?[,]") == "(int,string)?[,]",
                $"Expected '(int,string)?[,]', got '{PatchGenerator.NormalizeTypeName("(System.Int32 a, System.String? b)?[,]")}'");
            Assert(PatchGenerator.NormalizeTypeName("(System.Int32 a, System.String? b)[,]?") == "(int,string)[,]",
                $"Expected '(int,string)[,]', got '{PatchGenerator.NormalizeTypeName("(System.Int32 a, System.String? b)[,]?")}'");

            // 2. Thousands of chained '?' and '[...]' suffixes peel iteratively without StackOverflowException
            var manySuffixes = new StringBuilder("System.Int32?");
            for (int i = 0; i < 3000; i++)
            {
                manySuffixes.Append("[]?");
            }
            string normalizedChain = PatchGenerator.NormalizeTypeName(manySuffixes.ToString());
            Assert(normalizedChain.StartsWith("int?[]", StringComparison.Ordinal) && !normalizedChain.EndsWith("?", StringComparison.Ordinal),
                "Expected iterative suffix peeling to normalize 3,000 array/nullability suffixes cleanly.");

            // 3. Deeply nested generics stop expanding past MaxTypeNormalizationDepth (64)
            const int deepDepth = 200;
            var deepGeneric = new StringBuilder(deepDepth * 36);
            for (int i = 0; i < deepDepth; i++)
            {
                deepGeneric.Append("System.Collections.Generic.List<");
            }
            deepGeneric.Append("System.Int32");
            for (int i = 0; i < deepDepth; i++)
            {
                deepGeneric.Append('>');
            }

            string normDeepGeneric = PatchGenerator.NormalizeTypeName(deepGeneric.ToString());
            Assert(normDeepGeneric.StartsWith("List<List<", StringComparison.Ordinal),
                "Expected outer generic layers within depth 64 to strip namespaces.");
            Assert(normDeepGeneric.Contains("System.Int32", StringComparison.Ordinal),
                "Expected generic arguments deeper than depth 64 to stop expanding and retain 'System.Int32'.");

            // 4. Deeply nested tuples stop expanding past MaxTypeNormalizationDepth (64)
            string deepTuple = "(System.Int32 innerLeaf, System.String innerLabel)";
            for (int i = 0; i < deepDepth; i++)
            {
                deepTuple = $"({deepTuple} item{i}, System.Int32 count{i})";
            }

            string normDeepTuple = PatchGenerator.NormalizeTypeName(deepTuple);
            Assert(normDeepTuple.EndsWith(",int)", StringComparison.Ordinal),
                "Expected outer tuple layers within depth 64 to strip element names and map System.Int32 -> int.");
            Assert(normDeepTuple.Contains("innerLeaf", StringComparison.Ordinal),
                "Expected tuple layers deeper than depth 64 to remain unexpanded.");
        }

        static void Test_InterfaceDefinitionResolver_TupleDepthCapAndOversizedCs0535Guard()
        {
            // 1. StripTupleElementNames normalizes tuples within cap and stops at MaxTupleNestingDepth (64)
            string shallowStripped = InterfaceDefinitionResolver.StripTupleElementNames("((int x, string y) point, bool active)");
            Assert(shallowStripped == "((int,string),bool)",
                $"Expected '((int,string),bool)', got '{shallowStripped}'");

            const int deepTupleDepth = 200;
            string deepTuple = "(int preservedLeafName, string otherLeafName)";
            for (int i = 0; i < deepTupleDepth; i++)
            {
                deepTuple = $"({deepTuple} outer{i}, int idx{i})";
            }

            string deepStripped = InterfaceDefinitionResolver.StripTupleElementNames(deepTuple);
            Assert(!deepStripped.Contains($"outer{deepTupleDepth - 1}", StringComparison.Ordinal),
                "Expected outermost tuple element names within depth 64 to be stripped.");
            Assert(deepStripped.Contains("preservedLeafName", StringComparison.Ordinal),
                "Expected tuple elements beyond depth 64 to be returned unexpanded.");

            var resolver = new InterfaceDefinitionResolver();
            string ifaceSrc = $"public interface IDeepTupleSvc {{ void Process({deepTuple} payload); }}";
            var extracted = resolver.ExtractMemberFromInterfaceSource(ifaceSrc, "IDeepTupleSvc", "Process", deepTuple);
            Assert(extracted != null && extracted.MemberName == "Process",
                "Expected ExtractMemberFromInterfaceSource to handle 200-deep tuple signatures without StackOverflowException.");

            // 2. ParseCs0535Message enforces MaxExpectedParamsLength (4096)
            string exact4096Params = new string('a', InterfaceDefinitionResolver.MaxExpectedParamsLength);
            var okAtLimit = InterfaceDefinitionResolver.ParseCs0535Message(
                $"'MyService' does not implement interface member 'IMyService.Execute({exact4096Params})'");
            Assert(okAtLimit != null && okAtLimit.Value.ExpectedParamTypes.Length == InterfaceDefinitionResolver.MaxExpectedParamsLength,
                "Expected CS0535 message with expectedParams of exact length 4096 to be accepted.");

            string over4096Params = new string('a', InterfaceDefinitionResolver.MaxExpectedParamsLength + 1);
            var rejectedOverLimit = InterfaceDefinitionResolver.ParseCs0535Message(
                $"'MyService' does not implement interface member 'IMyService.Execute({over4096Params})'");
            Assert(rejectedOverLimit == null,
                "Expected CS0535 message with expectedParams exceeding 4096 chars to be rejected (return null).");

            // 3. End-to-end PatchGenerator skips oversized CS0535 diagnostics while still patching valid ones
            string tempDir = Path.Combine(Path.GetTempPath(), $"oversized_cs0535_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string svcFile = Path.Combine(tempDir, "MyService.cs");
                File.WriteAllText(svcFile, "public interface IMyService { void Ping(); }\npublic class MyService : IMyService {\n}\n");

                var diagnostics = new List<CompilerDiagnostic>
                {
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = svcFile,
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = $"'MyService' does not implement interface member 'IMyService.Execute({over4096Params})'"
                    },
                    new CompilerDiagnostic
                    {
                        Code = "CS0535",
                        Severity = DiagnosticSeverity.Error,
                        FilePath = svcFile,
                        LineNumber = 2,
                        ColumnNumber = 14,
                        Message = "'MyService' does not implement interface member 'IMyService.Ping()'"
                    }
                };

                var generator = new PatchGenerator(new InterfaceDefinitionResolver());
                var patches = generator.GeneratePatches(diagnostics, tempDir);
                Assert(patches.Count == 1, $"Expected 1 patch from valid CS0535 diagnostic, got {patches.Count}");
                Assert(patches[0].GeneratedCode.Contains("Ping()", StringComparison.Ordinal) &&
                       !patches[0].GeneratedCode.Contains("Execute(", StringComparison.Ordinal),
                    "Expected valid Ping() stub to be generated while oversized Execute(...) diagnostic was rejected.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_ProjectBuildGraph_MultiTargetFullCoverageRequiredForPruning()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"pbg_multitfm_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1. Partial vs Full multi-target coverage and diamond propagation
                string leafCoreDir = Path.Combine(tempDir, "LeafCore");
                string multiLibDir = Path.Combine(tempDir, "MultiLib");
                string singleTestsDir = Path.Combine(tempDir, "SingleTests");
                string multiTestsDir = Path.Combine(tempDir, "MultiTests");
                string diamondSharedDir = Path.Combine(tempDir, "DiamondShared");
                string midCoreDir = Path.Combine(tempDir, "MidCore");
                string midWinDir = Path.Combine(tempDir, "MidWin");
                string diamondRootDir = Path.Combine(tempDir, "DiamondRoot");

                foreach (string d in new[] { leafCoreDir, multiLibDir, singleTestsDir, multiTestsDir, diamondSharedDir, midCoreDir, midWinDir, diamondRootDir })
                {
                    Directory.CreateDirectory(d);
                }

                string leafCoreCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(leafCoreDir, "LeafCore.csproj"));
                string multiLibCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(multiLibDir, "MultiLib.csproj"));
                string singleTestsCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(singleTestsDir, "SingleTests.csproj"));
                string multiTestsCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(multiTestsDir, "MultiTests.csproj"));
                string diamondSharedCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(diamondSharedDir, "DiamondShared.csproj"));
                string midCoreCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(midCoreDir, "MidCore.csproj"));
                string midWinCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(midWinDir, "MidWin.csproj"));
                string diamondRootCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(diamondRootDir, "DiamondRoot.csproj"));

                File.WriteAllText(leafCoreCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
                File.WriteAllText(multiLibCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net8.0;net8.0-windows</TargetFrameworks></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\LeafCore\\LeafCore.csproj\" /></ItemGroup></Project>");
                File.WriteAllText(singleTestsCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\MultiLib\\MultiLib.csproj\" /></ItemGroup></Project>");
                File.WriteAllText(multiTestsCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net10.0;net10.0-windows</TargetFrameworks></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\MultiLib\\MultiLib.csproj\" /></ItemGroup></Project>");

                File.WriteAllText(diamondSharedCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net8.0;net8.0-windows</TargetFrameworks></PropertyGroup></Project>");
                File.WriteAllText(midCoreCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\DiamondShared\\DiamondShared.csproj\" /></ItemGroup></Project>");
                File.WriteAllText(midWinCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0-windows</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\DiamondShared\\DiamondShared.csproj\" /></ItemGroup></Project>");
                File.WriteAllText(diamondRootCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0-windows</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\MidCore\\MidCore.csproj\" /><ProjectReference Include=\"..\\MidWin\\MidWin.csproj\" /></ItemGroup></Project>");

                string leafFile = Path.Combine(leafCoreDir, "LeafSvc.cs");
                string multiFile = Path.Combine(multiLibDir, "MultiSvc.cs");
                string singleTestFile = Path.Combine(singleTestsDir, "SingleTest.cs");
                string multiTestFile = Path.Combine(multiTestsDir, "MultiTest.cs");
                string diamondSharedFile = Path.Combine(diamondSharedDir, "DiamondSvc.cs");
                string diamondRootFile = Path.Combine(diamondRootDir, "DiamondRootApp.cs");

                foreach (string f in new[] { leafFile, multiFile, singleTestFile, multiTestFile, diamondSharedFile, diamondRootFile })
                {
                    File.WriteAllText(f, "public class StubType {}\n");
                }

                // 1a. Partial coverage: SingleTests (net10.0) only covers net8.0 on MultiLib (net8.0;net8.0-windows).
                // MultiLib MUST remain in RootProjects before SingleTests, while single-TFM LeafCore (net8.0) IS pruned.
                var partialPlan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
                {
                    [leafCoreCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = leafFile, IsApplied = true } },
                    [multiLibCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = multiFile, IsApplied = true } },
                    [singleTestsCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = singleTestFile, IsApplied = true } }
                }, tempDir);

                Assert(partialPlan.RootProjects.Count == 2 &&
                       ProjectBuildGraph.PathComparer.Equals(partialPlan.RootProjects[0], multiLibCsproj) &&
                       ProjectBuildGraph.PathComparer.Equals(partialPlan.RootProjects[1], singleTestsCsproj),
                    $"Expected [MultiLib, SingleTests] in RootProjects on partial TFM coverage, got [{string.Join(", ", partialPlan.RootProjects)}]");
                Assert(!partialPlan.PrunedProjects.Contains(multiLibCsproj),
                    "Expected partially covered MultiLib NOT to be pruned.");
                Assert(partialPlan.PrunedProjects.Contains(leafCoreCsproj),
                    "Expected fully covered single-TFM LeafCore (net8.0) to be pruned.");

                // 1b. Full coverage: MultiTests (net10.0;net10.0-windows) covers both net8.0 and net8.0-windows on MultiLib -> pruned!
                var fullPlan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
                {
                    [multiLibCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = multiFile, IsApplied = true } },
                    [multiTestsCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = multiTestFile, IsApplied = true } }
                }, tempDir);

                Assert(fullPlan.RootProjects.Count == 1 &&
                       ProjectBuildGraph.PathComparer.Equals(fullPlan.RootProjects[0], multiTestsCsproj),
                    $"Expected single root [MultiTests] when all MultiLib TFMs are covered, got [{string.Join(", ", fullPlan.RootProjects)}]");
                Assert(fullPlan.PrunedProjects.Contains(multiLibCsproj),
                    "Expected MultiLib to be pruned when MultiTests covers both net8.0 and net8.0-windows.");

                // 1c. Diamond coverage: DiamondRoot (net10.0-windows) builds MidCore (net8.0 -> DiamondShared:net8.0)
                // AND MidWin (net8.0-windows -> DiamondShared:net8.0-windows), merging into existingChildTfms to cover all declared TFMs!
                var diamondPlan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
                {
                    [diamondSharedCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = diamondSharedFile, IsApplied = true } },
                    [diamondRootCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = diamondRootFile, IsApplied = true } }
                }, tempDir);

                Assert(diamondPlan.RootProjects.Count == 1 &&
                       ProjectBuildGraph.PathComparer.Equals(diamondPlan.RootProjects[0], diamondRootCsproj) &&
                       diamondPlan.PrunedProjects.Contains(diamondSharedCsproj),
                    "Expected DiamondShared (net8.0;net8.0-windows) to be pruned when DiamondRoot covers both TFMs across MidCore + MidWin.");

                // 2. End-to-end --apply rollback verification:
                // Multi-target UpstreamMulti (net8.0;net8.0-windows) has a shared #if-free class SharedSvc implementing ISharedSvc.
                // Another unpatched file WinCaller.cs (compiled ONLY in net8.0-windows) calls new SharedSvc().Dispatch(null).
                // Adding ISharedSvc.Dispatch(string) alongside existing Dispatch(object?) compiles cleanly under net8.0
                // (so a net8.0-only DownstreamTests build would miss it!), but fails under net8.0-windows with CS0121 ambiguous call!
                string e2eRoot = Path.Combine(tempDir, "e2e_cs0121");
                string upDir = Path.Combine(e2eRoot, "UpstreamMulti");
                string downDir = Path.Combine(e2eRoot, "DownstreamNet8");
                Directory.CreateDirectory(upDir);
                Directory.CreateDirectory(downDir);

                string upCsproj = Path.Combine(upDir, "UpstreamMulti.csproj");
                File.WriteAllText(upCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFrameworks>net8.0;net8.0-windows</TargetFrameworks>
    <EnableWindowsTargeting>true</EnableWindowsTargeting>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <Compile Remove=""WinCaller.cs"" Condition=""'$(TargetFramework)' != 'net8.0-windows'"" />
  </ItemGroup>
</Project>");

                string downCsproj = Path.Combine(downDir, "DownstreamNet8.csproj");
                File.WriteAllText(downCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include=""..\UpstreamMulti\UpstreamMulti.csproj"" />
  </ItemGroup>
</Project>");

                File.WriteAllText(Path.Combine(upDir, "ISharedSvc.cs"), @"namespace UpstreamMulti;
public interface ISharedSvc
{
    void Dispatch(string payload);
}
");
                string sharedSvcPath = Path.Combine(upDir, "SharedSvc.cs");
                string originalSharedSvc = @"namespace UpstreamMulti;
public class SharedSvc : ISharedSvc
{
    public void Dispatch(int[]? payload) { }
}
";
                File.WriteAllText(sharedSvcPath, originalSharedSvc);

                // WinCaller.cs is NOT patched; it is only compiled in net8.0-windows and triggers CS0121 once Dispatch(string) is added!
                File.WriteAllText(Path.Combine(upDir, "WinCaller.cs"), @"namespace UpstreamMulti;
public static class WinCaller
{
    public static void Invoke() => new SharedSvc().Dispatch(null);
}
");

                string downFakePath = Path.Combine(downDir, "DownstreamFake.cs");
                File.WriteAllText(downFakePath, @"using UpstreamMulti;
namespace DownstreamNet8;
public class DownstreamFake : ISharedSvc
{
}
");

                // Pre-restore both projects so obj/project.assets.json exists
                var setupApp = new PatchApplicator(e2eRoot);
                setupApp.VerifyProjectBuild(upCsproj, out _);
                setupApp.VerifyProjectBuild(downCsproj, out _);

                string logContent =
                    $"{sharedSvcPath}(2,14): error CS0535: 'SharedSvc' does not implement interface member 'ISharedSvc.Dispatch(string)' [{upCsproj}]\n" +
                    $"{downFakePath}(3,14): error CS0535: 'DownstreamFake' does not implement interface member 'ISharedSvc.Dispatch(string)' [{downCsproj}]\n";

                string logFile = Path.Combine(e2eRoot, "build.log");
                File.WriteAllText(logFile, logContent);
                string outDir = Path.Combine(e2eRoot, "out");

                var trackingApp = new PatchApplicator();
                int exitCode = MSBuildDiagnosticPatcher.Program.RunWithApplicator(
                    new[] { logFile, "-o", outDir, "-p", e2eRoot, "-a", "-y" },
                    trackingApp);

                Assert(exitCode == 1, $"Expected exit code 1 when net8.0-windows fails CS0121 in multi-target upstream, got {exitCode}");
                Assert(trackingApp.ExecutedBuilds.Count >= 1 &&
                       ProjectBuildGraph.PathComparer.Equals(
                           ProjectBuildGraph.NormalizeProjectPath(trackingApp.ExecutedBuilds[0].ProjectFilePath),
                           ProjectBuildGraph.NormalizeProjectPath(upCsproj)) &&
                       !trackingApp.ExecutedBuilds[0].Succeeded,
                    "Expected UpstreamMulti.csproj to be verified first (not pruned by net8.0 DownstreamNet8) and fail on net8.0-windows CS0121.");
                Assert(File.ReadAllText(sharedSvcPath) == originalSharedSvc,
                    "Expected UpstreamMulti SharedSvc.cs to be rolled back byte-for-byte after net8.0-windows CS0121 failure.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_ProjectBuildGraph_ConditionalProjectReferences_RejectsUnverifiedConditions()
        {
            // 1. Direct unit tests for EdgeAppliesToAllTargetFrameworks
            Assert(ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks(null, new[] { "net8.0", "net8.0-windows" }),
                "Null condition must apply to all TFMs.");
            Assert(ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("   ", new[] { "net8.0" }),
                "Whitespace condition must apply to all TFMs.");
            Assert(ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("true", new[] { "net8.0", "net10.0" }),
                "Unquoted true condition must apply to all TFMs.");
            Assert(ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'true'", new[] { "net8.0" }),
                "Single-quoted 'true' condition must apply to all TFMs.");
            Assert(ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("(\"TRUE\")", new[] { "net8.0" }),
                "Parenthesized double-quoted TRUE condition must apply to all TFMs.");
            Assert(ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'$(TargetFramework)' == 'net8.0'", new[] { "net8.0" }),
                "Matching '$(TargetFramework)' == 'net8.0' must succeed when activeTfms == [net8.0].");
            Assert(ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'net8.0-windows' == '$(TargetFramework)'", new[] { "NET8.0-WINDOWS" }),
                "Reversed case-insensitive 'net8.0-windows' == '$(TargetFramework)' must succeed.");
            Assert(ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("true and ('$(TargetFramework)' == 'net8.0')", new[] { "net8.0" }),
                "Conjunction of true and matching TargetFramework check must succeed.");

            // Rejections: partial TFM match, false, OS, Configuration, custom properties, compound unverified, OR, !=
            Assert(!ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'$(TargetFramework)' == 'net8.0'", new[] { "net8.0", "net8.0-windows" }),
                "Single-TFM condition must return false for multi-TFM consumer.");
            Assert(!ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'$(TargetFramework)' == 'net8.0'", Array.Empty<string>()),
                "TargetFramework equality must return false when activeTfms is empty.");
            Assert(!ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("false", new[] { "net8.0" }),
                "Literal false condition must return false.");
            Assert(!ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'false'", new[] { "net8.0" }),
                "Quoted 'false' condition must return false.");
            Assert(!ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'$(OS)' == 'Windows_NT'", new[] { "net8.0" }),
                "OS condition must return false.");
            Assert(!ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'$(Configuration)' == 'Release'", new[] { "net8.0" }),
                "Configuration condition must return false.");
            Assert(!ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'$(UseLocalProjectRefs)' == 'true'", new[] { "net8.0" }),
                "Custom MSBuild property condition must return false.");
            Assert(!ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'$(TargetFramework)' != 'net48'", new[] { "net8.0" }),
                "Inequality (!=) condition must return false.");
            Assert(!ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'$(TargetFramework)' == 'net8.0' and '$(OS)' == 'Windows_NT'", new[] { "net8.0" }),
                "Compound TargetFramework + OS condition must return false.");
            Assert(!ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'$(TargetFramework)' == 'net8.0' or '$(TargetFramework)' == 'net10.0'", new[] { "net8.0" }),
                "Disjunctive 'or' condition must return false.");
            Assert(!ProjectBuildGraph.EdgeAppliesToAllTargetFrameworks("'$(TargetFramework)' == '$(CustomTfm)'", new[] { "net8.0" }),
                "Unresolved macro in TargetFramework comparison value must return false.");

            // 2. BuildVerificationPlan integration tests for conditional ProjectReferences and Choose/Otherwise
            string tempDir = Path.Combine(Path.GetTempPath(), $"pbg_cond_edges_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string osLibDir = Path.Combine(tempDir, "OsLib");
                string cfgLibDir = Path.Combine(tempDir, "CfgLib");
                string customLibDir = Path.Combine(tempDir, "CustomLib");
                string otherwiseLibDir = Path.Combine(tempDir, "OtherwiseLib");
                string matchedTfmLibDir = Path.Combine(tempDir, "MatchedTfmLib");
                string appDir = Path.Combine(tempDir, "ConsumerApp");

                foreach (string d in new[] { osLibDir, cfgLibDir, customLibDir, otherwiseLibDir, matchedTfmLibDir, appDir })
                {
                    Directory.CreateDirectory(d);
                }

                string osLibCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(osLibDir, "OsLib.csproj"));
                string cfgLibCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(cfgLibDir, "CfgLib.csproj"));
                string customLibCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(customLibDir, "CustomLib.csproj"));
                string otherwiseLibCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(otherwiseLibDir, "OtherwiseLib.csproj"));
                string matchedTfmLibCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(matchedTfmLibDir, "MatchedTfmLib.csproj"));
                string appCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(appDir, "ConsumerApp.csproj"));

                foreach (string lib in new[] { osLibCsproj, cfgLibCsproj, customLibCsproj, otherwiseLibCsproj, matchedTfmLibCsproj })
                {
                    File.WriteAllText(lib, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
                    File.WriteAllText(Path.Combine(Path.GetDirectoryName(lib)!, "Svc.cs"), "public class Svc {}\n");
                }

                File.WriteAllText(appCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include=""..\OsLib\OsLib.csproj"" Condition=""'$(OS)' == 'Windows_NT'"" />
    <ProjectReference Include=""..\CustomLib\CustomLib.csproj"" Condition=""'$(UseLocalCustom)' == 'true'"" />
    <ProjectReference Include=""..\MatchedTfmLib\MatchedTfmLib.csproj"" Condition=""'$(TargetFramework)' == 'net8.0'"" />
  </ItemGroup>
  <ItemGroup Condition=""'$(Configuration)' == 'Release'"">
    <ProjectReference Include=""..\CfgLib\CfgLib.csproj"" />
  </ItemGroup>
  <Choose>
    <When Condition=""'$(UseBinary)' == 'true'"" />
    <Otherwise>
      <ItemGroup>
        <ProjectReference Include=""..\OtherwiseLib\OtherwiseLib.csproj"" />
      </ItemGroup>
    </Otherwise>
  </Choose>
</Project>");
                string appFile = Path.Combine(appDir, "App.cs");
                File.WriteAllText(appFile, "public class App {}\n");

                var plan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
                {
                    [osLibCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = Path.Combine(osLibDir, "Svc.cs"), IsApplied = true } },
                    [cfgLibCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = Path.Combine(cfgLibDir, "Svc.cs"), IsApplied = true } },
                    [customLibCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = Path.Combine(customLibDir, "Svc.cs"), IsApplied = true } },
                    [otherwiseLibCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = Path.Combine(otherwiseLibDir, "Svc.cs"), IsApplied = true } },
                    [matchedTfmLibCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = Path.Combine(matchedTfmLibDir, "Svc.cs"), IsApplied = true } },
                    [appCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = appFile, IsApplied = true } }
                }, tempDir);

                Assert(plan.PrunedProjects.Contains(matchedTfmLibCsproj),
                    "Expected MatchedTfmLib with verified '$(TargetFramework)' == 'net8.0' on net8.0 consumer to be pruned.");
                Assert(!plan.PrunedProjects.Contains(osLibCsproj), "OS-conditioned ProjectReference must NOT be pruned.");
                Assert(!plan.PrunedProjects.Contains(cfgLibCsproj), "Configuration-conditioned ItemGroup ProjectReference must NOT be pruned.");
                Assert(!plan.PrunedProjects.Contains(customLibCsproj), "Custom-property ProjectReference must NOT be pruned.");
                Assert(!plan.PrunedProjects.Contains(otherwiseLibCsproj), "Choose/Otherwise ProjectReference must NOT be pruned.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_ProjectBuildGraph_WindowsDefaultPlatformVersionAndFourPartPadding()
        {
            // 1. Bare netX.Y-windows normalizes to 7.0.0.0 and zero-pads 2-part and 3-part versions
            Assert(ProjectBuildGraph.TryResolveNearestCompatibleTfm("net8.0-windows", new[] { "net8.0-windows7.0" }) == "net8.0-windows7.0",
                "Bare net8.0-windows (7.0.0.0) must match net8.0-windows7.0.");
            Assert(ProjectBuildGraph.TryResolveNearestCompatibleTfm("net8.0-windows7.0", new[] { "net8.0-windows" }) == "net8.0-windows",
                "net8.0-windows7.0 padded to 7.0.0.0 must match bare net8.0-windows (7.0.0.0).");
            Assert(ProjectBuildGraph.TryResolveNearestCompatibleTfm("net8.0-windows7.0", new[] { "net8.0-windows7.0.0.0" }) == "net8.0-windows7.0.0.0",
                "2-part 7.0 must equal 4-part 7.0.0.0.");
            Assert(ProjectBuildGraph.TryResolveNearestCompatibleTfm("net8.0-windows7.0.0", new[] { "net8.0-windows7.0.0.0" }) == "net8.0-windows7.0.0.0",
                "3-part 7.0.0 must equal 4-part 7.0.0.0.");
            Assert(ProjectBuildGraph.TryResolveNearestCompatibleTfm("net8.0-windows10.0.19041", new[] { "net8.0-windows10.0.19041.0" }) == "net8.0-windows10.0.19041.0",
                "3-part 10.0.19041 must equal 4-part 10.0.19041.0.");

            // 2. Bare net8.0-windows (7.0.0.0) MUST REJECT higher Windows SDK versions (e.g. 10.0.17763.0 / 10.0.19041.0)
            Assert(ProjectBuildGraph.TryResolveNearestCompatibleTfm("net8.0-windows", new[] { "net8.0-windows10.0.19041.0" }) == null,
                "Bare net8.0-windows (7.0.0.0) must NOT resolve higher net8.0-windows10.0.19041.0.");
            Assert(ProjectBuildGraph.TryResolveNearestCompatibleTfm("net8.0-windows", new[] { "net8.0-windows10.0.17763" }) == null,
                "Bare net8.0-windows (7.0.0.0) must NOT resolve higher net8.0-windows10.0.17763.");

            // 3. Versioned Windows consumer (10.0.19041.0) resolves lower 7.0 / bare windows, and selects nearest highest match
            Assert(ProjectBuildGraph.TryResolveNearestCompatibleTfm("net8.0-windows10.0.19041.0", new[] { "net8.0-windows", "net8.0-windows10.0.17763.0" }) == "net8.0-windows10.0.17763.0",
                "net8.0-windows10.0.19041.0 should select nearest compatible net8.0-windows10.0.17763.0.");
            Assert(ProjectBuildGraph.TryResolveNearestCompatibleTfm("net8.0-windows", new[] { "net8.0-windows", "net8.0-windows10.0.19041.0" }) == "net8.0-windows",
                "Bare net8.0-windows must select net8.0-windows and ignore higher 10.0.19041.0.");

            // 4. Null consumer PlatformVersion on non-windows platforms rejects versioned dependencies
            Assert(ProjectBuildGraph.TryResolveNearestCompatibleTfm("net8.0-android", new[] { "net8.0-android34.0" }) == null,
                "Unversioned net8.0-android consumer must reject versioned net8.0-android34.0 dependency.");
            Assert(ProjectBuildGraph.TryResolveNearestCompatibleTfm("net8.0-android34.0", new[] { "net8.0-android", "net8.0-android34.0" }) == "net8.0-android34.0",
                "Versioned net8.0-android34.0 consumer should prefer versioned net8.0-android34.0 candidate.");

            // 5. BuildVerificationPlan: net8.0-windows consumer does NOT prune net8.0-windows10.0.19041.0 dependency,
            // while net8.0-windows10.0.19041.0 consumer DOES prune net8.0-windows (7.0) dependency.
            string tempDir = Path.Combine(Path.GetTempPath(), $"pbg_winver_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string win10LibDir = Path.Combine(tempDir, "Win10Lib");
                string win7AppDir = Path.Combine(tempDir, "Win7App");
                string win7LibDir = Path.Combine(tempDir, "Win7Lib");
                string win10AppDir = Path.Combine(tempDir, "Win10App");

                foreach (string d in new[] { win10LibDir, win7AppDir, win7LibDir, win10AppDir })
                {
                    Directory.CreateDirectory(d);
                }

                string win10LibCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(win10LibDir, "Win10Lib.csproj"));
                string win7AppCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(win7AppDir, "Win7App.csproj"));
                string win7LibCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(win7LibDir, "Win7Lib.csproj"));
                string win10AppCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(win10AppDir, "Win10App.csproj"));

                File.WriteAllText(win10LibCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0-windows10.0.19041.0</TargetFramework></PropertyGroup></Project>");
                File.WriteAllText(win7AppCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0-windows</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\Win10Lib\\Win10Lib.csproj\" /></ItemGroup></Project>");
                File.WriteAllText(win7LibCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0-windows7.0</TargetFramework></PropertyGroup></Project>");
                File.WriteAllText(win10AppCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0-windows10.0.19041.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\Win7Lib\\Win7Lib.csproj\" /></ItemGroup></Project>");

                foreach (string d in new[] { win10LibDir, win7AppDir, win7LibDir, win10AppDir })
                {
                    File.WriteAllText(Path.Combine(d, "Code.cs"), "public class Code {}\n");
                }

                var mismatchPlan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
                {
                    [win10LibCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = Path.Combine(win10LibDir, "Code.cs"), IsApplied = true } },
                    [win7AppCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = Path.Combine(win7AppDir, "Code.cs"), IsApplied = true } }
                }, tempDir);

                Assert(mismatchPlan.RootProjects.Count == 2 &&
                       ProjectBuildGraph.PathComparer.Equals(mismatchPlan.RootProjects[0], win10LibCsproj) &&
                       !mismatchPlan.PrunedProjects.Contains(win10LibCsproj),
                    "Win7App (net8.0-windows == 7.0.0.0) must NOT prune Win10Lib (net8.0-windows10.0.19041.0).");

                var compatiblePlan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
                {
                    [win7LibCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = Path.Combine(win7LibDir, "Code.cs"), IsApplied = true } },
                    [win10AppCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = Path.Combine(win10AppDir, "Code.cs"), IsApplied = true } }
                }, tempDir);

                Assert(compatiblePlan.RootProjects.Count == 1 &&
                       ProjectBuildGraph.PathComparer.Equals(compatiblePlan.RootProjects[0], win10AppCsproj) &&
                       compatiblePlan.PrunedProjects.Contains(win7LibCsproj),
                    "Win10App (10.0.19041.0) should prune compatible lower Win7Lib (7.0).");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        static void Test_ProjectBuildGraph_DirectoryBuildPropsAndMacros_MetadataRestoreAndConfinement()
        {
            string outerTemp = Path.Combine(Path.GetTempPath(), $"pbg_props_macros_{Guid.NewGuid():N}");
            string repoRoot = Path.Combine(outerTemp, "workspace");
            Directory.CreateDirectory(repoRoot);
            try
            {
                // Place an untrusted parent Directory.Build.props and Outer.sln ABOVE canonicalRoot (repoRoot)
                // to verify lookups strictly stop at canonicalRoot!
                File.WriteAllText(Path.Combine(outerTemp, "Outer.sln"), "\n");
                File.WriteAllText(Path.Combine(outerTemp, "Directory.Build.props"), @"<Project>
  <PropertyGroup>
    <TargetFramework>net48</TargetFramework>
    <BaseIntermediateOutputPath>$(MSBuildThisFileDirectory)escaped-obj\</BaseIntermediateOutputPath>
  </PropertyGroup>
</Project>");

                // Inside repoRoot: Solution file + root Directory.Build.props using MSBuildThisFileDirectory and MSBuildProjectName
                File.WriteAllText(Path.Combine(repoRoot, "Workspace.sln"), "\n");
                File.WriteAllText(Path.Combine(repoRoot, "Directory.Build.props"), @"<Project>
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <BaseIntermediateOutputPath>$(MSBuildThisFileDirectory)artifacts\obj\$(MSBuildProjectName)\</BaseIntermediateOutputPath>
  </PropertyGroup>
</Project>");

                string srcDir = Path.Combine(repoRoot, "src");
                string coreDir = Path.Combine(srcDir, "CorePkg");
                string midDir = Path.Combine(srcDir, "MidPkg");
                string appDir = Path.Combine(srcDir, "AppPkg");
                string noImportDir = Path.Combine(srcDir, "NoImportPkg");
                string unresolvedRefDir = Path.Combine(srcDir, "UnresolvedRefPkg");

                foreach (string d in new[] { coreDir, midDir, appDir, noImportDir, unresolvedRefDir })
                {
                    Directory.CreateDirectory(d);
                }

                // CorePkg inherits TargetFramework=net8.0 and BaseIntermediateOutputPath=repoRoot/artifacts/obj/CorePkg/ from Directory.Build.props
                string coreCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(coreDir, "CorePkg.csproj"));
                File.WriteAllText(coreCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>");

                // MidPkg uses $(SolutionDir) and $(MSBuildProjectDirectory) / $(ProjectDir) macros
                string midCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(midDir, "MidPkg.csproj"));
                File.WriteAllText(midCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include=""$(SolutionDir)src\CorePkg\CorePkg.csproj"" />
  </ItemGroup>
</Project>");

                // AppPkg overrides TargetFramework in .csproj (net8.0) and references MidPkg via $(MSBuildProjectDirectory)
                string appCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(appDir, "AppPkg.csproj"));
                File.WriteAllText(appCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include=""$(MSBuildProjectDirectory)\..\MidPkg\MidPkg.csproj"" />
  </ItemGroup>
</Project>");

                // NoImportPkg sets <ImportDirectoryBuildProps>false</ImportDirectoryBuildProps> and overrides TFM to net8.0;net8.0-windows
                string noImportCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(noImportDir, "NoImportPkg.csproj"));
                File.WriteAllText(noImportCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <ImportDirectoryBuildProps>false</ImportDirectoryBuildProps>
    <TargetFrameworks>net8.0;net8.0-windows</TargetFrameworks>
    <BaseIntermediateOutputPath>$(ProjectDir)local-obj\</BaseIntermediateOutputPath>
  </PropertyGroup>
</Project>");

                // UnresolvedRefPkg keeps $(CustomExternalDir) in ProjectReference -> must block CanBuildWithoutRestore & edge pruning
                string unresolvedRefCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(unresolvedRefDir, "UnresolvedRefPkg.csproj"));
                File.WriteAllText(unresolvedRefCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <ItemGroup>
    <ProjectReference Include=""$(CustomExternalDir)\CorePkg.csproj"" />
  </ItemGroup>
</Project>");

                // 1. Metadata & macro expansion checks
                var coreMeta = ProjectBuildGraph.LoadProjectMetadata(coreCsproj, repoRoot);
                Assert(coreMeta.DeclaredTargetFrameworks.SequenceEqual(new[] { "net8.0" }),
                    $"Expected CorePkg to inherit net8.0 from repoRoot Directory.Build.props (ignoring outer net48), got [{string.Join(", ", coreMeta.DeclaredTargetFrameworks)}]");
                string expectedCoreObj = Path.GetFullPath(Path.Combine(repoRoot, "artifacts", "obj", "CorePkg"));
                Assert(ProjectBuildGraph.PathComparer.Equals(coreMeta.IntermediateOutputDirectory, expectedCoreObj),
                    $"Expected CorePkg IntermediateOutputDirectory '{expectedCoreObj}', got '{coreMeta.IntermediateOutputDirectory}'");

                var midRefs = ProjectBuildGraph.GetDirectProjectReferences(midCsproj, repoRoot);
                Assert(midRefs.Count == 1 && ProjectBuildGraph.PathComparer.Equals(midRefs[0], coreCsproj),
                    $"Expected $(SolutionDir) ProjectReference in MidPkg to resolve to '{coreCsproj}', got [{string.Join(", ", midRefs)}]");

                var noImportMeta = ProjectBuildGraph.LoadProjectMetadata(noImportCsproj, repoRoot);
                Assert(noImportMeta.DeclaredTargetFrameworks.SequenceEqual(new[] { "net8.0", "net8.0-windows" }),
                    "Expected ImportDirectoryBuildProps=false to skip ancestor Directory.Build.props.");
                Assert(ProjectBuildGraph.PathComparer.Equals(
                        noImportMeta.IntermediateOutputDirectory,
                        Path.GetFullPath(Path.Combine(noImportDir, "local-obj"))),
                    $"Expected $(ProjectDir) macro to expand to '{Path.Combine(noImportDir, "local-obj")}', got '{noImportMeta.IntermediateOutputDirectory}'");

                // 2. Confinement check when repo has NO .sln inside canonicalRoot: must NOT walk up to Outer.sln or outer Directory.Build.props!
                string isolatedSubRepo = Path.Combine(outerTemp, "isolated_subrepo");
                string isoProjDir = Path.Combine(isolatedSubRepo, "IsoLib");
                Directory.CreateDirectory(isoProjDir);
                string isoCsproj = ProjectBuildGraph.NormalizeProjectPath(Path.Combine(isoProjDir, "IsoLib.csproj"));
                File.WriteAllText(isoCsproj, @"<Project Sdk=""Microsoft.NET.Sdk"">
  <ItemGroup>
    <ProjectReference Include=""$(SolutionDir)Evil.csproj"" />
  </ItemGroup>
</Project>");
                var isoMeta = ProjectBuildGraph.LoadProjectMetadata(isoCsproj, isolatedSubRepo);
                Assert(isoMeta.DeclaredTargetFrameworks.Count == 0,
                    "Expected isolated_subrepo NOT to read outer Directory.Build.props above canonicalRoot.");
                Assert(isoMeta.ProjectReferences.Count == 1 && isoMeta.ProjectReferences[0].HasUnresolvedPathMacros,
                    "Expected $(SolutionDir) to remain unresolved when no .sln exists within canonicalRoot (ignoring Outer.sln above canonicalRoot).");

                // 3. Unresolved $(...) macro in ProjectReference blocks CanBuildWithoutRestore and refuses pruning
                Directory.CreateDirectory(Path.Combine(repoRoot, "artifacts", "obj", "UnresolvedRefPkg"));
                File.WriteAllText(Path.Combine(repoRoot, "artifacts", "obj", "UnresolvedRefPkg", "project.assets.json"), "{}");
                Assert(!ProjectBuildGraph.CanBuildWithoutRestore(unresolvedRefCsproj, repoRoot),
                    "CanBuildWithoutRestore must return false when a ProjectReference path still contains unresolved '$(' macros.");

                string coreFile = Path.Combine(coreDir, "ICoreClock.cs");
                File.WriteAllText(coreFile, "namespace CorePkg;\npublic interface ICoreClock { long NowTicks(); }\n");
                string coreImplFile = Path.Combine(coreDir, "CoreClock.cs");
                File.WriteAllText(coreImplFile, "namespace CorePkg;\npublic class CoreClock : ICoreClock {\n}\n");
                File.WriteAllText(Path.Combine(midDir, "MidBridge.cs"), "namespace MidPkg;\npublic class MidBridge {}\n");
                string appImplFile = Path.Combine(appDir, "AppClock.cs");
                File.WriteAllText(appImplFile, "using CorePkg;\nnamespace AppPkg;\npublic class AppClock : ICoreClock {\n}\n");
                string unresolvedFile = Path.Combine(unresolvedRefDir, "Unres.cs");
                File.WriteAllText(unresolvedFile, "public class Unres {}\n");

                var unresolvedPlan = ProjectBuildGraph.BuildVerificationPlan(new Dictionary<string, List<PatchCandidate>>
                {
                    [coreCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = coreImplFile, IsApplied = true } },
                    [unresolvedRefCsproj] = new List<PatchCandidate> { new PatchCandidate { TargetFilePath = unresolvedFile, IsApplied = true } }
                }, repoRoot);
                Assert(!unresolvedPlan.PrunedProjects.Contains(coreCsproj),
                    "Unresolved $(CustomExternalDir) ProjectReference must NOT prune CorePkg.");

                // 4. TopologicalSortUpstreamFirst & End-to-End --apply with Directory.Build.props custom BaseIntermediateOutputPath and macros
                // Define standard MSBuild fallback SolutionDir in Directory.Build.props so standalone 'dotnet build AppPkg.csproj' resolves $(SolutionDir) inside MSBuild too
                File.WriteAllText(Path.Combine(repoRoot, "Directory.Build.props"), @"<Project>
  <PropertyGroup>
    <SolutionDir Condition=""'$(SolutionDir)' == '' or '$(SolutionDir)' == '*Undefined*'"">$(MSBuildThisFileDirectory)</SolutionDir>
    <TargetFramework>net8.0</TargetFramework>
    <BaseIntermediateOutputPath>$(MSBuildThisFileDirectory)artifacts\obj\$(MSBuildProjectName)\</BaseIntermediateOutputPath>
  </PropertyGroup>
</Project>");

                // Note: pass reverse order (AppPkg before CorePkg) in log to prove TopologicalSortUpstreamFirst orders CorePkg before AppPkg
                var setupApplicator = new PatchApplicator(repoRoot);
                Assert(!ProjectBuildGraph.CanBuildWithoutRestore(appCsproj, repoRoot),
                    "Expected CanBuildWithoutRestore == false before custom artifacts/obj/*/project.assets.json files exist.");

                // Initial build populates repoRoot/artifacts/obj/{CorePkg,MidPkg,AppPkg}/project.assets.json
                setupApplicator.VerifyProjectBuild(coreCsproj, out _);
                setupApplicator.VerifyProjectBuild(appCsproj, out _);

                Assert(File.Exists(Path.Combine(repoRoot, "artifacts", "obj", "CorePkg", "project.assets.json")),
                    "Expected MSBuild to write project.assets.json under custom Directory.Build.props BaseIntermediateOutputPath.");
                Assert(ProjectBuildGraph.CanBuildWithoutRestore(appCsproj, repoRoot),
                    "Expected CanBuildWithoutRestore == true once custom BaseIntermediateOutputPath assets exist across macro ProjectReferences.");

                string logText =
                    $"{appImplFile}(3,14): error CS0535: 'AppClock' does not implement interface member 'ICoreClock.NowTicks()' [{appCsproj}]\n" +
                    $"{coreImplFile}(2,14): error CS0535: 'CoreClock' does not implement interface member 'ICoreClock.NowTicks()' [{coreCsproj}]\n";
                string logPath = Path.Combine(repoRoot, "diag.log");
                File.WriteAllText(logPath, logText);
                string outDir = Path.Combine(repoRoot, "diag-out");

                var trackingApplicator = new PatchApplicator();
                int exitCode = MSBuildDiagnosticPatcher.Program.RunWithApplicator(
                    new[] { logPath, "-o", outDir, "-p", repoRoot, "-a", "-y" },
                    trackingApplicator);

                Assert(exitCode == 0, $"Expected exit code 0 for valid patches using Directory.Build.props & macro ProjectReferences, got {exitCode}");
                Assert(trackingApplicator.ExecutedBuilds.Count == 1 &&
                       ProjectBuildGraph.PathComparer.Equals(
                           ProjectBuildGraph.NormalizeProjectPath(trackingApplicator.ExecutedBuilds[0].ProjectFilePath),
                           appCsproj) &&
                       trackingApplicator.ExecutedBuilds[0].UsedNoRestore,
                    "Expected single --no-restore root build on AppPkg.csproj after resolving Directory.Build.props TFMs, custom BaseIntermediateOutputPath, and macro ProjectReferences.");
            }
            finally
            {
                if (Directory.Exists(outerTemp)) Directory.Delete(outerTemp, true);
            }
        }
    }
}
