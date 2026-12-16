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
    private const string ShellAttributeName = "Floorplan.FloorplanShellAttribute";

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

                string? specPath = GetSpecPathAttribute(symbol, CoreAttributeName);
                if (specPath is not null)
                {
                    map[ExtractNormalizedFileName(specPath)] = new CoreBinding(symbol, model, classDecl);
                }
            }
        }

        return map;
    }

    public static Dictionary<string, List<INamedTypeSymbol>> DiscoverFloorplanShells(CSharpCompilation compilation)
    {
        var map = new Dictionary<string, List<INamedTypeSymbol>>(StringComparer.OrdinalIgnoreCase);
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (TypeDeclarationSyntax typeDecl in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (typeDecl is not (ClassDeclarationSyntax or RecordDeclarationSyntax)
                    || model.GetDeclaredSymbol(typeDecl) is not INamedTypeSymbol symbol
                    || symbol.IsValueType)
                {
                    continue;
                }

                string? specPath = GetSpecPathAttribute(symbol, ShellAttributeName);
                if (specPath is not null)
                {
                    string key = ExtractNormalizedFileName(specPath);
                    if (!map.TryGetValue(key, out List<INamedTypeSymbol>? list))
                    {
                        list = [];
                        map[key] = list;
                    }

                    list.Add(symbol);
                }
            }
        }

        return map;
    }

    private static string ExtractNormalizedFileName(string specPath)
    {
        string normalized = specPath.Replace('\\', '/');
        int slash = normalized.LastIndexOf('/');
        return slash >= 0 ? normalized[(slash + 1)..] : normalized;
    }

    private static string? GetSpecPathAttribute(INamedTypeSymbol symbol, string attributeMetadataName)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ToDisplayString(), attributeMetadataName, StringComparison.Ordinal)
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
