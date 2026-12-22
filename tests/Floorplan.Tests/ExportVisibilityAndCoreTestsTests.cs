using System.Text.Json;
using System.Text.Json.Nodes;
using Floorplan.Spec;
using Floorplan.Tool.Verification;
using Floorplan.Verification;

namespace Floorplan.Tests;

public sealed class ExportVisibilityAndCoreTestsTests
{
    private const string SignalSpecBase = """
        # Signal

        ## Permissions

        - Only: `pure`

        ## State Machine

        - Verify: `CanAdvance`

        ```mermaid
        stateDiagram-v2
            [*] --> Green
            Green --> Yellow
            Yellow --> Red
            Red --> Green
        ```

        ## Behavior

        ### `Ready(active: bool) -> bool`

        - Returns `result == active`
        """;

    private const string SignalSpecWithCanAdvance = """
        # Signal

        ## Permissions

        - Only: `pure`

        ## State Machine

        - Verify: `CanAdvance`

        ```mermaid
        stateDiagram-v2
            [*] --> Green
            Green --> Yellow
            Yellow --> Red
            Red --> Green
        ```

        ## Behavior

        ### `Ready(active: bool) -> bool`

        - Returns `result == active`

        ### `CanAdvance(from: SignalColor, to: SignalColor) -> bool`
        """;

    private static string BuildSignalSource(string visibility, string extraBody = "") => $$"""
        using System;
        using Floorplan;

        public enum SignalColor
        {
            Green,
            Yellow,
            Red,
        }

        [FloorplanSpec("Signal.cs.v.md")]
        public static class Signal
        {
            public static bool Ready(bool active)
            {
                {{extraBody}}
                return active;
            }

            {{visibility}} static bool CanAdvance(SignalColor from, SignalColor to) => (from, to) switch
            {
                (SignalColor.Green, SignalColor.Yellow) => true,
                (SignalColor.Yellow, SignalColor.Red) => true,
                (SignalColor.Red, SignalColor.Green) => true,
                _ => false,
            };
        }
        """;

