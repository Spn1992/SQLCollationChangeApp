using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MSBuildDiagnosticPatcher.Models;

namespace MSBuildDiagnosticPatcher.Patcher
{
    public sealed class ProjectVerificationPlan
    {
        public IReadOnlyList<string> RootProjects { get; }
        public IReadOnlySet<string> PrunedProjects { get; }
        public IReadOnlyDictionary<string, IReadOnlyList<string>> SubgraphByRoot { get; }
        public IReadOnlyDictionary<string, IReadOnlySet<string>> TransitiveReferencesByProject { get; }

        public ProjectVerificationPlan(
            IReadOnlyList<string> rootProjects,
            IReadOnlySet<string> prunedProjects,
            IReadOnlyDictionary<string, IReadOnlyList<string>> subgraphByRoot,
            IReadOnlyDictionary<string, IReadOnlySet<string>> transitiveReferencesByProject)
        {
            RootProjects = rootProjects;
            PrunedProjects = prunedProjects;
            SubgraphByRoot = subgraphByRoot;
            TransitiveReferencesByProject = transitiveReferencesByProject;
        }
    }

    public static class ProjectBuildGraph
    {
        private static readonly Regex PreprocessorIfDirectiveRegex = new Regex(
            @"^[ \t]*#[ \t]*(?:if|elif)\b",
            RegexOptions.Multiline | RegexOptions.Compiled);

        public static StringComparer PathComparer =>
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        internal sealed class ProjectReferenceEdge
        {
            public string TargetProjectPath { get; }
            public bool BuildReference { get; }
            public bool ReferenceOutputAssembly { get; }
            public string? SetTargetFramework { get; }
            public string? Condition { get; }

            public ProjectReferenceEdge(
                string targetProjectPath,
                bool buildReference,
                bool referenceOutputAssembly,
                string? setTargetFramework,
                string? condition)
            {
                TargetProjectPath = targetProjectPath;
                BuildReference = buildReference;
                ReferenceOutputAssembly = referenceOutputAssembly;
                SetTargetFramework = setTargetFramework;
                Condition = condition;
            }
        }

        internal sealed class ProjectMetadata
        {
            public string ProjectPath { get; }
            public string ProjectDirectory { get; }
            public bool Exists { get; }
            public bool ParseSucceeded { get; }
            public bool HasUnresolvedTfmMacros { get; }
            public IReadOnlyList<string> DeclaredTargetFrameworks { get; }
            public IReadOnlyList<ProjectReferenceEdge> ProjectReferences { get; }
            public IReadOnlyList<string> ConditionalItemPatterns { get; }
            public string IntermediateOutputDirectory { get; }
            public bool HasUnresolvedIntermediateMacros { get; }

            public ProjectMetadata(
                string projectPath,
                string projectDirectory,
                bool exists,
                bool parseSucceeded,
                bool hasUnresolvedTfmMacros,
                IReadOnlyList<string> declaredTargetFrameworks,
                IReadOnlyList<ProjectReferenceEdge> projectReferences,
                IReadOnlyList<string> conditionalItemPatterns,
                string intermediateOutputDirectory,
                bool hasUnresolvedIntermediateMacros)
            {
                ProjectPath = projectPath;
                ProjectDirectory = projectDirectory;
                Exists = exists;
                ParseSucceeded = parseSucceeded;
                HasUnresolvedTfmMacros = hasUnresolvedTfmMacros;
                DeclaredTargetFrameworks = declaredTargetFrameworks;
                ProjectReferences = projectReferences;
                ConditionalItemPatterns = conditionalItemPatterns;
                IntermediateOutputDirectory = intermediateOutputDirectory;
                HasUnresolvedIntermediateMacros = hasUnresolvedIntermediateMacros;
            }
        }

        private enum TfmFamily
        {
            Unknown,
            NetCoreApp,
            NetStandard,
            NetFramework
        }

        private readonly struct ParsedTfm
        {
            public TfmFamily Family { get; }
            public Version Version { get; }
            public string Platform { get; }
            public Version? PlatformVersion { get; }
            public string Raw { get; }

            public ParsedTfm(
                TfmFamily family,
                Version version,
                string platform,
                Version? platformVersion,
                string raw)
            {
                Family = family;
                Version = version;
                Platform = platform;
                PlatformVersion = platformVersion;
                Raw = raw;
            }
        }

        public static string NormalizeProjectPath(string projectFilePath)
        {
            if (string.IsNullOrWhiteSpace(projectFilePath))
            {
                return string.Empty;
            }

            string normalizedSeparators = projectFilePath
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);
            string fullPath = Path.GetFullPath(normalizedSeparators);
            return PathBoundary.ResolveSymlinksAlongExistingSegments(fullPath, out string resolved)
                ? resolved
                : fullPath;
        }

        public static bool CanBuildWithoutRestore(string projectFilePath)
        {
            return CanBuildWithoutRestore(projectFilePath, targetFramework: null, canonicalRoot: null);
        }

        public static bool CanBuildWithoutRestore(string projectFilePath, string? targetFramework)
        {
            return CanBuildWithoutRestore(projectFilePath, targetFramework, canonicalRoot: null);
        }

