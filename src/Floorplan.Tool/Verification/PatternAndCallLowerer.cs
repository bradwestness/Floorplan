using System.Collections.Immutable;
using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lowers struct property reads, pure <c>string</c> member operations,
/// and cross-<c>[FloorplanCore]</c> calls to SMT-LIB2.
/// </summary>
internal static class PatternAndCallLowerer
{
    private const string CoreAttributeName = "Floorplan.FloorplanCoreAttribute";

    public static LoweredValue LowerPropertyReference(
        IPropertyReferenceOperation propRef,
        Func<IOperation, LoweredValue> lowerExpr,
        OverflowMode overflowMode = OverflowMode.Unbounded)
    {
        if (propRef.Property.ContainingType?.SpecialType == SpecialType.System_String
            && propRef.Property.Name == "Length"
            && propRef.Instance is not null)
        {
            if (BitVecSmt.GetBitWidth(overflowMode) > 0)
            {
                throw new NotSupportedException(
                    $"string.Length is not supported in '{overflowMode}' bit-vector mode.");
            }

            return LoweredValue.FromScalar($"(str.len {lowerExpr(propRef.Instance).RequireScalar()})");
        }

        if (propRef.Instance is not null)
        {
            LoweredValue instance = lowerExpr(propRef.Instance);
            if (instance.Fields.TryGetValue(propRef.Property.Name, out string? fieldSmt))
            {
                return LoweredValue.FromScalar(fieldSmt);
            }
        }

        throw new NotSupportedException($"Property '{propRef.Property.ContainingType?.Name}.{propRef.Property.Name}' is not supported in SMT.");
    }

    public static LoweredValue LowerInvocation(
        IInvocationOperation invocation,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        IMethodSymbol target = invocation.TargetMethod;
        if (target.ContainingType?.SpecialType == SpecialType.System_String)
        {
            return LowerStringInvocation(invocation, target, lowerExpr);
        }

        if (target.IsStatic && HasFloorplanCoreAttribute(target.ContainingType))
        {
            return InlineFloorplanCoreCall(invocation, target, lowerExpr, context, pathCondition);
        }

        throw new NotSupportedException($"Method call '{target.ContainingType?.Name}.{target.Name}' is not yet supported in SMT.");
    }

    private static LoweredValue LowerStringInvocation(
        IInvocationOperation invocation,
        IMethodSymbol target,
        Func<IOperation, LoweredValue> lowerExpr)
    {
        if (target.Name == "Equals" && invocation.Arguments.Length >= 2 && target.IsStatic)
        {
            string left = lowerExpr(invocation.Arguments[0].Value).RequireScalar();
            string right = lowerExpr(invocation.Arguments[1].Value).RequireScalar();
            return LoweredValue.FromScalar($"(= {left} {right})");
        }

        if (invocation.Instance is not null && invocation.Arguments.Length >= 1)
        {
            string instance = lowerExpr(invocation.Instance).RequireScalar();
            string arg0 = lowerExpr(invocation.Arguments[0].Value).RequireScalar();
            string smt = target.Name switch
            {
                "StartsWith" => $"(str.prefixof {arg0} {instance})",
                "EndsWith" => $"(str.suffixof {arg0} {instance})",
                "Contains" => $"(str.contains {instance} {arg0})",
                _ => throw new NotSupportedException($"String method '{target.Name}' is not supported in SMT."),
            };
            return LoweredValue.FromScalar(smt);
        }

        throw new NotSupportedException($"String call '{target.Name}' is not supported in SMT.");
    }

    private static LoweredValue InlineFloorplanCoreCall(
        IInvocationOperation invocation,
        IMethodSymbol target,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        if (target.DeclaringSyntaxReferences.Length == 0)
        {
            throw new NotSupportedException($"Cross-core callee '{target.ContainingType.Name}.{target.Name}' has no available source body in this compilation.");
        }

        if (!context.ActiveCallStack.Add(target))
        {
            throw new NotSupportedException($"Recursive call to '{target.ContainingType.Name}.{target.Name}' is not supported without a termination measure.");
        }

        try
        {
            SyntaxNode syntax = target.DeclaringSyntaxReferences[0].GetSyntax();
            SemanticModel model = context.Compilation.GetSemanticModel(syntax.SyntaxTree);
            IOperation? calleeOp = model.GetOperation(syntax);
            if (calleeOp is null)
            {
                throw new NotSupportedException($"Unable to inspect Roslyn IOperation for cross-core callee '{target.Name}'.");
            }

            ImmutableDictionary<string, LoweredValue>.Builder calleeEnv =
                ImmutableDictionary.CreateBuilder<string, LoweredValue>(StringComparer.Ordinal);
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (arg.Parameter is not null)
                {
                    calleeEnv[arg.Parameter.Name] = lowerExpr(arg.Value);
                }
            }

            return CSharpBodyLowerer.LowerMethodBody(target, calleeOp, context, calleeEnv.ToImmutable(), pathCondition);
        }
        finally
        {
            context.ActiveCallStack.Remove(target);
        }
    }

    private static bool HasFloorplanCoreAttribute(INamedTypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }

        foreach (AttributeData attr in type.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ToDisplayString(), CoreAttributeName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
