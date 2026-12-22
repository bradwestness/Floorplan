using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Floorplan.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tests;

public sealed class GuardAndTestAuditRegressionTests
{
    [Fact]
    public void CodegenEscaping_UnicodeLineTerminatorsAndXmlChars_DoNotBreakOutOfCommentsOrStrings()
    {
        const string code = """
            using Floorplan;

            namespace EscapingDemo;

            [FloorplanSpec("Escape.cs.v.md")]
            public static class EscapeRules
            {
                public static bool Check(int x) => x > 0;
            }
            """;

        string spec =
            "# Pricing & <Discounts>\u2028public class Injected {} //\n\n"
            + "## Behavior\n\n"
            + "### `Check(x: int) -> bool`\n"
            + "- Given `x > 0\u2028`\n\n"
            + "| x | returns |\n"
            + "| --- | --- |\n"
            + "| 1 | true |\n"
            + "| 0 | false |\n";

        (GeneratorDriverRunResult result, CSharpCompilation outputComp) = RunGenerator(code, [("Escape.cs.v.md", spec)], includeXunit: true);

        Assert.Empty(result.Diagnostics);
        Assert.Empty(outputComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));
        Assert.DoesNotContain(
            result.Results.SelectMany(static r => r.GeneratedSources).Select(static s => s.SourceText.ToString()),
            static text => text.Contains('\u2028', StringComparison.Ordinal));
    }

    [Fact]
    public void GuardGenerator_ShortCircuitsImpliesOnNullableStringsAndGuardsReferenceChainsAndArrays()
    {
        const string code = """
            using Floorplan;

            namespace NullSafety;

            public sealed record Customer(string Name);

            [FloorplanSpec("NullRules.cs.v.md")]
            public static class NullRules
            {
                public static string? ApplyCoupon(bool hasCoupon, string? coupon, Customer customer, int[] items, int ex, int amount)
                {
                    return hasCoupon ? coupon : customer.Name + items.Length + ex + amount;
                }

                public static bool CheckLength(string s) => s.Length > 0;
            }
            """;

        const string spec = """
            # NullSafety/NullRules

            ## Behavior

            ### `ApplyCoupon(hasCoupon: bool, coupon: string?, customer: Customer, items: int[], ex: int, amount: int) -> string?`
            - Given `hasCoupon implies len(coupon) > 0`
            - Given `not hasCoupon or starts_with(coupon, "SAVE")`
            - Given `len(customer.Name) > 0 and len(items) > 0`
            - Given `not (ex == -1) and amount >= -2147483648 and +amount >= -2147483648`
            - Given `true or false`
            - Unchecked: `guard generation test`

            ### `CheckLength(s: string) -> bool`
            - Given `s.Length > 0 and s != "\u0000"`
            - Unchecked: `guard generation test`
            """;

        (GeneratorDriverRunResult result, CSharpCompilation outputComp) = RunGenerator(code, [("NullRules.cs.v.md", spec)], includeXunit: false);

        Assert.Empty(result.Diagnostics);
        Assert.Empty(outputComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        Assembly asm = EmitAndLoad(outputComp, out CollectibleTestContext loadCtx);
        try
        {
            Type guardsType = asm.GetType("NullSafety.NullRulesGuards")!;
            Type customerType = asm.GetType("NullSafety.Customer")!;
            object customer = Activator.CreateInstance(customerType, "Alice")!;
            int[] items = [1, 2];

            MethodInfo checkApply = guardsType.GetMethod("CheckApplyCoupon")!;
            MethodInfo ensureApply = guardsType.GetMethod("EnsureApplyCoupon")!;
            MethodInfo checkLen = guardsType.GetMethod("CheckCheckLength")!;

            // Short-circuit: hasCoupon == false with coupon == null MUST pass!
            Assert.True((bool)checkApply.Invoke(null, [false, null, customer, items, 0, 1])!);
            // hasCoupon == true with coupon == null MUST fail cleanly (no NRE)
            Assert.False((bool)checkApply.Invoke(null, [true, null, customer, items, 0, 1])!);
            // Null reference-type root customer or null array MUST fail cleanly
            Assert.False((bool)checkApply.Invoke(null, [false, null, null, items, 0, 1])!);
            Assert.False((bool)checkApply.Invoke(null, [false, null, customer, null, 0, 1])!);
            // Ensure throws ArgumentException wrapping NullReferenceException
            TargetInvocationException ex = Assert.Throws<TargetInvocationException>(
                () => ensureApply.Invoke(null, [false, null, null, items, 0, 1]));
            Assert.IsType<ArgumentException>(ex.InnerException);
            Assert.IsType<NullReferenceException>(ex.InnerException.InnerException);

            // s.Length > 0 on null string returns false (no NRE)
            Assert.False((bool)checkLen.Invoke(null, [null])!);
            Assert.True((bool)checkLen.Invoke(null, ["ok"])!);
            Assert.False((bool)checkLen.Invoke(null, ["\0"])!);

            // `not ex == -1` parses as `!(ex == -1)`
            Assert.False((bool)checkApply.Invoke(null, [false, null, customer, items, -1, 1])!);
        }
        finally
        {
            loadCtx.Unload();
        }
    }

    [Fact]
    public void ExampleTestGenerator_HandlesNestedStructsInitPropsEscapesPipesMultiTablesAndNullables()
    {
        const string code = """
            using Floorplan;

            namespace RichExamples;

            public enum Status { Pending = 0, Done = 1 }

            public readonly record struct Point(int X, int Y);

            public readonly struct InitBox
            {
                public string Name { get; init; }
                public Point Origin { get; init; }
            }

            public readonly record struct Pair(string Left, string Right);

            public readonly record struct CharToken(char Sep, int Count);

            [FloorplanSpec("Rich.cs.v.md")]
            public static class RichRules
            {
                public static string Describe(InitBox box, Pair pair, CharToken tok, Status status)
                    => $"{box.Name}|{box.Origin.X},{box.Origin.Y}|{pair.Left}|{pair.Right}|{tok.Sep}|{tok.Count}|{(int)status}";

                public static int? MaybeAdd(int? a, byte b, sbyte c, short d, ushort e, uint f, ulong g)
                    => a is null ? null : a.Value + b + c + d + e + (int)f + (int)g;

                public static string? EchoNullable(string? s) => s;

                public static int Overload(int a) => a + 1;
                public static int Overload(int a, int b) => a + b;
            }
            """;

        string spec =
            "# RichExamples/Rich\r"
            + "\r"
            + "~~~markdown\r"
            + "- Given `broken_inside_tilde_fence`\r"
            + "~~~\r"
            + "\r"
            + "## Behavior\r"
            + "\r"
            + "### `Describe(box: InitBox, pair: Pair, tok: CharToken, status: Status) -> string`\r"
            + "\r"
            + "| box | pair | tok | status | returns |\r"
            + "| --- | --- | --- | --- | --- |\r"
            + "| InitBox { Name: \"hello (world)\", Origin: Point(1, 2) } | Pair(\"C:\\\\\", \"a\\|b\") | CharToken(',', 3) | 1 | \"hello (world)\\|1,2\\|C:\\\\\\|a\\|b\\|,\\|3\\|1\" |\r"
            + "\r"
            + "#### Edge Cases\r"
            + "| status | tok | pair | box | returns |\r"
            + "| --- | --- | --- | --- | --- |\r"
            + "| Status.Pending | CharToken('\"', 1) | Pair(\"\\u0041\", \"x\") | InitBox { Origin: Point(0, 0), Name: \"ok\" } | \"ok\\|0,0\\|A\\|x\\|\\\"\\|1\\|0\" |\r"
            + "\r"
            + "### `MaybeAdd(a: int?, b: byte, c: sbyte, d: short, e: ushort, f: uint, g: ulong) -> int?`\r"
            + "| a | b | c | d | e | f | g | returns |\r"
            + "| --- | --- | --- | --- | --- | --- | --- | --- |\r"
            + "| null | 1 | -1 | 2 | 3 | 4 | 5 | null |\r"
            + "| 10 | 1 | -1 | 2 | 3 | 4 | 5 | 24 |\r"
            + "\r"
            + "### `EchoNullable(s: string?) -> string?`\r"
            + "| s | returns |\r"
            + "| --- | --- | --- |\r"
            + "| null | null |\r"
            + "| \"hi\" | \"hi\" |\r"
            + "\r"
            + "### `Overload(a: int) -> int`\r"
            + "| a | returns |\r"
            + "| --- | --- |\r"
            + "| 1 | 2 |\r"
            + "\r"
            + "### `Overload(a: int, b: int) -> int`\r"
            + "| a | b | returns |\r"
            + "| --- | --- | --- |\r"
            + "| 2 | 3 | 5 |\r";

        (GeneratorDriverRunResult result, CSharpCompilation outputComp) = RunGenerator(code, [("Rich.cs.v.md", spec)], includeXunit: true);

        Assert.Empty(result.Diagnostics);
        Assert.Empty(outputComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        Assembly asm = EmitAndLoad(outputComp, out CollectibleTestContext loadCtx);
        try
        {
            Type testClass = asm.GetType("Floorplan.Generated.Tests.RichExamplesRichExampleTests")!;
            object instance = Activator.CreateInstance(testClass)!;
            MethodInfo[] facts = testClass.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            Assert.Equal(8, facts.Length);
            foreach (MethodInfo fact in facts)
            {
                fact.Invoke(instance, null);
            }
        }
        finally
        {
            loadCtx.Unload();
        }
    }

    [Fact]
    public void Generator_HandlesCaseInsensitiveHintCollisionsGenericCoresAndDuplicateAdditionalFiles()
    {
        const string code = """
            using Floorplan;

            namespace A.B
            {
                [FloorplanSpec("One.cs.v.md")]
                public static class Rules
                {
                    public static int Foo(int x) => x;
                    public static int CheckFoo(int x) => x;
                    public static int RefSkip(ref int x) => x;
                }
            }

            namespace A_B
            {
                [FloorplanSpec("Two.cs.v.md")]
                public static class Rules
                {
                    public static int Foo(int x) => x;
                }
            }

            namespace Generics
            {
                [FloorplanSpec("Generic.cs.v.md")]
                public static class Box<T>
                {
                    public static int Size(int n) => n;
                }
            }
            """;

        const string specOne = """
            # FooBar

            ## Behavior
            ### `Foo(x: int) -> int`
            - Given `x >= 0`
            | x | returns |
            | --- | --- |
            | 1 | 1 |

            ### `CheckFoo(x: int) -> int`
            - Given `x >= 0`
            - Unchecked: `guard generation test`
            """;

        const string specTwo = """
            # Foobar

            ## Behavior
            ### `Foo(x: int) -> int`
            - Given `x >= 0`
            | x | returns |
            | --- | --- |
            | 2 | 2 |
            """;

        const string genericSpec = """
            # Generics/Box
            ## Behavior
            ### `Size(n: int) -> int`
            - Given `n >= 0`
            | n | returns |
            | --- | --- |
            | 1 | 1 |
            """;

        (GeneratorDriverRunResult result, CSharpCompilation outputComp) = RunGenerator(
            code,
            [
                ("A/One.cs.v.md", specOne),
                ("A\\One.cs.v.md", specOne), // duplicate normalized path deduplicated
                ("B/Two.cs.v.md", specTwo),
                ("G/Generic.cs.v.md", genericSpec),
            ],
            includeXunit: true);

        Assert.Empty(result.Diagnostics);
        Assert.Empty(outputComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        GeneratedSourceResult[] allSources = result.Results.SelectMany(static r => r.GeneratedSources).ToArray();
        Assert.Equal(2, allSources.Count(static s => s.HintName.EndsWith(".Guards.g.cs", StringComparison.Ordinal)));
        Assert.Equal(2, allSources.Count(static s => s.HintName.EndsWith(".Examples.g.cs", StringComparison.Ordinal)));
    }

    [Fact]
    public void Generator_ReportsFP0001ForTypeErrorsDeepNestingInvalidEscapesAndMalformedSpecs()
    {
        const string code = """
            using System;
            using Floorplan;

            namespace InvalidCases;

            public enum Color { Red }
            public readonly struct SecretBox { private readonly int _hidden; public SecretBox(int v) => _hidden = v; }
            public readonly record struct Item(int A, int B);

            [FloorplanSpec("Invalid.cs.v.md")]
            public static class InvalidRules
            {
                public static int NonBool(int x) => x;
                public static bool BadOp(int x, string s) => x > 0 && s.Length > 0;
                public static bool NullableAndFloat(int? a, double b) => a.HasValue && b > 0;
                public static bool PrivateAccess(SecretBox box) => box.Equals(default(SecretBox));
                public static bool DeepNest(int x) => x > 0;
                public static bool BadSpan(ReadOnlySpan<int> span) => span.Length > 0;
                public static Color BadLiterals(Item item, string s, char c, decimal d) => Color.Red;
            }
            """;

        string deepParens = new string('(', 140) + "x > 0" + new string(')', 140);
        string spec =
            "# InvalidCases/Invalid\n\n"
            + "## Behavior\n\n"
            + "### InvalidHeadingNoArrow(x: int)\n\n"
            + "### `NonBool(x: int) -> int`\n"
            + "- Given `x + 1`\n"
            + "- Given not_wrapped_in_backticks\n\n"
            + "### `BadOp(x: int, s: string) -> bool`\n"
            + "- Given `starts_with(x, \"a\")`\n"
            + "- Given `len(x) > 0`\n"
            + "- Given `x < \"a\"`\n"
            + "- Given `not x`\n"
            + "- Given `x and true`\n"
            + "- Given `s + 1 > 0`\n"
            + "- Given `s == \"\\z\"`\n"
            + "- Given `x <= 99999999999999999999999999999999.0`\n\n"
            + "### `NullableAndFloat(a: int?, b: double) -> bool`\n"
            + "- Given `a > 0`\n"
            + "- Given `b > 0`\n\n"
            + "### `PrivateAccess(box: SecretBox) -> bool`\n"
            + "- Given `box._hidden >= 0`\n\n"
            + "### `DeepNest(x: int) -> bool`\n"
            + $"- Given `{deepParens}`\n\n"
            + "### `BadSpan(span: ReadOnlySpan<int>) -> bool`\n"
            + "| span | returns |\n"
            + "| --- | --- |\n"
            + "| default | false |\n\n"
            + "### `BadLiterals(item: Item, s: string, c: char, d: decimal) -> Color`\n"
            + "| item | s | c | d | returns |\n"
            + "| --- | --- | --- | --- | --- |\n"
            + "| Item { bad } | \"ok\" | 'a' | 1.0 | Red |\n"
            + "| Item { A: 1, A: 2 } | \"ok\" | 'a' | 1.0 | Red |\n"
            + "| Item(1, 2) | \"unterminated\\\" | 'a' | 1.0 | Red |\n"
            + "| Item(1, 2) | \"ok\" | ''' | 1.0 | Red |\n"
            + "| Item(1, 2) | \"ok\" | 'a' | 1,2 | Red |\n"
            + "| Item(1, 2) | \"ok\" | 'a' | 1.0 | Wrong.Red |\n"
            + "| 1 | 2 |\n\n"
            + "~~~\n"
            + "unclosed tilde fence\n";

        (GeneratorDriverRunResult result, _) = RunGenerator(code, [("Invalid.cs.v.md", spec)], includeXunit: true);

        Assert.All(result.Diagnostics, static d => Assert.Equal("FP0001", d.Id));
        Assert.True(result.Diagnostics.Length >= 15, $"Expected at least 15 FP0001 diagnostics, got {result.Diagnostics.Length}.");
    }

    [Fact]
    public void IncrementalGenerator_ReRunWithUnchangedAndModifiedSpec_MaintainsValueEquality()
    {
        const string code = """
            using Floorplan;

            namespace IncDemo;

            [FloorplanSpec("Inc.cs.v.md")]
            public static class IncRules
            {
                public static bool Positive(int x) => x > 0;
            }
            """;

        const string specV1 = """
            # IncDemo/Inc

            ## Behavior
            ### `Positive(x: int) -> bool`
            - Given `x >= -100`
            - Returns `result == (x > 0)`
            | x | returns |
            | --- | --- |
            | 1 | true |
            """;

        const string specV2 = """
            # IncDemo/Inc

            ## Behavior
            ### `Positive(x: int) -> bool`
            - Given `x >= -200`
            - Returns `result == (x > 0)`
            | x | returns |
            | --- | --- |
            | 1 | true |
            | 0 | false |
            """;

        CSharpCompilation comp = CreateCompilation(code, includeXunit: true);
        AdditionalText fileV1 = new InMemoryAdditionalText("Inc.cs.v.md", specV1);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: [fileV1],
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

        driver = driver.RunGenerators(comp);
        GeneratorDriver sameDriver = driver.RunGenerators(comp);
        Assert.Empty(sameDriver.GetRunResult().Diagnostics);

        AdditionalText fileV2 = new InMemoryAdditionalText("Inc.cs.v.md", specV2);
        GeneratorDriver updatedDriver = sameDriver.ReplaceAdditionalText(fileV1, fileV2).RunGenerators(comp);
        GeneratorDriverRunResult updatedResult = updatedDriver.GetRunResult();
        Assert.Empty(updatedResult.Diagnostics);
        Assert.Contains(
            updatedResult.Results.SelectMany(static r => r.GeneratedSources),
            static s => s.HintName.EndsWith(".Examples.g.cs", StringComparison.Ordinal)
                && s.SourceText.ToString().Contains("Positive_Example_02", StringComparison.Ordinal));

        // Modify only a table cell (same row count, different cell value) and only a param type
        const string specV3 = """
            # IncDemo/Inc

            ## Behavior
            ### `Positive(x: int) -> bool`
            - Given `x >= -200`
            | x | returns |
            | --- | --- |
            | 2 | true |
            | 0 | false |
            """;
        AdditionalText fileV3 = new InMemoryAdditionalText("Inc.cs.v.md", specV3);
        GeneratorDriver cellUpdated = updatedDriver.ReplaceAdditionalText(fileV2, fileV3).RunGenerators(comp);
        Assert.Empty(cellUpdated.GetRunResult().Diagnostics);

        const string specV4 = """
            # IncDemo/Inc

            ## Behavior
            ### `Positive(x: long) -> bool`
            - Given `x >= -200`
            | x | returns |
            | --- | --- |
            | 2 | true |
            | 0 | false |
            """;
        AdditionalText fileV4 = new InMemoryAdditionalText("Inc.cs.v.md", specV4);
        GeneratorDriver paramUpdated = cellUpdated.ReplaceAdditionalText(fileV3, fileV4).RunGenerators(comp);
        Assert.Empty(paramUpdated.GetRunResult().Diagnostics);

        const string specV5 = """
            # IncDemo/IncRenamed

            ## Behavior
            ### `Positive(x: long) -> bool`
            - Given `x >= -200`
            | x | returns |
            | --- | --- |
            | 2 | true |
            | 0 | false |
            """;
        AdditionalText fileV5 = new InMemoryAdditionalText("Inc.cs.v.md", specV5);
        GeneratorDriver titleUpdated = paramUpdated.ReplaceAdditionalText(fileV4, fileV5).RunGenerators(comp);
        Assert.Empty(titleUpdated.GetRunResult().Diagnostics);
    }

    [Fact]
    public void Generator_DiscoversReferencedAssemblyCoresResolvesSameArityOverloadsAndCoversEscapeAndModelPaths()
    {
        // 1) Compile a separate domain library assembly containing a [FloorplanSpec] class
        const string libCode = """
            using Floorplan;

            namespace DomainLib;

            public interface IOrderBase { int BaseId { get; } }
            public struct FieldStruct { public int X; }

            [FloorplanSpec("Domain/Calc.cs.v.md")]
            public static class CalcRules
            {
                public static int Pick(int amount) => amount * 2;
                public static decimal Pick(decimal rate) => rate * 10m;
                public static int SumField(FieldStruct f) => f.X;
                public static long EchoLong(long v) => v;
                public static void AssertPositive(int n) { }
            }
            """;

        CSharpCompilation libComp = CreateCompilation(libCode, includeXunit: false);
        using var libStream = new MemoryStream();
        Assert.True(libComp.Emit(libStream).Success);
        MetadataReference libRef = MetadataReference.CreateFromImage(libStream.ToArray());

        const string libSpec = """
            # DomainLib/Calc

            ## Behavior

            ### `Pick(amount: int) -> int`
            | amount | returns |
            | --- | --- |
            | 3 | 6 |

            ### `Pick(rate: decimal) -> decimal`
            | rate | returns |
            | --- | --- |
            | 1.5 | 15.0 |

            ### `SumField(f: FieldStruct) -> int`
            | f | returns |
            | --- | --- |
            | FieldStruct { X: 7 } | 7 |

            ### `EchoLong(v: long) -> long`
            | v | returns |
            | --- | --- |
            | -9223372036854775808 | -9223372036854775808 |
            """;

        // 2) Run generator on a test project compilation that ONLY references DomainLib (no local cores)
        CSharpCompilation testComp = CreateCompilation("namespace TestProj;", includeXunit: true)
            .AddReferences(libRef);

        GeneratorDriver refDriver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryAdditionalText("src/../Domain/Calc.cs.v.md", libSpec)]);

        refDriver = refDriver.RunGeneratorsAndUpdateCompilation(testComp, out Compilation updatedTestComp, out _);
        GeneratorDriverRunResult refResult = refDriver.GetRunResult();

        Assert.Empty(refResult.Diagnostics);
        Assert.Empty(updatedTestComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));
        // Referenced-only spec emits Examples.g.cs without duplicating SpecMetadata or Guards
        GeneratedSourceResult[] refSources = refResult.Results.SelectMany(static r => r.GeneratedSources).ToArray();
        Assert.Single(refSources, static s => s.HintName.EndsWith(".Examples.g.cs", StringComparison.Ordinal));
        Assert.DoesNotContain(refSources, static s => s.HintName.EndsWith(".Guards.g.cs", StringComparison.Ordinal));

        // 3) Cover void guarded method, escape sequences (\a\b\f\v\r\t\0\'\"\\), unary -decimal,
        //    bad unicode escape, and multi-backtick Given span
        const string localCode = """
            using Floorplan;

            namespace EscapeChecks;

            [FloorplanSpec("Local.cs.v.md")]
            public static class LocalRules
            {
                public static void Validate(string s, decimal d, char c) { }
                public static bool CheckAll(int a, decimal d, string s, char c) => a != 0 && d > -1m && s.Length > 0 && c != '\0';
            }
            """;

        const string localSpec = """
            # EscapeChecks/Local

            ## Behavior

            ### `Validate(s: string, d: decimal, c: char) -> void`
            - Given ``c != '`' and d >= -1.5 and s != "\a\b\f\v\r\t\0\'\"\\"``
            - Unchecked: `guard generation test`

            ### `CheckAll(a: int, d: decimal, s: string, c: char) -> bool`
            - Given `a >= -3000000000 and a <= 3000000000 and d <= 99.5 and c != '\u0041'`
            | a | d | s | c | returns |
            | --- | --- | --- | --- | --- |
            | 1 | 2.0 | "ok" | A | true |
            | 0 | 2.0 | "ok" | A | false |
            """;

        (GeneratorDriverRunResult localResult, CSharpCompilation localComp) = RunGenerator(
            localCode,
            [("Local.cs.v.md", localSpec)],
            includeXunit: true);

        Assert.Empty(localResult.Diagnostics);
        Assert.Empty(localComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        // 4) Cover bad escape sequences, bad numeric formats, missing parens, and malformed struct literals
        const string errorSpec = """
            # EscapeChecks/Local

            ## Behavior

            ### `CheckAll(a: int, d: decimal, s: string, c: char) -> bool`
            - Given `s == "\u12"`
            - Given `s == "\uZZZZ"`
            - Given `a <= 99999999999999999999999`
            - Given `a >= -99999999999999999999999`
            - Given `(a > 0`
            - Given `len(s`
            - Given `a > 0 extra`
            - Given `s == "unterminated`
            - Given `c == '`
            - Given `c == 'ab'`
            - Given `-(s) == 0`
            | a | d | s | c | returns |
            | --- | --- | --- | --- | --- |
            | nope | 1.0 | "ok" | 'a' | true |
            | 1 | 1.0 | "\u12" | 'a' | true |
            """;

        (GeneratorDriverRunResult errResult, _) = RunGenerator(localCode, [("Local.cs.v.md", errorSpec)], includeXunit: true);
        Assert.True(errResult.Diagnostics.Length >= 3);
        Assert.All(errResult.Diagnostics, static d => Assert.Equal("FP0001", d.Id));

        // 5) Cover inherited interface property access, qualified enum on LHS, and struct error branches
        const string edgeCode = """
            using Floorplan;

            namespace EdgeCases;

            public enum Kind { Alpha, Beta }
            public interface IIdentifiable { int Id { get; } }
            public interface IEntity : IIdentifiable { }
            public readonly record struct Pair(int A, int B);

            [FloorplanSpec("Edge.cs.v.md")]
            public static class EdgeRules
            {
                public static bool Check(IEntity e, Kind k, Pair p, object o) => e.Id >= 0 && k == Kind.Alpha && p.A >= 0 && o is not null;
            }
            """;

        const string edgeGoodSpec = """
            # EdgeCases/Edge

            ## Behavior
            ### `Check(e: IEntity, k: Kind, p: Pair, o: object) -> bool`
            - Given `e.Id >= 0 and Kind.Alpha == k and -(p.A) <= 0`
            - Unchecked: `guard generation test`
            """;

        (GeneratorDriverRunResult edgeGood, CSharpCompilation edgeComp) = RunGenerator(edgeCode, [("Edge.cs.v.md", edgeGoodSpec)], includeXunit: false);
        Assert.Empty(edgeGood.Diagnostics);
        Assert.Empty(edgeComp.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        const string edgeBadSpec = """
            # EdgeCases/Edge

            ## Behavior
            ### `Check(e: IEntity, k: Kind, p: Pair, o: object) -> bool`
            | e | k | p | o | returns |
            | --- | --- | --- | --- | --- |
            | x | Alpha | Pair(1, 2, 3) | x | true |
            | x | Alpha | not_a_struct | x | true |
            | x | Alpha | Pair { Missing: 1 } | x | true |
            """;

        (GeneratorDriverRunResult edgeBad, _) = RunGenerator(edgeCode, [("Edge.cs.v.md", edgeBadSpec)], includeXunit: true);
        Assert.True(edgeBad.Diagnostics.Length >= 3);
        Assert.All(edgeBad.Diagnostics, static d => Assert.Equal("FP0001", d.Id));

        // 6) Cover BudgetRulesGuards TryIsCoveragePassing & EnsureIsCoveragePassing in Floorplan assembly
        Assert.True(Floorplan.Verification.BudgetRulesGuards.TryIsCoveragePassing(95, 100, 90, out bool ok));
        Assert.True(ok);
        Assert.False(Floorplan.Verification.BudgetRulesGuards.TryIsCoveragePassing(105, 100, 90, out bool bad));
        Assert.False(bad);
        Floorplan.Verification.BudgetRulesGuards.EnsureIsCoveragePassing(90, 100, 90);
    }

    private static (GeneratorDriverRunResult Result, CSharpCompilation OutputCompilation) RunGenerator(
        string csharpSource,
        (string Path, string Content)[] specs,
        bool includeXunit)
    {
        CSharpCompilation compilation = CreateCompilation(csharpSource, includeXunit);
        ImmutableArray<AdditionalText> additionalTexts = specs
            .Select(static s => (AdditionalText)new InMemoryAdditionalText(s.Path, s.Content))
            .ToImmutableArray();

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: additionalTexts);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updatedCompilation, out _);
        return (driver.GetRunResult(), (CSharpCompilation)updatedCompilation);
    }

    private static CSharpCompilation CreateCompilation(string csharpSource, bool includeXunit)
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

        return CSharpCompilation.Create(
            assemblyName: "FloorplanAuditTest_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            syntaxTrees: [CSharpSyntaxTree.ParseText(csharpSource, path: "Test.g.cs")],
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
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
}