        internal static bool CanBuildWithoutRestore(string projectFilePath, string? targetFramework, string? canonicalRoot)
        {
            if (string.IsNullOrWhiteSpace(projectFilePath))
            {
                return false;
            }

            string rootPath;
            try
            {
                if (!string.IsNullOrEmpty(canonicalRoot))
                {
                    if (!PathBoundary.HasExtension(projectFilePath, ".csproj") ||
                        !PathBoundary.TryResolveConfinedPath(projectFilePath, canonicalRoot, out rootPath) ||
                        !PathBoundary.HasExtension(rootPath, ".csproj"))
                    {
                        return false;
                    }
                }
                else
                {
                    rootPath = NormalizeProjectPath(projectFilePath);
                }
            }
            catch
            {
                return false;
            }

            if (!File.Exists(rootPath))
            {
                return false;
            }

            var metadataCache = new Dictionary<string, ProjectMetadata>(PathComparer);
            var visited = new HashSet<string>(PathComparer);
            var queue = new Queue<string>();
            visited.Add(rootPath);
            queue.Enqueue(rootPath);

            while (queue.Count > 0)
            {
                string current = queue.Dequeue();
                ProjectMetadata meta = GetOrLoadMetadata(current, metadataCache);
                if (!meta.Exists || !meta.ParseSucceeded || meta.HasUnresolvedIntermediateMacros)
                {
                    return false;
                }

                if (!string.IsNullOrEmpty(canonicalRoot) &&
                    !PathBoundary.TryResolveConfinedPath(meta.IntermediateOutputDirectory, canonicalRoot, out _))
                {
                    return false;
                }

                string assetsPath = Path.Combine(meta.IntermediateOutputDirectory, "project.assets.json");
                if (!File.Exists(assetsPath))
                {
                    return false;
                }

                if (PathComparer.Equals(current, rootPath))
                {
                    if (!string.IsNullOrWhiteSpace(targetFramework))
                    {
                        if (!AssetsFileContainsTargetFramework(assetsPath, targetFramework.Trim()))
                        {
                            return false;
                        }
                    }
                    else if (meta.DeclaredTargetFrameworks.Count > 1)
                    {
                        foreach (string declaredTfm in meta.DeclaredTargetFrameworks)
                        {
                            if (!AssetsFileContainsTargetFramework(assetsPath, declaredTfm))
                            {
                                return false;
                            }
                        }
                    }
                }

                foreach (var edge in meta.ProjectReferences)
                {
                    if (!edge.BuildReference)
                    {
                        continue;
                    }

                    string targetRef = edge.TargetProjectPath;
                    if (!string.IsNullOrEmpty(canonicalRoot))
                    {
                        if (!PathBoundary.HasExtension(targetRef, ".csproj") ||
                            !PathBoundary.TryResolveConfinedPath(targetRef, canonicalRoot, out targetRef) ||
                            !PathBoundary.HasExtension(targetRef, ".csproj"))
                        {
                            return false;
                        }
                    }

                    if (string.IsNullOrEmpty(targetRef) || !File.Exists(targetRef))
                    {
                        return false;
                    }

                    if (visited.Add(targetRef))
                    {
                        queue.Enqueue(targetRef);
                    }
                }
            }

            return true;
        }

