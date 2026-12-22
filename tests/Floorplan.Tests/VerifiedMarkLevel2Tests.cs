using System.Collections.Immutable;
using Floorplan.Analyzers;
using Floorplan.Spec;
using Floorplan.Tool.Verification;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tests;

public sealed class VerifiedMarkLevel2Tests
{
    private static string ConformanceRoot => Path.Combine(AppContext.BaseDirectory, "Conformance");

    [Theory]
    [InlineData("01_pure_contracts.v.md")]
    [InlineData("02_invariants_and_fuzz.v.md")]
    [InlineData("03_state_machine_and_sequence.v.md")]
    [InlineData("04_negative_test_suite.v.md")]
    [InlineData("05_interface_and_scenarios.v.md")]
    [InlineData("06_stateful_scenarios.v.md")]
    [InlineData("07_bitwise_contracts.v.md")]
    [InlineData("08_clock_and_simulate.v.md")]
    [InlineData("09_string_predicates_and_implies.v.md")]
    [InlineData("10_implements_and_imports.v.md")]
    [InlineData("11_fuzz_endpoint_counts.v.md")]
    [InlineData("12_deterministic_execution_v03.v.md")]
    [InlineData("13_core_v04_proc_stdio_cases_scenarios.v.md")]
    [InlineData("14_core_v05_unchecked_quantifiers_and_vacuity.v.md")]
    public void OfficialValidConformanceFixturesParseCleanlyInCoreAndAnalyzer(string fileName)
    {
        string path = Path.Combine(ConformanceRoot, "valid", fileName);
        string markdown = File.ReadAllText(path);

        FloorplanSpec spec = SpecParser.Parse(markdown);
        Assert.False(string.IsNullOrWhiteSpace(spec.Name));

        ImmutableArray<Diagnostic> analyzerDiagnostics = RunSpecGenerator(fileName.Replace(".v.md", ".cs.v.md", StringComparison.Ordinal), markdown);
        Assert.Empty(analyzerDiagnostics);
    }

    [Theory]
    [InlineData("01_missing_title.v.md")]
    [InlineData("02_result_param_shadow.v.md")]
    [InlineData("03_unclosed_fence.v.md")]
    [InlineData("04_behavior_and_tests_conflict.v.md")]
    [InlineData("05_unsafe_file_fixture.v.md")]
    [InlineData("06_behavior_and_interface_conflict.v.md")]
    [InlineData("07_result_constant_shadow.v.md")]
    [InlineData("08_unsafe_table_file_fixture.v.md")]
    [InlineData("09_duplicate_constant.v.md")]
    [InlineData("10_invalid_overflow_mode.v.md")]
    [InlineData("11_duplicate_overflow_mode.v.md")]
    [InlineData("12_conflicting_permissions.v.md")]
    [InlineData("13_invalid_simulate_bounds.v.md")]
    [InlineData("14_empty_simulate.v.md")]
    [InlineData("15_result_in_when_condition.v.md")]
    [InlineData("16_implements_on_interface.v.md")]
    [InlineData("17_duplicate_binding_interface.v.md")]
    [InlineData("18_unsafe_import_path.v.md")]
    [InlineData("19_removed_states_heading.v.md")]
    [InlineData("20_removed_then_in_behavior.v.md")]
    [InlineData("21_removed_permission_alias.v.md")]
    [InlineData("22_removed_overflow_alias.v.md")]
    [InlineData("23_removed_capability_alias.v.md")]
    [InlineData("24_fuzz_one_run_varying.v.md")]
    [InlineData("25_fuzz_one_run_varying_buffer.v.md")]
    [InlineData("26_simulate_let_result_shadow.v.md")]
    [InlineData("27_simulate_let_duplicate.v.md")]
    [InlineData("28_scenario_bad_http_count.v.md")]
    [InlineData("29_sequence_duplicate_participant.v.md")]
    [InlineData("30_expect_failure_invalid_stage.v.md")]
    [InlineData("31_case_mixed_returns_and_field.v.md")]
    [InlineData("32_case_after_unknown_param.v.md")]
    [InlineData("33_scenario_bad_proc_count.v.md")]
    [InlineData("34_scenario_bad_http_response_status.v.md")]
    [InlineData("35_silent_prose_export.v.md")]
    [InlineData("36_empty_unchecked_reason.v.md")]
    [InlineData("37_duplicate_unchecked.v.md")]
    [InlineData("38_unchecked_on_interface.v.md")]
    [InlineData("39_unbalanced_bool_examples.v.md")]
    [InlineData("40_invalid_permutation_arity.v.md")]
    public void OfficialInvalidConformanceFixturesFailInCoreAndAnalyzer(string fileName)
    {
        string path = Path.Combine(ConformanceRoot, "invalid", fileName);
        string markdown = File.ReadAllText(path);

        Assert.Throws<SpecParseException>(() => SpecParser.Parse(markdown));

        ImmutableArray<Diagnostic> analyzerDiagnostics = RunSpecGenerator(fileName.Replace(".v.md", ".cs.v.md", StringComparison.Ordinal), markdown);
        Assert.Contains(analyzerDiagnostics, static d => d.Id == "FP0001");
    }

