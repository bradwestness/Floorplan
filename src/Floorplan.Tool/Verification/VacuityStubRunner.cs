using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Candidate trivial constant stub kind tested by Stage 10 (<c>vacuity</c>, Core v0.5 §6.5).
/// </summary>
internal enum VacuityStubKind
{
    BoolTrue,
    BoolFalse,
    Zero,
    EmptyString,
    EmptyBytes,
}

/// <summary>
/// A single trivial constant stub candidate for a <c>## Behavior</c> export's return type.
/// </summary>
internal readonly record struct VacuityStubCandidate(
    string ActualWitness,
    string DisplayLabel,
    string CSharpExpr,
    VacuityStubKind Kind);

/// <summary>
/// Compiles a trivial constant stub override of a single <c>## Behavior</c> method and runs
/// declared <c>#### Fuzz</c> / <c>#### Simulate</c> checks to determine whether those checks
/// refute the stub (Core v0.5 Stage 10 <c>vacuity</c>).
/// </summary>
internal static class VacuityStubRunner
{
    public static bool IsRefutedByStubbedFuzzOrSimulate(
        CSharpCompilation compilation,
        FloorplanSpec spec,
        SpecFunction fn,
        VacuityStubCandidate stub,
        CoreBinding? core,
        IReadOnlyList<INamedTypeSymbol>? shellTypes)
    {
        if (fn.FuzzProperties.Count == 0 && fn.Simulations.Count == 0)
        {
            return false;
        }

        INamedTypeSymbol? ownerType = core?.Type
            ?? shellTypes?.FirstOrDefault(t => CompletenessMethodResolver.FindMatchingSymbol(t, fn) is not null);
        if (ownerType is null)
        {
            return false;
        }

        MethodDeclarationSyntax? methodSyntax = CompletenessMethodResolver.FindMatchingMethod(compilation, ownerType, fn, out _, out _);
        if (methodSyntax is null)
        {
            return false;
        }

        SyntaxTree oldTree = methodSyntax.SyntaxTree;
        ArrowExpressionClauseSyntax stubArrow = SyntaxFactory.ArrowExpressionClause(SyntaxFactory.ParseExpression(stub.CSharpExpr));
        MethodDeclarationSyntax stubMethod = methodSyntax
            .WithBody(null)
            .WithExpressionBody(stubArrow)
            .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken));
        SyntaxTree newTree = oldTree.WithRootAndOptions(
            oldTree.GetRoot().ReplaceNode(methodSyntax, stubMethod),
            oldTree.Options);
        CSharpCompilation stubCompilation = compilation.ReplaceSyntaxTree(oldTree, newTree);
        string typeFullName = CompletenessMethodResolver.GetClrMetadataName(ownerType);

        using var emitted = new EmittedCoreAssembly(stubCompilation);
        if (!emitted.TryGetAssembly(out _, out _))
        {
            return false;
        }

        if (fn.FuzzProperties.Count > 0
            && FuzzRunner.RunFuzzProperties(stubCompilation, typeFullName, fn, spec.Constants, out _, emitted).Count > 0)
        {
            return true;
        }

        return fn.Simulations.Count > 0
            && SimulateRunner.RunSimulations(stubCompilation, typeFullName, fn, spec.Constants, out _, emitted).Count > 0;
    }
}
