using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using Floorplan.Analyzers;
using Floorplan.Spec;
using Floorplan.Tool;
using Floorplan.Tool.Mcp;
using Floorplan.Tool.Verification;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tests;

public sealed class VerifiedMark03ConformanceTests
{
    [Fact]
    public async Task Report03_EmitsEvidenceAndValidatesForeignEvidenceFailClosed()
    {
        string root = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "Ws.slnx"), string.Empty);

            // 1. Verify Floorplan produces valid verifiedmark-report/0.3 with digests + evidence[].
            string localSpec = Path.Combine(root, "Local.cs.v.md");
            string localImpl = Path.Combine(root, "Local.g.cs");
            File.WriteAllText(localSpec, """
                # Demo/Local

                ## Permissions
                - Only: `pure`
                - Deny: `net`

                ## Limits
                - Overflow: checked

                ## Behavior
                ### `AddOne(x: int) -> int`
                - Given `x < 1000`
                - Returns `result == x + 1`
                """);
            File.WriteAllText(localImpl, """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("Local.cs.v.md")]
                public static class Local
                {
                    public static int AddOne(int x) => x + 1;
                }
                """);

            using var jsonOut = new StringWriter();
            using var jsonErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["verify", localSpec, "--json", "--no-cache"], jsonOut, jsonErr));

            using (JsonDocument doc = JsonDocument.Parse(jsonOut.ToString()))
            {
                JsonElement r = doc.RootElement;
                Assert.Equal("verifiedmark-report/0.5", r.GetProperty("schema_version").GetString());
                Assert.Equal("verifiedmark-dotnet/0.5", r.GetProperty("profile").GetString());
                Assert.True(r.GetProperty("passed").GetBoolean());
                JsonElement ev = Assert.Single(r.GetProperty("evidence").EnumerateArray().ToList());
                Assert.Equal("Local.cs.v.md", ev.GetProperty("spec").GetString());
                Assert.Equal("verifiedmark-core/0.5", ev.GetProperty("core").GetString());
                Assert.Equal("verifiedmark-dotnet/0.5", ev.GetProperty("profile").GetString());
                Assert.True(ev.GetProperty("eligible").GetBoolean());
                Assert.Equal("checked", ev.GetProperty("effective_policy").GetProperty("overflow").GetString());
                Assert.Equal("only", ev.GetProperty("effective_policy").GetProperty("permissions").GetProperty("mode").GetString());
                Assert.Equal("net", ev.GetProperty("effective_policy").GetProperty("permissions").GetProperty("denied")[0].GetString());
                Assert.True(ev.GetProperty("checked_inputs").TryGetProperty("Local.g.cs", out JsonElement implDigest));
                Assert.StartsWith("sha256:", implDigest.GetString(), StringComparison.Ordinal);
            }

            // Partial run (skipExamplesAndFsm / functionFilter) must emit eligible: false.
            VerifyReport partial = await CoreProofRunner.VerifyTargetAsync(
                localSpec,
                new Z3Solver(cacheDirectory: null),
                functionFilter: new HashSet<string>(StringComparer.Ordinal) { "AddOne" },
                skipExamplesAndFsm: true);
            Assert.True(partial.Passed);
            Assert.NotNull(partial.Evidence);
            Assert.False(Assert.Single(partial.Evidence).Eligible);

            // Report formatter also serializes optional limits + artifact binding cleanly.
            var richEvidence = new VerificationEvidence(
                "Mod.cs.v.md",
                "sha256:" + new string('a', 64),
                VerifiedMarkReportFormatter.CoreId,
                VerifiedMarkReportFormatter.ProfileId,
                new EffectivePolicyEvidence(
                    new EffectivePermissionsEvidence("only", ["pure"], ["net"]),
                    "checked",
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["Timeout"] = "5s" }),
                new Dictionary<string, string>(StringComparer.Ordinal) { ["Mod.g.cs"] = "sha256:" + new string('b', 64) },
                Eligible: true,
                Artifact: new ArtifactBindingEvidence("Mod.dll", "sha256:" + new string('c', 64), "dotnet-il-v1"));
            string richJson = VerifiedMarkReportFormatter.SerializeReport(new VerifyReport(true, 1, 1, 0, [], Evidence: [richEvidence]), indented: false);
            Assert.Contains("\"artifact\":{\"path\":\"Mod.dll\"", richJson, StringComparison.Ordinal);
            Assert.Contains("\"limits\":{\"Timeout\":\"5s\"}", richJson, StringComparison.Ordinal);

            // 2. Foreign evidence[] validation with checked_inputs & all fail-closed rejection modes.
            string foreignSpec = Path.Combine(root, "pricing.rs.v.md");
            string foreignSrc = Path.Combine(root, "pricing.rs");
            File.WriteAllText(foreignSpec, """
                # rust/pricing

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Behavior
                ### `DoubleVal(x: i32) -> i32`
                - Given `0 <= x <= 1000`
                - Returns `result == x * 2`
                """);
            File.WriteAllText(foreignSrc, "pub fn double_val(x: i32) -> i32 { x * 2 }\n");
            string specDigest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(foreignSpec)));
            string srcDigest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(foreignSrc)));

            string consumerSpec = Path.Combine(root, "Buyer.cs.v.md");
            File.WriteAllText(consumerSpec, """
                # Demo/Buyer

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Imports
                - `Pricing` from `pricing.rs.v.md` (allow: `pure`)

                ## Behavior
                ### `Quad(x: int) -> int`
                - Given `0 <= x <= 500`
                - Returns `result == x * 4`
                """);
            File.WriteAllText(Path.Combine(root, "Buyer.g.cs"), """
                using Floorplan;
                namespace Demo;
                public static class Pricing { public static int DoubleVal(int x) => x * 2; }
                [FloorplanSpec("Buyer.cs.v.md")]
                public static class Buyer { public static int Quad(int x) => Pricing.DoubleVal(Pricing.DoubleVal(x)); }
                """);

            string sidecar = foreignSpec + ".verified.json";
            string MakeEvidenceReport(
                string core = "verifiedmark-core/0.3",
                string profile = "verifiedmark-rust/0.3",
                string topProfile = "verifiedmark-rust/0.3",
                string overflow = "checked",
                string permMode = "only",
                string capsJson = """["pure"]""",
                string checkedInputsJson = "",
                bool eligible = true,
                string diagnosticsJson = "[]",
                bool duplicateEntry = false,
                string? extraDigest = null)
            {
                string inputs = string.IsNullOrEmpty(checkedInputsJson) ? $$"""{"pricing.rs":"{{srcDigest}}"}""" : checkedInputsJson;
                string entry = $$"""
                    {
                      "spec": "pricing.rs.v.md",
                      "spec_digest": "{{specDigest}}",
                      "core": "{{core}}",
                      "profile": "{{profile}}",
                      "effective_policy": {
                        "permissions": { "mode": "{{permMode}}", "capabilities": {{capsJson}} },
                        "overflow": "{{overflow}}"
                      },
                      "checked_inputs": {{inputs}},
                      "eligible": {{(eligible ? "true" : "false")}}
                    }
                    """;
                string entries = duplicateEntry ? $"{entry},{entry}" : entry;
                string digestsProp = extraDigest is null ? string.Empty : $$""" "digests": { "pricing.rs.v.md": "{{extraDigest}}" }, """;
                return $$"""
                    {
                      "schema_version": "verifiedmark-report/0.3",
                      "profile": "{{topProfile}}",
                      "passed": true,
                      "stage": "ok",
                      "diagnostics": {{diagnosticsJson}},
                      {{digestsProp}}
                      "evidence": [{{entries}}]
                    }
                    """;
            }

            File.WriteAllText(sidecar, MakeEvidenceReport());
            VerifyReport ok = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver(cacheDirectory: null));
            Assert.True(ok.Passed, string.Join("; ", ok.Issues.Select(static i => i.Message)));

            // Reject every tampered/ineligible/policy-mismatched/stale variant at dependencies stage.
            (string CaseName, string Json)[] badReports =
            [
                ("ineligible", MakeEvidenceReport(eligible: false)),
                ("wrong overflow", MakeEvidenceReport(overflow: "unbounded")),
                ("wrong core", MakeEvidenceReport(core: "verifiedmark-core/0.2")),
                ("profile suffix mismatch", MakeEvidenceReport(profile: "verifiedmark-go/0.2", topProfile: "verifiedmark-go/0.2")),
                ("profile header mismatch", MakeEvidenceReport(profile: "verifiedmark-rust/0.3", topProfile: "verifiedmark-wasm/0.3")),
                ("permission escalation", MakeEvidenceReport(capsJson: """["http"]""")),
                ("unrestricted deny mode", MakeEvidenceReport(permMode: "deny", capsJson: "[]")),
                ("missing checked input", MakeEvidenceReport(checkedInputsJson: $$"""{"missing.rs":"{{srcDigest}}"}""")),
                ("escaping checked input", MakeEvidenceReport(checkedInputsJson: $$"""{"../outside.rs":"{{srcDigest}}"}""")),
                ("stale checked input digest", MakeEvidenceReport(checkedInputsJson: $$"""{"pricing.rs":"sha256:{{new string('0', 64)}}"}""")),
                ("ambiguous duplicate evidence", MakeEvidenceReport(duplicateEntry: true)),
                ("error diagnostic on passed report", MakeEvidenceReport(diagnosticsJson: """[{"stage":"proof","severity":"error","message":"bad"}]""")),
                ("mismatched digests map", MakeEvidenceReport(extraDigest: "sha256:" + new string('0', 64))),
            ];

            foreach ((string caseName, string badJson) in badReports)
            {
                File.WriteAllText(sidecar, badJson);
                VerifyReport bad = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver(cacheDirectory: null));
                Assert.False(bad.Passed, $"Expected '{caseName}' to fail closed.");
                Assert.Contains(bad.Issues, static i => i.Stage == "dependencies");
            }

            // Modifying pricing.rs on disk invalidates checked_inputs!
            File.WriteAllText(sidecar, MakeEvidenceReport());
            File.WriteAllText(foreignSrc, "pub fn double_val(x: i32) -> i32 { x + 1 }\n");
            VerifyReport staleSrc = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver(cacheDirectory: null));
            Assert.False(staleSrc.Passed);
            Assert.Contains(staleSrc.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("checked_inputs", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FuzzOneRunEndpointRule_RejectsVaryingAndSupportsConstantsAndBuf()
    {
        string[] invalidFuzzSpecs =
        [
            "# T\n## Behavior\n### `F(x: int) -> bool`\n#### Fuzz (1 runs, `x`: int(1..=2))\n- `F(x) == true`\n",
            "# T\n## Behavior\n### `F(x: long) -> bool`\n#### Fuzz (1 runs, `x`: long(0x1..=0x2))\n- `F(x) == true`\n",
            "# T\n## Behavior\n### `F(s: bytes) -> bool`\n#### Fuzz (1 runs, `s`: bytes(0..=4))\n- `len(s) >= 0`\n",
            "# T\n## Behavior\n### `F(s: string) -> bool`\n#### Fuzz (1 runs, `s`: ascii(1..=3))\n- `len(s) >= 1`\n",
            "# T\n## Behavior\n### `F(b: buf) -> bool`\n#### Fuzz (1 runs, `b`: buf(1..=1, 5..=MAX))\n- `len(b) == 1`\n## Constants\n- `MAX = 9`\n",
            "# T\n## Behavior\n### `F(b: buf) -> bool`\n#### Fuzz (1 runs, `b`: buf(1..=2, 5..=5))\n- `len(b) >= 1`\n",
        ];

        foreach (string bad in invalidFuzzSpecs)
        {
            Assert.Throws<SpecParseException>(() => SpecParser.Parse(bad));
            Assert.Contains(RunSpecGenerator("BadFuzz.cs.v.md", bad), static d => d.Id == "FP0001");
        }

        // Valid 1-run singleton with trailing ## Constants and 2-run varying buf generator.
        string dir = CreateTempDir();
        try
        {
            string specPath = Path.Combine(dir, "BufFuzz.cs.v.md");
            string specText = """
                # Demo/BufFuzz

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Check(x: int) -> bool`
                - Returns `result == (x <= LIMIT)`

                #### Fuzz (1 runs, `x`: int(7..=LIMIT))
                - `Check(x) == true`

                #### Fuzz (2 runs, `x`: int(6..=8), `b`: buf(1..=2, 5..=9))
                - `Check(x) == (x <= LIMIT)`
                - `len(b) >= 1`

                ## Constants
                - `LIMIT = 7`
                """;
            File.WriteAllText(specPath, specText);
            File.WriteAllText(Path.Combine(dir, "BufFuzz.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("BufFuzz.cs.v.md")]
                public static class BufFuzz
                {
                    public static bool Check(int x) => x <= 7;
                }
                """);

            Assert.Empty(RunSpecGenerator("BufFuzz.cs.v.md", specText));
            FloorplanSpec parsed = SpecParser.Parse(specText);
            string astJson = VerifiedMarkAstFormatter.BuildSuccessPayload(parsed).ToJsonString();
            Assert.Contains("buf(1..=2, 5..=9)", astJson, StringComparison.Ordinal);

            VerifyReport report = await CoreProofRunner.VerifyTargetAsync(specPath, new Z3Solver(cacheDirectory: null));
            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => i.Message)));
            Assert.Equal(3, report.FuzzRuns);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ScenarioHttpCountsAndModeledFailures_WorkEndToEndAndRejectNonModeled()
    {
        // Parse-time rejection of malformed HTTP count and fails with clauses in Core & Analyzer.
        string[] invalidScenarioSpecs =
        [
            "# T\n## Permissions\n- Allow: `http`\n## Behavior\n### `P() -> bool`\n#### Scenario: neg\n- When `P()`\n- Then `http GET \"https://a.test/x\" was called -1 times`\n",
            "# T\n## Permissions\n- Allow: `http`\n## Behavior\n### `P() -> bool`\n#### Scenario: nonint\n- When `P()`\n- Then `http GET \"https://a.test/x\" was called two times`\n",
            "# T\n## Permissions\n- Allow: `http`\n## Behavior\n### `P() -> bool`\n#### Scenario: badtail\n- When `P()`\n- Then `http GET \"https://a.test/x\" was called 1 times extra`\n",
            "# T\n## Behavior\n### `P() -> bool`\n#### Scenario: bare fails\n- When `P()`\n- Then `fails`\n",
            "# T\n## Behavior\n### `P() -> bool`\n#### Scenario: empty fault\n- When `P()`\n- Then `fails with \"\"`\n",
            "# T\n## Behavior\n### `P() -> bool`\n#### Scenario: unquoted fault\n- When `P()`\n- Then `fails with timeout`\n",
            "# T\n## Behavior\n### `P() -> bool`\n#### Scenario: trailing fails\n- When `P()`\n- Then `fails with \"timeout\" extra`\n",
        ];

        foreach (string bad in invalidScenarioSpecs)
        {
            Assert.Throws<SpecParseException>(() => SpecParser.Parse(bad));
            Assert.Contains(RunSpecGenerator("BadScen.cs.v.md", bad), static d => d.Id == "FP0001");
        }

        // Runtime: cumulative + last-call HTTP counts (incl. timeouts & advance_clock) + modeled failure settling + continuation.
        string dir = CreateTempDir();
        try
        {
            string specPath = Path.Combine(dir, "RetryWorker.cs.v.md");
            File.WriteAllText(specPath, """
                # Orders/RetryWorker

                ## Permissions
                - Only: `http`, `db`, `clock`

                ## Behavior

                ### `Charge(orderId: int) -> bool`
                - Given `orderId > 0`

                #### Scenario: timeout retry counts and modeled failure settles cleanly
                - Given `clock = "2026-01-01T00:00:00Z"`
                - Given `http POST "https://pay.test/charge" -> timeout`
                - Given `http POST "https://pay.test/charge" -> 503 'down'`
                - Then `http POST "https://pay.test/charge" was called 0 times`
                - When `Charge(1)`
                - Then `fails with "service_unavailable"`
                - Then `db["last_order"] == "1:failed"`
                - Then `http POST "https://pay.test/charge" was called 2 times in last call`
                - Then `http POST "https://pay.test/charge" was called 2 times`
                - When `advance_clock(30s)`
                - Then `http POST "https://pay.test/charge" was called 2 times in last call`
                - Given `http POST "https://pay.test/charge" -> 200 'ok'`
                - When `Charge(2)`
                - Then `returns == true`
                - Then `db["last_order"] == "2:ok"`
                - Then `http POST "https://pay.test/charge" was called 1 times in last call`
                - Then `http POST "https://pay.test/charge" was called 3 times`

                #### Scenario: standard exceptions map to documented fault names and single quotes work
                - When `ThrowKind(1)`
                - Then `fails with 'invalid_operation'`
                - When `ThrowKind(2)`
                - Then `fails with "invalid_argument"`
                - When `ThrowKind(3)`
                - Then `fails with "key_not_found"`
                - When `ThrowKind(4)`
                - Then `fails with "timeout"`
                - When `ThrowKind(5)`
                - Then `fails with "http_error"`
                - When `ThrowKind(6)`
                - Then `fails with "unauthorized"`
                - When `ThrowKind(7)`
                - Then `fails with "canceled"`

                ### `ThrowKind(kind: int) -> bool`
                - Unchecked: `fault classifier test helper`
                """);
            File.WriteAllText(Path.Combine(dir, "RetryWorker.g.cs"), """
                using System.Net.Http;
                using Floorplan;
                using Floorplan.Simulation;

                namespace Orders;

                public sealed class ServiceUnavailableException(string message) : Exception(message);

                [FloorplanSpec("RetryWorker.cs.v.md")]
                public sealed class RetryWorker(IFloorplanHttpClient http, IFloorplanKeyValueStore db, TimeProvider clock)
                {
                    public bool Charge(int orderId)
                    {
                        _ = clock.GetUtcNow();
                        FloorplanHttpResponse resp;
                        try
                        {
                            resp = http.Send("POST", "https://pay.test/charge", $"{orderId}");
                        }
                        catch (TimeoutException)
                        {
                            resp = http.Send("POST", "https://pay.test/charge", $"{orderId}");
                        }

                        if (resp.StatusCode == 503)
                        {
                            db.SetString("last_order", $"{orderId}:failed");
                            throw new ServiceUnavailableException("gateway unavailable");
                        }

                        db.SetString("last_order", $"{orderId}:ok");
                        return resp.StatusCode == 200;
                    }

                    public bool ThrowKind(int kind) => kind switch
                    {
                        1 => throw new InvalidOperationException("bad state"),
                        2 => throw new ArgumentException("bad arg"),
                        3 => throw new KeyNotFoundException("missing"),
                        4 => throw new TimeoutException("slow"),
                        5 => throw new HttpRequestException("net"),
                        6 => throw new UnauthorizedAccessException("denied"),
                        7 => throw new OperationCanceledException("cancel"),
                        8 => throw new NotImplementedException("unimplemented"),
                        9 => throw new ArgumentException("Precondition violated for Orders/RetryWorker.ThrowKind: Given 'kind > 0'"),
                        _ => true,
                    };
                }
                """);

            VerifyReport ok = await CoreProofRunner.VerifyTargetAsync(specPath, new Z3Solver(cacheDirectory: null));
            Assert.True(ok.Passed, string.Join("; ", ok.Issues.Select(static i => i.Message)));
            Assert.Equal(2, ok.ScenariosPassed);

            // Negative runtime scenarios: last call before When, count mismatch, unsettled failure,
            // wrong fault, succeeded when fails expected, violated precondition, guard precondition, NotImplementedException.
            File.WriteAllText(specPath, """
                # Orders/RetryWorker

                ## Permissions
                - Only: `http`, `db`, `clock`

                ## Behavior

                ### `Charge(orderId: int) -> bool`
                - Given `orderId > 0`

                #### Scenario: last call before When fails
                - Then `http POST "https://pay.test/charge" was called 0 times in last call`

                #### Scenario: wrong http count fails
                - Given `http POST "https://pay.test/charge" -> 200 'ok'`
                - When `Charge(1)`
                - Then `http POST "https://pay.test/charge" was called 2 times in last call`

                #### Scenario: unsettled modeled failure fails
                - Given `http POST "https://pay.test/charge" -> 503 'down'`
                - When `Charge(1)`

                #### Scenario: wrong fault name fails
                - When `ThrowKind(1)`
                - Then `fails with "timeout"`

                #### Scenario: fails with when succeeded fails
                - When `ThrowKind(99)`
                - Then `fails with "timeout"`

                #### Scenario: violated Given precondition NEVER satisfies fails with
                - When `Charge(-1)`
                - Then `fails with "invalid_argument"`

                #### Scenario: guard precondition exception NEVER satisfies fails with
                - When `ThrowKind(9)`
                - Then `fails with "invalid_argument"`

                #### Scenario: infrastructure NotImplementedException NEVER satisfies fails with
                - When `ThrowKind(8)`
                - Then `fails with "not_implemented"`

                ### `ThrowKind(kind: int) -> bool`
                - Unchecked: `fault classifier test helper`
                """);

            VerifyReport bad = await CoreProofRunner.VerifyTargetAsync(specPath, new Z3Solver(cacheDirectory: null));
            Assert.False(bad.Passed);
            Assert.Equal(8, bad.Issues.Count);
            Assert.All(bad.Issues, static i => Assert.Equal("scenario", i.Stage));
            Assert.Contains(bad.Issues, static i => i.Message.Contains("requires a preceding 'When'", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Message.Contains("to be called 2 times in last call, but was called 1 times", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Message.Contains("ServiceUnavailableException", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Message.Contains("expected modeled failure 'timeout', but invocation failed with 'invalid_operation'", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Message.Contains("invocation succeeded", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Message.Contains("precondition violated", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(bad.Issues, static i => i.Message.Contains("non-modeled ArgumentException", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Message.Contains("non-modeled NotImplementedException", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SimulateLetBindings_EvaluateOncePerSeedAndRejectInvalidSyntax()
    {
        string[] invalidSimulateSpecs =
        [
            "# T\n## Behavior\n### `Roll() -> int`\n#### Simulate (2 seeds)\n- `let result = Roll()`\n- `result >= 0`\n",
            "# T\n## Behavior\n### `Roll() -> int`\n#### Simulate (2 seeds)\n- `let a = Roll()`\n- `let a = Roll()`\n- `a >= 0`\n",
            "# T\n## Behavior\n### `Roll() -> int`\n#### Simulate (2 seeds)\n- `let a = Roll()`\n- Given `db[\"k\"] = \"v\"`\n- `a >= 0`\n",
            "# T\n## Behavior\n### `Roll() -> int`\n#### Simulate (2 seeds)\n- `let a = Roll()`\n- Fault `http fail_rate = 0.1`\n- `a >= 0`\n",
            "# T\n## Behavior\n### `Roll() -> int`\n#### Simulate (2 seeds)\n- `let 1bad = Roll()`\n- `true`\n",
            "# T\n## Behavior\n### `Roll() -> int`\n#### Simulate (2 seeds)\n- `let a = Roll()`\n",
        ];

        foreach (string bad in invalidSimulateSpecs)
        {
            Assert.Throws<SpecParseException>(() => SpecParser.Parse(bad));
            Assert.Contains(RunSpecGenerator("BadSim.cs.v.md", bad), static d => d.Id == "FP0001");
        }

        // Runtime stateful call-count proof: `let` invokes NextTicket() ONCE, reused across properties,
        // explicit second call invokes a second time, and state + bindings reset across seeds & replay!
        string dir = CreateTempDir();
        try
        {
            string specPath = Path.Combine(dir, "TicketCounter.cs.v.md");
            string specText = """
                # Demo/TicketCounter

                ## Permissions
                - Only: `db`, `rng`

                ## Behavior

                ### `NextTicket() -> int`

                #### Simulate (5 seeds, seed_start: 10)
                - Given `db["seq"] = "0"`
                - `let first = NextTicket()`
                - `first == 1`
                - `first == 1 and first > 0`
                - `let second = NextTicket()`
                - `second == 2`
                - `first + second == 3`
                """;
            File.WriteAllText(specPath, specText);
            File.WriteAllText(Path.Combine(dir, "TicketCounter.g.cs"), """
                using System.Globalization;
                using Floorplan;
                using Floorplan.Simulation;

                namespace Demo;

                [FloorplanSpec("TicketCounter.cs.v.md")]
                public sealed class TicketCounter(IFloorplanKeyValueStore db, IFloorplanRandom rng)
                {
                    public int NextTicket()
                    {
                        _ = rng.NextInt(0, 100);
                        int cur = int.Parse(db.GetString("seq") ?? "0", CultureInfo.InvariantCulture);
                        int next = cur + 1;
                        db.SetString("seq", next.ToString(CultureInfo.InvariantCulture));
                        return next;
                    }
                }
                """);

            Assert.Empty(RunSpecGenerator("TicketCounter.cs.v.md", specText));
            FloorplanSpec parsed = SpecParser.Parse(specText);
            string astJson = VerifiedMarkAstFormatter.BuildSuccessPayload(parsed).ToJsonString();
            using (JsonDocument astDoc = JsonDocument.Parse(astJson))
            {
                JsonElement simNode = astDoc.RootElement.GetProperty("spec").GetProperty("functions")[0].GetProperty("simulate")[0];
                Assert.Equal(2, simNode.GetProperty("bindings").GetArrayLength());
                Assert.Equal("first", simNode.GetProperty("bindings")[0].GetProperty("name").GetString());
                Assert.Equal("NextTicket()", simNode.GetProperty("bindings")[0].GetProperty("expression").GetString());
            }

            VerifyReport ok = await CoreProofRunner.VerifyTargetAsync(specPath, new Z3Solver(cacheDirectory: null));
            Assert.True(ok.Passed, string.Join("; ", ok.Issues.Select(static i => i.Message)));
            Assert.Equal(5, ok.SimulationsRun);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task SequenceParticipants_ExplicitMultiReceiverDispatchAndDependencyFailures()
    {
        // Parse-time rejection of duplicate alias & malformed participant declaration.
        string dupAlias = """
            # Demo/DupSeq
            ## Sequence: dup
            ```mermaid
            sequenceDiagram
                participant Api as checkout/gateway
                actor Api as billing/ledger
                Api->>Api: Ping()
            ```
            """;
        Assert.Throws<SpecParseException>(() => SpecParser.Parse(dupAlias));
        Assert.Contains(RunSpecGenerator("DupSeq.cs.v.md", dupAlias), static d => d.Id == "FP0001");

        string badTarget = """
            # Demo/BadSeq
            ## Sequence: empty target
            ```mermaid
            sequenceDiagram
                participant Api as   
                Api->>Api: Ping()
            ```
            """;
        Assert.Throws<SpecParseException>(() => SpecParser.Parse(badTarget));
        Assert.Contains(RunSpecGenerator("BadSeq.cs.v.md", badTarget), static d => d.Id == "FP0001");

        string dir = CreateTempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "checkout"));
            Directory.CreateDirectory(Path.Combine(dir, "billing"));

            string gatewaySpec = Path.Combine(dir, "checkout", "gateway.cs.v.md");
            string gatewayMd = """
                # checkout/gateway

                ## Permissions
                - Only: `pure`

                ## Behavior
                ### `Dispatch(orderId: int) -> bool`
                - Returns `result == (orderId > 0)`

                ## Sequence: explicit multi-receiver checkout
                - Seed: `7`
                ```mermaid
                sequenceDiagram
                    participant Client
                    participant Gateway as checkout/gateway
                    actor Ledger as billing/ledger
                    Client->>Gateway: Dispatch(1)
                    Gateway-->>Client: true
                    Gateway->>Ledger: Record(1)
                    Ledger-->>Gateway: true
                ```
                """;
            File.WriteAllText(gatewaySpec, gatewayMd);
            File.WriteAllText(Path.Combine(dir, "checkout", "gateway.g.cs"), """
                using Floorplan;
                namespace Checkout;
                [FloorplanSpec("gateway.cs.v.md")]
                public static class Gateway { public static bool Dispatch(int orderId) => orderId > 0; }
                """);

            File.WriteAllText(Path.Combine(dir, "billing", "ledger.cs.v.md"), """
                # billing/ledger

                ## Permissions
                - Only: `pure`

                ## Behavior
                ### `Record(orderId: int) -> bool`
                - Returns `result == (orderId > 0)`
                """);
            File.WriteAllText(Path.Combine(dir, "billing", "ledger.g.cs"), """
                using Floorplan;
                namespace Billing;
                [FloorplanSpec("ledger.cs.v.md")]
                public static class Ledger { public static bool Record(int orderId) => orderId > 0; }
                """);

            // AST 0.3 serializes sequence participants & seed.
            FloorplanSpec parsed = SpecParser.Parse(gatewayMd);
            string astJson = VerifiedMarkAstFormatter.BuildSuccessPayload(parsed).ToJsonString();
            using (JsonDocument astDoc = JsonDocument.Parse(astJson))
            {
                JsonElement seqNode = astDoc.RootElement.GetProperty("spec").GetProperty("sequences")[0];
                Assert.Equal(7UL, seqNode.GetProperty("seed").GetUInt64());
                Assert.Equal(3, seqNode.GetProperty("participants").GetArrayLength());
                Assert.Equal(JsonValueKind.Null, seqNode.GetProperty("participants")[0].GetProperty("target").ValueKind);
                Assert.Equal("checkout/gateway", seqNode.GetProperty("participants")[1].GetProperty("target").GetString());
                Assert.Equal("billing/ledger", seqNode.GetProperty("participants")[2].GetProperty("target").GetString());
            }

            // Full workspace verify resolves both modules and executes sequence cleanly!
            VerifyReport ok = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver(cacheDirectory: null));
            Assert.True(ok.Passed, string.Join("; ", ok.Issues.Select(static i => i.Message)));
            Assert.Equal(1, ok.ScenariosPassed);

            // Ambiguous short target across two modules with same leaf name fails at dependencies stage!
            Directory.CreateDirectory(Path.Combine(dir, "alt"));
            File.WriteAllText(Path.Combine(dir, "alt", "ledger.cs.v.md"), """
                # alt/ledger
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Record(orderId: int) -> bool`
                - Returns `result == (orderId > 0)`
                """);
            File.WriteAllText(Path.Combine(dir, "alt", "ledger.g.cs"), """
                using Floorplan;
                namespace Alt;
                [FloorplanSpec("ledger.cs.v.md")]
                public static class AltLedger { public static bool Record(int orderId) => orderId > 0; }
                """);
            File.WriteAllText(gatewaySpec, """
                # checkout/gateway
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Dispatch(orderId: int) -> bool`
                - Returns `result == (orderId > 0)`

                ## Sequence: ambiguous short target
                ```mermaid
                sequenceDiagram
                    participant Client
                    participant L as ledger
                    Client->>L: Record(1)
                    L-->>Client: true
                ```
                """);

            VerifyReport ambig = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver(cacheDirectory: null));
            Assert.False(ambig.Passed);
            Assert.Contains(ambig.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("ambiguous", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static ImmutableArray<Diagnostic> RunSpecGenerator(string fileName, string markdown)
    {
        CSharpCompilation compilation = CSharpCompilation.Create("TestAsm");
        var generator = new FloorplanSpecGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText(fileName, markdown)]);
        driver = driver.RunGenerators(compilation);
        return driver.GetRunResult().Diagnostics;
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-vm03-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }
}
