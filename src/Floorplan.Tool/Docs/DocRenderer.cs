using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Floorplan.Tool.Verification;

namespace Floorplan.Tool.Docs;

/// <summary>
/// Renders a <see cref="DocSiteModel"/> into a self-contained static HTML documentation site
/// (index overview, <c>*.cs.v.md</c> specification pages, C# API type pages, content-hashed CSS/JS,
/// and <c>search.json</c> + offline JS index).
/// </summary>
internal static class DocRenderer
{
    internal static string ToolVersion => VerifiedMarkReportFormatter.ToolVersion;

    public static (int TypeCount, int SpecCount) RenderSite(DocSiteModel model, string outputDir, string? logoPath = null)
    {
        string fullOutputDir = Path.GetFullPath(outputDir);
        Directory.CreateDirectory(fullOutputDir);
        string? logoFileName = CopyLogoIfPresent(logoPath, fullOutputDir);
        string stylesFileName = $"styles.{DocAssets.StylesHash}.css";
        string scriptFileName = $"search.{DocAssets.ScriptHash}.js";
        (string searchJson, string searchDataFileName) = DocSearchIndexBuilder.Build(model);
        Dictionary<string, string> typeLinks = BuildTypeLinkMap(model);

        WriteSafeFile(fullOutputDir, stylesFileName, DocAssets.StylesCss);
        WriteSafeFile(fullOutputDir, scriptFileName, DocAssets.SearchAndThemeJs);
        WriteSafeFile(fullOutputDir, "search.json", searchJson);
        WriteSafeFile(fullOutputDir, searchDataFileName, $"window.__FLOORPLAN_SEARCH_INDEX__ = {searchJson};");

        var assets = new DocPageAssets(logoFileName, stylesFileName, scriptFileName, searchDataFileName);
        string indexHtml = RenderIndexHtml(model, assets);
        WriteSafeFile(fullOutputDir, "index.html", LinkCrossReferences(indexHtml, typeLinks));

        foreach (SpecPageDoc specPage in model.Specs)
        {
            string specHtml = RenderSpecHtml(model, specPage, typeLinks, assets);
            WriteSafeFile(fullOutputDir, specPage.PageFileName, specHtml);
        }

        var specsByPage = new Dictionary<string, SpecPageDoc>(StringComparer.OrdinalIgnoreCase);
        foreach (SpecPageDoc specPage in model.Specs)
        {
            specsByPage.TryAdd(specPage.PageFileName, specPage);
        }

        foreach (ApiTypeDoc type in model.Types)
        {
            SpecPageDoc? boundSpec = type.BoundSpecPageFileName is string specPageName
                && specsByPage.TryGetValue(specPageName, out SpecPageDoc? foundSpec)
                ? foundSpec
                : null;
            string typeHtml = RenderTypeHtml(model, type, boundSpec, assets);
            WriteSafeFile(fullOutputDir, type.FileName, LinkCrossReferences(typeHtml, typeLinks));
        }

        return (model.Types.Count, model.Specs.Count);
    }

    private static void WriteSafeFile(string outputDir, string fileName, string content)
    {
        string destPath = Path.GetFullPath(Path.Combine(outputDir, fileName));
        if (!SpecDiscovery.IsPathWithinDirectory(destPath, outputDir))
        {
            throw new InvalidOperationException($"Refusing to write documentation file outside output directory: '{fileName}'.");
        }

        File.WriteAllText(destPath, content);
    }

