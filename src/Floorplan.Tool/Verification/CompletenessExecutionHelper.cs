using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// A verified <c>*.g.cs</c> method target discovered for branch-coverage or mutation completeness.
/// </summary>
internal sealed record VerifiedMethodTarget(
    string SpecFileName,
    FloorplanSpec Spec,
    SpecFunction SpecFunction,
    string TypeFullName,
    MethodDeclarationSyntax MethodSyntax,
    bool IsCore,
    CoreBinding? CoreBinding);

/// <summary>
/// Shared target-method discovery and concrete spec execution helper used by
/// <see cref="BranchCoverageRunner"/> and <see cref="MutationCompletenessRunner"/>.
/// </summary>
internal static class CompletenessExecutionHelper
{
    public static List<VerifiedMethodTarget> DiscoverTargets(
        CSharpCompilation compilation,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap,
        HashSet<string> violatedTrees,
        IReadOnlySet<string>? functionFilter)
    {
        var targets = new List<VerifiedMethodTarget>();
        foreach ((string specPath, FloorplanSpec spec) in parsedSpecs)
        {
            string specFileName = Path.GetFileName(specPath);
            if (coreMap.TryGetValue(specPath, out CoreBinding? core))
            {
                if (!TypeHasViolatedTree(core.Type, violatedTrees))
                {
                    AddTypeTargets(compilation, targets, specFileName, spec, core.Type, isCore: true, core, functionFilter);
                }

                continue;
            }

            if (shellMap.TryGetValue(specPath, out List<INamedTypeSymbol>? shells))
            {
                foreach (INamedTypeSymbol shell in shells)
                {
                    if (!TypeHasViolatedTree(shell, violatedTrees))
                    {
                        AddTypeTargets(compilation, targets, specFileName, spec, shell, isCore: false, coreBinding: null, functionFilter);
                    }
                }
            }
        }

        return targets;
    }

    public static bool RunConcreteChecks(
        CSharpCompilation compilation,
        EmittedCoreAssembly emitted,
        VerifiedMethodTarget target,
        bool stopOnFirstFailure)
    {
        bool anyFailed = false;
        SpecFunction fn = target.SpecFunction;
        FloorplanSpec spec = target.Spec;

        if (target.IsCore && fn.Examples is { Rows.Count: > 0 })
        {
            IReadOnlyList<ExampleFailure> exFailures = ExampleTableRunner.RunExamples(
                compilation,
                target.TypeFullName,
                fn,
                out _,
                spec.Constants,
                false,
                emitted);
            if (exFailures.Count > 0)
            {
                if (stopOnFirstFailure)
                {
                    return true;
                }

                anyFailed = true;
            }
        }

        if (target.IsCore && fn.FuzzProperties.Count > 0)
        {
            IReadOnlyList<FuzzFailure> fuzzFailures = FuzzRunner.RunFuzzProperties(
                compilation,
                target.TypeFullName,
                fn,
                spec.Constants,
                out _,
                emitted);
            if (fuzzFailures.Count > 0)
            {
                if (stopOnFirstFailure)
                {
                    return true;
                }

                anyFailed = true;
            }
        }

        var shellIssues = new List<VerifyIssue>();
        int ignoredScenarios = 0;
        int ignoredSims = 0;
        ShellSpecVerifier.RunScenariosAndSimulationsForType(
            compilation,
            target.SpecFileName,
            target.TypeFullName,
            spec,
            fn,
            shellIssues,
            ref ignoredScenarios,
            ref ignoredSims,
            suppressInProcessExecution: false,
            emitted);
        return anyFailed || shellIssues.Count > 0;
    }

