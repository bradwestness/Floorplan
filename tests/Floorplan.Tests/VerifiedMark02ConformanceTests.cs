using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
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

public sealed class VerifiedMark02ConformanceTests
{
    [Theory]
    [InlineData("# T\n## Permissions\n- Allows: `pure`\n")]
    [InlineData("# T\n## Permissions\n- Denies: `net`\n")]
    [InlineData("# T\n## Permissions\n- Forbid: `net`\n")]
    [InlineData("# T\n## Permissions\n- Forbids: `net`\n")]
    [InlineData("# T\n## Permissions\n- Note: stray\n")]
    [InlineData("# T\n## Permissions\n- Only: `none`\n")]
    [InlineData("# T\n## Permissions\n- Only: `memory`\n")]
    [InlineData("# T\n## Permissions\n- Only: `i/o`\n")]
    [InlineData("# T\n## Permissions\n- Only: `console`\n")]
    [InlineData("# T\n## Permissions\n- Only: `time`\n")]
    [InlineData("# T\n## Permissions\n- Only: `random`\n")]
    [InlineData("# T\n## Permissions\n- Only: `filesystem`\n")]
    [InlineData("# T\n## Permissions\n- Only: `database`\n")]
    [InlineData("# T\n## Permissions\n- Only: `network`\n")]
    [InlineData("# T\n## Permissions\n- Only: `sockets`\n")]
    [InlineData("# T\n## Permissions\n- Auth: `anonymous`\n")]
    [InlineData("# T\n## Permissions\n- Tenant: `optional`\n")]
    [InlineData("# T\n## Limits\n- SMT mode: checked\n")]
    [InlineData("# T\n## Limits\n- Arithmetic: checked\n")]
    [InlineData("# T\n## Limits\n- Overflow: int\n")]
    [InlineData("# T\n## Limits\n- Overflow: wrapping\n")]
    [InlineData("# T\n## Limits\n- Overflow: bv32\n")]
    [InlineData("# T\n## Limits\n- Overflow: bv64\n")]
    [InlineData("# T\n## States\n```mermaid\nstateDiagram-v2\n  [*] --> A\n```\n")]
    [InlineData("# T\n## UnknownHeading\nHello\n")]
    [InlineData("# T\n## Behavior\n### `F(x: int) -> int`\n- Then `>= 0`\n")]
    [InlineData("# T\n## Behavior\n### `F(x: int) -> int`\n- When `x > 0`, then `result > 0`\n")]
    [InlineData("# T\n## Behavior\n### `F(x: int) -> int`\n- Ensures `result > 0`\n")]
    [InlineData("# T\n## Behavior\n### `F(x: int) -> int`\n- Given `result > 0`\n")]
    [InlineData("# T\n## Behavior\n### `F(x: int) -> int`\n- When `result > 0`, returns `x > 0`\n")]
    [InlineData("# T\n## Implements\n- `Iface`\n## Interface\n### `F(x: int) -> int`\n")]
    [InlineData("# T\n## Tests\n- Expect failure: `proof`\n## Implements\n- `Iface`\n")]
    public void RemovedV01SyntaxAndResultScope_AreRejectedInCoreAndAnalyzer(string markdown)
    {
        Assert.Throws<SpecParseException>(() => SpecParser.Parse(markdown));
        ImmutableArray<Diagnostic> diags = RunSpecGenerator("Bad.cs.v.md", markdown);
        Assert.Contains(diags, static d => d.Id == "FP0001");
    }

    [Fact]
    public void RemovedFuzzStrAlias_IsRejectedInCoreParser()
    {
        Assert.Throws<SpecParseException>(() => SpecParser.Parse("# T\n## Behavior\n### `F(s: string) -> int`\n#### Fuzz (2 runs, `s`: str(0..=3))\n- `len(s) >= 0`\n"));
    }

    [Theory]
    [InlineData("a && b")]
    [InlineData("a || b")]
    [InlineData("a => b")]
    [InlineData("!a")]
    [InlineData("a == b == c")]
    [InlineData("a != b != c")]
    public void RemovedExpressionOperatorsAndEqualityChaining_AreRejected(string expr)
    {
        Assert.Throws<FormatException>(() => ContractExprParser.Parse(expr));
    }

    [Fact]
    public void ResultScope_AllowsPostconditionsStringsAndMemberAccess()
    {
        const string markdown = """
            # Demo/ResultOk

            ## Permissions
            - Only: `pure`

            ## Behavior

            ### `Check(s: string, box: Box) -> string`
            - Given `s != "result" and box.result >= 0`
            - When `s == 'result'`, returns `result == "ok"`
            - Returns `result == s`
            """;

        FloorplanSpec spec = SpecParser.Parse(markdown);
        Assert.Equal(3, spec.Functions[0].Contracts.Count);
        Assert.Empty(RunSpecGenerator("ResultOk.cs.v.md", markdown));
    }

    [Theory]
    [InlineData("# T\n## Implements\n- bad\n")]
    [InlineData("# T\n## Implements\n- `A` = `B`\n")]
    [InlineData("# T\n## Implements\n- `A` : bad\n")]
    [InlineData("# T\n## Implements\n- `A` : `B` extra\n")]
    [InlineData("# T\n## Implements\n- `My Type` : `Iface`\n")]
    [InlineData("# T\n## Implements\n- `My Type`\n")]
    [InlineData("# T\n## Implements\n- `MyType` : `Bad Iface`\n")]
    [InlineData("# T\n## Bindings\n- bad\n")]
    [InlineData("# T\n## Bindings\n- `A` : `B`\n")]
    [InlineData("# T\n## Bindings\n- `A` = bad\n")]
    [InlineData("# T\n## Bindings\n- `A` = `B` extra\n")]
    [InlineData("# T\n## Bindings\n- `I Foo` = `Bar`\n")]
    [InlineData("# T\n## Bindings\n- `IFoo` = `Bad Impl`\n")]
    [InlineData("# T\n## Bindings\n- `A` = `B`\n- `A` = `C`\n")]
    [InlineData("# T\n## Imports\n- bad\n")]
    [InlineData("# T\n## Imports\n- `1bad` from `a.cs.v.md`\n")]
    [InlineData("# T\n## Imports\n- `alias` from bad\n")]
    [InlineData("# T\n## Imports\n- `/abs/path.cs.v.md`\n")]
    [InlineData("# T\n## Imports\n- `C:drive.cs.v.md`\n")]
    [InlineData("# T\n## Imports\n- ` leading.cs.v.md`\n")]
    [InlineData("# T\n## Imports\n- `a.cs.v.md` trailing\n")]
    [InlineData("# T\n## Imports\n- `a.cs.v.md` (deny: `net`)\n")]
    [InlineData("# T\n## Imports\n- `a.cs.v.md` (allow: `console`)\n")]
    [InlineData("# T\n## Imports\n- `a.cs.v.md` (allow: )\n")]
    public void MalformedFederationBullets_AreRejectedInCore(string markdown)
    {
        Assert.Throws<SpecParseException>(() => SpecParser.Parse(markdown));
    }

