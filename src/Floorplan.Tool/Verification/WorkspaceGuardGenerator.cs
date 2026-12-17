using System.Collections.Immutable;
using System.Text;
using Floorplan.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Runs <see cref="FloorplanSpecGenerator"/> in guard-only mode (<c>FloorplanGenerateTests=false</c>)
/// over successfully parsed <c>*.cs.v.md</c> specifications so capability-confined <c>[FloorplanSpec]</c> types referencing
/// generated <c>*Guards</c> classes compile cleanly during <c>dotnet fp verify</c>, while surfacing
/// any <c>FP0001</c> generator errors as verification issues.
/// </summary>
internal static class WorkspaceGuardGenerator
{
    public static ImmutableArray<AdditionalText> CreateAdditionalTexts(IReadOnlyList<string>? specFiles)
    {
        if (specFiles is null || specFiles.Count == 0)
        {
            return ImmutableArray<AdditionalText>.Empty;
        }

        ImmutableArray<AdditionalText>.Builder builder = ImmutableArray.CreateBuilder<AdditionalText>(specFiles.Count);
        foreach (string path in specFiles)
        {
            builder.Add(new FileAdditionalText(path));
        }

        return builder.ToImmutable();
    }

    public static CSharpCompilation AddGeneratedGuards(
        CSharpCompilation compilation,
        IReadOnlyList<string> specFiles,
        List<VerifyIssue>? issues = null,
        string? projectDirectory = null)
    {
        ImmutableArray<AdditionalText> additionalTexts = CreateAdditionalTexts(specFiles);

        var parseOptions = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
        AnalyzerConfigOptionsProvider optionsProvider = string.IsNullOrWhiteSpace(projectDirectory)
            ? GuardOnlyOptionsProvider.Instance
            : new GuardOnlyOptionsProvider(projectDirectory);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: additionalTexts,
            parseOptions: parseOptions,
            optionsProvider: optionsProvider);

        driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out ImmutableArray<Diagnostic> generatorDiagnostics);

        if (issues is not null)
        {
            foreach (Diagnostic diagnostic in generatorDiagnostics)
            {
                if (diagnostic.Severity == DiagnosticSeverity.Error)
                {
                    string filePath = diagnostic.Location.GetLineSpan().Path;
                    string file = string.IsNullOrEmpty(filePath) ? "<generator>" : Path.GetFileName(filePath);
                    issues.Add(new VerifyIssue(
                        "generator",
                        file,
                        diagnostic.Id,
                        diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)));
                }
            }
        }

        return (CSharpCompilation)updated;
    }

    private sealed class FileAdditionalText(string path) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default)
        {
            return SourceText.From(File.ReadAllText(Path, Encoding.UTF8), Encoding.UTF8);
        }
    }

    private sealed class GuardOnlyOptionsProvider(string? projectDirectory = null) : AnalyzerConfigOptionsProvider
    {
        public static readonly GuardOnlyOptionsProvider Instance = new();

        public override AnalyzerConfigOptions GlobalOptions { get; } = new GuardOnlyOptions(projectDirectory);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => EmptyOptions.Instance;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => EmptyOptions.Instance;

        private sealed class GuardOnlyOptions(string? projectDirectory) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, out string value)
            {
                if (string.Equals(key, "build_property.FloorplanGenerateTests", StringComparison.OrdinalIgnoreCase))
                {
                    value = "false";
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(projectDirectory)
                    && string.Equals(key, "build_property.projectdir", StringComparison.OrdinalIgnoreCase))
                {
                    value = projectDirectory;
                    return true;
                }

                value = string.Empty;
                return false;
            }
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