    private static bool TypeHasViolatedTree(INamedTypeSymbol type, HashSet<string> violatedTrees)
    {
        foreach (SyntaxReference syntaxRef in type.DeclaringSyntaxReferences)
        {
            if (violatedTrees.Contains(syntaxRef.SyntaxTree.FilePath))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddTypeTargets(
        CSharpCompilation compilation,
        List<VerifiedMethodTarget> targets,
        string specFileName,
        FloorplanSpec spec,
        INamedTypeSymbol typeSymbol,
        bool isCore,
        CoreBinding? coreBinding,
        IReadOnlySet<string>? functionFilter)
    {
        string typeFullName = CompletenessMethodResolver.GetClrMetadataName(typeSymbol);
        foreach (SpecFunction fn in spec.Functions)
        {
            if (functionFilter is { Count: > 0 } && !functionFilter.Contains(fn.Name))
            {
                continue;
            }

            MethodDeclarationSyntax? methodSyntax = CompletenessMethodResolver.FindMatchingMethod(
                compilation,
                typeSymbol,
                fn,
                out _,
                out _);
            if (methodSyntax is not null)
            {
                targets.Add(new VerifiedMethodTarget(specFileName, spec, fn, typeFullName, methodSyntax, isCore, coreBinding));
            }
        }
    }
}

/// <summary>
/// Resolves CLR metadata names and type-aware spec-matched public method declarations across partial types and partial methods.
/// </summary>
internal static class CompletenessMethodResolver
{
    public static MethodDeclarationSyntax? FindMatchingMethod(
        CSharpCompilation compilation,
        INamedTypeSymbol typeSymbol,
        SpecFunction fn,
        out SemanticModel? model,
        out IMethodSymbol? methodSymbol)
    {
        IMethodSymbol? matched = FindMatchingSymbol(typeSymbol, fn);
        if (matched is not null)
        {
            return ResolveImplementationSyntax(compilation, matched, out model, out methodSymbol);
        }

        model = null;
        methodSymbol = null;
        return null;
    }

    public static IMethodSymbol? FindMatchingSymbol(INamedTypeSymbol typeSymbol, SpecFunction fn)
    {
        List<IMethodSymbol> typeMatches = [];
        foreach (IMethodSymbol method in typeSymbol.GetMembers(fn.Name).OfType<IMethodSymbol>())
        {
            if (method.MethodKind == MethodKind.Ordinary
                && method.DeclaredAccessibility == Accessibility.Public
                && !method.IsImplicitlyDeclared
                && method.Parameters.Length == fn.Parameters.Count
                && CalleeOverloadMatcher.ParametersMatchTypes(fn, method))
            {
                typeMatches.Add(method);
            }
        }

        if (typeMatches.Count == 1)
        {
            return typeMatches[0];
        }

        if (typeMatches.Count > 1)
        {
            List<IMethodSymbol> nameMatches = typeMatches.Where(m => ParametersMatchNames(m, fn)).ToList();
            if (nameMatches.Count == 1)
            {
                return nameMatches[0];
            }
        }

        return null;
    }

    public static MethodDeclarationSyntax? ResolveImplementationSyntax(
        CSharpCompilation compilation,
        IMethodSymbol symbol,
        out SemanticModel? model,
        out IMethodSymbol? resolvedSymbol)
    {
        IMethodSymbol impl = symbol.PartialImplementationPart ?? symbol;
        MethodDeclarationSyntax? syntax = FindBestMethodSyntax(impl) ?? FindBestMethodSyntax(symbol);
        if (syntax is not null)
        {
            model = compilation.GetSemanticModel(syntax.SyntaxTree);
            resolvedSymbol = impl;
            return syntax;
        }

        model = null;
        resolvedSymbol = null;
        return null;
    }

    private static MethodDeclarationSyntax? FindBestMethodSyntax(IMethodSymbol symbol)
    {
        MethodDeclarationSyntax? fallback = null;
        foreach (SyntaxReference syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is not MethodDeclarationSyntax methodDecl)
            {
                continue;
            }

            if (methodDecl.Body is not null || methodDecl.ExpressionBody is not null)
            {
                return methodDecl;
            }

            fallback ??= methodDecl;
        }

        return fallback;
    }

    private static bool ParametersMatchNames(IMethodSymbol method, SpecFunction fn)
    {
        for (int i = 0; i < fn.Parameters.Count; i++)
        {
            if (!string.Equals(method.Parameters[i].Name, fn.Parameters[i].Name, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static string GetClrMetadataName(INamedTypeSymbol type)
    {
        var names = new Stack<string>();
        INamedTypeSymbol? current = type;
        while (current is not null)
        {
            names.Push(current.MetadataName);
            current = current.ContainingType;
        }

        string nested = string.Join("+", names);
        string? ns = type.ContainingNamespace?.IsGlobalNamespace == true
            ? null
            : type.ContainingNamespace?.ToDisplayString();
        return string.IsNullOrEmpty(ns) ? nested : $"{ns}.{nested}";
    }
}
