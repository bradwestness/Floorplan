using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Implements VerifiedMark Core v0.5 Stage 10 (<c>vacuity</c>, §6.5 &amp; §12): tests every
/// non-<c>- Unchecked</c> <c>## Behavior</c> export against trivial constant stubs
/// (<c>true</c>/<c>false</c> for <c>bool</c>, <c>0</c> for integer types, <c>""</c> for
/// <c>string</c>/<c>bytes</c>) via concrete checks, Z3 contract refutation, and stubbed fuzz/simulation.
/// </summary>
internal static class VacuityChecker
{
    public static void RunForSpec(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        CoreBinding? core,
        IReadOnlyList<INamedTypeSymbol>? shellTypes,
        OverflowMode overflowMode,
        Z3Solver solver,
        IReadOnlySet<string>? functionFilter,
        List<VerifyIssue> issues,
        ref int uncheckedExports,
        ref int stubChecksPassed,
        ref int stubChecksTotal,
        string? specDirectory = null)
    {
        if (spec.DocumentKind != SpecDocumentKind.Behavior || spec.Functions.Count == 0)
        {
            return;
        }

        Dictionary<string, string> rawConstants = BuildRawConstantMap(spec.Constants);
        Dictionary<string, ContractExpr> parsedConstants = TryParseConstantExprs(spec.Constants);
        List<ResolvedInvariant> invariants = ResolveInvariantsQuietly(compilation, core?.Type, specFileName, spec, parsedConstants);

        foreach (SpecFunction fn in spec.Functions)
        {
            if (functionFilter is { Count: > 0 } && !functionFilter.Contains(fn.Name))
            {
                continue;
            }

            if (fn.UncheckedReason is not null)
            {
                uncheckedExports++;
                continue;
            }

            IReadOnlyList<VacuityStubCandidate> stubs = GetStubCandidates(fn.ReturnType);
            if (stubs.Count == 0)
            {
                continue;
            }

            stubChecksTotal++;
            if (AreAllStubsRefuted(
                compilation,
                specFileName,
                spec,
                fn,
                stubs,
                core,
                shellTypes,
                overflowMode,
                solver,
                rawConstants,
                parsedConstants,
                invariants,
                specDirectory,
                issues))
            {
                stubChecksPassed++;
            }
        }
    }

    private static bool AreAllStubsRefuted(
        CSharpCompilation compilation,
        string specFileName,
        FloorplanSpec spec,
        SpecFunction fn,
        IReadOnlyList<VacuityStubCandidate> stubs,
        CoreBinding? core,
        IReadOnlyList<INamedTypeSymbol>? shellTypes,
        OverflowMode overflowMode,
        Z3Solver solver,
        Dictionary<string, string> rawConstants,
        Dictionary<string, ContractExpr> parsedConstants,
        List<ResolvedInvariant> invariants,
        string? specDirectory,
        List<VerifyIssue> issues)
    {
        foreach (VacuityStubCandidate stub in stubs)
        {
            if (VacuityConcreteRefuter.IsRefutedByConcreteChecks(spec, fn, stub, rawConstants, specDirectory)
                || IsRefutedByContractsViaZ3(compilation, specFileName, fn, stub, core, shellTypes, overflowMode, solver, parsedConstants, invariants)
                || VacuityStubRunner.IsRefutedByStubbedFuzzOrSimulate(compilation, spec, fn, stub, core, shellTypes))
            {
                continue;
            }

            issues.Add(new VerifyIssue(
                "vacuity",
                specFileName,
                fn.Name,
                $"Trivial constant stub {stub.DisplayLabel} satisfies all declared contracts and checks for '{fn.Name}' (Core v0.5 §6.5).",
                Actual: stub.ActualWitness,
                Line: fn.LineNumber));
            return false;
        }

        return true;
    }

    private static IReadOnlyList<VacuityStubCandidate> GetStubCandidates(string returnType)
    {
        string trimmed = returnType.Trim();
        if (trimmed is "bool" or "Boolean" or "System.Boolean")
        {
            return
            [
                new VacuityStubCandidate("true", "`true`", "true", VacuityStubKind.BoolTrue),
                new VacuityStubCandidate("false", "`false`", "false", VacuityStubKind.BoolFalse),
            ];
        }

        if (IsIntegerReturnType(trimmed))
        {
            return [new VacuityStubCandidate("0", "`0`", "0", VacuityStubKind.Zero)];
        }

        if (trimmed is "string" or "String" or "System.String")
        {
            return [new VacuityStubCandidate(string.Empty, "`\"\"`", "\"\"", VacuityStubKind.EmptyString)];
        }

        if (trimmed is "bytes" or "byte[]" or "ReadOnlyMemory<byte>" or "ReadOnlySpan<byte>")
        {
            return [new VacuityStubCandidate(string.Empty, "`\"\"`", "System.Array.Empty<byte>()", VacuityStubKind.EmptyBytes)];
        }

        return [];
    }

