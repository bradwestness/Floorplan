using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Floorplan.Tool.Mcp;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Serializes Floorplan <see cref="VerifyReport"/> outcomes into the normative
/// <c>verifiedmark-report/0.5</c> JSON Schema format.
/// </summary>
internal static class VerifiedMarkReportFormatter
{
    public const string CoreId = "verifiedmark-core/0.5";
    public const string ReportSchemaVersion = "verifiedmark-report/0.5";
    public const string ProfileId = "verifiedmark-dotnet/0.5";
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

        var summary = new JsonObject
        {
            ["specs_checked"] = report.SpecsChecked,
            ["proofs_proved"] = report.ProofsProved,
            ["proofs_cached"] = report.ProofsCached,
            ["examples_checked"] = report.ExampleRowsChecked,
            ["state_machines_verified"] = report.StateMachinesVerified,
            ["fuzz_runs"] = report.FuzzRuns,
            ["simulations_run"] = report.SimulationsRun,
            ["unchecked_exports"] = Math.Max(0, report.UncheckedExports),
            ["stub_checks"] = new JsonObject
            {
                ["count"] = Math.Clamp(report.StubChecksPassed, 0, Math.Max(0, report.StubChecksTotal)),
                ["total"] = Math.Max(0, report.StubChecksTotal),
            },
        };

        if (report.BranchesTotal is int branchesTotal && report.BranchesCovered is int branchesCovered)
        {
            int total = Math.Max(0, branchesTotal);
            int count = Math.Clamp(branchesCovered, 0, total);
            summary["branch_coverage"] = new JsonObject
            {
                ["count"] = count,
                ["total"] = total,
            };
        }

        if (report.MutantsTotal is int mutantsTotal && report.MutantsKilled is int mutantsKilled)
        {
            int total = Math.Max(0, mutantsTotal);
            int count = Math.Clamp(mutantsKilled, 0, total);
            summary["mutation_completeness"] = new JsonObject
            {
                ["count"] = count,
                ["total"] = total,
            };
        }

        root["summary"] = summary;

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

        if (report.Reports is { Count: > 0 } childReports)
        {
            var reportsArray = new JsonArray();
            foreach (VerifyReport child in childReports)
            {
                reportsArray.Add(ToReportJsonObject(child));
            }

            root["reports"] = reportsArray;
        }

        if (report.Digests is { Count: > 0 } digests)
        {
            var digestsObj = new JsonObject();
            foreach (KeyValuePair<string, string> entry in digests.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
            {
                digestsObj[entry.Key] = entry.Value;
            }

            root["digests"] = digestsObj;
        }

        if (report.Evidence is { Count: > 0 } evidenceList)
        {
            var evidenceArr = new JsonArray();
            foreach (VerificationEvidence ev in evidenceList)
            {
                evidenceArr.Add(BuildEvidenceObject(ev));
            }

            root["evidence"] = evidenceArr;
        }

        return root;
    }

    private static JsonObject BuildEvidenceObject(VerificationEvidence ev)
    {
        var caps = new JsonArray();
        foreach (string cap in ev.EffectivePolicy.Permissions.Capabilities)
        {
            caps.Add(cap);
        }

        var permsObj = new JsonObject
        {
            ["mode"] = ev.EffectivePolicy.Permissions.Mode,
            ["capabilities"] = caps,
        };
        if (ev.EffectivePolicy.Permissions.Denied is { Count: > 0 } deniedList)
        {
            var deniedArr = new JsonArray();
            foreach (string d in deniedList)
            {
                deniedArr.Add(d);
            }

            permsObj["denied"] = deniedArr;
        }

        var policyObj = new JsonObject
        {
            ["permissions"] = permsObj,
            ["overflow"] = ev.EffectivePolicy.Overflow,
        };
        if (ev.EffectivePolicy.Limits is { Count: > 0 } limits)
        {
            var limitsObj = new JsonObject();
            foreach (KeyValuePair<string, string> kv in limits.OrderBy(static p => p.Key, StringComparer.Ordinal))
            {
                limitsObj[kv.Key] = kv.Value;
            }

            policyObj["limits"] = limitsObj;
        }

        var checkedInputs = new JsonObject();
        foreach (KeyValuePair<string, string> kv in ev.CheckedInputs.OrderBy(static p => p.Key, StringComparer.Ordinal))
        {
            checkedInputs[kv.Key] = kv.Value;
        }

        var obj = new JsonObject
        {
            ["spec"] = ev.Spec,
            ["spec_digest"] = ev.SpecDigest,
            ["core"] = ev.Core,
            ["profile"] = ev.Profile,
            ["effective_policy"] = policyObj,
            ["checked_inputs"] = checkedInputs,
            ["eligible"] = ev.Eligible,
        };

        if (ev.Artifact is ArtifactBindingEvidence artifact)
        {
            obj["artifact"] = new JsonObject
            {
                ["path"] = artifact.Path,
                ["digest"] = artifact.Digest,
                ["abi"] = artifact.Abi,
            };
        }

        return obj;
    }

