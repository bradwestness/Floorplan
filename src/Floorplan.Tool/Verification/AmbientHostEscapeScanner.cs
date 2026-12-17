using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Scans a <c>[FloorplanSpec]</c> type and its transitive in-workspace callees (including
/// constructors, property accessors, method-group delegates, static initializers, nested
/// <c>[FloorplanSpec]</c> dependencies, and <see cref="CompilationReference"/> dependencies)
/// for unrewritten ambient host API escapes before in-process execution.
/// </summary>
internal static class AmbientHostEscapeScanner
{
    private const string SpecAttributeName = "Floorplan.FloorplanSpecAttribute";

    private static readonly HashSet<string> AmbientHostTypes = new(StringComparer.Ordinal)
    {
        "System.Console",
        "System.Environment",
        "System.Diagnostics.Process",
        "System.IO.File",
        "System.IO.Directory",
        "System.IO.FileInfo",
        "System.IO.DirectoryInfo",
        "System.IO.FileStream",
        "System.IO.StreamReader",
        "System.IO.StreamWriter",
        "System.IO.RandomAccess",
        "System.Net.Http.HttpClient",
        "System.Net.Http.SocketsHttpHandler",
        "System.Net.WebSockets.ClientWebSocket",
        "System.Net.Dns",
        "System.Net.Sockets.Socket",
        "System.Net.Sockets.TcpClient",
        "System.Net.Sockets.TcpListener",
        "System.Net.Sockets.UdpClient",
        "System.Random",
        "System.Security.Cryptography.RandomNumberGenerator",
    };

    private static readonly HashSet<string> AmbientHostMembers = new(StringComparer.Ordinal)
    {
        "System.DateTime.Now",
        "System.DateTime.UtcNow",
        "System.DateTime.Today",
        "System.DateTimeOffset.Now",
        "System.DateTimeOffset.UtcNow",
        "System.TimeProvider.System",
        "System.Diagnostics.Stopwatch.GetTimestamp",
        "System.Environment.TickCount",
        "System.Environment.TickCount64",
        "System.Guid.NewGuid",
        "System.Guid.CreateVersion7",
        "System.Random.Shared",
    };

    public static bool TryFindDirectAmbientHostEscape(
        CSharpCompilation compilation,
        INamedTypeSymbol targetType,
        out string? detail)
    {
        var visitedMembers = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var visitedTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        return TryScanTypeHierarchy(compilation, targetType, visitedMembers, visitedTypes, out detail);
    }

    private static bool TryScanTypeHierarchy(
        Compilation rootCompilation,
        INamedTypeSymbol type,
        HashSet<ISymbol> visitedMembers,
        HashSet<INamedTypeSymbol> visitedTypes,
        out string? detail)
    {
        for (INamedTypeSymbol? cur = type; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
        {
            if (!visitedTypes.Add(cur))
            {
                continue;
            }

            foreach (SyntaxReference syntaxRef in cur.DeclaringSyntaxReferences)
            {
                if (TryFindAmbientEscapeInNode(rootCompilation, syntaxRef.GetSyntax(), visitedMembers, visitedTypes, out detail))
                {
                    return true;
                }
            }

            foreach (IMethodSymbol ctor in cur.InstanceConstructors)
            {
                foreach (IParameterSymbol param in ctor.Parameters)
                {
                    if (param.Type is INamedTypeSymbol depType
                        && HasSpecAttribute(depType)
                        && TryScanTypeHierarchy(rootCompilation, depType, visitedMembers, visitedTypes, out detail))
                    {
                        return true;
                    }
                }
            }
        }

        detail = null;
        return false;
    }

    private static bool TryScanTypeStaticInitialization(
        Compilation rootCompilation,
        INamedTypeSymbol? type,
        HashSet<ISymbol> visitedMembers,
        HashSet<INamedTypeSymbol> visitedTypes,
        out string? detail)
    {
        if (type is null || type.DeclaringSyntaxReferences.Length == 0 || !visitedTypes.Add(type))
        {
            detail = null;
            return false;
        }

        foreach (ISymbol member in type.GetMembers())
        {
            if (member is IMethodSymbol { MethodKind: MethodKind.StaticConstructor } cctor
                && TryScanMethodSymbol(rootCompilation, cctor, visitedMembers, visitedTypes, out detail))
            {
                return true;
            }

            if (member is IFieldSymbol { IsStatic: true } field
                && visitedMembers.Add(field))
            {
                foreach (SyntaxReference syntaxRef in field.DeclaringSyntaxReferences)
                {
                    if (TryFindAmbientEscapeInNode(rootCompilation, syntaxRef.GetSyntax(), visitedMembers, visitedTypes, out detail))
                    {
                        return true;
                    }
                }
            }

            if (member is IPropertySymbol { IsStatic: true } prop
                && visitedMembers.Add(prop))
            {
                foreach (SyntaxReference syntaxRef in prop.DeclaringSyntaxReferences)
                {
                    if (TryFindAmbientEscapeInNode(rootCompilation, syntaxRef.GetSyntax(), visitedMembers, visitedTypes, out detail))
                    {
                        return true;
                    }
                }
            }
        }

        detail = null;
        return false;
    }

    private static bool TryScanMethodSymbol(
        Compilation rootCompilation,
        IMethodSymbol? method,
        HashSet<ISymbol> visitedMembers,
        HashSet<INamedTypeSymbol> visitedTypes,
        out string? detail)
    {
        if (method is null)
        {
            detail = null;
            return false;
        }

        IMethodSymbol original = method.OriginalDefinition;
        if (TryScanTypeStaticInitialization(rootCompilation, original.ContainingType, visitedMembers, visitedTypes, out detail))
        {
            return true;
        }

        if (original.DeclaringSyntaxReferences.Length == 0 || !visitedMembers.Add(original))
        {
            detail = null;
            return false;
        }

        foreach (SyntaxReference syntaxRef in original.DeclaringSyntaxReferences)
        {
            if (TryFindAmbientEscapeInNode(rootCompilation, syntaxRef.GetSyntax(), visitedMembers, visitedTypes, out detail))
            {
                return true;
            }
        }

        detail = null;
        return false;
    }

    private static bool TryFindAmbientEscapeInNode(
        Compilation rootCompilation,
        SyntaxNode declNode,
        HashSet<ISymbol> visitedMembers,
        HashSet<INamedTypeSymbol> visitedTypes,
        out string? detail)
    {
        Compilation? owner = ResolveCompilationForTree(rootCompilation, declNode.SyntaxTree);
        if (owner is null)
        {
            detail = null;
            return false;
        }

        SemanticModel model = owner.GetSemanticModel(declNode.SyntaxTree);
        foreach (SyntaxNode node in declNode.DescendantNodes())
        {
            IOperation? op = model.GetOperation(node);
            if (op is null)
            {
                continue;
            }

            string? escaped = GetDirectEscape(op);
            if (escaped is not null)
            {
                detail = escaped;
                return true;
            }

            if (TryRecurseIntoOperation(rootCompilation, op, visitedMembers, visitedTypes, out detail))
            {
                return true;
            }
        }

        detail = null;
        return false;
    }

    private static string? GetDirectEscape(IOperation op)
    {
        return op switch
        {
            IInvocationOperation inv => GetAmbientEscapeName(inv.TargetMethod.ContainingType, inv.TargetMethod.Name),
            IObjectCreationOperation ctor when ctor.Type is not null => GetAmbientEscapeName(ctor.Type, ".ctor"),
            IMemberReferenceOperation mr => GetAmbientEscapeName(mr.Member.ContainingType, mr.Member.Name),
            _ => null,
        };
    }

    private static bool TryRecurseIntoOperation(
        Compilation rootCompilation,
        IOperation op,
        HashSet<ISymbol> visitedMembers,
        HashSet<INamedTypeSymbol> visitedTypes,
        out string? detail)
    {
        switch (op)
        {
            case IInvocationOperation inv:
                return TryScanMethodSymbol(rootCompilation, inv.TargetMethod, visitedMembers, visitedTypes, out detail);
            case IObjectCreationOperation ctor:
                if (TryScanTypeStaticInitialization(rootCompilation, ctor.Type as INamedTypeSymbol, visitedMembers, visitedTypes, out detail))
                {
                    return true;
                }

                return TryScanMethodSymbol(rootCompilation, ctor.Constructor, visitedMembers, visitedTypes, out detail);
            case IPropertyReferenceOperation propRef:
                if (TryScanTypeStaticInitialization(rootCompilation, propRef.Property.ContainingType, visitedMembers, visitedTypes, out detail))
                {
                    return true;
                }

                return TryScanMethodSymbol(rootCompilation, propRef.Property.GetMethod, visitedMembers, visitedTypes, out detail)
                    || TryScanMethodSymbol(rootCompilation, propRef.Property.SetMethod, visitedMembers, visitedTypes, out detail);
            case IMethodReferenceOperation methodRef:
                return TryScanMethodSymbol(rootCompilation, methodRef.Method, visitedMembers, visitedTypes, out detail);
            case IFieldReferenceOperation fieldRef:
                return TryScanTypeStaticInitialization(rootCompilation, fieldRef.Field.ContainingType, visitedMembers, visitedTypes, out detail);
            default:
                detail = null;
                return false;
        }
    }

    private static Compilation? ResolveCompilationForTree(Compilation root, SyntaxTree tree)
    {
        var visited = new HashSet<Compilation>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<Compilation>();
        visited.Add(root);
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            Compilation current = queue.Dequeue();
            if (current.ContainsSyntaxTree(tree))
            {
                return current;
            }

            foreach (MetadataReference reference in current.References)
            {
                if (reference is CompilationReference compRef && visited.Add(compRef.Compilation))
                {
                    queue.Enqueue(compRef.Compilation);
                }
            }
        }

        return null;
    }

    private static string? GetAmbientEscapeName(ITypeSymbol? containingType, string memberName)
    {
        if (containingType is null)
        {
            return null;
        }

        string full = containingType.ToDisplayString();
        string fullMember = $"{full}.{memberName}";
        if (AmbientHostTypes.Contains(full) || AmbientHostMembers.Contains(fullMember))
        {
            return fullMember;
        }

        if (full.StartsWith("System.Reflection.", StringComparison.Ordinal)
            || full.StartsWith("System.Runtime.InteropServices.", StringComparison.Ordinal))
        {
            return fullMember;
        }

        return null;
    }

    private static bool HasSpecAttribute(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.BaseType)
        {
            foreach (AttributeData attr in cur.GetAttributes())
            {
                if (string.Equals(attr.AttributeClass?.ToDisplayString(), SpecAttributeName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
