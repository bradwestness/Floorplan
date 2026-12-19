using System.Reflection;
using Floorplan.Spec;
using Floorplan.Tool.Mcp;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Executes VerifiedMark Core §11 <c>## Tests</c> suites (zero-argument <c>-&gt; bool</c> and <c>-&gt; unit</c>
/// test methods) against their bound <c>[FloorplanSpec]</c> types.
/// </summary>
internal static class TestSuiteRunner
{
    public static void VerifyTestSpec(
        CSharpCompilation compilation,
        string specPath,
        string specFileName,
        FloorplanSpec spec,
        Dictionary<string, FloorplanSpec> parsedSpecs,
        Dictionary<string, CoreBinding> coreMap,
        Dictionary<string, List<INamedTypeSymbol>> shellMap,
        HashSet<string> violatedTrees,
        HashSet<string> rejectedSpecPaths,
        bool hasViolatedDependency,
        OverflowMode? overflowOverride,
        ulong? seedOverride,
        Z3Solver solver,
        IReadOnlySet<string>? functionFilter,
        HashSet<string>? matchedFunctions,
        bool skipExamplesAndFsm,
        EmittedCoreAssembly emittedCore,
        List<VerifyIssue> issues,
        ref int proved,
        ref int cached,
        ref int exampleRows,
        ref int scenariosPassed,
        ref int simulationsRun)
    {
        INamedTypeSymbol? targetType = coreMap.TryGetValue(specPath, out CoreBinding? core)
            ? core.Type
            : shellMap.TryGetValue(specPath, out List<INamedTypeSymbol>? shells) && shells.Count > 0 ? shells[0] : null;
        if (targetType is null)
        {
            ShellSpecVerifier.VerifyUnboundSpec(compilation, specFileName, spec, issues);
            return;
        }

        OverflowMode effectiveOverflow = McpProtocolRules.ResolveEffectiveOverflow(
            spec.Overflow,
            spec.HasExplicitOverflow,
            overflowOverride ?? OverflowMode.Unbounded,
            hasOverride: overflowOverride is not null);
        VerifyTestSuite(
            compilation,
            specFileName,
            spec,
            targetType,
            isPureCore: core is not null,
            effectiveOverflow,
            solver,
            functionFilter,
            matchedFunctions,
            skipExamplesAndFsm,
            suppressInProcessExecution: hasViolatedDependency || violatedTrees.Count > 0,
            emittedCore,
            parsedSpecs,
            violatedTrees,
            rejectedSpecPaths,
            seedOverride,
            issues,
            ref proved,
            ref cached,
            ref exampleRows,
            ref scenariosPassed,
            ref simulationsRun);
    }

    public static void VerifyTestSuite(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        INamedTypeSymbol targetType,
        bool isPureCore,
        OverflowMode overflowMode,
        Z3Solver solver,
        IReadOnlySet<string>? functionFilter,
        HashSet<string>? matchedFunctions,
        bool skipExamplesAndFsm,
        bool suppressInProcessExecution,
        EmittedCoreAssembly emittedAssembly,
        IReadOnlyDictionary<string, FloorplanSpec> workspaceSpecs,
        IReadOnlySet<string> violatedTrees,
        IReadOnlySet<string> rejectedSpecPaths,
        ulong? seedOverride,
        List<VerifyIssue> issues,
        ref int proved,
        ref int cached,
        ref int exampleRows,
        ref int scenariosPassed,
        ref int simulationsRun)
    {
        Dictionary<string, ContractExpr>? constants = InvariantContractHelper.TryParseConstants(specFileName, spec, issues);
        if (constants is null)
        {
            return;
        }

        List<ResolvedInvariant> invariants = InvariantContractHelper.ResolveAndValidateInvariants(
            compilation,
            isPureCore ? targetType : null,
            specFileName,
            spec,
            constants,
            issues);

        string typeFullName = CompletenessMethodResolver.GetClrMetadataName(targetType);
        foreach (SpecFunction fn in spec.Functions)
        {
            if (functionFilter is { Count: > 0 } && !functionFilter.Contains(fn.Name))
            {
                continue;
            }

            matchedFunctions?.Add(fn.Name);
            if (!ValidateTestSignature(specFileName, fn, issues))
            {
                continue;
            }

            MethodDeclarationSyntax? methodSyntax = CompletenessMethodResolver.FindMatchingMethod(
                compilation,
                targetType,
                fn,
                out SemanticModel? methodModel,
                out IMethodSymbol? methodSymbol);
            if (methodSyntax is null || methodModel is null || methodSymbol is null)
            {
                issues.Add(new VerifyIssue(
                    "signature",
                    specFileName,
                    fn.Name,
                    $"Test method '{fn.Name}()' declared in '{specFileName}' was not found on '{targetType.Name}'.",
                    Line: fn.LineNumber));
                continue;
            }

            if (!ValidateClrReturnType(specFileName, fn, methodSymbol, issues))
            {
                continue;
            }

            int issuesBeforeProof = issues.Count;
            if (isPureCore && fn.Contracts.Count > 0)
            {
                proved += ContractProver.ProveContracts(
                    compilation,
                    specFileName,
                    fn,
                    methodSymbol,
                    methodModel,
                    methodSyntax,
                    overflowMode,
                    solver,
                    issues,
                    ref cached,
                    constants,
                    invariants,
                    workspaceSpecs,
                    violatedTrees,
                    rejectedSpecPaths);
            }

            if (issues.Count > issuesBeforeProof || skipExamplesAndFsm || suppressInProcessExecution)
            {
                continue;
            }

            ExecuteTestMethod(emittedAssembly, specFileName, typeFullName, fn, seedOverride ?? 1UL, issues, ref exampleRows);

            ShellSpecVerifier.RunScenariosAndSimulationsForType(
                compilation,
                specFileName,
                typeFullName,
                spec,
                fn,
                issues,
                ref scenariosPassed,
                ref simulationsRun,
                suppressInProcessExecution: false,
                emittedAssembly,
                seedOverride);
        }
    }