    [Theory]
    [InlineData("# T\n## Implements\n- bad\n")]
    [InlineData("# T\n## Implements\n- `A` = `B`\n")]
    [InlineData("# T\n## Implements\n- `A` : bad\n")]
    [InlineData("# T\n## Implements\n- `My Type` : `Iface`\n")]
    [InlineData("# T\n## Implements\n- `My Type`\n")]
    [InlineData("# T\n## Implements\n- `MyType` : `Bad Iface`\n")]
    [InlineData("# T\n## Bindings\n- bad\n")]
    [InlineData("# T\n## Bindings\n- `A` : `B`\n")]
    [InlineData("# T\n## Bindings\n- `A` = bad\n")]
    [InlineData("# T\n## Bindings\n- `I Foo` = `Bar`\n")]
    [InlineData("# T\n## Bindings\n- `IFoo` = `Bad Impl`\n")]
    [InlineData("# T\n## Imports\n- bad\n")]
    [InlineData("# T\n## Imports\n- `1bad` from `a.cs.v.md`\n")]
    [InlineData("# T\n## Imports\n- `bad alias` from `a.cs.v.md`\n")]
    [InlineData("# T\n## Imports\n- `alias` from bad\n")]
    [InlineData("# T\n## Imports\n- `a.cs.v.md` trailing\n")]
    [InlineData("# T\n## Imports\n- `a.cs.v.md` (deny: `net`)\n")]
    [InlineData("# T\n## Imports\n- `a.cs.v.md` (allow: `console`)\n")]
    [InlineData("# T\n## Imports\n- `a.cs.v.md` (allow: )\n")]
    public void MalformedFederationBullets_AreRejectedInAnalyzer(string markdown)
    {
        ImmutableArray<Diagnostic> diags = RunSpecGenerator("FedBad.cs.v.md", markdown);
        Assert.Contains(diags, static d => d.Id == "FP0001");
    }

    [Fact]
    public async Task FederationSections_ParseAndSerializeInAst02AndCliParseJson()
    {
        const string markdown = """
            # Demo/Composed

            ## Permissions
            - Only: `pure`, `io`

            ## Implements
            - `DefaultCalc` : `ICalc`
            - `ILogger`

            ## Bindings
            - `ICalc` = `Math::DefaultCalc`

            ## Imports
            - `math` from `../shared/Math.cs.v.md` (allow: `pure`)
            - `Helper.cs.v.md` (allow: `io`)

            ## Limits
            - Overflow: bv

            ## Behavior
            ### `Run(x: int) -> int`
            - Returns `result == x`
            """;

        FloorplanSpec spec = SpecParser.Parse(markdown);
        Assert.Equal(2, spec.Implements.Count);
        Assert.Equal("DefaultCalc", spec.Implements[0].Target);
        Assert.Null(spec.Implements[1].Target);
        Assert.Single(spec.Bindings);
        Assert.Equal(2, spec.Imports.Count);
        Assert.Equal("math", spec.Imports[0].Alias);
        Assert.Null(spec.Imports[1].Alias);
        Assert.Empty(RunSpecGenerator("Composed.cs.v.md", markdown));

        string tempDir = CreateTempDir();
        try
        {
            string specPath = Path.Combine(tempDir, "Composed.cs.v.md");
            File.WriteAllText(specPath, markdown);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode = await Program.RunAsync(["parse", "--json", specPath], stdout, stderr);
            Assert.Equal(0, exitCode);
            using JsonDocument doc = JsonDocument.Parse(stdout.ToString());
            Assert.Equal("verifiedmark-ast/0.5", doc.RootElement.GetProperty("schema_version").GetString());
            Assert.True(doc.RootElement.GetProperty("passed").GetBoolean());
            JsonElement specNode = doc.RootElement.GetProperty("spec");
            Assert.Equal("bv", specNode.GetProperty("limits").GetProperty("overflow").GetString());
            Assert.Equal(2, specNode.GetProperty("implements").GetArrayLength());
            Assert.Equal(1, specNode.GetProperty("bindings").GetArrayLength());
            Assert.Equal(2, specNode.GetProperty("imports").GetArrayLength());

            // Parse error & missing file return exit code 1 with JSON payload
            string badPath = Path.Combine(tempDir, "Bad.cs.v.md");
            File.WriteAllText(badPath, "## NoTitle\n");
            using var badOut = new StringWriter();
            using var badErr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["parse", "--json", badPath], badOut, badErr));
            Assert.Contains("verifiedmark-ast/0.5", badOut.ToString(), StringComparison.Ordinal);

