using System.Collections.Immutable;
using System.Globalization;
using Floorplan.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tests;

public sealed class AnalyzerAndGeneratorTests
{
    [Fact]
    public async Task CapabilityAnalyzer_FlagsAmbientClockAndInvocationEscapesInsideGeneratedCoreFile()
    {
        const string source = """
            using System;
            using Floorplan;

            namespace Sample;

            [FloorplanSpec("RefundRules.cs.v.md")]
            public static class RefundRules
            {
                public static DateTime GetBadTimestamp() => DateTime.UtcNow;

                public static class Nested
                {
                    public static Guid GetBadId()
                    {
                        Console.WriteLine("escape");
                        return Guid.NewGuid();
                    }
                }
            }
            """;

        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, path: "RefundRules.g.cs");
        CSharpCompilation compilation = CreateCompilation(tree);

        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new FloorplanCapabilityAnalyzer()));

        ImmutableArray<Diagnostic> diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();

        Assert.Equal(3, diagnostics.Length);
        Assert.Contains(diagnostics, static d => d.Id == "FP0002" && d.GetMessage(CultureInfo.InvariantCulture).Contains("System.DateTime.UtcNow", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.Id == "FP0002" && d.GetMessage(CultureInfo.InvariantCulture).Contains("System.Console.WriteLine", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.Id == "FP0002" && d.GetMessage(CultureInfo.InvariantCulture).Contains("System.Guid.NewGuid", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CapabilityAnalyzer_IgnoresPureCoreAndUnmarkedClasses()
    {
        const string source = """
            using System;
            using Floorplan;

            namespace Sample;

            [FloorplanSpec]
            public static class RefundRules
            {
                public static bool CanRefund(long amount, long remaining) => amount > 0 && amount <= remaining;
            }

            public static class RegularShell
            {
                public static DateTime Now()
                {
                    Console.WriteLine("allowed outside FloorplanCore");
                    return DateTime.UtcNow;
                }
            }
            """;

        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, path: "RefundRules.g.cs");
        CSharpCompilation compilation = CreateCompilation(tree);

        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new FloorplanCapabilityAnalyzer()));

        ImmutableArray<Diagnostic> diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void SpecGenerator_EmitsGeneratedCsMetadataForCsMdAdditionalFile()
    {
        const string specText = """
            # 123/RefundRules

            ## Permissions
            - Only: `pure`
            """;

        CSharpCompilation compilation = CreateCompilation(CSharpSyntaxTree.ParseText("namespace Sample;"));
        AdditionalText specFile = new InMemoryAdditionalText("RefundRules.cs.v.md", specText);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new FloorplanSpecGenerator())
            .AddAdditionalTexts(ImmutableArray.Create(specFile));

        GeneratorDriverRunResult result = driver.RunGenerators(compilation).GetRunResult();

        Assert.Empty(result.Diagnostics);
        GeneratedSourceResult generated = Assert.Single(result.Results.SelectMany(static r => r.GeneratedSources));
        Assert.EndsWith(".g.cs", generated.HintName, StringComparison.Ordinal);
        Assert.Contains("_123RefundRulesSpecMetadata", generated.SourceText.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void SpecGenerator_ReportsFP0001ForEmptyAndUntitledSpecs()
    {
        CSharpCompilation compilation = CreateCompilation(CSharpSyntaxTree.ParseText("namespace Sample;"));
        AdditionalText emptySpec = new InMemoryAdditionalText("Empty.cs.v.md", "   ");
        AdditionalText untitledSpec = new InMemoryAdditionalText("Untitled.cs.v.md", "## Permissions\n- Only: `pure`");

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new FloorplanSpecGenerator())
            .AddAdditionalTexts(ImmutableArray.Create(emptySpec, untitledSpec));

        GeneratorDriverRunResult result = driver.RunGenerators(compilation).GetRunResult();

        Assert.Equal(2, result.Diagnostics.Length);
        Assert.All(result.Diagnostics, static d => Assert.Equal("FP0001", d.Id));
    }

    [Fact]
    public void SpecGenerator_ValidatesSimulateHeadingsAndReportsFP0001ForInvalidBounds()
    {
        CSharpCompilation compilation = CreateCompilation(CSharpSyntaxTree.ParseText("namespace Sample;"));
        AdditionalText validSpec = new InMemoryAdditionalText(
            "ValidSim.cs.v.md",
            """
            # Demo/ValidSim

            ## Permissions
            - Only: `rng`

            ## Behavior

            ### `Run() -> int`

            #### Simulate (10 seeds, seed_start: 100)
            - `Run() >= 0`
            """);
        AdditionalText invalidZeroSeeds = new InMemoryAdditionalText(
            "ZeroSim.cs.v.md",
            """
            # Demo/ZeroSim

            ## Behavior

            ### `Run() -> int`

            #### Simulate (0 seeds)
            - `Run() >= 0`
            """);
        AdditionalText invalidOverflowSeeds = new InMemoryAdditionalText(
            "OverflowSim.cs.v.md",
            """
            # Demo/OverflowSim

            ## Behavior

            ### `Run() -> int`

            #### Simulate (5 seeds, seed_start: 9223372036854775807)
            - `Run() >= 0`
            """);
        AdditionalText invalidNoParens = new InMemoryAdditionalText(
            "NoParensSim.cs.v.md",
            """
            # Demo/NoParensSim

            ## Behavior

            ### `Run() -> int`

            #### Simulate
            - `Run() >= 0`
            """);
        AdditionalText invalidUnknownOption = new InMemoryAdditionalText(
            "UnknownOptSim.cs.v.md",
            """
            # Demo/UnknownOptSim

            ## Behavior

            ### `Run() -> int`

            #### Simulate (5 seeds, foo: 1)
            - `Run() >= 0`
            """);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new FloorplanSpecGenerator())
            .AddAdditionalTexts(ImmutableArray.Create(
                validSpec,
                invalidZeroSeeds,
                invalidOverflowSeeds,
                invalidNoParens,
                invalidUnknownOption));

        GeneratorDriverRunResult result = driver.RunGenerators(compilation).GetRunResult();

        Assert.Equal(4, result.Diagnostics.Length);
        Assert.All(result.Diagnostics, static d => Assert.Equal("FP0001", d.Id));
        Assert.Contains(
            result.Results.SelectMany(static r => r.GeneratedSources),
            static g => g.SourceText.ToString().Contains("DemoValidSimSpecMetadata", StringComparison.Ordinal));
    }

    private static CSharpCompilation CreateCompilation(SyntaxTree tree)
    {
        MetadataReference[] references =
        [
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Console).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(FloorplanSpecAttribute).Assembly.Location),
        ];

        string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        string systemRuntime = Path.Combine(runtimeDir, "System.Runtime.dll");
        if (File.Exists(systemRuntime))
        {
            references = [.. references, MetadataReference.CreateFromFile(systemRuntime)];
        }

        return CSharpCompilation.Create(
            assemblyName: "FloorplanTestAssembly",
            syntaxTrees: [tree],
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private sealed class InMemoryAdditionalText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default)
        {
            return SourceText.From(text);
        }
    }
}
