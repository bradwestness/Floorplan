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
internal sealed class LoweringContext(Compilation compilation, OverflowMode overflowMode)
{
    public Compilation Compilation { get; } = compilation;

    public OverflowMode OverflowMode { get; } = overflowMode;

    public List<SafetyObligation> SafetyObligations { get; } = [];

    public HashSet<IMethodSymbol> ActiveCallStack { get; } = new(SymbolEqualityComparer.Default);
}
