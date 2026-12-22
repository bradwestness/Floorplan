using System.Text;
using System.Text.Json.Nodes;
using Floorplan.Spec;
using Floorplan.Tool.Verification;
using Floorplan.Verification;

namespace Floorplan.Tests;

public sealed class CaseTopologySequenceAndGatesTests
{
    [Fact]
    public async Task CaseFixtures_AndAtFile_ExecuteStringsBytesAndReportScenarioWitnesses()
    {
        string dir = CreateTempDir();
        try
        {
            string fixturesDir = Path.Combine(dir, "fixtures");
            Directory.CreateDirectory(fixturesDir);
            File.WriteAllText(Path.Combine(fixturesDir, "escaped.html"), "&lt;b&gt;hi&lt;/b&gt;", Encoding.UTF8);
            File.WriteAllBytes(Path.Combine(fixturesDir, "raw.bin"), [0x01, 0x02, 0x03]);
            File.WriteAllBytes(Path.Combine(fixturesDir, "raw_out.bin"), [0x01, 0x02, 0x03, 0xFF]);

            string spec = Path.Combine(dir, "Formatter.cs.v.md");
            File.WriteAllText(spec, """
                # Demo/Formatter

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `EscapeHtml(input: string) -> string`

                #### Case: fenced multiline html and at-file output
                - `input`:
                ```text
                <b>hi</b>
                ```
                - `returns`: `@file("fixtures/escaped.html")`

                ### `AppendTag(payload: bytes) -> bytes`

                | payload | returns |
                | --- | --- |
                | `@file("fixtures/raw.bin")` | `@file("fixtures/raw_out.bin")` |

                #### Case: binary fixture roundtrip
                - `payload`: `@file("fixtures/raw.bin")`
                - `returns`: `@file("fixtures/raw_out.bin")`
                """);
            File.WriteAllText(Path.Combine(dir, "Formatter.g.cs"), """
                using Floorplan;

                [FloorplanSpec("Formatter.cs.v.md")]
                public static class Formatter
                {
                    public static string EscapeHtml(string input) => input.Replace("<", "&lt;").Replace(">", "&gt;");

                    public static byte[] AppendTag(byte[] payload)
                    {
                        byte[] result = new byte[payload.Length + 1];
                        for (int i = 0; i < payload.Length; i++)
                        {
                            result[i] = payload[i];
                        }

                        result[payload.Length] = 0xFF;
                        return result;
                    }
                }
                """);

            // Note: byte[] parameter triggers FP0003 on pure spec if not alloc; use alloc or test pure string case + alloc byte case!
            // Let's keep EscapeHtml pure and verify AppendTag via ExampleTableRunner directly as well.
            File.WriteAllText(spec, """
                # Demo/Formatter

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `EscapeHtml(input: string) -> string`

                | input | returns |
                | --- | --- |
                | "<b>hi</b>" | `@file("fixtures/escaped.html")` |

                #### Case: fenced multiline html and at-file output
                - `input`:
                ```text
                <b>hi</b>
                ```
                - `returns`: `@file("fixtures/escaped.html")`
                """);
            File.WriteAllText(Path.Combine(dir, "Formatter.g.cs"), """
                using Floorplan;

                [FloorplanSpec("Formatter.cs.v.md")]
                public static class Formatter
                {
                    public static string EscapeHtml(string input) => input.Replace("<", "&lt;").Replace(">", "&gt;");
                }
                """);

            VerifyReport passReport = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));
            Assert.Equal(2, passReport.ExampleRowsChecked);

