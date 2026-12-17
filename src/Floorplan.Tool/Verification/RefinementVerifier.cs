using Floorplan.Spec;
using Floorplan.Tool.Mcp;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Verifies VerifiedMark Core v0.2 <c>## Implements</c> and <c>## Bindings</c> behavioral
/// subtyping (refinement) relations (SPEC §10.1-§10.3).
/// </summary>
internal static class RefinementVerifier
{
    public static void VerifyRefinements(
        CSharpCompilation compilation,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        OverflowMode? overflowOverride,
        Z3Solver solver,
        List<VerifyIssue> issues,
        ref int proved,
        ref int cached)
    {
        (Dictionary<string, (string Path, FloorplanSpec Spec)> specIndex, HashSet<string> ambiguousKeys) = BuildSpecLookup(parsedSpecs);

        foreach ((string specPath, FloorplanSpec spec) in parsedSpecs)
        {
            string specFileName = Path.GetFileName(specPath);

            foreach (SpecImplements impl in spec.Implements)
            {
                if (!TryLookupSpec(specIndex, ambiguousKeys, impl.InterfaceName, out (string IfacePath, FloorplanSpec IfaceSpec) ifaceEntry, out bool isAmbiguous)
                    || isAmbiguous
                    || ifaceEntry.IfaceSpec.DocumentKind != SpecDocumentKind.Interface)
                {
                    string reason = isAmbiguous
                        ? $"Interface '{impl.InterfaceName}' referenced by '## Implements' on line {impl.LineNumber} is ambiguous across multiple workspace specifications."
                        : $"Interface '{impl.InterfaceName}' referenced by '## Implements' on line {impl.LineNumber} was not found or is not a '## Interface' specification.";
                    issues.Add(new VerifyIssue("dependencies", specFileName, impl.InterfaceName, reason, Line: impl.LineNumber));
                    continue;
                }

                VerifyRefinementPair(
                    compilation,
                    specFileName,
                    specPath,
                    spec,
                    coreMap.TryGetValue(specPath, out CoreBinding? defaultCore) ? defaultCore : null,
                    impl.Target,
                    ifaceEntry.IfaceSpec,
                    impl.LineNumber,
                    overflowOverride,
                    solver,
                    parsedSpecs,
                    issues,
                    ref proved,
                    ref cached);
            }

            foreach (SpecBinding binding in spec.Bindings)
            {
                if (!TryLookupSpec(specIndex, ambiguousKeys, binding.InterfaceName, out (string IfacePath, FloorplanSpec IfaceSpec) ifaceEntry, out bool ifaceAmbig)
                    || ifaceAmbig
                    || ifaceEntry.IfaceSpec.DocumentKind != SpecDocumentKind.Interface)
                {
                    string reason = ifaceAmbig
                        ? $"Binding target '{binding.InterfaceName}' on line {binding.LineNumber} is ambiguous across multiple workspace specifications."
                        : $"Binding target '{binding.InterfaceName}' on line {binding.LineNumber} was not found or is not a '## Interface' specification.";
                    issues.Add(new VerifyIssue("dependencies", specFileName, binding.InterfaceName, reason, Line: binding.LineNumber));
                    continue;
                }

                (string implModule, string? implType) = SplitQualifiedTarget(binding.Implementation);
                if (!TryLookupSpec(specIndex, ambiguousKeys, implModule, out (string ImplPath, FloorplanSpec ImplSpec) implEntry, out bool implAmbig)
                    || implAmbig
                    || implEntry.ImplSpec.DocumentKind != SpecDocumentKind.Behavior)
                {
                    string reason = implAmbig
                        ? $"Binding implementation '{binding.Implementation}' on line {binding.LineNumber} is ambiguous across multiple workspace specifications."
                        : $"Binding implementation '{binding.Implementation}' on line {binding.LineNumber} was not found or is not a concrete '## Behavior' specification.";
                    issues.Add(new VerifyIssue("dependencies", specFileName, binding.Implementation, reason, Line: binding.LineNumber));
                    continue;
                }

                VerifyRefinementPair(
                    compilation,
                    specFileName,
                    implEntry.ImplPath,
                    implEntry.ImplSpec,
                    coreMap.TryGetValue(implEntry.ImplPath, out CoreBinding? implCore) ? implCore : null,
                    implType,
                    ifaceEntry.IfaceSpec,
                    binding.LineNumber,
                    overflowOverride,
                    solver,
                    parsedSpecs,
                    issues,
                    ref proved,
                    ref cached);
            }
        }
    }

