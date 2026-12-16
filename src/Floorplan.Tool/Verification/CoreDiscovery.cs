using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// A discovered <c>[FloorplanCore]</c> class bound to its governing <c>*.cs.v.md</c> file name.
/// </summary>
internal sealed record CoreBinding(INamedTypeSymbol Type, SemanticModel Model, ClassDeclarationSyntax Syntax);

/// <summary>
/// Discovers <c>[FloorplanCore]</c> classes inside a Roslyn compilation and binds them to spec filenames.
/// </summary>
internal static class CoreDiscovery
{
    private const string CoreAttributeName = "Floorplan.FloorplanCoreAttribute";

    public static Dictionary<string, CoreBinding> DiscoverFloorplanCores(CSharpCompilation compilation)
    {
        var map = new Dictionary<string, CoreBinding>(StringComparer.OrdinalIgnoreCase);
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (ClassDeclarationSyntax classDecl in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(classDecl) is not INamedTypeSymbol symbol)
                {
                    continue;
                }

                string? specPath = GetCoreSpecPath(symbol);
                if (specPath is not null)
                {
                    map[Path.GetFileName(specPath)] = new CoreBinding(symbol, model, classDecl);
                }
            }
        }

        return map;
    }

    private static string? GetCoreSpecPath(INamedTypeSymbol symbol)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ToDisplayString(), CoreAttributeName, StringComparison.Ordinal)
                && attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is string specPath
                && !string.IsNullOrWhiteSpace(specPath))
            {
                return specPath;
            }
        }

        return null;
    }
}