    private static bool IsIntegerReturnType(string typeName)
    {
        return typeName is "int" or "long" or "i32" or "i64" or "short" or "ushort" or "uint" or "ulong"
            or "byte" or "sbyte" or "Int32" or "Int64" or "Int16" or "UInt16" or "UInt32" or "UInt64"
            or "System.Int32" or "System.Int64";
    }

    private static bool IsRefutedByContractsViaZ3(
        CSharpCompilation compilation,
        string specFileName,
        SpecFunction fn,
        VacuityStubCandidate stub,
        CoreBinding? core,
        IReadOnlyList<INamedTypeSymbol>? shellTypes,
        OverflowMode overflowMode,
        Z3Solver solver,
        Dictionary<string, ContractExpr> constants,
        List<ResolvedInvariant> invariants)
    {
        if (!fn.Contracts.Any(static c => c.Kind is SpecContractKind.Returns or SpecContractKind.WhenThen))
        {
            return false;
        }

        IMethodSymbol? method = ResolveMethodSymbol(compilation, fn, core, shellTypes);
        if (method is null)
        {
            return false;
        }

        var tempIssues = new List<VerifyIssue>();
        var tempSafety = new List<SafetyObligation>();
        if (!ContractEncoderHelper.TryEncodeAll(
            specFileName,
            fn,
            method,
            overflowMode,
            constants,
            invariants,
            tempSafety,
            out List<string> preconditions,
            out List<string> postconditions,
            tempIssues) || postconditions.Count == 0)
        {
            return false;
        }

        LoweredValue stubValue = BuildStubLoweredValue(method.ReturnType, overflowMode, stub);
        foreach (string postcondition in postconditions)
        {
            try
            {
                string query = SmtQueryBuilder.BuildQuery(fn, method, stubValue, overflowMode, preconditions, postcondition);
                Z3Verdict verdict = solver.Check(query);
                if (verdict.Status == Z3Status.Counterexample)
                {
                    return true;
                }
            }
            catch (NotSupportedException)
            {
                return false;
            }
        }

        return false;
    }

    private static LoweredValue BuildStubLoweredValue(ITypeSymbol returnType, OverflowMode overflowMode, VacuityStubCandidate stub)
    {
        return stub.Kind switch
        {
            VacuityStubKind.BoolTrue => LoweredValue.FromScalar("true"),
            VacuityStubKind.BoolFalse => LoweredValue.FromScalar("false"),
            VacuityStubKind.Zero => BitVecSmt.IsBitVec(overflowMode)
                ? LoweredValue.FromScalar(BitVecSmt.FormatLiteral(0, StructSmtHelper.GetBitVecWidth(returnType, overflowMode) is int w and > 0 ? w : 32))
                : LoweredValue.FromScalar("0"),
            _ => LoweredValue.FromScalar("\"\""),
        };
    }

    private static IMethodSymbol? ResolveMethodSymbol(
        CSharpCompilation compilation,
        SpecFunction fn,
        CoreBinding? core,
        IReadOnlyList<INamedTypeSymbol>? shellTypes)
    {
        if (core is not null)
        {
            _ = CompletenessMethodResolver.FindMatchingMethod(compilation, core.Type, fn, out _, out IMethodSymbol? coreMethod);
            if (coreMethod is not null)
            {
                return coreMethod;
            }
        }

        if (shellTypes is not null)
        {
            foreach (INamedTypeSymbol shell in shellTypes)
            {
                IMethodSymbol? found = CompletenessMethodResolver.FindMatchingSymbol(shell, fn);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static Dictionary<string, string> BuildRawConstantMap(IReadOnlyList<SpecConstant> constants)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (SpecConstant c in constants)
        {
            map[c.Name] = c.RawValue;
        }

        return map;
    }

    private static Dictionary<string, ContractExpr> TryParseConstantExprs(IReadOnlyList<SpecConstant> constants)
    {
        try
        {
            return ContractExprRewriter.ParseConstants(constants);
        }
        catch (FormatException)
        {
            return new Dictionary<string, ContractExpr>(StringComparer.Ordinal);
        }
    }

    private static List<ResolvedInvariant> ResolveInvariantsQuietly(
        CSharpCompilation compilation,
        INamedTypeSymbol? coreType,
        string specFileName,
        FloorplanSpec spec,
        Dictionary<string, ContractExpr> constants)
    {
        if (spec.Invariants.Count == 0)
        {
            return [];
        }

        var ignored = new List<VerifyIssue>();
        return InvariantContractHelper.ResolveAndValidateInvariants(compilation, coreType, specFileName, spec, constants, ignored);
    }
}
