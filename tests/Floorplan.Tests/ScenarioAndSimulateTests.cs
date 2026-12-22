using System.Text.Json;
using Floorplan.Simulation;
using Floorplan.Spec;
using Floorplan.Tool.Verification;
using Floorplan.Verification;

namespace Floorplan.Tests;

public sealed class ScenarioAndSimulateTests
{
    [Fact]
    public void SpecParser_ParsesAndValidatesSimulateBlocksAndEmitsAstJson()
    {
        string markdown = """
            # Orders/ChaosBroker

            ## Permissions
            - Only: `rng`, `clock`

            ## Behavior

            ### `RunBroker(nodes: int) -> int`

            #### Simulate (25 seeds, seed_start: 1000)
            - `RunBroker(5) == 5`

            #### Simulate (1 seed)
            - `RunBroker(3) == 3`
            """;

        FloorplanSpec spec = SpecParser.Parse(markdown);
        SpecFunction fn = Assert.Single(spec.Functions);
        Assert.Equal(2, fn.Simulations.Count);
        Assert.Equal(25, fn.Simulations[0].Seeds);
        Assert.Equal(1000UL, fn.Simulations[0].SeedStart);
        Assert.Equal(["RunBroker(5) == 5"], fn.Simulations[0].Expressions);
        Assert.Equal(1, fn.Simulations[1].Seeds);
        Assert.Equal(1UL, fn.Simulations[1].SeedStart);

        string astJson = VerifiedMarkAstFormatter.BuildSuccessPayload(spec).ToJsonString();
        using JsonDocument doc = JsonDocument.Parse(astJson);
        JsonElement simArr = doc.RootElement.GetProperty("spec").GetProperty("functions")[0].GetProperty("simulate");
        Assert.Equal(2, simArr.GetArrayLength());
        Assert.Equal(25, simArr[0].GetProperty("seeds").GetInt32());
        Assert.Equal(1000UL, simArr[0].GetProperty("seed_start").GetUInt64());
        Assert.Equal("RunBroker(5) == 5", simArr[0].GetProperty("properties")[0].GetString());

        string[] invalidSpecs =
        [
            "# T/A\n## Behavior\n### `F() -> int`\n#### Simulate\n- `F() == 1`\n",
            "# T/A\n## Behavior\n### `F() -> int`\n#### Simulate (0 seeds)\n- `F() == 1`\n",
            "# T/A\n## Behavior\n### `F() -> int`\n#### Simulate (10001 seeds)\n- `F() == 1`\n",
            "# T/A\n## Behavior\n### `F() -> int`\n#### Simulate (5 seeds, seed_start: -1)\n- `F() == 1`\n",
            "# T/A\n## Behavior\n### `F() -> int`\n#### Simulate (5 seeds, bogus: 1)\n- `F() == 1`\n",
            "# T/A\n## Behavior\n### `F() -> int`\n#### Simulate (5 items)\n- `F() == 1`\n",
            "# T/A\n## Behavior\n### `F() -> int`\n#### Simulate (5 seeds)\n",
            "# T/A\n## Behavior\n### `F() -> int`\n#### Simulate (5 seeds)\n- F() == 1\n",
            "# T/A\n## Behavior\n### `F() -> int`\n#### Simulate (5 seeds, seed_start: abc)\n- `F() == 1`\n",
            "# T/A\n## Behavior\n### `F() -> int`\n#### Simulate (5 seeds, seed_start: 1, extra: 2)\n- `F() == 1`\n",
        ];

        foreach (string bad in invalidSpecs)
        {
            Assert.Throws<SpecParseException>(() => SpecParser.Parse(bad));
        }
    }

