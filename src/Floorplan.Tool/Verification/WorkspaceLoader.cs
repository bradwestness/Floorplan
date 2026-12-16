using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Builds an in-memory Roslyn compilation for C# files discovered under a target directory.
/// </summary>
internal static class WorkspaceLoader
{
    private const string ImplicitGlobalUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    public static CSharpCompilation BuildCompilation(
        List<string> sourceFiles,
        IReadOnlyList<string>? specFiles = null,
        List<VerifyIssue>? issues = null)
    {
        var trees = new List<SyntaxTree>(sourceFiles.Count + 1)
        {
            CSharpSyntaxTree.ParseText(ImplicitGlobalUsings, path: "__FloorplanGlobalUsings.g.cs"),
        };
        foreach (string file in sourceFiles)
        {
            trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file));
        }

        bool definesCoreAttribute = DefinesClass(trees, "FloorplanCoreAttribute");
        bool definesToolProgram = DefinesClass(trees, "CliRoutingRules");
        List<MetadataReference> references = BuildMetadataReferences(definesCoreAttribute, definesToolProgram);

        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName: "FloorplanVerifiedCore",
            syntaxTrees: trees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        if (specFiles is { Count: > 0 })
        {
            return WorkspaceGuardGenerator.AddGeneratedGuards(compilation, specFiles, issues);
        }

        return compilation;
    }

    private static bool DefinesClass(List<SyntaxTree> trees, string className)
    {
        foreach (SyntaxTree tree in trees)
        {
            foreach (ClassDeclarationSyntax cls in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (string.Equals(cls.Identifier.Text, className, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static List<MetadataReference> BuildMetadataReferences(bool definesCoreAttribute, bool definesToolProgram)
    {
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = new List<MetadataReference>();

        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (string path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                TryAddReference(path, definesCoreAttribute, definesToolProgram, seenPaths, references);
            }
        }

        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
            {
                TryAddReference(assembly.Location, definesCoreAttribute, definesToolProgram, seenPaths, references);
            }
        }

        return references;
    }

    private static void TryAddReference(
        string path,
        bool definesCoreAttribute,
        bool definesToolProgram,
        HashSet<string> seenPaths,
        List<MetadataReference> references)
    {
        string fileName = Path.GetFileNameWithoutExtension(path);
        if (definesCoreAttribute && string.Equals(fileName, "Floorplan", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (definesToolProgram && string.Equals(fileName, "Floorplan.Tool", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (File.Exists(path) && seenPaths.Add(path))
        {
            references.Add(MetadataReference.CreateFromFile(path));
        }
    }
}