    [Fact]
    public async Task SignalAcceptance1_PrivateVerifyMethodPassesWithVerifiedStateMachine()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "Signal.cs.v.md");
            File.WriteAllText(spec, SignalSpecBase);
            File.WriteAllText(Path.Combine(dir, "Signal.g.cs"), BuildSignalSource("private"));

            VerifyReport report = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => i.Message)));
            Assert.Equal(1, report.StateMachinesVerified);
            Assert.Equal("ok", VerifiedMarkReportFormatter.ToReportJsonObject(report)["stage"]?.GetValue<string>());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SignalAcceptance2_UnlistedPublicVerifyMethodFailsAtExport()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "Signal.cs.v.md");
            File.WriteAllText(spec, SignalSpecBase);
            File.WriteAllText(Path.Combine(dir, "Signal.g.cs"), BuildSignalSource("public"));

            VerifyReport report = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.False(report.Passed);
            VerifyIssue issue = Assert.Single(report.Issues);
            Assert.Equal("export", issue.Stage);
            Assert.Equal("CanAdvance", issue.Target);
            Assert.Equal(0, report.StateMachinesVerified);
            Assert.Equal("export", VerifiedMarkReportFormatter.ToReportJsonObject(report)["stage"]?.GetValue<string>());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SignalAcceptance3_DeclaredPublicVerifyMethodPasses()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "Signal.cs.v.md");
            File.WriteAllText(spec, SignalSpecWithCanAdvance);
            File.WriteAllText(Path.Combine(dir, "Signal.g.cs"), BuildSignalSource("public"));

            VerifyReport report = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => i.Message)));
            Assert.Equal(1, report.StateMachinesVerified);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SignalAcceptance4_SameProjectConsumerBlockedWhenProducerFailsExportOrDependencies()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "Signal.cs.v.md"), SignalSpecBase);
            File.WriteAllText(Path.Combine(dir, "Signal.g.cs"), BuildSignalSource("public"));

            File.WriteAllText(Path.Combine(dir, "Controller.cs.v.md"), """
                # Controller

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `AllowGreenToYellow() -> bool`
                - Returns `result == true`

                | returns |
                | --- |
                | true |
                """);
            File.WriteAllText(Path.Combine(dir, "Controller.g.cs"), """
                using Floorplan;

                [FloorplanSpec("Controller.cs.v.md")]
                public static class Controller
                {
                    public static bool AllowGreenToYellow() => Signal.CanAdvance(SignalColor.Green, SignalColor.Yellow);
                }
                """);

            VerifyReport exportReport = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.False(exportReport.Passed);
            Assert.Contains(exportReport.Issues, static i => i.Stage == "export" && i.Target == "CanAdvance");
            Assert.Equal(0, exportReport.ProofsProved);
            Assert.Equal(0, exportReport.ExampleRowsChecked);

            // Also verify same-project consumer cannot read back a producer rejected at dependencies stage.
            File.WriteAllText(Path.Combine(dir, "Signal.cs.v.md"), """
                # Signal

                ## Permissions
                - Only: `pure`

                ## Imports
                - `missing.rs.v.md` (allow: `pure`)

                ## Behavior

                ### `Ready(active: bool) -> bool`
                - Returns `result == active`

                ### `CanAdvance(from: SignalColor, to: SignalColor) -> bool`
                - Unchecked: `dependency failure test target`
                """);

            VerifyReport depReport = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.False(depReport.Passed);
            Assert.Contains(depReport.Issues, static i => i.Stage == "dependencies");
            Assert.Equal(0, depReport.ProofsProved);
            Assert.Equal(0, depReport.ExampleRowsChecked);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SignalAcceptance5_AmbientClockReportedAtCapabilitiesBeforeExport()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "Signal.cs.v.md");
            File.WriteAllText(spec, SignalSpecBase);
            File.WriteAllText(Path.Combine(dir, "Signal.g.cs"), BuildSignalSource("public", "_ = DateTime.UtcNow;"));

            VerifyReport report = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.False(report.Passed);
            JsonObject json = VerifiedMarkReportFormatter.ToReportJsonObject(report);
            Assert.Equal("capabilities", json["stage"]?.GetValue<string>());
            Assert.DoesNotContain(report.Issues, static i => i.Stage == "export");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SignalAcceptance6_PartialMethodDefinitionAndImplementationTreatedAsSingleMethod()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "PartialMath.cs.v.md");
            File.WriteAllText(spec, """
                # PartialMath

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Double(value: int) -> int`
                - Given `value >= 0 and value <= 1000`
                - Returns `result == value * 2`

                | value | returns |
                | --- | --- |
                | 5 | 10 |
                """);
            File.WriteAllText(Path.Combine(dir, "PartialMath.Decl.g.cs"), """
                using Floorplan;

                [FloorplanSpec("PartialMath.cs.v.md")]
                public static partial class PartialMath
                {
                    public static partial int Double(int value);
                }
                """);
            File.WriteAllText(Path.Combine(dir, "PartialMath.Impl.g.cs"), """
                public static partial class PartialMath
                {
                    public static partial int Double(int value) => value * 2;
                }
                """);

            VerifyReport passReport = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));
            Assert.Equal(1, passReport.ProofsProved);
            Assert.Equal(1, passReport.ExampleRowsChecked);

            // Adding an undeclared public partial method must fail at export.
            File.WriteAllText(Path.Combine(dir, "PartialMath.Decl.g.cs"), """
                using Floorplan;

                [FloorplanSpec("PartialMath.cs.v.md")]
                public static partial class PartialMath
                {
                    public static partial int Double(int value);
                    public static partial int Triple(int value);
                }
                """);
            File.WriteAllText(Path.Combine(dir, "PartialMath.Impl.g.cs"), """
                public static partial class PartialMath
                {
                    public static partial int Double(int value) => value * 2;
                    public static partial int Triple(int value) => value * 3;
                }
                """);

            VerifyReport failReport = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.False(failReport.Passed);
            VerifyIssue issue = Assert.Single(failReport.Issues);
            Assert.Equal("export", issue.Stage);
            Assert.Equal("Triple", issue.Target);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ExportVisibility_OverloadsWithIdenticalParameterNamesMatchByType()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "Overloaded.cs.v.md");
            File.WriteAllText(Path.Combine(dir, "Overloaded.g.cs"), """
                using Floorplan;

                [FloorplanSpec("Overloaded.cs.v.md")]
                public static class Overloaded
                {
                    public static int Measure(int value) => value >= 0 ? value : -value;
                    public static int Measure(string value) => value.Length;
                }
                """);

            // Only int overload declared: string overload with identical param name MUST fail export.
            File.WriteAllText(spec, """
                # Overloaded

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Measure(value: int) -> int`
                - Returns `result >= 0`
                """);

            VerifyReport missingOverload = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.False(missingOverload.Passed);
            VerifyIssue issue = Assert.Single(missingOverload.Issues);
            Assert.Equal("export", issue.Stage);
            Assert.Contains("string", issue.Message, StringComparison.Ordinal);

            // Both overloads declared: both prove and run examples independently.
            File.WriteAllText(spec, """
                # Overloaded

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Measure(value: int) -> int`
                - Returns `result >= 0`

                | value | returns |
                | --- | --- |
                | -4 | 4 |

                ### `Measure(value: string) -> int`
                - Given `is_ascii(value)`
                - Returns `result == len(value)`

                | value | returns |
                | --- | --- |
                | "abc" | 3 |
                """);

            VerifyReport bothPass = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.True(bothPass.Passed, string.Join("; ", bothPass.Issues.Select(static i => i.Message)));
            Assert.True(bothPass.ProofsProved >= 2);
            Assert.Equal(2, bothPass.ExampleRowsChecked);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task WrongExampleDiagnostic_EmitsDeterministicSeedAndWitnessFields()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "Limit.cs.v.md");
            File.WriteAllText(spec, """
                # Limit

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `WithinLimit(value: long) -> bool`
                - Returns `result == (value <= 7)`

                | value | returns |
                | --- | --- |
                | 6 | true |
                | 7 | false |
                | 8 | false |
                """);
            File.WriteAllText(Path.Combine(dir, "Limit.g.cs"), """
                using Floorplan;

                [FloorplanSpec("Limit.cs.v.md")]
                public static class Limit
                {
                    public static bool WithinLimit(long value) => value <= 7;
                }
                """);

            VerifyReport report = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.False(report.Passed);
            JsonObject json = VerifiedMarkReportFormatter.ToReportJsonObject(report);
            Assert.Equal("scenario", json["stage"]?.GetValue<string>());
            JsonNode? witness = json["diagnostics"]?[0]?["witness"];
            Assert.NotNull(witness);
            Assert.Equal("example", witness["kind"]?.GetValue<string>());
            Assert.Equal(1UL, witness["seed"]?.GetValue<ulong>());
            Assert.Equal("7", witness["inputs"]?["value"]?.GetValue<string>());
            Assert.Equal("False", witness["expected"]?.GetValue<string>());
            Assert.Equal("True", witness["actual"]?.GetValue<string>());

            // Explicit seed column in example table propagates into witness.seed.
            File.WriteAllText(spec, """
                # Limit

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `WithinLimit(value: long) -> bool`
                - Returns `result == (value <= 7)`

                | value | seed | returns |
                | --- | --- | --- |
                | 7 | 42 | false |
                """);

            VerifyReport seededReport = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.False(seededReport.Passed);
            JsonObject seededJson = VerifiedMarkReportFormatter.ToReportJsonObject(seededReport);
            Assert.Equal(42UL, seededJson["diagnostics"]?[0]?["witness"]?["seed"]?.GetValue<ulong>());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task CoreTestsSection_ExecutesZeroArgBoolAndUnitTestsAndReportsFailures()
    {
        string dir = CreateTempDir();
        try
        {
            string passSpec = Path.Combine(dir, "PassingTests.cs.v.md");
            File.WriteAllText(passSpec, """
                # Demo/PassingTests

                ## Permissions
                - Only: `pure`

                ## Tests

                ### `CheckMath() -> bool`

                ### `CheckUnit() -> unit`
                """);
            File.WriteAllText(Path.Combine(dir, "PassingTests.g.cs"), """
                using Floorplan;

                [FloorplanSpec("PassingTests.cs.v.md")]
                public static class PassingTests
                {
                    public static bool CheckMath() => 2 + 2 == 4;
                    public static void CheckUnit() { }
                }
                """);

            VerifyReport passReport = await CoreProofRunner.VerifyTargetAsync(passSpec, new Z3Solver());
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));
            Assert.Equal(2, passReport.ExampleRowsChecked);

            string failSpec = Path.Combine(dir, "FailingTests.cs.v.md");
            File.WriteAllText(failSpec, """
                # Demo/FailingTests

                ## Permissions
                - Only: `pure`

                ## Tests

                ### `ReturnsFalse() -> bool`

                ### `ThrowsUnit() -> unit`

                ### `InvalidArgs(x: int) -> bool`

                ### `InvalidRet() -> int`

                ### `MissingMethod() -> bool`
                """);
            File.WriteAllText(Path.Combine(dir, "FailingTests.g.cs"), """
                using System;
                using Floorplan;

                [FloorplanSpec("FailingTests.cs.v.md")]
                public static class FailingTests
                {
                    public static bool ReturnsFalse() => false;
                    public static void ThrowsUnit() => throw new InvalidOperationException("unit boom");
                    public static bool InvalidArgs(int x) => x > 0;
                    public static int InvalidRet() => 1;
                }
                """);

            VerifyReport failReport = await CoreProofRunner.VerifyTargetAsync(failSpec, new Z3Solver());
            Assert.False(failReport.Passed);
            Assert.Contains(failReport.Issues, static i => i.Stage == "scenario" && i.Target == "ReturnsFalse" && i.Expected == "True" && i.Actual == "False" && i.WitnessSeed == 1UL);
            Assert.Contains(failReport.Issues, static i => i.Stage == "scenario" && i.Target == "ThrowsUnit" && i.Message.Contains("unit boom", StringComparison.Ordinal));
            Assert.Contains(failReport.Issues, static i => i.Stage == "signature" && i.Target == "InvalidArgs");
            Assert.Contains(failReport.Issues, static i => i.Stage == "signature" && i.Target == "InvalidRet");
            Assert.Contains(failReport.Issues, static i => i.Stage == "signature" && i.Target == "MissingMethod");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ExpectFailure_HandlesMatchingStageWrongStageUnexpectedPassAndInconclusive()
    {
        string dir = CreateTempDir();
        try
        {
            // 1. Matching stage + Contains -> PASSES
            string matchSpec = Path.Combine(dir, "NegMatch.cs.v.md");
            File.WriteAllText(matchSpec, """
                # Demo/NegMatch

                ## Permissions
                - Only: `pure`

                ## Expect Failure
                - Stage: `proof`
                - Contains: `BrokenAbs`

                ## Behavior

                ### `BrokenAbs(x: int) -> int`
                - Returns `result >= 0`
                """);
            File.WriteAllText(Path.Combine(dir, "NegMatch.g.cs"), """
                using Floorplan;

                [FloorplanSpec("NegMatch.cs.v.md")]
                public static class NegMatch
                {
                    public static int BrokenAbs(int x) => x;
                }
                """);

            VerifyReport matchReport = await CoreProofRunner.VerifyTargetAsync(matchSpec, new Z3Solver());
            Assert.True(matchReport.Passed, string.Join("; ", matchReport.Issues.Select(static i => i.Message)));
            Assert.Empty(matchReport.Issues);

            // 2. Wrong stage (expects proof, fails at export) -> FAILS
            string wrongStageSpec = Path.Combine(dir, "NegWrongStage.cs.v.md");
            File.WriteAllText(wrongStageSpec, """
                # Demo/NegWrongStage

                ## Permissions
                - Only: `pure`

                ## Expect Failure
                - Stage: `proof`

                ## Behavior

                ### `Ok(x: int) -> int`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(dir, "NegWrongStage.g.cs"), """
                using Floorplan;

                [FloorplanSpec("NegWrongStage.cs.v.md")]
                public static class NegWrongStage
                {
                    public static int Ok(int x) => x;
                    public static int Unlisted() => 0;
                }
                """);

            VerifyReport wrongStageReport = await CoreProofRunner.VerifyTargetAsync(wrongStageSpec, new Z3Solver());
            Assert.False(wrongStageReport.Passed);
            Assert.Contains(wrongStageReport.Issues, static i => i.Message.Contains("Expected failure at stage 'proof'", StringComparison.Ordinal) && i.Message.Contains("export", StringComparison.Ordinal));

            // 3. Unexpected pass -> FAILS
            string unexpectedPassSpec = Path.Combine(dir, "NegUnexpectedPass.cs.v.md");
            File.WriteAllText(unexpectedPassSpec, """
                # Demo/NegUnexpectedPass

                ## Permissions
                - Only: `pure`

                ## Expect Failure
                - Stage: `proof`

                ## Behavior

                ### `AlwaysPositive(x: int) -> int`
                - Given `x >= 0`
                - Returns `result == x + 1`
                """);
            File.WriteAllText(Path.Combine(dir, "NegUnexpectedPass.g.cs"), """
                using Floorplan;

                [FloorplanSpec("NegUnexpectedPass.cs.v.md")]
                public static class NegUnexpectedPass
                {
                    public static int AlwaysPositive(int x) => x + 1;
                }
                """);

            VerifyReport unexpectedPassReport = await CoreProofRunner.VerifyTargetAsync(unexpectedPassSpec, new Z3Solver());
            Assert.False(unexpectedPassReport.Passed);
            Assert.Contains(unexpectedPassReport.Issues, static i => i.Message.Contains("unexpectedly passed", StringComparison.Ordinal));

            // 4. Inconclusive Z3 solver outcome MUST NEVER satisfy Expect Failure -> FAILS
            var unknownSolver = new Z3Solver(z3Executable: "nonexistent-z3-binary");
            VerifyReport inconclusiveReport = await CoreProofRunner.VerifyTargetAsync(matchSpec, unknownSolver);
            Assert.False(inconclusiveReport.Passed);
            Assert.Contains(inconclusiveReport.Issues, static i => i.IsInconclusive && i.Message.Contains("Inconclusive", StringComparison.Ordinal));

            // 5. Invalid stage in ## Expect Failure is rejected at parse time
            Assert.Throws<SpecParseException>(() => SpecParser.Parse("""
                # Demo/BadStage

                ## Expect Failure
                - Stage: `not_a_real_stage`
                """));

            // 6. Expect Failure at dependencies stage (when parsedSpecs becomes empty) and capabilities stage + Contains mismatch
            string depFailSpec = Path.Combine(dir, "NegDep.cs.v.md");
            File.WriteAllText(depFailSpec, """
                # Demo/NegDep

                ## Permissions
                - Only: `pure`

                ## Imports
                - `missing.rs.v.md` (allow: `pure`)

                ## Expect Failure
                - Stage: `dependencies`
                - Contains: `missing.rs.v.md`

                ## Behavior

                ### `Ok(x: int) -> bool`
                - Returns `result == (x > 0)`
                """);
            VerifyReport depMatchReport = await CoreProofRunner.VerifyTargetAsync(depFailSpec, new Z3Solver());
            Assert.True(depMatchReport.Passed, string.Join("; ", depMatchReport.Issues.Select(static i => i.Message)));

            string capFailSpec = Path.Combine(dir, "NegCap.cs.v.md");
            File.WriteAllText(capFailSpec, """
                # Demo/NegCap

                ## Permissions
                - Only: `pure`

                ## Expect Failure
                - Stage: `capabilities`
                - Contains: `DateTime.UtcNow`

                ## Behavior

                ### `Now() -> bool`
                - Unchecked: `capability escape test target`
                """);
            File.WriteAllText(Path.Combine(dir, "NegCap.g.cs"), """
                using System;
                using Floorplan;

                [FloorplanSpec("NegCap.cs.v.md")]
                public static class NegCap
                {
                    public static bool Now() => DateTime.UtcNow.Year > 0;
                }
                """);
            VerifyReport capMatchReport = await CoreProofRunner.VerifyTargetAsync(capFailSpec, new Z3Solver());
            Assert.True(capMatchReport.Passed, string.Join("; ", capMatchReport.Issues.Select(static i => i.Message)));

            // Contains mismatch fails even when stage matches
            File.WriteAllText(capFailSpec, """
                # Demo/NegCap

                ## Permissions
                - Only: `pure`

                ## Expect Failure
                - Stage: `capabilities`
                - Contains: `SomethingElse`

                ## Behavior

                ### `Now() -> bool`
                - Unchecked: `capability escape test target`
                """);
            VerifyReport containsMismatch = await CoreProofRunner.VerifyTargetAsync(capFailSpec, new Z3Solver());
            Assert.False(containsMismatch.Passed);
            Assert.Contains(containsMismatch.Issues, static i => i.Message.Contains("SomethingElse", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task CoreTestsSection_SupportsCapabilityInjectedInstanceSuiteAndUnboundFailure()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "ShellTests.cs.v.md");
            File.WriteAllText(spec, """
                # Demo/ShellTests

                ## Permissions
                - Only: `rng`

                ## Tests

                ### `RngTest() -> bool`
                """);
            File.WriteAllText(Path.Combine(dir, "ShellTests.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                [FloorplanSpec("ShellTests.cs.v.md")]
                public sealed class ShellTests(IFloorplanRandom rng)
                {
                    public bool RngTest() => rng.NextInt(0, 10) >= 0;
                }
                """);

            VerifyReport passReport = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));
            Assert.Equal(1, passReport.ExampleRowsChecked);

            string unboundSpec = Path.Combine(dir, "UnboundTests.cs.v.md");
            File.WriteAllText(unboundSpec, """
                # Demo/UnboundTests

                ## Permissions
                - Only: `pure`

                ## Tests

                ### `MissingSuite() -> bool`
                """);
            VerifyReport unboundReport = await CoreProofRunner.VerifyTargetAsync(unboundSpec, new Z3Solver());
            Assert.False(unboundReport.Passed);
            Assert.Contains(unboundReport.Issues, static i => i.Stage == "binding");

            // Test suite with contracts proved via Z3, CLR return mismatch, function filter, and unresolvable ctor
            string contractTestSpec = Path.Combine(dir, "ContractTests.cs.v.md");
            File.WriteAllText(contractTestSpec, """
                # Demo/ContractTests

                ## Permissions
                - Only: `pure`

                ## Tests

                ### `ProvedTest() -> bool`
                - Returns `result == true`

                ### `ReturnMismatch() -> bool`
                """);
            File.WriteAllText(Path.Combine(dir, "ContractTests.g.cs"), """
                using Floorplan;

                [FloorplanSpec("ContractTests.cs.v.md")]
                public static class ContractTests
                {
                    public static bool ProvedTest() => true;
                    public static void ReturnMismatch() { }
                }
                """);

            VerifyReport filteredPass = await CoreProofRunner.VerifyTargetAsync(
                contractTestSpec,
                new Z3Solver(),
                functionFilter: new HashSet<string>(StringComparer.Ordinal) { "ProvedTest" });
            Assert.True(filteredPass.Passed, string.Join("; ", filteredPass.Issues.Select(static i => i.Message)));
            Assert.Equal(1, filteredPass.ProofsProved);
            Assert.Equal(1, filteredPass.ExampleRowsChecked);

            VerifyReport mismatchReport = await CoreProofRunner.VerifyTargetAsync(contractTestSpec, new Z3Solver());
            Assert.False(mismatchReport.Passed);
            Assert.Contains(mismatchReport.Issues, static i => i.Stage == "signature" && i.Target == "ReturnMismatch");

            string badCtorSpec = Path.Combine(dir, "BadCtorTests.cs.v.md");
            File.WriteAllText(badCtorSpec, """
                # Demo/BadCtorTests

                ## Permissions
                - Only: `rng`

                ## Tests

                ### `Run() -> bool`
                """);
            File.WriteAllText(Path.Combine(dir, "BadCtorTests.g.cs"), """
                using Floorplan;

                [FloorplanSpec("BadCtorTests.cs.v.md")]
                public sealed class BadCtorTests(int requiredNumber)
                {
                    public bool Run() => requiredNumber > 0;
                }
                """);

            VerifyReport badCtorReport = await CoreProofRunner.VerifyTargetAsync(badCtorSpec, new Z3Solver());
            Assert.False(badCtorReport.Passed);
            Assert.Contains(badCtorReport.Issues, static i => i.Stage == "scenario" && i.Target == "Run");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task CalleeOverloadMatcher_HandlesGenericArrayAndNullableOverloads()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "RichOverloads.cs.v.md");
            File.WriteAllText(spec, """
                # Demo/RichOverloads

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Tag(value: Nullable<int>) -> int`

                | value | returns |
                | --- | --- |
                | null | 0 |
                | 5 | 5 |

                ### `Tag(value: System.Int64) -> int`

                | value | returns |
                | --- | --- |
                | 7 | 7 |
                """);
            File.WriteAllText(Path.Combine(dir, "RichOverloads.g.cs"), """
                using Floorplan;

                [FloorplanSpec("RichOverloads.cs.v.md")]
                public static class RichOverloads
                {
                    public static int Tag(int? value) => value ?? 0;
                    public static int Tag(long value) => (int)value;
                }
                """);

            string shellSpec = Path.Combine(dir, "GenericShellOverloads.cs.v.md");
            File.WriteAllText(shellSpec, """
                # Demo/GenericShellOverloads

                ## Permissions
                - Only: `alloc`

                ## Behavior

                ### `Tag(value: byte[]) -> int`
                - Unchecked: `overload resolution test target`

                ### `Tag(value: System.Collections.Generic.IReadOnlyList<int>) -> int`
                - Unchecked: `overload resolution test target`

                ### `Tag(value: Dictionary<string, int>) -> int`
                - Unchecked: `overload resolution test target`
                """);
            File.WriteAllText(Path.Combine(dir, "GenericShellOverloads.g.cs"), """
                using System.Collections.Generic;
                using Floorplan;

                [FloorplanSpec("GenericShellOverloads.cs.v.md")]
                public static class GenericShellOverloads
                {
                    public static int Tag(byte[] value) => value.Length;
                    public static int Tag(IReadOnlyList<int> value) => value.Count;
                    public static int Tag(Dictionary<string, int> value) => value.Count;
                }
                """);

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => i.Message)));
            Assert.Equal(3, report.ExampleRowsChecked);
            Assert.True(CalleeOverloadMatcher.TypeMatchesSpecName("Dictionary<string, int>", typeof(Dictionary<string, int>)));
            Assert.True(CalleeOverloadMatcher.TypeMatchesSpecName("byte[]", typeof(byte[])));
            Assert.True(CalleeOverloadMatcher.TypeMatchesSpecName("Nullable<int>", typeof(int?)));
            Assert.True(CalleeOverloadMatcher.TypeMatchesSpecName("global::System.Int64", typeof(long)));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"floorplan-export-core-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
