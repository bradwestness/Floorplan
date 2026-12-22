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

public sealed class VerifiedMark05ConformanceTests
{
    [Fact]
    public void UncheckedDirective_ParsesSerializesInAst05AndRejectsMalformedUsage()
    {
        const string validMd = """
            # Demo/UncheckedSpec

            ## Permissions
            - Only: `pure`

            ## Behavior

            ### `LegacyShim(code: int) -> int`

            - Unchecked: `legacy FFI bridge awaiting specification`
            """;

        FloorplanSpec spec = SpecParser.Parse(validMd);
        Assert.Single(spec.Functions);
        Assert.Equal("legacy FFI bridge awaiting specification", spec.Functions[0].UncheckedReason);
        Assert.Empty(RunSpecGenerator("UncheckedSpec.cs.v.md", validMd));

        string astJson = VerifiedMarkAstFormatter.BuildSuccessPayload(spec).ToJsonString();
        using JsonDocument astDoc = JsonDocument.Parse(astJson);
        Assert.Equal("verifiedmark-ast/0.5", astDoc.RootElement.GetProperty("schema_version").GetString());
        Assert.Equal("verifiedmark-dotnet/0.5", astDoc.RootElement.GetProperty("profile").GetString());
        Assert.Equal(
            "legacy FFI bridge awaiting specification",
            astDoc.RootElement.GetProperty("spec").GetProperty("functions")[0].GetProperty("unchecked_reason").GetString());

        string[] invalidSpecs =
        [
            "# T\n## Behavior\n### `F(x: int) -> int`\n- Unchecked: ``\n",
            "# T\n## Behavior\n### `F(x: int) -> int`\n- Unchecked: `   `\n",
            "# T\n## Behavior\n### `F(x: int) -> int`\n- Unchecked: unbackticked reason\n",
            "# T\n## Behavior\n### `F(x: int) -> int`\n- Unchecked `missing colon`\n",
            "# T\n## Behavior\n### `F(x: int) -> int`\n- Unchecked: `one`\n- Unchecked: `two`\n",
            "# T\n## Interface\n### `F(x: int) -> int`\n- Unchecked: `not allowed`\n",
            "# T\n## Tests\n### `TestOne() -> bool`\n- Unchecked: `not allowed`\n",
        ];

        foreach (string bad in invalidSpecs)
        {
            Assert.Throws<SpecParseException>(() => SpecParser.Parse(bad));
            Assert.Contains(RunSpecGenerator("BadUnchecked.cs.v.md", bad), static d => d.Id == "FP0001");
        }
    }

    [Fact]
    public void NoSilentProseAndBalancedBoolExamples_EnforcedInCoreAndAnalyzer()
    {
        string[] invalidSpecs =
        [
            "# T\n## Behavior\n### `Silent(x: int) -> int`\nOnly prose.\n",
            "# T\n## Behavior\n### `GivenOnly(x: int) -> int`\n- Given `x > 0`\n",
            "# T\n## Behavior\n### `AllTrue(x: int) -> bool`\n| x | returns |\n| --- | --- |\n| 1 | true |\n| 2 | true |\n",
            "# T\n## Behavior\n### `AllFalse(x: int) -> bool`\n| x | returns |\n| --- | --- |\n| 0 | false |\n",
            "# T\n## Behavior\n### `CaseAllTrue(x: int) -> bool`\n#### Case: only true\n- `x`: `1`\n- `returns`: `true`\n",
        ];

        foreach (string bad in invalidSpecs)
        {
            Assert.Throws<SpecParseException>(() => SpecParser.Parse(bad));
            Assert.Contains(RunSpecGenerator("BadStrength.cs.v.md", bad), static d => d.Id == "FP0001");
        }

        const string balancedCaseMd = """
            # Demo/BalancedBool

            ## Permissions
            - Only: `pure`

            ## Constants
            - `OK = true`
            - `NO = false`

            ## Behavior

            ### `IsPositive(x: int) -> bool`

            #### Case: positive
            - `x`: `1`
            - `returns`: `OK`

            #### Case: zero
            - `x`: `0`
            - `returns`: `NO`
            """;

        FloorplanSpec parsed = SpecParser.Parse(balancedCaseMd);
        Assert.Single(parsed.Functions);
        Assert.Empty(RunSpecGenerator("BalancedBool.cs.v.md", balancedCaseMd));
    }