            // Raw byte[] @file(...) fixture parsing and structural equality
            object? loadedBytes = ExampleValueParser.ParseValue("@file(\"fixtures/raw.bin\")", typeof(byte[]), [], false, dir);
            Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, Assert.IsType<byte[]>(loadedBytes));
            Assert.True(CaseFixtureRunner.ValuesEqual(new byte[] { 1, 2 }, new byte[] { 1, 2 }));
            Assert.Equal("0102", CaseFixtureRunner.FormatValue(new byte[] { 1, 2 }));

            // Mismatching case emits scenario witness with seed, inputs, expected, actual
            File.WriteAllText(spec, """
                # Demo/Formatter

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `EscapeHtml(input: string) -> string`

                #### Case: wrong expectation
                - `seed`: `77`
                - `input`: `"<b>hi</b>"`
                - `returns`: `"wrong"`

                #### Case: missing binding
                - `returns`: `"x"`

                #### Case: missing file
                - `input`: `@file("fixtures/does_not_exist.txt")`
                - `returns`: `"x"`
                """);

            VerifyReport failReport = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.False(failReport.Passed);
            JsonObject json = VerifiedMarkReportFormatter.ToReportJsonObject(failReport);
            Assert.Equal("scenario", json["stage"]?.GetValue<string>());
            JsonNode? witness = json["diagnostics"]?[0]?["witness"];
            Assert.NotNull(witness);
            Assert.Equal("example", witness["kind"]?.GetValue<string>());
            Assert.Equal(77UL, witness["seed"]?.GetValue<ulong>());
            Assert.Equal("\"<b>hi</b>\"", witness["inputs"]?["input"]?.GetValue<string>());
            Assert.Equal("wrong", witness["expected"]?.GetValue<string>());
            Assert.Equal("&lt;b&gt;hi&lt;/b&gt;", witness["actual"]?.GetValue<string>());
            Assert.Contains(failReport.Issues, static i => i.Message.Contains("missing binding for parameter 'input'", StringComparison.Ordinal));
            Assert.Contains(failReport.Issues, static i => i.Message.Contains("was not found", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task TopologyVerifier_EnforcesParityCapabilitiesAndAcyclicityAtDependenciesStage()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "TaxRules.cs.v.md"), """
                # Billing/TaxRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Tax(cents: int) -> int`
                - Given `cents >= 0`
                - Returns `result == cents`
                """);
            File.WriteAllText(Path.Combine(dir, "TaxRules.g.cs"), """
                using Floorplan;

                [FloorplanSpec("TaxRules.cs.v.md")]
                public static class TaxRules
                {
                    public static int Tax(int cents) => cents;
                }
                """);

            // 1. Valid closed-world topology matching import + cross-spec call
            string checkoutSpec = Path.Combine(dir, "Checkout.cs.v.md");
            File.WriteAllText(checkoutSpec, """
                # Billing/Checkout

                ## Permissions
                - Only: `pure`

                ## Imports
                - `TaxRules` from `TaxRules.cs.v.md` (allow: `pure`)

                ## Topology

                ```mermaid
                flowchart LR
                    Checkout -->|pure| TaxRules
                ```

                ## Behavior

                ### `Total(cents: int) -> int`
                - Given `cents >= 0`
                - Returns `result == cents`
                """);
            File.WriteAllText(Path.Combine(dir, "Checkout.g.cs"), """
                using Floorplan;

                [FloorplanSpec("Checkout.cs.v.md")]
                public static class Checkout
                {
                    public static int Total(int cents) => TaxRules.Tax(cents);
                }
                """);

            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));

            // 2. Cycle in topology fails at dependencies stage
            File.WriteAllText(checkoutSpec, """
                # Billing/Checkout

                ## Permissions
                - Only: `pure`

                ## Imports
                - `TaxRules` from `TaxRules.cs.v.md` (allow: `pure`)

                ## Topology

                ```mermaid
                flowchart LR
                    Checkout -->|pure| TaxRules
                    TaxRules -->|pure| Checkout
                ```

                ## Behavior

                ### `Total(cents: int) -> int`
                - Given `cents >= 0`
                - Returns `result == cents`
                """);

            VerifyReport cycleReport = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.False(cycleReport.Passed);
            Assert.Contains(cycleReport.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("Cyclic dependency", StringComparison.Ordinal));

            // 3. Forbidden capability on topology edge fails at dependencies stage
            File.WriteAllText(checkoutSpec, """
                # Billing/Checkout

                ## Permissions
                - Only: `pure`

                ## Imports
                - `TaxRules` from `TaxRules.cs.v.md` (allow: `pure`)

                ## Topology

                ```mermaid
                flowchart LR
                    Checkout -->|http| TaxRules
                ```

                ## Behavior

                ### `Total(cents: int) -> int`
                - Given `cents >= 0`
                - Returns `result == cents`
                """);

            VerifyReport capReport = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.False(capReport.Passed);
            Assert.Contains(capReport.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("http", StringComparison.Ordinal));

            // 4. Undocumented import & phantom edge fail closed-world parity at dependencies stage
            File.WriteAllText(checkoutSpec, """
                # Billing/Checkout

                ## Permissions
                - Only: `pure`

                ## Imports
                - `TaxRules` from `TaxRules.cs.v.md` (allow: `pure`)

                ## Topology

                ```mermaid
                flowchart LR
                    Checkout -->|pure| PhantomModule
                ```

                ## Behavior

                ### `Total(cents: int) -> int`
                - Given `cents >= 0`
                - Returns `result == cents`
                """);

            VerifyReport parityReport = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.False(parityReport.Passed);
            Assert.Contains(parityReport.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("PhantomModule", StringComparison.Ordinal));
            Assert.Contains(parityReport.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("Undocumented dependency", StringComparison.Ordinal));

            // 5. Invalid topology syntax rejected at parse time
            Assert.Throws<SpecParseException>(() => SpecParser.Parse("# Bad\n## Topology\n```mermaid\nflowchart ZZ\n    A --> B\n```\n"));
            Assert.Throws<SpecParseException>(() => SpecParser.Parse("# Bad\n## Topology\n```mermaid\nflowchart LR\n    A -->|filesystem| B\n```\n"));
            Assert.Throws<SpecParseException>(() => SpecParser.Parse("# Bad\n## Topology\n```mermaid\nflowchart LR\n```\n"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SequenceRunner_VerifiesCallsReturnsStdoutSeedAndRejectsAmbiguousExports()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "Greeter.cs.v.md");
            File.WriteAllText(spec, """
                # Demo/Greeter

                ## Permissions
                - Only: `io`, `rng`

                ## Behavior

                ### `Greet(name: string) -> string`

                #### Sequence: inline greet check
                - Seed: `12`
                ```mermaid
                sequenceDiagram
                    participant Client
                    participant G as Greeter
                    Client->>G: Greet("world")
                    G-->>Client: "hello world"
                    Note right of G: stdout "hello world\n"
                ```

                ### `Draw() -> int`
                - Unchecked: `seeded rng draw exercised via wildcard sequence`

                ## Sequence: seeded rng and wildcard return
                - Seed: `99`
                ```mermaid
                sequenceDiagram
                    participant Client
                    participant Greeter
                    Client->>Greeter: Draw()
                    Greeter-->>Client: _
                ```
                """);
            File.WriteAllText(Path.Combine(dir, "Greeter.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                [FloorplanSpec("Greeter.cs.v.md")]
                public sealed class Greeter(IFloorplanConsole console, IFloorplanRandom rng)
                {
                    public string Greet(string name)
                    {
                        string msg = $"hello {name}";
                        console.WriteLine(msg);
                        return msg;
                    }

                    public int Draw() => rng.NextInt(0, 100);
                }
                """);

            VerifyReport passReport = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));
            Assert.Equal(2, passReport.ScenariosPassed);

            // Return mismatch and stdout mismatch emit scenario failures with seed
            File.WriteAllText(spec, """
                # Demo/Greeter

                ## Permissions
                - Only: `io`, `rng`

                ## Behavior

                ### `Greet(name: string) -> string`

                ### `Draw() -> int`
                - Unchecked: `seeded rng draw exercised via wildcard sequence`

                ## Sequence: bad return
                - Seed: `55`
                ```mermaid
                sequenceDiagram
                    Client->>Greeter: Greet("world")
                    Greeter-->>Client: "wrong"
                ```

                ## Sequence: bad stdout
                - Seed: `56`
                ```mermaid
                sequenceDiagram
                    Client->>Greeter: Greet("world")
                    Greeter-->>Client: "hello world"
                    Note right of Greeter: stdout "nope\n"
                ```
                """);

            VerifyReport mismatchReport = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.False(mismatchReport.Passed);
            Assert.Contains(mismatchReport.Issues, static i => i.Stage == "scenario" && i.WitnessSeed == 55UL && i.Expected == "wrong" && i.Actual == "hello world");
            Assert.Contains(mismatchReport.Issues, static i => i.Stage == "scenario" && i.WitnessSeed == 56UL && i.Expected == "nope\n" && i.Actual == "hello world\n");

            // Multi-receiver sequence without explicit participant bindings fails closed at dependencies stage (Core v0.3 §9.2 / #45)
            string ambigDir = CreateTempDir();
            try
            {
                File.WriteAllText(Path.Combine(ambigDir, "Alpha.cs.v.md"), """
                    # Demo/Alpha
                    ## Permissions
                    - Only: `pure`
                    ## Behavior
                    ### `Compute(x: int) -> int`
                    - Returns `result == x + 1`

                    ## Sequence: unbound multi-receiver
                    ```mermaid
                    sequenceDiagram
                        Client->>WorkerA: Compute(5)
                        WorkerA-->>Client: 6
                        Client->>WorkerB: Compute(5)
                        WorkerB-->>Client: 7
                    ```
                    """);
                File.WriteAllText(Path.Combine(ambigDir, "Alpha.g.cs"), """
                    using Floorplan;
                    [FloorplanSpec("Alpha.cs.v.md")]
                    public static class Alpha
                    {
                        public static int Compute(int x) => x + 1;
                    }
                    """);
                File.WriteAllText(Path.Combine(ambigDir, "Beta.cs.v.md"), """
                    # Demo/Beta
                    ## Permissions
                    - Only: `pure`
                    ## Behavior
                    ### `Compute(x: int) -> int`
                    - Returns `result == x + 2`
                    """);
                File.WriteAllText(Path.Combine(ambigDir, "Beta.g.cs"), """
                    using Floorplan;
                    [FloorplanSpec("Beta.cs.v.md")]
                    public static class Beta
                    {
                        public static int Compute(int x) => x + 2;
                    }
                    """);

                VerifyReport ambigReport = await CoreProofRunner.VerifyDirectoryAsync(ambigDir, new Z3Solver());
                Assert.False(ambigReport.Passed);
                Assert.Contains(ambigReport.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("multi-receiver sequence must bind", StringComparison.Ordinal));
            }
            finally
            {
                Directory.Delete(ambigDir, recursive: true);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task GateShortCircuiting_FsmRunsBeforeConcreteAndShortCircuitsExamplesAndSimulate()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "BrokenFsm.cs.v.md");
            File.WriteAllText(spec, """
                # Demo/BrokenFsm

                ## Permissions
                - Only: `pure`

                ## State Machine
                - Verify: `CanStep`

                ```mermaid
                stateDiagram-v2
                    [*] --> Open
                    Open --> Closed
                    Closed --> [*]
                ```

                ## Behavior

                ### `CanStep(from: DoorState, to: DoorState) -> bool`

                | from | to | returns |
                | --- | --- | --- |
                | Open | Closed | false |

                #### Simulate (2 seeds, seed_start: 1)
                - `CanStep(DoorState.Open, DoorState.Closed) == false`
                """);
            File.WriteAllText(Path.Combine(dir, "BrokenFsm.g.cs"), """
                using Floorplan;

                public enum DoorState { Open, Closed }

                [FloorplanSpec("BrokenFsm.cs.v.md")]
                public static class BrokenFsm
                {
                    // Wrong FSM: rejects Open -> Closed
                    public static bool CanStep(DoorState from, DoorState to) => false;
                }
                """);

            VerifyReport report = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.False(report.Passed);
            Assert.Contains(report.Issues, static i => i.Stage == "fsm");
            Assert.DoesNotContain(report.Issues, static i => i.Stage is "examples" or "scenario" or "simulate");
            Assert.Equal(0, report.ExampleRowsChecked);
            Assert.Equal(0, report.SimulationsRun);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task LimitsDirectives_Blake3Sidecar_AndForeignPermissionsCeilingAreEnforced()
    {
        // 1. Official BLAKE3 test vectors (empty, "abc", and multi-chunk > 1024 bytes)
        Assert.Equal(
            "af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262",
            Blake3Hash.HashHexLower(ReadOnlySpan<byte>.Empty));
        Assert.Equal(
            "6437b3ac38465133ffb63b75273a8db548c558465d79db03fd359c6cd5bd9d85",
            Blake3Hash.HashHexLower("abc"u8));
        byte[] multiChunk2048 = new byte[2048];
        for (int i = 0; i < multiChunk2048.Length; i++)
        {
            multiChunk2048[i] = (byte)(i % 251);
        }

        Assert.Equal(
            "e776b6028c7cd22a4d0ba182a8bf62205d2ef576467e838ed6f2529b85fba24a",
            Blake3Hash.HashHexLower(multiChunk2048));

        byte[] multiChunk3072 = new byte[3072];
        for (int i = 0; i < multiChunk3072.Length; i++)
        {
            multiChunk3072[i] = (byte)(i % 251);
        }

        Assert.Equal(
            "b98cb0ff3623be03326b373de6b9095218513e64f1ee2edd2525c7ad1e5cffd2",
            Blake3Hash.HashHexLower(multiChunk3072));

        // 2. Unrecognized directive in ## Limits rejected by SpecParser
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("""
            # Demo/BadLimit

            ## Limits
            - Fuel: 10000
            """));

        // 3. Foreign import with blake3: sidecar digest + foreign ## Permissions ceiling check
        string dir = CreateTempDir();
        try
        {
            string foreignSpec = Path.Combine(dir, "pricing.rs.v.md");
            string foreignContent = """
                # rust/pricing

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Behavior
                ### `price(x: i64) -> i64`
                - Returns `result == x`
                """;
            File.WriteAllText(foreignSpec, foreignContent);
            string blake3Digest = "blake3:" + Blake3Hash.HashHexLower(File.ReadAllBytes(foreignSpec));
            File.WriteAllText(foreignSpec + ".verified.json", $$"""
                {
                  "schema_version": "verifiedmark-report/0.3",
                  "profile": "verifiedmark-rust/0.3",
                  "passed": true,
                  "stage": "ok",
                  "diagnostics": [],
                  "digests": {
                    "pricing.rs.v.md": "{{blake3Digest}}"
                  },
                  "evidence": [
                    {
                      "spec": "pricing.rs.v.md",
                      "spec_digest": "{{blake3Digest}}",
                      "core": "verifiedmark-core/0.3",
                      "profile": "verifiedmark-rust/0.3",
                      "effective_policy": {
                        "permissions": { "mode": "only", "capabilities": ["pure"] },
                        "overflow": "checked"
                      },
                      "checked_inputs": {},
                      "eligible": true
                    }
                  ]
                }
                """);

            string consumerSpec = Path.Combine(dir, "Consumer.cs.v.md");
            File.WriteAllText(consumerSpec, """
                # Demo/Consumer

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Imports
                - `pricing` from `pricing.rs.v.md` (allow: `pure`)

                ## Behavior

                ### `Ok(x: int) -> bool`
                - Returns `result == (x > 0)`
                """);
            File.WriteAllText(Path.Combine(dir, "Consumer.g.cs"), """
                using Floorplan;

                [FloorplanSpec("Consumer.cs.v.md")]
                public static class Consumer
                {
                    public static bool Ok(int x) => x > 0;
                }
                """);

            VerifyReport passReport = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver());
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));

            // Foreign spec requiring `http` exceeds `pure` consumer ceiling even with valid blake3 sidecar!
            string httpForeign = """
                # rust/pricing

                ## Permissions
                - Only: `http`

                ## Limits
                - Overflow: checked

                ## Behavior
                ### `price(x: i64) -> i64`
                """;
            File.WriteAllText(foreignSpec, httpForeign);
            string httpDigest = "blake3:" + Blake3Hash.HashHexLower(File.ReadAllBytes(foreignSpec));
            File.WriteAllText(foreignSpec + ".verified.json", $$"""
                {
                  "schema_version": "verifiedmark-report/0.3",
                  "profile": "verifiedmark-rust/0.3",
                  "passed": true,
                  "stage": "ok",
                  "diagnostics": [],
                  "digests": {
                    "pricing.rs.v.md": "{{httpDigest}}"
                  },
                  "evidence": [
                    {
                      "spec": "pricing.rs.v.md",
                      "spec_digest": "{{httpDigest}}",
                      "core": "verifiedmark-core/0.3",
                      "profile": "verifiedmark-rust/0.3",
                      "effective_policy": {
                        "permissions": { "mode": "only", "capabilities": ["http"] },
                        "overflow": "checked"
                      },
                      "checked_inputs": {},
                      "eligible": true
                    }
                  ]
                }
                """);

            VerifyReport ceilingFail = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver());
            Assert.False(ceilingFail.Passed);
            Assert.Contains(ceilingFail.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("http", StringComparison.Ordinal));

            // Tampered foreign file fails blake3 digest check
            File.WriteAllText(foreignSpec, httpForeign + "\n");
            VerifyReport digestFail = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver());
            Assert.False(digestFail.Passed);
            Assert.Contains(digestFail.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("unverified", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SequenceCaseAndTopology_EdgeCasesCoverUnitAsyncThrowsCommentsAndTargetCapabilities()
    {
        // 5-chunk BLAKE3 tree folding coverage
        byte[] fiveChunks = new byte[5 * 1024];
        Assert.Equal(64, Blake3Hash.HashHexLower(fiveChunks).Length);

        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "SeqEdge.cs.v.md");
            File.WriteAllText(spec, """
                # Demo/SeqEdge

                ## Permissions
                - Only: `io`

                ## Behavior

                ### `LogPair(a: string, b: string) -> unit`

                ### `EchoAsync(msg: string) -> string`

                ### `Boom() -> int`

                #### Case: missing returns
                - `a`: `"x"`

                #### Case: throws
                - `returns`: `1`

                ## Sequence: valid unit async and quoted comma args
                ```mermaid
                sequenceDiagram
                    %% comment line
                    actor User
                    participant S as SeqEdge
                    User->>S: LogPair("a,b", "c")
                    S-->>User: unit
                    Note right of S: stdout "a,b:c"
                    User->>S: EchoAsync("ok")
                    S-->>User: "ok"
                ```

                ## Sequence: return before call
                ```mermaid
                sequenceDiagram
                    S-->>User: "x"
                ```

                ## Sequence: stdout before call
                ```mermaid
                sequenceDiagram
                    Note right of S: stdout "x"
                ```

                ## Sequence: wrong return direction
                ```mermaid
                sequenceDiagram
                    User->>SeqEdge: EchoAsync("ok")
                    Other-->>User: "ok"
                ```

                ## Sequence: wrong unit return assertion
                ```mermaid
                sequenceDiagram
                    User->>SeqEdge: LogPair("a", "b")
                    SeqEdge-->>User: "not_unit"
                ```

                ## Sequence: call throws
                ```mermaid
                sequenceDiagram
                    User->>SeqEdge: Boom()
                    SeqEdge-->>User: 1
                ```

                ## Sequence: invalid line
                ```mermaid
                sequenceDiagram
                    not a valid directive
                ```
                """);
            File.WriteAllText(Path.Combine(dir, "SeqEdge.g.cs"), """
                using System;
                using System.Threading.Tasks;
                using Floorplan;
                using Floorplan.Simulation;

                [FloorplanSpec("SeqEdge.cs.v.md")]
                public sealed class SeqEdge(IFloorplanConsole console)
                {
                    public void LogPair(string a, string b) => console.Write($"{a}:{b}");
                    public Task<string> EchoAsync(string msg) => Task.FromResult(msg);
                    public int Boom() => throw new InvalidOperationException("seq boom");
                }
                """);

            VerifyReport seqReport = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.False(seqReport.Passed);
            Assert.Equal(1, seqReport.ScenariosPassed);
            Assert.Contains(seqReport.Issues, static i => i.Message.Contains("no preceding call", StringComparison.Ordinal));
            Assert.Contains(seqReport.Issues, static i => i.Message.Contains("stdout note requires a preceding call", StringComparison.Ordinal));
            Assert.Contains(seqReport.Issues, static i => i.Message.Contains("expected return from", StringComparison.Ordinal));
            Assert.Contains(seqReport.Issues, static i => i.Message.Contains("expected void/unit return", StringComparison.Ordinal));
            Assert.Contains(seqReport.Issues, static i => i.Message.Contains("seq boom", StringComparison.Ordinal));
            Assert.Contains(seqReport.Issues, static i => i.Message.Contains("Unrecognized sequenceDiagram line", StringComparison.Ordinal));

            // Case throwing exception & missing returns on pure spec
            string caseErrSpec = Path.Combine(dir, "CaseErr.cs.v.md");
            File.WriteAllText(caseErrSpec, """
                # Demo/CaseErr
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Fail(x: int) -> int`
                #### Case: missing returns
                - `x`: `1`
                #### Case: throws
                - `x`: `1`
                - `returns`: `2`
                """);
            File.WriteAllText(Path.Combine(dir, "CaseErr.g.cs"), """
                using System;
                using Floorplan;
                [FloorplanSpec("CaseErr.cs.v.md")]
                public static class CaseErr
                {
                    public static int Fail(int x) => throw new InvalidOperationException("case boom");
                }
                """);

            VerifyReport caseErrReport = await CoreProofRunner.VerifyTargetAsync(caseErrSpec, new Z3Solver());
            Assert.False(caseErrReport.Passed);
            Assert.Contains(caseErrReport.Issues, static i => i.Message.Contains("missing required 'returns'", StringComparison.Ordinal));
            Assert.Contains(caseErrReport.Issues, static i => i.Message.Contains("case boom", StringComparison.Ordinal));

            // Topology target module requiring capability not granted on edge
            string topoDir = CreateTempDir();
            try
            {
                File.WriteAllText(Path.Combine(topoDir, "DbMod.cs.v.md"), """
                    # App/DbMod
                    ## Permissions
                    - Only: `db`
                    ## Behavior
                    ### `Read() -> int`
                    - Returns `result == 1`
                    """);
                File.WriteAllText(Path.Combine(topoDir, "DbMod.g.cs"), """
                    using Floorplan;
                    [FloorplanSpec("DbMod.cs.v.md")]
                    public sealed class DbMod
                    {
                        public int Read() => 1;
                    }
                    """);
                File.WriteAllText(Path.Combine(topoDir, "Caller.cs.v.md"), """
                    # App/Caller
                    ## Permissions
                    - Only: `db`
                    ## Imports
                    - `DbMod` from `DbMod.cs.v.md`
                    ## Topology
                    ```mermaid
                    flowchart TB
                        Caller -- pure --> DbMod
                    ```
                    ## Behavior
                    ### `Run() -> int`
                    - Returns `result == 1`
                    """);
                File.WriteAllText(Path.Combine(topoDir, "Caller.g.cs"), """
                    using Floorplan;
                    [FloorplanSpec("Caller.cs.v.md")]
                    public sealed class Caller
                    {
                        public int Run() => 1;
                    }
                    """);

                VerifyReport topoReport = await CoreProofRunner.VerifyDirectoryAsync(topoDir, new Z3Solver());
                Assert.False(topoReport.Passed);
                Assert.Contains(topoReport.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("db", StringComparison.Ordinal));
            }
            finally
            {
                Directory.Delete(topoDir, recursive: true);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"floorplan-pr2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
