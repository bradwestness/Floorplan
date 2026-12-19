using System.Collections.Immutable;
using Floorplan.Analyzers.Permissions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Analyzers;

/// <summary>
/// Enforces read-only purity for array operations inside pure <c>[FloorplanSpec]</c> types (<c>FP0003</c>):
/// forbids array allocations (<c>new byte[...]</c> / array collection expressions), array element mutations,
/// <c>ref</c>/<c>out</c> element aliasing, and writable <c>Span&lt;T&gt;</c>/<c>Memory&lt;T&gt;</c> views.
/// </summary>
internal static class PureArrayMutationAnalyzer
{
    private static readonly ImmutableHashSet<string> MutatingArrayMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Clear",
        "Fill",
        "Reverse",
        "Sort",
        "Copy",
        "ConstrainedCopy",
        "SetValue",
        "Resize");

    public static void AnalyzeOperation(OperationAnalysisContext context, SpecPermissionIndex index)
    {
        INamedTypeSymbol? enclosing = FindEnclosingPureSpecType(context.ContainingSymbol, index);
        if (enclosing is null)
        {
            return;
        }

        IOperation op = context.Operation;
        switch (op)
        {
            case IArrayCreationOperation arrayCreation:
                Report(context, op.Syntax.GetLocation(), "array allocation", arrayCreation.Type?.ToDisplayString() ?? "array");
                break;

            case ICollectionExpressionOperation { Type: IArrayTypeSymbol arrType }:
                Report(context, op.Syntax.GetLocation(), "array allocation", arrType.ToDisplayString());
                break;

            case ISimpleAssignmentOperation { Target: IArrayElementReferenceOperation elemRef }:
                Report(context, op.Syntax.GetLocation(), "array element mutation", elemRef.ArrayReference.Type?.ToDisplayString() ?? "array");
                break;

            case ICompoundAssignmentOperation { Target: IArrayElementReferenceOperation elemRef }:
                Report(context, op.Syntax.GetLocation(), "array element mutation", elemRef.ArrayReference.Type?.ToDisplayString() ?? "array");
                break;

            case IIncrementOrDecrementOperation { Target: IArrayElementReferenceOperation elemRef }:
                Report(context, op.Syntax.GetLocation(), "array element mutation", elemRef.ArrayReference.Type?.ToDisplayString() ?? "array");
                break;

            case IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out, Value: IArrayElementReferenceOperation elemRef }:
                Report(context, op.Syntax.GetLocation(), "by-ref array element mutation", elemRef.ArrayReference.Type?.ToDisplayString() ?? "array");
                break;

            case IObjectCreationOperation { Type: INamedTypeSymbol createdType } when IsWritableSpanOrMemory(createdType):
                Report(context, op.Syntax.GetLocation(), "writable span/memory view", createdType.ToDisplayString());
                break;

            case IInvocationOperation invocation:
                AnalyzeInvocation(context, invocation);
                break;
        }
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, IInvocationOperation invocation)
    {
        IMethodSymbol target = invocation.TargetMethod;
        string? containingType = target.ContainingType?.ToDisplayString();

        if (string.Equals(containingType, "System.Array", StringComparison.Ordinal)
            && MutatingArrayMethods.Contains(target.Name))
        {
            Report(context, invocation.Syntax.GetLocation(), $"mutating call '{containingType}.{target.Name}'", "System.Array");
            return;
        }

        if (string.Equals(containingType, "System.Buffer", StringComparison.Ordinal)
            && string.Equals(target.Name, "BlockCopy", StringComparison.Ordinal))
        {
            Report(context, invocation.Syntax.GetLocation(), "mutating call 'System.Buffer.BlockCopy'", "System.Array");
            return;
        }

        if (invocation.Type is INamedTypeSymbol returnNamed && IsWritableSpanOrMemory(returnNamed))
        {
            Report(context, invocation.Syntax.GetLocation(), $"writable view '{target.Name}'", returnNamed.ToDisplayString());
        }
    }

    private static bool IsWritableSpanOrMemory(INamedTypeSymbol named)
    {
        return (named.Name == "Span" || named.Name == "Memory")
            && named.TypeArguments.Length == 1
            && string.Equals(named.ContainingNamespace?.ToDisplayString(), "System", StringComparison.Ordinal);
    }

    private static INamedTypeSymbol? FindEnclosingPureSpecType(ISymbol? symbol, SpecPermissionIndex index)
    {
        for (INamedTypeSymbol? type = symbol?.ContainingType; type is not null; type = type.ContainingType)
        {
            if (SpecPermissionIndex.FindAttributedShellType(type) is not null)
            {
                return index.IsEffectfulSpec(type) ? null : type;
            }
        }

        return null;
    }

    private static void Report(OperationAnalysisContext context, Location location, string operationDisplay, string typeDisplay)
    {
        context.ReportDiagnostic(Diagnostic.Create(
            DiagnosticDescriptors.DisallowedCoreType,
            location,
            operationDisplay,
            typeDisplay));
    }
}
