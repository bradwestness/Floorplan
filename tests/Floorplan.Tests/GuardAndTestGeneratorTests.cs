using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Floorplan.Analyzers;
using Floorplan.Tool;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tests;

public sealed class GuardAndTestGeneratorTests
{
    [Fact]
    public void GeneratedGuards_DogfoodedBudgetAndCliRoutingGuards_EnforcePreconditions()
    {
        // BudgetRulesGuards generated inside Floorplan assembly
        Assert.True(BudgetRulesGuards.CheckClampTimeoutSeconds(10, 1, 120));
        Assert.False(BudgetRulesGuards.CheckClampTimeoutSeconds(10, 0, 120));
        Assert.False(BudgetRulesGuards.CheckClampTimeoutSeconds(10, 50, 10));

        Assert.Equal(10, BudgetRulesGuards.ClampTimeoutSeconds(10, 1, 120));
        Assert.True(BudgetRulesGuards.TryClampTimeoutSeconds(500, 1, 120, out int clamped));
        Assert.Equal(120, clamped);
        Assert.False(BudgetRulesGuards.TryClampTimeoutSeconds(10, 20, 10, out int failedClamped));
        Assert.Equal(0, failedClamped);

        ArgumentException ex = Assert.Throws<ArgumentException>(() => BudgetRulesGuards.EnsureClampTimeoutSeconds(10, 20, 10));
        Assert.Contains("1 <= minSeconds <= maxSeconds", ex.Message, StringComparison.Ordinal);

        Assert.True(BudgetRulesGuards.IsCoveragePassing(90, 100, 90));
        Assert.False(BudgetRulesGuards.CheckIsCoveragePassing(101, 100, 90));
        Assert.False(BudgetRulesGuards.CheckIsCoveragePassing(90, 100, 101));
        Assert.Throws<ArgumentException>(() => BudgetRulesGuards.IsCoveragePassing(-1, 100, 90));

        // CliRoutingRulesGuards generated inside Floorplan.Tool assembly (internal via InternalsVisibleTo)
        Assert.True(CliRoutingRulesGuards.CheckComputeExitCode(false, 0));
        Assert.False(CliRoutingRulesGuards.CheckComputeExitCode(false, -1));
        Assert.Equal(1, CliRoutingRulesGuards.ComputeExitCode(false, 3));
        Assert.Throws<ArgumentException>(() => CliRoutingRulesGuards.ComputeExitCode(false, -2));
    }