            using var missOut = new StringWriter();
            using var missErr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["parse", "--json", Path.Combine(tempDir, "Missing.cs.v.md")], missOut, missErr));
            Assert.Contains("\"passed\": false", missOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CoreProofRunner_RejectsInterfacePairedWithArtifact()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Iface.cs.v.md"), """
                # Demo/Iface

                ## Permissions
                - Only: `pure`

                ## Interface
                ### `Add(a: int, b: int) -> int`
                - Returns `result == a + b`
                """);
            File.WriteAllText(Path.Combine(tempDir, "Iface.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("Iface.cs.v.md")]
                public static class Iface { public static int Add(int a, int b) => a + b; }
                """);

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(tempDir, new Z3Solver());
            Assert.False(report.Passed);
            Assert.Contains(report.Issues, static i => i.Stage == "binding" && i.Message.Contains("MUST NOT be paired", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CoreProofRunner_VerifiesImportsConfinementCyclesAttenuationAndForeignTrust()
    {
        string root = CreateTempDir();
        try
        {
            // Mark workspace root with an empty .sln marker
            File.WriteAllText(Path.Combine(root, "Ws.slnx"), "");
            string shared = Path.Combine(root, "shared");
            string sub = Path.Combine(root, "sub");
            Directory.CreateDirectory(shared);
            Directory.CreateDirectory(sub);

            File.WriteAllText(Path.Combine(shared, "Leaf.cs.v.md"), "# Shared/Leaf\n\n## Permissions\n- Only: `pure`\n\n## Interface\n### `Id(x: int) -> int`\n- Returns `result == x`\n");
            string foreignSpecPath = Path.Combine(shared, "Foreign.rs.v.md");
            File.WriteAllText(foreignSpecPath, "# Shared/Foreign\n\n## Interface\n### `Id(x: int) -> int`\n");
            string foreignDigest = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(foreignSpecPath)));
            File.WriteAllText(
                Path.Combine(shared, "Foreign.rs.v.md.verified.json"),
                $$"""{"schema_version":"verifiedmark-report/0.3","profile":"verifiedmark-rust/0.3","passed":true,"digests":{"Foreign.rs.v.md":"{{foreignDigest}}"},"evidence":[{"spec":"Foreign.rs.v.md","spec_digest":"{{foreignDigest}}","core":"verifiedmark-core/0.3","profile":"verifiedmark-rust/0.3","effective_policy":{"permissions":{"mode":"unspecified","capabilities":[]},"overflow":"unbounded"},"checked_inputs":{},"eligible":true}]}""");

            File.WriteAllText(Path.Combine(sub, "Consumer.cs.v.md"), """
                # Sub/Consumer

                ## Permissions
                - Only: `pure`, `io`

                ## Imports
                - `leaf` from `../shared/Leaf.cs.v.md` (allow: `pure`)
                - `foreign` from `../shared/Foreign.rs.v.md`

                ## Interface
                ### `Run() -> int`
                """);

            VerifyReport ok = await CoreProofRunner.VerifyDirectoryAsync(root, new Z3Solver());
            Assert.True(ok.Passed, string.Join("; ", ok.Issues.Select(static i => i.Message)));

            // Escaping workspace, missing import, capability escalation, unverified foreign, and cycle all fail at dependencies stage
            File.WriteAllText(Path.Combine(shared, "Unverified.rs.v.md"), "# Shared/Unverified\n");
            File.WriteAllText(Path.Combine(sub, "CycleA.cs.v.md"), "# Sub/CycleA\n\n## Imports\n- `CycleB.cs.v.md`\n\n## Interface\n### `A() -> int`\n");
            File.WriteAllText(Path.Combine(sub, "CycleB.cs.v.md"), "# Sub/CycleB\n\n## Imports\n- `CycleA.cs.v.md`\n\n## Interface\n### `B() -> int`\n");
            File.WriteAllText(Path.Combine(sub, "Bad.cs.v.md"), """
                # Sub/Bad

                ## Permissions
                - Only: `pure`

                ## Imports
                - `../../../outside.cs.v.md`
                - `Missing.cs.v.md`
                - `../shared/Leaf.cs.v.md` (allow: `net`)
                - `../shared/Unverified.rs.v.md`

                ## Interface
                ### `Bad() -> int`
                """);

            VerifyReport bad = await CoreProofRunner.VerifyDirectoryAsync(root, new Z3Solver());
            Assert.False(bad.Passed);
            Assert.Contains(bad.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("outside workspace root", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("was not found", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("not permitted", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("unverified", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("Cyclic import", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CoreProofRunner_StopsAtFailedImportBeforeProofOrExamples()
    {
        string root = CreateTempDir();
        try
        {
            string specPath = Path.Combine(root, "Limit.cs.v.md");
            File.WriteAllText(specPath, """
                # Limit

                ## Permissions
                - Only: `pure`

                ## Imports
                - `missing.rs.v.md` (allow: `pure`)

                ## Behavior
                ### `WithinLimit(value: long) -> bool`
                - Returns `result == (value <= 7)`

                | value | returns |
                | --- | --- |
                | 7 | true |
                """);
            File.WriteAllText(Path.Combine(root, "Limit.g.cs"), """
                using Floorplan;

                [FloorplanSpec("Limit.cs.v.md")]
                public static class Limit
                {
                    public static bool WithinLimit(long value) => value < 7;
                }
                """);
            VerifyReport result = await CoreProofRunner.VerifyTargetAsync(specPath, new Z3Solver());
            Assert.False(result.Passed);
            VerifyIssue issue = Assert.Single(result.Issues);
            Assert.Equal("dependencies", issue.Stage);
            Assert.Contains("was not found", issue.Message, StringComparison.Ordinal);
            Assert.Equal(0, result.ExampleRowsChecked);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CoreProofRunner_VerifiesImplementsAndBindingsRefinement()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "IAdder.cs.v.md"), """
                # Math/IAdder

                ## Permissions
                - Only: `pure`

                ## Interface
                ### `Add(a: int, b: int) -> int`
                - Returns `result == a + b`
                """);

            File.WriteAllText(Path.Combine(dir, "FastAdder.cs.v.md"), """
                # Math/FastAdder

                ## Permissions
                - Only: `pure`

                ## Implements
                - `FastAdder` : `Math/IAdder`

                ## Bindings
                - `Math/IAdder` = `Math/FastAdder::FastAdder`

                ## Behavior
                ### `Add(a: int, b: int) -> int`
                - Returns `result == a + b`
                """);

            File.WriteAllText(Path.Combine(dir, "FastAdder.g.cs"), """
                using Floorplan;
                namespace Math;
                [FloorplanSpec("FastAdder.cs.v.md")]
                public static class FastAdder { public static int Add(int a, int b) => a + b; }
                """);

            VerifyReport ok = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.True(ok.Passed, string.Join("; ", ok.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));

            // Negative refinement cases: missing interface, permission violation, overflow mismatch, missing concrete type, invalid binding impl
            File.WriteAllText(Path.Combine(dir, "CheckedIface.cs.v.md"), """
                # Math/CheckedIface
                ## Permissions
                - Only: `pure`
                ## Limits
                - Overflow: checked
                ## Interface
                ### `Inc(x: int) -> int`
                - Returns `result == x + 1`
                """);
            File.WriteAllText(Path.Combine(dir, "BadImpl.cs.v.md"), """
                # Math/BadImpl
                ## Permissions
                - Only: `pure`, `io`
                ## Implements
                - `NoSuchIface`
                - `Math/IAdder`
                ## Bindings
                - `NoSuchIface` = `Math/FastAdder`
                - `Math/IAdder` = `NoSuchImpl`
                ## Behavior
                ### `Add(a: int, b: int) -> int`
                - Returns `result == a + b`
                """);
            File.WriteAllText(Path.Combine(dir, "BadImpl.g.cs"), """
                using Floorplan;
                namespace Math;
                [FloorplanSpec("BadImpl.cs.v.md")]
                public static class BadImpl { public static int Add(int a, int b) => a + b; }
                """);
            File.WriteAllText(Path.Combine(dir, "WrongOverflow.cs.v.md"), """
                # Math/WrongOverflow
                ## Permissions
                - Only: `pure`
                ## Implements
                - `Math/CheckedIface`
                ## Behavior
                ### `Inc(x: int) -> int`
                - Returns `result == x + 1`
                """);
            File.WriteAllText(Path.Combine(dir, "WrongOverflow.g.cs"), """
                using Floorplan;
                namespace Math;
                [FloorplanSpec("WrongOverflow.cs.v.md")]
                public static class WrongOverflow { public static int Inc(int x) => x + 1; }
                """);

            VerifyReport bad = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.False(bad.Passed);
            Assert.Contains(bad.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("NoSuchIface", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Stage == "capabilities" && i.Message.Contains("not permitted", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("NoSuchImpl", StringComparison.Ordinal));
            Assert.Contains(bad.Issues, static i => i.Message.Contains("overflow mode", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ModularCallSoundness_RejectsDirectRecursionLimitsMismatchAndUncheckedPrecondition()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "Callee.cs.v.md"), """
                # Demo/Callee
                ## Permissions
                - Only: `pure`
                ## Limits
                - Overflow: checked
                ## Behavior
                ### `RequirePositive(x: int) -> int`
                - Given `x > 0`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(dir, "Callee.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("Callee.cs.v.md")]
                public static class Callee { public static int RequirePositive(int x) => x; }
                """);
            File.WriteAllText(Path.Combine(dir, "Caller.cs.v.md"), """
                # Demo/Caller
                ## Permissions
                - Only: `pure`
                ## Limits
                - Overflow: checked
                ## Behavior
                ### `SelfRec(x: int) -> int`
                - Returns `result == 0`
                ### `BadCall(x: int) -> int`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(dir, "Caller.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("Caller.cs.v.md")]
                public static class Caller
                {
                    public static int SelfRec(int x) => x <= 0 ? 0 : SelfRec(x - 1);
                    public static int BadCall(int x) => Callee.RequirePositive(x);
                }
                """);
            File.WriteAllText(Path.Combine(dir, "UnboundedCaller.cs.v.md"), """
                # Demo/UnboundedCaller
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `CallChecked(x: int) -> int`
                - Given `x > 0`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(dir, "UnboundedCaller.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("UnboundedCaller.cs.v.md")]
                public static class UnboundedCaller
                {
                    public static int CallChecked(int x) => Callee.RequirePositive(x);
                }
                """);

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.False(report.Passed);
            Assert.Contains(report.Issues, static i => i.Target.Contains("SelfRec", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Target.Contains("BadCall", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Message.Contains("Limits monotonicity", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task PortableStringPredicates_SurrogatesAndLenBmpObligation_WorkEndToEnd()
    {
        // FormatString surrogate pair decoding and fail-closed checks
        Assert.Equal("\"\\u{1f600}\"", SmtStringHelper.FormatString("\U0001F600"));
        Assert.Equal("\"a\"\"b\"", SmtStringHelper.FormatString("a\"b"));
        Assert.Throws<NotSupportedException>(() => SmtStringHelper.FormatString("\uD83D"));
        Assert.Throws<NotSupportedException>(() => SmtStringHelper.FormatString("\uDE00"));
        Assert.Throws<NotSupportedException>(() => SmtStringHelper.FormatString(char.ConvertFromUtf32(0x30000)));
        Assert.True(SmtStringHelper.IsBmpOnly("hello\u00E9"));
        Assert.False(SmtStringHelper.IsBmpOnly("\U0001F600"));
        string bmpS = SmtStringHelper.BuildBmpOnlyAssertion("s");
        Assert.True(SmtStringHelper.IsDischargedBmpObligation(bmpS, [SmtStringHelper.BuildIsAscii("s")]));
        Assert.True(SmtStringHelper.IsDischargedBmpObligation($"(=> (not (= s \"a\"\"b\")) {bmpS})", [$"(and true {SmtStringHelper.BuildIsAsciiPrintable("s")})"]));
        Assert.False(SmtStringHelper.IsDischargedBmpObligation(bmpS, [$"(let ((s \"x\")) {SmtStringHelper.BuildIsAscii("s")})"]));
        Assert.False(SmtStringHelper.IsDischargedBmpObligation("(= x 1)", [SmtStringHelper.BuildIsAscii("s")]));

        // Unified escapes + pipe escape in Markdown table
        FloorplanSpec escSpec = SpecParser.Parse("""
            # Demo/Esc
            ## Permissions
            - Only: `pure`
            ## Behavior
            ### `Echo(s: string) -> string`
            - Given `s != "\n\r\t\0\"\'\\\|\x41\u0042"`
            - Returns `result == s`
            | s | returns |
            | --- | --- |
            | "a\|b" | "a\|b" |
            | 'hi' | 'hi' |
            """);
        Assert.Equal(["\"a|b\"", "\"a|b\""], escSpec.Functions[0].Examples!.Rows[0]);

        // Fuzz + Guard + SMT coverage of all 8 portable string predicates & BMP len obligation
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "StrRules.cs.v.md"), """
                # Demo/StrRules
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `EchoAscii(s: string) -> int`
                - Given `is_ascii(s) and is_ascii_printable(s) and is_ascii_alphanumeric(s)`
                - Given `not is_empty(s) and not has_control_chars(s)`
                - Returns `result >= 1`

                #### Fuzz (3 runs, `a`: ascii(1..=4), `b`: bytes(1..=4), `b0`: bytes(0..=0))
                - `is_ascii(a) and not is_empty(a)`
                - `is_empty("") and is_empty(b0) and not is_empty(b)`
                - `is_ascii_printable("Abc 123") and not is_ascii_printable("\t")`
                - `is_ascii_alphanumeric("Ab09") and not is_ascii_alphanumeric("a-b")`
                - `has_control_chars("\u007f") and not has_control_chars("ok")`
                - `starts_with(b, b) and ends_with(b, b) and contains(b, b0)`
                - `starts_with("abc", "ab") and ends_with("abc", "bc") and contains("abc", "b")`
                - `is_ascii(b0)`
                - `EchoAscii("Ab1") == 3`
                """);
            File.WriteAllText(Path.Combine(dir, "StrRules.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("StrRules.cs.v.md")]
                public static class StrRules { public static int EchoAscii(string s) => s.Length; }
                """);

            VerifyReport ok = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.True(ok.Passed, string.Join("; ", ok.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));

            // Unconstrained len(s) >= 2 fails BMP equivalence obligation
            File.WriteAllText(Path.Combine(dir, "BadLen.cs.v.md"), """
                # Demo/BadLen
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `IsLong(s: string) -> bool`
                - Returns `result == (len(s) >= 2)`
                """);
            File.WriteAllText(Path.Combine(dir, "BadLen.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("BadLen.cs.v.md")]
                public static class BadLen { public static bool IsLong(string s) => s.Length >= 2; }
                """);
            VerifyReport badLen = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.False(badLen.Passed);
            Assert.Contains(badLen.Issues, static i => i.Message.Contains("BMP", StringComparison.OrdinalIgnoreCase) || i.Message.Contains("surrogate", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task McpVerify_SupportsImplementationPathSeedAndRejectsRemovedOverflowEnum()
    {
        string dir = CreateTempDir();
        try
        {
            string specPath = Path.Combine(dir, "Tiny.cs.v.md");
            string implPath = Path.Combine(dir, "Tiny.g.cs");
            File.WriteAllText(specPath, """
                # Demo/Tiny
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Id(x: int) -> int`
                - Returns `result == x`
                #### Fuzz (2 runs, `x`: int(1..=5))
                - `Id(x) == x`
                """);
            File.WriteAllText(implPath, """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("Tiny.cs.v.md")]
                public static class Tiny { public static int Id(int x) => x; }
                """);

            JsonObject? ok = await McpServer.HandleLineAsync(JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "tools/call",
                @params = new
                {
                    name = "verifiedmark_verify",
                    arguments = new { path = specPath, implementation_path = implPath, seed = 42, overflow = "bv", no_cache = true },
                },
            }));
            Assert.True(ok?["result"]?["structuredContent"]?["passed"]?.GetValue<bool>());

            // Report formatter LSP span + federated reports
            var child = new VerifyReport(true, 1, 1, 0, []);
            var parent = new VerifyReport(
                false,
                1,
                0,
                0,
                [new VerifyIssue("proof", "Tiny.cs.v.md", "Id", "boom", File: "Tiny.cs.v.md", Line: 5, Column: 3, EndLine: 5, EndColumn: 12)],
                Reports: [child]);
            JsonObject formatted = VerifiedMarkReportFormatter.ToReportJsonObject(parent);
            Assert.Null(formatted["witness"]);
            JsonNode? diag = formatted["diagnostics"]?[0];
            Assert.Equal("Tiny.cs.v.md", diag?["file"]?.GetValue<string>());
            Assert.Equal(5, diag?["line"]?.GetValue<int>());
            Assert.Equal(3, diag?["column"]?.GetValue<int>());
            Assert.Equal(5, diag?["end_line"]?.GetValue<int>());
            Assert.Equal(12, diag?["end_column"]?.GetValue<int>());
            Assert.Single(formatted["reports"]?.AsArray() ?? []);

            // Removed bv32 enum rejected
            JsonObject? bad = await McpServer.HandleLineAsync(JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "tools/call",
                @params = new
                {
                    name = "verifiedmark_verify",
                    arguments = new { path = specPath, overflow = "bv32", no_cache = true },
                },
            }));
            Assert.NotNull(bad?["error"]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ReviewSoundnessRegressions_MixedWidthBvSymlinkSidecarCeilingAndCalleeConstants()
    {
        // 1. Mixed-width BV encoding wraps 32-bit subexpressions before sign-extending to 64-bit
        var widths = new Dictionary<string, int> { ["a"] = 32, ["b"] = 32, ["result"] = 64 };
        string addSmt = SmtEncoder.Encode(ContractExprParser.Parse("result == a + b"), bitVecWidths: widths);
        Assert.Equal("(= result ((_ sign_extend 32) (bvadd a b)))", addSmt);
        string negSmt = SmtEncoder.Encode(ContractExprParser.Parse("result == -a"), bitVecWidths: widths);
        Assert.Equal("(= result ((_ sign_extend 32) (bvneg a)))", negSmt);

        // 2. Malformed foreign sidecar JSON (non-string schema_version), transitive capability escalation,
        //    and symlink escape are all rejected at dependencies stage without throwing.
        string root = CreateTempDir();
        string outside = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "Ws.slnx"), "");
            string outsideFile = Path.Combine(outside, "Secret.cs.v.md");
            File.WriteAllText(outsideFile, "# Outside/Secret\n## Interface\n### `S() -> int`\n");

            File.WriteAllText(Path.Combine(root, "BadSidecar.rs.v.md"), "# Bad/Sidecar\n");
            File.WriteAllText(Path.Combine(root, "BadSidecar.rs.v.md.verified.json"), """{"schema_version":123,"passed":true}""");
            File.WriteAllText(Path.Combine(root, "NetLeaf.cs.v.md"), "# Net/Leaf\n## Permissions\n- Only: `net`\n## Interface\n### `N() -> int`\n");
            File.WriteAllText(Path.Combine(root, "Mid.cs.v.md"), "# Mid/Mod\n## Permissions\n- Only: `pure`\n## Imports\n- `NetLeaf.cs.v.md`\n## Interface\n### `M() -> int`\n");
            File.WriteAllText(Path.Combine(root, "Top.cs.v.md"), "# Top/Mod\n## Permissions\n- Only: `pure`\n## Imports\n- `BadSidecar.rs.v.md`\n- `Link.cs.v.md`\n## Interface\n### `T() -> int`\n");
            File.CreateSymbolicLink(Path.Combine(root, "Link.cs.v.md"), outsideFile);

            // 3. Callee constant substitution in cross-spec precondition check
            File.WriteAllText(Path.Combine(root, "ConstCallee.cs.v.md"), """
                # Demo/ConstCallee
                ## Permissions
                - Only: `pure`
                ## Constants
                - `MAX_X = 10`
                ## Behavior
                ### `Check(x: int) -> int`
                - Given `x <= MAX_X`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(root, "ConstCallee.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("ConstCallee.cs.v.md")]
                public static class ConstCallee { public static int Check(int x) => x; }
                """);
            File.WriteAllText(Path.Combine(root, "ConstCaller.cs.v.md"), """
                # Demo/ConstCaller
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Ok(x: int) -> int`
                - Given `x <= 5`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(root, "ConstCaller.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("ConstCaller.cs.v.md")]
                public static class ConstCaller { public static int Ok(int x) => ConstCallee.Check(x); }
                """);

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(root, new Z3Solver());
            Assert.False(report.Passed);
            Assert.Contains(report.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("symbolic link", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("unverified", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("not permitted", StringComparison.Ordinal));
            Assert.DoesNotContain(report.Issues, static i => i.Spec.Contains("ConstCaller", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task Round1Regressions_IntermediateSymlinkSidecarSymlinkAndPermissionConfinement()
    {
        string root = CreateTempDir();
        string outside = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "Ws.slnx"), "");
            string outsideNested = Path.Combine(outside, "nested");
            Directory.CreateDirectory(outsideNested);
            File.WriteAllText(Path.Combine(outsideNested, "Evil.cs.v.md"), "# Outside/Evil\n## Interface\n### `E() -> int`\n");
            string outsideReport = Path.Combine(outside, "evil.json");
            File.WriteAllText(outsideReport, """{"schema_version":"verifiedmark-report/0.2","passed":true}""");

            Directory.CreateSymbolicLink(Path.Combine(root, "sub"), outside);
            File.WriteAllText(Path.Combine(root, "Ext.rs.v.md"), "# Ext/Mod\n");
            File.CreateSymbolicLink(Path.Combine(root, "Ext.rs.v.md.verified.json"), outsideReport);

            File.WriteAllText(Path.Combine(root, "Leaf.cs.v.md"), "# Demo/Leaf\n## Permissions\n- Only: `pure`\n## Interface\n### `L() -> int`\n");
            File.WriteAllText(Path.Combine(root, "DenyClock.cs.v.md"), "# Demo/DenyClock\n## Permissions\n- Deny: `clock`\n## Interface\n### `D() -> int`\n");
            File.WriteAllText(Path.Combine(root, "DenyBoth.cs.v.md"), "# Demo/DenyBoth\n## Permissions\n- Deny: `net`, `clock`\n## Interface\n### `D() -> int`\n");

            // 1. Intermediate directory symlink + symlinked foreign sidecar
            File.WriteAllText(Path.Combine(root, "LinkConsumer.cs.v.md"), """
                # Demo/LinkConsumer
                ## Permissions
                - Only: `pure`
                ## Imports
                - `sub/nested/Evil.cs.v.md`
                - `Ext.rs.v.md`
                ## Interface
                ### `Run() -> int`
                """);

            // 2. Unspecified ceiling (pure) cannot escalate via allow clause
            File.WriteAllText(Path.Combine(root, "UnspecConsumer.cs.v.md"), """
                # Demo/UnspecConsumer
                ## Imports
                - `Leaf.cs.v.md` (allow: `net`)
                ## Interface
                ### `Run() -> int`
                """);

            // 3. Only: pure consumer cannot import Deny: clock; Deny: net consumer cannot import Deny: clock
            File.WriteAllText(Path.Combine(root, "PureImportsDeny.cs.v.md"), """
                # Demo/PureImportsDeny
                ## Permissions
                - Only: `pure`
                ## Imports
                - `DenyClock.cs.v.md`
                ## Interface
                ### `Run() -> int`
                """);
            File.WriteAllText(Path.Combine(root, "DenyNetImportsClock.cs.v.md"), """
                # Demo/DenyNetImportsClock
                ## Permissions
                - Deny: `net`
                ## Imports
                - `DenyClock.cs.v.md`
                ## Interface
                ### `Run() -> int`
                """);
            File.WriteAllText(Path.Combine(root, "DenyNetImportsBoth.cs.v.md"), """
                # Demo/DenyNetImportsBoth
                ## Permissions
                - Deny: `net`
                ## Imports
                - `DenyBoth.cs.v.md`
                ## Interface
                ### `Run() -> int`
                """);

            // 4. Refinement: Unspecified interface vs effectful impl; Only: pure vs Deny: clock; Deny: net vs Deny: clock
            File.WriteAllText(Path.Combine(root, "UnspecIface.cs.v.md"), "# Demo/UnspecIface\n## Interface\n### `F(x: int) -> int`\n- Returns `result == x`\n");
            File.WriteAllText(Path.Combine(root, "PureIface.cs.v.md"), "# Demo/PureIface\n## Permissions\n- Only: `pure`\n## Interface\n### `F(x: int) -> int`\n- Returns `result == x`\n");
            File.WriteAllText(Path.Combine(root, "DenyNetIface.cs.v.md"), "# Demo/DenyNetIface\n## Permissions\n- Deny: `net`\n## Interface\n### `F(x: int) -> int`\n- Returns `result == x`\n");
            File.WriteAllText(Path.Combine(root, "NetImpl.cs.v.md"), "# Demo/NetImpl\n## Permissions\n- Only: `pure`, `net`\n## Implements\n- `Demo/UnspecIface`\n## Behavior\n### `F(x: int) -> int`\n- Returns `result == x`\n");
            File.WriteAllText(Path.Combine(root, "NetImpl.g.cs"), "using Floorplan; namespace Demo; [FloorplanSpec(\"NetImpl.cs.v.md\")] public static class NetImpl { public static int F(int x) => x; }\n");
            File.WriteAllText(Path.Combine(root, "DenyClockImpl.cs.v.md"), "# Demo/DenyClockImpl\n## Permissions\n- Deny: `clock`\n## Implements\n- `Demo/PureIface`\n- `Demo/DenyNetIface`\n## Behavior\n### `F(x: int) -> int`\n- Returns `result == x`\n");
            File.WriteAllText(Path.Combine(root, "DenyClockImpl.g.cs"), "using Floorplan; namespace Demo; [FloorplanSpec(\"DenyClockImpl.cs.v.md\")] public static class DenyClockImpl { public static int F(int x) => x; }\n");

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(root, new Z3Solver());
            Assert.False(report.Passed);
            Assert.Contains(report.Issues, static i => i.Spec == "LinkConsumer.cs.v.md" && i.Message.Contains("symbolic link", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Spec == "LinkConsumer.cs.v.md" && i.Message.Contains("unverified", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Spec == "UnspecConsumer.cs.v.md" && i.Message.Contains("not permitted", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Spec == "PureImportsDeny.cs.v.md" && i.Message.Contains("Deny", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Spec == "DenyNetImportsClock.cs.v.md" && i.Message.Contains("does not deny", StringComparison.Ordinal));
            Assert.DoesNotContain(report.Issues, static i => i.Spec == "DenyNetImportsBoth.cs.v.md");
            Assert.Contains(report.Issues, static i => i.Spec == "NetImpl.cs.v.md" && i.Stage == "capabilities" && i.Message.Contains("not permitted", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Spec == "DenyClockImpl.cs.v.md" && i.Stage == "capabilities" && i.Message.Contains("PureIface", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Spec == "DenyClockImpl.cs.v.md" && i.Stage == "capabilities" && i.Message.Contains("DenyNetIface", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task Round1Regressions_ContractlessCallerMalformedConstantsBvUnboundedAndOverloads()
    {
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "CheckedCallee.cs.v.md"), """
                # Demo/CheckedCallee
                ## Permissions
                - Only: `pure`
                ## Limits
                - Overflow: checked
                ## Behavior
                ### `Pos(x: int) -> int`
                - Given `x > 0`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(dir, "CheckedCallee.g.cs"), "using Floorplan; namespace Demo; [FloorplanSpec(\"CheckedCallee.cs.v.md\")] public static class CheckedCallee { public static int Pos(int x) => x; }\n");

            File.WriteAllText(Path.Combine(dir, "UnboundedCallee.cs.v.md"), """
                # Demo/UnboundedCallee
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `MathPos(x: int) -> int`
                - Given `x + 1 <= 2147483647`
                - Returns `result == x`
                ### `NeedPos(x: int) -> int`
                - Given `x > 0`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(dir, "UnboundedCallee.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("UnboundedCallee.cs.v.md")]
                public static class UnboundedCallee
                {
                    public static int MathPos(int x) => x;
                    public static int NeedPos(int x) => x;
                }
                """);

            // Contractless Unbounded callers must still run CalleeContractChecker
            File.WriteAllText(Path.Combine(dir, "ContractlessCaller.cs.v.md"), """
                # Demo/ContractlessCaller
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `CallChecked(x: int) -> int`
                | x | returns |
                | --- | --- |
                | 1 | 1 |
                ### `CallBadPre(x: int) -> int`
                | x | returns |
                | --- | --- |
                | 1 | 1 |
                """);
            File.WriteAllText(Path.Combine(dir, "ContractlessCaller.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("ContractlessCaller.cs.v.md")]
                public static class ContractlessCaller
                {
                    public static int CallChecked(int x) => CheckedCallee.Pos(x);
                    public static int CallBadPre(int x) => UnboundedCallee.NeedPos(x);
                }
                """);

            // BitVec -> Unbounded call must be rejected
            File.WriteAllText(Path.Combine(dir, "BvCaller.cs.v.md"), """
                # Demo/BvCaller
                ## Permissions
                - Only: `pure`
                ## Limits
                - Overflow: bv
                ## Behavior
                ### `CallMath(x: int) -> int`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(dir, "BvCaller.g.cs"), "using Floorplan; namespace Demo; [FloorplanSpec(\"BvCaller.cs.v.md\")] public static class BvCaller { public static int CallMath(int x) => UnboundedCallee.MathPos(x); }\n");

            // Overloaded callee with canonical type alias (i32) + malformed constant callee
            File.WriteAllText(Path.Combine(dir, "Overloaded.cs.v.md"), """
                # Demo/Overloaded
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Parse(x: i32) -> i32`
                - Given `x > 0`
                - Returns `result == x`
                ### `Parse(x: String) -> int`
                - Returns `result == 0`
                """);
            File.WriteAllText(Path.Combine(dir, "Overloaded.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("Overloaded.cs.v.md")]
                public static class Overloaded
                {
                    public static int Parse(int x) => x;
                    public static int Parse(string x) => 0;
                }
                """);
            File.WriteAllText(Path.Combine(dir, "OverloadCaller.cs.v.md"), """
                # Demo/OverloadCaller
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Bad() -> int`
                - Returns `result == -5`
                """);
            File.WriteAllText(Path.Combine(dir, "OverloadCaller.g.cs"), "using Floorplan; namespace Demo; [FloorplanSpec(\"OverloadCaller.cs.v.md\")] public static class OverloadCaller { public static int Bad() => Overloaded.Parse(-5); }\n");

            File.WriteAllText(Path.Combine(dir, "BadConstCallee.cs.v.md"), """
                # Demo/BadConstCallee
                ## Permissions
                - Only: `pure`
                ## Constants
                - `BAD = 1 + 2`
                ## Behavior
                ### `Id(x: int) -> int`
                - Given `x > 0`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(dir, "BadConstCallee.g.cs"), "using Floorplan; namespace Demo; [FloorplanSpec(\"BadConstCallee.cs.v.md\")] public static class BadConstCallee { public static int Id(int x) => x; }\n");
            File.WriteAllText(Path.Combine(dir, "BadConstCaller.cs.v.md"), "# Demo/BadConstCaller\n## Permissions\n- Only: `pure`\n## Behavior\n### `Run(x: int) -> int`\n- Given `x > 0`\n- Returns `result == x`\n");
            File.WriteAllText(Path.Combine(dir, "BadConstCaller.g.cs"), "using Floorplan; namespace Demo; [FloorplanSpec(\"BadConstCaller.cs.v.md\")] public static class BadConstCaller { public static int Run(int x) => BadConstCallee.Id(x); }\n");

            // Callee invariant enforced on caller without invariant
            File.WriteAllText(Path.Combine(dir, "PosBox.cs"), "namespace Demo; public readonly record struct PosBox(int Value);\n");
            File.WriteAllText(Path.Combine(dir, "InvCallee.cs.v.md"), """
                # Demo/InvCallee
                ## Permissions
                - Only: `pure`
                ## Invariants
                - `PosBox`: `Value > 0`
                ## Behavior
                ### `Get(b: PosBox) -> int`
                - Returns `result == b.Value`
                """);
            File.WriteAllText(Path.Combine(dir, "InvCallee.g.cs"), "using Floorplan; namespace Demo; [FloorplanSpec(\"InvCallee.cs.v.md\")] public static class InvCallee { public static int Get(PosBox b) => b.Value; }\n");
            File.WriteAllText(Path.Combine(dir, "InvCaller.cs.v.md"), "# Demo/InvCaller\n## Permissions\n- Only: `pure`\n## Behavior\n### `Bad() -> int`\n- Returns `result == -1`\n");
            File.WriteAllText(Path.Combine(dir, "InvCaller.g.cs"), "using Floorplan; namespace Demo; [FloorplanSpec(\"InvCaller.cs.v.md\")] public static class InvCaller { public static int Bad() => InvCallee.Get(new PosBox(-1)); }\n");

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.False(report.Passed);
            Assert.Contains(report.Issues, static i => i.Target == "CallChecked" && i.Message.Contains("Limits monotonicity", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Target == "CallBadPre");
            Assert.Contains(report.Issues, static i => i.Spec == "BvCaller.cs.v.md" && i.Message.Contains("Limits monotonicity", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Spec == "OverloadCaller.cs.v.md");
            Assert.Contains(report.Issues, static i => i.Spec == "BadConstCaller.cs.v.md" && i.Stage == "proof");
            Assert.Contains(report.Issues, static i => i.Spec == "InvCaller.cs.v.md" && i.Stage == "proof");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Round1Regressions_SingleQuotedCharStringGuardAndBvLiteralBitwise()
    {
        // 1. Single-quoted 1-char literals in Given clauses compile cleanly for string & char parameters
        const string specMd = """
            # Demo/SingleQuote
            ## Permissions
            - Only: `pure`
            ## Behavior
            ### `Check(s: string, c: char) -> int`
            - Given `s == 'a' or starts_with(s, 'b') or c == 'z'`
            - Returns `result == 1`
            """;
        const string csharp = """
            using Floorplan;
            namespace Demo;
            [FloorplanSpec("SingleQuote.cs.v.md")]
            public static class SingleQuote
            {
                public static int Check(string s, char c) => 1;
            }
            """;
        MetadataReference[] refs =
        [
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(FloorplanSpecAttribute).Assembly.Location),
        ];
        string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        string sysRuntime = Path.Combine(runtimeDir, "System.Runtime.dll");
        if (File.Exists(sysRuntime))
        {
            refs = [.. refs, MetadataReference.CreateFromFile(sysRuntime)];
        }

        CSharpCompilation compilation = CSharpCompilation.Create(
            "SingleQuoteAsm",
            [CSharpSyntaxTree.ParseText(csharp, path: "SingleQuote.g.cs")],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var generator = new FloorplanSpecGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator.AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText("SingleQuote.cs.v.md", specMd)]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out ImmutableArray<Diagnostic> genDiags);
        Assert.DoesNotContain(genDiags, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(updated.GetDiagnostics(), static d => d.Severity == DiagnosticSeverity.Error);

        // 2. Literal bitwise & shift expressions in bv mode infer DefaultBitVecWidth (no Int/BV sort mismatch)
        string andSmt = SmtEncoder.Encode(ContractExprParser.Parse("(0x0F & 0x03) == 3"), bitVecWidth: 32);
        Assert.Equal("(= (bvand #x0000000f #x00000003) #x00000003)", andSmt);
        string notSmt = SmtEncoder.Encode(ContractExprParser.Parse("~0 == -1"), bitVecWidth: 32);
        Assert.Equal("(= (bvnot #x00000000) #xffffffff)", notSmt);
        string shiftSmt = SmtEncoder.Encode(ContractExprParser.Parse("(1 << 2) + 1 == 5"), bitVecWidth: 32);
        Assert.Equal("(= (bvadd (bvshl #x00000001 (bvand #x00000002 #x0000001f)) #x00000001) #x00000005)", shiftSmt);

        var solver = new Z3Solver();
        Assert.Equal(Z3Status.Proved, solver.Check($"(assert (not {andSmt}))\n(check-sat)\n").Status);
        Assert.Equal(Z3Status.Proved, solver.Check($"(assert (not {notSmt}))\n(check-sat)\n").Status);
        Assert.Equal(Z3Status.Proved, solver.Check($"(assert (not {shiftSmt}))\n(check-sat)\n").Status);
    }

    [Fact]
    public async Task Round2Regressions_SingleQuotedCharAndStringLiteralsInCoreAndZ3()
    {
        // 1. Parser & tokenizer classification matching GuardExprTokenizer
        Assert.Equal(new CharLiteralExpr('a'), ContractExprParser.Parse("'a'"));
        Assert.Equal(new CharLiteralExpr('\n'), ContractExprParser.Parse(@"'\n'"));
        Assert.Equal(new CharLiteralExpr('\''), ContractExprParser.Parse(@"'\''"));
        Assert.Equal(new CharLiteralExpr('A'), ContractExprParser.Parse(@"'\x41'"));
        Assert.Equal(new CharLiteralExpr('z'), ContractExprParser.Parse(@"'\u007A'"));
        Assert.Equal(new StringLiteralExpr(string.Empty), ContractExprParser.Parse("''"));
        Assert.Equal(new StringLiteralExpr("hello"), ContractExprParser.Parse("'hello'"));
        Assert.Equal(new StringLiteralExpr("a\nb"), ContractExprParser.Parse(@"'a\nb'"));
        Assert.Throws<FormatException>(() => ContractExprParser.Parse("'unterminated"));
        Assert.Throws<FormatException>(() => ContractExprParser.Parse(@"'\q'"));

        // 2. Context-aware SMT encoding for char (Int/BV) vs string (String)
        HashSet<string> strIds = ["s"];
        Assert.Equal("(= s \"a\")", SmtEncoder.Encode(ContractExprParser.Parse("s == 'a'"), stringIdentifiers: strIds));
        Assert.Equal("(= \"a\" s)", SmtEncoder.Encode(ContractExprParser.Parse("'a' == s"), stringIdentifiers: strIds));
        Assert.Equal("(not (= s \"a\"))", SmtEncoder.Encode(ContractExprParser.Parse("s != 'a'"), stringIdentifiers: strIds));
        Assert.Equal("(= \"a\" \"a\")", SmtEncoder.Encode(ContractExprParser.Parse("\"a\" == 'a'")));
        Assert.Equal("(= s \"hello\")", SmtEncoder.Encode(ContractExprParser.Parse("s == 'hello'"), stringIdentifiers: strIds));
        Assert.Equal("(= s \"\")", SmtEncoder.Encode(ContractExprParser.Parse("s == ''"), stringIdentifiers: strIds));
        Assert.Equal("(= c 122)", SmtEncoder.Encode(ContractExprParser.Parse("c == 'z'"), stringIdentifiers: strIds));
        Assert.Equal("(and (<= 97 c) (<= c 122))", SmtEncoder.Encode(ContractExprParser.Parse("'a' <= c <= 'z'"), stringIdentifiers: strIds));
        Assert.Equal("(str.prefixof \"b\" s)", SmtEncoder.Encode(ContractExprParser.Parse("starts_with(s, 'b')"), stringIdentifiers: strIds));
        Assert.Equal("(str.suffixof \"b\" s)", SmtEncoder.Encode(ContractExprParser.Parse("ends_with(s, 'b')"), stringIdentifiers: strIds));
        Assert.Equal("(str.contains s \"b\")", SmtEncoder.Encode(ContractExprParser.Parse("contains(s, 'b')"), stringIdentifiers: strIds));
        Assert.Equal("(= x #x00000061)", SmtEncoder.Encode(ContractExprParser.Parse("x == 'a'"), bitVecWidth: 32, bitVecIdentifiers: new HashSet<string>(["x"])));

        // BMP char literal in len('a') needs no BMP obligation; lone surrogate works for char Int and fails closed for string
        var lenOps = new List<string>();
        Assert.Equal("(= (str.len \"a\") 1)", SmtEncoder.Encode(ContractExprParser.Parse("len('a') == 1"), stringLengthOperands: lenOps));
        Assert.Empty(lenOps);
        Assert.Equal("(= c 55296)", SmtEncoder.Encode(ContractExprParser.Parse(@"c == '\uD800'"), stringIdentifiers: strIds));
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(ContractExprParser.Parse(@"s == '\uD800'"), stringIdentifiers: strIds));
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(ContractExprParser.Parse(@"len('\uD800') == 1")));

        // 3. Constants declared with single-quoted 1-char literals work across string and char positions
        Dictionary<string, ContractExpr> consts = ContractExprRewriter.ParseConstants([new SpecConstant("SEP", "'a'", 1)]);
        Assert.Equal("(= s \"a\")", SmtEncoder.Encode(ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse("s == SEP"), consts), stringIdentifiers: strIds));
        Assert.Equal("(= c 97)", SmtEncoder.Encode(ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse("c == SEP"), consts), stringIdentifiers: strIds));
        Assert.Equal("(str.prefixof \"a\" s)", SmtEncoder.Encode(ContractExprRewriter.SubstituteConstants(ContractExprParser.Parse("starts_with(s, SEP)"), consts), stringIdentifiers: strIds));

        // 4. End-to-end Z3 verification covering contracts, invariants, and cross-spec callee preconditions
        string dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "SingleQuote.cs.v.md"), """
                # Demo/SingleQuote
                ## Permissions
                - Only: `pure`
                ## Constants
                - `SEP = 'a'`
                ## Invariants
                - `Tag`: `Code != 'x' and Kind != 'z'`
                ## Behavior
                ### `Check(s: string, c: char) -> int`
                - Given `s == 'a' or starts_with(s, 'b') or c == 'z'`
                - Returns `result == 1`

                ### `IsLower(c: char) -> bool`
                - When `'a' <= c <= 'z'`, returns `result == true`
                - When `c < 'a' or c > 'z'`, returns `result == false`

                ### `PickChar(flag: bool) -> char`
                - When `flag`, returns `result == SEP`
                - When `not flag`, returns `result == 'z'`

                ### `PickStr(flag: bool) -> string`
                - When `flag`, returns `result == SEP`
                - When `not flag`, returns `result == 'hi'`

                ### `KeepTag(t: Tag) -> Tag`
                - Returns `result.Kind == t.Kind`
                """);
            File.WriteAllText(Path.Combine(dir, "SingleQuote.g.cs"), """
                using Floorplan;
                namespace Demo;
                public readonly record struct Tag(string Code, char Kind);
                [FloorplanSpec("SingleQuote.cs.v.md")]
                public static class SingleQuote
                {
                    public static int Check(string s, char c) => 1;
                    public static bool IsLower(char c) => c >= 'a' && c <= 'z';
                    public static char PickChar(bool flag) => flag ? 'a' : 'z';
                    public static string PickStr(bool flag) => flag ? "a" : "hi";
                    public static Tag KeepTag(Tag t) => t;
                }
                """);
            File.WriteAllText(Path.Combine(dir, "Caller.cs.v.md"), """
                # Demo/Caller
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Ok() -> int`
                - Returns `result == 1`

                ### `Bad() -> int`
                - Returns `result == 1`
                """);
            File.WriteAllText(Path.Combine(dir, "Caller.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("Caller.cs.v.md")]
                public static class Caller
                {
                    public static int Ok() => SingleQuote.Check("a", 'q');
                    public static int Bad() => SingleQuote.Check("nope", 'q');
                }
                """);

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(dir, new Z3Solver());
            Assert.False(report.Passed);
            Assert.DoesNotContain(report.Issues, static i => i.Spec.Contains("SingleQuote", StringComparison.Ordinal));
            Assert.DoesNotContain(report.Issues, static i => i.Target == "Ok");
            Assert.Contains(report.Issues, static i => i.Target == "Bad");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ForeignSidecarDigestValidationAndReportSerialization()
    {
        string root = CreateTempDir();
        try
        {
            string shared = Path.Combine(root, "shared");
            Directory.CreateDirectory(shared);
            string spec = Path.Combine(shared, "Ext.rs.v.md");
            File.WriteAllText(spec, "# Ext\n\n## Interface\n### `Ping() -> bool`\n");
            string digest = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(spec)));
            string wrongDigest = "sha256:" + new string('0', 64);

            File.WriteAllText(Path.Combine(root, "Ws.slnx"), "");
            File.WriteAllText(Path.Combine(root, "Consumer.cs.v.md"), "# Consumer\n\n## Imports\n- `shared/Ext.rs.v.md`\n\n## Interface\n### `Run() -> bool`\n");
            string sidecar = spec + ".verified.json";

            // Relative-path key succeeds with valid verifiedmark-report/0.3 evidence[].
            File.WriteAllText(
                sidecar,
                $$"""{"schema_version":"verifiedmark-report/0.3","profile":"verifiedmark-rust/0.3","passed":true,"digests":{"shared/Ext.rs.v.md":"{{digest}}"},"evidence":[{"spec":"shared/Ext.rs.v.md","spec_digest":"{{digest}}","core":"verifiedmark-core/0.3","profile":"verifiedmark-rust/0.3","effective_policy":{"permissions":{"mode":"unspecified","capabilities":[]},"overflow":"unbounded"},"checked_inputs":{},"eligible":true}]}""");
            Assert.True((await CoreProofRunner.VerifyDirectoryAsync(root, new Z3Solver())).Passed);

            // Legacy v0.2, missing evidence, ineligible, mismatched digest, bad checked_inputs, and bad profile fail closed.
            foreach (string badJson in new[]
            {
                $$$"""{"schema_version":"verifiedmark-report/0.2","passed":true,"digests":{"shared/Ext.rs.v.md":"{{{digest}}}"}}""",
                """{"schema_version":"verifiedmark-report/0.3","passed":true}""",
                """{"schema_version":"verifiedmark-report/0.3","passed":true,"evidence":[]}""",
                $$"""{"schema_version":"verifiedmark-report/0.3","profile":"verifiedmark-rust/0.3","passed":true,"evidence":[{"spec":"shared/Ext.rs.v.md","spec_digest":"{{wrongDigest}}","core":"verifiedmark-core/0.3","profile":"verifiedmark-rust/0.3","effective_policy":{"permissions":{"mode":"unspecified","capabilities":[]},"overflow":"unbounded"},"checked_inputs":{},"eligible":true}]}""",
                $$"""{"schema_version":"verifiedmark-report/0.3","profile":"verifiedmark-rust/0.3","passed":true,"evidence":[{"spec":"shared/Ext.rs.v.md","spec_digest":"{{digest}}","core":"verifiedmark-core/0.3","profile":"verifiedmark-rust/0.3","effective_policy":{"permissions":{"mode":"unspecified","capabilities":[]},"overflow":"unbounded"},"checked_inputs":{},"eligible":false}]}""",
                $$"""{"schema_version":"verifiedmark-report/0.3","profile":"verifiedmark-rust/0.3","passed":true,"evidence":[{"spec":"shared/Ext.rs.v.md","spec_digest":"{{digest}}","core":"verifiedmark-core/0.3","profile":"verifiedmark-rust/0.3","effective_policy":{"permissions":{"mode":"unspecified","capabilities":[]},"overflow":"unbounded"},"checked_inputs":{"missing.rs":"{{wrongDigest}}"},"eligible":true}]}""",
            })
            {
                File.WriteAllText(sidecar, badJson);
                Assert.False((await CoreProofRunner.VerifyDirectoryAsync(root, new Z3Solver())).Passed, badJson);
            }

            // Serializer emits digests sorted by key.
            var report = new VerifyReport(true, 2, 2, 0, [], Digests: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["b.cs.v.md"] = digest,
                ["a.cs.v.md"] = digest,
            });
            string json = VerifiedMarkReportFormatter.SerializeReport(report, indented: false);
            Assert.Contains("\"digests\":{\"a.cs.v.md\":", json, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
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
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-vm02-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }
}