    [Fact]
    public void OfficialFixturesPopulateAllLevel2AstStructures()
    {
        FloorplanSpec counter = SpecParser.Parse(File.ReadAllText(Path.Combine(ConformanceRoot, "valid", "02_invariants_and_fuzz.v.md")));
        Assert.Single(counter.Constants);
        Assert.Equal("MAX_COUNT", counter.Constants[0].Name);
        Assert.Equal("1000", counter.Constants[0].RawValue);
        Assert.Single(counter.Invariants);
        Assert.Equal("Counter", counter.Invariants[0].TypeName);
        Assert.Equal("0 <= value <= MAX_COUNT", counter.Invariants[0].Expression);
        Assert.Single(counter.Functions[0].FuzzProperties);
        Assert.Equal(25, counter.Functions[0].FuzzProperties[0].Runs);
        Assert.Equal(2, counter.Functions[0].FuzzProperties[0].Generators.Count);

        FloorplanSpec lifecycle = SpecParser.Parse(File.ReadAllText(Path.Combine(ConformanceRoot, "valid", "03_state_machine_and_sequence.v.md")));
        Assert.Single(lifecycle.StateMachines);
        Assert.Equal("step_order", lifecycle.StateMachines[0].TargetMethod);
        Assert.Equal("is_terminal", lifecycle.StateMachines[0].TerminalCheckMethod);
        Assert.Single(lifecycle.Sequences);
        Assert.Equal("happy-path fulfillment", lifecycle.Sequences[0].Label);

        FloorplanSpec negTest = SpecParser.Parse(File.ReadAllText(Path.Combine(ConformanceRoot, "valid", "04_negative_test_suite.v.md")));
        Assert.Equal(SpecDocumentKind.Tests, negTest.DocumentKind);
        Assert.NotNull(negTest.ExpectFailure);
        Assert.Equal("proof", negTest.ExpectFailure.Stage);
        Assert.Equal("can_refund", negTest.ExpectFailure.Contains);

        FloorplanSpec iface = SpecParser.Parse(File.ReadAllText(Path.Combine(ConformanceRoot, "valid", "05_interface_and_scenarios.v.md")));
        Assert.Equal(SpecDocumentKind.Interface, iface.DocumentKind);
        Assert.Single(iface.Functions);

        FloorplanSpec svc = SpecParser.Parse(File.ReadAllText(Path.Combine(ConformanceRoot, "valid", "06_stateful_scenarios.v.md")));
        Assert.Single(svc.Functions[0].Scenarios);
        Assert.Equal(8, svc.Functions[0].Scenarios[0].Steps.Count);
    }

    [Theory]
    [InlineData("01_decimal_and_fsm.cs.v.md")]
    [InlineData("02_nullable_and_bitvec.cs.v.md")]
    [InlineData("03_shell_permissions_and_auth.cs.v.md")]
    [InlineData("04_faultline_chaos_simulate.cs.v.md")]
    [InlineData("05_signal_visibility.cs.v.md")]
    public void OfficialDotnetProfileConformanceFixturesParseCleanlyInCoreAndAnalyzer(string fileName)
    {
        string path = Path.Combine(ConformanceRoot, "profiles", "dotnet", fileName);
        string markdown = File.ReadAllText(path);

        FloorplanSpec spec = SpecParser.Parse(markdown);
        Assert.False(string.IsNullOrWhiteSpace(spec.Name));

        ImmutableArray<Diagnostic> analyzerDiagnostics = RunSpecGenerator(fileName, markdown);
        Assert.Empty(analyzerDiagnostics);
    }

