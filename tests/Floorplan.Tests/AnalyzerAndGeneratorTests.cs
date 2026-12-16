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
    public async Task CapabilityAnalyzer_FlagsAmbientClockEscapeInsideGeneratedCoreFile()
    {
        const string source = """
            using System;
            using Floorplan;

            namespace Sample;

            [FloorplanCore("RefundRules.cs.md")]
            public static class RefundRules
            {
                public static DateTime GetBadTimestamp() => DateTime.UtcNow;
            }
            """;

        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, path: "RefundRules.g.cs");
        CSharpCompilation compilation = CreateCompilation(tree);

        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new FloorplanCapabilityAnalyzer()));

        ImmutableArray<Diagnostic> diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync();

        Diagnostic escape = Assert.Single(diagnostics, static d => d.Id == "FP0002");
        Assert.Contains("System.DateTime.UtcNow", escape.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CapabilityAnalyzer_AllowsPureArithmeticInsideCoreFile()
    {
        const string source = """
            using Floorplan;

            namespace Sample;

            [FloorplanCore]
            public static class RefundRules
            {
                public static bool CanRefund(long amount, long remaining) => amount > 0 && amount <= remaining;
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
            # Orders/RefundRules

            ## Permissions
            - Only: `pure`
            """;

        CSharpCompilation compilation = CreateCompilation(CSharpSyntaxTree.ParseText("namespace Sample;"));
        AdditionalText specFile = new InMemoryAdditionalText("RefundRules.cs.md", specText);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(new FloorplanSpecGenerator())
            .AddAdditionalTexts(ImmutableArray.Create(specFile));

        GeneratorDriverRunResult result = driver.RunGenerators(compilation).GetRunResult();

        Assert.Empty(result.Diagnostics);
        GeneratedSourceResult generated = Assert.Single(result.Results.SelectMany(static r => r.GeneratedSources));
        Assert.EndsWith(".g.cs", generated.HintName, StringComparison.Ordinal);
        Assert.Contains("Orders/RefundRules", generated.SourceText.ToString(), StringComparison.Ordinal);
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
