using System.Text.Json;
using Floorplan.Tool.Verification;
using Floorplan.Verification;

namespace Floorplan.Tests;

public sealed class BranchAndMutationCompletenessTests
{
    [Fact]
    public async Task BranchCoverage_PassesAt100PercentAcrossIfTernaryAndSwitchAndCatchesUncoveredBranch()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "TierRules.cs.v.md"), """
                # Billing/TierRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `ClassifyTier(spend: int, vip: bool) -> int`

                - Returns `result >= 0 and result <= 3`

                | spend | vip | returns |
                | --- | --- | --- |
                | 0 | false | 0 |
                | 50 | false | 1 |
                | 200 | false | 2 |
                | 50 | true | 3 |
                """);

            File.WriteAllText(Path.Combine(dir, "TierRules.g.cs"), """
                using Floorplan;

                namespace Billing;

                [FloorplanSpec("TierRules.cs.v.md")]
                public static class TierRules
                {
                    public static int ClassifyTier(int spend, bool vip)
                    {
                        if (vip)
                        {
                            return 3;
                        }

                        int bucket = spend <= 0 ? 0 : spend < 100 ? 1 : 2;
                        return bucket switch
                        {
                            0 => 0,
                            int n when n == 1 => 1,
                            _ => 2,
                        };
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport fullReport = await CoreProofRunner.VerifyDirectoryAsync(
                dir,
                solver,
                completeness: new CompletenessOptions(CheckBranchCoverage: true, MinBranchCoveragePercent: 100));

            Assert.True(fullReport.Passed, string.Join("; ", fullReport.Issues.Select(static i => i.Message)));
            Assert.True(fullReport.BranchesTotal > 0);
            Assert.Equal(fullReport.BranchesTotal, fullReport.BranchesCovered);

            // Now add an unexercised branch and verify 100% gate fails while 75% gate passes.
            File.WriteAllText(Path.Combine(dir, "TierRules.g.cs"), """
                using Floorplan;

                namespace Billing;

                [FloorplanSpec("TierRules.cs.v.md")]
                public static class TierRules
                {
                    public static int ClassifyTier(int spend, bool vip)
                    {
                        if (vip)
                        {
                            return 3;
                        }

                        if (spend == 999999)
                        {
                            return 2;
                        }

                        if (spend <= 0)
                        {
                            return 0;
                        }

                        return spend < 100 ? 1 : 2;
                    }
                }
                """);

            VerifyReport strictFail = await CoreProofRunner.VerifyDirectoryAsync(
                dir,
                solver,
                completeness: new CompletenessOptions(CheckBranchCoverage: true, MinBranchCoveragePercent: 100));

            Assert.False(strictFail.Passed);
            Assert.True(strictFail.BranchesCovered < strictFail.BranchesTotal);
            VerifyIssue miss = Assert.Single(strictFail.Issues);
            Assert.Equal("branch-coverage", miss.Stage);
            Assert.Contains("if-true", miss.Message, StringComparison.Ordinal);
            Assert.Contains("999999", miss.Message, StringComparison.Ordinal);

            VerifyReport relaxedPass = await CoreProofRunner.VerifyDirectoryAsync(
                dir,
                solver,
                completeness: new CompletenessOptions(CheckBranchCoverage: true, MinBranchCoveragePercent: 75));
            Assert.True(relaxedPass.Passed, string.Join("; ", relaxedPass.Issues.Select(static i => i.Message)));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task MutationCompleteness_KillsStrongSpecByProofAndCatchesSurvivingMutantsOnWeakSpec()
    {
        string dir = CreateTempDir();
        try
        {
            // Strong spec: exact postconditions + boundary examples kill 100% of relational/arithmetic/bool mutants.
            File.WriteAllText(Path.Combine(dir, "DiscountRules.cs.v.md"), """
                # Billing/DiscountRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `ApplyDiscount(price: int, discount: int, enabled: bool) -> int`

                - Given `price >= 0 and discount >= 0 and discount <= price`
                - When `not enabled`, returns `result == price`
                - When `enabled and discount == 0`, returns `result == price`
                - When `enabled and discount > 0`, returns `result == price - discount`

                | price | discount | enabled | returns |
                | --- | --- | --- | --- |
                | 100 | 0 | true | 100 |
                | 100 | 25 | true | 75 |
                | 100 | 25 | false | 100 |
                """);

            File.WriteAllText(Path.Combine(dir, "DiscountRules.g.cs"), """
                using Floorplan;

                namespace Billing;

                [FloorplanSpec("DiscountRules.cs.v.md")]
                public static class DiscountRules
                {
                    public static int ApplyDiscount(int price, int discount, bool enabled)
                    {
                        if (!enabled || discount <= 0)
                        {
                            return price;
                        }

                        return price - discount;
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport strongReport = await CoreProofRunner.VerifyDirectoryAsync(
                dir,
                solver,
                completeness: new CompletenessOptions(CheckBranchCoverage: true, MinBranchCoveragePercent: 100, CheckMutations: true, MinMutationScorePercent: 100));

            Assert.True(strongReport.Passed, string.Join("; ", strongReport.Issues.Select(static i => i.Message)));
            // `discount <= 0` -> `discount < 0` is proved equivalent by Z3 and filtered; remaining 3 mutants are all killed.
            Assert.Equal(3, strongReport.MutantsTotal);
            Assert.Equal(3, strongReport.MutantsKilled);

            // Weak spec: only asserts result >= 0 with no examples -> arithmetic mutation `price - discount` -> `price + discount` SURVIVES!
            File.WriteAllText(Path.Combine(dir, "DiscountRules.cs.v.md"), """
                # Billing/DiscountRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `ApplyDiscount(price: int, discount: int, enabled: bool) -> int`

                - Given `price >= 0 and discount >= 0 and discount <= price`
                - Returns `result >= 0`

                | price | discount | enabled | returns |
                | --- | --- | --- | --- |
                | 100 | 0 | false | 100 |
                """);

            VerifyReport weakReport = await CoreProofRunner.VerifyDirectoryAsync(
                dir,
                solver,
                completeness: new CompletenessOptions(CheckMutations: true, MinMutationScorePercent: 100));

            Assert.False(weakReport.Passed);
            Assert.True(weakReport.MutantsKilled < weakReport.MutantsTotal);
            Assert.Contains(weakReport.Issues, static i => i.Stage == "mutation" && i.Message.Contains("price - discount", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Completeness_SupportsFloorplanShellScenariosAndCliFlags()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "NotifyShell.cs.v.md"), """
                # Demo/NotifyShell

                ## Permissions
                - Only: `db`, `io`

                ## Behavior

                ### `MarkNotified(id: string, urgent: bool) -> bool`

                #### Scenario: urgent notification writes marker and logs
                - Given `db["n:1"] is absent`
                - When `MarkNotified("1", true)`
                - Then `returns == true`
                - Then `db["n:1"] == "urgent"`
                - Then `stdout contains "urgent"`

                #### Scenario: normal notification writes normal marker
                - When `MarkNotified("2", false)`
                - Then `returns == false`
                - Then `db["n:2"] == "normal"`
                """);

            File.WriteAllText(Path.Combine(dir, "NotifyShell.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace Demo;

                [FloorplanSpec("NotifyShell.cs.v.md")]
                public sealed class NotifyShell(IFloorplanKeyValueStore db, IFloorplanConsole console)
                {
                    public bool MarkNotified(string id, bool urgent)
                    {
                        string key = "n:" + id;
                        switch (urgent)
                        {
                            case true:
                                db.SetString(key, "urgent");
                                console.WriteLine("urgent:" + id);
                                return true;
                            default:
                                db.SetString(key, "normal");
                                return false;
                        }
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode = await VerifyCommand.RunAsync(
                [dir, "--completeness"],
                stdout,
                stderr,
                solver);

            Assert.Equal(0, exitCode);
            string output = stdout.ToString();
            Assert.Contains("branch(es) covered (100%)", output, StringComparison.Ordinal);
            Assert.Contains("mutant(s) killed (100%)", output, StringComparison.Ordinal);

            // JSON output with --completeness emits valid verifiedmark-report/0.2 JSON with summary telemetry.
            using var jsonOut = new StringWriter();
            using var jsonErr = new StringWriter();
            int jsonCode = await VerifyCommand.RunAsync(
                [dir, "--branch-coverage", "--mutation", "--json"],
                jsonOut,
                jsonErr,
                solver);
            Assert.Equal(0, jsonCode);
            using JsonDocument doc = JsonDocument.Parse(jsonOut.ToString());
            Assert.True(doc.RootElement.GetProperty("passed").GetBoolean());
            Assert.Equal("verifiedmark-report/0.5", doc.RootElement.GetProperty("schema_version").GetString());
            Assert.False(doc.RootElement.TryGetProperty("witness", out _));
            JsonElement summary = doc.RootElement.GetProperty("summary");
            JsonElement branchCov = summary.GetProperty("branch_coverage");
            Assert.Equal(branchCov.GetProperty("total").GetInt32(), branchCov.GetProperty("count").GetInt32());
            Assert.False(branchCov.TryGetProperty("percent", out _));
            JsonElement mutComp = summary.GetProperty("mutation_completeness");
            Assert.Equal(mutComp.GetProperty("total").GetInt32(), mutComp.GetProperty("count").GetInt32());
            Assert.False(mutComp.TryGetProperty("percent", out _));

            // CLI argument validation for invalid thresholds.
            foreach (string[] badArgs in new[]
            {
                new[] { dir, "--min-branch-coverage", "101" },
                new[] { dir, "--min-mutation-score", "-1" },
                new[] { dir, "--min-branch-coverage", "abc" },
                new[] { dir, "--min-mutation-score" },
            })
            {
                using var errOut = new StringWriter();
                using var errErr = new StringWriter();
                int code = await VerifyCommand.RunAsync(badArgs, errOut, errErr, solver);
                Assert.Equal(2, code);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task MutationEquivalence_DoesNotMisclassifyCustomHasValueStructOrDivByZeroMutant()
    {
        string dir = CreateTempDir();
        try
        {
            // Custom 2-field struct named HasValue/Value (NOT Nullable<T>): changing Value when HasValue==false is NOT equivalent!
            File.WriteAllText(Path.Combine(dir, "CustomResultRules.cs.v.md"), """
                # Audit/CustomResultRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `CheckPositive(x: int) -> CustomOption`

                - Returns `result.HasValue == (x > 0)`
                """);

            File.WriteAllText(Path.Combine(dir, "CustomResultRules.g.cs"), """
                using Floorplan;

                namespace Audit;

                public readonly record struct CustomOption(bool HasValue, int Value);

                [FloorplanSpec("CustomResultRules.cs.v.md")]
                public static class CustomResultRules
                {
                    public static CustomOption CheckPositive(int x)
                    {
                        if (x > 0)
                        {
                            return new CustomOption(true, x);
                        }

                        return new CustomOption(false, 1 - 2);
                    }
                }
                """);

            // Unbounded spec with signed overflow risk: under unbounded Int, `x + 1 < 0` and `x + 1 <= 0`
            // are both vacuously false when `x >= 0`, but at runtime `x = int.MaxValue` wraps!
            // Equivalence prover must upgrade to Checked, see the overflow risk, and NOT suppress the mutant.
            File.WriteAllText(Path.Combine(dir, "OverflowDivRules.cs.v.md"), """
                # Audit/OverflowDivRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `CheckNext(x: int) -> int`

                - Given `x >= 0`
                - Returns `result >= 0`

                | x | returns |
                | --- | --- |
                | 5 | 1 |
                """);

            File.WriteAllText(Path.Combine(dir, "OverflowDivRules.g.cs"), """
                using Floorplan;

                namespace Audit;

                [FloorplanSpec("OverflowDivRules.cs.v.md")]
                public static class OverflowDivRules
                {
                    public static int CheckNext(int x)
                    {
                        if (x + 1 < 0)
                        {
                            return 0;
                        }

                        return 1;
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport customReport = await CoreProofRunner.VerifyTargetAsync(
                Path.Combine(dir, "CustomResultRules.cs.v.md"),
                solver,
                completeness: new CompletenessOptions(CheckMutations: true, MinMutationScorePercent: 100));
            Assert.False(customReport.Passed);
            Assert.Contains(customReport.Issues, static i => i.Stage == "mutation" && i.Message.Contains("1 - 2", StringComparison.Ordinal));

            VerifyReport overflowReport = await CoreProofRunner.VerifyTargetAsync(
                Path.Combine(dir, "OverflowDivRules.cs.v.md"),
                solver,
                completeness: new CompletenessOptions(CheckMutations: true, MinMutationScorePercent: 100));
            Assert.False(overflowReport.Passed);
            Assert.Contains(overflowReport.Issues, static i => i.Stage == "mutation" && i.Message.Contains("x + 1 < 0", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task BranchCoverage_HandlesTernaryPatternBindingAndDetectsImplicitSwitchDefault()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "SwitchPatternRules.cs.v.md"), """
                # Audit/SwitchPatternRules

                ## Permissions
                - Only: `io`

                ## Behavior

                ### `Decode(code: int, opt: int?) -> int`

                #### Scenario: code 1 with value
                - When `Decode(1, 5)`
                - Then `returns == 5`

                #### Scenario: code 2 with null
                - When `Decode(2, null)`
                - Then `returns == 2`
                """);

            File.WriteAllText(Path.Combine(dir, "SwitchPatternRules.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace Audit;

                [FloorplanSpec("SwitchPatternRules.cs.v.md")]
                public sealed class SwitchPatternRules(IFloorplanConsole console)
                {
                    public int Decode(int code, int? opt)
                    {
                        int baseVal = opt is int v && v >= 0 ? v : 0;
                        int adjusted = (code switch { 1 => true, _ => false }) ? baseVal : 2;
                        int result = adjusted;
                        switch (code)
                        {
                            case 1:
                                console.WriteLine("one");
                                result = adjusted;
                                break;
                            case 2:
                                console.WriteLine("two");
                                result = 2;
                                break;
                        }

                        return result;
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(
                dir,
                solver,
                completeness: new CompletenessOptions(CheckBranchCoverage: true, MinBranchCoveragePercent: 100));

            Assert.False(report.Passed);
            Assert.Contains(report.Issues, static i => i.Stage == "branch-coverage" && i.Message.Contains("switch-default", StringComparison.Ordinal));

            // JSON failure report maps branch-coverage stage & witness to canonical "coverage".
            using var jsonOut = new StringWriter();
            using var jsonErr = new StringWriter();
            int exitCode = await VerifyCommand.RunAsync([dir, "--min-branch-coverage", "100", "--json"], jsonOut, jsonErr, solver);
            Assert.Equal(1, exitCode);
            using JsonDocument doc = JsonDocument.Parse(jsonOut.ToString());
            Assert.Equal("coverage", doc.RootElement.GetProperty("stage").GetString());
            Assert.False(doc.RootElement.TryGetProperty("witness", out _));
            Assert.Equal("coverage", doc.RootElement.GetProperty("diagnostics")[0].GetProperty("witness").GetProperty("kind").GetString());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Completeness_SupportsNestedPartialOverloadsAndSkipsWhenBaseFails()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "NestedRules.cs.v.md"), """
                # Audit/NestedRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `ClampPositive(value: int, ceiling: int) -> int`

                - Given `ceiling > 1`
                - When `value <= 0`, returns `result == 1`
                - When `value > 0 and value <= ceiling`, returns `result == value`
                - When `value > ceiling`, returns `result == ceiling`

                | value | ceiling | returns |
                | --- | --- | --- |
                | -5 | 10 | 1 |
                | 0 | 10 | 1 |
                | 4 | 10 | 4 |
                | 20 | 10 | 10 |
                """);

            File.WriteAllText(Path.Combine(dir, "NestedRules.Part1.g.cs"), """
                using Floorplan;

                namespace Audit;

                public static partial class OuterContainer
                {
                    [FloorplanSpec("NestedRules.cs.v.md")]
                    public static partial class NestedRules
                    {
                        private static int ClampPositive(int value) => value < 0 ? 0 : value;
                    }
                }
                """);

            File.WriteAllText(Path.Combine(dir, "NestedRules.Part2.g.cs"), """
                namespace Audit;

                public static partial class OuterContainer
                {
                    public static partial class NestedRules
                    {
                        public static int ClampPositive(int value, int ceiling)
                        {
                            if (value <= 0)
                            {
                                return 1;
                            }

                            if (value > ceiling)
                            {
                                return ceiling;
                            }

                            return value;
                        }
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(
                dir,
                solver,
                completeness: new CompletenessOptions(CheckBranchCoverage: true, MinBranchCoveragePercent: 100, CheckMutations: true, MinMutationScorePercent: 100));

            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));
            Assert.Equal(4, passReport.BranchesTotal);
            Assert.Equal(4, passReport.BranchesCovered);
            Assert.True(passReport.MutantsTotal > 0);
            Assert.Equal(passReport.MutantsTotal, passReport.MutantsKilled);

            // Break an example row: base verification fails, completeness checks are skipped (null totals, no extensions in JSON).
            File.WriteAllText(Path.Combine(dir, "NestedRules.cs.v.md"), """
                # Audit/NestedRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `ClampPositive(value: int, ceiling: int) -> int`

                | value | ceiling | returns |
                | --- | --- | --- |
                | -5 | 10 | 999 |
                """);

            VerifyReport failReport = await CoreProofRunner.VerifyDirectoryAsync(
                dir,
                solver,
                completeness: new CompletenessOptions(CheckBranchCoverage: true, MinBranchCoveragePercent: 100, CheckMutations: true, MinMutationScorePercent: 100));

            Assert.False(failReport.Passed);
            Assert.Null(failReport.BranchesCovered);
            Assert.Null(failReport.BranchesTotal);
            Assert.Null(failReport.MutantsKilled);
            Assert.Null(failReport.MutantsTotal);
            using JsonDocument failJson = JsonDocument.Parse(VerifiedMarkReportFormatter.SerializeReport(failReport));
            Assert.False(failJson.RootElement.TryGetProperty("extensions", out _));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task MutationCompleteness_KillsFsmTerminalViolationAndEmitsProofWitness()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "OrderState.cs.v.md"), """
                # Audit/OrderState

                ## Permissions
                - Only: `pure`

                ## State Machine

                ```mermaid
                stateDiagram-v2
                    [*] --> Draft
                    Draft --> Paid : Pay
                    Paid --> [*]
                ```

                ## Behavior

                ### `NextState(current: OrderStatus, trigger: OrderTrigger) -> OrderStatus`

                - Given `current == OrderStatus.Draft or current == OrderStatus.Paid`
                - Returns `result == OrderStatus.Draft or result == OrderStatus.Paid`
                """);

            File.WriteAllText(Path.Combine(dir, "OrderState.g.cs"), """
                using Floorplan;

                namespace Audit;

                public enum OrderStatus
                {
                    Draft = 0,
                    Paid = 1,
                }

                public enum OrderTrigger
                {
                    Pay = 0,
                    Cancel = 1,
                }

                [FloorplanSpec("OrderState.cs.v.md")]
                public static class OrderState
                {
                    public static OrderStatus NextState(OrderStatus current, OrderTrigger trigger)
                    {
                        if (current == OrderStatus.Paid)
                        {
                            return OrderStatus.Paid;
                        }

                        if (current == OrderStatus.Draft && trigger == OrderTrigger.Pay)
                        {
                            return OrderStatus.Paid;
                        }

                        return OrderStatus.Draft;
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(
                dir,
                solver,
                completeness: new CompletenessOptions(CheckMutations: true, MinMutationScorePercent: 100));

            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => i.Message)));
            Assert.True(report.MutantsTotal > 0);
            Assert.Equal(report.MutantsTotal, report.MutantsKilled);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-comp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