    [Fact]
    public void SpecParserHandlesBomThenShorthandAllowPermissionsAndCaseFences()
    {
        string markdown = "\uFEFF# Demo/Misc\n\n## Permissions\n- Allow: `alloc, io`\n\n## Behavior\n\n### `Echo(x: int) -> int`\n- Returns `result >= 0`\n\n#### Case: multi-line body\n- `input`:\n```text\nhello\nworld\n```\n- `returns`: `@file(\"fixtures/out.txt\")`\n";

        FloorplanSpec spec = SpecParser.Parse(markdown);
        Assert.Equal(["alloc", "io"], spec.Permissions);
        Assert.Equal("result >= 0", spec.Functions[0].Contracts[0].Expression);
        Assert.Single(spec.Functions[0].Cases);
        Assert.Equal("hello\nworld", spec.Functions[0].Cases[0].Bindings["input"]);
        Assert.Equal("@file(\"fixtures/out.txt\")", spec.Functions[0].Cases[0].Bindings["returns"]);
    }

    [Fact]
    public void SpecParserRejectsDuplicateSectionsConstantsAndMalformedLevel2Directives()
    {
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# Dup\n\n## Constants\n- `A = 1`\n\n## Constants\n- `B = 2`\n"));
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# DupConst\n\n## Constants\n- `A = 1`\n- `A = 2`\n"));
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# BadConst\n\n## Constants\n- `1BAD = 2`\n"));
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# BadInv\n\n## Invariants\n- `1Bad`: `x > 0`\n"));
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# BadFuzz\n\n## Behavior\n### `F(x: int) -> int`\n#### Fuzz (0 runs, `x`: int(0..=10))\n- `F(x) >= 0`\n"));
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# BadFuzzKind\n\n## Behavior\n### `F(x: int) -> int`\n#### Fuzz (5 runs, `x`: bogus(0..=10))\n- `F(x) >= 0`\n"));
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# EmptyFuzz\n\n## Behavior\n### `F(x: int) -> int`\n#### Fuzz (5 runs, `x`: int(0..=10))\n"));
    }