    public static bool MatchesSpecDigest(JsonElement reportRoot, string foreignSpecPath, string realWorkspaceRoot)
    {
        if (!reportRoot.TryGetProperty("digests", out JsonElement digests) || digests.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        string fileName = Path.GetFileName(foreignSpecPath);
        string relPath = Path.GetRelativePath(realWorkspaceRoot, foreignSpecPath).Replace('\\', '/');
        if (!TryGetDigestString(digests, relPath, out string? recorded) && !TryGetDigestString(digests, fileName, out recorded))
        {
            return false;
        }

        return recorded is not null && MatchesDigestValue(recorded, foreignSpecPath);
    }

    public static bool MatchesOptionalSpecDigest(JsonElement digests, string foreignSpecPath, string realWorkspaceRoot)
    {
        string fileName = Path.GetFileName(foreignSpecPath);
        string relPath = Path.GetRelativePath(realWorkspaceRoot, foreignSpecPath).Replace('\\', '/');
        if (!TryGetDigestString(digests, relPath, out string? recorded) && !TryGetDigestString(digests, fileName, out recorded))
        {
            return true;
        }

        return recorded is not null && MatchesDigestValue(recorded, foreignSpecPath);
    }

    public static bool MatchesDigestValue(string recorded, string filePath)
    {
        if (recorded.Length != 71)
        {
            return false;
        }

        byte[] bytes = File.ReadAllBytes(filePath);
        if (recorded.StartsWith("sha256:", StringComparison.Ordinal))
        {
            string expected = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
            return string.Equals(recorded, expected, StringComparison.Ordinal);
        }

        if (recorded.StartsWith("blake3:", StringComparison.Ordinal))
        {
            string expected = "blake3:" + Blake3Hash.HashHexLower(bytes);
            return string.Equals(recorded, expected, StringComparison.Ordinal);
        }

        return false;
    }

    private static bool TryGetDigestString(JsonElement digests, string key, out string? value)
    {
        if (digests.TryGetProperty(key, out JsonElement prop) && prop.ValueKind == JsonValueKind.String)
        {
            value = prop.GetString();
            return true;
        }

        value = null;
        return false;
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
            string scenarioSuffix = report.ScenariosPassed > 0 ? $", {report.ScenariosPassed} scenario(s) passed" : string.Empty;
            string simSuffix = report.SimulationsRun > 0 ? $", {report.SimulationsRun} simulation seed(s) verified" : string.Empty;
            string branchSuffix = report.BranchesTotal is int bt && report.BranchesCovered is int bc
                ? $", {bc}/{bt} ({CompletenessRules.ComputeWholePercent(bc, bt)}%) branch(es) covered"
                : string.Empty;
            string mutationSuffix = report.MutantsTotal is int mt && report.MutantsKilled is int mk
                ? $", {mk}/{mt} ({CompletenessRules.ComputeWholePercent(mk, mt)}%) mutant(s) killed"
                : string.Empty;
            return $"Verified {report.SpecsChecked} spec(s): {report.ProofsProved} Z3 proof(s) proved{cacheSuffix}, {report.ExampleRowsChecked} example row(s) passed{fsmSuffix}{scenarioSuffix}{simSuffix}{branchSuffix}{mutationSuffix}.";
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

        if (IsFloorplanDiagnosticCode(issue.Target))
        {
            diag["code"] = issue.Target;
        }

        if (!string.IsNullOrWhiteSpace(issue.Spec))
        {
            diag["spec"] = issue.Spec;
        }

        if (!string.IsNullOrWhiteSpace(issue.File))
        {
            diag["file"] = issue.File;
        }

        if (!string.IsNullOrWhiteSpace(issue.Target))
        {
            diag["target"] = issue.Target;
        }

        if (issue.Line is >= 1)
        {
            diag["line"] = issue.Line.Value;
        }

        if (issue.Column is >= 1)
        {
            diag["column"] = issue.Column.Value;
        }

        if (issue.EndLine is >= 1 && (issue.Line is null || issue.EndLine.Value >= issue.Line.Value))
        {
            diag["end_line"] = issue.EndLine.Value;
        }

        if (issue.EndColumn is >= 1)
        {
            diag["end_column"] = issue.EndColumn.Value;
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
        bool hasInputs = issue.Counterexample is { Count: > 0 };
        if (!hasInputs && issue.WitnessSeed is null && issue.Expected is null && issue.Actual is null)
        {
            return null;
        }

        string kind = issue.Stage switch
        {
            "fsm" => "fsm",
            "examples" => "example",
            "fuzz" => "fuzz",
            "scenario" => "scenario",
            "vacuity" => "vacuity",
            "branch-coverage" or "coverage" => "coverage",
            "mutation" => "mutation",
            "simulate" => "simulate",
            _ => "smt",
        };

        var witness = new JsonObject
        {
            ["kind"] = kind,
        };

        if (issue.WitnessSeed is ulong seed)
        {
            witness["seed"] = seed;
        }

        if (hasInputs && issue.Counterexample is not null)
        {
            var inputs = new JsonObject();
            foreach (KeyValuePair<string, string> kv in issue.Counterexample.OrderBy(static p => p.Key, StringComparer.Ordinal))
            {
                inputs[kv.Key] = kv.Value;
            }

            witness["inputs"] = inputs;
        }

        if (issue.Expected is not null)
        {
            witness["expected"] = issue.Expected;
        }

        if (issue.Actual is not null)
        {
            witness["actual"] = issue.Actual;
        }

        return witness;
    }

    private static bool IsFloorplanDiagnosticCode(string target)
    {
        return target.Length == 6
            && target[0] == 'F'
            && target[1] == 'P'
            && char.IsAsciiDigit(target[2])
            && char.IsAsciiDigit(target[3])
            && char.IsAsciiDigit(target[4])
            && char.IsAsciiDigit(target[5]);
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
        return version is not null ? $"{version.Major}.{version.Minor}.{version.Build}" : "0.0.0";
    }
}
