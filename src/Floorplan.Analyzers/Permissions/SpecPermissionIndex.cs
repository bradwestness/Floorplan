using System.Collections.Immutable;
using Floorplan.Analyzers.Generation;
using Microsoft.CodeAnalysis;

namespace Floorplan.Analyzers.Permissions;

/// <summary>
/// Indexes <c>## Permissions</c> policies from <c>AdditionalFiles</c> (<c>*.cs.v.md</c>)
/// and assembly-level <c>[assembly: FloorplanSpecPermissions(...)]</c> metadata across project references.
/// </summary>
internal sealed class SpecPermissionIndex
{
    internal const string SpecAttributeName = "Floorplan.FloorplanSpecAttribute";
    internal const string ShellAttributeName = SpecAttributeName;
    internal const string CapabilityAttributeName = "Floorplan.FloorplanCapabilityAttribute";
    private const string SpecPermissionsAttributeName = "Floorplan.FloorplanSpecPermissionsAttribute";

    private readonly Compilation _compilation;
    private readonly List<SpecPermissionPolicy> _additionalEntries;
    private readonly Dictionary<IAssemblySymbol, List<SpecPermissionPolicy>> _assemblyPolicies;

    private SpecPermissionIndex(
        Compilation compilation,
        List<SpecPermissionPolicy> additionalEntries,
        Dictionary<IAssemblySymbol, List<SpecPermissionPolicy>> assemblyPolicies)
    {
        _compilation = compilation;
        _additionalEntries = additionalEntries;
        _assemblyPolicies = assemblyPolicies;
    }

    public static SpecPermissionIndex Build(
        Compilation compilation,
        ImmutableArray<AdditionalText> additionalFiles,
        CancellationToken cancellationToken)
    {
        var additionalEntries = new List<SpecPermissionPolicy>();
        foreach (AdditionalText file in additionalFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!file.Path.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? text = file.GetText(cancellationToken)?.ToString();
            SpecParseResult parsed = SpecMarkdownParser.Parse(file.Path, text);
            if (parsed.Document is null || parsed.Errors.Length > 0)
            {
                continue;
            }

            string normalized = CoreBindingResolver.NormalizePath(file.Path);
            string fileName = GetNormalizedFileName(normalized);
            ImmutableHashSet<string> invariantTypes = ExtractInvariantTypeNames(text);
            SpecPermissionPolicy policy = FromModel(fileName, normalized, parsed.Document.Permissions, invariantTypes);
            additionalEntries.Add(policy);
        }

        var assemblyPolicies = new Dictionary<IAssemblySymbol, List<SpecPermissionPolicy>>(SymbolEqualityComparer.Default);
        foreach (MetadataReference reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol asm)
            {
                CollectAssemblyPolicies(asm, assemblyPolicies);
            }
        }

