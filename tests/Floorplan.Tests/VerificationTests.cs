using System.Collections.Immutable;
using System.Globalization;
using Floorplan.Analyzers;
using Floorplan.Tool;
using Floorplan.Tool.Verification;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Floorplan.Tests;

public sealed class VerificationTests
{
    [Fact]
    public void ContractExprAndSmtEncoder_HandlePrecedenceChainingAndArithmetic()
    {
        ContractExpr chained = ContractExprParser.Parse("0 <= n <= 100 and (not flag implies (a + b * 2 - c / 3 % 5) != -1)");
        string smt = SmtEncoder.Encode(chained);

        Assert.Contains("(<= 0 n)", smt, StringComparison.Ordinal);
        Assert.Contains("(<= n 100)", smt, StringComparison.Ordinal);
        Assert.Contains("(fp_div c 3)", smt, StringComparison.Ordinal);
        Assert.Contains("(fp_rem", smt, StringComparison.Ordinal);
        Assert.Contains("(- 1)", smt, StringComparison.Ordinal);

        Assert.Equal("Int", SmtEncoder.MapSort("long"));
        Assert.Equal("Bool", SmtEncoder.MapSort("bool"));
        Assert.Equal("(- 9223372036854775808)", SmtEncoder.FormatInt(long.MinValue));

        Assert.Throws<NotSupportedException>(() => SmtEncoder.MapSort("Guid"));
        Assert.Throws<FormatException>(() => ContractExprParser.Parse("a @ b"));
        Assert.Throws<FormatException>(() => ContractExprParser.Parse("(a + 1"));
        Assert.Throws<FormatException>(() => ContractExprParser.Parse("a b"));
        Assert.Throws<FormatException>(() => ContractExprParser.Parse(")"));
    }

    [Fact]
    public void Z3Solver_ProvesValidQueryFindsCounterexampleAndCachesProofs()
    {
        var solver = new Z3Solver();

        const string validQuery = """
            (set-logic ALL)
            (declare-const x Int)
            (assert (>= x 0))
            (assert (not (>= (+ x 1) 1)))
            (check-sat)
            (get-model)
            """;

        Z3Verdict first = solver.Check(validQuery);
        Assert.Equal(Z3Status.Proved, first.Status);
        Assert.False(first.FromCache);

        Z3Verdict second = solver.Check(validQuery);
        Assert.Equal(Z3Status.Proved, second.Status);
        Assert.True(second.FromCache);

        const string invalidQuery = """
            (set-logic ALL)
            (declare-const x Int)
            (assert (not (> x 10)))
            (check-sat)
            (get-model)
            """;

        Z3Verdict refuted = solver.Check(invalidQuery);
        Assert.Equal(Z3Status.Counterexample, refuted.Status);
        Assert.True(refuted.Counterexample.ContainsKey("x"));

        Z3Verdict unknown = Z3Solver.ParseOutput("unknown");
        Assert.Equal(Z3Status.Unknown, unknown.Status);

        var badSolver = new Z3Solver("nonexistent-z3-binary-floorplan");
        Assert.Equal(Z3Status.Unknown, badSolver.Check(validQuery).Status);
    }

