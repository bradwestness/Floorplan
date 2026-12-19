using Floorplan.Spec;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Validates VerifiedMark Core v0.3 §9.2 (<c>#45</c>) Mermaid <c>sequenceDiagram</c>
/// participant bindings at the <c>dependencies</c> stage before export lookup or dispatch:
/// - External callers that never receive a verified invocation need no module binding.
/// - Any explicitly bound receiver (<c>participant A as workspace/module</c> or <c>actor A as ...</c>)
///   MUST resolve uniquely against the verified workspace module graph.
/// - Multi-receiver sequences MUST bind every implementation receiver explicitly.
/// </summary>
internal static class SequenceBindingVerifier
{
    public static void RemoveInvalidSequences(
        Dictionary<string, FloorplanSpec> parsedSpecs,
        string workspaceRoot,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap,
        HashSet<string> rejectedSpecPaths,
        List<VerifyIssue> issues)
    {
        List<WorkspaceModuleEntry> modules = CollectWorkspaceModules(parsedSpecs, workspaceRoot, coreMap, shellMap);
        foreach (string specPath in parsedSpecs.Keys.ToArray())
        {
            FloorplanSpec spec = parsedSpecs[specPath];
            if (spec.Sequences.Count == 0)
            {
                continue;
            }

            int before = issues.Count;
            string specFileName = Path.GetFileName(specPath);
            foreach (SpecSequence seq in spec.Sequences)
            {
                ValidateSequenceBindings(specFileName, spec, seq, modules, issues);
            }

            if (issues.Count > before)
            {
                parsedSpecs.Remove(specPath);
                rejectedSpecPaths.Add(Path.GetFullPath(specPath));
            }
        }
    }

    private static void ValidateSequenceBindings(
        string specFileName,
        FloorplanSpec spec,
        SpecSequence seq,
        List<WorkspaceModuleEntry> modules,
        List<VerifyIssue> issues)
    {
        string label = string.IsNullOrWhiteSpace(seq.Label) ? spec.Name : seq.Label;
        var declaredTargets = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var receivers = new List<string>();
        var receiverSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawLine in seq.Lines)
        {
            if (!SequenceDiagramParser.TryParseLine(rawLine, out SequenceStep? step, out _) || step is null)
            {
                continue;
            }

            if (step is SequenceParticipantStep p)
            {
                declaredTargets[p.Alias] = p.Target;
            }
            else if (step is SequenceCallStep c && receiverSet.Add(c.Callee))
            {
                receivers.Add(c.Callee);
            }
        }

        if (receivers.Count == 0)
        {
            return;
        }

        bool isMultiReceiver = receivers.Count > 1;
        foreach (string receiver in receivers)
        {
            declaredTargets.TryGetValue(receiver, out string? target);
            if (string.IsNullOrWhiteSpace(target))
            {
                if (isMultiReceiver)
                {
                    issues.Add(new VerifyIssue(
                        "dependencies",
                        specFileName,
                        receiver,
                        $"Sequence '{label}': multi-receiver sequence must bind implementation receiver '{receiver}' explicitly using 'participant {receiver} as <workspace/module>'.",
                        Line: seq.LineNumber));
                }

                continue;
            }

            List<WorkspaceModuleEntry> matches = modules.Where(m => m.MatchesTarget(target)).ToList();
            if (matches.Count == 0)
            {
                issues.Add(new VerifyIssue(
                    "dependencies",
                    specFileName,
                    receiver,
                    $"Sequence '{label}': participant '{receiver}' binding '{target}' was not found in verified workspace modules.",
                    Line: seq.LineNumber));
            }
            else if (matches.Count > 1)
            {
                string owners = string.Join(", ", matches.Select(static m => m.Spec.Name).OrderBy(static n => n, StringComparer.Ordinal));
                issues.Add(new VerifyIssue(
                    "dependencies",
                    specFileName,
                    receiver,
                    $"Sequence '{label}': participant '{receiver}' binding '{target}' is ambiguous across multiple workspace modules ({owners}).",
                    Line: seq.LineNumber));
            }
        }
    }

    internal static bool MatchesModuleTarget(
        string target,
        FloorplanSpec spec,
        string specPath,
        string? workspaceRoot,
        IEnumerable<string> typeNames)
    {
        string normalizedTarget = target.Trim().Replace('\\', '/');
        if (normalizedTarget.Length == 0)
        {
            return false;
        }

        bool targetHasSlash = normalizedTarget.Contains('/', StringComparison.Ordinal);

        if (!string.IsNullOrWhiteSpace(spec.Name))
        {
            string normSpecName = spec.Name.Trim().Replace('\\', '/');
            if (string.Equals(normSpecName, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!targetHasSlash)
            {
                int slash = normSpecName.LastIndexOf('/');
                if (slash >= 0 && slash + 1 < normSpecName.Length
                    && string.Equals(normSpecName[(slash + 1)..], normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(workspaceRoot))
        {
            string relPath = EvidenceBuilder.FormatRelativePath(workspaceRoot, specPath);
            string relStem = StripSpecSuffix(relPath);
            if (string.Equals(relStem, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!targetHasSlash)
        {
            string fileStem = StripSpecSuffix(Path.GetFileName(specPath));
            if (string.Equals(fileStem, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (string typeName in typeNames)
            {
                if (string.Equals(typeName, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string StripSpecSuffix(string path)
    {
        string normalized = path.Replace('\\', '/');
        int vmdIdx = normalized.LastIndexOf(".v.md", StringComparison.OrdinalIgnoreCase);
        if (vmdIdx > 0)
        {
            normalized = normalized[..vmdIdx];
        }

        int lastSlash = normalized.LastIndexOf('/');
        int extDot = normalized.LastIndexOf('.');
        if (extDot > lastSlash + 1)
        {
            normalized = normalized[..extDot];
        }

        return normalized;
    }

    private static List<WorkspaceModuleEntry> CollectWorkspaceModules(
        Dictionary<string, FloorplanSpec> parsedSpecs,
        string workspaceRoot,
        IReadOnlyDictionary<string, CoreBinding> coreMap,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellMap)
    {
        var entries = new List<WorkspaceModuleEntry>();
        foreach ((string specPath, FloorplanSpec spec) in parsedSpecs)
        {
            if (spec.DocumentKind != SpecDocumentKind.Behavior)
            {
                continue;
            }

            var typeNames = new List<string>();
            if (coreMap.TryGetValue(specPath, out CoreBinding? core))
            {
                AddTypeNames(core.Type, typeNames);
            }
            else if (shellMap.TryGetValue(specPath, out List<INamedTypeSymbol>? shells))
            {
                foreach (INamedTypeSymbol shell in shells)
                {
                    AddTypeNames(shell, typeNames);
                }
            }
            else
            {
                continue;
            }

            entries.Add(new WorkspaceModuleEntry(specPath, spec, workspaceRoot, typeNames));
        }

        return entries;
    }

    private static void AddTypeNames(INamedTypeSymbol symbol, List<string> target)
    {
        target.Add(symbol.Name);
        string clr = CompletenessMethodResolver.GetClrMetadataName(symbol);
        if (!string.IsNullOrEmpty(clr))
        {
            target.Add(clr);
        }
    }

    private sealed class WorkspaceModuleEntry(
        string specPath,
        FloorplanSpec spec,
        string workspaceRoot,
        List<string> typeNames)
    {
        public FloorplanSpec Spec { get; } = spec;

        public bool MatchesTarget(string target) => MatchesModuleTarget(target, Spec, specPath, workspaceRoot, typeNames);
    }
}
