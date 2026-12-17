using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Docs;

/// <summary>
/// Extracts C# type signatures, Floorplan attribute badges, bound specification paths,
/// and public member declarations from Roslyn syntax nodes.
/// </summary>
internal static class CSharpMemberDocExtractor
{
    public static ApiTypeDoc ExtractType(BaseTypeDeclarationSyntax typeDecl, string normalizedRoot, string sourceFilePath)
    {
        string ns = GetCanonicalNamespace(typeDecl);
        string name = BuildQualifiedTypeName(typeDecl);
        string kind = typeDecl switch
        {
            RecordDeclarationSyntax r => r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? "record struct" : "record",
            StructDeclarationSyntax => "struct",
            InterfaceDeclarationSyntax => "interface",
            EnumDeclarationSyntax => "enum",
            _ => "class",
        };

        string declSig = BuildTypeSignature(typeDecl, kind, GetCanonicalSimpleTypeName(typeDecl));
        List<string> baseTypes = typeDecl.BaseList is not null
            ? [.. typeDecl.BaseList.Types.Select(static bt => bt.Type.ToString().Trim())]
            : [];
        List<string> badges = FloorplanAttributeExtractor.ExtractBadges(typeDecl.AttributeLists);
        (string? boundSpecRel, string? boundSpecFile) = FloorplanAttributeExtractor.ExtractBoundSpecReference(
            typeDecl.AttributeLists,
            normalizedRoot,
            sourceFilePath);
        XmlDocInfo xmlDoc = XmlDocParser.Parse(typeDecl);
        List<ApiMemberDoc> members = ExtractMembers(typeDecl);

        return new ApiTypeDoc(ns, name, kind, declSig, baseTypes, xmlDoc, badges, members, boundSpecRel, boundSpecFile);
    }

    public static bool IsPubliclyAccessible(BaseTypeDeclarationSyntax typeDecl)
    {
        if (!typeDecl.Modifiers.Any(SyntaxKind.PublicKeyword))
        {
            return false;
        }

        for (SyntaxNode? cur = typeDecl.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is BaseTypeDeclarationSyntax parentType && !parentType.Modifiers.Any(SyntaxKind.PublicKeyword))
            {
                return false;
            }
        }

        return true;
    }

    private static List<ApiMemberDoc> ExtractMembers(BaseTypeDeclarationSyntax typeDecl)
    {
        var members = new List<ApiMemberDoc>();
        if (typeDecl is EnumDeclarationSyntax enumDecl)
        {
            foreach (EnumMemberDeclarationSyntax member in enumDecl.Members)
            {
                members.Add(new ApiMemberDoc(
                    member.Identifier.Text,
                    member.ToString().Trim(),
                    "enum member",
                    XmlDocParser.Parse(member),
                    []));
            }

            return members;
        }

        if (typeDecl is TypeDeclarationSyntax td)
        {
            ExtractTypeDeclarationMembers(td, members);
        }

        return members;
    }

    private static void ExtractTypeDeclarationMembers(TypeDeclarationSyntax td, List<ApiMemberDoc> members)
    {
        bool isInterface = td is InterfaceDeclarationSyntax;
        foreach (MemberDeclarationSyntax member in td.Members)
        {
            if (!IsPublicMember(member, isInterface))
            {
                continue;
            }

            List<string> mBadges = FloorplanAttributeExtractor.ExtractBadges(member.AttributeLists);
            XmlDocInfo xmlDoc = XmlDocParser.Parse(member);

            if (member is MethodDeclarationSyntax method)
            {
                string mods = method.Modifiers.ToString().Trim();
                string constraints = method.ConstraintClauses.Count > 0
                    ? " " + string.Join(" ", method.ConstraintClauses.Select(static c => c.ToString().Trim()))
                    : string.Empty;
                string sig = $"{mods} {method.ReturnType} {method.Identifier}{method.TypeParameterList}{method.ParameterList}{constraints}".Trim();
                members.Add(new ApiMemberDoc(method.Identifier.Text, sig, "method", xmlDoc, mBadges));
            }
            else if (member is PropertyDeclarationSyntax prop)
            {
                string mods = prop.Modifiers.ToString().Trim();
                string sig = $"{mods} {prop.Type} {prop.Identifier}".Trim();
                members.Add(new ApiMemberDoc(prop.Identifier.Text, sig, "property", xmlDoc, mBadges));
            }
            else if (member is ConstructorDeclarationSyntax ctor)
            {
                string mods = ctor.Modifiers.ToString().Trim();
                string sig = $"{mods} {ctor.Identifier}{ctor.ParameterList}".Trim();
                members.Add(new ApiMemberDoc(ctor.Identifier.Text, sig, "constructor", xmlDoc, mBadges));
            }
            else if (member is FieldDeclarationSyntax field)
            {
                string mods = field.Modifiers.ToString().Trim();
                foreach (VariableDeclaratorSyntax v in field.Declaration.Variables)
                {
                    string init = v.Initializer is not null ? $" = {v.Initializer.Value}" : string.Empty;
                    string sig = $"{mods} {field.Declaration.Type} {v.Identifier}{init}".Trim();
                    string fieldKind = field.Modifiers.Any(SyntaxKind.ConstKeyword) ? "constant" : "field";
                    members.Add(new ApiMemberDoc(v.Identifier.Text, sig, fieldKind, xmlDoc, mBadges));
                }
            }
        }
    }

    private static bool IsPublicMember(MemberDeclarationSyntax member, bool isInterface)
    {
        if (member.Modifiers.Any(SyntaxKind.PublicKeyword))
        {
            return true;
        }

        if (!isInterface)
        {
            return false;
        }

        return !member.Modifiers.Any(SyntaxKind.PrivateKeyword)
            && !member.Modifiers.Any(SyntaxKind.InternalKeyword)
            && !member.Modifiers.Any(SyntaxKind.ProtectedKeyword);
    }

    private static string BuildTypeSignature(BaseTypeDeclarationSyntax typeDecl, string kind, string name)
    {
        string modifiers = typeDecl.Modifiers.ToString().Trim();
        string primaryParams = typeDecl is RecordDeclarationSyntax rec && rec.ParameterList is not null
            ? rec.ParameterList.ToString()
            : typeDecl is TypeDeclarationSyntax cls && cls.ParameterList is not null
                ? cls.ParameterList.ToString()
                : string.Empty;
        string baseList = typeDecl.BaseList is not null ? " " + typeDecl.BaseList.ToString().Trim() : string.Empty;
        string constraints = typeDecl is TypeDeclarationSyntax td && td.ConstraintClauses.Count > 0
            ? " " + string.Join(" ", td.ConstraintClauses.Select(static c => c.ToString().Trim()))
            : string.Empty;
        return $"{modifiers} {kind} {name}{primaryParams}{baseList}{constraints}".Trim();
    }

    private static string BuildQualifiedTypeName(BaseTypeDeclarationSyntax typeDecl)
    {
        var parts = new Stack<string>();
        for (SyntaxNode? cur = typeDecl; cur is BaseTypeDeclarationSyntax bt; cur = cur.Parent)
        {
            parts.Push(GetCanonicalSimpleTypeName(bt));
        }

        return string.Join(".", parts);
    }

    private static string GetCanonicalSimpleTypeName(BaseTypeDeclarationSyntax typeDecl)
    {
        if (typeDecl is TypeDeclarationSyntax td && td.TypeParameterList is { Parameters.Count: > 0 })
        {
            string typeParams = string.Join(", ", td.TypeParameterList.Parameters.Select(static p => p.Identifier.Text));
            return $"{td.Identifier.Text}<{typeParams}>";
        }

        return typeDecl.Identifier.Text;
    }

    private static string GetCanonicalNamespace(SyntaxNode node)
    {
        var parts = new Stack<string>();
        for (SyntaxNode? cur = node.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is BaseNamespaceDeclarationSyntax nsDecl)
            {
                IEnumerable<string> idents = nsDecl.Name
                    .DescendantTokens()
                    .Where(static t => t.IsKind(SyntaxKind.IdentifierToken))
                    .Select(static t => t.Text);
                string clean = string.Join(".", idents);
                if (clean.Length > 0)
                {
                    parts.Push(clean);
                }
            }
        }

        return string.Join(".", parts);
    }
}