    [Fact]
    public async Task VerifyCommand_SelfVerifiesAllFloorplanAndToolSpecsInRepo()
    {
        string repoRoot = FindRepoRoot();
        string floorplanSrc = Path.Combine(repoRoot, "src", "Floorplan");
        string toolSrc = Path.Combine(repoRoot, "src", "Floorplan.Tool");

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = await Program.RunAsync(["verify", floorplanSrc], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Empty(stderr.ToString());
        Assert.Contains("PASS  Verified 4 spec(s):", stdout.ToString(), StringComparison.Ordinal);

        using var toolOut = new StringWriter();
        using var toolErr = new StringWriter();
        int toolExit = await Program.RunAsync(["verify", toolSrc], toolOut, toolErr);

        Assert.Equal(0, toolExit);
        Assert.Empty(toolErr.ToString());
        Assert.Contains("PASS  Verified 2 spec(s):", toolOut.ToString(), StringComparison.Ordinal);

        // Also verify canonical verifiedmark-report/0.1 JSON output mode
        using var jsonOut = new StringWriter();
        using var jsonErr = new StringWriter();
        Assert.Equal(0, await Program.RunAsync(["verify", floorplanSrc, "--json"], jsonOut, jsonErr));
        Assert.Contains("\"schema_version\": \"verifiedmark-report/0.1\"", jsonOut.ToString(), StringComparison.Ordinal);
        Assert.Contains("\"profile\": \"verifiedmark-dotnet/0.1\"", jsonOut.ToString(), StringComparison.Ordinal);
        Assert.Contains("\"passed\": true", jsonOut.ToString(), StringComparison.Ordinal);
        Assert.Contains("\"stage\": \"ok\"", jsonOut.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifyCommand_DetectsZ3CounterexampleAndExampleFailure()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-verify-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Discount.cs.v.md"), """
                # Billing/Discount

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `ApplyDiscount(price: int, percent: int) -> int`
                - Given `price >= 0`
                - Given `0 <= percent <= 100`
                - Returns `0 <= result <= price`

                | price | percent | returns |
                | --- | --- | --- |
                | 100 | 20 | 80 |
                """);

            // Deliberately buggy implementation: forgets to subtract discount (adds it instead!)
            File.WriteAllText(Path.Combine(tempDir, "Discount.g.cs"), """
                using Floorplan;

                namespace Billing;

                [FloorplanCore("Discount.cs.v.md")]
                public static class Discount
                {
                    public static int ApplyDiscount(int price, int percent)
                    {
                        int delta = price * percent / 100;
                        int total = price;
                        total = total + delta;
                        return total;
                    }
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await Program.RunAsync(["verify", tempDir], stdout, stderr);

            Assert.Equal(1, exitCode);
            string errors = stderr.ToString();
            Assert.Contains("[proof]", errors, StringComparison.Ordinal);
            Assert.Contains("counterexample:", errors, StringComparison.Ordinal);
            Assert.Contains("[examples]", errors, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyCommand_CoversSampleInitAndInvalidUsage()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-sample-verify-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            using var initOut = new StringWriter();
            using var initErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["init", tempDir, "--sample"], initOut, initErr));

            using var verifyOut = new StringWriter();
            using var verifyErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["verify", tempDir], verifyOut, verifyErr));
            Assert.Contains("PASS", verifyOut.ToString(), StringComparison.Ordinal);

            using var badOut = new StringWriter();
            using var badErr = new StringWriter();
            Assert.Equal(2, await Program.RunAsync(["verify", "--bogus"], badOut, badErr));
            Assert.Equal(2, await Program.RunAsync(["verify", "a", "b"], badOut, badErr));
            Assert.Equal(1, await Program.RunAsync(["verify", Path.Combine(tempDir, "does-not-exist")], badOut, badErr));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task BoundaryAnalyzer_EnforcesFP0003CoreTypesAndFP0004Dependencies()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using Floorplan;

            namespace Sample;

            public sealed class FakeDbContext { }

            public interface IUntrustedService { }

            [FloorplanCapability("OrderStore.cs.v.md")]
            public interface IOrderStore { }

            public readonly record struct Money(long Cents);

            public struct MutableStruct { public int X; }

            [FloorplanCore("Core.cs.v.md")]
            public sealed class BadCore
            {
                private readonly List<int> _items = [];

                public BadCore(FakeDbContext db) { }

                public MutableStruct BadReturn(object raw) => default;

                public Money GoodReturn(Money m, ReadOnlySpan<int> span, int? opt) => m;
            }

            [FloorplanShell("Shell.cs.v.md")]
            public sealed class MixedShell
            {
                public MixedShell(IOrderStore okStore, TimeProvider clock, FakeDbContext badDb, IUntrustedService badSvc) { }
            }
            """;

        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, path: "BoundaryTest.g.cs");
        MetadataReference[] references =
        [
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(List<int>).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(TimeProvider).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(FloorplanCoreAttribute).Assembly.Location),
        ];

        string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location) ?? string.Empty;
        string systemRuntime = Path.Combine(runtimeDir, "System.Runtime.dll");
        if (File.Exists(systemRuntime))
        {
            references = [.. references, MetadataReference.CreateFromFile(systemRuntime)];
        }

        CSharpCompilation compilation = CSharpCompilation.Create(
            "BoundaryTestAsm",
            [tree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new FloorplanBoundaryAnalyzer()));

        ImmutableArray<Diagnostic> diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();

        // BadCore: _items (FP0003), FakeDbContext ctor (FP0004), MutableStruct return (FP0003), object param (FP0003)
        // MixedShell: FakeDbContext ctor (FP0004), IUntrustedService ctor (FP0004); IOrderStore + TimeProvider allowed
        Assert.Equal(3, diagnostics.Count(static d => d.Id == "FP0003"));
        Assert.Equal(3, diagnostics.Count(static d => d.Id == "FP0004"));
        Assert.DoesNotContain(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'Sample.IOrderStore'", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'System.TimeProvider'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VerifyCommand_CoversExpressionBodiesTernaryOperatorsAndDiagnostics()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-edge-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // Empty dir with no specs
            using var emptyOut = new StringWriter();
            using var emptyErr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["verify", tempDir], emptyOut, emptyErr));
            Assert.Contains("[discover]", emptyErr.ToString(), StringComparison.Ordinal);

            // Rich expression-bodied, ternary, unary, nested-block, remainder, and boolean ops
            File.WriteAllText(Path.Combine(tempDir, "MathCore.cs.v.md"), """
                # Sample/MathCore

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Abs(x: int) -> int`
                - Returns `result >= 0`
                - When `x >= 0`, returns `result == x`
                - When `x < 0`, returns `result == -x`

                | x | returns |
                | --- | --- |
                | -5 | 5 |
                | 7 | 7 |

                ### `IsEvenAndPositive(n: int) -> bool`
                - Returns `result == (n > 0 and n % 2 == 0)`

                | n | returns |
                | --- | --- |
                | 4 | true |
                | 3 | false |

                ### `EchoLabel(label: string) -> string`

                | label | returns |
                | --- | --- |
                | "ok" | "ok" |
                """);

            File.WriteAllText(Path.Combine(tempDir, "MathCore.g.cs"), """
                using Floorplan;

                namespace Sample;

                [FloorplanCore("MathCore.cs.v.md")]
                public static class MathCore
                {
                    public static int Abs(int x) => x >= 0 ? x : -x;

                    public static bool IsEvenAndPositive(int n)
                    {
                        bool positive = n > 0;
                        bool even = false;
                        even = n % 2 == 0;
                        if (!positive)
                        {
                            return false;
                        }
                        else
                        {
                            {
                                return positive && even;
                            }
                        }
                    }

                    public static string EchoLabel(string label) => label;
                }
                """);

            using var okOut = new StringWriter();
            using var okErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["verify", tempDir], okOut, okErr));
            Assert.Contains("PASS", okOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyCommand_ReportsBindingSignatureContractAnalyzerAndTableIssues()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-issues-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1) Unbound spec + broken spec
            File.WriteAllText(Path.Combine(tempDir, "MissingImpl.cs.v.md"), "# Missing\n## Behavior\n### `Foo(x: int) -> int`\n");
            File.WriteAllText(Path.Combine(tempDir, "InvalidSpec.cs.v.md"), "## Permissions\n- Only: `pure`\n");

            // 2) Spec exercising signature mismatch, bad contract, unsupported loop, missing returns column, and FP0002
            File.WriteAllText(Path.Combine(tempDir, "Faulty.cs.v.md"), """
                # Faulty

                ## Behavior

                ### `MissingMethod(a: int) -> int`
                - Returns `result == a`

                ### `WrongArity(a: int, b: int) -> int`
                - Returns `result == a`

                ### `WrongName(expectedName: int) -> int`
                - Returns `result == expectedName`

                ### `BadContract(a: int) -> int`
                - Returns `a @@@ b`

                ### `HasLoop(n: int) -> int`
                - Returns `result >= 0`

                ### `BadTable(a: int) -> int`

                | a | wrong_col |
                | --- | --- |
                | 1 | 1 |
                """);

            File.WriteAllText(Path.Combine(tempDir, "Faulty.g.cs"), """
                using System;
                using Floorplan;

                namespace Sample;

                [FloorplanCore("Faulty.cs.v.md")]
                public static class Faulty
                {
                    public static int WrongArity(int a) => a;

                    public static int WrongName(int actualName) => actualName;

                    public static int BadContract(int a) => a;

                    public static int HasLoop(int n)
                    {
                        for (int i = 0; i < n; i++)
                        {
                        }

                        return n;
                    }

                    public static int BadTable(int a)
                    {
                        _ = DateTime.UtcNow;
                        return a;
                    }
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            int exitCode = await Program.RunAsync(["verify", tempDir], stdout, stderr);

            Assert.Equal(1, exitCode);
            string err = stderr.ToString();
            Assert.Contains("[parse]", err, StringComparison.Ordinal);
            Assert.Contains("[analyzer]", err, StringComparison.Ordinal);
            Assert.Contains("[binding]", err, StringComparison.Ordinal);
            Assert.Contains("[signature]", err, StringComparison.Ordinal);
            Assert.Contains("[contract]", err, StringComparison.Ordinal);
            Assert.Contains("[proof]", err, StringComparison.Ordinal);
            Assert.Contains("[examples]", err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BudgetRules_AndCapabilityAttribute_WorkAtRuntime()
    {
        Assert.True(BudgetRules.IsTighterCeiling(500, 250));
        Assert.False(BudgetRules.IsTighterCeiling(500, 501));
        Assert.False(BudgetRules.IsTighterCeiling(-1, 0));

        Assert.Equal(1, BudgetRules.ClampTimeoutSeconds(0, 1, 120));
        Assert.Equal(45, BudgetRules.ClampTimeoutSeconds(45, 1, 120));
        Assert.Equal(120, BudgetRules.ClampTimeoutSeconds(999, 1, 120));

        Assert.True(BudgetRules.IsCoveragePassing(90, 100, 90));
        Assert.False(BudgetRules.IsCoveragePassing(89, 100, 90));
        Assert.True(BudgetRules.IsCoveragePassing(0, 0, 0));
        Assert.False(BudgetRules.IsCoveragePassing(0, 0, 90));

        var cap = new FloorplanCapabilityAttribute("Store.cs.v.md");
        Assert.Equal("Store.cs.v.md", cap.SpecPath);
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Floorplan.slnx")))
            {
                return dir;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate Floorplan.slnx above test output directory.");
    }
}
