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
        LoweringContext context,
        string pathCondition)
    {
        if (NullableSmtHelper.TryLowerPropertyReference(propRef, lowerExpr, context, pathCondition) is LoweredValue nullableProp)
        {
            return nullableProp;
        }

        OverflowMode overflowMode = context.OverflowMode;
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
        if (NullableSmtHelper.TryLowerInvocation(invocation, lowerExpr, context.OverflowMode) is LoweredValue nullableCall)
        {
            return nullableCall;
        }

        if (target.ContainingType?.SpecialType == SpecialType.System_String)
        {
            return LowerStringInvocation(invocation, target, lowerExpr);
        }

        if (DecimalRoundLowerer.IsDecimalRoundCall(target))
        {
            return DecimalRoundLowerer.Lower(invocation, lowerExpr);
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
        if (target.Name == "Equals" && target.IsStatic && invocation.Arguments.Length is 2 or 3)
        {
            if (invocation.Arguments.Length == 3)
            {
                ValidateOrdinalComparison(invocation.Arguments[2].Value, target.Name);
            }

            string left = lowerExpr(invocation.Arguments[0].Value).RequireScalar();
            string right = lowerExpr(invocation.Arguments[1].Value).RequireScalar();
            return LoweredValue.FromScalar($"(= {left} {right})");
        }

        if (invocation.Instance is not null && invocation.Arguments.Length is 1 or 2)
        {
            IOperation arg0Op = invocation.Arguments[0].Value;
            if (invocation.Arguments.Length == 2)
            {
                ValidateOrdinalComparison(invocation.Arguments[1].Value, target.Name);
            }
            else if (target.Name is "StartsWith" or "EndsWith" && arg0Op.Type?.SpecialType != SpecialType.System_Char)
            {
                throw new NotSupportedException(
                    $"string.{target.Name}(string) uses CurrentCulture in .NET; pass StringComparison.Ordinal explicitly for SMT verification.");
            }

            string instance = lowerExpr(invocation.Instance).RequireScalar();
            string arg0 = LowerStringOrCharArg(arg0Op, lowerExpr);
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

    private static void ValidateOrdinalComparison(IOperation comparisonOp, string methodName)
    {
        if (!string.Equals(comparisonOp.Type?.ToDisplayString(), "System.StringComparison", StringComparison.Ordinal)
            || comparisonOp.ConstantValue is not { HasValue: true, Value: int rawComparison }
            || rawComparison != (int)StringComparison.Ordinal)
        {
            throw new NotSupportedException(
                $"string.{methodName} only supports compile-time constant StringComparison.Ordinal in SMT.");
        }
    }

    private static string LowerStringOrCharArg(IOperation argOp, Func<IOperation, LoweredValue> lowerExpr)
    {
        if (argOp.Type?.SpecialType == SpecialType.System_Char)
        {
            if (argOp.ConstantValue is { HasValue: true, Value: char ch })
            {
                return SmtEncoder.FormatString(ch.ToString());
            }

            throw new NotSupportedException("Non-constant char arguments to string.Contains/StartsWith/EndsWith are not supported in SMT.");
        }

        return lowerExpr(argOp).RequireScalar();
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

        SyntaxNode syntax = target.DeclaringSyntaxReferences[0].GetSyntax();
        Compilation? owningCompilation = ResolveOwningCompilation(context.Compilation, syntax.SyntaxTree);
        if (owningCompilation is null)
        {
            throw new NotSupportedException($"Cross-core callee '{target.ContainingType.Name}.{target.Name}' syntax tree is not available in this compilation graph.");
        }

        SemanticModel model = owningCompilation.GetSemanticModel(syntax.SyntaxTree);
        IMethodSymbol canonicalTarget = (model.GetDeclaredSymbol(syntax) as IMethodSymbol ?? target).OriginalDefinition;
        if (!context.ActiveCallStack.Add(canonicalTarget))
        {
            throw new NotSupportedException($"Recursive call to '{target.ContainingType.Name}.{target.Name}' is not supported without a termination measure.");
        }

        try
        {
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

            return CSharpBodyLowerer.LowerMethodBody(
                canonicalTarget,
                calleeOp,
                context.WithCompilation(owningCompilation),
                calleeEnv.ToImmutable(),
                pathCondition);
        }
        finally
        {
            context.ActiveCallStack.Remove(canonicalTarget);
        }
    }

    private static Compilation? ResolveOwningCompilation(Compilation root, SyntaxTree targetTree)
    {
        var visited = new HashSet<Compilation>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<Compilation>();
        visited.Add(root);
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            Compilation current = queue.Dequeue();
            if (current.ContainsSyntaxTree(targetTree))
            {
                return current;
            }

            foreach (MetadataReference reference in current.References)
            {
                if (reference is CompilationReference compRef && visited.Add(compRef.Compilation))
                {
                    queue.Enqueue(compRef.Compilation);
                }
            }
        }

        return null;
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
