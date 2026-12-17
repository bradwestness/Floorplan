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
            if (coreMap.TryGetValue(specFileName, out CoreBinding? core))
            {
                if (!TypeHasViolatedTree(core.Type, violatedTrees))
                {
                    AddTypeTargets(targets, specFileName, spec, core.Type, isCore: true, core, functionFilter);
                }

                continue;
            }

            if (shellMap.TryGetValue(specFileName, out List<INamedTypeSymbol>? shells))
            {
                foreach (INamedTypeSymbol shell in shells)
                {
                    if (!TypeHasViolatedTree(shell, violatedTrees))
                    {
                        AddTypeTargets(targets, specFileName, spec, shell, isCore: false, coreBinding: null, functionFilter);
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
        List<VerifiedMethodTarget> targets,
        string specFileName,
        FloorplanSpec spec,
        INamedTypeSymbol typeSymbol,
        bool isCore,
        CoreBinding? coreBinding,
        IReadOnlySet<string>? functionFilter)
    {
        string typeFullName = CompletenessMethodResolver.GetClrMetadataName(typeSymbol);
        List<TypeDeclarationSyntax> decls = typeSymbol.DeclaringSyntaxReferences
            .Select(static r => r.GetSyntax())
            .OfType<TypeDeclarationSyntax>()
            .ToList();

        foreach (SpecFunction fn in spec.Functions)
        {
            if (functionFilter is { Count: > 0 } && !functionFilter.Contains(fn.Name))
            {
                continue;
            }

            foreach (TypeDeclarationSyntax decl in decls)
            {
                MethodDeclarationSyntax? methodSyntax = CompletenessMethodResolver.FindMatchingMethod(decl, fn);
                if (methodSyntax is not null)
                {
                    targets.Add(new VerifiedMethodTarget(specFileName, spec, fn, typeFullName, methodSyntax, isCore, coreBinding));
                    break;
                }
            }
        }
    }
}

/// <summary>
/// Resolves CLR metadata names and spec-matched public method declarations across partial types.
/// </summary>
internal static class CompletenessMethodResolver
{
    public static MethodDeclarationSyntax? FindMatchingMethod(TypeDeclarationSyntax typeSyntax, SpecFunction fn)
    {
        return typeSyntax.Members
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(m => MatchesSpecFunction(m, fn));
    }

    public static MethodDeclarationSyntax? FindMatchingMethod(
        CSharpCompilation compilation,
        INamedTypeSymbol typeSymbol,
        SpecFunction fn,
        out SemanticModel? model,
        out IMethodSymbol? methodSymbol)
    {
        foreach (SyntaxReference syntaxRef in typeSymbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is not TypeDeclarationSyntax typeDecl)
            {
                continue;
            }

            MethodDeclarationSyntax? methodSyntax = FindMatchingMethod(typeDecl, fn);
            if (methodSyntax is not null)
            {
                SemanticModel candidateModel = compilation.GetSemanticModel(methodSyntax.SyntaxTree);
                if (candidateModel.GetDeclaredSymbol(methodSyntax) is IMethodSymbol declared)
                {
                    model = candidateModel;
                    methodSymbol = declared;
                    return methodSyntax;
                }
            }
        }

        model = null;
        methodSymbol = null;
        return null;
    }

    public static bool MatchesSpecFunction(MethodDeclarationSyntax method, SpecFunction fn)
    {
        if (!method.Modifiers.Any(static tok => tok.IsKind(SyntaxKind.PublicKeyword)))
        {
            return false;
        }

        if (!string.Equals(method.Identifier.ValueText, fn.Name, StringComparison.Ordinal))
        {
            return false;
        }

        SeparatedSyntaxList<ParameterSyntax> parameters = method.ParameterList.Parameters;
        if (parameters.Count != fn.Parameters.Count)
        {
            return false;
        }

        for (int i = 0; i < parameters.Count; i++)
        {
            if (!string.Equals(parameters[i].Identifier.ValueText, fn.Parameters[i].Name, StringComparison.Ordinal))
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
