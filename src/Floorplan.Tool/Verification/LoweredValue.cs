using System.Collections.Immutable;
using Floorplan.Spec;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Callback that lowers an <see cref="IOperation"/> under a scoped local-variable environment and path condition.
/// </summary>
internal delegate LoweredValue EnvExprLowerer(
    IOperation operation,
    ImmutableDictionary<string, LoweredValue> env,
    string pathCondition);

/// <summary>
/// A symbolic SMT-LIB2 value produced by lowering a C# expression: either a single scalar term
/// or a flattened map of <c>readonly record struct</c> field/property names to SMT-LIB2 terms.
/// </summary>
internal sealed record LoweredValue(
    string? Scalar,
    ImmutableDictionary<string, string> Fields)
{
    public static LoweredValue FromScalar(string smtTerm)
    {
        return new(smtTerm, ImmutableDictionary<string, string>.Empty);
    }

    public static LoweredValue FromStruct(ImmutableDictionary<string, string> fields)
    {
        return new(null, fields);
    }

    public string RequireScalar()
    {
        if (Scalar is null)
        {
            throw new NotSupportedException("Expected a scalar SMT expression, but encountered a composite struct value.");
        }

        return Scalar;
    }
}

/// <summary>
/// A checked arithmetic overflow or division-by-zero proof obligation collected during lowering.
/// </summary>
/// <param name="Description">Human-readable description of the checked operation.</param>
/// <param name="AssertionSmt">SMT-LIB2 boolean formula that must hold for all valid inputs.</param>
internal sealed record SafetyObligation(string Description, string AssertionSmt);

