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
            public bool HasUnresolvedPathMacros { get; }

            public ProjectReferenceEdge(
                string targetProjectPath,
                bool buildReference,
                bool referenceOutputAssembly,
                string? setTargetFramework,
                string? condition,
                bool hasUnresolvedPathMacros = false)
            {
                TargetProjectPath = targetProjectPath;
                BuildReference = buildReference;
                ReferenceOutputAssembly = referenceOutputAssembly;
                SetTargetFramework = setTargetFramework;
                Condition = condition;
                HasUnresolvedPathMacros = hasUnresolvedPathMacros;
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
            return CanBuildWithoutRestore(projectFilePath, canonicalRoot: null);
        }

        internal static bool CanBuildWithoutRestore(string projectFilePath, string? canonicalRoot)
        {
            if (string.IsNullOrWhiteSpace(projectFilePath))
            {
                return false;
            }

            string? effectiveCanonicalRoot = null;
            if (!string.IsNullOrWhiteSpace(canonicalRoot))
            {
                if (!PathBoundary.TryNormalizeProjectRoot(canonicalRoot, out string normalizedRoot))
                {
                    return false;
                }
                effectiveCanonicalRoot = normalizedRoot;
            }

            string rootPath;
            try
            {
                if (!string.IsNullOrEmpty(effectiveCanonicalRoot))
                {
                    if (!PathBoundary.HasExtension(projectFilePath, ".csproj") ||
                        !PathBoundary.TryResolveConfinedPath(projectFilePath, effectiveCanonicalRoot, out rootPath) ||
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
                ProjectMetadata meta = GetOrLoadMetadata(current, metadataCache, effectiveCanonicalRoot);
                if (!meta.Exists || !meta.ParseSucceeded || meta.HasUnresolvedIntermediateMacros)
                {
                    return false;
                }

                if (!string.IsNullOrEmpty(effectiveCanonicalRoot) &&
                    !PathBoundary.TryResolveConfinedPath(meta.IntermediateOutputDirectory, effectiveCanonicalRoot, out _))
                {
                    return false;
                }

                string assetsPath = Path.Combine(meta.IntermediateOutputDirectory, "project.assets.json");
                if (!File.Exists(assetsPath))
                {
                    return false;
                }

                foreach (var edge in meta.ProjectReferences)
                {
                    if (!edge.BuildReference)
                    {
                        continue;
                    }

                    if (edge.HasUnresolvedPathMacros)
                    {
                        return false;
                    }

                    string targetRef = edge.TargetProjectPath;
                    if (!string.IsNullOrEmpty(effectiveCanonicalRoot))
                    {
                        if (!PathBoundary.HasExtension(targetRef, ".csproj") ||
                            !PathBoundary.TryResolveConfinedPath(targetRef, effectiveCanonicalRoot, out targetRef) ||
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

        public static IReadOnlyList<string> GetDirectProjectReferences(string projectFilePath)
        {
            return GetDirectProjectReferences(projectFilePath, canonicalRoot: null);
        }

        internal static IReadOnlyList<string> GetDirectProjectReferences(string projectFilePath, string? canonicalRoot)
        {
            if (string.IsNullOrWhiteSpace(projectFilePath))
            {
                return Array.Empty<string>();
            }

            string? effectiveCanonicalRoot = null;
            if (!string.IsNullOrWhiteSpace(canonicalRoot))
            {
                if (!PathBoundary.TryNormalizeProjectRoot(canonicalRoot, out string normalizedRoot))
                {
                    return Array.Empty<string>();
                }
                effectiveCanonicalRoot = normalizedRoot;
            }

            string normalizedPath;
            if (!string.IsNullOrEmpty(effectiveCanonicalRoot))
            {
                if (!PathBoundary.HasExtension(projectFilePath, ".csproj") ||
                    !PathBoundary.TryResolveConfinedPath(projectFilePath, effectiveCanonicalRoot, out normalizedPath) ||
                    !PathBoundary.HasExtension(normalizedPath, ".csproj"))
                {
                    return Array.Empty<string>();
                }
            }
            else
            {
                normalizedPath = NormalizeProjectPath(projectFilePath);
            }

            var cache = new Dictionary<string, ProjectMetadata>(PathComparer);
            var meta = GetOrLoadMetadata(normalizedPath, cache, effectiveCanonicalRoot);
            var results = new List<string>();
            var seen = new HashSet<string>(PathComparer);

            foreach (var edge in meta.ProjectReferences)
            {
                if (!edge.BuildReference || edge.HasUnresolvedPathMacros || string.IsNullOrEmpty(edge.TargetProjectPath))
                {
                    continue;
                }

                string targetPath = edge.TargetProjectPath;
                if (!string.IsNullOrEmpty(effectiveCanonicalRoot))
                {
                    if (!PathBoundary.HasExtension(targetPath, ".csproj") ||
                        !PathBoundary.TryResolveConfinedPath(targetPath, effectiveCanonicalRoot, out targetPath) ||
                        !PathBoundary.HasExtension(targetPath, ".csproj"))
                    {
                        continue;
                    }
                }

                if (!PathComparer.Equals(targetPath, normalizedPath) && seen.Add(targetPath))
                {
                    results.Add(targetPath);
                }
            }

            return results;
        }

        public static ProjectVerificationPlan BuildVerificationPlan(
            IReadOnlyDictionary<string, List<PatchCandidate>> appliedByProject)
        {
            return BuildVerificationPlan(appliedByProject, canonicalRoot: null);
        }

        internal static ProjectVerificationPlan BuildVerificationPlan(
            IReadOnlyDictionary<string, List<PatchCandidate>> appliedByProject,
            string? canonicalRoot)
        {
            string? effectiveCanonicalRoot = null;
            if (!string.IsNullOrWhiteSpace(canonicalRoot) &&
                PathBoundary.TryNormalizeProjectRoot(canonicalRoot, out string normalizedRoot))
            {
                effectiveCanonicalRoot = normalizedRoot;
            }

            var metadataCache = new Dictionary<string, ProjectMetadata>(PathComparer);
            var orderedPatchedProjects = new List<string>();
            var patchesByNormalizedProject = new Dictionary<string, List<PatchCandidate>>(PathComparer);

            foreach (var kvp in appliedByProject)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key))
                {
                    continue;
                }

                string normPath;
                if (!string.IsNullOrEmpty(effectiveCanonicalRoot))
                {
                    if (!PathBoundary.HasExtension(kvp.Key, ".csproj") ||
                        !PathBoundary.TryResolveConfinedPath(kvp.Key, effectiveCanonicalRoot, out normPath) ||
                        !PathBoundary.HasExtension(normPath, ".csproj"))
                    {
                        continue;
                    }
                    normPath = NormalizeProjectPath(normPath);
                }
                else
                {
                    normPath = NormalizeProjectPath(kvp.Key);
                }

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
                CollectReachableProjects(proj, metadataCache, allReachableProjects, effectiveCanonicalRoot);
            }

            // Compute transitive reference closure for every patched project
            var transitiveRefsByProject = new Dictionary<string, IReadOnlySet<string>>(PathComparer);
            foreach (string proj in orderedPatchedProjects)
            {
                var trans = new HashSet<string>(PathComparer);
                CollectTransitiveReferences(proj, metadataCache, trans, effectiveCanonicalRoot);
                transitiveRefsByProject[proj] = trans;
            }

            // Determine which patched projects require standalone verification due to #if guards or conditional .csproj item rules
            var requiresStandalone = new HashSet<string>(PathComparer);
            foreach (string proj in orderedPatchedProjects)
            {
                var meta = GetOrLoadMetadata(proj, metadataCache, effectiveCanonicalRoot);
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
                compatiblyCoveredByDownstream[downstream] = ComputeCompatiblyBuiltUpstreams(downstream, metadataCache, effectiveCanonicalRoot);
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

            string masked = CSharpLexer.MaskCommentsAndLiterals(source);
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
            Dictionary<string, ProjectMetadata> metadataCache,
            string? canonicalRoot = null)
        {
            var result = new HashSet<string>(PathComparer);
            ProjectMetadata rootMeta = GetOrLoadMetadata(rootProjectPath, metadataCache, canonicalRoot);
            if (!rootMeta.Exists ||
                !rootMeta.ParseSucceeded ||
                rootMeta.HasUnresolvedTfmMacros ||
                rootMeta.DeclaredTargetFrameworks.Count == 0)
            {
                return result;
            }

            // Track active TFMs propagated to each project; only mark an upstream project as compatibly built
            // when EVERY active TFM of its referencing parent resolves a compatible TFM on the child AND
            // the accumulated active TFMs on the child cover ALL of childMeta.DeclaredTargetFrameworks.
            var activeTfmsByProject = new Dictionary<string, HashSet<string>>(PathComparer);
            var initialTfms = new HashSet<string>(rootMeta.DeclaredTargetFrameworks, StringComparer.OrdinalIgnoreCase);
            activeTfmsByProject[rootProjectPath] = initialTfms;

            var queue = new Queue<string>();
            queue.Enqueue(rootProjectPath);

            while (queue.Count > 0)
            {
                string parentPath = queue.Dequeue();
                ProjectMetadata parentMeta = GetOrLoadMetadata(parentPath, metadataCache, canonicalRoot);
                if (!activeTfmsByProject.TryGetValue(parentPath, out var parentActiveTfms) || parentActiveTfms.Count == 0)
                {
                    continue;
                }

                foreach (var edge in parentMeta.ProjectReferences)
                {
                    if (!edge.BuildReference || !edge.ReferenceOutputAssembly || edge.HasUnresolvedPathMacros)
                    {
                        continue;
                    }

                    // Ensure any ProjectReference Condition is strictly verified and holds for ALL active parent TFMs
                    if (!EdgeAppliesToAllTargetFrameworks(edge.Condition, parentActiveTfms))
                    {
                        continue;
                    }

                    string childPath = edge.TargetProjectPath;
                    if (string.IsNullOrEmpty(childPath))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(canonicalRoot))
                    {
                        if (!PathBoundary.HasExtension(childPath, ".csproj") ||
                            !PathBoundary.TryResolveConfinedPath(childPath, canonicalRoot, out childPath) ||
                            !PathBoundary.HasExtension(childPath, ".csproj"))
                        {
                            continue;
                        }
                        childPath = NormalizeProjectPath(childPath);
                    }

                    if (PathComparer.Equals(childPath, rootProjectPath))
                    {
                        continue;
                    }

                    ProjectMetadata childMeta = GetOrLoadMetadata(childPath, metadataCache, canonicalRoot);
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
                            !forcedTfm!.Contains("$(") &&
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

                    if (childMeta.DeclaredTargetFrameworks.All(declared => existingChildTfms.Contains(declared)))
                    {
                        result.Add(childPath);
                    }

                    if (existingChildTfms.Count > beforeCount)
                    {
                        queue.Enqueue(childPath);
                    }
                }
            }

            return result;
        }

        internal static bool EdgeAppliesToAllTargetFrameworks(string? condition, IEnumerable<string> activeTfms)
        {
            if (activeTfms == null)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(condition))
            {
                return true;
            }

            if (!TrySplitTopLevelAndClauses(condition!, out List<string> clauses) || clauses.Count == 0)
            {
                return false;
            }

            IReadOnlyCollection<string> tfmList = activeTfms as IReadOnlyCollection<string> ?? activeTfms.ToList();

            foreach (string rawClause in clauses)
            {
                string clause = UnwrapBalancedParentheses(rawClause.Trim());
                if (string.IsNullOrEmpty(clause))
                {
                    return false;
                }

                if (IsAlwaysTrueLiteral(clause))
                {
                    continue;
                }

                if (IsAlwaysFalseLiteral(clause))
                {
                    return false;
                }

                if (TryExtractTargetFrameworkEquality(clause, out string requiredTfm))
                {
                    if (tfmList.Count == 0 ||
                        string.IsNullOrEmpty(requiredTfm) ||
                        requiredTfm.Contains("$("))
                    {
                        return false;
                    }

                    if (!tfmList.All(t => !string.IsNullOrWhiteSpace(t) &&
                                          string.Equals(t.Trim(), requiredTfm, StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }

                    continue;
                }

                // Reject OS, Configuration, custom property, !=, or any other unverified condition
                return false;
            }

            return true;
        }

        private static bool IsAlwaysTrueLiteral(string clause)
        {
            string trimmed = UnwrapBalancedParentheses(clause.Trim());
            return trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Equals("'true'", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Equals("\"true\"", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAlwaysFalseLiteral(string clause)
        {
            string trimmed = UnwrapBalancedParentheses(clause.Trim());
            return trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Equals("'false'", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Equals("\"false\"", StringComparison.OrdinalIgnoreCase);
        }

        private static string UnwrapBalancedParentheses(string expr)
        {
            string current = expr;
            while (current.Length >= 2 && current[0] == '(' && current[current.Length - 1] == ')')
            {
                int depth = 0;
                char quote = '\0';
                bool wrapsEntireExpr = true;
                for (int i = 0; i < current.Length; i++)
                {
                    char c = current[i];
                    if (quote != '\0')
                    {
                        if (c == quote)
                        {
                            quote = '\0';
                        }
                        continue;
                    }

                    if (c == '\'' || c == '"')
                    {
                        quote = c;
                    }
                    else if (c == '(')
                    {
                        depth++;
                    }
                    else if (c == ')')
                    {
                        depth--;
                        if (depth == 0 && i < current.Length - 1)
                        {
                            wrapsEntireExpr = false;
                            break;
                        }
                    }
                }

                if (!wrapsEntireExpr || depth != 0 || quote != '\0')
                {
                    break;
                }

                current = current.Substring(1, current.Length - 2).Trim();
            }

            return current;
        }

        private static bool TryExtractTargetFrameworkEquality(string clause, out string requiredTfm)
        {
            requiredTfm = string.Empty;

            var lhsMatch = Regex.Match(
                clause,
                @"^(?:'\$\(TargetFramework\)'|""\$\(TargetFramework\)""|\$\(TargetFramework\))\s*==\s*(?:'(?<tfm>[^'""]+)'|""(?<tfm>[^'""]+)"")$",
                RegexOptions.IgnoreCase);
            if (lhsMatch.Success)
            {
                requiredTfm = lhsMatch.Groups["tfm"].Value.Trim();
                return !string.IsNullOrEmpty(requiredTfm);
            }

            var rhsMatch = Regex.Match(
                clause,
                @"^(?:'(?<tfm>[^'""]+)'|""(?<tfm>[^'""]+)"")\s*==\s*(?:'\$\(TargetFramework\)'|""\$\(TargetFramework\)""|\$\(TargetFramework\))$",
                RegexOptions.IgnoreCase);
            if (rhsMatch.Success)
            {
                requiredTfm = rhsMatch.Groups["tfm"].Value.Trim();
                return !string.IsNullOrEmpty(requiredTfm);
            }

            return false;
        }

        private static bool TrySplitTopLevelAndClauses(string condition, out List<string> clauses)
        {
            clauses = new List<string>();
            int parenDepth = 0;
            char quote = '\0';
            int segmentStart = 0;

            for (int i = 0; i < condition.Length; i++)
            {
                char c = condition[i];
                if (quote != '\0')
                {
                    if (c == quote)
                    {
                        quote = '\0';
                    }
                    continue;
                }

                if (c == '\'' || c == '"')
                {
                    quote = c;
                    continue;
                }

                if (c == '(')
                {
                    parenDepth++;
                    continue;
                }

                if (c == ')')
                {
                    parenDepth--;
                    if (parenDepth < 0)
                    {
                        return false;
                    }
                    continue;
                }

                if (parenDepth != 0)
                {
                    continue;
                }

                if (c == '|' && i + 1 < condition.Length && condition[i + 1] == '|')
                {
                    return false;
                }

                if (IsStandaloneLogicalKeywordAt(condition, i, "or"))
                {
                    return false;
                }

                if (c == '&' && i + 1 < condition.Length && condition[i + 1] == '&')
                {
                    clauses.Add(condition.Substring(segmentStart, i - segmentStart));
                    i++;
                    segmentStart = i + 1;
                    continue;
                }

                if (IsStandaloneLogicalKeywordAt(condition, i, "and"))
                {
                    clauses.Add(condition.Substring(segmentStart, i - segmentStart));
                    i += 2;
                    segmentStart = i + 1;
                }
            }

            if (quote != '\0' || parenDepth != 0)
            {
                return false;
            }

            clauses.Add(condition.Substring(segmentStart));
            return true;
        }

        private static bool IsStandaloneLogicalKeywordAt(string text, int index, string keyword)
        {
            if (index + keyword.Length > text.Length)
            {
                return false;
            }

            if (!text.AsSpan(index, keyword.Length).Equals(keyword.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            bool validBefore = index == 0 ||
                               char.IsWhiteSpace(text[index - 1]) ||
                               text[index - 1] == '\'' ||
                               text[index - 1] == '"' ||
                               text[index - 1] == ')';
            int afterIdx = index + keyword.Length;
            bool validAfter = afterIdx == text.Length ||
                              char.IsWhiteSpace(text[afterIdx]) ||
                              text[afterIdx] == '\'' ||
                              text[afterIdx] == '"' ||
                              text[afterIdx] == '(' ||
                              text[afterIdx] == '$' ||
                              text[afterIdx] == '!';

            return validBefore && validAfter;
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
                        if (candidate.PlatformVersion != null && consumer.PlatformVersion == null)
                        {
                            continue;
                        }

                        bool candHasPlatVer = candidate.PlatformVersion != null;
                        bool bestHasPlatVer = bestMatch.Value.PlatformVersion != null;
                        if (candHasPlatVer != bestHasPlatVer)
                        {
                            if (candHasPlatVer)
                            {
                                bestMatch = candidate;
                            }
                            continue;
                        }

                        if (candHasPlatVer && bestHasPlatVer)
                        {
                            Version candPlatVer = NormalizePlatformVersion(candidate.PlatformVersion!);
                            Version bestPlatVer = NormalizePlatformVersion(bestMatch.Value.PlatformVersion!);
                            if (candPlatVer.CompareTo(bestPlatVer) > 0)
                            {
                                bestMatch = candidate;
                            }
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

            if (dependency.PlatformVersion != null)
            {
                if (consumer.PlatformVersion == null)
                {
                    return false;
                }

                return NormalizePlatformVersion(consumer.PlatformVersion) >= NormalizePlatformVersion(dependency.PlatformVersion);
            }

            return true;
        }

        private static Version NormalizePlatformVersion(Version v)
        {
            return new Version(
                v.Major,
                v.Minor < 0 ? 0 : v.Minor,
                v.Build < 0 ? 0 : v.Build,
                v.Revision < 0 ? 0 : v.Revision);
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
                        var platMatch = Regex.Match(platPart, @"^(?<name>[a-z]+)(?<ver>\d+(?:\.\d+)*)?$");
                        if (!platMatch.Success)
                        {
                            return false;
                        }

                        platformName = platMatch.Groups["name"].Value;
                        if (platMatch.Groups["ver"].Success)
                        {
                            string rawPlatVer = platMatch.Groups["ver"].Value;
                            if (rawPlatVer.Contains('.'))
                            {
                                if (!Version.TryParse(rawPlatVer, out Version? pv) || pv == null)
                                {
                                    return false;
                                }
                                platformVer = NormalizePlatformVersion(pv);
                            }
                            else if (int.TryParse(rawPlatVer, NumberStyles.None, CultureInfo.InvariantCulture, out int majorOnly))
                            {
                                platformVer = new Version(majorOnly, 0, 0, 0);
                            }
                            else
                            {
                                return false;
                            }
                        }
                        else if (platformName.Equals("windows", StringComparison.OrdinalIgnoreCase))
                        {
                            platformVer = new Version(7, 0, 0, 0);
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
            HashSet<string> visited,
            string? canonicalRoot = null)
        {
            if (!visited.Add(projectPath))
            {
                return;
            }

            ProjectMetadata meta = GetOrLoadMetadata(projectPath, metadataCache, canonicalRoot);
            foreach (var edge in meta.ProjectReferences)
            {
                if (!edge.BuildReference || edge.HasUnresolvedPathMacros || string.IsNullOrEmpty(edge.TargetProjectPath))
                {
                    continue;
                }

                string targetPath = edge.TargetProjectPath;
                if (!string.IsNullOrEmpty(canonicalRoot))
                {
                    if (!PathBoundary.HasExtension(targetPath, ".csproj") ||
                        !PathBoundary.TryResolveConfinedPath(targetPath, canonicalRoot, out targetPath) ||
                        !PathBoundary.HasExtension(targetPath, ".csproj"))
                    {
                        continue;
                    }
                    targetPath = NormalizeProjectPath(targetPath);
                }

                CollectReachableProjects(targetPath, metadataCache, visited, canonicalRoot);
            }
        }

        private static void CollectTransitiveReferences(
            string projectPath,
            Dictionary<string, ProjectMetadata> metadataCache,
            HashSet<string> accumulator,
            string? canonicalRoot = null)
        {
            var meta = GetOrLoadMetadata(projectPath, metadataCache, canonicalRoot);
            foreach (var edge in meta.ProjectReferences)
            {
                if (!edge.BuildReference || edge.HasUnresolvedPathMacros || string.IsNullOrEmpty(edge.TargetProjectPath))
                {
                    continue;
                }

                string targetPath = edge.TargetProjectPath;
                if (!string.IsNullOrEmpty(canonicalRoot))
                {
                    if (!PathBoundary.HasExtension(targetPath, ".csproj") ||
                        !PathBoundary.TryResolveConfinedPath(targetPath, canonicalRoot, out targetPath) ||
                        !PathBoundary.HasExtension(targetPath, ".csproj"))
                    {
                        continue;
                    }
                    targetPath = NormalizeProjectPath(targetPath);
                }

                if (!PathComparer.Equals(targetPath, projectPath) &&
                    accumulator.Add(targetPath))
                {
                    CollectTransitiveReferences(targetPath, metadataCache, accumulator, canonicalRoot);
                }
            }
        }

        private static ProjectMetadata GetOrLoadMetadata(
            string normalizedProjectPath,
            Dictionary<string, ProjectMetadata> cache,
            string? canonicalRoot = null)
        {
            if (cache.TryGetValue(normalizedProjectPath, out var existing))
            {
                return existing;
            }

            var loaded = LoadProjectMetadata(normalizedProjectPath, canonicalRoot);
            cache[normalizedProjectPath] = loaded;
            return loaded;
        }

        internal static ProjectMetadata LoadProjectMetadata(string normalizedProjectPath, string? canonicalRoot = null)
        {
            string projectDir = Path.GetDirectoryName(normalizedProjectPath) ?? string.Empty;
            string defaultIntermediateDir = Path.Combine(projectDir, "obj");

            if (!string.IsNullOrEmpty(canonicalRoot))
            {
                if (!PathBoundary.HasExtension(normalizedProjectPath, ".csproj") ||
                    !PathBoundary.TryResolveConfinedPath(normalizedProjectPath, canonicalRoot, out string confinedProjPath) ||
                    !PathBoundary.HasExtension(confinedProjPath, ".csproj"))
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

                normalizedProjectPath = NormalizeProjectPath(confinedProjPath);
                projectDir = Path.GetDirectoryName(normalizedProjectPath) ?? string.Empty;
                defaultIntermediateDir = Path.Combine(projectDir, "obj");
            }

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
                XDocument csprojDoc = XDocument.Load(normalizedProjectPath);
                string projectName = Path.GetFileNameWithoutExtension(normalizedProjectPath);
                string msbuildProjectDir = TrimTrailingSeparatorPreservingRoot(projectDir);
                string projectDirWithSlash = EnsureTrailingSeparator(projectDir);
                string? solutionDirWithSlash = FindSolutionDirectory(projectDir, canonicalRoot);

                var evaluationDocs = new List<(string FilePath, XDocument Document)>();
                if (!DisablesDirectoryBuildProps(csprojDoc, normalizedProjectPath, msbuildProjectDir, projectName, projectDirWithSlash, solutionDirWithSlash))
                {
                    var ancestorProps = DiscoverAncestorDirectoryBuildProps(
                        projectDir,
                        canonicalRoot,
                        msbuildProjectDir,
                        projectName,
                        projectDirWithSlash,
                        solutionDirWithSlash);
                    evaluationDocs.AddRange(ancestorProps);
                }
                evaluationDocs.Add((normalizedProjectPath, csprojDoc));

                var unconditionalTfms = new List<string>();
                var conditionalTfms = new List<string>();
                bool unconditionalTfmHasUnresolvedMacros = false;
                bool conditionalTfmHasUnresolvedMacros = false;
                string currentTargetFrameworkProp = string.Empty;
                string currentTargetFrameworksProp = string.Empty;

                string? customBaseIntermediatePath = null;
                bool unconditionalIntermediateHasUnresolvedMacros = false;
                bool conditionalIntermediateHasUnresolvedMacros = false;
                string currentBaseIntermediateProp = string.Empty;

                var edges = new List<ProjectReferenceEdge>();
                var conditionalPatterns = new List<string>();

                foreach (var (docFilePath, doc) in evaluationDocs)
                {
                    string docDir = Path.GetDirectoryName(docFilePath) ?? projectDir;
                    string thisFileDirWithSlash = EnsureTrailingSeparator(docDir);

                    string ExpandForElement(string raw, bool includeTrackedProps)
                    {
                        return ExpandMsBuildMacros(
                            raw,
                            thisFileDirWithSlash,
                            msbuildProjectDir,
                            projectName,
                            projectDirWithSlash,
                            solutionDirWithSlash,
                            includeTrackedProps ? currentTargetFrameworkProp : null,
                            includeTrackedProps ? currentTargetFrameworksProp : null,
                            includeTrackedProps ? currentBaseIntermediateProp : null);
                    }

                    foreach (var elem in doc.Descendants())
                    {
                        string localName = elem.Name.LocalName;
                        if (localName.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase) ||
                            localName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase))
                        {
                            // Ignore WPF temporary project fallback property (<TargetFramework Condition="'$(_WpfTempProject)' == 'true'...">)
                            string? selfCond = elem.Attribute("Condition")?.Value;
                            if (!string.IsNullOrEmpty(selfCond) &&
                                selfCond.Contains("'$(_WpfTempProject)' == 'true'", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            string expandedVal = ExpandForElement(elem.Value, includeTrackedProps: true).Trim();
                            string? effCond = GetEffectiveCondition(elem);
                            PropertyConditionKind condKind = ClassifyPropertyCondition(
                                effCond,
                                currentTargetFrameworkProp,
                                currentTargetFrameworksProp,
                                currentBaseIntermediateProp);

                            if (condKind == PropertyConditionKind.AlwaysFalse)
                            {
                                continue;
                            }

                            if (string.IsNullOrEmpty(expandedVal))
                            {
                                if (condKind == PropertyConditionKind.AlwaysTrue)
                                {
                                    if (localName.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                                    {
                                        currentTargetFrameworksProp = string.Empty;
                                    }
                                    else
                                    {
                                        currentTargetFrameworkProp = string.Empty;
                                    }
                                }
                                continue;
                            }

                            if (condKind == PropertyConditionKind.AlwaysTrue)
                            {
                                if (localName.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                                {
                                    currentTargetFrameworksProp = expandedVal;
                                }
                                else
                                {
                                    currentTargetFrameworkProp = expandedVal;
                                }

                                unconditionalTfms.Clear();
                                if (expandedVal.Contains("$("))
                                {
                                    unconditionalTfmHasUnresolvedMacros = true;
                                }
                                else
                                {
                                    unconditionalTfmHasUnresolvedMacros = false;
                                    foreach (string tfm in expandedVal.Split(';', StringSplitOptions.RemoveEmptyEntries))
                                    {
                                        string cleanTfm = tfm.Trim();
                                        if (!string.IsNullOrEmpty(cleanTfm))
                                        {
                                            unconditionalTfms.Add(cleanTfm);
                                        }
                                    }
                                }
                            }
                            else
                            {
                                if (expandedVal.Contains("$("))
                                {
                                    conditionalTfmHasUnresolvedMacros = true;
                                }
                                else
                                {
                                    foreach (string tfm in expandedVal.Split(';', StringSplitOptions.RemoveEmptyEntries))
                                    {
                                        string cleanTfm = tfm.Trim();
                                        if (!string.IsNullOrEmpty(cleanTfm))
                                        {
                                            conditionalTfms.Add(cleanTfm);
                                        }
                                    }
                                }
                            }
                        }
                        else if (localName.Equals("BaseIntermediateOutputPath", StringComparison.OrdinalIgnoreCase))
                        {
                            string expandedInter = ExpandForElement(elem.Value, includeTrackedProps: true).Trim();
                            if (string.IsNullOrEmpty(expandedInter))
                            {
                                continue;
                            }

                            string? effCond = GetEffectiveCondition(elem);
                            PropertyConditionKind condKind = ClassifyPropertyCondition(
                                effCond,
                                currentTargetFrameworkProp,
                                currentTargetFrameworksProp,
                                currentBaseIntermediateProp);

                            if (condKind == PropertyConditionKind.AlwaysFalse)
                            {
                                continue;
                            }

                            if (condKind == PropertyConditionKind.AlwaysTrue)
                            {
                                currentBaseIntermediateProp = expandedInter;
                                if (expandedInter.Contains("$("))
                                {
                                    unconditionalIntermediateHasUnresolvedMacros = true;
                                    customBaseIntermediatePath = null;
                                }
                                else
                                {
                                    unconditionalIntermediateHasUnresolvedMacros = false;
                                    customBaseIntermediatePath = expandedInter;
                                }
                            }
                            else
                            {
                                if (expandedInter.Contains("$("))
                                {
                                    conditionalIntermediateHasUnresolvedMacros = true;
                                }
                                else
                                {
                                    customBaseIntermediatePath = expandedInter;
                                }
                            }
                        }
                        else if (localName.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase))
                        {
                            string? include = elem.Attribute("Include")?.Value
                                ?? elem.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("Include", StringComparison.OrdinalIgnoreCase))?.Value;

                            if (string.IsNullOrWhiteSpace(include))
                            {
                                continue;
                            }

                            string expandedInclude = ExpandForElement(include!, includeTrackedProps: false).Trim();
                            bool buildRef = ReadBoolMetadata(elem, "BuildReference", defaultValue: true);
                            bool refOutput = ReadBoolMetadata(elem, "ReferenceOutputAssembly", defaultValue: true);
                            string? rawSetTfm = ReadStringMetadata(elem, "SetTargetFramework");
                            string? setTfm = rawSetTfm != null
                                ? ExpandForElement(rawSetTfm, includeTrackedProps: true)
                                : null;
                            string? effectiveCondition = GetEffectiveCondition(elem);

                            if (expandedInclude.Contains("$("))
                            {
                                edges.Add(new ProjectReferenceEdge(
                                    string.Empty,
                                    buildRef,
                                    refOutput,
                                    setTfm,
                                    effectiveCondition,
                                    hasUnresolvedPathMacros: true));
                                continue;
                            }

                            string normalizedInclude = expandedInclude
                                .Replace('\\', Path.DirectorySeparatorChar)
                                .Replace('/', Path.DirectorySeparatorChar);

                            string resolvedRefPath = Path.IsPathRooted(normalizedInclude)
                                ? NormalizeProjectPath(normalizedInclude)
                                : NormalizeProjectPath(Path.Combine(projectDir, normalizedInclude));

                            edges.Add(new ProjectReferenceEdge(
                                resolvedRefPath,
                                buildRef,
                                refOutput,
                                setTfm,
                                effectiveCondition,
                                hasUnresolvedPathMacros: false));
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
                                AddSplitPatterns(ExpandForElement(removeAttr!, includeTrackedProps: false), conditionalPatterns);
                            }

                            if (hasCondition)
                            {
                                string? includeAttr = elem.Attribute("Include")?.Value;
                                string? updateAttr = elem.Attribute("Update")?.Value;
                                if (!string.IsNullOrWhiteSpace(includeAttr))
                                {
                                    AddSplitPatterns(ExpandForElement(includeAttr!, includeTrackedProps: false), conditionalPatterns);
                                }
                                if (!string.IsNullOrWhiteSpace(updateAttr))
                                {
                                    AddSplitPatterns(ExpandForElement(updateAttr!, includeTrackedProps: false), conditionalPatterns);
                                }
                            }
                        }
                    }
                }

                var declaredTfms = new List<string>();
                var seenTfms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string tfm in unconditionalTfms)
                {
                    if (seenTfms.Add(tfm))
                    {
                        declaredTfms.Add(tfm);
                    }
                }
                foreach (string tfm in conditionalTfms)
                {
                    if (seenTfms.Add(tfm))
                    {
                        declaredTfms.Add(tfm);
                    }
                }

                bool hasUnresolvedTfmMacros = unconditionalTfmHasUnresolvedMacros || conditionalTfmHasUnresolvedMacros;
                bool hasUnresolvedIntermediateMacros = unconditionalIntermediateHasUnresolvedMacros || conditionalIntermediateHasUnresolvedMacros;

                string intermediateDir = defaultIntermediateDir;
                if (!string.IsNullOrEmpty(customBaseIntermediatePath))
                {
                    string normInter = customBaseIntermediatePath!
                        .Replace('\\', Path.DirectorySeparatorChar)
                        .Replace('/', Path.DirectorySeparatorChar);
                    string fullInter = Path.IsPathRooted(normInter)
                        ? Path.GetFullPath(normInter)
                        : Path.GetFullPath(Path.Combine(projectDir, normInter));
                    intermediateDir = TrimTrailingSeparatorPreservingRoot(fullInter);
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

        private enum PropertyConditionKind
        {
            AlwaysTrue,
            AlwaysFalse,
            Conditional
        }

        private static PropertyConditionKind ClassifyPropertyCondition(
            string? effectiveCondition,
            string currentTargetFramework,
            string currentTargetFrameworks,
            string currentBaseIntermediateOutputPath)
        {
            if (string.IsNullOrWhiteSpace(effectiveCondition))
            {
                return PropertyConditionKind.AlwaysTrue;
            }

            string trimmed = UnwrapBalancedParentheses(effectiveCondition!.Trim());
            if (IsAlwaysTrueLiteral(trimmed))
            {
                return PropertyConditionKind.AlwaysTrue;
            }

            if (IsAlwaysFalseLiteral(trimmed))
            {
                return PropertyConditionKind.AlwaysFalse;
            }

            var emptyCheckMatch = Regex.Match(
                trimmed,
                @"^'\$\((?<prop>TargetFramework|TargetFrameworks|BaseIntermediateOutputPath)\)'\s*==\s*''$",
                RegexOptions.IgnoreCase);
            if (emptyCheckMatch.Success)
            {
                string propName = emptyCheckMatch.Groups["prop"].Value;
                string currentVal = propName.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase)
                    ? currentTargetFrameworks
                    : propName.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase)
                        ? currentTargetFramework
                        : currentBaseIntermediateOutputPath;

                if (currentVal.Contains("$("))
                {
                    return PropertyConditionKind.Conditional;
                }

                return string.IsNullOrEmpty(currentVal)
                    ? PropertyConditionKind.AlwaysTrue
                    : PropertyConditionKind.AlwaysFalse;
            }

            return PropertyConditionKind.Conditional;
        }

        private static bool DisablesDirectoryBuildProps(
            XDocument doc,
            string docFilePath,
            string msbuildProjectDir,
            string projectName,
            string projectDirWithSlash,
            string? solutionDirWithSlash)
        {
            string docDir = Path.GetDirectoryName(docFilePath) ?? projectDirWithSlash;
            string thisFileDirWithSlash = EnsureTrailingSeparator(docDir);
            bool disabled = false;

            foreach (var elem in doc.Descendants())
            {
                if (!elem.Name.LocalName.Equals("ImportDirectoryBuildProps", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? effCond = GetEffectiveCondition(elem);
                if (!string.IsNullOrWhiteSpace(effCond) && !IsAlwaysTrueLiteral(effCond!))
                {
                    continue;
                }

                string expanded = ExpandMsBuildMacros(
                    elem.Value,
                    thisFileDirWithSlash,
                    msbuildProjectDir,
                    projectName,
                    projectDirWithSlash,
                    solutionDirWithSlash,
                    null,
                    null,
                    null).Trim();

                if (bool.TryParse(expanded, out bool parsedBool))
                {
                    disabled = !parsedBool;
                }
            }

            return disabled;
        }

        private static List<(string FilePath, XDocument Document)> DiscoverAncestorDirectoryBuildProps(
            string projectDir,
            string? canonicalRoot,
            string msbuildProjectDir,
            string projectName,
            string projectDirWithSlash,
            string? solutionDirWithSlash)
        {
            var foundInnerToOuter = new List<(string FilePath, XDocument Document)>();
            if (string.IsNullOrEmpty(projectDir))
            {
                return foundInnerToOuter;
            }

            string tempRoot = TrimTrailingSeparatorPreservingRoot(Path.GetFullPath(Path.GetTempPath()));
            string startNorm = TrimTrailingSeparatorPreservingRoot(Path.GetFullPath(projectDir));

            string? dir = projectDir;
            while (!string.IsNullOrEmpty(dir))
            {
                string currentDir;
                if (!string.IsNullOrEmpty(canonicalRoot))
                {
                    if (!PathBoundary.TryResolveConfinedPath(dir, canonicalRoot, out currentDir))
                    {
                        break;
                    }
                }
                else
                {
                    currentDir = Path.GetFullPath(dir);
                    string curNorm = TrimTrailingSeparatorPreservingRoot(currentDir);
                    if (!string.Equals(curNorm, startNorm, PathBoundary.PathComparison) &&
                        string.Equals(curNorm, tempRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                }

                if (Directory.Exists(currentDir))
                {
                    string candidateProps = Path.Combine(currentDir, "Directory.Build.props");
                    if (File.Exists(candidateProps))
                    {
                        bool allowed = true;
                        if (!string.IsNullOrEmpty(canonicalRoot))
                        {
                            if (!PathBoundary.HasExtension(candidateProps, ".props") ||
                                !PathBoundary.TryResolveConfinedPath(candidateProps, canonicalRoot, out string confinedProps) ||
                                !PathBoundary.HasExtension(confinedProps, ".props"))
                            {
                                allowed = false;
                            }
                            else
                            {
                                candidateProps = confinedProps;
                            }
                        }

                        if (allowed)
                        {
                            XDocument propsDoc = XDocument.Load(candidateProps);
                            foundInnerToOuter.Add((candidateProps, propsDoc));

                            if (DisablesDirectoryBuildProps(
                                propsDoc,
                                candidateProps,
                                msbuildProjectDir,
                                projectName,
                                projectDirWithSlash,
                                solutionDirWithSlash))
                            {
                                break;
                            }
                        }
                    }
                }

                if (!string.IsNullOrEmpty(canonicalRoot) && PathBoundary.PathsEqual(currentDir, canonicalRoot))
                {
                    break;
                }

                dir = Directory.GetParent(currentDir)?.FullName;
            }

            foundInnerToOuter.Reverse();
            return foundInnerToOuter;
        }

        private static string? FindSolutionDirectory(string projectDir, string? canonicalRoot)
        {
            if (string.IsNullOrEmpty(projectDir))
            {
                return null;
            }

            string tempRoot = TrimTrailingSeparatorPreservingRoot(Path.GetFullPath(Path.GetTempPath()));
            string startNorm = TrimTrailingSeparatorPreservingRoot(Path.GetFullPath(projectDir));

            string? dir = projectDir;
            while (!string.IsNullOrEmpty(dir))
            {
                string currentDir;
                if (!string.IsNullOrEmpty(canonicalRoot))
                {
                    if (!PathBoundary.TryResolveConfinedPath(dir, canonicalRoot, out currentDir))
                    {
                        break;
                    }
                }
                else
                {
                    currentDir = Path.GetFullPath(dir);
                    string curNorm = TrimTrailingSeparatorPreservingRoot(currentDir);
                    if (!string.Equals(curNorm, startNorm, PathBoundary.PathComparison) &&
                        string.Equals(curNorm, tempRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                }

                if (Directory.Exists(currentDir))
                {
                    string[] slnFiles;
                    try
                    {
                        slnFiles = Directory.GetFiles(currentDir, "*.sln", SearchOption.TopDirectoryOnly);
                    }
                    catch
                    {
                        slnFiles = Array.Empty<string>();
                    }

                    if (slnFiles.Length > 0)
                    {
                        Array.Sort(slnFiles, StringComparer.OrdinalIgnoreCase);
                        foreach (string sln in slnFiles)
                        {
                            if (!string.IsNullOrEmpty(canonicalRoot))
                            {
                                if (PathBoundary.HasExtension(sln, ".sln") &&
                                    PathBoundary.TryResolveConfinedPath(sln, canonicalRoot, out string confinedSln) &&
                                    PathBoundary.HasExtension(confinedSln, ".sln") &&
                                    File.Exists(confinedSln))
                                {
                                    return EnsureTrailingSeparator(currentDir);
                                }
                            }
                            else if (File.Exists(sln))
                            {
                                return EnsureTrailingSeparator(currentDir);
                            }
                        }
                    }
                }

                if (!string.IsNullOrEmpty(canonicalRoot) && PathBoundary.PathsEqual(currentDir, canonicalRoot))
                {
                    break;
                }

                dir = Directory.GetParent(currentDir)?.FullName;
            }

            return null;
        }

        private static string ExpandMsBuildMacros(
            string rawValue,
            string msbuildThisFileDirectory,
            string msbuildProjectDirectory,
            string msbuildProjectName,
            string projectDir,
            string? solutionDir,
            string? currentTargetFramework,
            string? currentTargetFrameworks,
            string? currentBaseIntermediateOutputPath)
        {
            if (string.IsNullOrEmpty(rawValue) || !rawValue.Contains("$("))
            {
                return rawValue;
            }

            string expanded = rawValue;
            expanded = ReplaceMacroOrdinalIgnoreCase(expanded, "$(MSBuildThisFileDirectory)", msbuildThisFileDirectory);
            expanded = ReplaceMacroOrdinalIgnoreCase(expanded, "$(MSBuildProjectDirectory)", msbuildProjectDirectory);
            expanded = ReplaceMacroOrdinalIgnoreCase(expanded, "$(MSBuildProjectName)", msbuildProjectName);
            expanded = ReplaceMacroOrdinalIgnoreCase(expanded, "$(ProjectDir)", projectDir);

            if (!string.IsNullOrEmpty(solutionDir))
            {
                expanded = ReplaceMacroOrdinalIgnoreCase(expanded, "$(SolutionDir)", solutionDir!);
            }

            if (currentTargetFrameworks != null && !currentTargetFrameworks.Contains("$("))
            {
                expanded = ReplaceMacroOrdinalIgnoreCase(expanded, "$(TargetFrameworks)", currentTargetFrameworks);
            }

            if (currentTargetFramework != null && !currentTargetFramework.Contains("$("))
            {
                expanded = ReplaceMacroOrdinalIgnoreCase(expanded, "$(TargetFramework)", currentTargetFramework);
            }

            if (!string.IsNullOrEmpty(currentBaseIntermediateOutputPath) && !currentBaseIntermediateOutputPath!.Contains("$("))
            {
                expanded = ReplaceMacroOrdinalIgnoreCase(expanded, "$(BaseIntermediateOutputPath)", currentBaseIntermediateOutputPath!);
            }

            return expanded;
        }

        private static string ReplaceMacroOrdinalIgnoreCase(string input, string macro, string replacement)
        {
            if (!input.Contains(macro, StringComparison.OrdinalIgnoreCase))
            {
                return input;
            }

            return input.Replace(macro, replacement, StringComparison.OrdinalIgnoreCase);
        }

        private static string EnsureTrailingSeparator(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath))
            {
                return string.Empty;
            }

            string normalized = dirPath
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);

            return normalized.EndsWith(Path.DirectorySeparatorChar)
                ? normalized
                : normalized + Path.DirectorySeparatorChar;
        }

        private static string TrimTrailingSeparatorPreservingRoot(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath))
            {
                return string.Empty;
            }

            string normalized = dirPath
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);
            string trimmed = normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(trimmed) && normalized.Length > 0)
            {
                return Path.GetPathRoot(normalized) ?? normalized;
            }

            return trimmed;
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
                if (cur.Name.LocalName.Equals("Otherwise", StringComparison.OrdinalIgnoreCase))
                {
                    conditions.Add("'$(__ChooseOtherwise__)' == 'true'");
                }
                else
                {
                    string? cond = cur.Attribute("Condition")?.Value;
                    if (!string.IsNullOrWhiteSpace(cond))
                    {
                        conditions.Add(cond!.Trim());
                    }
                    else if (cur.Name.LocalName.Equals("When", StringComparison.OrdinalIgnoreCase))
                    {
                        conditions.Add("'$(__ChooseWhen__)' == 'true'");
                    }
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