/// <summary>
/// Extracts Floorplan attribute badges and bound <c>*.cs.v.md</c> spec paths from syntax attribute lists.
/// </summary>
internal static class FloorplanAttributeExtractor
{
    private static readonly HashSet<string> BadgeAttributes = new(StringComparer.Ordinal)
    {
        "FloorplanCore",
        "FloorplanShell",
        "FloorplanCapability",
        "FloorplanEndpoint",
        "FloorplanUnchecked",
    };

    public static List<string> ExtractBadges(SyntaxList<AttributeListSyntax> lists)
    {
        var badges = new List<string>();
        foreach (AttributeListSyntax list in lists)
        {
            foreach (AttributeSyntax attr in list.Attributes)
            {
                string shortName = NormalizeAttributeName(attr.Name.ToString());
                if (BadgeAttributes.Contains(shortName) && !badges.Contains(shortName, StringComparer.Ordinal))
                {
                    badges.Add(shortName);
                }
            }
        }

        return badges;
    }

    public static (string? RelativePath, string? FileName) ExtractBoundSpecReference(
        SyntaxList<AttributeListSyntax> lists,
        string normalizedRoot,
        string sourceFilePath)
    {
        foreach (AttributeListSyntax list in lists)
        {
            foreach (AttributeSyntax attr in list.Attributes)
            {
                string shortName = NormalizeAttributeName(attr.Name.ToString());
                if (shortName is not ("FloorplanCore" or "FloorplanShell"))
                {
                    continue;
                }

                if (attr.ArgumentList?.Arguments.Count > 0
                    && attr.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax lit
                    && lit.IsKind(SyntaxKind.StringLiteralExpression))
                {
                    string raw = lit.Token.ValueText.Replace('\\', '/').Trim();
                    int slash = raw.LastIndexOf('/');
                    string fileName = slash >= 0 ? raw[(slash + 1)..] : raw;
                    string? resolvedRel = TryResolveRelativeSpecPath(raw, normalizedRoot, sourceFilePath);
                    return (resolvedRel, fileName);
                }
            }
        }

        return (null, null);
    }

    private static string? TryResolveRelativeSpecPath(string rawSpecArg, string normalizedRoot, string sourceFilePath)
    {
        string? sourceDir = Path.GetDirectoryName(Path.GetFullPath(sourceFilePath));
        if (string.IsNullOrEmpty(sourceDir))
        {
            return null;
        }

        try
        {
            string candidate = Path.GetFullPath(Path.Combine(sourceDir, rawSpecArg.Replace('/', Path.DirectorySeparatorChar)));
            if (File.Exists(candidate))
            {
                return Path.GetRelativePath(normalizedRoot, candidate).Replace('\\', '/');
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        return null;
    }

    private static string NormalizeAttributeName(string raw)
    {
        int dot = raw.LastIndexOf('.');
        string shortName = dot >= 0 ? raw[(dot + 1)..] : raw;
        return shortName.EndsWith("Attribute", StringComparison.Ordinal)
            ? shortName[..^"Attribute".Length]
            : shortName;
    }
}
