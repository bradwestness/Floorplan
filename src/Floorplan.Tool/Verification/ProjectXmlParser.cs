using System.Xml.Linq;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Parsed <c>*.csproj</c> metadata extracted without MSBuild evaluation.
/// </summary>
internal sealed record ParsedProjectMetadata(
    string AssemblyName,
    IReadOnlyList<string> CompileTimeProjectReferences);

/// <summary>
/// Extracts <c>&lt;AssemblyName&gt;</c> and compile-time <c>&lt;ProjectReference&gt;</c> paths from a parsed
/// <see cref="XDocument"/>, honoring semicolon-separated <c>Include</c> lists, <c>Remove</c>, <c>Update</c>,
/// literal <c>Condition="false"</c> guards, and relative-only path safety.
/// </summary>
internal static class ProjectXmlParser
{
    public static ParsedProjectMetadata Parse(
        XDocument document,
        string projectFile,
        string projectRoot,
        StringComparer pathComparer)
    {
        string assemblyName = ReadAssemblyName(document, projectFile);
        List<string> refs = ReadProjectReferences(document, projectRoot, pathComparer);
        return new ParsedProjectMetadata(assemblyName, refs);
    }

    private static string ReadAssemblyName(XDocument document, string projectFile)
    {
        string? unconditional = null;
        string? conditional = null;
        XElement? root = document.Root;
        if (root is null)
        {
            return Path.GetFileNameWithoutExtension(projectFile);
        }

        foreach (XElement propGroup in root.Elements())
        {
            if (!IsLocalName(propGroup, "PropertyGroup") || IsLiterallyFalseCondition(propGroup))
            {
                continue;
            }

            bool groupHasCondition = HasCondition(propGroup);
            foreach (XElement child in propGroup.Elements())
            {
                if (!IsLocalName(child, "AssemblyName") || IsLiterallyFalseCondition(child))
                {
                    continue;
                }

                string value = child.Value.Trim();
                if (string.IsNullOrEmpty(value) || value.Contains("$(", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!groupHasCondition && !HasCondition(child))
                {
                    unconditional = value;
                }
                else
                {
                    conditional = value;
                }
            }
        }

        return unconditional ?? conditional ?? Path.GetFileNameWithoutExtension(projectFile);
    }

    private static List<string> ReadProjectReferences(
        XDocument document,
        string projectRoot,
        StringComparer pathComparer)
    {
        var active = new Dictionary<string, bool>(pathComparer);
        XElement? root = document.Root;
        if (root is null)
        {
            return [];
        }

        foreach (XElement itemGroup in root.Elements())
        {
            if (!IsLocalName(itemGroup, "ItemGroup") || IsLiterallyFalseCondition(itemGroup))
            {
                continue;
            }

            foreach (XElement element in itemGroup.Elements())
            {
                if (!IsLocalName(element, "ProjectReference") || IsLiterallyFalseCondition(element))
                {
                    continue;
                }

                ApplyProjectReferenceElement(element, projectRoot, active);
            }
        }

        return active
            .Where(static kv => kv.Value)
            .Select(static kv => kv.Key)
            .OrderBy(static p => p, StringComparer.Ordinal)
            .ToList();
    }

    private static void ApplyProjectReferenceElement(
        XElement element,
        string projectRoot,
        Dictionary<string, bool> active)
    {
        string? removeAttr = ReadAttribute(element, "Remove");
        if (!string.IsNullOrWhiteSpace(removeAttr))
        {
            foreach (string path in ResolveSpecList(projectRoot, removeAttr))
            {
                active.Remove(path);
            }
        }

        string outputItemType = (ReadMetadataValue(element, "OutputItemType") ?? string.Empty).Trim().ToLowerInvariant();
        string refOutputAssembly = (ReadMetadataValue(element, "ReferenceOutputAssembly") ?? string.Empty).Trim().ToLowerInvariant();
        bool isCompileTime = ProjectGraphRules.IsCompileTimeProjectReference(outputItemType, refOutputAssembly);

        string? includeAttr = ReadAttribute(element, "Include");
        if (!string.IsNullOrWhiteSpace(includeAttr))
        {
            foreach (string path in ResolveSpecList(projectRoot, includeAttr))
            {
                if (isCompileTime)
                {
                    active[path] = true;
                }
            }
        }

        string? updateAttr = ReadAttribute(element, "Update");
        if (!string.IsNullOrWhiteSpace(updateAttr))
        {
            foreach (string path in ResolveSpecList(projectRoot, updateAttr))
            {
                if (active.ContainsKey(path))
                {
                    active[path] = isCompileTime;
                }
            }
        }
    }

    private static IEnumerable<string> ResolveSpecList(string projectRoot, string specList)
    {
        foreach (string item in specList.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (TryResolveSafeRelativeProjectPath(projectRoot, item) is string resolved)
            {
                yield return resolved;
            }
        }
    }

    private static string? TryResolveSafeRelativeProjectPath(string projectRoot, string rawInclude)
    {
        string trimmed = rawInclude.Trim();
        if (string.IsNullOrEmpty(trimmed) || IsRootedOrUncPath(trimmed))
        {
            return null;
        }

        string expanded = trimmed
            .Replace("$(MSBuildThisFileDirectory)", projectRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(MSBuildProjectDirectory)", projectRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        if (expanded.Contains("$(", StringComparison.Ordinal))
        {
            return null;
        }

        string normalized = expanded
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);

        string candidate;
        try
        {
            candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(projectRoot, normalized)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        return File.Exists(candidate) && candidate.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            ? candidate
            : null;
    }

    private static bool IsRootedOrUncPath(string rawPath)
    {
        return Path.IsPathRooted(rawPath)
            || rawPath.StartsWith("\\\\", StringComparison.Ordinal)
            || rawPath.StartsWith("//", StringComparison.Ordinal)
            || rawPath.StartsWith('/')
            || (rawPath.Length >= 2 && char.IsAsciiLetter(rawPath[0]) && rawPath[1] == ':');
    }

    private static bool IsLiterallyFalseCondition(XElement element)
    {
        string? condition = ReadAttribute(element, "Condition");
        return condition is not null && string.Equals(condition.Trim(), "false", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasCondition(XElement element)
    {
        return !string.IsNullOrWhiteSpace(ReadAttribute(element, "Condition"));
    }

    private static bool IsLocalName(XElement element, string expected)
    {
        return string.Equals(element.Name.LocalName, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadAttribute(XElement element, string name)
    {
        foreach (XAttribute attr in element.Attributes())
        {
            if (string.Equals(attr.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))
            {
                return attr.Value;
            }
        }

        return null;
    }

    private static string? ReadMetadataValue(XElement element, string name)
    {
        if (ReadAttribute(element, name) is string attrValue)
        {
            return attrValue;
        }

        foreach (XElement child in element.Elements())
        {
            if (IsLocalName(child, name))
            {
                return child.Value;
            }
        }

        return null;
    }
}
