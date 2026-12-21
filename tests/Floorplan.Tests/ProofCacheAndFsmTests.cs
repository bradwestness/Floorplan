using System.Text.Json;
using Floorplan.Spec;
using Floorplan.Tool;
using Floorplan.Verification;

namespace Floorplan.Tests;

public sealed class ProofCacheAndFsmTests
{
    [Fact]
    public void Z3Solver_DiskProofCache_PersistsAcrossInstancesNormalizesLineEndingsAndRejectsCorruptFiles()
    {
        string cacheDir = CreateTempDir();
        try
        {
            const string lfQuery = "(set-logic ALL)\n(declare-const x Int)\n(assert (>= x 0))\n(assert (not (>= (+ x 1) 1)))\n(check-sat)\n(get-model)\n";
            const string crlfQuery = "(set-logic ALL)\r\n(declare-const x Int)\r\n(assert (>= x 0))\r\n(assert (not (>= (+ x 1) 1)))\r\n(check-sat)\r\n(get-model)\r\n";

            var warmSolver = new Z3Solver(cacheDirectory: cacheDir);
            Assert.Equal(Path.GetFullPath(cacheDir), warmSolver.CacheDirectory);

            Z3Verdict first = warmSolver.Check(lfQuery);
            Assert.Equal(Z3Status.Proved, first.Status);
            Assert.False(first.FromCache);

            string[] proofFiles = Directory.GetFiles(cacheDir, "*.proof");
            Assert.Single(proofFiles);

            // Second solver with nonexistent z3 binary proves disk cache hit without spawning Z3,
            // and CRLF input proves OS-independent hash determinism.
            var cachedOnlySolver = new Z3Solver(z3Executable: "nonexistent-z3-binary", cacheDirectory: cacheDir);
            Z3Verdict second = cachedOnlySolver.Check(crlfQuery);
            Assert.Equal(Z3Status.Proved, second.Status);
            Assert.True(second.FromCache);

            // Counterexamples are never persisted to disk
            const string invalidQuery = "(set-logic ALL)\n(declare-const x Int)\n(assert (not (> x 10)))\n(check-sat)\n(get-model)\n";
            Z3Verdict refuted = warmSolver.Check(invalidQuery);
            Assert.Equal(Z3Status.Counterexample, refuted.Status);
            Assert.Single(Directory.GetFiles(cacheDir, "*.proof"));

            // Corrupt cache file is safely ignored and overwritten on next proof
            File.WriteAllText(proofFiles[0], "corrupt-payload");
            var afterCorruptNoZ3 = new Z3Solver(z3Executable: "nonexistent-z3-binary", cacheDirectory: cacheDir);
            Assert.Equal(Z3Status.Unknown, afterCorruptNoZ3.Check(lfQuery).Status);

            // Oversized cache file (> 512 bytes) is also safely ignored
            File.WriteAllText(proofFiles[0], new string('a', 1024));
            var afterOversizeNoZ3 = new Z3Solver(z3Executable: "nonexistent-z3-binary", cacheDirectory: cacheDir);
            Assert.Equal(Z3Status.Unknown, afterOversizeNoZ3.Check(lfQuery).Status);

            // Real solver re-proves and repairs the proof file
            var repairSolver = new Z3Solver(cacheDirectory: cacheDir);
            Z3Verdict repaired = repairSolver.Check(lfQuery);
            Assert.Equal(Z3Status.Proved, repaired.Status);
            Assert.False(repaired.FromCache);

            var verifyRepaired = new Z3Solver(z3Executable: "nonexistent-z3-binary", cacheDirectory: cacheDir);
            Assert.True(verifyRepaired.Check(lfQuery).FromCache);

            // Unwritable cache path (existing file where directory expected) degrades gracefully
            string blockingFile = Path.Combine(cacheDir, "not-a-dir");
            File.WriteAllText(blockingFile, "block");
            var gracefulSolver = new Z3Solver(cacheDirectory: blockingFile);
            Z3Verdict graceful = gracefulSolver.Check(lfQuery);
            Assert.Equal(Z3Status.Proved, graceful.Status);
            Assert.False(graceful.FromCache);
        }
        finally
        {
            Directory.Delete(cacheDir, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyCommand_DiskCache_PersistsAcrossRunsAndSupportsNoCacheAndCustomCacheDir()
    {
        string tempDir = CreateTempDir();
        string customCacheDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Positive.cs.v.md"), """
                # Demo/Positive

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `IsPositive(x: int) -> bool`
                - Returns `result == (x > 0)`
                """);

            File.WriteAllText(Path.Combine(tempDir, "Positive.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("Positive.cs.v.md")]
                public static class Positive
                {
                    public static bool IsPositive(int x) => x > 0;
                }
                """);

            // 1st run populates default .floorplan-cache
            using var firstOut = new StringWriter();
            using var firstErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["verify", tempDir, "--json"], firstOut, firstErr));
            using (JsonDocument doc1 = JsonDocument.Parse(firstOut.ToString()))
            {
                Assert.Equal("verifiedmark-report/0.4", doc1.RootElement.GetProperty("schema_version").GetString());
                Assert.True(doc1.RootElement.GetProperty("passed").GetBoolean());
                Assert.Equal("ok", doc1.RootElement.GetProperty("stage").GetString());
                JsonElement summary1 = doc1.RootElement.GetProperty("summary");
                Assert.Equal(1, summary1.GetProperty("proofs_proved").GetInt32());
                Assert.Equal(0, summary1.GetProperty("proofs_cached").GetInt32());
            }

            Assert.True(Directory.Exists(Path.Combine(tempDir, ".floorplan-cache")));

            // 2nd run serves from default .floorplan-cache
            using var secondOut = new StringWriter();
            using var secondErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["verify", tempDir], secondOut, secondErr));
            Assert.Contains("(1 cached)", secondOut.ToString(), StringComparison.Ordinal);

            // --no-cache bypasses disk cache
            using var noCacheOut = new StringWriter();
            using var noCacheErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["verify", tempDir, "--no-cache", "--json"], noCacheOut, noCacheErr));
            using (JsonDocument docNoCache = JsonDocument.Parse(noCacheOut.ToString()))
            {
                Assert.Equal(0, docNoCache.RootElement.GetProperty("summary").GetProperty("proofs_cached").GetInt32());
            }

            // --cache-dir uses custom directory
            using var customOut1 = new StringWriter();
            using var customErr1 = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["verify", tempDir, "--cache-dir", customCacheDir, "--json"], customOut1, customErr1));
            Assert.Single(Directory.GetFiles(customCacheDir, "*.proof"));

            using var customOut2 = new StringWriter();
            using var customErr2 = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["verify", tempDir, "--cache-dir", customCacheDir, "--json"], customOut2, customErr2));
            using (JsonDocument docCustom2 = JsonDocument.Parse(customOut2.ToString()))
            {
                Assert.Equal(1, docCustom2.RootElement.GetProperty("summary").GetProperty("proofs_cached").GetInt32());
            }

            // Missing --cache-dir argument returns usage exit code 2
            using var badOut = new StringWriter();
            using var badErr = new StringWriter();
            Assert.Equal(2, await Program.RunAsync(["verify", tempDir, "--cache-dir"], badOut, badErr));
            Assert.Contains("--cache-dir", badErr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
            Directory.Delete(customCacheDir, recursive: true);
        }
    }

    [Fact]
    public void SpecParser_ParsesMermaidStateDiagramV2AndIgnoresOtherCodeFences()
    {
        const string markdown = """
            # Orders/OrderLifecycle

            Order state machine.

            ## Permissions
            - Only: `pure`

            ## State Machine
            ```csharp
            // # Not a top-level heading
            ```

            - Note: lifecycle overview
            - Verify: `Transition`

            ```mermaid
            %% Leading comment
            stateDiagram-v2
                direction LR
                state "Draft Order" as Draft
                [*] --> Draft
                Draft --> Submitted : Submit
                Submitted --> Paid : Pay
                Submitted --> Cancelled : Cancel
                Paid --> [*]
                Cancelled --> [*]
            ```

            ```mermaid
            flowchart TD
                A --> B
            ```
            """;

        FloorplanSpec spec = SpecParser.Parse(markdown);
        Assert.Equal("Orders/OrderLifecycle", spec.Name);
        Assert.Single(spec.StateMachines);

        SpecStateMachine fsm = spec.StateMachines[0];
        Assert.Equal("Transition", fsm.TargetMethod);
        Assert.Equal(["Draft", "Submitted", "Paid", "Cancelled"], fsm.States);
        Assert.Equal(["Draft"], fsm.InitialStates);
        Assert.Equal(["Paid", "Cancelled"], fsm.TerminalStates);
        Assert.Equal(3, fsm.Transitions.Count);
        Assert.Equal(new SpecStateTransition("Draft", "Submitted", "Submit", fsm.Transitions[0].LineNumber), fsm.Transitions[0]);
    }

    [Theory]
    [InlineData("# Bad\n## State Machine\n```mermaid\nstateDiagram-v2\n    A --> B\n")]
    [InlineData("# Bad\n## State Machine\n```mermaid\nstateDiagram-v2\n    A -> B\n```\n")]
    [InlineData("# Bad\n## State Machine\n```mermaid\nstateDiagram-v2\n    A --> B --> C\n```\n")]
    [InlineData("# Bad\n## State Machine\n```mermaid\nstateDiagram-v2\n    A --> B :\n```\n")]
    [InlineData("# Bad\n## State Machine\n```mermaid\nstateDiagram-v2\n    [*] --> [*]\n```\n")]
    [InlineData("# Bad\n## State Machine\n```mermaid\nstateDiagram-v2\n    1Bad --> Good\n```\n")]
    [InlineData("# Bad\n## State Machine\n```mermaid\nstateDiagram-v2\n```\n")]
    [InlineData("# Bad\n## State Machine\n```mermaid\nstateDiagram-v2\n    not a valid line\n```\n")]
    [InlineData("# Bad\n## State Machine\n```mermaid\nstateDiagram-v2\n    state broken\n```\n")]
    [InlineData("# Bad\n## State Machine\n```mermaid\nstateDiagram-v2\n    state \"Label\" as 123Bad\n```\n")]
    [InlineData("# Bad\n## State Machine\n- Verify: `123Bad`\n")]
    public void SpecParser_InvalidMermaidStateDiagram_ThrowsSpecParseException(string markdown)
    {
        SpecParseException ex = Assert.Throws<SpecParseException>(() => SpecParser.Parse(markdown));
        Assert.True(ex.LineNumber >= 1);
    }

    [Fact]
    public async Task VerifyCommand_ExhaustivelyVerifiesAllFourFsmMethodPatternsAndCyclicMachine()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "OrderTypes.cs"), """
                namespace Orders;

                public enum OrderState
                {
                    Draft = 0,
                    Submitted = 1,
                    Paid = 2,
                    Refunded = 3,
                    Cancelled = 4,
                }

                public enum OrderEvent
                {
                    Submit = 0,
                    Pay = 1,
                    Cancel = 2,
                    Refund = 3,
                }

                public readonly record struct TransitionOutcome(bool Accepted, OrderState NextState);

                public enum LightColor
                {
                    Green = 0,
                    Yellow = 1,
                    Red = 2,
                }
                """);

            File.WriteAllText(Path.Combine(tempDir, "OrderLifecycle.cs.v.md"), """
                # Orders/OrderLifecycle

                ## Permissions
                - Only: `pure`

                ## State Machine

                ```mermaid
                stateDiagram-v2
                    [*] --> Draft
                    Draft --> Submitted : Submit
                    Submitted --> Paid : OrderEvent.Pay
                    Submitted --> Cancelled : Cancel
                    Paid --> Refunded : Refund
                    Paid --> [*]
                    Refunded --> [*]
                    Cancelled --> [*]
                ```

                ## Behavior

                ### `CanTransition(from: OrderState, to: OrderState) -> bool`

                ### `CanApply(state: OrderState, ev: OrderEvent) -> bool`

                ### `Transition(state: OrderState, ev: OrderEvent) -> OrderState`

                ### `TryTransition(state: OrderState, ev: OrderEvent) -> TransitionOutcome`

                ### `IsTerminalOutcome(outcome: TransitionOutcome) -> bool`
                - Returns `result == (outcome.Accepted and (outcome.NextState == OrderState.Refunded or outcome.NextState == OrderState.Cancelled))`
                """);

            File.WriteAllText(Path.Combine(tempDir, "OrderLifecycle.g.cs"), """
                using Floorplan;

                namespace Orders;

                [FloorplanSpec("OrderLifecycle.cs.v.md")]
                public static class OrderLifecycle
                {
                    public static bool CanTransition(OrderState from, OrderState to) => (from, to) switch
                    {
                        (OrderState.Draft, OrderState.Submitted) => true,
                        (OrderState.Submitted, OrderState.Paid or OrderState.Cancelled) => true,
                        (OrderState.Paid, OrderState.Refunded) => true,
                        _ => false,
                    };

                    public static bool CanApply(OrderState state, OrderEvent ev) => (state, ev) switch
                    {
                        (OrderState.Draft, OrderEvent.Submit) => true,
                        (OrderState.Submitted, OrderEvent.Pay or OrderEvent.Cancel) => true,
                        (OrderState.Paid, OrderEvent.Refund) => true,
                        _ => false,
                    };

                    public static OrderState Transition(OrderState state, OrderEvent ev) => (state, ev) switch
                    {
                        (OrderState.Draft, OrderEvent.Submit) => OrderState.Submitted,
                        (OrderState.Submitted, OrderEvent.Pay) => OrderState.Paid,
                        (OrderState.Submitted, OrderEvent.Cancel) => OrderState.Cancelled,
                        (OrderState.Paid, OrderEvent.Refund) => OrderState.Refunded,
                        _ => state,
                    };

                    public static TransitionOutcome TryTransition(OrderState state, OrderEvent ev) => (state, ev) switch
                    {
                        (OrderState.Draft, OrderEvent.Submit) => new TransitionOutcome(true, OrderState.Submitted),
                        (OrderState.Submitted, OrderEvent.Pay) => new TransitionOutcome(true, OrderState.Paid),
                        (OrderState.Submitted, OrderEvent.Cancel) => new TransitionOutcome(true, OrderState.Cancelled),
                        (OrderState.Paid, OrderEvent.Refund) => new TransitionOutcome(true, OrderState.Refunded),
                        _ => new TransitionOutcome(false, state),
                    };

                    public static bool IsTerminalOutcome(TransitionOutcome outcome) => outcome switch
                    {
                        { Accepted: true, NextState: OrderState.Refunded or OrderState.Cancelled } => true,
                        _ => false,
                    };
                }
                """);

            // Cyclic state machine (no [*] terminal) with explicit `- Verify:` directive
            File.WriteAllText(Path.Combine(tempDir, "TrafficLight.cs.v.md"), """
                # Signals/TrafficLight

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
                """);

            File.WriteAllText(Path.Combine(tempDir, "TrafficLight.g.cs"), """
                using Floorplan;
                using Orders;

                namespace Signals;

                [FloorplanSpec("TrafficLight.cs.v.md")]
                public static class TrafficLight
                {
                    public static bool CanAdvance(LightColor from, LightColor to) => (from, to) switch
                    {
                        (LightColor.Green, LightColor.Yellow) => true,
                        (LightColor.Yellow, LightColor.Red) => true,
                        (LightColor.Red, LightColor.Green) => true,
                        _ => false,
                    };
                }
                """);

            // Check command reports state machine count
            using var checkOut = new StringWriter();
            using var checkErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["check", tempDir], checkOut, checkErr));
            Assert.Contains("1 state machine(s)", checkOut.ToString(), StringComparison.Ordinal);

            // Verify exhaustively proves all 4 OrderLifecycle FSM methods + TrafficLight + struct property pattern
            using var verifyOut = new StringWriter();
            using var verifyErr = new StringWriter();
            int exitCode = await Program.RunAsync(["verify", tempDir], verifyOut, verifyErr);
            Assert.Equal(string.Empty, verifyErr.ToString());
            Assert.Equal(0, exitCode);
            Assert.Contains("2 state machine(s) verified", verifyOut.ToString(), StringComparison.Ordinal);

            // Second run hits disk cache for all FSM and contract proofs
            using var cachedOut = new StringWriter();
            using var cachedErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["verify", tempDir, "--json"], cachedOut, cachedErr));
            using JsonDocument doc = JsonDocument.Parse(cachedOut.ToString());
            JsonElement summary = doc.RootElement.GetProperty("summary");
            int proved = summary.GetProperty("proofs_proved").GetInt32();
            int cached = summary.GetProperty("proofs_cached").GetInt32();
            Assert.True(proved >= 10);
            Assert.Equal(proved, cached);
            Assert.Equal(2, summary.GetProperty("state_machines_verified").GetInt32());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyCommand_DetectsFsmCounterexamplesWithDecodedEnumNames()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "BuggyFsm.cs.v.md"), """
                # Orders/BuggyFsm

                ## State Machine

                ```mermaid
                stateDiagram-v2
                    [*] --> Draft
                    Draft --> Submitted : Submit
                    Submitted --> Paid : Pay
                    Paid --> [*]
                ```
                """);

            File.WriteAllText(Path.Combine(tempDir, "BuggyFsm.g.cs"), """
                using Floorplan;

                namespace Orders;

                public enum BuggyState { Draft, Submitted, Paid }

                public enum BuggyEvent { Submit, Pay }

                public readonly record struct BuggyOutcome(bool Accepted, BuggyState NextState);

                [FloorplanSpec("BuggyFsm.cs.v.md")]
                public static class BuggyFsm
                {
                    // Soundness bug: allows skipping Submitted (Draft -> Paid)
                    // Completeness bug: rejects Draft -> Submitted
                    public static bool CanTransition(BuggyState from, BuggyState to) => (from, to) switch
                    {
                        (BuggyState.Draft, BuggyState.Paid) => true,
                        (BuggyState.Submitted, BuggyState.Paid) => true,
                        _ => false,
                    };

                    // Target mismatch + confinement bug: Draft+Pay jumps to Paid; Draft+Submit stays Draft
                    public static BuggyState Transition(BuggyState state, BuggyEvent ev) => (state, ev) switch
                    {
                        (BuggyState.Draft, BuggyEvent.Pay) => BuggyState.Paid,
                        (BuggyState.Submitted, BuggyEvent.Pay) => BuggyState.Paid,
                        _ => state,
                    };

                    // Outcome bug: returns Accepted=false on valid Submit
                    public static BuggyOutcome TryTransition(BuggyState state, BuggyEvent ev) => (state, ev) switch
                    {
                        (BuggyState.Submitted, BuggyEvent.Pay) => new BuggyOutcome(true, BuggyState.Paid),
                        _ => new BuggyOutcome(false, state),
                    };
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["verify", tempDir, "--no-cache"], stdout, stderr));

            string err = stderr.ToString();
            Assert.Contains("FSM completeness", err, StringComparison.Ordinal);
            Assert.Contains("FSM soundness", err, StringComparison.Ordinal);
            Assert.Contains("FSM transition target", err, StringComparison.Ordinal);
            Assert.Contains("FSM invalid-transition confinement", err, StringComparison.Ordinal);
            Assert.Contains("FSM transition outcome", err, StringComparison.Ordinal);
            Assert.Contains("BuggyState.Draft", err, StringComparison.Ordinal);
            Assert.Contains("BuggyEvent.Pay", err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyCommand_DetectsStructuralGraphBugsAndEnumBindingMismatches()
    {
        string tempDir = CreateTempDir();
        try
        {
            // 1) Structural bugs: nondeterminism, unreachable state, dead-end state, trap cycle (and unbound spec)
            File.WriteAllText(Path.Combine(tempDir, "BrokenGraph.cs.v.md"), """
                # Graph/BrokenGraph

                ## State Machine

                ```mermaid
                stateDiagram-v2
                    [*] --> Start
                    Start --> Done : Go
                    Start --> DeadEnd : Go
                    Start --> TrapA : Loop
                    TrapA --> TrapB : Step
                    TrapB --> TrapA : Step
                    Orphan --> Done : Jump
                    Done --> [*]
                ```
                """);

            // 2) Enum & binding mismatches: missing enum member, extra enum member, duplicate values, unlabeled edge, unknown event
            File.WriteAllText(Path.Combine(tempDir, "EnumMismatch.cs.v.md"), """
                # Graph/EnumMismatch

                ## State Machine
                - Verify: `BadTransition`

                ```mermaid
                stateDiagram-v2
                    [*] --> Alpha
                    Alpha --> Beta : UnknownEv
                    Beta --> [*]
                ```
                """);

            File.WriteAllText(Path.Combine(tempDir, "EnumMismatch.g.cs"), """
                using Floorplan;

                namespace Graph;

                public enum MismatchedState { Alpha = 0, ExtraState = 1 }

                public enum MismatchedEvent { RealEv = 0 }

                [FloorplanSpec("EnumMismatch.cs.v.md")]
                public static class EnumMismatch
                {
                    public static MismatchedState BadTransition(MismatchedState s, MismatchedEvent e) => s;
                }
                """);

            File.WriteAllText(Path.Combine(tempDir, "BindingIssues.cs.v.md"), """
                # Graph/BindingIssues

                ## State Machine
                - Verify: `MissingMethod`

                ```mermaid
                stateDiagram-v2
                    [*] --> Ready
                    Ready --> [*]
                ```

                ## State Machine

                ```mermaid
                stateDiagram-v2
                    [*] --> Ready
                    Ready --> Ready
                ```
                """);

            File.WriteAllText(Path.Combine(tempDir, "BindingIssues.g.cs"), """
                using Floorplan;

                namespace Graph;

                public enum DupEnum { Ready = 0, ReadyAlias = 0 }

                public enum SingleEv { Tick = 0 }

                [FloorplanSpec("BindingIssues.cs.v.md")]
                public static class BindingIssues
                {
                    public static int NotAnFsm(int x) => x;

                    public static DupEnum Apply(DupEnum s, SingleEv e) => s;
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["verify", tempDir, "--no-cache"], stdout, stderr));

            string err = stderr.ToString();
            Assert.Contains("Nondeterministic transition", err, StringComparison.Ordinal);
            Assert.Contains("Unreachable state 'Orphan'", err, StringComparison.Ordinal);
            Assert.Contains("Dead-end state 'DeadEnd'", err, StringComparison.Ordinal);
            Assert.Contains("Trap state 'TrapA'", err, StringComparison.Ordinal);
            Assert.Contains("missing from enum 'MismatchedState'", err, StringComparison.Ordinal);
            Assert.Contains("'MismatchedState.ExtraState' is not declared", err, StringComparison.Ordinal);
            Assert.Contains("was not found on 'BindingIssues'", err, StringComparison.Ordinal);
            Assert.Contains("duplicate numeric value 0", err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyCommand_DetectsEventLabelErrorsAndMissingOrUnsupportedFsmMethods()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "EventErrors.cs.v.md"), """
                # Graph/EventErrors

                ## State Machine
                - Verify: `Apply`

                ```mermaid
                stateDiagram-v2
                    [*] --> Open
                    Open --> Closed
                    Closed --> Open : MissingEv
                    Closed --> [*]
                ```
                """);

            File.WriteAllText(Path.Combine(tempDir, "EventErrors.g.cs"), """
                using Floorplan;

                namespace Graph;

                public enum DoorState { Open, Closed }

                public enum DoorEvent { Close }

                [FloorplanSpec("EventErrors.cs.v.md")]
                public static class EventErrors
                {
                    public static DoorState Apply(DoorState s, DoorEvent e) => s;
                }
                """);

            File.WriteAllText(Path.Combine(tempDir, "BadSig.cs.v.md"), """
                # Graph/BadSig

                ## State Machine
                - Verify: `WrongSig`

                ```mermaid
                stateDiagram-v2
                    [*] --> Idle
                    Idle --> [*]
                ```

                ## State Machine

                ```mermaid
                stateDiagram-v2
                    [*] --> Idle
                    Idle --> [*]
                ```
                """);

            File.WriteAllText(Path.Combine(tempDir, "BadSig.g.cs"), """
                using Floorplan;

                namespace Graph;

                [FloorplanSpec("BadSig.cs.v.md")]
                public static class BadSig
                {
                    public static int WrongSig(int a, int b) => a + b;
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["verify", tempDir, "--no-cache"], stdout, stderr));

            string err = stderr.ToString();
            Assert.Contains("missing an event label", err, StringComparison.Ordinal);
            Assert.Contains("does not match any member of enum 'DoorEvent'", err, StringComparison.Ordinal);
            Assert.Contains("does not have a supported FSM signature", err, StringComparison.Ordinal);
            Assert.Contains("No matching FSM verification method found", err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"floorplan-fsm-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
