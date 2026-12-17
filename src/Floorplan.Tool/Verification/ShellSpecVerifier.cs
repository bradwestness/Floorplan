using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Coordinates Faultline-backed <c>#### Scenario:</c> and <c>#### Simulate</c> verification for
/// <c>[FloorplanCore]</c> and <c>[FloorplanShell]</c> specifications.
/// </summary>
internal static class ShellSpecVerifier
{
    public static void VerifyUnboundSpec(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        List<VerifyIssue> issues)
    {
        foreach (SpecStateMachine fsm in spec.StateMachines)
        {
            FsmGraphChecker.CheckStructure(specFileName, fsm, issues);
        }

        if (spec.DocumentKind is SpecDocumentKind.Interface or SpecDocumentKind.Tests)
        {
            Dictionary<string, ContractExpr>? parsedConsts = InvariantContractHelper.TryParseConstants(specFileName, spec, issues);
            if (parsedConsts is not null)
            {
                _ = InvariantContractHelper.ResolveAndValidateInvariants(compilation, null, specFileName, spec, parsedConsts, issues);
            }

            return;
        }

        issues.Add(new VerifyIssue(
            "binding",
            specFileName,
            spec.Name,
            $"No [FloorplanCore(\"{specFileName}\")] implementation found for specification '{specFileName}'."));
    }

    public static void VerifyShellSpec(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        List<INamedTypeSymbol> shellTypes,
        HashSet<string> violatedTrees,
        IReadOnlySet<string>? functionFilter,
        HashSet<string>? matchedFunctions,
        bool skipExamplesAndFsm,
        EmittedCoreAssembly emittedCore,
        List<VerifyIssue> issues,
        ref int scenariosPassed,
        ref int simulationsRun,
        bool hasViolatedDependency = false)
    {
        foreach (SpecStateMachine fsm in spec.StateMachines)
        {
            FsmGraphChecker.CheckStructure(specFileName, fsm, issues);
        }

        Dictionary<string, ContractExpr>? parsedConsts = InvariantContractHelper.TryParseConstants(specFileName, spec, issues);
        if (parsedConsts is not null)
        {
            _ = InvariantContractHelper.ResolveAndValidateInvariants(compilation, null, specFileName, spec, parsedConsts, issues);
        }

        if (skipExamplesAndFsm || spec.Functions.Count == 0)
        {
            return;
        }

        bool compilationHasViolation = violatedTrees.Count > 0 || hasViolatedDependency;
        foreach (SpecFunction fn in spec.Functions)
        {
            if (functionFilter is { Count: > 0 } && !functionFilter.Contains(fn.Name))
            {
                continue;
            }

            if (fn.Scenarios.Count == 0 && fn.Simulations.Count == 0)
            {
                continue;
            }

            matchedFunctions?.Add(fn.Name);
            List<INamedTypeSymbol> matchingShells = shellTypes.Where(t => HasMethodInHierarchy(t, fn.Name)).ToList();
            if (matchingShells.Count > 1)
            {
                issues.Add(new VerifyIssue(
                    "binding",
                    specFileName,
                    fn.Name,
                    $"Ambiguous [FloorplanShell] binding for '{fn.Name}' in '{specFileName}': multiple shells declare this method ({string.Join(", ", matchingShells.Select(static s => s.Name))})."));
                continue;
            }

            INamedTypeSymbol targetShell = matchingShells.Count == 1 ? matchingShells[0] : shellTypes[0];
            if (compilationHasViolation)
            {
                continue;
            }

            if (AmbientHostEscapeScanner.TryFindDirectAmbientHostEscape(compilation, targetShell, out string? escapeDetail))
            {
                issues.Add(new VerifyIssue(
                    "capabilities",
                    specFileName,
                    fn.Name,
                    $"Shell '{targetShell.Name}' directly invokes ambient host API '{escapeDetail}', which cannot run safely inside Floorplan's unrewritten virtual host. Inject Floorplan.Simulation capabilities (IFloorplanKeyValueStore, IFloorplanFileSystem, IFloorplanHttpClient, IFloorplanConsole, IFloorplanRandom, TimeProvider) instead."));
                continue;
            }

            RunScenariosAndSimulationsForType(
                compilation,
                specFileName,
                CompletenessMethodResolver.GetClrMetadataName(targetShell),
                spec,
                fn,
                issues,
                ref scenariosPassed,
                ref simulationsRun,
                suppressInProcessExecution: false,
                emittedCore);
        }
    }