    private static bool ValidateTestSignature(string specFileName, SpecFunction fn, List<VerifyIssue> issues)
    {
        if (fn.Parameters.Count > 0)
        {
            issues.Add(new VerifyIssue(
                "signature",
                specFileName,
                fn.Name,
                $"Test function '{fn.Name}' in '## Tests' must take zero arguments (declared {fn.Parameters.Count}).",
                Line: fn.LineNumber));
            return false;
        }

        if (!IsAllowedTestReturnType(fn.ReturnType))
        {
            issues.Add(new VerifyIssue(
                "signature",
                specFileName,
                fn.Name,
                $"Test function '{fn.Name}' in '## Tests' must return 'bool' or 'unit' (declared '{fn.ReturnType}').",
                Line: fn.LineNumber));
            return false;
        }

        return true;
    }

    private static bool ValidateClrReturnType(string specFileName, SpecFunction fn, IMethodSymbol method, List<VerifyIssue> issues)
    {
        bool expectsBool = string.Equals(fn.ReturnType, "bool", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fn.ReturnType, "Boolean", StringComparison.Ordinal);
        bool isBool = method.ReturnType.SpecialType == SpecialType.System_Boolean;
        bool isVoid = method.ReturnType.SpecialType == SpecialType.System_Void;
        if ((expectsBool && isBool) || (!expectsBool && isVoid))
        {
            return true;
        }

        issues.Add(new VerifyIssue(
            "signature",
            specFileName,
            fn.Name,
            $"Test method '{fn.Name}' return type '{method.ReturnType.ToDisplayString()}' does not match spec return type '{fn.ReturnType}'.",
            Line: fn.LineNumber));
        return false;
    }

    private static void ExecuteTestMethod(
        EmittedCoreAssembly emittedAssembly,
        string specFileName,
        string typeFullName,
        SpecFunction fn,
        ulong seed,
        List<VerifyIssue> issues,
        ref int exampleRows)
    {
        if (!emittedAssembly.TryGetAssembly(out Assembly? assembly, out string? emitError) || assembly is null)
        {
            issues.Add(new VerifyIssue(
                "scenario",
                specFileName,
                fn.Name,
                $"Failed to emit in-memory assembly for test execution: {emitError}",
                WitnessSeed: seed));
            return;
        }

        Type? targetType = assembly.GetType(typeFullName);
        MethodInfo? method = targetType?.GetMethod(
            fn.Name,
            BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance,
            binder: null,
            types: Type.EmptyTypes,
            modifiers: null);
        if (targetType is null || method is null)
        {
            issues.Add(new VerifyIssue(
                "scenario",
                specFileName,
                fn.Name,
                $"Public zero-argument test method '{typeFullName}.{fn.Name}()' not found for execution.",
                WitnessSeed: seed));
            return;
        }

        object? instance = null;
        FaultlineVirtualHost? host = null;
        try
        {
            if (!method.IsStatic)
            {
                host = FaultlineVirtualHost.Create(seed, startTime: null);
                try
                {
                    instance = VirtualHostInvoker.CreateTargetInstance(host, targetType);
                }
                catch (InvalidOperationException ex)
                {
                    issues.Add(new VerifyIssue(
                        "scenario",
                        specFileName,
                        fn.Name,
                        ex.Message,
                        WitnessSeed: seed));
                    return;
                }
            }

            exampleRows++;
            object? result = method.Invoke(instance, null);
            if (method.ReturnType == typeof(bool) && result is not true)
            {
                issues.Add(new VerifyIssue(
                    "scenario",
                    specFileName,
                    fn.Name,
                    $"Test '{fn.Name}()' returned false.",
                    WitnessSeed: seed,
                    Expected: "True",
                    Actual: "False",
                    Line: fn.LineNumber));
            }
        }
        catch (TargetInvocationException ex)
        {
            Exception inner = ex.InnerException ?? ex;
            issues.Add(new VerifyIssue(
                "scenario",
                specFileName,
                fn.Name,
                $"Test '{fn.Name}()' threw {inner.GetType().Name}: {inner.Message}",
                WitnessSeed: seed,
                Line: fn.LineNumber));
        }
        finally
        {
            host?.Dispose();
        }
    }

    private static bool IsAllowedTestReturnType(string returnType)
    {
        return string.Equals(returnType, "bool", StringComparison.OrdinalIgnoreCase)
            || string.Equals(returnType, "Boolean", StringComparison.Ordinal)
            || string.Equals(returnType, "unit", StringComparison.OrdinalIgnoreCase)
            || string.Equals(returnType, "void", StringComparison.OrdinalIgnoreCase);
    }
}
