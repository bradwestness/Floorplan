using System.Text;
using Floorplan.Spec;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Checks spec-to-C# signature parity and discharges <c>*.cs.md</c> contract obligations via Z3.
/// </summary>
internal static class ContractProver
{
    public static bool CheckSignatureParity(
        string specFileName,
        SpecFunction specFn,
        IMethodSymbol method,
        List<VerifyIssue> issues)
    {
        if (method.Parameters.Length != specFn.Parameters.Count)
        {
            issues.Add(new VerifyIssue(
                "signature",
                specFileName,
                specFn.Name,
                $"Arity mismatch for '{specFn.Name}': spec declares {specFn.Parameters.Count} parameter(s), C# has {method.Parameters.Length}."));
            return false;
        }

        for (int i = 0; i < specFn.Parameters.Count; i++)
        {
            if (!string.Equals(method.Parameters[i].Name, specFn.Parameters[i].Name, StringComparison.Ordinal))
            {
                issues.Add(new VerifyIssue(
                    "signature",
                    specFileName,
                    specFn.Name,
                    $"Parameter {i + 1} mismatch: spec names it '{specFn.Parameters[i].Name}', C# names it '{method.Parameters[i].Name}'."));
                return false;
            }
        }

        return true;
    }

    public static int ProveContracts(
        string specFileName,
        SpecFunction specFn,
        IMethodSymbol method,
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        Z3Solver solver,
        List<VerifyIssue> issues)
    {
        if (specFn.Contracts.Count == 0)
        {
            return 0;
        }

        IOperation? bodyOp = model.GetOperation(syntax);
        if (bodyOp is null)
        {
            issues.Add(new VerifyIssue("proof", specFileName, specFn.Name, $"Unable to inspect Roslyn IOperation tree for '{specFn.Name}'."));
            return 0;
        }

        string smtBody;
        try
        {
            smtBody = CSharpBodyLowerer.LowerMethodBody(method, bodyOp);
        }
        catch (NotSupportedException ex)
        {
            issues.Add(new VerifyIssue("proof", specFileName, specFn.Name, ex.Message));
            return 0;
        }

        List<string> preconditions = [];
        List<string> postconditions = [];

        foreach (SpecContract contract in specFn.Contracts)
        {
            if (!TryEncodeContract(specFileName, specFn.Name, contract, preconditions, postconditions, issues))
            {
                return 0;
            }
        }

        int proved = 0;
        foreach (string postcondition in postconditions)
        {
            string query = BuildSmtQuery(specFn, smtBody, preconditions, postcondition);
            Z3Verdict verdict = solver.Check(query);

            if (verdict.Status == Z3Status.Proved)
            {
                proved++;
            }
            else if (verdict.Status == Z3Status.Counterexample)
            {
                issues.Add(new VerifyIssue(
                    "proof",
                    specFileName,
                    specFn.Name,
                    $"Z3 found a counterexample violating postcondition: {postcondition}",
                    verdict.Counterexample));
            }
            else
            {
                issues.Add(new VerifyIssue("proof", specFileName, specFn.Name, $"Z3 returned unknown: {verdict.RawOutput}"));
            }
        }

        return proved;
    }

    private static bool TryEncodeContract(
        string specFileName,
        string fnName,
        SpecContract contract,
        List<string> preconditions,
        List<string> postconditions,
        List<VerifyIssue> issues)
    {
        try
        {
            if (contract.Kind == SpecContractKind.Given)
            {
                preconditions.Add(SmtEncoder.Encode(ContractExprParser.Parse(contract.Expression)));
                return true;
            }

            if (contract.Kind == SpecContractKind.Returns)
            {
                postconditions.Add(SmtEncoder.Encode(ContractExprParser.Parse(contract.Expression)));
                return true;
            }

            string condSmt = SmtEncoder.Encode(ContractExprParser.Parse(contract.Condition ?? "true"));
            string postSmt = SmtEncoder.Encode(ContractExprParser.Parse(contract.Expression));
            postconditions.Add($"(=> {condSmt} {postSmt})");
            return true;
        }
        catch (FormatException ex)
        {
            issues.Add(new VerifyIssue("contract", specFileName, fnName, ex.Message));
            return false;
        }
    }

    private static string BuildSmtQuery(
        SpecFunction specFn,
        string smtBody,
        List<string> preconditions,
        string postcondition)
    {
        var sb = new StringBuilder();
        sb.AppendLine("(set-logic ALL)");
        sb.AppendLine(SmtEncoder.CSharpArithmeticPrelude);

        foreach (SpecParameter param in specFn.Parameters)
        {
            sb.Append("(declare-const ").Append(param.Name).Append(' ').Append(SmtEncoder.MapSort(param.TypeName)).AppendLine(")");
        }

        string retSort = SmtEncoder.MapSort(specFn.ReturnType);
        sb.Append("(declare-const result ").Append(retSort).AppendLine(")");
        sb.Append("(assert (= result ").Append(smtBody).AppendLine("))");

        foreach (string pre in preconditions)
        {
            sb.Append("(assert ").Append(pre).AppendLine(")");
        }

        sb.Append("(assert (not ").Append(postcondition).AppendLine("))");
        sb.AppendLine("(check-sat)");
        sb.AppendLine("(get-model)");
        return sb.ToString();
    }
}
