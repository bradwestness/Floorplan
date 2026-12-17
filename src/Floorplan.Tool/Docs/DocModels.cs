using Floorplan.Spec;

namespace Floorplan.Tool.Docs;

/// <summary>
/// A named XML documentation entry (parameter, type parameter, or exception).
/// </summary>
internal sealed record XmlDocEntry(string Name, string DescriptionHtml);

/// <summary>
/// Parsed XML documentation comments for a C# type or member.
/// </summary>
internal sealed record XmlDocInfo(
    string SummaryHtml,
    string SummaryPlain,
    string RemarksHtml,
    string ReturnsHtml,
    string ValueHtml,
    IReadOnlyList<XmlDocEntry> TypeParams,
    IReadOnlyList<XmlDocEntry> Parameters,
    IReadOnlyList<XmlDocEntry> Exceptions,
    IReadOnlyList<string> Examples,
    bool HasInheritDoc = false)
{
    public static XmlDocInfo Empty { get; } = new(
        SummaryHtml: string.Empty,
        SummaryPlain: string.Empty,
        RemarksHtml: string.Empty,
        ReturnsHtml: string.Empty,
        ValueHtml: string.Empty,
        TypeParams: [],
        Parameters: [],
        Exceptions: [],
        Examples: []);
}

/// <summary>
/// Extracted documentation for a public C# type member.
/// </summary>
internal sealed record ApiMemberDoc(
    string Name,
    string Signature,
    string Kind,
    XmlDocInfo XmlDoc,
    IReadOnlyList<string> Badges,
    string AnchorId = "")
{
    public string Summary => XmlDoc.SummaryPlain;
}

/// <summary>
/// Extracted documentation for a public C# type declaration.
/// </summary>
internal sealed record ApiTypeDoc(
    string Namespace,
    string Name,
    string Kind,
    string DeclarationSignature,
    IReadOnlyList<string> BaseTypes,
    XmlDocInfo XmlDoc,
    IReadOnlyList<string> Badges,
    IReadOnlyList<ApiMemberDoc> Members,
    string? BoundSpecRelativePath = null,
    string? BoundSpecFileName = null,
    string? BoundSpecPageFileName = null,
    string PageFileName = "")
{
    public string FullName => string.IsNullOrEmpty(Namespace) ? Name : $"{Namespace}.{Name}";

    public string Summary => XmlDoc.SummaryPlain;

    public string FileName => PageFileName;
}

/// <summary>
/// Extracted documentation for a parsed <c>*.cs.v.md</c> VerifiedMark specification.
/// </summary>
internal sealed record SpecPageDoc(
    string FileName,
    string RelativePath,
    string PageFileName,
    FloorplanSpec Spec,
    IReadOnlyList<string> BoundTypeFullNames)
{
    public string Namespace => SplitSpecName(Spec.Name).Namespace;

    public string ShortName => SplitSpecName(Spec.Name).ShortName;

    private static (string Namespace, string ShortName) SplitSpecName(string rawName)
    {
        string trimmed = rawName.Trim().Trim('/');
        if (string.IsNullOrEmpty(trimmed))
        {
            return ("(global)", rawName);
        }

        int slash = trimmed.LastIndexOf('/');
        if (slash > 0 && slash < trimmed.Length - 1)
        {
            string ns = trimmed[..slash].Replace('/', '.');
            return (ns, trimmed[(slash + 1)..]);
        }

        int dot = trimmed.LastIndexOf('.');
        if (dot > 0 && dot < trimmed.Length - 1)
        {
            return (trimmed[..dot], trimmed[(dot + 1)..]);
        }

        return ("(global)", trimmed);
    }
}

/// <summary>
/// Complete extracted model for generating a static Floorplan HTML documentation site.
/// </summary>
internal sealed record DocSiteModel(
    string Title,
    IReadOnlyList<ApiTypeDoc> Types,
    IReadOnlyList<SpecPageDoc> Specs);
