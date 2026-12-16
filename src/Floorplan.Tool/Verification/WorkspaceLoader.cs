using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// A discovered <c>[FloorplanCore]</c> class bound to its governing <c>*.cs.md</c> file name.
/// </summary>
internal sealed record CoreBinding(INamedTypeSymbol Type, SemanticModel Model, ClassDeclarationSyntax Syntax);

/// <summary>
/// Builds an in-memory Roslyn compilation for C# files and discovers <c>[FloorplanCore]</c> bindings.
/// </summary>
internal static class WorkspaceLoader
{
    private const string CoreAttributeName = "Floorplan.FloorplanCoreAttribute";

    private const string ImplicitGlobalUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    public static CSharpCompilation BuildCompilation(List<string> sourceFiles)
    {
        var trees = new List<SyntaxTree>(sourceFiles.Count + 1)
        {
            CSharpSyntaxTree.ParseText(ImplicitGlobalUsings, path: "__FloorplanGlobalUsings.g.cs"),
        };
        foreach (string file in sourceFiles)
        {
            trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file));
        }

        bool definesCoreAttribute = DefinesCoreAttribute(trees);
        List<MetadataReference> references = BuildMetadataReferences(definesCoreAttribute);

        return CSharpCompilation.Create(
            assemblyName: "FloorplanVerifiedCore",
            syntaxTrees: trees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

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

    private static bool DefinesCoreAttribute(List<SyntaxTree> trees)
    {
        foreach (SyntaxTree tree in trees)
        {
            foreach (ClassDeclarationSyntax cls in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (string.Equals(cls.Identifier.Text, "FloorplanCoreAttribute", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static List<MetadataReference> BuildMetadataReferences(bool definesCoreAttribute)
    {
        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Console).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
        };

        if (!definesCoreAttribute)
        {
            references.Add(MetadataReference.CreateFromFile(typeof(FloorplanCoreAttribute).Assembly.Location));
        }

        string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location) ?? string.Empty;
        string[] extraBcl =
        [
            "System.Runtime.dll",
            "System.Collections.dll",
            "System.Collections.Concurrent.dll",
            "System.Diagnostics.Process.dll",
            "System.ComponentModel.Primitives.dll",
            "System.Security.Cryptography.dll",
            "System.Text.RegularExpressions.dll",
            "System.Linq.dll",
        ];

        foreach (string dll in extraBcl)
        {
            string path = Path.Combine(runtimeDir, dll);
            if (File.Exists(path))
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
        }

        return references;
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