    [Fact]
    public void GuardGenerator_HandlesRichTypesStringHelpersOverflowBypassAndKeywordParams()
    {
        const string code = """
            using Floorplan;

            namespace Commerce;

            public enum OrderState { Draft, Paid, Cancelled }

            public readonly record struct OrderInfo(decimal Subtotal, string Code, OrderState State);

            [FloorplanSpec("OrderGuards.cs.v.md")]
            public static class OrderRules
            {
                public static bool CheckOrder(OrderInfo order, int a, int b, long limit, char tag, bool @class)
                {
                    return order.Subtotal >= 0m && a + b <= 100 && limit >= long.MinValue && tag == 'A' && !@class;
                }
            }
            """;

        const string spec = """
            # Commerce/OrderGuards

            ```markdown
            # IgnoredHeadingInsideFence
            ### `Fake(x: int) -> bool`
            ```

            ## Permissions
            - Only: `pure`

            ## Behavior

            ### `CheckOrder(order: OrderInfo, a: int, b: int, limit: long, tag: char, class: bool) -> bool`

            - Given `order.Subtotal >= 0.00`
            - Given `len(order.Code) >= 3 and starts_with(order.Code, "ORD-") and ends_with(order.Code, "-OK") and contains(order.Code, "-")`
            - Given `order.State != Cancelled and order.State != OrderState.Draft`
            - Given `a + b <= 100 and (b != 0 implies a / b >= 0)`
            - Given `limit >= -9223372036854775808 and limit <= 9223372036854775807`
            - Given `tag == 'A' or tag == '\n'`
            - Given `not class`
            - Given `a - (-1) >= 0 and a * 1 % 2 >= -1`
            - Unchecked: `guard generation test`
            """;

        (GeneratorDriverRunResult result, CSharpCompilation outputCompilation) = RunGenerator(
            code,
            [("Commerce/OrderGuards.cs.v.md", spec)],
            includeXunit: false);

        Assert.Empty(result.Diagnostics);
        Assert.Empty(outputCompilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        Assembly asm = EmitAndLoad(outputCompilation, out CollectibleTestContext loadCtx);
        try
        {
            Type guardsType = asm.GetType("Commerce.OrderRulesGuards")!;
            Type orderType = asm.GetType("Commerce.OrderInfo")!;
            Type stateType = asm.GetType("Commerce.OrderState")!;
            object paid = Enum.Parse(stateType, "Paid");
            object draft = Enum.Parse(stateType, "Draft");
            MethodInfo check = guardsType.GetMethod("CheckCheckOrder")!;
            MethodInfo invoke = guardsType.GetMethod("CheckOrder")!;

            object validOrder = Activator.CreateInstance(orderType, 50.00m, "ORD-1-OK", paid)!;
            Assert.True((bool)check.Invoke(null, [validOrder, 10, 20, long.MinValue, 'A', false])!);
            Assert.True((bool)invoke.Invoke(null, [validOrder, 10, 20, long.MinValue, 'A', false])!);

            // Overflow bypass attempt: int.MaxValue + 1 wraps negative in unchecked C#; checked guard MUST reject it!
            Assert.False((bool)check.Invoke(null, [validOrder, int.MaxValue, 1, 0L, 'A', false])!);
            TargetInvocationException overflowEx = Assert.Throws<TargetInvocationException>(
                () => invoke.Invoke(null, [validOrder, int.MaxValue, 1, 0L, 'A', false]));
            Assert.IsType<ArgumentException>(overflowEx.InnerException);
            Assert.IsType<OverflowException>(overflowEx.InnerException.InnerException);

            // Null string property must fail guard cleanly without NullReferenceException
            object nullCodeOrder = Activator.CreateInstance(orderType, 50.00m, null!, paid)!;
            Assert.False((bool)check.Invoke(null, [nullCodeOrder, 10, 20, 0L, 'A', false])!);
            TargetInvocationException nullEx = Assert.Throws<TargetInvocationException>(
                () => invoke.Invoke(null, [nullCodeOrder, 10, 20, 0L, 'A', false]));
            Assert.IsType<ArgumentException>(nullEx.InnerException);

            // Enum mismatch fails guard
            object draftOrder = Activator.CreateInstance(orderType, 50.00m, "ORD-1-OK", draft)!;
            Assert.False((bool)check.Invoke(null, [draftOrder, 10, 20, 0L, 'A', false])!);

            // Keyword param failure
            Assert.False((bool)check.Invoke(null, [validOrder, 10, 20, 0L, 'A', true])!);
        }
        finally
        {
            loadCtx.Unload();
        }
    }

    [Fact]
    public void GuardGenerator_RejectsDivideByZeroAndRespectsInternalAccessibilityAndOptOut()
    {
        const string code = """
            using Floorplan;

            namespace InternalApp;

            internal readonly record struct Ratio(int Num, int Den);

            [FloorplanSpec("RatioRules.cs.v.md")]
            public static class RatioRules
            {
                internal static int Divide(Ratio r) => r.Num / r.Den;
            }
            """;

        const string spec = """
            # InternalApp/RatioRules

            ## Behavior

            ### `Divide(r: Ratio) -> int`
            - Given `r.Num / r.Den >= 0`
            - Unchecked: `guard generation test`
            """;

        (GeneratorDriverRunResult enabledResult, CSharpCompilation enabledComp) = RunGenerator(
            code,
            [("RatioRules.cs.v.md", spec)],
            includeXunit: false);

        Assert.Empty(enabledResult.Diagnostics);
        Assert.Empty(enabledComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        GeneratedSourceResult guardSource = Assert.Single(
            enabledResult.Results.SelectMany(static r => r.GeneratedSources),
            static s => s.HintName.EndsWith(".Guards.g.cs", StringComparison.Ordinal));
        Assert.Contains("internal static class RatioRulesGuards", guardSource.SourceText.ToString(), StringComparison.Ordinal);

        Assembly asm = EmitAndLoad(enabledComp, out CollectibleTestContext loadCtx);
        try
        {
            Type guardsType = asm.GetType("InternalApp.RatioRulesGuards")!;
            Type ratioType = asm.GetType("InternalApp.Ratio")!;
            MethodInfo check = guardsType.GetMethod("CheckDivide")!;
            MethodInfo ensure = guardsType.GetMethod("EnsureDivide")!;

            object zeroDen = Activator.CreateInstance(ratioType, 10, 0)!;
            Assert.False((bool)check.Invoke(null, [zeroDen])!);
            TargetInvocationException divEx = Assert.Throws<TargetInvocationException>(() => ensure.Invoke(null, [zeroDen]));
            Assert.IsType<ArgumentException>(divEx.InnerException);
            Assert.IsType<DivideByZeroException>(divEx.InnerException.InnerException);
        }
        finally
        {
            loadCtx.Unload();
        }

        // Opt out via FloorplanGenerateGuards=false
        (GeneratorDriverRunResult disabledResult, _) = RunGenerator(
            code,
            [("RatioRules.cs.v.md", spec)],
            includeXunit: false,
            globalOptions: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["build_property.FloorplanGenerateGuards"] = "false",
            });

        Assert.Empty(disabledResult.Diagnostics);
        Assert.DoesNotContain(
            disabledResult.Results.SelectMany(static r => r.GeneratedSources),
            static s => s.HintName.EndsWith(".Guards.g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void ExampleTestGenerator_EmitsAndCompilesAllLiteralTypesAndRespectsOptOut()
    {
        const string code = """
            using Floorplan;

            namespace SampleApp;

            public enum Tier { Free, Pro }

            public readonly record struct Cart(int Qty, decimal Price, Tier Tier);

            public readonly record struct Summary(decimal Total, bool Discounted);

            [FloorplanSpec("Pricing.cs.v.md")]
            public static class Pricing
            {
                public static Summary Quote(Cart cart, long bonus, char code, string tag)
                {
                    decimal total = cart.Qty * cart.Price - bonus;
                    bool disc = cart.Tier == Tier.Pro && code == 'P' && tag == "VIP";
                    return new Summary(total, disc);
                }

                public static bool IsPositive(int n) => n > 0;
            }
            """;

        const string spec = """
            # SampleApp/Pricing

            ## Behavior

            ### `Quote(cart: Cart, bonus: long, code: char, tag: string) -> Summary`

            | cart | bonus | code | tag | returns |
            | --- | --- | --- | --- | --- |
            | Cart(2, 10.50, Pro) | 1 | 'P' | "VIP" | Summary { Total: 20.00, Discounted: true } |
            | Cart { Qty: 1, Price: 5.00, Tier: Tier.Free } | 0L | 'X' | "REG" | Summary(5.00, false) |
            | default | 0 | 'A' | "" | Summary(0.00, false) |

            ### `IsPositive(n: int) -> bool`

            | n | returns |
            | --- | --- |
            | 1 | true |
            | -2147483648 | false |
            """;

        (GeneratorDriverRunResult result, CSharpCompilation outputComp) = RunGenerator(
            code,
            [("Pricing.cs.v.md", spec)],
            includeXunit: true);

        Assert.Empty(result.Diagnostics);
        Assert.Empty(outputComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        GeneratedSourceResult testSource = Assert.Single(
            result.Results.SelectMany(static r => r.GeneratedSources),
            static s => s.HintName.EndsWith(".Examples.g.cs", StringComparison.Ordinal));
        string text = testSource.SourceText.ToString();
        Assert.Contains("Assert.True(actual);", text, StringComparison.Ordinal);
        Assert.Contains("Assert.False(actual);", text, StringComparison.Ordinal);
        Assert.Contains("int.MinValue", text, StringComparison.Ordinal);
        Assert.Contains("default(global::SampleApp.Cart)", text, StringComparison.Ordinal);

        // Execute every generated [Fact] method from the compiled in-memory assembly!
        Assembly asm = EmitAndLoad(outputComp, out CollectibleTestContext loadCtx);
        try
        {
            Type testClass = asm.GetType("Floorplan.Generated.Tests.SampleAppPricingExampleTests")!;
            object instance = Activator.CreateInstance(testClass)!;
            MethodInfo[] facts = testClass.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            Assert.Equal(5, facts.Length);
            foreach (MethodInfo fact in facts)
            {
                fact.Invoke(instance, null);
            }
        }
        finally
        {
            loadCtx.Unload();
        }

        // No xUnit reference => no Examples.g.cs emitted
        (GeneratorDriverRunResult noXunit, _) = RunGenerator(code, [("Pricing.cs.v.md", spec)], includeXunit: false);
        Assert.DoesNotContain(
            noXunit.Results.SelectMany(static r => r.GeneratedSources),
            static s => s.HintName.EndsWith(".Examples.g.cs", StringComparison.Ordinal));

        // Explicit opt-out via FloorplanGenerateTests=false
        (GeneratorDriverRunResult optedOut, _) = RunGenerator(
            code,
            [("Pricing.cs.v.md", spec)],
            includeXunit: true,
            globalOptions: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["build_property.FloorplanGenerateTests"] = "false",
            });
        Assert.DoesNotContain(
            optedOut.Results.SelectMany(static r => r.GeneratedSources),
            static s => s.HintName.EndsWith(".Examples.g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void Generator_ReportsFP0001ForInvalidGivenAndInvalidExampleTablesAndDisambiguatesDuplicateTitles()
    {
        const string code = """
            using Floorplan;

            namespace BadSpecs;

            public enum Color { Red }

            public readonly record struct Box(int Size);

            [FloorplanSpec("Broken.cs.v.md")]
            public static class Broken
            {
                public static bool BadSyntax(int x) => x > 0;
                public static bool BadIdent(int x) => x > 0;
                public static bool BadCall(string s) => s.Length > 0;
                public static bool BadTableCol(int x) => x > 0;
                public static bool BadMissingReturns(int x) => x > 0;
                public static Color BadEnum(Box b) => Color.Red;
            }
            """;

        const string brokenSpec = """
            # BadSpecs/Broken

            ## Behavior

            ### `BadSyntax(x: int) -> bool`
            - Given `x >=`

            ### `BadIdent(x: int) -> bool`
            - Given `missingVar > 0`

            ### `BadCall(s: string) -> bool`
            - Given `unknown_fn(s) > 0`

            ### `BadTableCol(x: int) -> bool`
            | wrongCol | returns |
            | --- | --- |
            | 1 | true |

            ### `BadMissingReturns(x: int) -> bool`
            | x | expected |
            | --- | --- |
            | 1 | true |

            ### `BadEnum(b: Box) -> Color`
            | b | returns |
            | --- | --- |
            | Box(1) | Blue |
            """;

        (GeneratorDriverRunResult badResult, _) = RunGenerator(
            code,
            [
                ("A/Broken.cs.v.md", brokenSpec),
                ("B/DupTitle.cs.v.md", "# BadSpecs/Broken\n\n## Permissions\n- Only: `pure`\n"),
            ],
            includeXunit: true);

        Assert.All(badResult.Diagnostics, static d => Assert.Equal("FP0001", d.Id));
        Assert.True(badResult.Diagnostics.Length >= 6, $"Expected at least 6 FP0001 diagnostics, got {badResult.Diagnostics.Length}.");

        // Duplicate spec titles both produce unique .Floorplan.g.cs hint names without crashing
        GeneratedSourceResult[] metaSources = badResult.Results
            .SelectMany(static r => r.GeneratedSources)
            .Where(static s => s.HintName.EndsWith(".Floorplan.g.cs", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, metaSources.Length);
        Assert.NotEqual(metaSources[0].HintName, metaSources[1].HintName);
    }

    private static (GeneratorDriverRunResult Result, CSharpCompilation OutputCompilation) RunGenerator(
        string csharpSource,
        (string Path, string Content)[] specs,
        bool includeXunit,
        Dictionary<string, string>? globalOptions = null)
    {
        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(FloorplanSpecAttribute).Assembly.Location),
        };

        string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        foreach (string dll in new[] { "System.Runtime.dll", "System.Collections.dll", "netstandard.dll" })
        {
            string full = Path.Combine(runtimeDir, dll);
            if (File.Exists(full))
            {
                references.Add(MetadataReference.CreateFromFile(full));
            }
        }

        if (includeXunit)
        {
            references.Add(MetadataReference.CreateFromFile(typeof(FactAttribute).Assembly.Location));
            references.Add(MetadataReference.CreateFromFile(typeof(Assert).Assembly.Location));
        }

        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName: "FloorplanGeneratorTest_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            syntaxTrees: [CSharpSyntaxTree.ParseText(csharpSource, path: "Test.g.cs")],
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        ImmutableArray<AdditionalText> additionalTexts = specs
            .Select(static s => (AdditionalText)new InMemoryAdditionalText(s.Path, s.Content))
            .ToImmutableArray();

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: additionalTexts,
            optionsProvider: globalOptions is null ? null : new DictionaryOptionsProvider(globalOptions));

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updatedCompilation, out _);
        return (driver.GetRunResult(), (CSharpCompilation)updatedCompilation);
    }

    private static Assembly EmitAndLoad(CSharpCompilation compilation, out CollectibleTestContext context)
    {
        using var peStream = new MemoryStream();
        EmitResult emit = compilation.Emit(peStream);
        Assert.True(
            emit.Success,
            "Failed to emit test compilation: " + string.Join("; ", emit.Diagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture))));
        peStream.Position = 0;
        context = new CollectibleTestContext();
        return context.LoadFromStream(peStream);
    }

    private sealed class CollectibleTestContext() : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }

    private sealed class InMemoryAdditionalText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    private sealed class DictionaryOptionsProvider(Dictionary<string, string> values) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new DictionaryOptions(values);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => EmptyOptions.Instance;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => EmptyOptions.Instance;

        private sealed class DictionaryOptions(Dictionary<string, string> map) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, out string value) => map.TryGetValue(key, out value!);
        }

        private sealed class EmptyOptions : AnalyzerConfigOptions
        {
            public static readonly EmptyOptions Instance = new();

            public override bool TryGetValue(string key, out string value)
            {
                value = string.Empty;
                return false;
            }
        }
    }
}
