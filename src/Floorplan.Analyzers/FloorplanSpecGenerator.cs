using System.Collections.Immutable;
using System.Text;
using Floorplan.Analyzers.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Analyzers;

/// <summary>
/// Incremental source generator that discovers <c>*.cs.v.md</c> specifications from <c>AdditionalFiles</c>
/// and emits deterministic spec metadata (<c>*.Floorplan.g.cs</c>), boundary precondition guards
/// (<c>*.Guards.g.cs</c>) from <c>- Given</c> clauses, and xUnit <c>[Fact]</c> example tests
/// (<c>*.Examples.g.cs</c>) when xUnit is referenced.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class FloorplanSpecGenerator : IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValueProvider<ImmutableArray<SpecParseResult>> parsedSpecs = context.AdditionalTextsProvider
            .Where(static file => file.Path.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase))
            .Select(static (file, cancellationToken) => SpecMarkdownParser.Parse(
                file.Path,
                file.GetText(cancellationToken)?.ToString()))
            .Collect();

        IncrementalValueProvider<GeneratorOptions> options = context.AnalyzerConfigOptionsProvider
            .Select(static (provider, _) => ReadOptions(provider));

        IncrementalValueProvider<((ImmutableArray<SpecParseResult> Specs, GeneratorOptions Options) Left, Compilation Compilation)> combined =
            parsedSpecs.Combine(options).Combine(context.CompilationProvider);

        context.RegisterSourceOutput(combined, static (productionContext, input) =>
        {
            EmitAll(productionContext, input.Compilation, input.Left.Specs, input.Left.Options);
        });
    }

    private static GeneratorOptions ReadOptions(AnalyzerConfigOptionsProvider provider)
    {
        bool generateGuards = !IsDisabled(provider.GlobalOptions, "build_property.FloorplanGenerateGuards");
        bool generateTests = !IsDisabled(provider.GlobalOptions, "build_property.FloorplanGenerateTests");
        return new GeneratorOptions(generateGuards, generateTests);
    }

    private static bool IsDisabled(AnalyzerConfigOptions options, string key)
    {
        return options.TryGetValue(key, out string? value)
            && string.Equals(value?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
    }

    private static void EmitAll(
        SourceProductionContext context,
        Compilation compilation,
        ImmutableArray<SpecParseResult> parsedSpecs,
        GeneratorOptions options)
    {
        if (parsedSpecs.IsDefaultOrEmpty)
        {
            return;
        }

        context.CancellationToken.ThrowIfCancellationRequested();
        bool emitTests = options.GenerateTests && ExampleTestEmitter.IsXunitAvailable(compilation);
        List<ResolvedCoreBinding> cores = CoreBindingResolver.DiscoverCores(
            compilation,
            includeReferencedAssemblies: emitTests,
            context.CancellationToken);

        List<SpecParseResult> ordered = DeduplicateAndSort(parsedSpecs);

        var usedHintNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedMetadataClasses = new HashSet<string>(StringComparer.Ordinal);
        var usedTestClasses = new HashSet<string>(StringComparer.Ordinal);
        var emittedGuardTypes = new HashSet<string>(StringComparer.Ordinal);

        foreach (SpecParseResult parsed in ordered)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            foreach (string parseError in parsed.Errors)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.InvalidSpec,
                    Location.None,
                    Path.GetFileName(parsed.FilePath),
                    parseError));
            }

            if (parsed.Document is null)
            {
                continue;
            }

            ResolvedCoreBinding? binding = CoreBindingResolver.MatchSpec(parsed.FilePath, cores);

            if (binding is null || binding.IsInCurrentAssembly)
            {
                EmitSpecMetadata(context, parsed.FilePath, parsed.Document.Name, usedMetadataClasses, usedHintNames);
            }

            if (binding is null)
            {
                continue;
            }

            if (options.GenerateGuards && binding.IsInCurrentAssembly)
            {
                string typeKey = binding.TypeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (emittedGuardTypes.Add(typeKey))
                {
                    GuardCodeEmitter.EmitGuards(context, compilation, parsed.Document, parsed.FilePath, binding, usedHintNames);
                }
            }

            if (emitTests)
            {
                ExampleTestEmitter.EmitTests(
                    context,
                    compilation,
                    parsed.Document,
                    parsed.FilePath,
                    binding,
                    usedTestClasses,
                    usedHintNames);
            }
        }
    }

    private static List<SpecParseResult> DeduplicateAndSort(ImmutableArray<SpecParseResult> parsedSpecs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<SpecParseResult>(parsedSpecs.Length);

        foreach (SpecParseResult item in parsedSpecs)
        {
            string normalized = CoreBindingResolver.NormalizePath(item.FilePath);
            if (seen.Add(normalized))
            {
                ordered.Add(item);
            }
        }

        ordered.Sort(static (a, b) => string.CompareOrdinal(
            CoreBindingResolver.NormalizePath(a.FilePath),
            CoreBindingResolver.NormalizePath(b.FilePath)));
        return ordered;
    }

    private static void EmitSpecMetadata(
        SourceProductionContext context,
        string filePath,
        string specName,
        HashSet<string> usedMetadataClasses,
        HashSet<string> usedHintNames)
    {
        string baseId = IdentifierHelper.SanitizeIdentifier(specName);
        string identifier = IdentifierHelper.AllocateUniqueName(baseId, usedMetadataClasses);
        string hintName = IdentifierHelper.AllocateUniqueHintName(identifier, ".Floorplan.g.cs", usedHintNames);

        string escapedTitle = IdentifierHelper.EscapeStringLiteral(specName);
        string escapedFileName = IdentifierHelper.EscapeStringLiteral(Path.GetFileName(filePath));

        var source = new StringBuilder();
        source.AppendLine("// <auto-generated/>");
        source.AppendLine("#nullable enable");
        source.AppendLine();
        source.AppendLine("namespace Floorplan.Generated;");
        source.AppendLine();
        source.Append("internal static class ").Append(identifier).AppendLine("SpecMetadata");
        source.AppendLine("{");
        source.Append("    public const string SpecName = \"").Append(escapedTitle).AppendLine("\";");
        source.Append("    public const string SourceFile = \"").Append(escapedFileName).AppendLine("\";");
        source.AppendLine("}");

        context.AddSource(hintName, SourceText.From(source.ToString(), Encoding.UTF8));
    }

    private readonly struct GeneratorOptions : IEquatable<GeneratorOptions>
    {
        public GeneratorOptions(bool generateGuards, bool generateTests)
        {
            GenerateGuards = generateGuards;
            GenerateTests = generateTests;
        }

        public bool GenerateGuards { get; }

        public bool GenerateTests { get; }

        public bool Equals(GeneratorOptions other)
        {
            return GenerateGuards == other.GenerateGuards && GenerateTests == other.GenerateTests;
        }

        public override bool Equals(object? obj) => obj is GeneratorOptions other && Equals(other);

        public override int GetHashCode() => (GenerateGuards ? 1 : 0) | (GenerateTests ? 2 : 0);
    }
}