        private static bool AssetsFileContainsTargetFramework(string assetsPath, string targetFramework)
        {
            try
            {
                string content = File.ReadAllText(assetsPath);
                return content.Contains($"\"{targetFramework}\"", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static IReadOnlyList<string> GetDirectProjectReferences(string projectFilePath)
        {
            if (string.IsNullOrWhiteSpace(projectFilePath))
            {
                return Array.Empty<string>();
            }

            var cache = new Dictionary<string, ProjectMetadata>(PathComparer);
            var meta = GetOrLoadMetadata(NormalizeProjectPath(projectFilePath), cache);
            return meta.ProjectReferences
                .Where(e => e.BuildReference && !string.IsNullOrEmpty(e.TargetProjectPath))
                .Select(e => e.TargetProjectPath)
                .Distinct(PathComparer)
                .ToList();
        }

        public static ProjectVerificationPlan BuildVerificationPlan(
            IReadOnlyDictionary<string, List<PatchCandidate>> appliedByProject)
        {
            var metadataCache = new Dictionary<string, ProjectMetadata>(PathComparer);
            var orderedPatchedProjects = new List<string>();
            var patchesByNormalizedProject = new Dictionary<string, List<PatchCandidate>>(PathComparer);

            foreach (var kvp in appliedByProject)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key))
                {
                    continue;
                }

                string normPath = NormalizeProjectPath(kvp.Key);
                if (!patchesByNormalizedProject.TryGetValue(normPath, out var list))
                {
                    list = new List<PatchCandidate>();
                    patchesByNormalizedProject[normPath] = list;
                    orderedPatchedProjects.Add(normPath);
                }

                if (kvp.Value != null)
                {
                    list.AddRange(kvp.Value);
                }
            }

            // Discover full transitive ProjectReference graph starting from all patched projects
            var allReachableProjects = new HashSet<string>(PathComparer);
            foreach (string proj in orderedPatchedProjects)
            {
                CollectReachableProjects(proj, metadataCache, allReachableProjects);
            }

            // Compute transitive reference closure for every patched project
            var transitiveRefsByProject = new Dictionary<string, IReadOnlySet<string>>(PathComparer);
            foreach (string proj in orderedPatchedProjects)
            {
                var trans = new HashSet<string>(PathComparer);
                CollectTransitiveReferences(proj, metadataCache, trans);
                transitiveRefsByProject[proj] = trans;
            }

            // Determine which patched projects require standalone verification due to #if guards or conditional .csproj item rules
            var requiresStandalone = new HashSet<string>(PathComparer);
            foreach (string proj in orderedPatchedProjects)
            {
                var meta = GetOrLoadMetadata(proj, metadataCache);
                var patches = patchesByNormalizedProject[proj];
                if (RequiresStandaloneVerification(meta, patches))
                {
                    requiresStandalone.Add(proj);
                }
            }

            // For each candidate project D in orderedPatchedProjects, compute which upstream projects D builds transitively across compatible TFMs
            var compatiblyCoveredByDownstream = new Dictionary<string, HashSet<string>>(PathComparer);
            foreach (string downstream in orderedPatchedProjects)
            {
                compatiblyCoveredByDownstream[downstream] = ComputeCompatiblyBuiltUpstreams(downstream, metadataCache);
            }

            // A patched project U can be pruned if:
            // 1. U does not require standalone verification (#if guards or conditional platform item rules), AND
            // 2. There is another patched project D (not forming a mutual cycle that leaves both without a root) that transitively builds U across compatible TFMs.
            // Sort projects so downstream dependents are considered as roots before upstream dependencies.
            var patchedSet = new HashSet<string>(orderedPatchedProjects, PathComparer);
            var topoUpstreamFirst = TopologicalSortUpstreamFirst(orderedPatchedProjects, transitiveRefsByProject);

            // Process from most-downstream to most-upstream so maximal roots remain unpruned and cover the entire chain beneath them.
            var keptRootsSet = new HashSet<string>(PathComparer);
            var prunedSet = new HashSet<string>(PathComparer);

            for (int i = topoUpstreamFirst.Count - 1; i >= 0; i--)
            {
                string candidate = topoUpstreamFirst[i];
                if (requiresStandalone.Contains(candidate))
                {
                    keptRootsSet.Add(candidate);
                    continue;
                }

                bool coveredByKeptRoot = false;
                foreach (string keptRoot in keptRootsSet)
                {
                    if (!PathComparer.Equals(keptRoot, candidate) &&
                        compatiblyCoveredByDownstream.TryGetValue(keptRoot, out var covered) &&
                        covered.Contains(candidate))
                    {
                        coveredByKeptRoot = true;
                        break;
                    }
                }

                if (coveredByKeptRoot)
                {
                    prunedSet.Add(candidate);
                }
                else
                {
                    keptRootsSet.Add(candidate);
                }
            }

            // Order kept root projects upstream-first so if an unpruned upstream project (e.g. kept due to #if) fails,
            // it rolls back before a downstream root project is verified.
            var orderedRoots = topoUpstreamFirst
                .Where(p => keptRootsSet.Contains(p))
                .ToList();

            // For each root project R, record all patched projects in { R } U (pruned projects compatibly covered by R)
            // in upstream-first topological order for selective fallback verification.
            var subgraphByRoot = new Dictionary<string, IReadOnlyList<string>>(PathComparer);
            foreach (string root in orderedRoots)
            {
                var covered = compatiblyCoveredByDownstream[root];
                var subgraphMembers = topoUpstreamFirst
                    .Where(p => PathComparer.Equals(p, root) || (prunedSet.Contains(p) && covered.Contains(p)))
                    .ToList();
                subgraphByRoot[root] = subgraphMembers;
            }

            return new ProjectVerificationPlan(
                orderedRoots,
                prunedSet,
                subgraphByRoot,
                transitiveRefsByProject);
        }

