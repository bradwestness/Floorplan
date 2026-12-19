using Floorplan.Spec;
using Floorplan.Tool;
using Floorplan.Verification;

namespace Floorplan.Tests;

public sealed class VerificationSoundnessRegressionTests
{
    [Fact]
    public async Task PatternLowerer_RefutesNonExhaustiveAndGuardedSwitchesAndProvesExhaustiveOnes()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "SwitchSoundness.cs.v.md"), """
                # Demo/SwitchSoundness

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `NonExhaustive(x: int) -> bool`
                - Returns `result == (x > 0)`

                ### `GuardedFinal(x: int) -> bool`
                - Returns `result == (x > 0)`

                ### `SingleArm(x: int) -> bool`
                - Returns `result == true`

                ### `ExhaustiveRelational(x: int) -> int`
                - When `x > 0`, returns `result == 1`
                - When `x <= 0`, returns `result == -1`
                """);

            File.WriteAllText(Path.Combine(tempDir, "SwitchSoundness.g.cs"), """
                #pragma warning disable CS8509
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("SwitchSoundness.cs.v.md")]
                public static class SwitchSoundness
                {
                    public static bool NonExhaustive(int x) => x switch
                    {
                        > 0 => true,
                        < 0 => false,
                    };

                    public static bool GuardedFinal(int x) => x switch
                    {
                        > 0 => true,
                        _ when x < 0 => false,
                    };

                    public static bool SingleArm(int x) => x switch
                    {
                        42 => true,
                    };

                    public static int ExhaustiveRelational(int x) => x switch
                    {
                        > 0 => 1,
                        <= 0 => -1,
                    };
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["verify", tempDir, "--no-cache"], stdout, stderr));

            string err = stderr.ToString();
            Assert.Contains("SwitchSoundness.cs.v.md :: NonExhaustive", err, StringComparison.Ordinal);
            Assert.Contains("SwitchSoundness.cs.v.md :: GuardedFinal", err, StringComparison.Ordinal);
            Assert.Contains("SwitchSoundness.cs.v.md :: SingleArm", err, StringComparison.Ordinal);
            Assert.Contains("switch expression exhaustiveness", err, StringComparison.Ordinal);
            Assert.DoesNotContain("ExhaustiveRelational", err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PatternLowerer_ExhaustiveEnumSwitchWithoutWildcard_ProvesInFsmVerifier()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Toggle.cs.v.md"), """
                # Demo/Toggle

                ## State Machine
                - Verify: `Transition`

                ```mermaid
                stateDiagram-v2
                    [*] --> Off
                    Off --> On : Flip
                    On --> Off : Flip
                ```
                """);

            File.WriteAllText(Path.Combine(tempDir, "Toggle.g.cs"), """
                #pragma warning disable CS8509
                using Floorplan;

                namespace Demo;

                public enum ToggleState { Off, On }

                public enum ToggleEvent { Flip }

                [FloorplanSpec("Toggle.cs.v.md")]
                public static class Toggle
                {
                    public static ToggleState Transition(ToggleState state, ToggleEvent ev) => (state, ev) switch
                    {
                        (ToggleState.Off, ToggleEvent.Flip) => ToggleState.On,
                        (ToggleState.On, ToggleEvent.Flip) => ToggleState.Off,
                    };
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode = await Program.RunAsync(["verify", tempDir, "--no-cache"], stdout, stderr);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.Equal(0, exitCode);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PatternLowerer_RejectsExtendedPropertyCustomDeconstructNullTestAndDesignation()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "RecursiveSoundness.cs.v.md"), """
                # Demo/RecursiveSoundness

                ## Behavior

                ### `ExtendedProp(p: Packet) -> bool`
                - Returns `result == (p.Length < 10)`

                ### `CustomDeconstruct(p: SwappedPair) -> bool`
                - Returns `result == (p.First == 1 and p.Second == 2)`

                ### `WithDesignation(p: Pair) -> int`
                - Returns `result >= 0`

                ### `RefNullTest(s: string) -> bool`
                - Returns `result == true`

                ### `SynthesizedRecordPositional(p: Pair) -> bool`
                - Returns `result == (p.First == 1 and p.Second == 2)`

                ### `NamedTupleProperty(a: int, b: int) -> bool`
                - Returns `result == (a == 1)`
                """);

            File.WriteAllText(Path.Combine(tempDir, "RecursiveSoundness.g.cs"), """
                using Floorplan;

                namespace Demo;

                public readonly record struct Packet(int Length, string Payload);

                public readonly record struct Pair(int First, int Second);

                public readonly struct SwappedPair
                {
                    public SwappedPair(int first, int second)
                    {
                        First = first;
                        Second = second;
                    }

                    public int First { get; }

                    public int Second { get; }

                    public void Deconstruct(out int second, out int first)
                    {
                        second = Second;
                        first = First;
                    }
                }

                [FloorplanSpec("RecursiveSoundness.cs.v.md")]
                public static class RecursiveSoundness
                {
                    public static bool ExtendedProp(Packet p) => p is { Payload.Length: < 10 };

                    public static bool CustomDeconstruct(SwappedPair p) => p is (1, 2);

                    public static int WithDesignation(Pair p) => p switch
                    {
                        { First: > 0 } designated => designated.First,
                        _ => 0,
                    };

                    public static bool RefNullTest(string s) => s is { };

                    public static bool SynthesizedRecordPositional(Pair p) => p is (1, 2);

                    public static bool NamedTupleProperty(int a, int b)
                    {
                        (int First, int Second) tuple = (a, b);
                        return tuple is { First: 1 };
                    }
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["verify", tempDir, "--no-cache"], stdout, stderr));

            string err = stderr.ToString();
            Assert.Contains("RecursiveSoundness.cs.v.md :: ExtendedProp", err, StringComparison.Ordinal);
            Assert.Contains("RecursiveSoundness.cs.v.md :: CustomDeconstruct", err, StringComparison.Ordinal);
            Assert.Contains("RecursiveSoundness.cs.v.md :: WithDesignation", err, StringComparison.Ordinal);
            Assert.Contains("RecursiveSoundness.cs.v.md :: RefNullTest", err, StringComparison.Ordinal);
            Assert.DoesNotContain("SynthesizedRecordPositional", err, StringComparison.Ordinal);
            Assert.DoesNotContain("NamedTupleProperty", err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task FsmVerifier_DetectsMixedQualifiedUnqualifiedNondeterminismAndUlongEnums()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "MixedLabels.cs.v.md"), """
                # Demo/MixedLabels

                ## State Machine
                - Verify: `Transition`

                ```mermaid
                stateDiagram-v2
                    [*] --> Draft
                    Draft --> Submitted : Pay
                    Draft --> Paid : MixedEvent.Pay
                    Submitted --> [*]
                    Paid --> [*]
                ```
                """);

            File.WriteAllText(Path.Combine(tempDir, "MixedLabels.g.cs"), """
                using Floorplan;

                namespace Demo;

                public enum MixedState { Draft, Submitted, Paid }

                public enum MixedEvent { Pay }

                [FloorplanSpec("MixedLabels.cs.v.md")]
                public static class MixedLabels
                {
                    public static MixedState Transition(MixedState s, MixedEvent e) => (s, e) switch
                    {
                        (MixedState.Draft, MixedEvent.Pay) => MixedState.Submitted,
                        _ => s,
                    };
                }
                """);

            File.WriteAllText(Path.Combine(tempDir, "WideEnum.cs.v.md"), """
                # Demo/WideEnum

                ## State Machine
                - Verify: `CanStep`

                ```mermaid
                stateDiagram-v2
                    [*] --> Idle
                    Idle --> Max
                    Max --> [*]
                ```
                """);

            File.WriteAllText(Path.Combine(tempDir, "WideEnum.g.cs"), """
                using Floorplan;

                namespace Demo;

                public enum WideState : ulong
                {
                    Idle = 0,
                    Max = ulong.MaxValue,
                }

                [FloorplanSpec("WideEnum.cs.v.md")]
                public static class WideEnum
                {
                    public static bool CanStep(WideState from, WideState to) => from == WideState.Idle && to == WideState.Max;
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["verify", tempDir, "--no-cache"], stdout, stderr));

            string err = stderr.ToString();
            Assert.Contains("Nondeterministic transition from 'Draft' on event 'MixedEvent.Pay'", err, StringComparison.Ordinal);
            Assert.Contains("Enum 'WideState' uses unsupported underlying type 'ulong'", err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task FsmBindingResolver_HandlesOverloadsPrivateHelpersAndUnsupportedModifiers()
    {
        string tempDir = CreateTempDir();
        try
        {
            // 1) Auto-discovery ignores private static helper matching (TState, TState) -> bool
            //    and explicit - Verify: skips 1-arg helper overload to verify the 2-arg FSM overload.
            File.WriteAllText(Path.Combine(tempDir, "OverloadsPass.cs.v.md"), """
                # Demo/OverloadsPass

                ## State Machine
                - Verify: `Step`

                ```mermaid
                stateDiagram-v2
                    [*] --> Start
                    Start --> Done : Go
                    Done --> [*]
                ```

                ## Behavior

                ### `Step(s: OvState) -> OvState`

                ### `Step(s: OvState, e: OvEvent) -> OvState`

                ```mermaid
                stateDiagram-v2
                    [*] --> Start
                    Start --> Done : Go
                    Done --> [*]
                ```
                """);

            File.WriteAllText(Path.Combine(tempDir, "OverloadsPass.g.cs"), """
                using Floorplan;

                namespace Demo;

                public enum OvState { Start, Done }

                public enum OvEvent { Go }

                [FloorplanSpec("OverloadsPass.cs.v.md")]
                public static class OverloadsPass
                {
                    private static bool IsSame(OvState a, OvState b) => a == b;

                    public static OvState Step(OvState s) => s;

                    public static OvState Step(OvState s, OvEvent e) => (s, e) switch
                    {
                        (OvState.Start, OvEvent.Go) => OvState.Done,
                        _ => s,
                    };
                }
                """);

            using var passOut = new StringWriter();
            using var passErr = new StringWriter();
            int passExit = await Program.RunAsync(["verify", tempDir, "--no-cache"], passOut, passErr);
            Assert.Equal(string.Empty, passErr.ToString());
            Assert.Equal(0, passExit);

            // 2) Explicit - Verify: checks ALL matching FSM overloads (catching bug in second overload)
            //    and rejects ref-parameter methods.
            File.WriteAllText(Path.Combine(tempDir, "OverloadsFail.cs.v.md"), """
                # Demo/OverloadsFail

                ## State Machine
                - Verify: `Check`

                ```mermaid
                stateDiagram-v2
                    [*] --> Start
                    Start --> Done : Go
                    Done --> [*]
                ```

                - Verify: `RefCheck`

                ```mermaid
                stateDiagram-v2
                    [*] --> Start
                    Start --> Done : Go
                    Done --> [*]
                ```
                """);

            File.WriteAllText(Path.Combine(tempDir, "OverloadsFail.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("OverloadsFail.cs.v.md")]
                public static class OverloadsFail
                {
                    public static bool Check(OvState from, OvState to) => from == OvState.Start && to == OvState.Done;

                    // Buggy second overload: always returns false
                    public static bool Check(OvState state, OvEvent ev) => false;

                    public static bool RefCheck(ref OvState from, OvState to) => from == OvState.Start && to == OvState.Done;
                }
                """);

            using var failOut = new StringWriter();
            using var failErr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["verify", tempDir, "--no-cache"], failOut, failErr));

            string err = failErr.ToString();
            Assert.Contains("OverloadsFail.cs.v.md :: Check", err, StringComparison.Ordinal);
            Assert.Contains("FSM completeness", err, StringComparison.Ordinal);
            Assert.Contains("Method 'RefCheck' does not have a supported FSM signature", err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void MermaidStateDiagramParser_SupportsStateNamedStateAndRejectsUnquotedAlias()
    {
        const string markdown = """
            # Demo/StateKeyword

            ## State Machine

            ```mermaid
            stateDiagram-v2
                state "Label with --> inside" as S1
                [*] --> state
                state --> S1 : Complete
                state --> Done : mark as complete
                S1 --> Done : Finish
                Done --> [*]
            ```
            """;

        FloorplanSpec spec = SpecParser.Parse(markdown);
        Assert.Single(spec.StateMachines);
        SpecStateMachine fsm = spec.StateMachines[0];

        Assert.Contains("state", fsm.States);
        Assert.Contains("S1", fsm.States);
        Assert.Contains("Done", fsm.States);
        Assert.Equal(3, fsm.Transitions.Count);
        Assert.Equal("state", fsm.Transitions[0].From);
        Assert.Equal("S1", fsm.Transitions[0].To);
        Assert.Equal("Complete", fsm.Transitions[0].Label);
        Assert.Equal("state", fsm.Transitions[1].From);
        Assert.Equal("Done", fsm.Transitions[1].To);
        Assert.Equal("mark as complete", fsm.Transitions[1].Label);

        const string unquotedAlias = """
            # Bad

            ## State Machine

            ```mermaid
            stateDiagram-v2
                state Unquoted as S1
            ```
            """;
        Assert.Throws<SpecParseException>(() => SpecParser.Parse(unquotedAlias));
    }

    [Fact]
    public void SpecParser_HandlesFourBacktickFencesAndRejectsDanglingOrDuplicateVerifyDirectives()
    {
        const string fourTickSpec = """
            # Demo/FourTicks

            ## State Machine

            ````markdown
            ```csharp
            # FakeName
            ```
            ````

            - Verify: `Transition`

            ````mermaid
            stateDiagram-v2
                [*] --> Idle
                Idle --> Done : Finish
                Done --> [*]
            ````
            """;

        FloorplanSpec spec = SpecParser.Parse(fourTickSpec);
        Assert.Equal("Demo/FourTicks", spec.Name);
        Assert.Single(spec.StateMachines);
        Assert.Equal("Transition", spec.StateMachines[0].TargetMethod);
        Assert.Equal(["Idle", "Done"], spec.StateMachines[0].States);

        string[] invalidVerifySpecs =
        [
            "# Bad\n## State Machine\n- Verify: `A`\n- Verify: `B`\n```mermaid\nstateDiagram-v2\n    [*] --> Idle\n```\n",
            "# Bad\n## State Machine\n- Verify: `A`\n## Behavior\n",
            "# Bad\n## State Machine\n- Verify: `A`\n",
            "# Bad\n## State Machine\n- Verify: `A`\n```mermaid\nstateDiagram\n    [*] --> Idle\n```\n",
        ];

        foreach (string invalid in invalidVerifySpecs)
        {
            Assert.Throws<SpecParseException>(() => SpecParser.Parse(invalid));
        }
    }

    [Fact]
    public async Task VerifyCommand_CacheDirBeforeAnotherFlag_ReturnsUsageErrorWithoutCreatingDirectory()
    {
        string tempDir = CreateTempDir();
        string originalCwd = Environment.CurrentDirectory;
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode = await Program.RunAsync(["verify", tempDir, "--cache-dir", "--json"], stdout, stderr);

            Assert.Equal(2, exitCode);
            Assert.Contains("Option '--cache-dir' requires a directory path.", stderr.ToString(), StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(originalCwd, "--json")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Z3Solver_LargeStderrDoesNotDeadlockAndHungProcessTimesOut()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string tempDir = CreateTempDir();
        try
        {
            // 1) Fake solver writing > 128 KB to stderr before writing "unsat" to stdout.
            //    Previously deadlocked when stdout was synchronously read before stderr.
            string noisyScript = Path.Combine(tempDir, "noisy-z3.sh");
            File.WriteAllText(noisyScript, """
                #!/bin/sh
                cat >/dev/null
                head -c 131072 /dev/zero | tr '\0' 'e' >&2
                printf 'unsat\n'
                """);
            File.SetUnixFileMode(noisyScript, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var noisySolver = new Z3Solver(z3Executable: noisyScript, timeoutSeconds: 2);
            Z3Verdict noisyVerdict = noisySolver.Check("(check-sat)\n");
            Assert.Equal(Z3Status.Proved, noisyVerdict.Status);

            // 2) Fake hung solver blocking indefinitely without reading stdin or closing stdout/stderr,
            //    even when given a script larger than the OS pipe buffer (> 128 KB).
            string hungScript = Path.Combine(tempDir, "hung-z3.sh");
            File.WriteAllText(hungScript, """
                #!/bin/sh
                exec tail -f /dev/null
                """);
            File.SetUnixFileMode(hungScript, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            string largeQuery = new string(';', 131072) + "\n(check-sat)\n";
            var hungSolver = new Z3Solver(z3Executable: hungScript, timeoutSeconds: 1);
            Z3Verdict timeoutVerdict = hungSolver.Check(largeQuery);
            Assert.Equal(Z3Status.Unknown, timeoutVerdict.Status);
            Assert.Contains("timed out", timeoutVerdict.RawOutput, StringComparison.OrdinalIgnoreCase);

            // 3) Fake solver that closes stdin early, writes a diagnostic to stderr, and exits.
            //    Previously risked throwing Broken pipe when HasExited was still false and discarding stderr.
            string earlyCloseScript = Path.Combine(tempDir, "early-close-z3.sh");
            File.WriteAllText(earlyCloseScript, """
                #!/bin/sh
                exec 0<&-
                printf 'early-stdin-close-diagnostic\n' >&2
                exit 1
                """);
            File.SetUnixFileMode(earlyCloseScript, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var earlyCloseSolver = new Z3Solver(z3Executable: earlyCloseScript, timeoutSeconds: 2);
            Z3Verdict earlyCloseVerdict = earlyCloseSolver.Check(largeQuery);
            Assert.Equal(Z3Status.Unknown, earlyCloseVerdict.Status);
            Assert.Contains("early-stdin-close-diagnostic", earlyCloseVerdict.RawOutput, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PatternLowerer_RejectsTupleExtensionDeconstructAndNullableOrNarrowingScalarPatterns()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "ScalarAndTupleSoundness.cs.v.md"), """
                # Demo/ScalarAndTupleSoundness

                ## Behavior

                ### `TupleExtensionDeconstruct(a: int, b: int, c: int) -> bool`
                - Returns `result == (a == 10 and b == 5)`

                ### `NativeTupleDeconstruct(a: int, b: int, c: int) -> bool`
                - Returns `result == (a == 10 and b == 5 and c == 0)`

                ### `NullableConstant(x: int) -> bool`
                - Returns `result == true`

                ### `NullableRelational(x: int) -> bool`
                - Returns `result == true`

                ### `NullableSwitch(x: int) -> int`
                - Returns `result == 1`

                ### `ObjectNarrowing(x: int) -> bool`
                - Returns `result == true`

                ### `NullableStringConstant(x: int) -> bool`
                - Returns `result == true`

                ### `NullableTupleStringElement(x: int) -> bool`
                - Returns `result == true`

                ### `ExactValuePattern(x: int) -> bool`
                - Returns `result == (x == 0 or x >= 10)`

                ### `NonNullableStringConstant(s: string) -> bool`
                - Returns `result == (s == "ok")`
                """);

            File.WriteAllText(Path.Combine(tempDir, "ScalarAndTupleSoundness.g.cs"), """
                #nullable enable
                using Floorplan;

                namespace Demo;

                public static class TupleDeconstructExtensions
                {
                    public static void Deconstruct(this (int A, int B, int C) tuple, out int sumAb, out int c)
                    {
                        sumAb = tuple.A + tuple.B;
                        c = tuple.C;
                    }
                }

                [FloorplanSpec("ScalarAndTupleSoundness.cs.v.md")]
                public static class ScalarAndTupleSoundness
                {
                    public static bool TupleExtensionDeconstruct(int a, int b, int c) => (a, b, c) is (10, 5);

                    public static bool NativeTupleDeconstruct(int a, int b, int c) => (a, b, c) is (10, 5, 0);

                    public static bool NullableConstant(int x)
                    {
                        int? maybe = default;
                        return maybe is 0;
                    }

                    public static bool NullableRelational(int x)
                    {
                        int? maybe = default;
                        return maybe is >= 0;
                    }

                    public static int NullableSwitch(int x)
                    {
                        int? maybe = default;
                        return maybe switch
                        {
                            0 => 1,
                            _ => 0,
                        };
                    }

                    public static bool ObjectNarrowing(int x)
                    {
                        object o = default!;
                        return o is 0;
                    }

                    public static bool NullableStringConstant(int x)
                    {
                        string? s = default;
                        return s is "";
                    }

                    public static bool NullableTupleStringElement(int x)
                    {
                        string? s = default;
                        return (s, 1) is ("", 1);
                    }

                    public static bool ExactValuePattern(int x) => x is 0 or >= 10;

                    public static bool NonNullableStringConstant(string s) => s is "ok";
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["verify", tempDir, "--no-cache"], stdout, stderr));

            string err = stderr.ToString();
            Assert.Contains("ScalarAndTupleSoundness.cs.v.md :: TupleExtensionDeconstruct", err, StringComparison.Ordinal);
            Assert.Contains("ScalarAndTupleSoundness.cs.v.md :: NullableConstant", err, StringComparison.Ordinal);
            Assert.Contains("ScalarAndTupleSoundness.cs.v.md :: NullableRelational", err, StringComparison.Ordinal);
            Assert.Contains("ScalarAndTupleSoundness.cs.v.md :: NullableSwitch", err, StringComparison.Ordinal);
            Assert.Contains("ScalarAndTupleSoundness.cs.v.md :: ObjectNarrowing", err, StringComparison.Ordinal);
            Assert.Contains("ScalarAndTupleSoundness.cs.v.md :: NullableStringConstant", err, StringComparison.Ordinal);
            Assert.Contains("ScalarAndTupleSoundness.cs.v.md :: NullableTupleStringElement", err, StringComparison.Ordinal);
            Assert.DoesNotContain("NativeTupleDeconstruct", err, StringComparison.Ordinal);
            Assert.DoesNotContain("ExactValuePattern", err, StringComparison.Ordinal);
            Assert.DoesNotContain("NonNullableStringConstant", err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"floorplan-soundness-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
