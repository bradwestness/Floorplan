using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Floorplan.Tool.Mcp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Serializes Floorplan <see cref="VerifyReport"/> outcomes into the normative
/// <c>verifiedmark-report/0.1</c> JSON Schema format.
/// </summary>
internal static class VerifiedMarkReportFormatter
{
    public const string ReportSchemaVersion = "verifiedmark-report/0.1";
    public const string ProfileId = "verifiedmark-dotnet/0.1";
    public const string ToolName = "floorplan";

    private static readonly JsonSerializerOptions IndentedOptions = new()
    {
        WriteIndented = true,
    };

    public static string ToolVersion { get; } = ResolveToolVersion();

    public static JsonObject ToReportJsonObject(VerifyReport report)
    {
        var root = new JsonObject
        {
            ["schema_version"] = ReportSchemaVersion,
            ["profile"] = ProfileId,
            ["tool"] = new JsonObject
            {
                ["name"] = ToolName,
                ["version"] = ToolVersion,
            },
            ["passed"] = report.Passed,
            ["stage"] = ResolveTopLevelStage(report),
            ["message"] = BuildSummaryMessage(report),
        };

        if (!report.Passed && report.Issues.Count > 0 && TryBuildWitness(report.Issues[0]) is JsonObject topWitness)
        {
            root["witness"] = topWitness;
        }

        root["summary"] = new JsonObject
        {
            ["specs_checked"] = report.SpecsChecked,
            ["proofs_proved"] = report.ProofsProved,
            ["proofs_cached"] = report.ProofsCached,
            ["examples_checked"] = report.ExampleRowsChecked,
            ["state_machines_verified"] = report.StateMachinesVerified,
        };

        var diagnostics = new JsonArray();
        foreach (VerifyIssue issue in report.Issues)
        {
            diagnostics.Add(BuildDiagnosticObject(issue));
        }

        if (!report.Passed && diagnostics.Count == 0)
        {
            diagnostics.Add(new JsonObject
            {
                ["stage"] = "check",
                ["severity"] = "error",
                ["message"] = "Verification failed.",
            });
        }

        root["diagnostics"] = diagnostics;
        return root;
    }

    public static string SerializeReport(VerifyReport report, bool indented = true)
    {
        JsonObject obj = ToReportJsonObject(report);
        return indented ? obj.ToJsonString(IndentedOptions) : obj.ToJsonString();
    }

    public static string BuildSummaryMessage(VerifyReport report)
    {
        if (report.Passed)
        {
            string cacheSuffix = report.ProofsCached > 0 ? $" ({report.ProofsCached} cached)" : string.Empty;
            string fsmSuffix = report.StateMachinesVerified > 0 ? $", {report.StateMachinesVerified} state machine(s) verified" : string.Empty;
            return $"Verified {report.SpecsChecked} spec(s): {report.ProofsProved} Z3 proof(s) proved{cacheSuffix}, {report.ExampleRowsChecked} example row(s) passed{fsmSuffix}.";
        }

        if (report.Issues.Count == 1)
        {
            VerifyIssue only = report.Issues[0];
            return string.IsNullOrWhiteSpace(only.Message) ? "Verification failed." : only.Message;
        }

        if (report.Issues.Count > 1)
        {
            return $"Verification failed with {report.Issues.Count} issue(s); first: {report.Issues[0].Message}";
        }

        return "Verification failed.";
    }

    private static string ResolveTopLevelStage(VerifyReport report)
    {
        if (report.Passed)
        {
            return "ok";
        }

        return report.Issues.Count > 0
            ? McpProtocolRules.NormalizeReportStage(report.Issues[0].Stage)
            : "check";
    }

    private static JsonObject BuildDiagnosticObject(VerifyIssue issue)
    {
        var diag = new JsonObject
        {
            ["stage"] = McpProtocolRules.NormalizeReportStage(issue.Stage),
            ["severity"] = "error",
        };

        if (issue.Target.StartsWith("FP", StringComparison.Ordinal) && issue.Target.Length == 6)
        {
            diag["code"] = issue.Target;
        }

        if (!string.IsNullOrWhiteSpace(issue.Spec))
        {
            diag["spec"] = issue.Spec;
        }

        if (!string.IsNullOrWhiteSpace(issue.Target))
        {
            diag["target"] = issue.Target;
        }

        diag["message"] = string.IsNullOrWhiteSpace(issue.Message) ? "Verification failed." : issue.Message;

        if (TryBuildWitness(issue) is JsonObject witness)
        {
            diag["witness"] = witness;
        }

        return diag;
    }

    private static JsonObject? TryBuildWitness(VerifyIssue issue)
    {
        if (issue.Counterexample is null || issue.Counterexample.Count == 0)
        {
            return null;
        }

        string kind = issue.Stage switch
        {
            "fsm" => "fsm",
            "examples" => "example",
            "fuzz" => "fuzz",
            _ => "smt",
        };

        var inputs = new JsonObject();
        foreach (KeyValuePair<string, string> kv in issue.Counterexample.OrderBy(static p => p.Key, StringComparer.Ordinal))
        {
            inputs[kv.Key] = kv.Value;
        }

        return new JsonObject
        {
            ["kind"] = kind,
            ["inputs"] = inputs,
        };
    }

    private static string ResolveToolVersion()
    {
        string? info = typeof(VerifiedMarkReportFormatter).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plusIdx = info.IndexOf('+', StringComparison.Ordinal);
            return plusIdx > 0 ? info[..plusIdx] : info;
        }

        Version? version = typeof(VerifiedMarkReportFormatter).Assembly.GetName().Version;
        return version is not null ? $"{version.Major}.{version.Minor}.{version.Build}" : "0.1.0";
    }
}