    [Fact]
    public async Task CoreProofRunnerProvesConstantsInvariantsAndFuzzEndToEnd()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-l2-counter-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "CounterRules.cs.v.md"), """
                # Demo/CounterRules

                ## Permissions
                - Only: `pure`

                ## Constants
                - `MAX_COUNT = 1000`

                ## Invariants
                - `Counter`: `0 <= Value <= MAX_COUNT`

                ## Limits
                - Overflow: checked

                ## Behavior

                ### `Increment(c: Counter, delta: int) -> Counter`
                - Given `0 <= delta <= 10000`
                - Returns `result.Value >= c.Value`
                - When `c.Value + delta <= MAX_COUNT`, returns `result.Value == c.Value + delta`

                | c | delta | returns |
                | --- | --- | --- |
                | Counter { Value: 10 } | 5 | Counter { Value: 15 } |
                | Counter { Value: 995 } | 20 | Counter { Value: 1000 } |

                #### Fuzz (25 runs, `v`: int(0..=1000), `d`: int(0..=50))
                - `Increment(Counter { Value: v }, d).Value >= v`
                - `Increment(Counter { Value: v }, d).Value <= MAX_COUNT`
                """);

            File.WriteAllText(Path.Combine(tempDir, "CounterRules.g.cs"), """
                using Floorplan;

                namespace Demo;

                public readonly record struct Counter(int Value);

                [FloorplanSpec("CounterRules.cs.v.md")]
                public static class CounterRules
                {
                    public static Counter Increment(Counter c, int delta)
                    {
                        int sum = c.Value + delta;
                        return new Counter(sum > 1000 ? 1000 : sum);
                    }
                }
                """);

            var solver = new Z3Solver();
            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));
            Assert.True(passReport.ProofsProved >= 3);
            Assert.Equal(2, passReport.ExampleRowsChecked);

            // Break the invariant (remove clamping): Z3 must catch the violated return invariant AND Fuzz catches > MAX_COUNT!
            File.WriteAllText(Path.Combine(tempDir, "CounterRules.g.cs"), """
                using Floorplan;

                namespace Demo;

                public readonly record struct Counter(int Value);

                [FloorplanSpec("CounterRules.cs.v.md")]
                public static class CounterRules
                {
                    public static Counter Increment(Counter c, int delta)
                    {
                        return new Counter(c.Value + delta);
                    }
                }
                """);

            VerifyReport failReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.False(failReport.Passed);
            Assert.Contains(failReport.Issues, static i => i.Stage == "proof");
            Assert.DoesNotContain(failReport.Issues, static i => i.Stage == "fuzz");

            // Verify Fuzz independently catches > MAX_COUNT with seed witness when no proof failure short-circuits it.
            File.WriteAllText(Path.Combine(tempDir, "CounterRules.cs.v.md"), """
                # Demo/CounterRules

                ## Permissions
                - Only: `pure`

                ## Constants
                - `MAX_COUNT = 1_000`

                ## Behavior

                ### `Increment(c: Counter, delta: int) -> Counter`

                #### Fuzz (15 runs, `start`: int(990..=1000), `delta`: int(1..=20))
                - `Increment(Counter(start), delta).Value <= MAX_COUNT`
                """);

            VerifyReport fuzzFailReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.False(fuzzFailReport.Passed);
            Assert.Contains(fuzzFailReport.Issues, static i => i.Stage == "fuzz" && i.Message.Contains("seed=", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CoreProofRunnerRejectsUnknownInvariantTypeAndInvalidConstant()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-l2-badinv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "BadInv.cs.v.md"), """
                # Demo/BadInv

                ## Permissions
                - Only: `pure`

                ## Invariants
                - `MissingStruct`: `x >= 0`

                ## Behavior

                ### `Identity(x: int) -> int`
                - Returns `result == x`
                """);

            File.WriteAllText(Path.Combine(tempDir, "BadInv.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("BadInv.cs.v.md")]
                public static class BadInv
                {
                    public static int Identity(int x) => x;
                }
                """);

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(tempDir, new Z3Solver());
            Assert.False(report.Passed);
            Assert.Contains(report.Issues, static i => i.Stage == "invariants" && i.Message.Contains("MissingStruct", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CoreProofRunnerVerifiesFunctionBoundStateMachineAndTerminalCheck()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-l2-fsm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "OrderFsm.cs.v.md"), """
                # Demo/OrderFsm

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Step(state: OrderState, evt: OrderEvent) -> StepOutcome`

                #### State Machine
                - Terminal check: `IsTerminal`

                ```mermaid
                stateDiagram-v2
                    [*] --> Pending
                    Pending --> Authorized : Authorize
                    Pending --> Cancelled : Cancel
                    Authorized --> Shipped : Ship
                    Shipped --> [*]
                    Cancelled --> [*]
                ```

                ### `IsTerminal(state: OrderState) -> bool`
                - Returns `result == (state == OrderState.Shipped or state == OrderState.Cancelled)`
                """);

            File.WriteAllText(Path.Combine(tempDir, "OrderFsm.g.cs"), """
                using Floorplan;

                namespace Demo;

                public enum OrderState { Pending, Authorized, Shipped, Cancelled }
                public enum OrderEvent { Authorize, Cancel, Ship }
                public readonly record struct StepOutcome(bool Accepted, OrderState Next);

                [FloorplanSpec("OrderFsm.cs.v.md")]
                public static class OrderFsm
                {
                    public static StepOutcome Step(OrderState state, OrderEvent evt) => (state, evt) switch
                    {
                        (OrderState.Pending, OrderEvent.Authorize) => new StepOutcome(true, OrderState.Authorized),
                        (OrderState.Pending, OrderEvent.Cancel) => new StepOutcome(true, OrderState.Cancelled),
                        (OrderState.Authorized, OrderEvent.Ship) => new StepOutcome(true, OrderState.Shipped),
                        _ => new StepOutcome(false, state),
                    };

                    public static bool IsTerminal(OrderState state) => state is OrderState.Shipped or OrderState.Cancelled;
                }
                """);

            var solver = new Z3Solver();
            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));
            Assert.Equal(1, passReport.StateMachinesVerified);

            // Break IsTerminal so it omits Cancelled -> Z3 catches enum-decoded counterexample!
            File.WriteAllText(Path.Combine(tempDir, "OrderFsm.g.cs"), """
                using Floorplan;

                namespace Demo;

                public enum OrderState { Pending, Authorized, Shipped, Cancelled }
                public enum OrderEvent { Authorize, Cancel, Ship }
                public readonly record struct StepOutcome(bool Accepted, OrderState Next);

                [FloorplanSpec("OrderFsm.cs.v.md")]
                public static class OrderFsm
                {
                    public static StepOutcome Step(OrderState state, OrderEvent evt) => (state, evt) switch
                    {
                        (OrderState.Pending, OrderEvent.Authorize) => new StepOutcome(true, OrderState.Authorized),
                        (OrderState.Pending, OrderEvent.Cancel) => new StepOutcome(true, OrderState.Cancelled),
                        (OrderState.Authorized, OrderEvent.Ship) => new StepOutcome(true, OrderState.Shipped),
                        _ => new StepOutcome(false, state),
                    };

                    public static bool IsTerminal(OrderState state) => state == OrderState.Shipped;
                }
                """);

            VerifyReport failReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.False(failReport.Passed);
            Assert.Contains(failReport.Issues, static i => i.Stage == "fsm" && i.Target == "IsTerminal");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AuditRegressions_RejectsUnknownInvariantFieldsAndConstantShadowing()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-l2-audit-c12-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // C1: Miscased field 'value' (actual field 'Value') must NOT vacuously prove broken Reset!
            File.WriteAllText(Path.Combine(tempDir, "Shadow.cs.v.md"), """
                # Demo/Shadow

                ## Permissions
                - Only: `pure`

                ## Constants
                - `Value = 5`
                - `x = 0`

                ## Invariants
                - `Counter`: `value >= 0`

                ## Behavior

                ### `Reset(c: Counter, value: int) -> Counter`
                - Returns `result.Value >= 0`
                """);

            File.WriteAllText(Path.Combine(tempDir, "Shadow.g.cs"), """
                using Floorplan;

                namespace Demo;

                public readonly record struct Counter(int Value);

                [FloorplanSpec("Shadow.cs.v.md")]
                public static class Shadow
                {
                    public static Counter Reset(Counter c, int value) => new Counter(-999);
                }
                """);

            VerifyReport c1Report = await CoreProofRunner.VerifyDirectoryAsync(tempDir, new Z3Solver());
            Assert.False(c1Report.Passed);
            Assert.Contains(c1Report.Issues, static i => i.Stage == "invariants" && i.Message.Contains("unknown identifier 'value'", StringComparison.Ordinal));

            // C2: Constant 'Value = 5' must NOT shadow struct field 'Value', and constant 'x = 0' must NOT shadow parameter 'x'!
            File.WriteAllText(Path.Combine(tempDir, "Shadow.cs.v.md"), """
                # Demo/Shadow

                ## Permissions
                - Only: `pure`

                ## Constants
                - `Value = 5`
                - `x = 0`
                - `LIMIT = 100`

                ## Invariants
                - `Counter`: `Value >= 0`

                ## Behavior

                ### `Make(x: int) -> Counter`
                - Given `x > 0 and x <= LIMIT`
                - Returns `result.Value >= 0`
                """);

            File.WriteAllText(Path.Combine(tempDir, "Shadow.g.cs"), """
                using Floorplan;

                namespace Demo;

                public readonly record struct Counter(int Value);

                [FloorplanSpec("Shadow.cs.v.md")]
                public static class Shadow
                {
                    public static Counter Make(int x) => new Counter(-999);
                }
                """);

            VerifyReport c2Report = await CoreProofRunner.VerifyDirectoryAsync(tempDir, new Z3Solver());
            Assert.False(c2Report.Passed);
            Assert.Contains(c2Report.Issues, static i => i.Stage == "proof");
            Assert.DoesNotContain(c2Report.Issues, static i => i.Stage == "generator");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AuditRegressions_FuzzShortCircuitPrecedenceTypesAndErrorHandling()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-l2-audit-fuzz-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "FuzzSuite.cs.v.md"), """
                # Demo/FuzzSuite

                ## Permissions
                - Only: `pure`

                ## Constants
                - `OFFSET = 1_000`
                - `NEG = -5`
                - `TAG = "ok\n"`
                - `FLAG = true`
                - `RATE = 1.50`

                ## Behavior

                ### `SafeDiv(x: int, y: int) -> int`
                - Given `y != 0 and x <= OFFSET`

                #### Fuzz (10 runs, `x`: int(-50..=50), `y`: int(-5..=5), `b`: bytes(0..=8), `s`: ascii(0..=6), `big`: long(-10..=10))
                - `y != 0 implies SafeDiv(x, y) * y + x % y == x`
                - `IsPositive(x) == x > 0`
                - `(not (not FLAG)) and (FLAG or (1 / 0 == 0)) and ((false and (1 / 0 == 0)) == false)`
                - `len(b) >= 0 and len(s) >= 0 and EchoStr(s) == len(s)`
                - `AddDec(1.25, RATE) == 2.75 and (AddDec(2.50, 0.50) - 0.50) * 2.00 / 2.00 == 2.50`
                - `FromUInt(5) == 5 and Unbox(Box(1, 2)).A == 1 and Unbox(Box { A: 3, B: 4 }).B == 4`
                - `ColorVal(Color.Green) == 1 and (-NEG) == 5 and (big + 1 - 1 == big) and TAG == "ok\n"`
                - `(-9223372036854775808 < 0) and (1 <= 2 <= 3) and (3 >= 2 > 1) and (1 != 2)`

                ### `IsPositive(x: int) -> bool`
                - Returns `result == (x > 0)`

                ### `EchoStr(s: string) -> int`
                - Unchecked: `exercised by SafeDiv fuzz suite`
                ### `AddDec(a: decimal, b: decimal) -> decimal`
                - Unchecked: `exercised by SafeDiv fuzz suite`
                ### `FromUInt(v: uint) -> uint`
                - Unchecked: `exercised by SafeDiv fuzz suite`
                ### `Unbox(box: Box) -> Box`
                - Unchecked: `exercised by SafeDiv fuzz suite`
                ### `ColorVal(c: Color) -> int`
                - Unchecked: `exercised by SafeDiv fuzz suite`
                """);

            File.WriteAllText(Path.Combine(tempDir, "FuzzSuite.g.cs"), """
                using Floorplan;

                namespace Demo;

                public enum Color { Red = 0, Green = 1 }
                public readonly record struct Box(int A, int B);

                [FloorplanSpec("FuzzSuite.cs.v.md")]
                public static class FuzzSuite
                {
                    public static int SafeDiv(int x, int y) => x / y;
                    public static bool IsPositive(int x) => x > 0;
                    public static int EchoStr(string s) => s.Length;
                    public static decimal AddDec(decimal a, decimal b) => a + b;
                    public static uint FromUInt(uint v) => v;
                    public static Box Unbox(Box box) => box;
                    public static int ColorVal(Color c) => (int)c;
                }
                """);

            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, new Z3Solver());
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));

            // Verify unhandled divide-by-zero in fuzz expression is cleanly caught as a 'fuzz' issue (never crashes CLI).
            File.WriteAllText(Path.Combine(tempDir, "FuzzSuite.cs.v.md"), """
                # Demo/FuzzSuite

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `SafeDiv(x: int, y: int) -> int`
                #### Fuzz (3 runs, `x`: int(1..=3))
                - `x / 0 == 0`

                ### `IsPositive(x: int) -> bool`
                - Unchecked: `exercised by SafeDiv fuzz suite`
                ### `EchoStr(s: string) -> int`
                - Unchecked: `exercised by SafeDiv fuzz suite`
                ### `AddDec(a: decimal, b: decimal) -> decimal`
                - Unchecked: `exercised by SafeDiv fuzz suite`
                ### `FromUInt(v: uint) -> uint`
                - Unchecked: `exercised by SafeDiv fuzz suite`
                ### `Unbox(box: Box) -> Box`
                - Unchecked: `exercised by SafeDiv fuzz suite`
                ### `ColorVal(c: Color) -> int`
                - Unchecked: `exercised by SafeDiv fuzz suite`
                """);

            VerifyReport divZeroReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, new Z3Solver());
            Assert.False(divZeroReport.Passed);
            Assert.Contains(divZeroReport.Issues, static i => i.Stage == "fuzz");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AuditRegressions_InterfaceDocsBv64MinConstantAndNestedInvariants()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-l2-audit-iface-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // H2: Contract-only ## Interface does not fail with missing [FloorplanSpec] binding.
            File.WriteAllText(Path.Combine(tempDir, "Gateway.cs.v.md"), """
                # Demo/Gateway

                ## Permissions
                - Only: `alloc`

                ## Interface

                ### `Charge(cents: int) -> bool`
                - Given `cents > 0`
                """);

            // H6 + H3: bv64 -MIN64 constant negation & nested struct invariant.
            File.WriteAllText(Path.Combine(tempDir, "BvNested.cs.v.md"), """
                # Demo/BvNested

                ## Permissions
                - Only: `pure`

                ## Constants
                - `MIN64 = -9223372036854775808`

                ## Invariants
                - `NestedBox`: `Count >= 0`

                ## Limits
                - Overflow: bv

                ## Behavior

                ### `NegMin(x: long) -> long`
                - When `x == MIN64`, returns `result == -MIN64`

                ### `Bump(b: NestedBox) -> NestedBox`
                - Given `b.Count < 100`
                """);

            File.WriteAllText(Path.Combine(tempDir, "BvNested.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("BvNested.cs.v.md")]
                public static class BvNested
                {
                    public readonly record struct NestedBox(long Count);

                    public static long NegMin(long x) => -x;

                    public static NestedBox Bump(NestedBox b) => new NestedBox(b.Count + 1);
                }
                """);

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(tempDir, new Z3Solver());
            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AuditRegressions_ParserEdgeCasesAndAtFileTableBypass()
    {
        // C2: constant named 'result' rejected
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# C\n\n## Constants\n- `result = 1`\n"));

        // M2: dangling Terminal check rejected
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# D\n\n## State Machine\n- Terminal check: `IsDone`\n"));

        // M6: missing Stage in Expect Failure rejected
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# E\n\n## Expect Failure\n- Contains: `foo`\n"));

        // H7: backtick-wrapped @file traversal in example table rejected in both parser & analyzer
        string unsafeTableSpec = "# T\n\n## Behavior\n\n### `Echo(x: string) -> string`\n| x | returns |\n| --- | --- |\n| `@file(\"../secret.txt\")` | \"ok\" |\n";
        Assert.Throws<SpecParseException>(() => SpecParser.Parse(unsafeTableSpec));
        Assert.Contains(RunSpecGenerator("T.cs.v.md", unsafeTableSpec), static d => d.Id == "FP0001");

        // M5: Case fenced block preserves indentation
        string indentedCase = "# Indent\n\n## Behavior\n\n### `Fmt(s: string) -> string`\n#### Case: indented\n- `s`:\n```text\n  line1\n    line2\n```\n";
        FloorplanSpec parsed = SpecParser.Parse(indentedCase);
        Assert.Equal("  line1\n    line2", parsed.Functions[0].Cases[0].Bindings["s"]);

        // M1: contracts after #### State Machine still parse
        string postFsm = "# PostFsm\n\n## Behavior\n\n### `Step(s: S, e: E) -> S`\n#### State Machine\n```mermaid\nstateDiagram-v2\n    [*] --> A\n    A --> B : Go\n    B --> [*]\n```\n- Given `true`\n";
        FloorplanSpec postFsmSpec = SpecParser.Parse(postFsm);
        Assert.Single(postFsmSpec.StateMachines);
        Assert.Single(postFsmSpec.Functions[0].Contracts);

        // M6: '#### Fuzzy Matching' prose heading is NOT treated as Fuzz
        string fuzzyProse = "# Prose\n\n## Behavior\n\n### `Match(x: int) -> int`\n#### Fuzzy Matching\n| x | returns |\n| --- | --- |\n| 1 | 1 |\n";
        FloorplanSpec proseSpec = SpecParser.Parse(fuzzyProse);
        Assert.Empty(proseSpec.Functions[0].FuzzProperties);
        Assert.NotNull(proseSpec.Functions[0].Examples);
    }

    private static ImmutableArray<Diagnostic> RunSpecGenerator(string fileName, string markdown)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            "ConformanceGenTest",
            syntaxTrees: [],
            references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: [new MemoryAdditionalText(fileName, markdown)]);

        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out ImmutableArray<Diagnostic> diagnostics);
        return diagnostics;
    }

    private sealed class MemoryAdditionalText(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }
}