    private static void VerifyRefinementPair(
        CSharpCompilation compilation,
        string specFileName,
        string implSpecPath,
        FloorplanSpec implSpec,
        CoreBinding? defaultCore,
        string? explicitTargetType,
        FloorplanSpec ifaceSpec,
        int lineNumber,
        OverflowMode? overflowOverride,
        Z3Solver solver,
        IReadOnlyDictionary<string, FloorplanSpec> workspaceSpecs,
        List<VerifyIssue> issues,
        ref int proved,
        ref int cached)
    {
        if (!FederationVerifier.CheckPermissionSubset(ifaceSpec, implSpec, "implementation", "interface", out string? permError))
        {
            issues.Add(new VerifyIssue("capabilities", specFileName, implSpec.Name, $"Refinement of '{ifaceSpec.Name}' failed: {permError}", Line: lineNumber));
            return;
        }

        bool overflowCompatible = ifaceSpec.Overflow == implSpec.Overflow
            || (!ifaceSpec.HasExplicitOverflow && implSpec.Overflow == OverflowMode.Checked);
        if (!overflowCompatible)
        {
            issues.Add(new VerifyIssue(
                "check",
                specFileName,
                implSpec.Name,
                $"Refinement of '{ifaceSpec.Name}' failed: implementation overflow mode '{implSpec.Overflow}' does not satisfy interface mode '{ifaceSpec.Overflow}'.",
                Line: lineNumber));
            return;
        }

        bool ambiguousType = false;
        CoreBinding? targetCore = string.IsNullOrWhiteSpace(explicitTargetType)
            ? defaultCore
            : FindOwnedTypeBinding(compilation, implSpecPath, defaultCore, explicitTargetType, out ambiguousType);

        if (targetCore is null)
        {
            string msg = string.IsNullOrWhiteSpace(explicitTargetType)
                ? $"Concrete implementing type for '{implSpec.Name}' (interface '{ifaceSpec.Name}') was not found."
                : ambiguousType
                    ? $"Concrete implementing type '{explicitTargetType}' for interface '{ifaceSpec.Name}' is ambiguous."
                    : $"Concrete implementing type '{explicitTargetType}' for interface '{ifaceSpec.Name}' was not found or is not bound to '{Path.GetFileName(implSpecPath)}'.";
            issues.Add(new VerifyIssue("binding", specFileName, explicitTargetType ?? implSpec.Name, msg, Line: lineNumber));
            return;
        }

        OverflowMode effectiveOverflow = McpProtocolRules.ResolveEffectiveOverflow(
            implSpec.Overflow,
            implSpec.HasExplicitOverflow,
            overflowOverride ?? OverflowMode.Unbounded,
            hasOverride: overflowOverride is not null);
        OverflowMode proofOverflow = ifaceSpec.HasExplicitOverflow ? ifaceSpec.Overflow : effectiveOverflow;
        int dummyExamples = 0, dummyFsm = 0, dummyFuzz = 0, dummyScenarios = 0, dummySims = 0;
        SpecCoreVerifier.VerifySpecAgainstCore(
            compilation,
            specFileName,
            ifaceSpec,
            targetCore,
            proofOverflow,
            solver,
            issues,
            ref proved,
            ref cached,
            ref dummyExamples,
            ref dummyFsm,
            ref dummyFuzz,
            ref dummyScenarios,
            ref dummySims,
            skipExamplesAndFsm: true,
            suppressInProcessExecution: true,
            workspaceSpecs: workspaceSpecs);
    }

