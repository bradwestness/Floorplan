using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Floorplan.Analyzers;
using Floorplan.Tool.Verification;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tests;

public sealed class DogfoodingImprovementsTests
{
    [Fact]
    public async Task CharStringMethods_LowerToSmtAndRejectNonConstantOrNonOrdinal()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-dogfood-char-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "CharStringRules.cs.v.md"), """
                # Demo/CharStringRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `IsAbsoluteSafe(path: string) -> bool`
                - When `starts_with(path, "/")`, returns `result == false`
                - When `contains(path, ":")`, returns `result == false`
                - When `ends_with(path, "!")`, returns `result == false`
                - Returns `result == (not starts_with(path, "/") and not contains(path, ":") and not ends_with(path, "!"))`

                ### `SameExact(a: string, b: string) -> bool`
                - Returns `result == (a == b)`
                """);

            File.WriteAllText(Path.Combine(tempDir, "CharStringRules.g.cs"), """
                using System;
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("CharStringRules.cs.v.md")]
                public static class CharStringRules
                {
                    public static bool IsAbsoluteSafe(string path)
                    {
                        return !path.StartsWith('/')
                            && !path.Contains(':', StringComparison.Ordinal)
                            && !path.EndsWith('!');
                    }

                    public static bool SameExact(string a, string b)
                    {
                        return string.Equals(a, b, StringComparison.Ordinal);
                    }
                }
                """);

            var solver = new Z3Solver();
            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));
            Assert.Equal(5, passReport.ProofsProved);

            // Non-constant char argument must be rejected soundly.
            File.WriteAllText(Path.Combine(tempDir, "CharStringRules.cs.v.md"), """
                # Demo/CharStringRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `HasNeedle(path: string, needle: char) -> bool`
                - Returns `result == true or result == false`
                """);

            File.WriteAllText(Path.Combine(tempDir, "CharStringRules.g.cs"), """
                using System;
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("CharStringRules.cs.v.md")]
                public static class CharStringRules
                {
                    public static bool HasNeedle(string path, char needle) => path.Contains(needle, StringComparison.Ordinal);
                }
                """);

            VerifyReport nonConstCharReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.False(nonConstCharReport.Passed);
            Assert.Contains(nonConstCharReport.Issues, static i => i.Stage == "proof" && i.Message.Contains("Non-constant char", StringComparison.Ordinal));

            // Non-Ordinal StringComparison (e.g. OrdinalIgnoreCase) must be rejected soundly.
            File.WriteAllText(Path.Combine(tempDir, "CharStringRules.cs.v.md"), """
                # Demo/CharStringRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `HasColon(path: string) -> bool`
                - Returns `result == contains(path, ":")`
                """);

            File.WriteAllText(Path.Combine(tempDir, "CharStringRules.g.cs"), """
                using System;
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("CharStringRules.cs.v.md")]
                public static class CharStringRules
                {
                    public static bool HasColon(string path) => path.Contains(':', StringComparison.OrdinalIgnoreCase);
                }
                """);

            VerifyReport ignoreCaseReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.False(ignoreCaseReport.Passed);
            Assert.Contains(ignoreCaseReport.Issues, static i => i.Stage == "proof" && i.Message.Contains("StringComparison.Ordinal", StringComparison.Ordinal));

            // 1-arg string.StartsWith(string) / EndsWith(string) uses CurrentCulture in .NET and must be rejected soundly.
            File.WriteAllText(Path.Combine(tempDir, "CharStringRules.cs.v.md"), """
                # Demo/CharStringRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `CultureStarts(path: string) -> bool`
                - Returns `result == starts_with(path, "ac")`

                ### `CultureEnds(path: string) -> bool`
                - Returns `result == ends_with(path, "ac")`
                """);

            File.WriteAllText(Path.Combine(tempDir, "CharStringRules.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("CharStringRules.cs.v.md")]
                public static class CharStringRules
                {
                    public static bool CultureStarts(string path) => path.StartsWith("ac");
                    public static bool CultureEnds(string path) => path.EndsWith("ac");
                }
                """);

            VerifyReport cultureReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.False(cultureReport.Passed);
            Assert.Equal(2, cultureReport.Issues.Count(static i => i.Stage == "proof" && i.Message.Contains("CurrentCulture", StringComparison.Ordinal)));

            // Backslash escape soundness: Z3 must NOT decode literal "\u0041" as "A".
            Assert.Equal("\"\\u{5c}u0041\"", SmtEncoder.FormatString(@"\u0041"));

            File.WriteAllText(Path.Combine(tempDir, "CharStringRules.cs.v.md"), """
                # Demo/CharStringRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `HasLiteralUnicodeEscape(s: string) -> bool`
                - When `s == "A"`, returns `result == false`
                - When `s == "\\u0041"`, returns `result == true`
                """);

            File.WriteAllText(Path.Combine(tempDir, "CharStringRules.g.cs"), """
                using System;
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("CharStringRules.cs.v.md")]
                public static class CharStringRules
                {
                    public static bool HasLiteralUnicodeEscape(string s) => s.Contains(@"\u0041", StringComparison.Ordinal);
                }
                """);

            VerifyReport escapeReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.True(escapeReport.Passed, string.Join("; ", escapeReport.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DecimalRound_LowersAllFiveMidpointModesAndRejectsUnsupportedArgs()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-dogfood-round-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "RoundingRules.cs.v.md"), """
                # Demo/RoundingRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `RoundToEvenDefault(x: decimal) -> decimal`
                - When `x == 1.5`, returns `result == 2.0`
                - When `x == 2.5`, returns `result == 2.0`
                - When `x == -1.5`, returns `result == -2.0`
                - When `x == -2.5`, returns `result == -2.0`

                ### `RoundCentsEven(x: decimal) -> decimal`
                - When `x == 19.425`, returns `result == 19.42`
                - When `x == 19.435`, returns `result == 19.44`

                ### `RoundCentsAway(x: decimal) -> decimal`
                - When `x == 19.425`, returns `result == 19.43`
                - When `x == -19.425`, returns `result == -19.43`

                ### `RoundAwayNamed(x: decimal) -> decimal`
                - When `x == 2.5`, returns `result == 3.0`
                - When `x == -2.5`, returns `result == -3.0`

                ### `RoundToZero(x: decimal) -> decimal`
                - When `x == 1.9`, returns `result == 1.0`
                - When `x == -1.9`, returns `result == -1.0`

                ### `RoundFloor(x: decimal) -> decimal`
                - When `x == 1.1`, returns `result == 1.0`
                - When `x == -1.1`, returns `result == -2.0`

                ### `RoundCeiling(x: decimal) -> decimal`
                - When `x == 1.1`, returns `result == 2.0`
                - When `x == -1.1`, returns `result == -1.0`
                """);

            File.WriteAllText(Path.Combine(tempDir, "RoundingRules.g.cs"), """
                using System;
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("RoundingRules.cs.v.md")]
                public static class RoundingRules
                {
                    public static decimal RoundToEvenDefault(decimal x) => decimal.Round(x);
                    public static decimal RoundCentsEven(decimal x) => Math.Round(x, 2, MidpointRounding.ToEven);
                    public static decimal RoundCentsAway(decimal x) => decimal.Round(mode: MidpointRounding.AwayFromZero, d: x, decimals: 2);
                    public static decimal RoundAwayNamed(decimal x) => Math.Round(x, MidpointRounding.AwayFromZero);
                    public static decimal RoundToZero(decimal x) => decimal.Round(x, MidpointRounding.ToZero);
                    public static decimal RoundFloor(decimal x) => decimal.Round(x, MidpointRounding.ToNegativeInfinity);
                    public static decimal RoundCeiling(decimal x) => decimal.Round(x, MidpointRounding.ToPositiveInfinity);
                }
                """);

            var solver = new Z3Solver();
            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));
            Assert.Equal(16, passReport.ProofsProved);

            // Wrong rounding expectation (ToEven of 2.5 is 2.0, not 3.0) must be caught by Z3.
            File.WriteAllText(Path.Combine(tempDir, "RoundingRules.cs.v.md"), """
                # Demo/RoundingRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `RoundToEvenDefault(x: decimal) -> decimal`
                - When `x == 2.5`, returns `result == 3.0`
                """);

            File.WriteAllText(Path.Combine(tempDir, "RoundingRules.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("RoundingRules.cs.v.md")]
                public static class RoundingRules
                {
                    public static decimal RoundToEvenDefault(decimal x) => decimal.Round(x);
                }
                """);

            VerifyReport wrongExpectation = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.False(wrongExpectation.Passed);
            Assert.Contains(wrongExpectation.Issues, static i => i.Stage == "proof");

            // Out-of-range digits (> 6) and non-constant digits must fail cleanly.
            File.WriteAllText(Path.Combine(tempDir, "RoundingRules.cs.v.md"), """
                # Demo/RoundingRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `TooManyDigits(x: decimal) -> decimal`
                - Returns `result >= 0.0 or result < 0.0`

                ### `DynamicDigits(x: decimal, digits: int) -> decimal`
                - Given `0 <= digits <= 2`
                - Returns `result >= 0.0 or result < 0.0`
                """);

            File.WriteAllText(Path.Combine(tempDir, "RoundingRules.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("RoundingRules.cs.v.md")]
                public static class RoundingRules
                {
                    public static decimal TooManyDigits(decimal x) => decimal.Round(x, 7);
                    public static decimal DynamicDigits(decimal x, int digits) => decimal.Round(x, digits);
                }
                """);

            VerifyReport badDigits = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.False(badDigits.Passed);
            Assert.Equal(2, badDigits.Issues.Count(static i => i.Stage == "proof" && i.Message.Contains("0..6", StringComparison.Ordinal)));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Constants_SubstituteInExampleTablesAndGeneratedXunitTests()
    {
        const string specMarkdown = """
            # Demo/ConstantExamples

            ## Permissions
            - Only: `pure`

            ## Constants
            - `MAX_QTY = 100`
            - `UNIT_PRICE = 12.50`
            - `PREFIX = "VINYL-"`
            - `Draft = 999`

            ## Behavior

            ### `Summarize(item: OrderLine, code: string, cap: int) -> OrderLine`
            - Given `item.Qty >= 0 and item.Price >= 0.00 and cap >= 0`
            - Returns `result.Qty >= 0 and result.Qty <= cap`

            | item | code | cap | returns |
            | --- | --- | --- | --- |
            | OrderLine { Qty: MAX_QTY, Price: UNIT_PRICE, Status: Draft } | PREFIX | MAX_QTY | OrderLine { Qty: MAX_QTY, Price: UNIT_PRICE, Status: Draft } |
            | OrderLine(MAX_QTY, UNIT_PRICE, Draft) | "OTHER" | MAX_QTY | OrderLine(MAX_QTY, UNIT_PRICE, Draft) |

            ### `ResolveOptional(cap: int?, status: LineStatus?) -> int`

            | cap | status | returns |
            | --- | --- | --- |
            | MAX_QTY | Draft | MAX_QTY |
            | null | null | 0 |
            """;

        const string csharpSource = """
            using System;
            using Floorplan;

            namespace Demo;

            public enum LineStatus { Draft, Confirmed }

            public readonly record struct OrderLine(int Qty, decimal Price, LineStatus Status);

            [FloorplanSpec("ConstantExamples.cs.v.md")]
            public static class ConstantExamples
            {
                public static OrderLine Summarize(OrderLine item, string code, int cap)
                {
                    int qty = item.Qty > cap ? cap : item.Qty;
                    bool hasPrefix = code.StartsWith("VINYL-", StringComparison.Ordinal);
                    return hasPrefix
                        ? new OrderLine(qty, item.Price, item.Status)
                        : new OrderLine(qty, item.Price, item.Status);
                }

                public static int ResolveOptional(int? cap, LineStatus? status)
                {
                    if (cap.HasValue && status == LineStatus.Draft)
                    {
                        return cap.Value;
                    }

                    return 0;
                }
            }
            """;

        // 1. Verify ExampleTableRunner via CoreProofRunner (dotnet fp verify path).
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-dogfood-const-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "ConstantExamples.cs.v.md"), specMarkdown);
            File.WriteAllText(Path.Combine(tempDir, "ConstantExamples.g.cs"), csharpSource);

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(tempDir, new Z3Solver());
            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));
            Assert.Equal(4, report.ExampleRowsChecked);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }

        // 2. Verify FloorplanSpecGenerator -> ExampleTestEmitter path compiles and all generated [Fact] methods pass!
        string trustedAssemblies = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        List<MetadataReference> references = trustedAssemblies
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(FloorplanSpecAttribute).Assembly.Location));
        references.Add(MetadataReference.CreateFromFile(typeof(FactAttribute).Assembly.Location));
        references.Add(MetadataReference.CreateFromFile(typeof(Assert).Assembly.Location));

        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName: "FloorplanConstExampleGenTest_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            syntaxTrees: [CSharpSyntaxTree.ParseText(csharpSource, path: "ConstantExamples.g.cs")],
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: [new MemoryAdditionalText("ConstantExamples.cs.v.md", specMarkdown)]);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updatedCompilation, out ImmutableArray<Diagnostic> genDiags);
        Assert.Empty(genDiags);

        GeneratorDriverRunResult runResult = driver.GetRunResult();
        GeneratedSourceResult examplesSource = Assert.Single(
            runResult.Results[0].GeneratedSources,
            static s => s.HintName.EndsWith(".Examples.g.cs", StringComparison.Ordinal));

        string generatedCode = examplesSource.SourceText.ToString();
        Assert.Contains("100", generatedCode, StringComparison.Ordinal);
        Assert.Contains("12.50m", generatedCode, StringComparison.Ordinal);
        Assert.Contains("\"VINYL-\"", generatedCode, StringComparison.Ordinal);
        Assert.Contains("global::Demo.LineStatus.Draft", generatedCode, StringComparison.Ordinal);

        using var peStream = new MemoryStream();
        EmitResult emit = updatedCompilation.Emit(peStream);
        Assert.True(emit.Success, string.Join("; ", emit.Diagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture))));

        peStream.Position = 0;
        var loadContext = new CollectibleContext();
        try
        {
            Assembly assembly = loadContext.LoadFromStream(peStream);
            Type testClass = Assert.Single(assembly.GetTypes(), static t => t.Name.EndsWith("ExampleTests", StringComparison.Ordinal));
            MethodInfo[] facts = testClass.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(static m => m.GetCustomAttribute<FactAttribute>() is not null)
                .ToArray();
            Assert.Equal(4, facts.Length);

            object instance = Activator.CreateInstance(testClass)!;
            foreach (MethodInfo fact in facts)
            {
                fact.Invoke(instance, null);
            }
        }
        finally
        {
            loadContext.Unload();
        }
    }

    [Fact]
    public async Task AuditRegressions_ExampleParserParityHexEscapesStructsNullablesAndErrorHandling()
    {
        const string specMarkdown = """
            # Demo/RichExamples

            ## Permissions
            - Only: `pure`

            ## Constants
            - `HEX_BYTE = 0x7F`
            - `HEX_MASK = 0xFF`
            - `NL_TAG = "ok\n\t\"\\\u0041"`

            ## Behavior

            ### `EchoNested(outer: OuterBox, note: string?) -> string?`

            | outer | note | returns |
            | --- | --- | --- |
            | `OuterBox { Item: InnerBox(1, "a (b), \"c\""), Tag: NL_TAG }` | `null` | `null` |
            | OuterBox { Item: InnerBox(2, "x"), Tag: "plain" } | NL_TAG | NL_TAG |

            ### `CheckPrimitives(b: byte, sb: sbyte, s: short, us: ushort, u: uint, ul: ulong, l: long, ch: char, box: InitBox) -> long`

            | b | sb | s | us | u | ul | l | ch | box | returns |
            | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
            | `HEX_MASK` | `HEX_BYTE` | `-10` | `HEX_MASK` | `HEX_MASK` | `HEX_MASK` | `100L` | `'\n'` | InitBox { Count: 5, Code: "ok" } | 105L |
            | 0 | 0 | 0 | 0 | 0 | 0 | 0x10 | 'A' | default | 16 |
            """;

        const string csharpSource = """
            using Floorplan;

            namespace Demo;

            public readonly record struct InnerBox(int Id, string Label);
            public readonly record struct OuterBox(InnerBox Item, string Tag);

            public readonly struct InitBox
            {
                public int Count { get; init; }
                public string? Code { get; init; }
            }

            [FloorplanSpec("RichExamples.cs.v.md")]
            public static class RichExamples
            {
                public static string? EchoNested(OuterBox outer, string? note)
                {
                    if (note is null)
                    {
                        return null;
                    }

                    return outer.Item.Id == 2 ? note : outer.Tag;
                }

                public static long CheckPrimitives(byte b, sbyte sb, short s, ushort us, uint u, ulong ul, long l, char ch, InitBox box)
                {
                    if (ch == '\n' && b == 0xFF && sb == 0x7F && s == -10 && us == 0xFF && u == 0xFFu && ul == 0xFFul && box.Code == "ok")
                    {
                        return l + box.Count;
                    }

                    return l + box.Count;
                }
            }
            """;

        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-audit-ex-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1. ExampleTableRunner parity check
            File.WriteAllText(Path.Combine(tempDir, "RichExamples.cs.v.md"), specMarkdown);
            File.WriteAllText(Path.Combine(tempDir, "RichExamples.g.cs"), csharpSource);

            var solver = new Z3Solver();
            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => $"[{i.Stage}] {i.Message}")));
            Assert.Equal(4, passReport.ExampleRowsChecked);

            // 2. FloorplanSpecGenerator -> ExampleTestEmitter parity check (compiles & all generated facts pass)
            string trustedAssemblies = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
            List<MetadataReference> references = trustedAssemblies
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
                .ToList();
            references.Add(MetadataReference.CreateFromFile(typeof(FloorplanSpecAttribute).Assembly.Location));
            references.Add(MetadataReference.CreateFromFile(typeof(FactAttribute).Assembly.Location));
            references.Add(MetadataReference.CreateFromFile(typeof(Assert).Assembly.Location));

            CSharpCompilation compilation = CSharpCompilation.Create(
                assemblyName: "FloorplanRichExampleGenTest_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
                syntaxTrees: [CSharpSyntaxTree.ParseText(csharpSource, path: "RichExamples.g.cs")],
                references: references,
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
                additionalTexts: [new MemoryAdditionalText("RichExamples.cs.v.md", specMarkdown)]);

            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updatedCompilation, out ImmutableArray<Diagnostic> genDiags);
            Assert.Empty(genDiags);

            using var peStream = new MemoryStream();
            EmitResult emit = updatedCompilation.Emit(peStream);
            Assert.True(emit.Success, string.Join("; ", emit.Diagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture))));

            peStream.Position = 0;
            var loadContext = new CollectibleContext();
            try
            {
                Assembly assembly = loadContext.LoadFromStream(peStream);
                Type testClass = Assert.Single(assembly.GetTypes(), static t => t.Name.EndsWith("ExampleTests", StringComparison.Ordinal));
                MethodInfo[] facts = testClass.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .Where(static m => m.GetCustomAttribute<FactAttribute>() is not null)
                    .ToArray();
                Assert.Equal(4, facts.Length);

                object instance = Activator.CreateInstance(testClass)!;
                foreach (MethodInfo fact in facts)
                {
                    fact.Invoke(instance, null);
                }
            }
            finally
            {
                loadContext.Unload();
            }

            // 3. Error handling & enum qualifier validation (never crashes CLI; reports 'examples' issues)
            File.WriteAllText(Path.Combine(tempDir, "RichExamples.cs.v.md"), """
                # Demo/RichExamples

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `CheckEnum(mode: Kind, x: int) -> int`

                | mode | x | returns |
                | --- | --- | --- |
                | WrongEnum.Alpha | 1 | 1 |
                | Alpha, Beta | 1 | 1 |
                | Alpha | not_an_int | 1 |
                | Beta | 0 | 1 |
                """);

            File.WriteAllText(Path.Combine(tempDir, "RichExamples.g.cs"), """
                using System;
                using Floorplan;

                namespace Demo;

                public enum Kind { Alpha, Beta }

                [FloorplanSpec("RichExamples.cs.v.md")]
                public static class RichExamples
                {
                    public static int CheckEnum(Kind mode, int x)
                    {
                        if (mode == Kind.Beta && x == 0)
                        {
                            throw new InvalidOperationException("boom");
                        }

                        return x;
                    }
                }
                """);

            VerifyReport errorReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.False(errorReport.Passed);
            Assert.Equal(4, errorReport.Issues.Count(static i => i.Stage == "examples"));
            Assert.Contains(errorReport.Issues, static i => i.Message.Contains("WrongEnum", StringComparison.Ordinal));
            Assert.Contains(errorReport.Issues, static i => i.Message.Contains("composite enum", StringComparison.Ordinal));
            Assert.Contains(errorReport.Issues, static i => i.Message.Contains("InvalidOperationException", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ExampleValueAndStructParser_CoversEdgeCasesAndErrorPaths()
    {
        var constants = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HEX_INT"] = "0x10",
            ["HEX_LONG"] = "0x20",
        };

        // Scalar edge cases: char, escapes, hex int/long, enum qualifiers, unsupported type
        Assert.Equal('Z', ExampleValueParser.ParseValue("Z", typeof(char), constants));
        Assert.Equal('\'', ExampleValueParser.ParseValue("'\\''", typeof(char), constants));
        Assert.Equal('\r', ExampleValueParser.ParseValue("'\\r'", typeof(char), constants));
        Assert.Equal('\0', ExampleValueParser.ParseValue("'\\0'", typeof(char), constants));
        Assert.Equal("\r\0'", ExampleValueParser.ParseValue("\"\\r\\0\\'\"", typeof(string), constants));
        Assert.Equal(16, ExampleValueParser.ParseValue("HEX_INT", typeof(int), constants));
        Assert.Equal(32L, ExampleValueParser.ParseValue("HEX_LONG", typeof(long), constants));
        Assert.Equal(ParserTestEnum.One, ExampleValueParser.ParseValue("ParserTestEnum.One", typeof(ParserTestEnum), constants));

        Assert.Throws<FormatException>(() => ExampleValueParser.ParseValue("'''", typeof(char), constants));
        Assert.Throws<FormatException>(() => ExampleValueParser.ParseValue("'ab'", typeof(char), constants));
        Assert.Throws<FormatException>(() => ExampleValueParser.ParseValue("\"unterminated", typeof(string), constants));
        Assert.Throws<FormatException>(() => ExampleValueParser.ParseValue("\"bad\\\"", typeof(string), constants));
        Assert.Throws<FormatException>(() => ExampleValueParser.ParseValue("\"\\q\"", typeof(string), constants));
        Assert.Throws<FormatException>(() => ExampleValueParser.ParseValue("\"\\u12\"", typeof(string), constants));
        Assert.Throws<FormatException>(() => ExampleValueParser.ParseValue(".One", typeof(ParserTestEnum), constants));
        Assert.Throws<NotSupportedException>(() => ExampleValueParser.ParseValue("x", typeof(object), constants));

        // Struct edge cases: positional overloads, nested braces, single-quoted chars, writable fields, error paths
        object nested = ExampleStructParser.ParseStructValue(
            "NestedPair { Left: CharPair('\\'', ','), Right: FieldPair { Label: \"a:b\", Value: 7 } }",
            typeof(NestedPair),
            constants);
        var typedNested = Assert.IsType<NestedPair>(nested);
        Assert.Equal('\'', typedNested.Left.First);
        Assert.Equal(',', typedNested.Left.Second);
        Assert.Equal("a:b", typedNested.Right.Label);
        Assert.Equal(7, typedNested.Right.Value);

        // Multi-overload positional struct picks the matching 2-arg overload
        object overloaded = ExampleStructParser.ParseStructValue("OverloadedPair(42, \"hi\")", typeof(OverloadedPair), constants);
        var typedOverloaded = Assert.IsType<OverloadedPair>(overloaded);
        Assert.Equal(42, typedOverloaded.A);
        Assert.Equal("hi", typedOverloaded.B);

        // Named ctor error fallback + malformed/duplicate/unknown struct literals
        Assert.Throws<FormatException>(() => ExampleStructParser.ParseStructValue("\"quoted(1)\"", typeof(CharPair), constants));
        Assert.Throws<FormatException>(() => ExampleStructParser.ParseStructValue("CharPair(1)", typeof(CharPair), constants));
        Assert.Throws<FormatException>(() => ExampleStructParser.ParseStructValue("CharPair('ab', 'c')", typeof(CharPair), constants));
        Assert.Throws<FormatException>(() => ExampleStructParser.ParseStructValue("CharPair { BadEntry }", typeof(CharPair), constants));
        Assert.Throws<FormatException>(() => ExampleStructParser.ParseStructValue("CharPair { First: 'a', First: 'b' }", typeof(CharPair), constants));
        Assert.Throws<FormatException>(() => ExampleStructParser.ParseStructValue("CharPair { First: 'ab', Second: 'b' }", typeof(CharPair), constants));
        Assert.Throws<FormatException>(() => ExampleStructParser.ParseStructValue("FieldPair { Missing: 1 }", typeof(FieldPair), constants));
    }

    private enum ParserTestEnum { One, Two }

    private readonly record struct CharPair(char First, char Second);

    private struct FieldPair
    {
        public string? Label;
        public int Value;

        public FieldPair()
        {
            Label = null;
            Value = 0;
        }
    }

    private readonly record struct NestedPair(CharPair Left, FieldPair Right);

    private readonly struct OverloadedPair
    {
        public OverloadedPair(int a, int b)
        {
            A = a;
            B = b.ToString(CultureInfo.InvariantCulture);
        }

        public OverloadedPair(int a, string b)
        {
            A = a;
            B = b;
        }

        public int A { get; }
        public string B { get; }
    }

    private sealed class CollectibleContext() : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }

    private sealed class MemoryAdditionalText(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }
}
