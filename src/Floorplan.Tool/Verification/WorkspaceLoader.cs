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
        List<VerifyIssue>? issues = null,
        string? assemblyName = null,
        IReadOnlyList<MetadataReference>? additionalReferences = null,
        string? projectDirectory = null)
    {
        var trees = new List<SyntaxTree>(sourceFiles.Count + 1)
        {
            CSharpSyntaxTree.ParseText(ImplicitGlobalUsings, path: "__FloorplanGlobalUsings.g.cs"),
        };
        foreach (string file in sourceFiles)
        {
            trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file));
        }

        string effectiveAssemblyName = string.IsNullOrWhiteSpace(assemblyName)
            ? "FloorplanVerifiedCore"
            : assemblyName;
        var excludedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (RuntimeMarkerInspector.DefinesNamespaceType(trees, "Floorplan", "FloorplanSpecAttribute"))
        {
            excludedNames.Add("Floorplan");
        }

        if (RuntimeMarkerInspector.DefinesNamespaceType(trees, "Floorplan.Analyzers", "FloorplanBoundaryAnalyzer"))
        {
            excludedNames.Add("Floorplan.Analyzers");
        }

        if (RuntimeMarkerInspector.DefinesNamespaceType(trees, "Floorplan.Tool", "CliRoutingRules"))
        {
            excludedNames.Add("Floorplan.Tool");
        }

        if (!RuntimeMarkerInspector.IsProtectedTpaAssemblyName(effectiveAssemblyName))
        {
            excludedNames.Add(effectiveAssemblyName);
        }

        if (additionalReferences is { Count: > 0 })
        {
            foreach (MetadataReference extra in additionalReferences)
            {
                if (extra is CompilationReference compRef
                    && !string.IsNullOrWhiteSpace(compRef.Compilation.AssemblyName)
                    && !RuntimeMarkerInspector.IsProtectedTpaAssemblyName(compRef.Compilation.AssemblyName))
                {
                    excludedNames.Add(compRef.Compilation.AssemblyName);
                }
            }
        }

        List<MetadataReference> references = BuildMetadataReferences(excludedNames);
        if (additionalReferences is { Count: > 0 })
        {
            references.AddRange(additionalReferences);
        }

        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName: effectiveAssemblyName,
            syntaxTrees: trees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        if (specFiles is { Count: > 0 })
        {
            return WorkspaceGuardGenerator.AddGeneratedGuards(compilation, specFiles, issues, projectDirectory);
        }

        return compilation;
    }

    private static List<MetadataReference> BuildMetadataReferences(HashSet<string> excludedNames)
    {
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = new List<MetadataReference>();

        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (string path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                TryAddReference(path, excludedNames, seenPaths, references);
            }
        }

        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
            {
                TryAddReference(assembly.Location, excludedNames, seenPaths, references);
            }
        }

        return references;
    }

    private static void TryAddReference(
        string path,
        HashSet<string> excludedNames,
        HashSet<string> seenPaths,
        List<MetadataReference> references)
    {
        string fileName = Path.GetFileNameWithoutExtension(path);
        if (excludedNames.Contains(fileName))
        {
            return;
        }

        if (File.Exists(path) && seenPaths.Add(path))
        {
            references.Add(MetadataReference.CreateFromFile(path));
        }
    }
}

/// <summary>
/// Inspects syntax trees for Floorplan runtime marker types and guards protected BCL/host TPA names.
/// </summary>
internal static class RuntimeMarkerInspector
{
    public static bool DefinesNamespaceType(List<SyntaxTree> trees, string expectedNamespace, string className)
    {
        foreach (SyntaxTree tree in trees)
        {
            foreach (ClassDeclarationSyntax cls in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (!string.Equals(cls.Identifier.Text, className, StringComparison.Ordinal))
                {
                    continue;
                }

                string? declaredNs = GetEnclosingNamespace(cls);
                if (string.Equals(declaredNs, expectedNamespace, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool IsProtectedTpaAssemblyName(string assemblyName)
    {
        string normalized = assemblyName.ToLowerInvariant();
        return ProjectGraphRules.IsHostProvidedAssembly(normalized)
            || string.Equals(normalized, "system", StringComparison.Ordinal)
            || normalized.StartsWith("system.", StringComparison.Ordinal)
            || string.Equals(normalized, "microsoft", StringComparison.Ordinal)
            || normalized.StartsWith("microsoft.", StringComparison.Ordinal)
            || string.Equals(normalized, "netstandard", StringComparison.Ordinal)
            || string.Equals(normalized, "mscorlib", StringComparison.Ordinal);
    }

    private static string? GetEnclosingNamespace(SyntaxNode node)
    {
        var parts = new Stack<string>();
        for (SyntaxNode? current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is BaseNamespaceDeclarationSyntax nsDecl)
            {
                parts.Push(nsDecl.Name.ToString());
            }
        }

        return parts.Count == 0 ? null : string.Join(".", parts);
    }
}