    public static void RunScenariosAndSimulationsForType(
        CSharpCompilation compilation,
        string specFileName,
        string typeFullName,
        FloorplanSpec spec,
        SpecFunction fn,
        List<VerifyIssue> issues,
        ref int scenariosPassed,
        ref int simulationsRun,
        bool suppressInProcessExecution,
        EmittedCoreAssembly? emittedAssembly)
    {
        if (suppressInProcessExecution)
        {
            return;
        }

        if (fn.Scenarios.Count > 0)
        {
            IReadOnlyList<ScenarioFailure> scenarioFailures = ScenarioRunner.RunScenarios(
                compilation,
                typeFullName,
                fn,
                spec.Constants,
                out int executed,
                emittedAssembly);
            foreach (ScenarioFailure failure in scenarioFailures)
            {
                issues.Add(new VerifyIssue(
                    "scenario",
                    specFileName,
                    fn.Name,
                    failure.Message,
                    WitnessSeed: failure.Seed,
                    Expected: failure.Expected,
                    Actual: failure.Actual));
            }

            scenariosPassed += Math.Max(0, executed - scenarioFailures.Count);
        }

        if (fn.Simulations.Count > 0)
        {
            IReadOnlyList<SimulateFailure> simFailures = SimulateRunner.RunSimulations(
                compilation,
                typeFullName,
                fn,
                spec.Constants,
                out int seedsExecuted,
                emittedAssembly);
            foreach (SimulateFailure failure in simFailures)
            {
                issues.Add(new VerifyIssue(
                    "simulate",
                    specFileName,
                    fn.Name,
                    failure.Message,
                    WitnessSeed: failure.Seed,
                    Expected: failure.Expected,
                    Actual: failure.Actual));
            }

            simulationsRun += seedsExecuted;
        }
    }

    private static bool HasMethodInHierarchy(INamedTypeSymbol type, string methodName)
    {
        for (INamedTypeSymbol? cur = type; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            if (cur.GetMembers(methodName).OfType<IMethodSymbol>().Any())
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Scans a <c>[FloorplanShell]</c> type and its transitive in-workspace callees (including
/// <see cref="CompilationReference"/> dependencies) for unrewritten ambient host API escapes.
/// </summary>
internal static class AmbientHostEscapeScanner
{
    private static readonly HashSet<string> AmbientHostTypes = new(StringComparer.Ordinal)
    {
        "System.IO.File",
        "System.IO.Directory",
        "System.IO.FileStream",
        "System.Net.Http.HttpClient",
        "System.Diagnostics.Process",
        "System.Environment",
        "System.Console",
    };

    public static bool TryFindDirectAmbientHostEscape(
        CSharpCompilation compilation,
        INamedTypeSymbol shellType,
        out string? detail)
    {
        var visitedMembers = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        for (INamedTypeSymbol? cur = shellType; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            foreach (SyntaxReference syntaxRef in cur.DeclaringSyntaxReferences)
            {
                if (TryFindAmbientEscapeInNode(compilation, syntaxRef.GetSyntax(), visitedMembers, out detail))
                {
                    return true;
                }
            }
        }

        detail = null;
        return false;
    }

    private static bool TryFindAmbientEscapeInNode(
        Compilation rootCompilation,
        SyntaxNode declNode,
        HashSet<ISymbol> visitedMembers,
        out string? detail)
    {
        Compilation? owner = ResolveCompilationForTree(rootCompilation, declNode.SyntaxTree);
        if (owner is null)
        {
            detail = null;
            return false;
        }

        SemanticModel model = owner.GetSemanticModel(declNode.SyntaxTree);
        foreach (SyntaxNode node in declNode.DescendantNodes())
        {
            IOperation? op = model.GetOperation(node);
            string? escaped = op switch
            {
                IInvocationOperation inv => GetAmbientEscapeName(inv.TargetMethod.ContainingType, inv.TargetMethod.Name),
                IObjectCreationOperation ctor when ctor.Type is not null => GetAmbientEscapeName(ctor.Type, ".ctor"),
                IMemberReferenceOperation mr => GetAmbientEscapeName(mr.Member.ContainingType, mr.Member.Name),
                _ => null,
            };
            if (escaped is not null)
            {
                detail = escaped;
                return true;
            }

            if (op is IInvocationOperation calleeInv
                && calleeInv.TargetMethod.OriginalDefinition is IMethodSymbol targetMethod
                && targetMethod.DeclaringSyntaxReferences.Length > 0
                && visitedMembers.Add(targetMethod))
            {
                foreach (SyntaxReference calleeRef in targetMethod.DeclaringSyntaxReferences)
                {
                    if (TryFindAmbientEscapeInNode(rootCompilation, calleeRef.GetSyntax(), visitedMembers, out detail))
                    {
                        return true;
                    }
                }
            }
        }

        detail = null;
        return false;
    }

    private static Compilation? ResolveCompilationForTree(Compilation root, SyntaxTree tree)
    {
        var visited = new HashSet<Compilation>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<Compilation>();
        visited.Add(root);
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            Compilation current = queue.Dequeue();
            if (current.ContainsSyntaxTree(tree))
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

    private static string? GetAmbientEscapeName(ITypeSymbol? containingType, string memberName)
    {
        if (containingType is null)
        {
            return null;
        }

        string full = containingType.ToDisplayString();
        if (AmbientHostTypes.Contains(full))
        {
            return $"{full}.{memberName}";
        }

        if ((full is "System.DateTime" or "System.DateTimeOffset") && memberName is "Now" or "UtcNow" or "Today")
        {
            return $"{full}.{memberName}";
        }

        if (full == "System.Random" && memberName is "Shared" or ".ctor")
        {
            return $"{full}.{memberName}";
        }

        if (full == "System.Guid" && memberName is "NewGuid" or "CreateVersion7")
        {
            return $"{full}.{memberName}";
        }

        return null;
    }
}