/// <summary>
/// Shared lowering context for a single Z3 proof run (supporting cross-core inlining and checked overflow collection).
/// </summary>
internal sealed class LoweringContext
{
    public LoweringContext(
        Compilation compilation,
        OverflowMode overflowMode,
        IReadOnlyDictionary<string, FloorplanSpec>? workspaceSpecs = null,
        IReadOnlySet<string>? violatedTrees = null,
        IReadOnlySet<string>? rejectedSpecPaths = null,
        INamedTypeSymbol? callerType = null)
        : this(
            compilation,
            overflowMode,
            [],
            new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default),
            workspaceSpecs,
            new Dictionary<string, FloorplanSpec?>(StringComparer.OrdinalIgnoreCase),
            violatedTrees,
            rejectedSpecPaths,
            callerType)
    {
    }

    private LoweringContext(
        Compilation compilation,
        OverflowMode overflowMode,
        List<SafetyObligation> safetyObligations,
        HashSet<IMethodSymbol> activeCallStack,
        IReadOnlyDictionary<string, FloorplanSpec>? workspaceSpecs,
        Dictionary<string, FloorplanSpec?> specCache,
        IReadOnlySet<string>? violatedTrees,
        IReadOnlySet<string>? rejectedSpecPaths,
        INamedTypeSymbol? callerType)
    {
        Compilation = compilation;
        OverflowMode = overflowMode;
        SafetyObligations = safetyObligations;
        ActiveCallStack = activeCallStack;
        WorkspaceSpecs = workspaceSpecs;
        _specCache = specCache;
        ViolatedTrees = violatedTrees;
        RejectedSpecPaths = rejectedSpecPaths;
        CallerType = callerType;
    }

    private readonly Dictionary<string, FloorplanSpec?> _specCache;

    public Compilation Compilation { get; }

    public OverflowMode OverflowMode { get; }

    public List<SafetyObligation> SafetyObligations { get; }

    public HashSet<IMethodSymbol> ActiveCallStack { get; }

    public IReadOnlyDictionary<string, FloorplanSpec>? WorkspaceSpecs { get; }

    public IReadOnlySet<string>? ViolatedTrees { get; }

    public IReadOnlySet<string>? RejectedSpecPaths { get; }

    public INamedTypeSymbol? CallerType { get; }

    public LoweringContext WithCompilation(Compilation compilation)
    {
        if (ReferenceEquals(compilation, Compilation))
        {
            return this;
        }

        return new LoweringContext(
            compilation,
            OverflowMode,
            SafetyObligations,
            ActiveCallStack,
            WorkspaceSpecs,
            _specCache,
            ViolatedTrees,
            RejectedSpecPaths,
            CallerType);
    }

    public FloorplanSpec? TryResolveSpecForType(INamedTypeSymbol? type, string? sourceFilePath)
    {
        string? attrPath = GetSpecAttributePath(type);
        if (attrPath is null)
        {
            return null;
        }

        string cacheKey = $"{sourceFilePath ?? string.Empty}|{attrPath}";
        if (_specCache.TryGetValue(cacheKey, out FloorplanSpec? cached))
        {
            return cached;
        }

        FloorplanSpec? resolved = IsRejectedSpec(sourceFilePath, attrPath)
            ? null
            : TryFindSpecInWorkspace(attrPath) ?? TryLoadSpecFromDisk(sourceFilePath, attrPath);
        _specCache[cacheKey] = resolved;
        return resolved;
    }

    public bool IsRejectedSpec(string? sourceFilePath, string attrPath)
    {
        if (RejectedSpecPaths is not { Count: > 0 })
        {
            return false;
        }

        string normalized = attrPath.Replace('\\', '/');
        bool hasDir = normalized.Contains('/', StringComparison.Ordinal);
        string? candidateFull = ResolveDiskCandidate(sourceFilePath, attrPath);

        foreach (string rejected in RejectedSpecPaths)
        {
            if (candidateFull is not null && string.Equals(candidateFull, rejected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string normRejected = rejected.Replace('\\', '/');
            if (normRejected.EndsWith("/" + normalized, StringComparison.OrdinalIgnoreCase)
                || string.Equals(normRejected, normalized, StringComparison.OrdinalIgnoreCase)
                || (!hasDir && string.Equals(Path.GetFileName(normRejected), normalized, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ResolveDiskCandidate(string? sourceFilePath, string attrPath)
    {
        string? dir = string.IsNullOrWhiteSpace(sourceFilePath) ? null : Path.GetDirectoryName(sourceFilePath);
        if (string.IsNullOrEmpty(dir))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(Path.Combine(dir, attrPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public static bool HasSpecAttribute(INamedTypeSymbol? type) => GetSpecAttributePath(type) is not null;

    public static string? GetSpecAttributePath(INamedTypeSymbol? type)
    {
        if (type is null)
        {
            return null;
        }

        foreach (AttributeData attr in type.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ToDisplayString(), "Floorplan.FloorplanSpecAttribute", StringComparison.Ordinal)
                && attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is string raw
                && !string.IsNullOrWhiteSpace(raw))
            {
                return raw.Trim();
            }
        }

        return null;
    }

    private FloorplanSpec? TryFindSpecInWorkspace(string attrPath)
    {
        if (WorkspaceSpecs is null)
        {
            return null;
        }

        string normalized = attrPath.Replace('\\', '/');
        bool hasDir = normalized.Contains('/', StringComparison.Ordinal);
        foreach ((string path, FloorplanSpec spec) in WorkspaceSpecs)
        {
            string normPath = path.Replace('\\', '/');
            if (normPath.EndsWith("/" + normalized, StringComparison.OrdinalIgnoreCase)
                || string.Equals(normPath, normalized, StringComparison.OrdinalIgnoreCase)
                || (!hasDir && string.Equals(Path.GetFileName(normPath), normalized, StringComparison.OrdinalIgnoreCase)))
            {
                return spec;
            }
        }

        return null;
    }

    private static FloorplanSpec? TryLoadSpecFromDisk(string? sourceFilePath, string attrPath)
    {
        string? dir = string.IsNullOrWhiteSpace(sourceFilePath) ? null : Path.GetDirectoryName(sourceFilePath);
        if (string.IsNullOrEmpty(dir))
        {
            return null;
        }

        string candidate = Path.GetFullPath(Path.Combine(dir, attrPath));
        if (!File.Exists(candidate))
        {
            return null;
        }

        try
        {
            return SpecParser.Parse(File.ReadAllText(candidate));
        }
        catch (Exception ex) when (ex is SpecParseException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
