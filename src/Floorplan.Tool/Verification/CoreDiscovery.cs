using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// A discovered <c>[FloorplanSpec]</c> type declaration bound to its governing <c>*.cs.v.md</c> specification.
/// </summary>
internal sealed record CoreBinding(INamedTypeSymbol Type, SemanticModel Model, TypeDeclarationSyntax Syntax);

/// <summary>
/// Discovers <c>[FloorplanSpec]</c> types inside a Roslyn compilation and partitions them into
/// pure Z3-provable specs and capability-confined services based on each specification's <c>## Permissions</c>.
/// </summary>
internal static class CoreDiscovery
{
    private const string SpecAttributeName = "Floorplan.FloorplanSpecAttribute";

    public static bool IsPureFloorplanSpecType(INamedTypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }

        string? specPath = null;
        bool hasAttr = false;
        foreach (AttributeData attr in type.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ToDisplayString(), SpecAttributeName, StringComparison.Ordinal))
            {
                hasAttr = true;
                if (attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is string rawPath)
                {
                    specPath = rawPath.Trim();
                }

                break;
            }
        }

        if (!hasAttr)
        {
            return false;
        }

        if (string.IsNullOrEmpty(specPath) || type.ContainingAssembly is null)
        {
            return true;
        }

        return IsPureInAssemblyPermissions(type.ContainingAssembly, specPath);
    }

    private static bool IsPureInAssemblyPermissions(IAssemblySymbol assembly, string specPath)
    {
        string normalizedQuery = NormalizePath(specPath);
        string fileName = GetNormalizedFileName(normalizedQuery);

        bool sawAnySpecPerm = false;
        int matchedCount = 0;
        bool matchedPure = false;

        foreach (AttributeData attr in assembly.GetAttributes())
        {
            if (!string.Equals(attr.AttributeClass?.ToDisplayString(), "Floorplan.FloorplanSpecPermissionsAttribute", StringComparison.Ordinal)
                || attr.ConstructorArguments.Length < 4
                || attr.ConstructorArguments[0].Value is not string rawSpec
                || attr.ConstructorArguments[1].Value is not string mode)
            {
                continue;
            }

            sawAnySpecPerm = true;
            string candidatePath = NormalizePath(rawSpec);
            string candidateFile = GetNormalizedFileName(candidatePath);
            bool isMatch = IsPathSuffixMatch(candidatePath, normalizedQuery)
                || string.Equals(candidateFile, fileName, StringComparison.OrdinalIgnoreCase);
            if (!isMatch)
            {
                continue;
            }

            matchedCount++;
            string allowedRaw = attr.ConstructorArguments[2].Value as string ?? string.Empty;
            bool hasNonPure = allowedRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(static t => !string.Equals(t, "pure", StringComparison.OrdinalIgnoreCase));
            matchedPure = !string.Equals(mode, "deny", StringComparison.OrdinalIgnoreCase) && !hasNonPure;
        }

        return !sawAnySpecPerm || (matchedCount == 1 && matchedPure);
    }

    public static CoreBinding? FindBindingByMetadataName(CSharpCompilation compilation, string clrMetadataName)
    {
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (TypeDeclarationSyntax typeDecl in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (typeDecl is InterfaceDeclarationSyntax
                    || model.GetDeclaredSymbol(typeDecl) is not INamedTypeSymbol symbol)
                {
                    continue;
                }

                if (string.Equals(CompletenessMethodResolver.GetClrMetadataName(symbol), clrMetadataName, StringComparison.Ordinal))
                {
                    return new CoreBinding(symbol, model, typeDecl);
                }
            }
        }

        return null;
    }

    public static void PartitionByPurity(
        CSharpCompilation compilation,
        IReadOnlyDictionary<string, FloorplanSpec> parsedSpecs,
        out Dictionary<string, CoreBinding> pureMap,
        out Dictionary<string, List<INamedTypeSymbol>> capabilityMap)
    {
        List<(string SpecPath, string NormalizedPath, string FileName, bool IsPure)> specEntries = [];
        foreach ((string specPath, FloorplanSpec spec) in parsedSpecs)
        {
            string normalized = NormalizePath(specPath);
            specEntries.Add((specPath, normalized, GetNormalizedFileName(normalized), spec.IsPure));
        }

        pureMap = new Dictionary<string, CoreBinding>(StringComparer.Ordinal);
        capabilityMap = new Dictionary<string, List<INamedTypeSymbol>>(StringComparer.Ordinal);
        var seenPureSymbols = new Dictionary<string, HashSet<INamedTypeSymbol>>(StringComparer.Ordinal);
        var seenCapSymbols = new Dictionary<string, HashSet<INamedTypeSymbol>>(StringComparer.Ordinal);

        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (TypeDeclarationSyntax typeDecl in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (typeDecl is InterfaceDeclarationSyntax
                    || model.GetDeclaredSymbol(typeDecl) is not INamedTypeSymbol symbol)
                {
                    continue;
                }

                string? attrSpecPath = GetSpecPathAttribute(symbol, SpecAttributeName);
                if (attrSpecPath is null)
                {
                    continue;
                }

                string? matchedSpecPath = MatchSpecPath(attrSpecPath, specEntries, out bool isPure);
                if (matchedSpecPath is null)
                {
                    continue;
                }

                if (isPure)
                {
                    if (!seenPureSymbols.TryGetValue(matchedSpecPath, out HashSet<INamedTypeSymbol>? pureSet))
                    {
                        pureSet = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
                        seenPureSymbols[matchedSpecPath] = pureSet;
                    }

                    if (pureSet.Add(symbol))
                    {
                        pureMap[matchedSpecPath] = new CoreBinding(symbol, model, typeDecl);
                    }
                }
                else
                {
                    if (!seenCapSymbols.TryGetValue(matchedSpecPath, out HashSet<INamedTypeSymbol>? capSet))
                    {
                        capSet = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
                        seenCapSymbols[matchedSpecPath] = capSet;
                        capabilityMap[matchedSpecPath] = [];
                    }

                    if (capSet.Add(symbol))
                    {
                        capabilityMap[matchedSpecPath].Add(symbol);
                    }
                }
            }
        }
    }

    public static void RemoveSpecsWithUnlistedExports(
        Dictionary<string, FloorplanSpec> specs,
        IReadOnlyDictionary<string, CoreBinding> coreTypes,
        IReadOnlyDictionary<string, List<INamedTypeSymbol>> shellTypes,
        HashSet<string> violatedTrees,
        HashSet<string> rejectedSpecPaths,
        List<VerifyIssue> issues)
    {
        foreach ((string path, FloorplanSpec spec) in specs.ToArray())
        {
            if (!spec.HasBehaviorSection)
            {
                continue;
            }

            List<INamedTypeSymbol> types = coreTypes.TryGetValue(path, out CoreBinding? core)
                ? [core.Type]
                : shellTypes.TryGetValue(path, out List<INamedTypeSymbol>? shells) ? shells : [];
            int issuesBefore = issues.Count;
            foreach (INamedTypeSymbol type in types)
            {
                if (!type.DeclaringSyntaxReferences.Any(reference => violatedTrees.Contains(reference.SyntaxTree.FilePath)))
                {
                    ReportUnlistedMethods(path, spec, type, issues);
                }
            }

            if (issues.Count != issuesBefore)
            {
                specs.Remove(path);
                rejectedSpecPaths.Add(Path.GetFullPath(path));
                AddTypeTrees(types, violatedTrees);
            }
        }
    }

    public static void MarkRejectedSpecTrees(
        CSharpCompilation compilation,
        IReadOnlySet<string> rejectedSpecPaths,
        HashSet<string> violatedTrees)
    {
        if (rejectedSpecPaths.Count == 0)
        {
            return;
        }

        List<(string SpecPath, string NormalizedPath, string FileName, bool IsPure)> entries = [];
        foreach (string rejectedPath in rejectedSpecPaths)
        {
            string normalized = NormalizePath(rejectedPath);
            entries.Add((rejectedPath, normalized, GetNormalizedFileName(normalized), true));
        }

        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (TypeDeclarationSyntax typeDecl in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (typeDecl is InterfaceDeclarationSyntax
                    || model.GetDeclaredSymbol(typeDecl) is not INamedTypeSymbol symbol)
                {
                    continue;
                }

                string? attrSpecPath = GetSpecPathAttribute(symbol, SpecAttributeName);
                if (attrSpecPath is not null && MatchSpecPath(attrSpecPath, entries, out _) is not null)
                {
                    AddTypeTrees([symbol], violatedTrees);
                }
            }
        }
    }

    private static void AddTypeTrees(IEnumerable<INamedTypeSymbol> types, HashSet<string> violatedTrees)
    {
        foreach (INamedTypeSymbol type in types)
        {
            foreach (SyntaxReference syntaxRef in type.DeclaringSyntaxReferences)
            {
                if (!string.IsNullOrEmpty(syntaxRef.SyntaxTree.FilePath))
                {
                    violatedTrees.Add(syntaxRef.SyntaxTree.FilePath);
                }
            }
        }
    }

    private static void ReportUnlistedMethods(
        string path,
        FloorplanSpec spec,
        INamedTypeSymbol type,
        List<VerifyIssue> issues)
    {
        var declared = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (SpecFunction function in spec.Functions)
        {
            IMethodSymbol? symbol = CompletenessMethodResolver.FindMatchingSymbol(type, function);
            if (symbol is not null)
            {
                declared.Add(symbol.PartialDefinitionPart ?? symbol);
            }
        }

        var checkedSymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (IMethodSymbol method in type.GetMembers().OfType<IMethodSymbol>())
        {
            IMethodSymbol canonical = method.PartialDefinitionPart ?? method;
            if (!checkedSymbols.Add(canonical))
            {
                continue;
            }

            if (method.MethodKind == MethodKind.Ordinary
                && method.DeclaredAccessibility == Accessibility.Public
                && !method.IsImplicitlyDeclared
                && !declared.Contains(canonical))
            {
                issues.Add(new VerifyIssue(
                    "export",
                    Path.GetFileName(path),
                    method.Name,
                    $"Public method '{method.ToDisplayString()}' is missing from '## Behavior'."));
            }
        }
    }

    private static string? MatchSpecPath(
        string rawAttrSpecPath,
        List<(string SpecPath, string NormalizedPath, string FileName, bool IsPure)> specEntries,
        out bool isPure)
    {
        isPure = true;
        string normalizedAttr = NormalizePath(rawAttrSpecPath);
        if (normalizedAttr.Length == 0)
        {
            return null;
        }

        bool hasDir = normalizedAttr.Contains('/', StringComparison.Ordinal);
        string attrFileName = GetNormalizedFileName(normalizedAttr);

        int suffixMatchIndex = -1;
        for (int i = 0; i < specEntries.Count; i++)
        {
            if (IsPathSuffixMatch(specEntries[i].NormalizedPath, normalizedAttr))
            {
                if (suffixMatchIndex >= 0)
                {
                    return null;
                }

                suffixMatchIndex = i;
            }
        }

        if (suffixMatchIndex >= 0)
        {
            isPure = specEntries[suffixMatchIndex].IsPure;
            return specEntries[suffixMatchIndex].SpecPath;
        }

        if (hasDir)
        {
            return null;
        }

        int nameMatchIndex = -1;
        for (int i = 0; i < specEntries.Count; i++)
        {
            if (string.Equals(specEntries[i].FileName, attrFileName, StringComparison.OrdinalIgnoreCase))
            {
                if (nameMatchIndex >= 0)
                {
                    return null;
                }

                nameMatchIndex = i;
            }
        }

        if (nameMatchIndex >= 0)
        {
            isPure = specEntries[nameMatchIndex].IsPure;
            return specEntries[nameMatchIndex].SpecPath;
        }

        return null;
    }

    private static bool IsPathSuffixMatch(string fullPath, string relativePath)
    {
        if (!fullPath.EndsWith(relativePath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return fullPath.Length == relativePath.Length
            || fullPath[fullPath.Length - relativePath.Length - 1] == '/';
    }

    private static string NormalizePath(string path)
    {
        string[] rawSegments = path.Trim().Replace('\\', '/').Split('/');
        var segments = new List<string>(rawSegments.Length);
        foreach (string seg in rawSegments)
        {
            if (seg.Length == 0 || string.Equals(seg, ".", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(seg, "..", StringComparison.Ordinal))
            {
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }

                continue;
            }

            segments.Add(seg);
        }

        return string.Join("/", segments);
    }

    private static string GetNormalizedFileName(string normalizedPath)
    {
        int slash = normalizedPath.LastIndexOf('/');
        return slash >= 0 ? normalizedPath[(slash + 1)..] : normalizedPath;
    }

    private static string? GetSpecPathAttribute(INamedTypeSymbol symbol, string attributeMetadataName)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ToDisplayString(), attributeMetadataName, StringComparison.Ordinal)
                && attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is string specPath
                && !string.IsNullOrWhiteSpace(specPath))
            {
                return specPath;
            }
        }

        return null;
    }
}