    private static Dictionary<string, string> BuildTypeLinkMap(DocSiteModel model)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ApiTypeDoc t in model.Types)
        {
            map[t.FullName] = t.FileName;
            map.TryAdd(t.Name, t.FileName);
        }

        foreach (ApiTypeDoc t in model.Types)
        {
            map.TryAdd(StripGenerics(t.FullName), t.FileName);
            map.TryAdd(StripGenerics(t.Name), t.FileName);
        }

        return map;
    }

    private static string LinkCrossReferences(string html, Dictionary<string, string> typeLinks)
    {
        const string openPrefix = "<code data-cref=\"";
        const string closeTag = "</code>";
        int searchStart = 0;
        int idx = html.IndexOf(openPrefix, searchStart, StringComparison.Ordinal);
        if (idx < 0)
        {
            return html;
        }

        var sb = new StringBuilder(html.Length + 64);
        while (idx >= 0)
        {
            sb.Append(html, searchStart, idx - searchStart);
            int crefStart = idx + openPrefix.Length;
            int crefEnd = html.IndexOf("\">", crefStart, StringComparison.Ordinal);
            if (crefEnd < 0)
            {
                sb.Append(html, idx, html.Length - idx);
                return sb.ToString();
            }

            int labelStart = crefEnd + 2;
            int closeIdx = html.IndexOf(closeTag, labelStart, StringComparison.Ordinal);
            if (closeIdx < 0)
            {
                sb.Append(html, idx, html.Length - idx);
                return sb.ToString();
            }

            string cref = WebUtility.HtmlDecode(html[crefStart..crefEnd]);
            string label = html[labelStart..closeIdx];
            string bare = StripGenerics(cref);
            if (typeLinks.TryGetValue(cref, out string? url) || typeLinks.TryGetValue(bare, out url))
            {
                sb.Append("<a href=\"").Append(Enc(url)).Append("\"><code>").Append(label).Append("</code></a>");
            }
            else
            {
                sb.Append("<code>").Append(label).Append("</code>");
            }

            searchStart = closeIdx + closeTag.Length;
            idx = html.IndexOf(openPrefix, searchStart, StringComparison.Ordinal);
        }

        sb.Append(html, searchStart, html.Length - searchStart);
        return sb.ToString();
    }

    private static string StripGenerics(string name)
    {
        int idx = name.IndexOf('<');
        return idx >= 0 ? name[..idx] : name;
    }

    private static string? CopyLogoIfPresent(string? logoPath, string outputDir)
    {
        if (string.IsNullOrWhiteSpace(logoPath) || !File.Exists(logoPath))
        {
            return null;
        }

        string ext = Path.GetExtension(logoPath);
        string fileName = string.IsNullOrEmpty(ext) ? "logo.png" : "logo" + ext.ToLowerInvariant();
        string sourceFull = Path.GetFullPath(logoPath);
        string destFull = Path.GetFullPath(Path.Combine(outputDir, fileName));
        StringComparison cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!string.Equals(sourceFull, destFull, cmp))
        {
            File.Copy(sourceFull, destFull, overwrite: true);
        }

        return fileName;
    }

    private static string RenderIndexHtml(DocSiteModel model, DocPageAssets assets)
    {
        var body = new StringBuilder();
        body.Append("<h1>").Append(Enc(model.Title)).AppendLine("</h1>");
        body.Append("<p class=\"subtitle\">API &amp; specification reference generated by <code>dotnet fp doc</code> &mdash; ")
            .Append(model.Specs.Count).Append(" specification(s), ")
            .Append(model.Types.Count).AppendLine(" public type(s).</p>");

        if (model.Specs.Count > 0)
        {
            body.AppendLine("<section class=\"card\" id=\"specifications\"><h2>Specifications (<code>*.cs.v.md</code>)</h2><div class=\"table-wrap\"><table><thead><tr><th>Specification</th><th>Permissions</th><th>Summary</th></tr></thead><tbody>");
            foreach (SpecPageDoc specPage in model.Specs)
            {
                body.Append("<tr><td><a href=\"").Append(Enc(specPage.PageFileName)).Append("\"><code>")
                    .Append(Enc(specPage.Spec.Name)).Append("</code></a> <span class=\"badge\">")
                    .Append(Enc(specPage.Spec.DocumentKind.ToString())).Append("</span></td><td><code>")
                    .Append(Enc(SpecDocRenderer.FormatPermissionsBrief(specPage.Spec))).Append("</code></td><td>")
                    .Append(Enc(specPage.Spec.Summary)).AppendLine("</td></tr>");
            }

            body.AppendLine("</tbody></table></div></section>");
        }

        foreach (IGrouping<string, ApiTypeDoc> group in model.Types.GroupBy(static t => t.Namespace))
        {
            string nsTitle = string.IsNullOrEmpty(group.Key) ? "(global)" : group.Key;
            body.Append("<section class=\"card\"><h2>").Append(Enc(nsTitle)).AppendLine("</h2><div class=\"table-wrap\"><table><thead><tr><th>Type</th><th>Kind</th><th>Summary</th></tr></thead><tbody>");
            foreach (ApiTypeDoc type in group)
            {
                body.Append("<tr><td><a href=\"").Append(Enc(type.FileName)).Append("\"><code>")
                    .Append(Enc(type.Name)).Append("</code></a>").Append(RenderBadges(type.Badges))
                    .Append("</td><td><span class=\"kind\">").Append(Enc(type.Kind)).Append("</span></td><td>")
                    .Append(type.XmlDoc.SummaryHtml).AppendLine("</td></tr>");
            }

            body.AppendLine("</tbody></table></div></section>");
        }

        string desc = $"{model.Title} — {model.Specs.Count} specification(s) and {model.Types.Count} public type(s), generated by dotnet fp doc.";
        return DocLayoutRenderer.WrapLayout(model, model.Title, desc, activeFileName: null, assets, body.ToString(), includeMermaid: false);
    }

    private static string RenderSpecHtml(
        DocSiteModel model,
        SpecPageDoc specPage,
        Dictionary<string, string> typeLinks,
        DocPageAssets assets)
    {
        (string bodyHtml, bool hasMermaid) = SpecDocRenderer.RenderSpecBody(specPage, typeLinks);
        string desc = !string.IsNullOrWhiteSpace(specPage.Spec.Summary)
            ? specPage.Spec.Summary
            : $"VerifiedMark specification {specPage.Spec.Name} in {model.Title}.";
        return DocLayoutRenderer.WrapLayout(model, $"{specPage.Spec.Name} - {model.Title}", desc, specPage.PageFileName, assets, bodyHtml, hasMermaid);
    }

    private static string RenderTypeHtml(DocSiteModel model, ApiTypeDoc type, SpecPageDoc? boundSpec, DocPageAssets assets)
    {
        var body = new StringBuilder();
        body.Append("<p class=\"crumb\"><a href=\"index.html\">Overview</a> / ")
            .Append(Enc(string.IsNullOrEmpty(type.Namespace) ? "(global)" : type.Namespace)).AppendLine("</p>");
        body.Append("<h1><span class=\"kind\">").Append(Enc(type.Kind)).Append("</span> ")
            .Append(Enc(type.Name)).Append(RenderBadges(type.Badges)).AppendLine("</h1>");
        body.Append("<pre class=\"decl-sig\"><code>").Append(CSharpSyntaxHighlighter.Highlight(type.DeclarationSignature)).AppendLine("</code></pre>");

        if (type.BoundSpecFileName is not null)
        {
            body.Append("<div class=\"spec-banner\"><span>Governing specification: ");
            if (type.BoundSpecPageFileName is not null)
            {
                body.Append("<a href=\"").Append(Enc(type.BoundSpecPageFileName)).Append("\"><code>")
                    .Append(Enc(type.BoundSpecFileName)).Append("</code></a>");
            }
            else
            {
                body.Append("<code>").Append(Enc(type.BoundSpecFileName)).Append("</code>");
            }

            body.AppendLine("</span></div>");
        }

        RenderXmlDocDetails(body, type.XmlDoc, isTypeLevel: true);

        bool hasMermaid = boundSpec is not null && boundSpec.Spec.StateMachines.Count > 0;
        if (hasMermaid && boundSpec is not null)
        {
            SpecDocRenderer.RenderStateMachines(body, boundSpec.Spec.StateMachines);
        }

        RenderMemberSections(body, type.Members);

        string desc = !string.IsNullOrWhiteSpace(type.XmlDoc.SummaryPlain)
            ? type.XmlDoc.SummaryPlain
            : $"{type.Kind} {type.Name} in {model.Title}.";
        return DocLayoutRenderer.WrapLayout(model, $"{type.Name} - {model.Title}", desc, type.FileName, assets, body.ToString(), includeMermaid: hasMermaid);
    }

    private static void RenderMemberSections(StringBuilder body, IReadOnlyList<ApiMemberDoc> members)
    {
        if (members.Count == 0)
        {
            return;
        }

        (string Kind, string Heading, string Id)[] sections =
        [
            ("enum member", "Enum Members", "enum-members"),
            ("constant", "Constants", "constants"),
            ("field", "Fields", "fields"),
            ("constructor", "Constructors", "constructors"),
            ("property", "Properties", "properties"),
            ("method", "Methods", "methods"),
        ];

        foreach ((string kind, string heading, string id) in sections)
        {
            List<ApiMemberDoc> group = [.. members.Where(m => m.Kind == kind)];
            if (group.Count == 0)
            {
                continue;
            }

            body.Append("<section class=\"card\" id=\"").Append(id).Append("\"><h2>").Append(heading).AppendLine("</h2>");
            foreach (ApiMemberDoc m in group)
            {
                string anchor = string.IsNullOrEmpty(m.AnchorId) ? m.Name : m.AnchorId;
                body.Append("<article class=\"member-item\" id=\"").Append(Enc(anchor)).AppendLine("\">");
                body.Append("<div class=\"member-head\"><pre class=\"member-sig\"><code>")
                    .Append(CSharpSyntaxHighlighter.Highlight(m.Signature)).Append("</code></pre>").Append(RenderBadges(m.Badges)).AppendLine("</div>");
                RenderXmlDocDetails(body, m.XmlDoc, isTypeLevel: false);
                body.AppendLine("</article>");
            }

            body.AppendLine("</section>");
        }
    }

    private static void RenderXmlDocDetails(StringBuilder body, XmlDocInfo doc, bool isTypeLevel)
    {
        if (!string.IsNullOrWhiteSpace(doc.SummaryHtml))
        {
            string css = isTypeLevel ? "summary" : "member-summary";
            body.Append("<p class=\"").Append(css).Append("\">").Append(doc.SummaryHtml).AppendLine("</p>");
        }

        if (!string.IsNullOrWhiteSpace(doc.ValueHtml))
        {
            body.Append("<p class=\"doc-meta\"><strong>Value:</strong> ").Append(doc.ValueHtml).AppendLine("</p>");
        }

        RenderEntryList(body, "Type Parameters", doc.TypeParams, isException: false);
        RenderEntryList(body, "Parameters", doc.Parameters, isException: false);

        if (!string.IsNullOrWhiteSpace(doc.ReturnsHtml))
        {
            body.Append("<p class=\"doc-meta\"><strong>Returns:</strong> ").Append(doc.ReturnsHtml).AppendLine("</p>");
        }

        RenderEntryList(body, "Exceptions", doc.Exceptions, isException: true);

        if (!string.IsNullOrWhiteSpace(doc.RemarksHtml))
        {
            body.Append("<div class=\"doc-remarks\"><strong>Remarks:</strong> ").Append(doc.RemarksHtml).AppendLine("</div>");
        }

        foreach (string example in doc.Examples)
        {
            body.Append("<div class=\"doc-example\"><div class=\"doc-label\">Example</div><pre><code>")
                .Append(CSharpSyntaxHighlighter.Highlight(example))
                .AppendLine("</code></pre></div>");
        }
    }

    private static void RenderEntryList(StringBuilder body, string label, IReadOnlyList<XmlDocEntry> entries, bool isException)
    {
        if (entries.Count == 0)
        {
            return;
        }

        string tagClass = isException ? "exc-tag" : "param-tag";
        body.Append("<div class=\"doc-block\"><div class=\"doc-label\">").Append(label).AppendLine("</div><dl class=\"doc-dl\">");
        foreach (XmlDocEntry entry in entries)
        {
            body.Append("<dt><code class=\"").Append(tagClass).Append("\">").Append(Enc(entry.Name))
                .Append("</code></dt><dd>").Append(entry.DescriptionHtml).AppendLine("</dd>");
        }

        body.AppendLine("</dl></div>");
    }

    private static string RenderBadges(IReadOnlyList<string> badges)
    {
        if (badges.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (string badge in badges)
        {
            sb.Append(" <span class=\"badge\">[").Append(Enc(badge)).Append("]</span>");
        }

        return sb.ToString();
    }

    private static string Enc(string text) => WebUtility.HtmlEncode(text);
}