        internal static bool RequiresStandaloneVerification(
            ProjectMetadata projectMeta,
            IReadOnlyList<PatchCandidate> patches)
        {
            if (!projectMeta.Exists || !projectMeta.ParseSucceeded || projectMeta.HasUnresolvedTfmMacros)
            {
                return true;
            }

            foreach (var patch in patches)
            {
                if (patch == null || string.IsNullOrWhiteSpace(patch.TargetFilePath))
                {
                    continue;
                }

                string fullTargetPath;
                try
                {
                    fullTargetPath = Path.GetFullPath(patch.TargetFilePath);
                }
                catch
                {
                    return true;
                }

                // 1. Check if patched file matches conditional/platform rules in .csproj (e.g. <Compile Remove="MainWindow.xaml.cs" />)
                if (MatchesAnyConditionalItemRule(projectMeta, fullTargetPath))
                {
                    return true;
                }

                // 2. Check if patched file (or generated code) uses #if / #elif preprocessor guards outside comments & literals
                if (File.Exists(fullTargetPath))
                {
                    try
                    {
                        string source = File.ReadAllText(fullTargetPath);
                        if (ContainsPreprocessorGuard(source))
                        {
                            return true;
                        }
                    }
                    catch
                    {
                        return true;
                    }
                }

                if (!string.IsNullOrWhiteSpace(patch.GeneratedCode) && ContainsPreprocessorGuard(patch.GeneratedCode))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool ContainsPreprocessorGuard(string source)
        {
            if (string.IsNullOrWhiteSpace(source) || !source.Contains('#'))
            {
                return false;
            }

            string masked = CSharpLexer.MaskCommentsAndLiterals(source, maskPreprocessorDirectives: false);
            return PreprocessorIfDirectiveRegex.IsMatch(masked);
        }

        private static bool MatchesAnyConditionalItemRule(ProjectMetadata meta, string fullTargetFilePath)
        {
            if (meta.ConditionalItemPatterns.Count == 0 || string.IsNullOrEmpty(meta.ProjectDirectory))
            {
                return false;
            }

            string relPath;
            try
            {
                relPath = Path.GetRelativePath(meta.ProjectDirectory, fullTargetFilePath);
            }
            catch
            {
                return false;
            }

            string normRel = NormalizeGlobPath(relPath);
            string? xamlCounterpart = null;
            if (normRel.EndsWith(".xaml.cs", StringComparison.OrdinalIgnoreCase))
            {
                xamlCounterpart = normRel.Substring(0, normRel.Length - 3);
            }

            foreach (string rawPattern in meta.ConditionalItemPatterns)
            {
                if (MatchesMsBuildPattern(normRel, rawPattern))
                {
                    return true;
                }

                if (xamlCounterpart != null && MatchesMsBuildPattern(xamlCounterpart, rawPattern))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool MatchesMsBuildPattern(string normalizedRelativeFilePath, string rawPattern)
        {
            if (string.IsNullOrWhiteSpace(rawPattern) || string.IsNullOrWhiteSpace(normalizedRelativeFilePath))
            {
                return false;
            }

            string pattern = NormalizeGlobPath(rawPattern);
            if (string.IsNullOrEmpty(pattern))
            {
                return false;
            }

            StringComparison cmp = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.OrdinalIgnoreCase; // MSBuild item globs in .csproj commonly ignore case or match Windows-authored casing

            if (!pattern.Contains('*') && !pattern.Contains('?'))
            {
                return string.Equals(normalizedRelativeFilePath, pattern, cmp);
            }

            var regexBuilder = new StringBuilder("^");
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '*')
                {
                    if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                    {
                        i++;
                        if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                        {
                            i++;
                            regexBuilder.Append("(?:.*/)?");
                        }
                        else
                        {
                            regexBuilder.Append(".*");
                        }
                    }
                    else
                    {
                        regexBuilder.Append("[^/]*");
                    }
                }
                else if (c == '?')
                {
                    regexBuilder.Append("[^/]");
                }
                else
                {
                    regexBuilder.Append(Regex.Escape(c.ToString()));
                }
            }
            regexBuilder.Append('$');

            return Regex.IsMatch(normalizedRelativeFilePath, regexBuilder.ToString(), RegexOptions.IgnoreCase);
        }

        private static string NormalizeGlobPath(string path)
        {
            string s = path.Trim().Replace('\\', '/');
            while (s.StartsWith("./", StringComparison.Ordinal))
            {
                s = s.Substring(2);
            }
            return s;
        }

        private static HashSet<string> ComputeCompatiblyBuiltUpstreams(
            string rootProjectPath,
            Dictionary<string, ProjectMetadata> metadataCache)
        {
            var result = new HashSet<string>(PathComparer);
            ProjectMetadata rootMeta = GetOrLoadMetadata(rootProjectPath, metadataCache);
            if (!rootMeta.Exists ||
                !rootMeta.ParseSucceeded ||
                rootMeta.HasUnresolvedTfmMacros ||
                rootMeta.DeclaredTargetFrameworks.Count == 0)
            {
                return result;
            }

            // Track active TFMs propagated to each project; only mark an upstream project as compatibly built
            // when EVERY active TFM of its referencing parent resolves a compatible TFM on the child.
            var activeTfmsByProject = new Dictionary<string, HashSet<string>>(PathComparer);
            var initialTfms = new HashSet<string>(rootMeta.DeclaredTargetFrameworks, StringComparer.OrdinalIgnoreCase);
            activeTfmsByProject[rootProjectPath] = initialTfms;

            var queue = new Queue<string>();
            queue.Enqueue(rootProjectPath);

            while (queue.Count > 0)
            {
                string parentPath = queue.Dequeue();
                ProjectMetadata parentMeta = GetOrLoadMetadata(parentPath, metadataCache);
                if (!activeTfmsByProject.TryGetValue(parentPath, out var parentActiveTfms) || parentActiveTfms.Count == 0)
                {
                    continue;
                }

                foreach (var edge in parentMeta.ProjectReferences)
                {
                    if (!edge.BuildReference || !edge.ReferenceOutputAssembly)
                    {
                        continue;
                    }

                    // If ProjectReference has a condition restricting TargetFramework, ensure it applies to ALL active parent TFMs
                    if (!EdgeAppliesToAllTargetFrameworks(edge.Condition, parentActiveTfms))
                    {
                        continue;
                    }

                    string childPath = edge.TargetProjectPath;
                    if (PathComparer.Equals(childPath, rootProjectPath))
                    {
                        continue;
                    }

                    ProjectMetadata childMeta = GetOrLoadMetadata(childPath, metadataCache);
                    if (!childMeta.Exists ||
                        !childMeta.ParseSucceeded ||
                        childMeta.HasUnresolvedTfmMacros ||
                        childMeta.DeclaredTargetFrameworks.Count == 0)
                    {
                        continue;
                    }

                    var resolvedChildTfms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    bool allParentTfmsCompatible = true;

                    if (!string.IsNullOrWhiteSpace(edge.SetTargetFramework))
                    {
                        string? forcedTfm = ParseSetTargetFrameworkValue(edge.SetTargetFramework!);
                        if (!string.IsNullOrEmpty(forcedTfm) &&
                            childMeta.DeclaredTargetFrameworks.Contains(forcedTfm, StringComparer.OrdinalIgnoreCase))
                        {
                            resolvedChildTfms.Add(forcedTfm!);
                        }
                        else
                        {
                            allParentTfmsCompatible = false;
                        }
                    }
                    else
                    {
                        foreach (string parentTfm in parentActiveTfms)
                        {
                            string? selected = TryResolveNearestCompatibleTfm(parentTfm, childMeta.DeclaredTargetFrameworks);
                            if (string.IsNullOrEmpty(selected))
                            {
                                allParentTfmsCompatible = false;
                                break;
                            }
                            resolvedChildTfms.Add(selected!);
                        }
                    }

                    if (!allParentTfmsCompatible || resolvedChildTfms.Count == 0)
                    {
                        continue;
                    }

                    result.Add(childPath);

                    if (!activeTfmsByProject.TryGetValue(childPath, out var existingChildTfms))
                    {
                        existingChildTfms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        activeTfmsByProject[childPath] = existingChildTfms;
                    }

                    int beforeCount = existingChildTfms.Count;
                    foreach (string cTfm in resolvedChildTfms)
                    {
                        existingChildTfms.Add(cTfm);
                    }

                    if (existingChildTfms.Count > beforeCount)
                    {
                        queue.Enqueue(childPath);
                    }
                }
            }

            return result;
        }

        private static bool EdgeAppliesToAllTargetFrameworks(string? condition, IEnumerable<string> activeTfms)
        {
            if (string.IsNullOrWhiteSpace(condition))
            {
                return true;
            }

            if (!condition.Contains("TargetFramework", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Simple equality check support: '$(TargetFramework)' == 'net8.0'
            var eqMatch = Regex.Match(
                condition,
                @"^\s*'\$\(TargetFramework\)'\s*==\s*'(?<tfm>[^']+)'\s*$",
                RegexOptions.IgnoreCase);
            if (eqMatch.Success)
            {
                string requiredTfm = eqMatch.Groups["tfm"].Value.Trim();
                return activeTfms.All(t => string.Equals(t, requiredTfm, StringComparison.OrdinalIgnoreCase));
            }

            // Conservative fallback for complex TargetFramework conditions on ProjectReference
            return false;
        }

        private static string? ParseSetTargetFrameworkValue(string setTargetFramework)
        {
            foreach (string segment in setTargetFramework.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = segment.IndexOf('=');
                if (eq > 0)
                {
                    string key = segment.Substring(0, eq).Trim();
                    string val = segment.Substring(eq + 1).Trim();
                    if (key.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(val))
                    {
                        return val;
                    }
                }
            }
            return null;
        }

        internal static string? TryResolveNearestCompatibleTfm(
            string consumerTfmRaw,
            IReadOnlyList<string> candidateUpstreamTfms)
        {
            if (!TryParseTfm(consumerTfmRaw, out ParsedTfm consumer))
            {
                return null;
            }

            ParsedTfm? bestMatch = null;
            int bestPriority = -1;

            foreach (string rawCandidate in candidateUpstreamTfms)
            {
                if (!TryParseTfm(rawCandidate, out ParsedTfm candidate))
                {
                    continue;
                }

                if (!IsTfmCompatible(consumer, candidate, out int familyPriority))
                {
                    continue;
                }

                if (bestMatch == null)
                {
                    bestMatch = candidate;
                    bestPriority = familyPriority;
                    continue;
                }

                // Prefer exact/higher family match (e.g. NetCoreApp over NetStandard),
                // then matching platform suffix (e.g. net8.0-windows over net8.0 when consumer is net8.0-windows),
                // then highest framework version, then highest platform version.
                if (familyPriority > bestPriority)
                {
                    bestMatch = candidate;
                    bestPriority = familyPriority;
                    continue;
                }

                if (familyPriority == bestPriority)
                {
                    bool candHasPlatform = !string.IsNullOrEmpty(candidate.Platform);
                    bool bestHasPlatform = !string.IsNullOrEmpty(bestMatch.Value.Platform);

                    if (candHasPlatform != bestHasPlatform)
                    {
                        if (candHasPlatform)
                        {
                            bestMatch = candidate;
                        }
                        continue;
                    }

                    int verCmp = candidate.Version.CompareTo(bestMatch.Value.Version);
                    if (verCmp > 0)
                    {
                        bestMatch = candidate;
                        continue;
                    }

                    if (verCmp == 0 && candHasPlatform)
                    {
                        Version candPlatVer = candidate.PlatformVersion ?? new Version(0, 0);
                        Version bestPlatVer = bestMatch.Value.PlatformVersion ?? new Version(0, 0);
                        if (candPlatVer.CompareTo(bestPlatVer) > 0)
                        {
                            bestMatch = candidate;
                        }
                    }
                }
            }

            return bestMatch?.Raw;
        }

        private static bool IsTfmCompatible(ParsedTfm consumer, ParsedTfm dependency, out int priority)
        {
            priority = 0;

            if (consumer.Family == TfmFamily.NetCoreApp)
            {
                if (dependency.Family == TfmFamily.NetCoreApp)
                {
                    if (consumer.Version < dependency.Version)
                    {
                        return false;
                    }

                    if (!IsPlatformCompatible(consumer, dependency))
                    {
                        return false;
                    }

                    priority = 3;
                    return true;
                }

                if (dependency.Family == TfmFamily.NetStandard)
                {
                    Version maxStandard = consumer.Version >= new Version(3, 0)
                        ? new Version(2, 1)
                        : new Version(2, 0);
                    if (dependency.Version <= maxStandard)
                    {
                        priority = 2;
                        return true;
                    }
                }

                return false;
            }

            if (consumer.Family == TfmFamily.NetFramework)
            {
                if (dependency.Family == TfmFamily.NetFramework)
                {
                    if (consumer.Version >= dependency.Version)
                    {
                        priority = 3;
                        return true;
                    }
                    return false;
                }

                if (dependency.Family == TfmFamily.NetStandard)
                {
                    if (consumer.Version >= new Version(4, 6, 1) && dependency.Version <= new Version(2, 0))
                    {
                        priority = 2;
                        return true;
                    }
                    return false;
                }

                return false;
            }

            if (consumer.Family == TfmFamily.NetStandard)
            {
                if (dependency.Family == TfmFamily.NetStandard && consumer.Version >= dependency.Version)
                {
                    priority = 3;
                    return true;
                }
                return false;
            }

            return false;
        }

        private static bool IsPlatformCompatible(ParsedTfm consumer, ParsedTfm dependency)
        {
            if (string.IsNullOrEmpty(dependency.Platform))
            {
                return true;
            }

            if (!string.Equals(consumer.Platform, dependency.Platform, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (dependency.PlatformVersion != null && consumer.PlatformVersion != null)
            {
                return consumer.PlatformVersion >= dependency.PlatformVersion;
            }

            return true;
        }

        private static bool TryParseTfm(string rawTfm, out ParsedTfm parsed)
        {
            parsed = default;
            if (string.IsNullOrWhiteSpace(rawTfm))
            {
                return false;
            }

            string trimmed = rawTfm.Trim();
            if (trimmed.Contains("$("))
            {
                return false;
            }

            string lower = trimmed.ToLowerInvariant();

            if (lower.StartsWith("netstandard", StringComparison.Ordinal))
            {
                string verStr = lower.Substring("netstandard".Length);
                if (Version.TryParse(verStr, out Version? v) && v != null)
                {
                    parsed = new ParsedTfm(TfmFamily.NetStandard, v, string.Empty, null, trimmed);
                    return true;
                }
                return false;
            }

            if (lower.StartsWith("netcoreapp", StringComparison.Ordinal))
            {
                string verStr = lower.Substring("netcoreapp".Length);
                if (Version.TryParse(verStr, out Version? v) && v != null)
                {
                    parsed = new ParsedTfm(TfmFamily.NetCoreApp, v, string.Empty, null, trimmed);
                    return true;
                }
                return false;
            }

            if (lower.StartsWith("net", StringComparison.Ordinal))
            {
                string rest = lower.Substring(3);
                if (string.IsNullOrEmpty(rest))
                {
                    return false;
                }

                int dashIdx = rest.IndexOf('-');
                string fwPart = dashIdx >= 0 ? rest.Substring(0, dashIdx) : rest;
                string platPart = dashIdx >= 0 ? rest.Substring(dashIdx + 1) : string.Empty;

                // net5.0, net6.0, net8.0, net10.0 (contains '.')
                if (fwPart.Contains('.'))
                {
                    if (!Version.TryParse(fwPart, out Version? coreVer) || coreVer == null)
                    {
                        return false;
                    }

                    string platformName = string.Empty;
                    Version? platformVer = null;
                    if (!string.IsNullOrEmpty(platPart))
                    {
                        var platMatch = Regex.Match(platPart, @"^(?<name>[a-z]+)(?<ver>\d+(?:\.\d+)+)?$");
                        if (!platMatch.Success)
                        {
                            return false;
                        }

                        platformName = platMatch.Groups["name"].Value;
                        if (platMatch.Groups["ver"].Success &&
                            Version.TryParse(platMatch.Groups["ver"].Value, out Version? pv))
                        {
                            platformVer = pv;
                        }
                    }

                    parsed = new ParsedTfm(TfmFamily.NetCoreApp, coreVer, platformName, platformVer, trimmed);
                    return true;
                }

                // Classic .NET Framework moniker: net48, net472, net461, net45
                if (dashIdx < 0 && fwPart.All(char.IsDigit) && fwPart.Length >= 2 && fwPart.Length <= 3)
                {
                    int major = fwPart[0] - '0';
                    int minor = fwPart[1] - '0';
                    int build = fwPart.Length == 3 ? (fwPart[2] - '0') : 0;
                    Version fxVer = fwPart.Length == 3
                        ? new Version(major, minor, build)
                        : new Version(major, minor);
                    parsed = new ParsedTfm(TfmFamily.NetFramework, fxVer, "windows", null, trimmed);
                    return true;
                }
            }

            return false;
        }

        private static List<string> TopologicalSortUpstreamFirst(
            IReadOnlyList<string> projects,
            IReadOnlyDictionary<string, IReadOnlySet<string>> transitiveRefsByProject)
        {
            var projectSet = new HashSet<string>(projects, PathComparer);
            var indexMap = new Dictionary<string, int>(PathComparer);
            for (int i = 0; i < projects.Count; i++)
            {
                indexMap[projects[i]] = i;
            }

            // Upstream dependency U must appear BEFORE downstream dependent D if D transitively references U
            var inDegree = new Dictionary<string, int>(PathComparer);
            var dependentsOf = new Dictionary<string, List<string>>(PathComparer);
            foreach (string p in projects)
            {
                inDegree[p] = 0;
                dependentsOf[p] = new List<string>();
            }

            foreach (string downstream in projects)
            {
                if (!transitiveRefsByProject.TryGetValue(downstream, out var refs))
                {
                    continue;
                }

                foreach (string upstream in refs)
                {
                    if (!PathComparer.Equals(downstream, upstream) && projectSet.Contains(upstream))
                    {
                        dependentsOf[upstream].Add(downstream);
                        inDegree[downstream]++;
                    }
                }
            }

            var ready = new SortedSet<int>();
            foreach (string p in projects)
            {
                if (inDegree[p] == 0)
                {
                    ready.Add(indexMap[p]);
                }
            }

            var result = new List<string>(projects.Count);
            var emitted = new HashSet<string>(PathComparer);

            while (ready.Count > 0)
            {
                int nextIdx = ready.Min;
                ready.Remove(nextIdx);
                string current = projects[nextIdx];
                if (!emitted.Add(current))
                {
                    continue;
                }

                result.Add(current);

                foreach (string dep in dependentsOf[current])
                {
                    inDegree[dep]--;
                    if (inDegree[dep] == 0)
                    {
                        ready.Add(indexMap[dep]);
                    }
                }
            }

            // Cycle fallback: append any remaining projects in original input order
            foreach (string p in projects)
            {
                if (emitted.Add(p))
                {
                    result.Add(p);
                }
            }

            return result;
        }

        private static void CollectReachableProjects(
            string projectPath,
            Dictionary<string, ProjectMetadata> metadataCache,
            HashSet<string> visited)
        {
            if (!visited.Add(projectPath))
            {
                return;
            }

            ProjectMetadata meta = GetOrLoadMetadata(projectPath, metadataCache);
            foreach (var edge in meta.ProjectReferences)
            {
                if (edge.BuildReference && !string.IsNullOrEmpty(edge.TargetProjectPath))
                {
                    CollectReachableProjects(edge.TargetProjectPath, metadataCache, visited);
                }
            }
        }

        private static void CollectTransitiveReferences(
            string projectPath,
            Dictionary<string, ProjectMetadata> metadataCache,
            HashSet<string> accumulator)
        {
            var meta = GetOrLoadMetadata(projectPath, metadataCache);
            foreach (var edge in meta.ProjectReferences)
            {
                if (!edge.BuildReference || string.IsNullOrEmpty(edge.TargetProjectPath))
                {
                    continue;
                }

                if (!PathComparer.Equals(edge.TargetProjectPath, projectPath) &&
                    accumulator.Add(edge.TargetProjectPath))
                {
                    CollectTransitiveReferences(edge.TargetProjectPath, metadataCache, accumulator);
                }
            }
        }

        private static ProjectMetadata GetOrLoadMetadata(
            string normalizedProjectPath,
            Dictionary<string, ProjectMetadata> cache)
        {
            if (cache.TryGetValue(normalizedProjectPath, out var existing))
            {
                return existing;
            }

            var loaded = LoadProjectMetadata(normalizedProjectPath);
            cache[normalizedProjectPath] = loaded;
            return loaded;
        }

        private static ProjectMetadata LoadProjectMetadata(string normalizedProjectPath)
        {
            string projectDir = Path.GetDirectoryName(normalizedProjectPath) ?? string.Empty;
            string defaultIntermediateDir = Path.Combine(projectDir, "obj");

            if (!File.Exists(normalizedProjectPath))
            {
                return new ProjectMetadata(
                    normalizedProjectPath,
                    projectDir,
                    exists: false,
                    parseSucceeded: false,
                    hasUnresolvedTfmMacros: false,
                    Array.Empty<string>(),
                    Array.Empty<ProjectReferenceEdge>(),
                    Array.Empty<string>(),
                    defaultIntermediateDir,
                    hasUnresolvedIntermediateMacros: false);
            }

            try
            {
                XDocument doc = XDocument.Load(normalizedProjectPath);
                var declaredTfms = new List<string>();
                var seenTfms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool hasUnresolvedTfmMacros = false;
                string? customBaseIntermediatePath = null;
                bool hasUnresolvedIntermediateMacros = false;

                foreach (var prop in doc.Descendants())
                {
                    string localName = prop.Name.LocalName;
                    if (localName.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase) ||
                        localName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase))
                    {
                        // Ignore WPF temporary project fallback property (<TargetFramework Condition="'$(_WpfTempProject)' == 'true'...">)
                        // when normal TargetFrameworks is evaluated, though deduplication handles overlap cleanly.
                        string? cond = prop.Attribute("Condition")?.Value;
                        if (!string.IsNullOrEmpty(cond) &&
                            cond.Contains("'$(_WpfTempProject)' == 'true'", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        string rawVal = prop.Value.Trim();
                        if (string.IsNullOrEmpty(rawVal))
                        {
                            continue;
                        }

                        if (rawVal.Contains("$("))
                        {
                            hasUnresolvedTfmMacros = true;
                            continue;
                        }

                        foreach (string tfm in rawVal.Split(';', StringSplitOptions.RemoveEmptyEntries))
                        {
                            string cleanTfm = tfm.Trim();
                            if (!string.IsNullOrEmpty(cleanTfm) && seenTfms.Add(cleanTfm))
                            {
                                declaredTfms.Add(cleanTfm);
                            }
                        }
                    }
                    else if (localName.Equals("BaseIntermediateOutputPath", StringComparison.OrdinalIgnoreCase))
                    {
                        string rawIntermediate = prop.Value.Trim();
                        if (!string.IsNullOrEmpty(rawIntermediate))
                        {
                            if (rawIntermediate.Contains("$("))
                            {
                                hasUnresolvedIntermediateMacros = true;
                            }
                            else
                            {
                                customBaseIntermediatePath = rawIntermediate;
                            }
                        }
                    }
                }

                var edges = new List<ProjectReferenceEdge>();
                var conditionalPatterns = new List<string>();

                foreach (var elem in doc.Descendants())
                {
                    string localName = elem.Name.LocalName;
                    if (localName.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase))
                    {
                        string? include = elem.Attribute("Include")?.Value
                            ?? elem.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("Include", StringComparison.OrdinalIgnoreCase))?.Value;

                        if (string.IsNullOrWhiteSpace(include))
                        {
                            continue;
                        }

                        string normalizedInclude = include!
                            .Trim()
                            .Replace('\\', Path.DirectorySeparatorChar)
                            .Replace('/', Path.DirectorySeparatorChar);

                        string resolvedRefPath = Path.IsPathRooted(normalizedInclude)
                            ? NormalizeProjectPath(normalizedInclude)
                            : NormalizeProjectPath(Path.Combine(projectDir, normalizedInclude));

                        bool buildRef = ReadBoolMetadata(elem, "BuildReference", defaultValue: true);
                        bool refOutput = ReadBoolMetadata(elem, "ReferenceOutputAssembly", defaultValue: true);
                        string? setTfm = ReadStringMetadata(elem, "SetTargetFramework");
                        string? effectiveCondition = GetEffectiveCondition(elem);

                        edges.Add(new ProjectReferenceEdge(
                            resolvedRefPath,
                            buildRef,
                            refOutput,
                            setTfm,
                            effectiveCondition));
                    }
                    else if (localName.Equals("Compile", StringComparison.OrdinalIgnoreCase) ||
                             localName.Equals("Page", StringComparison.OrdinalIgnoreCase) ||
                             localName.Equals("ApplicationDefinition", StringComparison.OrdinalIgnoreCase))
                    {
                        bool hasCondition = HasAnyAncestorOrSelfCondition(elem);
                        string? removeAttr = elem.Attribute("Remove")?.Value;

                        // Record all Remove patterns (conditional or unconditional) and conditional Include/Update patterns
                        if (!string.IsNullOrWhiteSpace(removeAttr))
                        {
                            AddSplitPatterns(removeAttr!, conditionalPatterns);
                        }

                        if (hasCondition)
                        {
                            string? includeAttr = elem.Attribute("Include")?.Value;
                            string? updateAttr = elem.Attribute("Update")?.Value;
                            if (!string.IsNullOrWhiteSpace(includeAttr))
                            {
                                AddSplitPatterns(includeAttr!, conditionalPatterns);
                            }
                            if (!string.IsNullOrWhiteSpace(updateAttr))
                            {
                                AddSplitPatterns(updateAttr!, conditionalPatterns);
                            }
                        }
                    }
                }

                string intermediateDir = defaultIntermediateDir;
                if (!string.IsNullOrEmpty(customBaseIntermediatePath))
                {
                    string normInter = customBaseIntermediatePath!
                        .Replace('\\', Path.DirectorySeparatorChar)
                        .Replace('/', Path.DirectorySeparatorChar);
                    intermediateDir = Path.IsPathRooted(normInter)
                        ? Path.GetFullPath(normInter)
                        : Path.GetFullPath(Path.Combine(projectDir, normInter));
                }

                return new ProjectMetadata(
                    normalizedProjectPath,
                    projectDir,
                    exists: true,
                    parseSucceeded: true,
                    hasUnresolvedTfmMacros,
                    declaredTfms,
                    edges,
                    conditionalPatterns,
                    intermediateDir,
                    hasUnresolvedIntermediateMacros);
            }
            catch
            {
                return new ProjectMetadata(
                    normalizedProjectPath,
                    projectDir,
                    exists: true,
                    parseSucceeded: false,
                    hasUnresolvedTfmMacros: true,
                    Array.Empty<string>(),
                    Array.Empty<ProjectReferenceEdge>(),
                    Array.Empty<string>(),
                    defaultIntermediateDir,
                    hasUnresolvedIntermediateMacros: true);
            }
        }

        private static void AddSplitPatterns(string rawSpec, List<string> target)
        {
            foreach (string part in rawSpec.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = part.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    target.Add(trimmed);
                }
            }
        }

        private static bool HasAnyAncestorOrSelfCondition(XElement element)
        {
            XElement? cur = element;
            while (cur != null)
            {
                if (cur.Attribute("Condition") != null ||
                    cur.Name.LocalName.Equals("When", StringComparison.OrdinalIgnoreCase) ||
                    cur.Name.LocalName.Equals("Otherwise", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                cur = cur.Parent;
            }
            return false;
        }

        private static string? GetEffectiveCondition(XElement element)
        {
            var conditions = new List<string>();
            XElement? cur = element;
            while (cur != null)
            {
                string? cond = cur.Attribute("Condition")?.Value;
                if (!string.IsNullOrWhiteSpace(cond))
                {
                    conditions.Add(cond!.Trim());
                }
                cur = cur.Parent;
            }

            if (conditions.Count == 0)
            {
                return null;
            }

            return conditions.Count == 1 ? conditions[0] : string.Join(" and ", conditions);
        }

        private static bool ReadBoolMetadata(XElement item, string metadataName, bool defaultValue)
        {
            string? raw = ReadStringMetadata(item, metadataName);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return defaultValue;
            }

            if (bool.TryParse(raw.Trim(), out bool parsed))
            {
                return parsed;
            }

            return defaultValue;
        }

        private static string? ReadStringMetadata(XElement item, string metadataName)
        {
            var attr = item.Attributes()
                .FirstOrDefault(a => a.Name.LocalName.Equals(metadataName, StringComparison.OrdinalIgnoreCase));
            if (attr != null)
            {
                return attr.Value;
            }

            var child = item.Elements()
                .FirstOrDefault(e => e.Name.LocalName.Equals(metadataName, StringComparison.OrdinalIgnoreCase));
            return child?.Value;
        }
    }
}