        return new SpecPermissionIndex(compilation, additionalEntries, assemblyPolicies);
    }

    public bool IsEffectfulSpec(INamedTypeSymbol type)
    {
        return TryResolveForShell(type, out SpecPermissionPolicy? policy, out _, out _) && policy is { IsEffectful: true };
    }

    public bool IsVerifiedPureSpec(INamedTypeSymbol type)
    {
        INamedTypeSymbol? attributed = FindAttributedShellType(type);
        if (attributed is null)
        {
            return false;
        }

        string? specPath = GetAttributeSpecPath(attributed, SpecAttributeName);
        if (specPath is null || string.IsNullOrWhiteSpace(specPath))
        {
            return true;
        }

        return TryResolveForShell(type, out SpecPermissionPolicy? policy, out _, out _) && policy is { IsPure: true };
    }

    public bool TryResolveForShell(
        INamedTypeSymbol shellType,
        out SpecPermissionPolicy? policy,
        out string? specPath,
        out string? error)
    {
        policy = null;
        error = null;
        specPath = null;

        INamedTypeSymbol? attributedShell = FindAttributedShellType(shellType);
        if (attributedShell is null)
        {
            return false;
        }

        specPath = GetAttributeSpecPath(attributedShell, ShellAttributeName);
        if (specPath is null || string.IsNullOrWhiteSpace(specPath))
        {
            return false;
        }

        string trimmedSpec = specPath.Trim();
        if (IsForeignSpecPath(trimmedSpec))
        {
            return false;
        }

        string normalizedQuery = CoreBindingResolver.NormalizePath(trimmedSpec);
        string fileName = GetNormalizedFileName(normalizedQuery);

        bool isCurrentAssembly = SymbolEqualityComparer.Default.Equals(attributedShell.ContainingAssembly, _compilation.Assembly);
        if (isCurrentAssembly)
        {
            List<SpecPermissionPolicy> matches = FindMatches(_additionalEntries, normalizedQuery, fileName);
            if (matches.Count == 1)
            {
                policy = matches[0];
                return true;
            }

            error = matches.Count > 1
                ? $"specification path '{trimmedSpec}' matched {matches.Count} files in AdditionalFiles; specify a more specific relative path"
                : $"governing specification '{trimmedSpec}' was not found in AdditionalFiles (or failed parsing)";
            return false;
        }

        if (_assemblyPolicies.TryGetValue(attributedShell.ContainingAssembly, out List<SpecPermissionPolicy>? asmList))
        {
            List<SpecPermissionPolicy> asmMatches = FindMatches(asmList, normalizedQuery, fileName);
            if (asmMatches.Count == 0 && normalizedQuery.IndexOf('/') >= 0)
            {
                asmMatches = asmList.Where(p => string.Equals(p.SpecFileName, fileName, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            if (asmMatches.Count == 1)
            {
                policy = asmMatches[0];
                return true;
            }

            if (asmMatches.Count > 1)
            {
                error = $"specification '{trimmedSpec}' matched {asmMatches.Count} permission policies in assembly '{attributedShell.ContainingAssembly.Name}'; specify a relative path";
                return false;
            }
        }

        error = $"governing specification '{trimmedSpec}' was not found in assembly '{attributedShell.ContainingAssembly.Name}' metadata";
        return false;
    }

    public static INamedTypeSymbol? FindAttributedShellType(INamedTypeSymbol? type)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.BaseType)
        {
            if (HasAttribute(cur, ShellAttributeName))
            {
                return cur;
            }
        }

        return null;
    }

    public static string? GetAttributeSpecPath(INamedTypeSymbol type, string attributeMetadataName)
    {
        AttributeData? attr = FindAttribute(type, attributeMetadataName);
        if (attr is null || attr.ConstructorArguments.Length == 0)
        {
            return null;
        }

        return attr.ConstructorArguments[0].Value as string;
    }

    public static string? GetCapabilityCategory(INamedTypeSymbol capabilityInterface)
    {
        AttributeData? attr = FindAttribute(capabilityInterface, CapabilityAttributeName);
        if (attr is null)
        {
            return null;
        }

        foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
        {
            if (string.Equals(named.Key, "Capability", StringComparison.Ordinal)
                && named.Value.Value is string category
                && !string.IsNullOrWhiteSpace(category))
            {
                return category.Trim();
            }
        }

        return null;
    }

    public static bool HasAttribute(INamedTypeSymbol type, string attributeMetadataName)
    {
        return FindAttribute(type, attributeMetadataName) is not null;
    }

    public static string CanonicalizeToken(string token)
    {
        string trimmed = token.Trim();
        string lower = trimmed.ToLowerInvariant();
        return lower switch
        {
            "pure" or "alloc" or "io" or "clock" or "rng" or "async" or "fs" or "http" or "db" or "net" or "tenant" => lower,
            _ => trimmed,
        };
    }

    public static string GetNormalizedFileName(string normalizedPath)
    {
        int slash = normalizedPath.LastIndexOf('/');
        return slash >= 0 ? normalizedPath.Substring(slash + 1) : normalizedPath;
    }

    private static List<SpecPermissionPolicy> FindMatches(
        List<SpecPermissionPolicy> entries,
        string normalizedQuery,
        string fileName)
    {
        var matches = new List<SpecPermissionPolicy>();
        bool hasDirectory = normalizedQuery.IndexOf('/') >= 0;

        foreach (SpecPermissionPolicy candidate in entries)
        {
            bool suffixMatch = candidate.NormalizedSpecPath.EndsWith("/" + normalizedQuery, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.NormalizedSpecPath, normalizedQuery, StringComparison.OrdinalIgnoreCase);
            bool nameMatch = !hasDirectory
                && string.Equals(candidate.SpecFileName, fileName, StringComparison.OrdinalIgnoreCase);
            if (suffixMatch || nameMatch)
            {
                matches.Add(candidate);
            }
        }

        return matches;
    }

    private static void CollectAssemblyPolicies(
        IAssemblySymbol assembly,
        Dictionary<IAssemblySymbol, List<SpecPermissionPolicy>> target)
    {
        if (target.ContainsKey(assembly))
        {
            return;
        }

        var list = new List<SpecPermissionPolicy>();
        foreach (AttributeData attr in assembly.GetAttributes())
        {
            if (!string.Equals(attr.AttributeClass?.ToDisplayString(), SpecPermissionsAttributeName, StringComparison.Ordinal)
                || attr.ConstructorArguments.Length < 4)
            {
                continue;
            }

            if (attr.ConstructorArguments[0].Value is not string rawSpecPath
                || string.IsNullOrWhiteSpace(rawSpecPath)
                || attr.ConstructorArguments[1].Value is not string mode
                || string.IsNullOrWhiteSpace(mode))
            {
                continue;
            }

            string normalized = CoreBindingResolver.NormalizePath(rawSpecPath);
            string fileName = GetNormalizedFileName(normalized);
            string? allowedRaw = attr.ConstructorArguments[2].Value as string;
            string? deniedRaw = attr.ConstructorArguments[3].Value as string;
            string? auth = attr.ConstructorArguments.Length > 4 ? attr.ConstructorArguments[4].Value as string : null;
            string? tenant = attr.ConstructorArguments.Length > 5 ? attr.ConstructorArguments[5].Value as string : null;

            list.Add(BuildPolicy(
                fileName,
                normalized,
                mode,
                SplitCsv(allowedRaw),
                SplitCsv(deniedRaw),
                auth,
                tenant));
        }

        if (list.Count > 0)
        {
            target[assembly] = list;
        }
    }

    private static SpecPermissionPolicy FromModel(
        string fileName,
        string normalizedPath,
        SpecPermissionsModel model,
        ImmutableHashSet<string> invariantTypes)
    {
        return BuildPolicy(fileName, normalizedPath, model.Mode, model.Allowed, model.Denied, model.AuthRequirement, model.TenantRequirement, invariantTypes);
    }

    internal static bool IsForeignSpecPath(string? path)
    {
        return path is not null
            && path.EndsWith(".v.md", StringComparison.OrdinalIgnoreCase)
            && !path.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase);
    }

    private static ImmutableHashSet<string> ExtractInvariantTypeNames(string? markdown)
    {
        if (markdown is null || markdown.Length == 0)
        {
            return ImmutableHashSet<string>.Empty;
        }

        ImmutableHashSet<string>.Builder builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        bool inInvariants = false;
        bool inFence = false;
        foreach (string rawLine in markdown.Split('\n'))
        {
            string trimmed = rawLine.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }

            if (inFence)
            {
                continue;
            }

            if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                inInvariants = string.Equals(trimmed.Substring(3).Trim(), "Invariants", StringComparison.Ordinal);
                continue;
            }

            if (!inInvariants || !trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                continue;
            }

            string body = trimmed.Substring(2).TrimStart();
            int colon = body.IndexOf(':');
            if (colon > 0)
            {
                string typeName = body.Substring(0, colon).Trim('`', ' ');
                if (typeName.Length > 0)
                {
                    builder.Add(typeName);
                }
            }
        }

        return builder.ToImmutable();
    }

    private static SpecPermissionPolicy BuildPolicy(
        string fileName,
        string normalizedPath,
        string mode,
        IEnumerable<string> rawAllowed,
        IEnumerable<string> rawDenied,
        string? auth,
        string? tenant,
        ImmutableHashSet<string>? invariantTypes = null)
    {
        ImmutableHashSet<string>.Builder allowed = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (string item in rawAllowed)
        {
            AddExpandedToken(item, allowed);
        }

        ImmutableHashSet<string>.Builder denied = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (string item in rawDenied)
        {
            AddExpandedToken(item, denied);
        }

        return new SpecPermissionPolicy(
            fileName,
            normalizedPath,
            mode.Trim().ToLowerInvariant(),
            allowed.ToImmutable(),
            denied.ToImmutable(),
            auth,
            tenant,
            invariantTypes);
    }

    private static void AddExpandedToken(string raw, ImmutableHashSet<string>.Builder set)
    {
        string canonical = CanonicalizeToken(raw);
        if (!string.Equals(canonical, "pure", StringComparison.Ordinal) && canonical.Length > 0)
        {
            set.Add(canonical);
        }
    }

    private static IEnumerable<string> SplitCsv(string? raw)
    {
        if (raw is null || string.IsNullOrWhiteSpace(raw))
        {
            yield break;
        }

        foreach (string part in raw.Split(','))
        {
            string trimmed = part.Trim();
            if (trimmed.Length > 0)
            {
                yield return trimmed;
            }
        }
    }

    private static AttributeData? FindAttribute(INamedTypeSymbol type, string attributeMetadataName)
    {
        foreach (AttributeData attribute in type.GetAttributes())
        {
            if (string.Equals(attribute.AttributeClass?.ToDisplayString(), attributeMetadataName, StringComparison.Ordinal))
            {
                return attribute;
            }
        }

        return null;
    }
}
