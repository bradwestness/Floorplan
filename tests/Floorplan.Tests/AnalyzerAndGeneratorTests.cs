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

            [FloorplanCore("RefundRules.cs.v.md")]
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

            [FloorplanCore]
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

    private static CSharpCompilation CreateCompilation(SyntaxTree tree)
    {
        MetadataReference[] references =
        [
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Console).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(FloorplanCoreAttribute).Assembly.Location),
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