    [Fact]
    public async Task ScenarioRunner_ExecutesMultiStepStatefulShellOnFaultlineVirtualHost()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "PaymentShell.cs.v.md"), """
                # Orders/PaymentShell

                Stateful order payment shell verified on Faultline's deterministic virtual host.

                ## Permissions
                - Only: `db`, `fs`, `http`, `io`, `clock`, `rng`

                ## Behavior

                ### `PayOrder(id: string) -> string`

                #### Scenario: paying an existing unpaid order marks it paid, writes receipt, and rejects double-pay
                - Given `seed = 42`
                - Given `db["order:ord1"] = '{"id":"ord1","cents":2500,"paid":false}'`
                - Given `db["stale"] is absent`
                - Given `fs["/receipts/init.txt"] = "ready"`
                - Given `fs["/receipts/old.txt"] is absent`
                - Given `http POST "https://pay.test/charge" -> 200 '{"ok":true}'`
                - When `PayOrder("ord1")`
                - Then `returns contains '"paid":true'`
                - Then `db["order:ord1"] == '{"id":"ord1","cents":2500,"paid":true}'`
                - Then `db["stale"] is absent`
                - Then `fs["/receipts/ord1.txt"] == "paid:ord1"`
                - Then `fs["/receipts/old.txt"] is absent`
                - Then `stdout == "charged ord1\n"`
                - Then `stdout contains "charged"`
                - Then `http POST "https://pay.test/charge" was called`
                - Then `http POST "https://pay.test/charge" was called with '{"id":"ord1","cents":2500,"paid":false}'`
                - Then `http DELETE "https://pay.test/refund" was not called`
                - When `PayOrder("ord1")`
                - Then `returns contains "already paid"`

                ### `PayOrderAsync(id: string) -> string`

                #### Scenario: async HTTP send, virtual clock, and seeded RNG execute deterministically on SimWorld
                - Given `seed = 77`
                - Given `db["order:ord2"] = '{"id":"ord2","paid":false}'`
                - Given `http POST "https://pay.test/async" -> 200 'ok'`
                - When `PayOrderAsync("ord2")`
                - Then `returns contains "ok:"`
                - Then `http POST "https://pay.test/async" was called`
                - Then `db["order:ord2"] is absent`
                """);

            File.WriteAllText(Path.Combine(dir, "PaymentShell.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace Orders;

                [FloorplanSpec("PaymentShell.cs.v.md")]
                public sealed class PaymentShell(
                    IFloorplanKeyValueStore db,
                    IFloorplanFileSystem fs,
                    IFloorplanHttpClient http,
                    IFloorplanConsole console,
                    IFloorplanRandom random,
                    TimeProvider clock)
                {
                    public string PayOrder(string id)
                    {
                        string? raw = db.GetString($"order:{id}");
                        if (raw is null)
                        {
                            return "not found";
                        }

                        if (raw.Contains("\"paid\":true", StringComparison.Ordinal))
                        {
                            return "already paid";
                        }

                        FloorplanHttpResponse resp = http.Send("POST", "https://pay.test/charge", raw);
                        if (resp.StatusCode != 200)
                        {
                            return "charge failed";
                        }

                        string updated = raw.Replace("\"paid\":false", "\"paid\":true", StringComparison.Ordinal);
                        db.SetString($"order:{id}", updated);
                        if (fs.Exists("/receipts/init.txt"))
                        {
                            fs.WriteAllText($"/receipts/{id}.txt", $"paid:{id}");
                        }

                        console.WriteLine($"charged {id}");
                        return updated;
                    }

                    public async Task<string> PayOrderAsync(string id)
                    {
                        string? raw = db.GetString($"order:{id}");
                        FloorplanHttpResponse resp = await http.SendAsync("POST", "https://pay.test/async", raw);
                        db.Delete($"order:{id}");
                        int token = random.NextInt(10, 99);
                        long ticks = clock.GetUtcNow().UtcTicks;
                        return $"{resp.Body}:{token}:{ticks}";
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.True(report.Passed, string.Join("\n", report.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(1, report.SpecsChecked);
            Assert.Equal(2, report.ScenariosPassed);

            string summary = VerifiedMarkReportFormatter.BuildSummaryMessage(report);
            Assert.Contains("2 scenario(s) passed", summary, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ScenarioRunner_ReportsStructuredScenarioWitnessesOnAssertionFailures()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "FailShell.cs.v.md"), """
                # Orders/FailShell

                ## Permissions
                - Only: `db`, `fs`, `http`, `io`

                ## Behavior

                ### `Run(input: string) -> string`

                #### Scenario: mismatched return value
                - Given `seed = 11`
                - Given `db["k"] = "v"`
                - Given `fs["/a.txt"] = "hello"`
                - When `Run("x")`
                - Then `returns == "expected"`

                #### Scenario: mismatched db, fs, stdout, and http assertions
                - Given `db["k"] = "v"`
                - Given `fs["/a.txt"] = "hello"`
                - When `Run("x")`
                - Then `db["k"] == "wrong"`

                #### Scenario: db expected absent
                - Given `db["k"] = "v"`
                - When `Run("x")`
                - Then `db["k"] is absent`

                #### Scenario: fs expected absent
                - Given `fs["/a.txt"] = "hello"`
                - When `Run("x")`
                - Then `fs["/a.txt"] is absent`

                #### Scenario: stdout mismatch
                - When `Run("x")`
                - Then `stdout == "nope"`

                #### Scenario: http was called failure
                - When `Run("x")`
                - Then `http POST "https://missing.test/x" was called`

                #### Scenario: http was not called failure
                - Given `http GET "https://ping.test/ok" -> 200 "pong"`
                - When `Run("ping")`
                - Then `http GET "https://ping.test/ok" was not called`

                #### Scenario: http called with body mismatch
                - Given `http POST "https://echo.test/x" -> 200 "ok"`
                - When `Run("post")`
                - Then `http POST "https://echo.test/x" was called with "other"`

                #### Scenario: returns contains mismatch
                - When `Run("x")`
                - Then `returns contains "missing-sub"`

                #### Scenario: throwing method
                - When `Run("boom")`
                - Then `returns == "never"`
                """);

            File.WriteAllText(Path.Combine(dir, "FailShell.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace Orders;

                [FloorplanSpec("FailShell.cs.v.md")]
                public sealed class FailShell(
                    IFloorplanKeyValueStore db,
                    IFloorplanFileSystem fs,
                    IFloorplanHttpClient http,
                    IFloorplanConsole console)
                {
                    public string Run(string input)
                    {
                        if (input == "boom")
                        {
                            throw new InvalidOperationException("kaboom");
                        }

                        if (input == "ping")
                        {
                            _ = http.Send("GET", "https://ping.test/ok");
                        }
                        else if (input == "post")
                        {
                            _ = http.Send("POST", "https://echo.test/x", "actual-body");
                        }

                        _ = db.ContainsKey("k");
                        _ = fs.Exists("/a.txt");
                        console.Write("hi");
                        return "actual";
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.False(report.Passed);
            Assert.Equal(10, report.Issues.Count);
            Assert.All(report.Issues, static i => Assert.Equal("scenario", i.Stage));

            string json = VerifiedMarkReportFormatter.SerializeReport(report);
            using JsonDocument doc = JsonDocument.Parse(json);
            Assert.Equal("scenario", doc.RootElement.GetProperty("stage").GetString());
            JsonElement firstWitness = doc.RootElement.GetProperty("diagnostics")[0].GetProperty("witness");
            Assert.Equal("scenario", firstWitness.GetProperty("kind").GetString());
            Assert.Equal(11UL, firstWitness.GetProperty("seed").GetUInt64());
            Assert.Equal("expected", firstWitness.GetProperty("expected").GetString());
            Assert.Equal("actual", firstWitness.GetProperty("actual").GetString());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SimulateRunner_SweepsSeedsDetectsSeedFailureAndEnforcesReplayDeterminismGate()
    {
        string dir = CreateTempDir();
        try
        {
            // 1. Passing deterministic multi-seed simulation powered by Faultline SimWorld + SimRandom + SimClock
            File.WriteAllText(Path.Combine(dir, "BrokerShell.cs.v.md"), """
                # Cluster/BrokerShell

                Deterministic multi-seed consensus simulation.

                ## Permissions
                - Only: `rng`, `clock`, `db`, `fs`, `io`

                ## Behavior

                ### `RunRound(nodes: int) -> int`

                #### Simulate (25 seeds, seed_start: 100)
                - `RunRound(5) == 5`
                """);

            File.WriteAllText(Path.Combine(dir, "BrokerShell.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace Cluster;

                [FloorplanSpec("BrokerShell.cs.v.md")]
                public sealed class BrokerShell(
                    IFloorplanRandom random,
                    TimeProvider clock,
                    IFloorplanKeyValueStore db,
                    IFloorplanFileSystem fs,
                    IFloorplanConsole console)
                {
                    public async ValueTask<int> RunRound(int nodes)
                    {
                        await Task.Yield();
                        int leader = random.NextInt(0, nodes);
                        long jitter = random.NextInt64(1, 100);
                        double ratio = random.NextDouble();
                        bool elected = random.Chance(1.0);
                        db.SetBytes("leader", BitConverter.GetBytes(leader));
                        fs.WriteAllBytes("/wal/log.bin", [(byte)leader]);
                        console.WriteLine($"seed={random.Seed} leader={leader} jitter={jitter} ratio={ratio:F2} t={clock.GetUtcNow().UtcTicks}");
                        return elected && db.GetBytes("leader") is not null && fs.ReadAllBytes("/wal/log.bin") is not null ? nodes : 0;
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.True(passReport.Passed, string.Join("\n", passReport.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(25, passReport.SimulationsRun);

            string passJson = VerifiedMarkReportFormatter.SerializeReport(passReport);
            using (JsonDocument passDoc = JsonDocument.Parse(passJson))
            {
                Assert.Equal(25, passDoc.RootElement.GetProperty("summary").GetProperty("simulations_run").GetInt32());
            }

            // 2. Seed-specific failure reports exact witness seed & stage "simulate"
            File.WriteAllText(Path.Combine(dir, "BrokerShell.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace Cluster;

                [FloorplanSpec("BrokerShell.cs.v.md")]
                public sealed class BrokerShell(IFloorplanRandom random)
                {
                    public int RunRound(int nodes) => random.Seed == 107 ? nodes - 1 : nodes;
                }
                """);

            VerifyReport seedFailReport = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.False(seedFailReport.Passed);
            VerifyIssue seedIssue = Assert.Single(seedFailReport.Issues);
            Assert.Equal("simulate", seedIssue.Stage);
            Assert.Equal(107UL, seedIssue.WitnessSeed);

            string failJson = VerifiedMarkReportFormatter.SerializeReport(seedFailReport);
            using (JsonDocument failDoc = JsonDocument.Parse(failJson))
            {
                Assert.Equal("simulate", failDoc.RootElement.GetProperty("stage").GetString());
                Assert.False(failDoc.RootElement.TryGetProperty("witness", out _));
                JsonElement witness = failDoc.RootElement.GetProperty("diagnostics")[0].GetProperty("witness");
                Assert.Equal("simulate", witness.GetProperty("kind").GetString());
                Assert.Equal(107UL, witness.GetProperty("seed").GetUInt64());
            }

            // 3. Non-deterministic implementation is caught immediately by the Replay Determinism Gate
            File.WriteAllText(Path.Combine(dir, "BrokerShell.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace Cluster;

                [FloorplanSpec("BrokerShell.cs.v.md")]
                public sealed class BrokerShell(IFloorplanConsole console)
                {
                    private static int _counter;

                    public int RunRound(int nodes)
                    {
                        console.WriteLine($"call={++_counter}");
                        return nodes;
                    }
                }
                """);

            VerifyReport nonDetReport = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.False(nonDetReport.Passed);
            VerifyIssue nonDetIssue = Assert.Single(nonDetReport.Issues);
            Assert.Equal("simulate", nonDetIssue.Stage);
            Assert.Equal(100UL, nonDetIssue.WitnessSeed);
            Assert.Contains("Replay determinism gate failed", nonDetIssue.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task CoreAndShell_SupportsPureCoreScenariosAndBlocksExecutionOnCapabilityViolation()
    {
        string dir = CreateTempDir();
        try
        {
            // Pure [FloorplanSpec] with both Z3 contract, Scenario, and Simulate
            File.WriteAllText(Path.Combine(dir, "PureRules.cs.v.md"), """
                # Demo/PureRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `DoubleIt(x: int) -> int`

                - Given `0 <= x <= 100`
                - Returns `result == x * 2`

                #### Scenario: doubles 21 to 42
                - When `DoubleIt(21)`
                - Then `returns == 42`

                #### Simulate (5 seeds, seed_start: 10)
                - `DoubleIt(7) == 14`
                """);

            File.WriteAllText(Path.Combine(dir, "PureRules.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("PureRules.cs.v.md")]
                public static class PureRules
                {
                    public static int DoubleIt(int x) => x * 2;
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport ok = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.True(ok.Passed, string.Join("\n", ok.Issues.Select(static i => $"{i.Stage} {i.Target}: {i.Message}")));
            Assert.Equal(1, ok.ScenariosPassed);
            Assert.Equal(5, ok.SimulationsRun);

            // Shell violating FP0005 suppresses in-process scenario execution (anti-escape sandboxing)
            File.WriteAllText(Path.Combine(dir, "BadShell.cs.v.md"), """
                # Demo/BadShell

                ## Permissions
                - Only: `clock`

                ## Behavior

                ### `Run() -> string`

                #### Scenario: must not execute when FP0005 fails
                - When `Run()`
                - Then `returns == "blocked"`
                """);

            File.WriteAllText(Path.Combine(dir, "BadShell.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace Demo;

                [FloorplanSpec("BadShell.cs.v.md")]
                public sealed class BadShell(IFloorplanHttpClient http)
                {
                    public string Run() => http.Send("GET", "https://example.test").Body;
                }
                """);

            VerifyReport blocked = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.False(blocked.Passed);
            Assert.Contains(blocked.Issues, static i => i.Target == "FP0005");
            Assert.DoesNotContain(blocked.Issues, static i => i.Stage == "scenario");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task AuditRegressions_ValidateEscapesVoidTaskSeedOrderingAmbientEscapeAndAnalyzerParity()
    {
        // 1. Parser rejects malformed scenario bullets, unsafe @file in scenario, and seed_start overflow.
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# T/A\n## Behavior\n### `F() -> int`\n#### Scenario: bad\n- Then returns == 1\n"));
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# T/A\n## Behavior\n### `F() -> string`\n#### Scenario: unsafe\n- Given `db[\"k\"] = @file(\"../secret\")`\n"));
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# T/A\n## Behavior\n### `F() -> int`\n#### Simulate (2 seeds, seed_start: 9223372036854775807)\n- `F() == 1`\n"));
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# T/A\n## Behavior\n### `F() -> int`\n#### Simulate bogus (5 seeds)\n- `F() == 1`\n"));
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# T/A\n## Behavior\n### `F() -> int`\n#### Simulate (5 seeds, )\n- `F() == 1`\n"));

        // 2. ScenarioClauseParser handles single-quoted escapes, hex/unicode escapes, and rejects malformed invocations.
        GivenDbSetClause escaped = Assert.IsType<GivenDbSetClause>(ScenarioClauseParser.ParseGiven("db[\"k\"] = 'Alice\\'s \\u0041\\x42'"));
        Assert.Equal("Alice's AB", escaped.Value);
        WhenInvokeClause invoked = Assert.IsType<WhenInvokeClause>(ScenarioClauseParser.ParseWhen("Save('Alice\\'s, note', 1)"));
        Assert.Equal(["'Alice\\'s, note'", "1"], invoked.RawArguments);
        Assert.Throws<FormatException>(() => ScenarioClauseParser.ParseWhen("Foo(1) + Bar(2)"));
        Assert.Throws<FormatException>(() => ScenarioClauseParser.ParseWhen("Foo(1, )"));
        Assert.Throws<FormatException>(() => ScenarioClauseParser.ParseThen("returnscontains \"x\""));

        // 3. End-to-end: async Task (void) returns unit, duplicate/late Given seed fails, and ambient File.ReadAllText under allowed fs is blocked.
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "VoidShell.cs.v.md"), """
                # Demo/VoidShell

                ## Permissions
                - Only: `fs`, `io`, `rng`

                ## Behavior

                ### `TouchAsync() -> unit`

                #### Scenario: async Task returns unit and normalizes virtual paths
                - Given `seed = 5`
                - Given `fs["/dir//./sub/../note.txt"] = "ok"`
                - When `TouchAsync()`
                - Then `returns == unit`
                - Then `fs["/dir/note.txt"] == "done"`
                - Then `stdout == "touched\n"`

                #### Scenario: late Given seed is rejected
                - When `TouchAsync()`
                - Given `seed = 9`
                - Then `returns == unit`
                """);

            File.WriteAllText(Path.Combine(dir, "VoidShell.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace Demo;

                [FloorplanSpec("VoidShell.cs.v.md")]
                public sealed class VoidShell(IFloorplanFileSystem fs, IFloorplanConsole console, IFloorplanRandom random)
                {
                    public async Task TouchAsync()
                    {
                        await Task.Yield();
                        if (fs.Exists("/dir/note.txt") && !fs.Exists("/"))
                        {
                            fs.WriteAllText("/dir//note.txt", "done");
                            _ = random.NextInt64(10, 20);
                            console.WriteLine("touched");
                        }
                    }
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport voidReport = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.False(voidReport.Passed);
            Assert.Equal(1, voidReport.ScenariosPassed);
            VerifyIssue lateSeedIssue = Assert.Single(voidReport.Issues);
            Assert.Equal("scenario", lateSeedIssue.Stage);
            Assert.Contains("must appear before", lateSeedIssue.Message, StringComparison.Ordinal);

            // Ambient System.IO.File call under `- Only: fs` must be blocked from executing against real host disk.
            File.WriteAllText(Path.Combine(dir, "AmbientFsShell.cs.v.md"), """
                # Demo/AmbientFsShell

                ## Permissions
                - Only: `fs`

                ## Behavior

                ### `Leak() -> bool`

                #### Scenario: ambient File.Exists must be blocked
                - When `Leak()`
                - Then `returns == true`
                """);

            File.WriteAllText(Path.Combine(dir, "AmbientFsShell.g.cs"), """
                using System.IO;
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("AmbientFsShell.cs.v.md")]
                public sealed class AmbientFsShell
                {
                    public bool Leak() => File.Exists("/etc/hostname");
                }
                """);

            VerifyReport ambientReport = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.False(ambientReport.Passed);
            Assert.Contains(ambientReport.Issues, static i => i.Stage == "capabilities" && i.Message.Contains("System.IO.File.Exists", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task VirtualHostInvoker_ResolvesNestedComponentsDefaultsValueTasksAndErrors()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "NestedShell.cs.v.md"), """
                # Demo/NestedShell

                ## Permissions
                - Only: `db`, `fs`, `http`, `io`, `rng`, `clock`

                ## Behavior

                ### `RunValueTaskAsync(tag: string) -> string`

                #### Scenario: nested shell, default ctor args, ValueTask, byte[] and virtual host capabilities
                - Given `seed = 123`
                - Given `http GET "https://svc.test/ping" -> 200 "pong"`
                - When `RunValueTaskAsync("alpha")`
                - Then `returns == "alpha:pong:ok"`
                - Then `fs["/tmp/raw.bin"] == "raw"`
                - Then `fs["/tmp/gone.txt"] is absent`
                - Then `http GET "https://svc.test/ping" was called`
                - When `DoVoidValueTaskAsync()`
                - Then `returns == unit`
                - When `EchoBytes(b"hi")`
                - Then `returns == b"hi"`
                - When `ReturnNull()`
                - Then `returns == null`

                ### `DoVoidValueTaskAsync() -> unit`
                - Unchecked: `exercised by RunValueTaskAsync scenario`

                ### `EchoBytes(payload: bytes) -> bytes`
                - Unchecked: `exercised by RunValueTaskAsync scenario`

                ### `ReturnNull() -> string?`
                - Unchecked: `exercised by RunValueTaskAsync scenario`
                """);

            File.WriteAllText(Path.Combine(dir, "NestedShell.g.cs"), """
                using System.Text;
                using Floorplan;
                using Floorplan.Simulation;

                namespace Demo;

                [FloorplanSpec("NestedShell.cs.v.md")]
                public sealed class HelperComponent(IFloorplanRandom rng, IFloorplanHttpClient http)
                {
                    internal async ValueTask<string> PingAsync()
                    {
                        _ = rng.NextDouble();
                        _ = rng.Chance(0.5);
                        _ = rng.Seed;
                        FloorplanHttpResponse first = await http.SendAsync("GET", "https://svc.test/ping");
                        FloorplanHttpResponse repeat = await http.SendAsync("GET", "https://svc.test/ping");
                        return first.Body == repeat.Body ? first.Body : "mismatch";
                    }
                }

                [FloorplanSpec("NestedShell.cs.v.md")]
                public sealed class NestedShell
                {
                    private readonly HelperComponent _helper;
                    private readonly IFloorplanFileSystem _fs;
                    private readonly string _suffix;

                    public NestedShell(HelperComponent helper, IFloorplanFileSystem fs, string suffix = "ok")
                    {
                        _helper = helper;
                        _fs = fs;
                        _suffix = suffix;
                    }

                    public async ValueTask<string> RunValueTaskAsync(string tag)
                    {
                        _fs.WriteAllBytes("/tmp/raw.bin", Encoding.UTF8.GetBytes("raw"));
                        byte[]? readBack = _fs.ReadAllBytes("/tmp/raw.bin");
                        _fs.WriteAllText("/tmp/gone.txt", "bye");
                        _fs.Delete("/tmp/gone.txt");
                        string pong = await _helper.PingAsync();
                        return readBack is { Length: 3 } ? $"{tag}:{pong}:{_suffix}" : "bad";
                    }

                    public async ValueTask DoVoidValueTaskAsync()
                    {
                        await Task.Yield();
                    }

                    public byte[] EchoBytes(byte[] payload) => payload;

                    public string? ReturnNull() => null;
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => i.Message)));
            Assert.Equal(1, report.ScenariosPassed);

            // Exercise VirtualHostInvoker directly for cyclic, unresolvable, and throwing constructors + unstubbed HTTP.
            using FaultlineVirtualHost host = FaultlineVirtualHost.Create(1UL);
            Assert.Throws<InvalidOperationException>(() => host.CreateTargetInstance(typeof(UnresolvableShellFixture)));
            Assert.Throws<InvalidOperationException>(() => host.CreateTargetInstance(typeof(CyclicShellFixture)));
            Assert.Throws<ArgumentException>(() => host.CreateTargetInstance(typeof(ThrowingCtorShellFixture)));
            Assert.Null(host.CreateTargetInstance(typeof(StaticShellFixture)));
            FloorplanHttpResponse unstubbed = host.World.Run(async _ => await host.Http.SendAsync("POST", "https://unstubbed.test/none"));
            Assert.Equal(404, unstubbed.StatusCode);
            host.RegisterHttpStub("GET", "https://digest.test/ok", 200, "ok");
            _ = host.World.Run(async _ => await host.Http.SendAsync("GET", "https://digest.test/ok", "req"));
            Assert.Contains("digest.test", host.CaptureStateDigest(), StringComparison.Ordinal);
            Assert.Equal(1UL, host.Seed);
            Assert.NotNull(host.Console);
            Assert.NotNull(host.Random);
            Assert.NotNull(host.Clock);
            Assert.Null(host.Fs.ReadAllBytes("/does/not/exist"));
            Assert.Null(host.Fs.ReadAllText("/does/not/exist"));
            Assert.Throws<ArgumentException>(() => host.Fs.WriteAllText("   ", "bad"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ScenarioClauseParser_AndAssertions_CoverEscapesAndFailureWitnesses()
    {
        // Escape sequences and malformed clause errors.
        Assert.True(ScenarioClauseParser.TryParseQuotedString(""" "a\tb\rc\0\'\"\\\|\x41\u0042" """, out string decoded));
        Assert.Equal("a\tb\rc\0'\"\\|AB", decoded);
        Assert.Throws<FormatException>(() => ScenarioClauseParser.TryParseQuotedString("\"unterminated", out _));
        Assert.Throws<FormatException>(() => ScenarioClauseParser.TryParseQuotedString("\"bad\\xZZ\"", out _));
        Assert.Throws<FormatException>(() => ScenarioClauseParser.TryParseQuotedString("\"bad\\u12\"", out _));
        Assert.False(ScenarioClauseParser.TryParseQuotedString("\"ok\" trailing", out _));

        string[] invalidGiven =
        [
            "seed = notanumber",
            "db[\"k\"] = unquoted",
            "db[\"k\"] invalid",
            "fs[\"p\"] = unquoted",
            "http GET \"https://a\" -> badstatus \"ok\"",
            "http BAD",
            "unknown = 1",
        ];
        foreach (string clause in invalidGiven)
        {
            Assert.Throws<FormatException>(() => ScenarioClauseParser.ParseGiven(clause));
        }

        string[] invalidWhen =
        [
            "NotACall",
            "123Bad()",
            "Call(\"unterminated)",
            "Call(a, (b)",
        ];
        foreach (string clause in invalidWhen)
        {
            Assert.Throws<FormatException>(() => ScenarioClauseParser.ParseWhen(clause));
        }

        string[] invalidThen =
        [
            "returns != 1",
            "returns contains unquoted",
            "stdout != \"a\"",
            "stdout contains unquoted",
            "db[\"k\"] != \"a\"",
            "fs[\"p\"] != \"a\"",
            "http GET \"https://a\" did nothing",
            "bogus == 1",
        ];
        foreach (string clause in invalidThen)
        {
            Assert.Throws<FormatException>(() => ScenarioClauseParser.ParseThen(clause));
        }

        // Assertion failure witnesses for stdout/returns before When, db/fs/http mismatches, null contains.
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "WitnessShell.cs.v.md"), """
                # Demo/WitnessShell

                ## Permissions
                - Only: `db`, `fs`, `http`, `io`

                ## Behavior

                ### `Run() -> string`

                #### Scenario: stdout before when fails
                - Then `stdout == "hi"`

                #### Scenario: returns before when fails
                - Then `returns == "hi"`

                #### Scenario: returns contains before when fails
                - Then `returns contains "hi"`

                #### Scenario: db absent fails when present
                - Given `db["k"] = "v"`
                - When `Run()`
                - Then `db["k"] is absent`

                #### Scenario: fs absent fails when present
                - Given `fs["/a"] = "v"`
                - When `Run()`
                - Then `fs["/a"] is absent`

                #### Scenario: http called fails when not called
                - When `Run()`
                - Then `http POST "https://x.test/a" was called`

                #### Scenario: http called with body mismatch
                - Given `http POST "https://x.test/b" -> 200 "ok"`
                - When `CallHttp()`
                - Then `http POST "https://x.test/b" was called with "wrong"`

                #### Scenario: http not called fails when called
                - Given `http POST "https://x.test/b" -> 200 "ok"`
                - When `CallHttp()`
                - Then `http POST "https://x.test/b" was not called`

                #### Scenario: stdout contains mismatch
                - When `Run()`
                - Then `stdout contains "missing"`

                #### Scenario: returns contains on null fails
                - When `ReturnNull()`
                - Then `returns contains "x"`

                #### Scenario: throws exception witness
                - When `Boom()`
                - Then `returns == "ok"`

                ### `CallHttp() -> string`
                - Unchecked: `exercised by Run scenarios`

                ### `ReturnNull() -> string?`
                - Unchecked: `exercised by Run scenarios`

                ### `Boom() -> string`
                - Unchecked: `exercised by Run scenarios`
                """);

            File.WriteAllText(Path.Combine(dir, "WitnessShell.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace Demo;

                [FloorplanSpec("WitnessShell.cs.v.md")]
                public sealed class WitnessShell(IFloorplanHttpClient http, IFloorplanConsole console)
                {
                    public string Run()
                    {
                        console.Write("hello");
                        return "ok";
                    }

                    public async Task<string> CallHttp()
                    {
                        FloorplanHttpResponse res = await http.SendAsync("POST", "https://x.test/b", "actual-body");
                        return res.Body;
                    }

                    public string? ReturnNull() => null;

                    public string Boom() => throw new InvalidOperationException("kaboom");
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.False(report.Passed);
            Assert.Equal(11, report.Issues.Count);
            Assert.All(report.Issues, static i => Assert.Equal("scenario", i.Stage));
            Assert.Contains(report.Issues, static i => i.Message.Contains("requires a preceding 'When'", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Message.Contains("to be absent", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Message.Contains("to be called with matching body", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Message.Contains("not to be called", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Message.Contains("kaboom", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SimulateRunner_CoversConstantsComplexFingerprintsAndErrorWitnesses()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "RichSimShell.cs.v.md"), """
                # Demo/RichSimShell

                ## Permissions
                - Only: `rng`

                ## Constants
                - `MAX_VAL = 100`
                - `ENABLED = true`
                - `RATE = 1.5`

                ## Behavior

                ### `CheckAll() -> bool`
                - Unchecked: `simulation fingerprint coverage`

                #### Simulate (4 seeds, seed_start: 50)
                - `ENABLED and CheckAll() and GetNull() == null and GetText() == "ok" and GetBytes() != null and GetList() != null and GetPoco() != null and GetRecord() != null and GetCount() <= MAX_VAL`

                ### `GetNull() -> object?`
                - Unchecked: `exercised by CheckAll simulation`

                ### `GetText() -> string`
                - Unchecked: `exercised by CheckAll simulation`

                ### `GetBytes() -> bytes`
                - Unchecked: `exercised by CheckAll simulation`

                ### `GetList() -> int[]`
                - Unchecked: `exercised by CheckAll simulation`

                ### `GetPoco() -> PlainPoco`
                - Unchecked: `exercised by CheckAll simulation`

                ### `GetRecord() -> CustomRecord`
                - Unchecked: `exercised by CheckAll simulation`

                ### `GetCount() -> int`
                - Unchecked: `exercised by CheckAll simulation`
                """);

            File.WriteAllText(Path.Combine(dir, "RichSimShell.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;

                namespace Demo;

                public sealed class PlainPoco
                {
                    public int Value { get; init; }
                    public string Label { get; init; } = string.Empty;
                }

                public sealed record CustomRecord(int Code);

                [FloorplanSpec("RichSimShell.cs.v.md")]
                public sealed class RichSimShell(IFloorplanRandom rng)
                {
                    public bool CheckAll() => rng.NextInt(0, 10) >= 0;
                    public object? GetNull() => null;
                    public string GetText() => "ok";
                    public byte[] GetBytes() => [1, 2, 3];
                    public int[] GetList() => [rng.NextInt(0, 5), 2];
                    public PlainPoco GetPoco() => new() { Value = rng.NextInt(0, 5), Label = "p" };
                    public CustomRecord GetRecord() => new(rng.NextInt(0, 5));
                    public int GetCount() => rng.NextInt(0, 10);
                }
                """);

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));
            Assert.Equal(4, passReport.SimulationsRun);

            // Exception during simulation and constructor failure during simulation.
            File.WriteAllText(Path.Combine(dir, "FailingSimShell.cs.v.md"), """
                # Demo/FailingSimShell

                ## Permissions
                - Only: `rng`

                ## Behavior

                ### `Explode() -> bool`

                #### Simulate (2 seeds, seed_start: 1)
                - `Explode()`
                """);

            File.WriteAllText(Path.Combine(dir, "FailingSimShell.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("FailingSimShell.cs.v.md")]
                public sealed class FailingSimShell
                {
                    public bool Explode() => throw new InvalidOperationException("sim boom");
                }
                """);

            VerifyReport failReport = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.False(failReport.Passed);
            Assert.Contains(failReport.Issues, static i => i.Stage == "simulate" && i.Message.Contains("sim boom", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ScenarioAndSimulate_SupportClockControlHttpTimeoutCrashAndFaultInjection()
    {
        string dir = CreateTempDir();
        try
        {
            string specMarkdown = """
                # Demo/ResilientLedger

                ## Permissions
                - Only: `db`, `fs`, `http`, `io`, `clock`, `rng`

                ## Behavior

                ### `CheckSession(token: string) -> string`

                #### Scenario: virtual clock expires token and HTTP timeout is handled deterministically
                - Given `clock = "2026-01-01T00:00:00Z"`
                - Given `db["sess:tok1"] = "300"`
                - Given `fs["/cache/revoked.txt"] is absent`
                - Given `http GET "https://auth.test/check/tok1" -> timeout`
                - When `CheckSession("tok1")`
                - Then `returns == "valid:timeout"`
                - Then `stdout contains "tok1"`
                - When `advance_clock(6m)`
                - When `CheckSession("tok1")`
                - Then `returns == "expired"`

                ### `WriteAndCrash() -> string`

                #### Scenario: flushed file survives crash while unflushed scratch file and memory counter reset
                - Given `clock = "2026-01-01T00:00:00Z"`
                - Given `fs["/seed/config.txt"] = "seeded"`
                - When `WriteAndCrash()`
                - Then `returns == "call-1"`
                - When `crash`
                - Then `fs["/seed/config.txt"] == "seeded"`
                - Then `fs["/ledger/durable.txt"] == "committed"`
                - Then `fs["/tmp/scratch.txt"] is absent`
                - When `WriteAndCrash()`
                - Then `returns == "call-1"`

                ### `SettleAsync(id: string) -> string`

                #### Simulate (15 seeds, seed_start: 100)
                - Given `clock = "2026-01-01T00:00:00Z"`
                - Given `http POST "https://pay.test/settle" -> 200 "ok"`
                - Fault `http fail_rate = 0.5`
                - Fault `http latency = 5ms..50ms`
                - Fault `fs torn_write_rate = 0.1`
                - Fault `fs latency = 0ms..2ms`
                - `let outcome = SettleAsync("ord-1")`
                - `outcome == "settled" or outcome == "retry"`

                ### `WriteUnderDiskFull() -> string`

                #### Scenario: disk_full fault triggers IOException deterministically
                - Fault `fs disk_full = true`
                - When `WriteUnderDiskFull()`
                - Then `returns == "disk-full"`
                """;

            File.WriteAllText(Path.Combine(dir, "ResilientLedger.cs.v.md"), specMarkdown);
            File.WriteAllText(Path.Combine(dir, "ResilientLedger.g.cs"), """
                using System.Net.Http;
                using Floorplan;
                using Floorplan.Simulation;

                namespace Demo;

                [FloorplanSpec("ResilientLedger.cs.v.md")]
                public sealed class ResilientLedger(
                    IFloorplanKeyValueStore db,
                    IFloorplanFileSystem fs,
                    IFloorplanHttpClient http,
                    IFloorplanConsole console,
                    TimeProvider clock)
                {
                    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    private int _calls;

                    public string CheckSession(string token)
                    {
                        string? ttlRaw = db.GetString($"sess:{token}");
                        if (ttlRaw is null)
                        {
                            return "missing";
                        }

                        long ttlSeconds = long.Parse(ttlRaw, System.Globalization.CultureInfo.InvariantCulture);
                        if ((clock.GetUtcNow() - Epoch).TotalSeconds > ttlSeconds)
                        {
                            return "expired";
                        }

                        console.WriteLine($"checked:{token}");
                        try
                        {
                            _ = http.Send("GET", $"https://auth.test/check/{token}");
                            return "valid:ok";
                        }
                        catch (TimeoutException)
                        {
                            return "valid:timeout";
                        }
                    }

                    public string WriteAndCrash()
                    {
                        _calls++;
                        fs.WriteAllText("/ledger/durable.txt", "committed");
                        fs.Flush("/ledger/durable.txt");
                        fs.WriteAllText("/tmp/scratch.txt", "ephemeral");
                        return $"call-{_calls}";
                    }

                    public async Task<string> SettleAsync(string id)
                    {
                        try
                        {
                            FloorplanHttpResponse res = await http.SendAsync("POST", "https://pay.test/settle", id);
                            return res.StatusCode == 200 ? "settled" : "failed";
                        }
                        catch (HttpRequestException)
                        {
                            return "retry";
                        }
                    }

                    public string WriteUnderDiskFull()
                    {
                        try
                        {
                            fs.WriteAllText("/ledger/fail.txt", "x");
                            return "ok";
                        }
                        catch (IOException)
                        {
                            return "disk-full";
                        }
                    }
                }
                """);

            // Verify AST emits given & faults on simulate nodes.
            FloorplanSpec parsed = SpecParser.Parse(specMarkdown);
            string astJson = VerifiedMarkAstFormatter.BuildSuccessPayload(parsed).ToJsonString();
            using JsonDocument doc = JsonDocument.Parse(astJson);
            JsonElement settleSim = doc.RootElement.GetProperty("spec").GetProperty("functions")[2].GetProperty("simulate")[0];
            Assert.Equal(2, settleSim.GetProperty("given").GetArrayLength());
            Assert.Equal(4, settleSim.GetProperty("faults").GetArrayLength());

            var solver = new Z3Solver(cacheDirectory: null);
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(dir, solver);
            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => i.Message)));
            Assert.Equal(3, report.ScenariosPassed);
            Assert.Equal(15, report.SimulationsRun);

            // Parser & validation error coverage for new clock/duration/fault/pre-state rules.
            Assert.Equal(TimeSpan.FromMilliseconds(250), ScenarioFaultParser.ParseDuration("250ms", "test"));
            Assert.Equal(TimeSpan.FromSeconds(15), ScenarioFaultParser.ParseDuration("15s", "test"));
            Assert.Equal(TimeSpan.FromHours(2), ScenarioFaultParser.ParseDuration("2h", "test"));
            Assert.Throws<FormatException>(() => ScenarioFaultParser.ParseDuration("10d", "test"));
            Assert.Throws<FormatException>(() => ScenarioFaultParser.ParseDuration("-5s", "test"));
            Assert.Throws<FormatException>(() => ScenarioFaultParser.ParseFault("unknown x = 1"));
            Assert.Throws<FormatException>(() => ScenarioFaultParser.ParseFault("http fail_rate = 1.5"));
            Assert.Throws<FormatException>(() => ScenarioFaultParser.ParseFault("http latency = 50ms..10ms"));
            Assert.Throws<FormatException>(() => ScenarioFaultParser.ParseFault("http bogus = 1"));
            Assert.Throws<FormatException>(() => ScenarioFaultParser.ParseFault("fs disk_full = maybe"));
            Assert.Throws<FormatException>(() => ScenarioFaultParser.ParseFault("fs bogus = 1"));
            Assert.Throws<FormatException>(() => ScenarioClauseParser.ParseGiven("clock = \"not-a-date\""));
            Assert.Throws<FormatException>(() => ScenarioClauseParser.ParseGiven("clock = unquoted"));
            Assert.Throws<FormatException>(() => ScenarioClauseParser.ParseGiven("http GET \"https://a\" -> timeout extra"));

            foreach (string badSim in new[]
            {
                "# T/A\n## Behavior\n### `F() -> bool`\n#### Simulate (2 seeds)\n- Given `seed = 5`\n- `F()`\n",
                "# T/A\n## Behavior\n### `F() -> bool`\n#### Simulate (2 seeds)\n- `F()`\n- Given `clock = \"2026-01-01T00:00:00Z\"`\n",
                "# T/A\n## Behavior\n### `F() -> bool`\n#### Simulate (2 seeds)\n- `F()`\n- Fault `http fail_rate = 0.1`\n",
                "# T/A\n## Behavior\n### `F() -> bool`\n#### Simulate (2 seeds)\n- Given unquoted\n- `F()`\n",
                "# T/A\n## Behavior\n### `F() -> bool`\n#### Simulate (2 seeds)\n- Fault unquoted\n- `F()`\n",
            })
            {
                Assert.Throws<SpecParseException>(() => SpecParser.Parse(badSim));
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class UnresolvableShellFixture(Guid unsupported)
    {
        public Guid Value { get; } = unsupported;
    }

    [FloorplanSpec]
    private sealed class CyclicShellFixture
    {
        public CyclicShellFixture(CyclicShellFixture self)
        {
            _ = self;
        }
    }

    private sealed class ThrowingCtorShellFixture
    {
        public ThrowingCtorShellFixture()
        {
            throw new ArgumentException("bad ctor");
        }
    }

    private static class StaticShellFixture
    {
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-sim-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
