using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Resolves and inlines cross-<c>[FloorplanSpec]</c> static method calls across the compilation graph
/// while enforcing recursion-cycle detection and delegating callee contract checks to <see cref="CalleeContractChecker"/>.
/// </summary>
internal static class CrossSpecCallInliner
{
    public static LoweredValue InlineFloorplanCoreCall(
        IInvocationOperation invocation,
        IMethodSymbol target,
        Func<IOperation, LoweredValue> lowerExpr,
        LoweringContext context,
        string pathCondition)
    {
        IMethodSymbol implTarget = target.PartialImplementationPart ?? target;
        SyntaxNode? syntax = FindImplementationSyntax(implTarget) ?? FindImplementationSyntax(target);
        if (syntax is null)
        {
            throw new NotSupportedException($"Cross-core callee '{target.ContainingType.Name}.{target.Name}' has no available source body in this compilation.");
        }

        Compilation? owningCompilation = ResolveOwningCompilation(context.Compilation, syntax.SyntaxTree);
        if (owningCompilation is null)
        {
            throw new NotSupportedException($"Cross-core callee '{target.ContainingType.Name}.{target.Name}' syntax tree is not available in this compilation graph.");
        }

        SemanticModel model = owningCompilation.GetSemanticModel(syntax.SyntaxTree);
        IMethodSymbol canonicalTarget = (model.GetDeclaredSymbol(syntax) as IMethodSymbol ?? implTarget).OriginalDefinition;
        if (!SymbolEqualityComparer.Default.Equals(canonicalTarget.ContainingType, context.CallerType)
            && IsTypeInViolatedTrees(canonicalTarget.ContainingType, syntax.SyntaxTree.FilePath, context.ViolatedTrees))
        {
            throw new NotSupportedException(
                $"Cross-spec callee '{target.ContainingType.Name}.{target.Name}' belongs to a specification that failed earlier verification gates and cannot be relied upon.");
        }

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

            ImmutableDictionary<string, LoweredValue> finalCalleeEnv = calleeEnv.ToImmutable();
            LoweringContext calleeContext = context.WithCompilation(owningCompilation);
            CalleeContractChecker.EnforceCalleeSpecContracts(canonicalTarget, syntax.SyntaxTree.FilePath, finalCalleeEnv, calleeContext, pathCondition);

            return CSharpBodyLowerer.LowerMethodBody(
                canonicalTarget,
                calleeOp,
                calleeContext,
                finalCalleeEnv,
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

    private static SyntaxNode? FindImplementationSyntax(IMethodSymbol symbol)
    {
        SyntaxNode? fallback = null;
        foreach (SyntaxReference syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            SyntaxNode node = syntaxRef.GetSyntax();
            if (node is Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax methodDecl
                && (methodDecl.Body is not null || methodDecl.ExpressionBody is not null))
            {
                return methodDecl;
            }

            fallback ??= node;
        }

        return fallback;
    }

    private static bool IsTypeInViolatedTrees(INamedTypeSymbol? type, string filePath, IReadOnlySet<string>? violatedTrees)
    {
        if (violatedTrees is not { Count: > 0 })
        {
            return false;
        }

        if (!string.IsNullOrEmpty(filePath) && violatedTrees.Contains(filePath))
        {
            return true;
        }

        if (type is null)
        {
            return false;
        }

        foreach (SyntaxReference syntaxRef in type.DeclaringSyntaxReferences)
        {
            if (violatedTrees.Contains(syntaxRef.SyntaxTree.FilePath))
            {
                return true;
            }
        }

        return false;
    }
}
