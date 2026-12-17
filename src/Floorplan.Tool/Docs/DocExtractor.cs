using System.Text;
using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Docs;

/// <summary>
/// Extracts public C# API documentation and parsed <c>*.cs.v.md</c> VerifiedMark specifications
/// into a unified, cross-linked, collision-free <see cref="DocSiteModel"/>.
/// </summary>
internal static class DocExtractor
{
    public static DocSiteModel Extract(
        string title,
        string rootPath,
        IReadOnlyList<string> csharpFiles,
        IReadOnlyList<string> specFiles,
        List<string> warnings)
    {
        string normalizedRoot = Directory.Exists(rootPath)
            ? Path.GetFullPath(rootPath)
            : (Path.GetDirectoryName(Path.GetFullPath(rootPath)) ?? Directory.GetCurrentDirectory());

        var usedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "index.html",
            "search.json",
        };

        List<ApiTypeDoc> types = ExtractApiTypes(normalizedRoot, csharpFiles, usedFileNames, warnings);
        List<SpecPageDoc> specs = ExtractSpecs(normalizedRoot, specFiles, usedFileNames, warnings);
        CrossLinkSpecsAndTypes(types, specs);
        return new DocSiteModel(title, types, specs);
    }

    private static List<ApiTypeDoc> ExtractApiTypes(
        string normalizedRoot,
        IReadOnlyList<string> csharpFiles,
        HashSet<string> usedFileNames,
        List<string> warnings)
    {
        var byFullName = new Dictionary<string, ApiTypeDoc>(StringComparer.Ordinal);
        foreach (string file in csharpFiles.OrderBy(static f => f, StringComparer.Ordinal))
        {
            string source;
            try
            {
                source = File.ReadAllText(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Skipped source '{file}': {ex.Message}");
                continue;
            }

            SyntaxTree tree = CSharpSyntaxTree.ParseText(source, path: file);
            CompilationUnitSyntax root = tree.GetCompilationUnitRoot();
            foreach (BaseTypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                if (!CSharpMemberDocExtractor.IsPubliclyAccessible(typeDecl))
                {
                    continue;
                }

                ApiTypeDoc extracted = CSharpMemberDocExtractor.ExtractType(typeDecl, normalizedRoot, file);
                if (byFullName.TryGetValue(extracted.FullName, out ApiTypeDoc? existing))
                {
                    byFullName[extracted.FullName] = MergePartialTypes(existing, extracted);
                }
                else
                {
                    byFullName[extracted.FullName] = extracted;
                }
            }
        }

        List<ApiTypeDoc> types = [.. byFullName.Values];
        types.Sort(static (a, b) => string.Compare(a.FullName, b.FullName, StringComparison.Ordinal));
        ResolveInheritDocs(types);

        for (int i = 0; i < types.Count; i++)
        {
            string pageFileName = AllocateUniqueTypeFileName(types[i].FullName, usedFileNames);
            List<ApiMemberDoc> anchoredMembers = AssignMemberAnchors(types[i].Members);
            types[i] = types[i] with { PageFileName = pageFileName, Members = anchoredMembers };
        }

        return types;
    }

    private static List<SpecPageDoc> ExtractSpecs(
        string normalizedRoot,
        IReadOnlyList<string> specFiles,
        HashSet<string> usedFileNames,
        List<string> warnings)
    {
        List<(string FullPath, string RelativePath)> orderedFiles = specFiles
            .Select(f => (FullPath: f, RelativePath: Path.GetRelativePath(normalizedRoot, Path.GetFullPath(f)).Replace('\\', '/')))
            .OrderBy(static pair => pair.RelativePath, StringComparer.Ordinal)
            .ToList();

        var specs = new List<SpecPageDoc>();
        foreach ((string file, string relativePath) in orderedFiles)
        {
            try
            {
                FloorplanSpec parsed = SpecParser.Parse(File.ReadAllText(file));
                string fileName = Path.GetFileName(file);
                string pageFileName = AllocateUniqueSpecFileName(parsed.Name, fileName, usedFileNames);
                specs.Add(new SpecPageDoc(fileName, relativePath, pageFileName, parsed, []));
            }
            catch (Exception ex) when (ex is SpecParseException or IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Skipped spec '{file}': {ex.Message}");
            }
        }

        specs.Sort(static (a, b) =>
        {
            int byName = string.Compare(a.Spec.Name, b.Spec.Name, StringComparison.Ordinal);
            return byName != 0 ? byName : string.Compare(a.RelativePath, b.RelativePath, StringComparison.Ordinal);
        });
        return specs;
    }

    private static void CrossLinkSpecsAndTypes(List<ApiTypeDoc> types, List<SpecPageDoc> specs)
    {
        var specByRelativePath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var specsByFileName = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        var boundTypesBySpecIndex = new Dictionary<int, List<string>>();

        for (int i = 0; i < specs.Count; i++)
        {
            specByRelativePath.TryAdd(specs[i].RelativePath, i);
            if (!specsByFileName.TryGetValue(specs[i].FileName, out List<int>? list))
            {
                list = [];
                specsByFileName[specs[i].FileName] = list;
            }

            list.Add(i);
            boundTypesBySpecIndex[i] = [];
        }

        for (int i = 0; i < types.Count; i++)
        {
            ApiTypeDoc type = types[i];
            int matchedIndex = -1;
            if (type.BoundSpecRelativePath is string rel && specByRelativePath.TryGetValue(rel, out int relIdx))
            {
                matchedIndex = relIdx;
            }
            else if (type.BoundSpecFileName is string fileName
                && specsByFileName.TryGetValue(fileName, out List<int>? candidates)
                && candidates.Count == 1)
            {
                matchedIndex = candidates[0];
            }

            if (matchedIndex >= 0)
            {
                types[i] = type with { BoundSpecPageFileName = specs[matchedIndex].PageFileName };
                boundTypesBySpecIndex[matchedIndex].Add(type.FullName);
            }
        }

        for (int i = 0; i < specs.Count; i++)
        {
            List<string> bound = boundTypesBySpecIndex[i];
            if (bound.Count > 0)
            {
                bound.Sort(StringComparer.Ordinal);
                specs[i] = specs[i] with { BoundTypeFullNames = bound };
            }
        }
    }

    private static List<ApiMemberDoc> AssignMemberAnchors(IReadOnlyList<ApiMemberDoc> members)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ApiMemberDoc>(members.Count);
        foreach (ApiMemberDoc member in members)
        {
            string anchor = AllocateUniqueAnchor("m", member.Name, used);
            result.Add(member with { AnchorId = anchor });
        }

        return result;
    }

    public static string AllocateUniqueAnchor(string prefix, string name, HashSet<string> used)
    {
        string sanitized = SanitizeIdentifierSlug(name);
        string baseId = $"{prefix}-{sanitized}";
        string candidate = baseId;
        int suffix = 2;
        while (!used.Add(candidate))
        {
            candidate = $"{baseId}-{suffix}";
            suffix++;
        }

        return candidate;
    }

    private static ApiTypeDoc MergePartialTypes(ApiTypeDoc first, ApiTypeDoc second)
    {
        var mergedBadges = new List<string>(first.Badges);
        foreach (string b in second.Badges)
        {
            if (!mergedBadges.Contains(b, StringComparer.Ordinal))
            {
                mergedBadges.Add(b);
            }
        }

        var mergedBases = new List<string>(first.BaseTypes);
        foreach (string bt in second.BaseTypes)
        {
            if (!mergedBases.Contains(bt, StringComparer.Ordinal))
            {
                mergedBases.Add(bt);
            }
        }

        var mergedMembers = new List<ApiMemberDoc>(first.Members);
        mergedMembers.AddRange(second.Members);

        XmlDocInfo mergedDoc = !string.IsNullOrWhiteSpace(first.XmlDoc.SummaryPlain) ? first.XmlDoc : second.XmlDoc;
        string? boundRel = first.BoundSpecRelativePath ?? second.BoundSpecRelativePath;
        string? boundFile = first.BoundSpecFileName ?? second.BoundSpecFileName;
        return first with
        {
            BaseTypes = mergedBases,
            XmlDoc = mergedDoc,
            Badges = mergedBadges,
            Members = mergedMembers,
            BoundSpecRelativePath = boundRel,
            BoundSpecFileName = boundFile,
        };
    }

    private static void ResolveInheritDocs(List<ApiTypeDoc> types)
    {
        bool changed = true;
        int maxPasses = Math.Min(types.Count + 1, 16);
        for (int pass = 0; pass < maxPasses && changed; pass++)
        {
            changed = false;
            var byName = new Dictionary<string, ApiTypeDoc>(StringComparer.Ordinal);
            foreach (ApiTypeDoc t in types)
            {
                byName.TryAdd(t.FullName, t);
                byName.TryAdd(t.Name, t);
                byName.TryAdd(StripGenericArgs(t.FullName), t);
                byName.TryAdd(StripGenericArgs(t.Name), t);
            }

            for (int ti = 0; ti < types.Count; ti++)
            {
                ApiTypeDoc type = types[ti];
                if (type.BaseTypes.Count == 0 || !type.Members.Any(static m => m.XmlDoc.HasInheritDoc && string.IsNullOrWhiteSpace(m.XmlDoc.SummaryPlain)))
                {
                    continue;
                }

                List<ApiMemberDoc> updated = [.. type.Members];
                bool typeChanged = false;
                for (int i = 0; i < updated.Count; i++)
                {
                    ApiMemberDoc member = updated[i];
                    if (!member.XmlDoc.HasInheritDoc || !string.IsNullOrWhiteSpace(member.XmlDoc.SummaryPlain))
                    {
                        continue;
                    }

                    XmlDocInfo? inherited = FindInheritedDoc(type.BaseTypes, member.Name, byName);
                    if (inherited is not null)
                    {
                        updated[i] = member with { XmlDoc = inherited };
                        typeChanged = true;
                        changed = true;
                    }
                }

                if (typeChanged)
                {
                    types[ti] = type with { Members = updated };
                }
            }
        }
    }

    private static XmlDocInfo? FindInheritedDoc(
        IReadOnlyList<string> baseTypes,
        string memberName,
        Dictionary<string, ApiTypeDoc> lookup)
    {
        foreach (string baseRef in baseTypes)
        {
            string key = StripGenericArgs(baseRef);
            if (!lookup.TryGetValue(key, out ApiTypeDoc? baseDoc))
            {
                continue;
            }

            foreach (ApiMemberDoc bm in baseDoc.Members)
            {
                if (string.Equals(bm.Name, memberName, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(bm.XmlDoc.SummaryPlain))
                {
                    return bm.XmlDoc;
                }
            }
        }

        return null;
    }

    private static string StripGenericArgs(string name)
    {
        int idx = name.IndexOf('<');
        return idx >= 0 ? name[..idx] : name;
    }

    private static string AllocateUniqueTypeFileName(string fullName, HashSet<string> usedFileNames)
    {
        var sb = new StringBuilder(fullName.Length);
        foreach (char ch in fullName)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-')
            {
                sb.Append(ch);
            }
            else if (ch is '<' or '>' or ',')
            {
                sb.Append('_');
            }
        }

        string baseName = sb.ToString().Trim('.');
        while (baseName.Contains("..", StringComparison.Ordinal))
        {
            baseName = baseName.Replace("..", ".", StringComparison.Ordinal);
        }

        if (baseName.Length == 0)
        {
            baseName = "type";
        }

        string candidate = $"{baseName}.html";
        int suffix = 2;
        while (!usedFileNames.Add(candidate))
        {
            candidate = $"{baseName}-{suffix}.html";
            suffix++;
        }

        return candidate;
    }

    private static string AllocateUniqueSpecFileName(string specName, string fileName, HashSet<string> usedFileNames)
    {
        string raw = string.IsNullOrWhiteSpace(specName) ? fileName : specName;
        string baseSlug = SanitizeIdentifierSlug(raw);
        string candidate = $"spec-{baseSlug}.html";
        int suffix = 2;
        while (!usedFileNames.Add(candidate))
        {
            candidate = $"spec-{baseSlug}-{suffix}.html";
            suffix++;
        }

        return candidate;
    }

    private static string SanitizeIdentifierSlug(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        bool prevDash = false;
        foreach (char ch in raw)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                prevDash = false;
            }
            else if (!prevDash && sb.Length > 0)
            {
                sb.Append('-');
                prevDash = true;
            }
        }

        string slug = sb.ToString().Trim('-');
        return slug.Length == 0 ? "item" : slug;
    }
}