/// <summary>
/// Serializes the client-side <c>search.json</c> index and computes its content-hashed JS wrapper filename.
/// </summary>
internal static class DocSearchIndexBuilder
{
    public static (string Json, string ScriptFileName) Build(DocSiteModel model)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (SpecPageDoc specPage in model.Specs)
            {
                WriteSearchEntry(writer, specPage.Spec.Name, "spec", specPage.Spec.Summary, specPage.PageFileName);
                var usedAnchors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Floorplan.Spec.SpecFunction fn in specPage.Spec.Functions)
                {
                    string anchor = DocExtractor.AllocateUniqueAnchor("fn", fn.Name, usedAnchors);
                    WriteSearchEntry(
                        writer,
                        $"{specPage.Spec.Name}.{fn.Name}",
                        "behavior",
                        SpecDocRenderer.FormatPermissionsBrief(specPage.Spec),
                        $"{specPage.PageFileName}#{Uri.EscapeDataString(anchor)}");
                }
            }

            foreach (ApiTypeDoc type in model.Types)
            {
                WriteSearchEntry(writer, type.FullName, type.Kind, type.Summary, type.FileName);
                foreach (ApiMemberDoc member in type.Members)
                {
                    string anchor = string.IsNullOrEmpty(member.AnchorId) ? member.Name : member.AnchorId;
                    WriteSearchEntry(
                        writer,
                        $"{type.Name}.{member.Name}",
                        member.Kind,
                        member.Summary,
                        $"{type.FileName}#{Uri.EscapeDataString(anchor)}");
                }
            }

            writer.WriteEndArray();
        }

        string json = Encoding.UTF8.GetString(stream.ToArray());
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        string shortHash = Convert.ToHexString(hash, 0, 4).ToLowerInvariant();
        return (json, $"search-index.{shortHash}.js");
    }

    private static void WriteSearchEntry(Utf8JsonWriter writer, string name, string kind, string summary, string url)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("kind", kind);
        writer.WriteString("summary", summary);
        writer.WriteString("url", url);
        writer.WriteEndObject();
    }
}
