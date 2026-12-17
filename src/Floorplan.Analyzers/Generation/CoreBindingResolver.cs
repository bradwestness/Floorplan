using Microsoft.CodeAnalysis;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Represents a discovered <c>[FloorplanSpec("...")]</c> type bound to a specification path.
/// </summary>
internal sealed class ResolvedCoreBinding
{
    public ResolvedCoreBinding(INamedTypeSymbol typeSymbol, string specPath, bool isInCurrentAssembly)
    {
        TypeSymbol = typeSymbol;
        SpecPath = specPath;
        IsInCurrentAssembly = isInCurrentAssembly;
    }

    public INamedTypeSymbol TypeSymbol { get; }

    public string SpecPath { get; }

    public bool IsInCurrentAssembly { get; }
}

/// <summary>
/// Discovers <c>[FloorplanSpec]</c> types across the current compilation and referenced assemblies
/// and matches them deterministically to <c>*.cs.v.md</c> specification files.
/// </summary>
internal static class CoreBindingResolver
{
    private const string CoreAttributeMetadataName = "Floorplan.FloorplanSpecAttribute";

    public static List<ResolvedCoreBinding> DiscoverCores(
        Compilation compilation,
        bool includeReferencedAssemblies,
        CancellationToken cancellationToken)
    {
        var results = new List<ResolvedCoreBinding>();
        INamedTypeSymbol? coreAttr = compilation.GetTypeByMetadataName(CoreAttributeMetadataName);
        if (coreAttr is null)
        {
            return results;
        }

        CollectFromNamespace(compilation.Assembly.GlobalNamespace, coreAttr, compilation, isInCurrentAssembly: true, results, cancellationToken);

        if (includeReferencedAssemblies)
        {
            foreach (IAssemblySymbol referenced in compilation.SourceModule.ReferencedAssemblySymbols)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!MayContainFloorplanCores(referenced))
                {
                    continue;
                }

                CollectFromNamespace(referenced.GlobalNamespace, coreAttr, compilation, isInCurrentAssembly: false, results, cancellationToken);
            }
        }

        results.Sort(static (a, b) => string.CompareOrdinal(
            a.TypeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            b.TypeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
        return results;
    }

    public static ResolvedCoreBinding? MatchSpec(string specFilePath, IReadOnlyList<ResolvedCoreBinding> bindings)
    {
        List<ResolvedCoreBinding> currentAssembly = new List<ResolvedCoreBinding>();
        List<ResolvedCoreBinding> referenced = new List<ResolvedCoreBinding>();
        foreach (ResolvedCoreBinding b in bindings)
        {
            if (b.IsInCurrentAssembly)
            {
                currentAssembly.Add(b);
            }
            else
            {
                referenced.Add(b);
            }
        }

        return MatchSpecWithinPool(specFilePath, currentAssembly)
            ?? MatchSpecWithinPool(specFilePath, referenced);
    }

    public static IMethodSymbol? FindMatchingMethod(
        INamedTypeSymbol coreType,
        SpecFunctionModel function,
        Compilation compilation)
    {
        var candidates = new List<IMethodSymbol>();
        foreach (ISymbol member in coreType.GetMembers(function.Name))
        {
            if (member is IMethodSymbol method
                && method.IsStatic
                && method.MethodKind == MethodKind.Ordinary
                && !method.IsGenericMethod
                && method.Parameters.Length == function.Parameters.Length
                && !HasUnsupportedParameterModifiers(method)
                && compilation.IsSymbolAccessibleWithin(method, compilation.Assembly))
            {
                candidates.Add(method);
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        IMethodSymbol? exactNameAndType = FindSingleBestOverload(candidates, function, matchTypes: true);
        if (exactNameAndType is not null)
        {
            return exactNameAndType;
        }

        return FindSingleBestOverload(candidates, function, matchTypes: false);
    }

    internal static string NormalizePath(string path)
    {
        string[] rawSegments = path.Replace('\\', '/').Split('/');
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

    private static ResolvedCoreBinding? MatchSpecWithinPool(string specFilePath, List<ResolvedCoreBinding> pool)
    {
        if (pool.Count == 0)
        {
            return null;
        }

        string normalizedFile = NormalizePath(specFilePath);
        string fileName = GetNormalizedFileName(normalizedFile);

        ResolvedCoreBinding? suffixMatch = null;
        int suffixMatchLength = -1;
        bool suffixAmbiguous = false;

        foreach (ResolvedCoreBinding binding in pool)
        {
            string normalizedAttr = NormalizePath(binding.SpecPath);
            if (normalizedAttr.Length > 0 && IsPathSuffixMatch(normalizedFile, normalizedAttr))
            {
                if (normalizedAttr.Length > suffixMatchLength)
                {
                    suffixMatch = binding;
                    suffixMatchLength = normalizedAttr.Length;
                    suffixAmbiguous = false;
                }
                else if (normalizedAttr.Length == suffixMatchLength)
                {
                    suffixAmbiguous = true;
                }
            }
        }

        if (suffixMatch is not null && !suffixAmbiguous)
        {
            return suffixMatch;
        }

        ResolvedCoreBinding? nameMatch = null;
        foreach (ResolvedCoreBinding binding in pool)
        {
            string normalizedAttr = NormalizePath(binding.SpecPath);
            if (normalizedAttr.IndexOf('/') >= 0)
            {
                continue;
            }

            if (string.Equals(normalizedAttr, fileName, StringComparison.OrdinalIgnoreCase))
            {
                if (nameMatch is not null)
                {
                    return null;
                }

                nameMatch = binding;
            }
        }

        return nameMatch;
    }

    private static IMethodSymbol? FindSingleBestOverload(
        List<IMethodSymbol> candidates,
        SpecFunctionModel function,
        bool matchTypes)
    {
        IMethodSymbol? matched = null;
        foreach (IMethodSymbol candidate in candidates)
        {
            bool matches = true;
            for (int i = 0; i < function.Parameters.Length; i++)
            {
                IParameterSymbol param = candidate.Parameters[i];
                if (!string.Equals(param.Name, function.Parameters[i].Name, StringComparison.Ordinal))
                {
                    matches = false;
                    break;
                }

                if (matchTypes && !TypeMatchesSpecName(param.Type, function.Parameters[i].TypeName))
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                if (matched is not null)
                {
                    return null;
                }

                matched = candidate;
            }
        }

        return matched;
    }

    private static bool TypeMatchesSpecName(ITypeSymbol type, string specTypeName)
    {
        string minimal = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        return string.Equals(minimal, specTypeName, StringComparison.Ordinal)
            || string.Equals(type.Name, specTypeName, StringComparison.Ordinal);
    }

    private static bool HasUnsupportedParameterModifiers(IMethodSymbol method)
    {
        foreach (IParameterSymbol param in method.Parameters)
        {
            if (param.RefKind != RefKind.None || param.IsParams)
            {
                return true;
            }
        }

        return false;
    }

    private static bool MayContainFloorplanCores(IAssemblySymbol assembly)
    {
        if (string.Equals(assembly.Name, "Floorplan", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (AssemblyIdentity identity in assembly.Modules.SelectMany(static m => m.ReferencedAssemblies))
        {
            if (string.Equals(identity.Name, "Floorplan", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectFromNamespace(
        INamespaceSymbol ns,
        INamedTypeSymbol coreAttr,
        Compilation compilation,
        bool isInCurrentAssembly,
        List<ResolvedCoreBinding> results,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (INamedTypeSymbol type in ns.GetTypeMembers())
        {
            CollectFromType(type, coreAttr, compilation, isInCurrentAssembly, results, cancellationToken);
        }

        foreach (INamespaceSymbol child in ns.GetNamespaceMembers())
        {
            CollectFromNamespace(child, coreAttr, compilation, isInCurrentAssembly, results, cancellationToken);
        }
    }

    private static void CollectFromType(
        INamedTypeSymbol type,
        INamedTypeSymbol coreAttr,
        Compilation compilation,
        bool isInCurrentAssembly,
        List<ResolvedCoreBinding> results,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (type.IsGenericType)
        {
            return;
        }

        if (compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
        {
            string? specPath = GetCoreSpecPath(type, coreAttr);
            if (specPath is not null)
            {
                results.Add(new ResolvedCoreBinding(type, specPath, isInCurrentAssembly));
            }
        }

        foreach (INamedTypeSymbol nested in type.GetTypeMembers())
        {
            CollectFromType(nested, coreAttr, compilation, isInCurrentAssembly, results, cancellationToken);
        }
    }

    private static string? GetCoreSpecPath(INamedTypeSymbol symbol, INamedTypeSymbol coreAttr)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, coreAttr)
                && attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is string specPath
                && !string.IsNullOrWhiteSpace(specPath))
            {
                return specPath;
            }
        }

        return null;
    }

    private static string GetNormalizedFileName(string normalizedPath)
    {
        int slash = normalizedPath.LastIndexOf('/');
        return slash >= 0 ? normalizedPath.Substring(slash + 1) : normalizedPath;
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
}