    [Fact]
    public void Core05QuantifiersAndPermutation_ValidateParseRewriteAndLowerToZ3()
    {
        // Parse-time rejection in Core, Analyzer, and ContractExprParser.
        string[] invalidExprs =
        [
            "permutation(result)",
            "permutation(a, b, c)",
            "permutation()",
            "permutation(a, )",
            "forall(i, 0, n)",
            "exists(i, 0, n, i > 0, extra)",
            "count(result, 0, n, true)",
            "forall(1, 0, n, true)",
            "exists(a.b, 0, n, true)",
            "count(i, 0, , true)",
        ];

        foreach (string badExpr in invalidExprs)
        {
            string badSpec = $"# Demo/BadQ\n## Behavior\n### `Check(a: string, b: string, n: int) -> bool`\n- Returns `{badExpr}`\n";
            Assert.Throws<SpecParseException>(() => SpecParser.Parse(badSpec));
            Assert.Contains(RunSpecGenerator("BadQ.cs.v.md", badSpec), static d => d.Id == "FP0001");
            Assert.Throws<FormatException>(() => ContractExprParser.Parse(badExpr));
        }

        // Unclosed paren in quantifier rejected at parse time.
        Assert.Throws<SpecParseException>(() =>
            SpecParser.Parse("# Demo/BadParen\n## Behavior\n### `Check(a: string) -> bool`\n- Returns `permutation(a, result`\n"));
        Assert.Contains(
            RunSpecGenerator("BadParen.cs.v.md", "# Demo/BadParen\n## Behavior\n### `Check(a: string) -> bool`\n- Returns `permutation(a, result`\n"),
            static d => d.Id == "FP0001");

        // Constant rewriter respects quantifier binder shadowing.
        var constants = new Dictionary<string, ContractExpr>(StringComparer.Ordinal)
        {
            ["i"] = new IntLiteralExpr(99),
            ["N"] = new IntLiteralExpr(4),
        };
        ContractExpr rewritten = ContractExprRewriter.SubstituteConstants(
            ContractExprParser.Parse("forall(i, 0, N, i >= 0) and exists(i, 0, N, i == 2)"),
            constants);
        string smt = SmtEncoder.Encode(rewritten);
        Assert.Equal(
            "(and (forall ((i Int)) (=> (and (<= 0 i) (< i 4)) (>= i 0))) (exists ((i Int)) (and (<= 0 i) (< i 4) (= i 2))))",
            smt);

        // Count: empty range, singleton range, small unrolled range, and symbolic fp_count range.
        Assert.Equal("0", SmtEncoder.Encode(ContractExprParser.Parse("count(i, 5, 2, i >= 0)")));
        Assert.Equal("(ite (>= 0 0) 1 0)", SmtEncoder.Encode(ContractExprParser.Parse("count(i, 0, 1, i >= 0)")));
        Assert.Equal(
            "(+ (ite (> 0 0) 1 0) (ite (> 1 0) 1 0) (ite (> 2 0) 1 0))",
            SmtEncoder.Encode(ContractExprParser.Parse("count(i, 0, 3, i > 0)")));
        Assert.Equal(
            "(fp_count (lambda ((i Int)) (= (str.to_code (str.at s i)) 65)) 0 (str.len s))",
            SmtEncoder.Encode(ContractExprParser.Parse("count(i, 0, len(s), load_u8(s, i) == 65)")));

        // Permutation lowers to length equality + universal multiplicity count equality.
        var lenOps = new HashSet<string>(StringComparer.Ordinal);
        string permSmt = SmtEncoder.Encode(ContractExprParser.Parse("permutation(a, b)"), stringLengthOperands: lenOps);
        Assert.Contains("(str.len a)", permSmt, StringComparison.Ordinal);
        Assert.Contains("(str.len b)", permSmt, StringComparison.Ordinal);
        Assert.Contains("fp_count", permSmt, StringComparison.Ordinal);
        Assert.Contains("a", lenOps);
        Assert.Contains("b", lenOps);

        // Real Z3 solver proofs for forall, exists, count, and permutation.
        var solver = new Z3Solver(cacheDirectory: null);
        string proveQuery = $"""
            (set-logic ALL)
            {SmtQuantifierHelper.CountFunctionPrelude}
            (declare-const a String)
            (declare-const b String)
            (assert (= a "ba"))
            (assert (= b "ab"))
            (assert (not (and {SmtEncoder.Encode(ContractExprParser.Parse("permutation(a, b)"))}
                              {SmtEncoder.Encode(ContractExprParser.Parse("exists(i, 0, 3, i == 2)"))}
                              {SmtEncoder.Encode(ContractExprParser.Parse("forall(i, 0, 3, i >= 0)"))}
                              {SmtEncoder.Encode(ContractExprParser.Parse("count(i, 0, 4, i >= 2) == 2"))})))
            (check-sat)
            """;
        Assert.Equal(Z3Status.Proved, solver.Check(proveQuery).Status);

        // Permutation refutation for non-permutation strings ("aa" vs "ab").
        string refutePerm = $"""
            (set-logic ALL)
            {SmtQuantifierHelper.CountFunctionPrelude}
            (declare-const a String)
            (declare-const b String)
            (assert (= a "aa"))
            (assert (= b "ab"))
            (assert (not {SmtEncoder.Encode(ContractExprParser.Parse("permutation(a, b)"))}))
            (check-sat)
            """;
        Assert.Equal(Z3Status.Counterexample, solver.Check(refutePerm).Status);
    }