    private static CoreBinding? FindOwnedTypeBinding(
        CSharpCompilation compilation,
        string implSpecPath,
        CoreBinding? defaultCore,
        string typeName,
        out bool ambiguous)
    {
        ambiguous = false;
        if (defaultCore is not null
            && (string.Equals(defaultCore.Type.Name, typeName, StringComparison.Ordinal)
                || string.Equals(defaultCore.Type.ToDisplayString(), typeName, StringComparison.Ordinal)))
        {
            return defaultCore;
        }

        string fullSpecPath = Path.GetFullPath(implSpecPath);
        string specFileName = Path.GetFileName(fullSpecPath);
        CoreBinding? match = null;
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (TypeDeclarationSyntax decl in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (decl is InterfaceDeclarationSyntax
                    || model.GetDeclaredSymbol(decl) is not INamedTypeSymbol symbol
                    || (!string.Equals(symbol.Name, typeName, StringComparison.Ordinal)
                        && !string.Equals(symbol.ToDisplayString(), typeName, StringComparison.Ordinal)))
                {
                    continue;
                }

                string? attrPath = LoweringContext.GetSpecAttributePath(symbol);
                if (attrPath is null || !IsMatchingSpecPath(attrPath, tree.FilePath, fullSpecPath, specFileName))
                {
                    continue;
                }

                if (match is not null)
                {
                    ambiguous = true;
                    return null;
                }

                match = new CoreBinding(symbol, model, decl);
            }
        }

        return match;
    }

    private static bool IsMatchingSpecPath(string attrPath, string? sourceFilePath, string fullSpecPath, string specFileName)
    {
        string normalized = attrPath.Replace('\\', '/');
        if (!string.IsNullOrWhiteSpace(sourceFilePath))
        {
            string? dir = Path.GetDirectoryName(sourceFilePath);
            if (!string.IsNullOrEmpty(dir)
                && string.Equals(Path.GetFullPath(Path.Combine(dir, attrPath)), fullSpecPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        string normFull = fullSpecPath.Replace('\\', '/');
        return normFull.EndsWith("/" + normalized, StringComparison.OrdinalIgnoreCase)
            || (!normalized.Contains('/', StringComparison.Ordinal) && string.Equals(specFileName, normalized, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryLookupSpec(
        Dictionary<string, (string Path, FloorplanSpec Spec)> index,
        HashSet<string> ambiguous,
        string key,
        out (string Path, FloorplanSpec Spec) entry,
        out bool isAmbiguous)
    {
        if (ambiguous.Contains(key))
        {
            entry = default;
            isAmbiguous = true;
            return false;
        }

        isAmbiguous = false;
        return index.TryGetValue(key, out entry);
    }

    private static (Dictionary<string, (string Path, FloorplanSpec Spec)>, HashSet<string>) BuildSpecLookup(Dictionary<string, FloorplanSpec> parsedSpecs)
    {
        var map = new Dictionary<string, (string, FloorplanSpec)>(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, FloorplanSpec spec) in parsedSpecs)
        {
            RegisterKey(map, ambiguous, spec.Name, (path, spec));
            string fileName = Path.GetFileName(path);
            if (fileName.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase))
            {
                RegisterKey(map, ambiguous, fileName[..^".cs.v.md".Length], (path, spec));
            }
        }

        return (map, ambiguous);
    }

    private static void RegisterKey(
        Dictionary<string, (string Path, FloorplanSpec Spec)> map,
        HashSet<string> ambiguous,
        string key,
        (string Path, FloorplanSpec Spec) entry)
    {
        if (map.TryGetValue(key, out (string Path, FloorplanSpec Spec) existing))
        {
            if (!string.Equals(Path.GetFullPath(existing.Path), Path.GetFullPath(entry.Path), StringComparison.OrdinalIgnoreCase))
            {
                ambiguous.Add(key);
            }

            return;
        }

        map[key] = entry;
    }

    private static (string Module, string? TypeName) SplitQualifiedTarget(string raw)
    {
        int sep = raw.IndexOf("::", StringComparison.Ordinal);
        return sep > 0 ? (raw[..sep], raw[(sep + 2)..]) : (raw, null);
    }
}