    [Fact]
    public async Task Stage10Vacuity_RefutesStrongSpecsCatchesConstantStubsAndSupportsExpectFailure()
    {
        string dir = CreateTempDir();
        try
        {
            // 1. Vacuous int (stub 0), vacuous bool (stub true), vacuous string (stub "") all fail at stage "vacuity" with vacuity witness.
            string vacuousSpec = Path.Combine(dir, "Vacuous.cs.v.md");
            File.WriteAllText(vacuousSpec, """
                # Demo/Vacuous

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `WeakInt(x: int) -> int`
                - Given `x >= 0`
                - Returns `result >= 0`

                ### `WeakBool(x: int) -> bool`
                - Returns `result == true or result == false`

                ### `WeakStr(s: string) -> string`
                - Given `is_ascii(s)`
                - Returns `len(result) >= 0`

                ### `OptedOut(x: int) -> int`
                - Unchecked: `explicit migration opt-out`
                """);
            File.WriteAllText(Path.Combine(dir, "Vacuous.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("Vacuous.cs.v.md")]
                public static class Vacuous
                {
                    public static int WeakInt(int x) => x;
                    public static bool WeakBool(int x) => x > 0;
                    public static string WeakStr(string s) => s;
                    public static int OptedOut(int x) => x;
                }
                """);

            using var failOut = new StringWriter();
            using var failErr = new StringWriter();
            int exit = await Program.RunAsync(["verify", vacuousSpec, "--json", "--no-cache"], failOut, failErr);
            Assert.Equal(1, exit);

            using (JsonDocument doc = JsonDocument.Parse(failOut.ToString()))
            {
                JsonElement r = doc.RootElement;
                Assert.Equal("verifiedmark-report/0.5", r.GetProperty("schema_version").GetString());
                Assert.Equal("verifiedmark-dotnet/0.5", r.GetProperty("profile").GetString());
                Assert.False(r.GetProperty("passed").GetBoolean());
                Assert.Equal("vacuity", r.GetProperty("stage").GetString());
                JsonElement summary = r.GetProperty("summary");
                Assert.Equal(1, summary.GetProperty("unchecked_exports").GetInt32());
                Assert.Equal(0, summary.GetProperty("stub_checks").GetProperty("count").GetInt32());
                Assert.Equal(3, summary.GetProperty("stub_checks").GetProperty("total").GetInt32());

                List<JsonElement> diags = r.GetProperty("diagnostics").EnumerateArray().ToList();
                Assert.Equal(3, diags.Count);
                Assert.All(diags, static d =>
                {
                    Assert.Equal("vacuity", d.GetProperty("stage").GetString());
                    Assert.Equal("vacuity", d.GetProperty("witness").GetProperty("kind").GetString());
                });
                Assert.Contains(diags, static d => d.GetProperty("target").GetString() == "WeakInt" && d.GetProperty("witness").GetProperty("actual").GetString() == "0");
                Assert.Contains(diags, static d => d.GetProperty("target").GetString() == "WeakBool" && d.GetProperty("witness").GetProperty("actual").GetString() == "true");
                Assert.Contains(diags, static d => d.GetProperty("target").GetString() == "WeakStr" && d.GetProperty("witness").GetProperty("actual").GetString() == string.Empty);
            }

            // 2. Expect Failure with - Stage: `vacuity` passes on vacuous contract!
            string expectVacSpec = Path.Combine(dir, "ExpectVacuity.cs.v.md");
            File.WriteAllText(expectVacSpec, """
                # Demo/ExpectVacuity

                ## Permissions
                - Only: `pure`

                ## Expect Failure
                - Stage: `vacuity`

                ## Behavior

                ### `Tautology(x: int) -> bool`
                - Returns `result == true or result == false`
                """);
            File.WriteAllText(Path.Combine(dir, "ExpectVacuity.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("ExpectVacuity.cs.v.md")]
                public static class ExpectVacuity
                {
                    public static bool Tautology(int x) => x > 0;
                }
                """);

            VerifyReport expectVacReport = await CoreProofRunner.VerifyTargetAsync(expectVacSpec, new Z3Solver(cacheDirectory: null));
            Assert.True(expectVacReport.Passed, string.Join("; ", expectVacReport.Issues.Select(static i => i.Message)));

            // 3. Fuzz-only spec refutes stub 0 via VacuityStubRunner, and pure quantifier spec passes Z3 + vacuity!
            string strongSpec = Path.Combine(dir, "Strong05.cs.v.md");
            File.WriteAllText(strongSpec, """
                # Demo/Strong05

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `FuzzOnlyInc(x: int) -> int`
                #### Fuzz (4 runs, `x`: int(1..=10))
                - `FuzzOnlyInc(x) == x + 1`

                ### `CountPos(x: int) -> int`
                - Given `x == 3`
                - Returns `result == count(i, 0, 4, i >= 2)`

                ### `SwapTwo(s: string) -> string`
                - Given `s == "ab"`
                - Returns `permutation(result, s)`
                - Returns `result == "ba"`
                """);
            File.WriteAllText(Path.Combine(dir, "Strong05.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("Strong05.cs.v.md")]
                public static class Strong05
                {
                    public static int FuzzOnlyInc(int x) => x + 1;
                    public static int CountPos(int x) => 2;
                    public static string SwapTwo(string s) => "ba";
                }
                """);

            VerifyReport strongReport = await CoreProofRunner.VerifyTargetAsync(strongSpec, new Z3Solver(cacheDirectory: null));
            Assert.True(strongReport.Passed, string.Join("; ", strongReport.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));
            Assert.Equal(3, strongReport.StubChecksPassed);
            Assert.Equal(3, strongReport.StubChecksTotal);
            Assert.Equal(0, strongReport.UncheckedExports);
            Assert.Equal("vacuity", McpProtocolRules.NormalizeReportStage("vacuity"));

            // 4. Exercise concrete refuters: #### Case (fenced/@file/bytes/stdout), BitVec 0 stub,
            //    State Machine terminal check, Sequence Note:stdout, and Simulate stub refutation.
            string fixtureFile = Path.Combine(dir, "hello.txt");
            File.WriteAllText(fixtureFile, "hello");
            string richVacSpec = Path.Combine(dir, "RichVac.cs.v.md");
            File.WriteAllText(richVacSpec, """
                # Demo/RichVac

                ## Permissions
                - Only: `pure`

                ## Constants
                - `HEX_ONE = 0x1`

                ## Limits
                - Overflow: bv

                ## State Machine
                - Verify: `Step`
                - Terminal check: `IsDone`
                ```mermaid
                stateDiagram-v2
                    [*] --> Open
                    Open --> Done : Finish
                    Done --> [*]
                ```

                ## Behavior

                ### `Step(s: Phase, e: Action) -> bool`

                ### `IsDone(s: Phase) -> bool`

                ### `EchoCase(x: string) -> string`
                #### Case: fenced return
                - `x`: `"hi"`
                - `returns`:
                ```text
                hi
                ```

                ### `EchoFile(x: bytes) -> bytes`
                #### Case: file fixture
                - `x`: `@file("hello.txt")`
                - `returns`: `@file("hello.txt")`

                ### `BitMask(x: int) -> int`
                - Returns `result == (x | HEX_ONE)`

                ### `HexTable(x: int) -> int`
                | x | returns |
                | --- | --- |
                | 1 | 0x1 |
                | 2 | -2 |
                """);
            File.WriteAllText(Path.Combine(dir, "RichVac.g.cs"), """
                using Floorplan;
                namespace Demo;
                public enum Phase { Open, Done }
                public enum Action { Finish }
                [FloorplanSpec("RichVac.cs.v.md")]
                public static class RichVac
                {
                    public static bool Step(Phase s, Action e) => s == Phase.Open && e == Action.Finish;
                    public static bool IsDone(Phase s) => s == Phase.Done;
                    public static string EchoCase(string x) => x;
                    public static System.ReadOnlyMemory<byte> EchoFile(System.ReadOnlyMemory<byte> x) => x;
                    public static int BitMask(int x) => x | 1;
                    public static int HexTable(int x) => x == 1 ? 1 : -2;
                }
                """);

            VerifyReport richVacReport = await CoreProofRunner.VerifyTargetAsync(richVacSpec, new Z3Solver(cacheDirectory: null));
            Assert.True(richVacReport.Passed, string.Join("; ", richVacReport.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));
            Assert.Equal(6, richVacReport.StubChecksPassed);
            Assert.Equal(6, richVacReport.StubChecksTotal);

            // 5. Shell scenarios: returns contains, stdout, fs write, and sequence Note: stdout refute stubs;
            //    vacuous bytes stub fails at vacuity.
            string shellVacSpec = Path.Combine(dir, "ShellVac.cs.v.md");
            File.WriteAllText(shellVacSpec, """
                # Demo/ShellVac

                ## Permissions
                - Only: `io`, `fs`

                ## Behavior

                ### `Greet(name: string) -> string`
                #### Scenario: contains and stdout
                - When `Greet("Ada")`
                - Then `returns contains "Ada"`
                - Then `stdout == "Ada\n"`

                ### `TouchFile() -> int`
                #### Scenario: writes file
                - When `TouchFile()`
                - Then `returns == 0`
                - Then `fs["/touched"] == "yes"`

                ### `LogSeq() -> int`
                ## Sequence: stdout note
                ```mermaid
                sequenceDiagram
                    participant Client
                    participant S as Demo/ShellVac
                    Client->>S: LogSeq()
                    S-->>Client: _
                    Note right of S: stdout "logged\n"
                ```
                """);
            File.WriteAllText(Path.Combine(dir, "ShellVac.g.cs"), """
                using Floorplan;
                using Floorplan.Simulation;
                namespace Demo;
                [FloorplanSpec("ShellVac.cs.v.md")]
                public sealed class ShellVac(IFloorplanConsole console, IFloorplanFileSystem fs)
                {
                    public string Greet(string name)
                    {
                        console.WriteLine(name);
                        return $"Hi {name}";
                    }

                    public int TouchFile()
                    {
                        fs.WriteAllText("/touched", "yes");
                        return 0;
                    }

                    public int LogSeq()
                    {
                        console.WriteLine("logged");
                        return 0;
                    }
                }
                """);

            VerifyReport shellVacReport = await CoreProofRunner.VerifyTargetAsync(shellVacSpec, new Z3Solver(cacheDirectory: null));
            Assert.True(shellVacReport.Passed, string.Join("; ", shellVacReport.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));
            Assert.Equal(3, shellVacReport.StubChecksPassed);

            // Vacuous bytes function fails at stage vacuity with actual == ""
            string emptyBytesSpec = Path.Combine(dir, "EmptyBytes.cs.v.md");
            File.WriteAllText(emptyBytesSpec, """
                # Demo/EmptyBytes

                ## Permissions
                - Only: `alloc`

                ## Behavior

                ### `Empty(x: bytes) -> bytes`
                | x | returns |
                | --- | --- |
                | b"" | b"" |
                """);
            File.WriteAllText(Path.Combine(dir, "EmptyBytes.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("EmptyBytes.cs.v.md")]
                public static class EmptyBytes
                {
                    public static byte[] Empty(byte[] x) => x;
                }
                """);

            VerifyReport emptyBytesReport = await CoreProofRunner.VerifyTargetAsync(emptyBytesSpec, new Z3Solver(cacheDirectory: null));
            Assert.False(emptyBytesReport.Passed);
            Assert.Contains(emptyBytesReport.Issues, static i => i.Stage == "vacuity" && i.Actual == string.Empty);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task FullCountInvariant_NonPureShellExecutesDeclaredExamplesCasesAndFuzzAndAcceptsV03V04V05Attestations()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "Ws.slnx"), string.Empty);

            // Non-pure spec with an intentionally wrong example row MUST execute and FAIL (no silent skip!).
            string shellSpec = Path.Combine(dir, "IoHelper.cs.v.md");
            File.WriteAllText(shellSpec, """
                # Demo/IoHelper

                ## Permissions
                - Only: `io`

                ## Behavior

                ### `Double(x: int) -> int`

                | x | returns |
                | --- | --- |
                | 3 | 999 |
                """);
            File.WriteAllText(Path.Combine(dir, "IoHelper.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("IoHelper.cs.v.md")]
                public static class IoHelper
                {
                    public static int Double(int x) => x * 2;
                }
                """);

            VerifyReport badExample = await CoreProofRunner.VerifyTargetAsync(shellSpec, new Z3Solver(cacheDirectory: null));
            Assert.False(badExample.Passed);
            Assert.Equal(1, badExample.ExampleRowsChecked);
            Assert.Contains(badExample.Issues, static i => i.Stage == "examples");

            // Fix the example and add a fuzz block -> both execute and pass!
            File.WriteAllText(shellSpec, """
                # Demo/IoHelper

                ## Permissions
                - Only: `io`

                ## Behavior

                ### `Double(x: int) -> int`

                | x | returns |
                | --- | --- |
                | 3 | 6 |

                #### Fuzz (3 runs, `x`: int(1..=5))
                - `Double(x) == x * 2`
                """);

            VerifyReport goodShell = await CoreProofRunner.VerifyTargetAsync(shellSpec, new Z3Solver(cacheDirectory: null));
            Assert.True(goodShell.Passed, string.Join("; ", goodShell.Issues.Select(static i => i.Message)));
            Assert.Equal(1, goodShell.ExampleRowsChecked);
            Assert.Equal(3, goodShell.FuzzRuns);
            Assert.Equal(1, goodShell.StubChecksPassed);

            // Federated attestation backward compatibility across v0.3, v0.4, and v0.5 reports.
            string foreignSpec = Path.Combine(dir, "math.rs.v.md");
            File.WriteAllText(foreignSpec, """
                # rust/math
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Inc(x: i32) -> i32`
                - Returns `result == x + 1`
                """);
            string specDigest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(foreignSpec)));

            string consumerSpec = Path.Combine(dir, "Consumer.cs.v.md");
            File.WriteAllText(consumerSpec, """
                # Demo/Consumer
                ## Permissions
                - Only: `pure`
                ## Imports
                - `RustMath` from `math.rs.v.md` (allow: `pure`)
                ## Behavior
                ### `AddTwo(x: int) -> int`
                - Returns `result == x + 2`
                """);
            File.WriteAllText(Path.Combine(dir, "Consumer.g.cs"), """
                using Floorplan;
                namespace Demo;
                public static class RustMath { public static int Inc(int x) => x + 1; }
                [FloorplanSpec("Consumer.cs.v.md")]
                public static class Consumer { public static int AddTwo(int x) => RustMath.Inc(RustMath.Inc(x)); }
                """);

            foreach (string ver in new[] { "0.3", "0.4", "0.5" })
            {
                File.WriteAllText(foreignSpec + ".verified.json", $$"""
                    {
                      "schema_version": "verifiedmark-report/{{ver}}",
                      "profile": "verifiedmark-rust/{{ver}}",
                      "passed": true,
                      "stage": "ok",
                      "diagnostics": [],
                      "evidence": [{
                        "spec": "math.rs.v.md",
                        "spec_digest": "{{specDigest}}",
                        "core": "verifiedmark-core/{{ver}}",
                        "profile": "verifiedmark-rust/{{ver}}",
                        "effective_policy": {
                          "permissions": { "mode": "only", "capabilities": ["pure"] },
                          "overflow": "unbounded"
                        },
                        "checked_inputs": {},
                        "eligible": true
                      }]
                    }
                    """);

                VerifyReport fedReport = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver(cacheDirectory: null));
                Assert.True(fedReport.Passed, $"v{ver} failed: " + string.Join("; ", fedReport.Issues.Select(static i => i.Message)));
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SmtQuantifier_BitVecSafetyAndQuotedPermutationBinders()
    {
        ContractExpr bvBound = ContractExprParser.Parse("forall(i, 0, n, i >= 0)");
        Assert.Throws<NotSupportedException>(() =>
            SmtEncoder.Encode(bvBound, bitVecWidth: 32, bitVecIdentifiers: new HashSet<string> { "n" }));

        ContractExpr bvMix = ContractExprParser.Parse("forall(i, 0, 4, i == n)");
        Assert.Throws<NotSupportedException>(() =>
            SmtEncoder.Encode(bvMix, bitVecWidth: 32, bitVecIdentifiers: new HashSet<string> { "n" }));

        ContractExpr permCollision = ContractExprParser.Parse("permutation(fp_v, fp_i)");
        string encoded = SmtEncoder.Encode(permCollision);
        Assert.Contains("|fp$v|", encoded, StringComparison.Ordinal);
        Assert.Contains("|fp$i|", encoded, StringComparison.Ordinal);
        Assert.Contains("|fp$j|", encoded, StringComparison.Ordinal);
        Assert.Contains("(str.len fp_v)", encoded, StringComparison.Ordinal);
        Assert.Contains("(str.len fp_i)", encoded, StringComparison.Ordinal);
    }

    private static ImmutableArray<Diagnostic> RunSpecGenerator(string fileName, string markdown)
    {
        CSharpCompilation compilation = CSharpCompilation.Create("TestAsm05");
        var generator = new FloorplanSpecGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText(fileName, markdown)]);
        driver = driver.RunGenerators(compilation);
        return driver.GetRunResult().Diagnostics;
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-vm05-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }
}
