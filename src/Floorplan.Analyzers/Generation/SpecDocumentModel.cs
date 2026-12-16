using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Value-equatable parse outcome for a <c>*.cs.v.md</c> specification consumed by the incremental source generator.
/// </summary>
internal sealed class SpecParseResult : IEquatable<SpecParseResult>
{
    public SpecParseResult(string filePath, SpecDocument? document, ImmutableArray<string> errors)
    {
        FilePath = filePath;
        Document = document;
        Errors = errors;
    }

    public string FilePath { get; }

    public SpecDocument? Document { get; }

    public ImmutableArray<string> Errors { get; }

    public bool Equals(SpecParseResult? other)
    {
        return other is not null
            && string.Equals(FilePath, other.FilePath, StringComparison.Ordinal)
            && SpecDocument.StringSequenceEquals(Errors, other.Errors)
            && Equals(Document, other.Document);
    }

    public override bool Equals(object? obj) => obj is SpecParseResult other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = StringComparer.Ordinal.GetHashCode(FilePath);
            foreach (string err in Errors)
            {
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(err);
            }

            return (hash * 397) ^ (Document?.GetHashCode() ?? 0);
        }
    }
}

/// <summary>
/// Value-equatable parsed <c>*.cs.v.md</c> document model.
/// </summary>
internal sealed class SpecDocument : IEquatable<SpecDocument>
{
    public SpecDocument(
        string name,
        ImmutableArray<SpecFunctionModel> functions,
        ImmutableArray<KeyValuePair<string, string>> constants = default,
        SpecPermissionsModel? permissions = null)
    {
        Name = name;
        Functions = functions;
        Constants = constants.IsDefault ? ImmutableArray<KeyValuePair<string, string>>.Empty : constants;
        Permissions = permissions ?? SpecPermissionsModel.Empty;
    }

    public string Name { get; }

    public ImmutableArray<SpecFunctionModel> Functions { get; }

    public ImmutableArray<KeyValuePair<string, string>> Constants { get; }

    public SpecPermissionsModel Permissions { get; }

    public bool Equals(SpecDocument? other)
    {
        return other is not null
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && SequenceEquals(Functions, other.Functions)
            && ConstantSequenceEquals(Constants, other.Constants)
            && Permissions.Equals(other.Permissions);
    }

    public override bool Equals(object? obj) => obj is SpecDocument other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = StringComparer.Ordinal.GetHashCode(Name);
            foreach (SpecFunctionModel fn in Functions)
            {
                hash = (hash * 397) ^ fn.GetHashCode();
            }

            foreach (KeyValuePair<string, string> pair in Constants)
            {
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(pair.Key);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(pair.Value);
            }

            hash = (hash * 397) ^ Permissions.GetHashCode();
            return hash;
        }
    }

    private static bool ConstantSequenceEquals(
        ImmutableArray<KeyValuePair<string, string>> left,
        ImmutableArray<KeyValuePair<string, string>> right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (!string.Equals(left[i].Key, right[i].Key, StringComparison.Ordinal)
                || !string.Equals(left[i].Value, right[i].Value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool SequenceEquals<T>(ImmutableArray<T> left, ImmutableArray<T> right)
        where T : IEquatable<T>
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (!left[i].Equals(right[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool StringSequenceEquals(ImmutableArray<string> left, ImmutableArray<string> right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Value-equatable function model parsed from <c>## Behavior</c>.
/// </summary>
internal sealed class SpecFunctionModel : IEquatable<SpecFunctionModel>
{
    public SpecFunctionModel(
        string name,
        ImmutableArray<SpecParameterModel> parameters,
        string returnType,
        ImmutableArray<string> givenClauses,
        ImmutableArray<SpecExampleTableModel> exampleTables)
    {
        Name = name;
        Parameters = parameters;
        ReturnType = returnType;
        GivenClauses = givenClauses;
        ExampleTables = exampleTables;
    }

    public string Name { get; }

    public ImmutableArray<SpecParameterModel> Parameters { get; }

    public string ReturnType { get; }

    public ImmutableArray<string> GivenClauses { get; }

    public ImmutableArray<SpecExampleTableModel> ExampleTables { get; }

    public bool Equals(SpecFunctionModel? other)
    {
        return other is not null
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && string.Equals(ReturnType, other.ReturnType, StringComparison.Ordinal)
            && SpecDocument.SequenceEquals(Parameters, other.Parameters)
            && SpecDocument.StringSequenceEquals(GivenClauses, other.GivenClauses)
            && SpecDocument.SequenceEquals(ExampleTables, other.ExampleTables);
    }

    public override bool Equals(object? obj) => obj is SpecFunctionModel other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = StringComparer.Ordinal.GetHashCode(Name);
            hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(ReturnType);
            foreach (SpecParameterModel p in Parameters)
            {
                hash = (hash * 397) ^ p.GetHashCode();
            }

            foreach (string g in GivenClauses)
            {
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(g);
            }

            foreach (SpecExampleTableModel t in ExampleTables)
            {
                hash = (hash * 397) ^ t.GetHashCode();
            }

            return hash;
        }
    }
}

/// <summary>
/// Value-equatable parameter declaration in a <see cref="SpecFunctionModel"/>.
/// </summary>
internal sealed class SpecParameterModel : IEquatable<SpecParameterModel>
{
    public SpecParameterModel(string name, string typeName)
    {
        Name = name;
        TypeName = typeName;
    }

    public string Name { get; }

    public string TypeName { get; }

    public bool Equals(SpecParameterModel? other)
    {
        return other is not null
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && string.Equals(TypeName, other.TypeName, StringComparison.Ordinal);
    }

    public override bool Equals(object? obj) => obj is SpecParameterModel other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            return (StringComparer.Ordinal.GetHashCode(Name) * 397) ^ StringComparer.Ordinal.GetHashCode(TypeName);
        }
    }
}

/// <summary>
/// Value-equatable Markdown example table parsed under a <see cref="SpecFunctionModel"/>.
/// </summary>
internal sealed class SpecExampleTableModel : IEquatable<SpecExampleTableModel>
{
    public SpecExampleTableModel(
        ImmutableArray<string> headers,
        ImmutableArray<ImmutableArray<string>> rows)
    {
        Headers = headers;
        Rows = rows;
    }

    public ImmutableArray<string> Headers { get; }

    public ImmutableArray<ImmutableArray<string>> Rows { get; }

    public bool Equals(SpecExampleTableModel? other)
    {
        if (other is null || !SpecDocument.StringSequenceEquals(Headers, other.Headers) || Rows.Length != other.Rows.Length)
        {
            return false;
        }

        for (int i = 0; i < Rows.Length; i++)
        {
            if (!SpecDocument.StringSequenceEquals(Rows[i], other.Rows[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is SpecExampleTableModel other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            foreach (string h in Headers)
            {
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(h);
            }

            foreach (ImmutableArray<string> row in Rows)
            {
                foreach (string cell in row)
                {
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(cell);
                }
            }

            return hash;
        }
    }
}

/// <summary>
/// Deterministic identifier, C# string literal, and XML doc escaping helpers for source generation.
/// </summary>
internal static class IdentifierHelper
{
    public static string SanitizeIdentifier(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        bool capitalizeNext = true;

        foreach (char ch in raw)
        {
            if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                sb.Append(capitalizeNext ? char.ToUpperInvariant(ch) : ch);
                capitalizeNext = false;
            }
            else
            {
                capitalizeNext = true;
            }
        }

        if (sb.Length == 0 || (sb[0] >= '0' && sb[0] <= '9'))
        {
            sb.Insert(0, '_');
        }

        return sb.ToString();
    }

    public static string EscapeStringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length + 4);
        foreach (char ch in value)
        {
            switch (ch)
            {
                case '\\':
                    sb.Append("\\\\");
                    break;
                case '"':
                    sb.Append("\\\"");
                    break;
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                case '\0':
                    sb.Append("\\0");
                    break;
                default:
                    if (ch < 0x20 || ch == '\u007F' || ch == '\u0085' || ch == '\u2028' || ch == '\u2029')
                    {
                        sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(ch);
                    }

                    break;
            }
        }

        return sb.ToString();
    }

    public static string EscapeXmlDocText(string value)
    {
        var sb = new StringBuilder(value.Length + 4);
        foreach (char ch in value)
        {
            switch (ch)
            {
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                case '"':
                    sb.Append("&quot;");
                    break;
                case '\'':
                    sb.Append("&apos;");
                    break;
                case '\r':
                case '\n':
                case '\u0085':
                case '\u2028':
                case '\u2029':
                    sb.Append(' ');
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }

        return sb.ToString();
    }

    public static string AllocateUniqueName(string baseName, HashSet<string> usedNames)
    {
        if (usedNames.Add(baseName))
        {
            return baseName;
        }

        for (int index = 2; ; index++)
        {
            string candidate = $"{baseName}_{index.ToString(CultureInfo.InvariantCulture)}";
            if (usedNames.Add(candidate))
            {
                return candidate;
            }
        }
    }

    public static string AllocateUniqueHintName(string basePrefix, string suffix, HashSet<string> usedHintNames)
    {
        string first = basePrefix + suffix;
        if (usedHintNames.Add(first))
        {
            return first;
        }

        for (int index = 2; ; index++)
        {
            string candidate = $"{basePrefix}_{index.ToString(CultureInfo.InvariantCulture)}{suffix}";
            if (usedHintNames.Add(candidate))
            {
                return candidate;
            }
        }
    }
}
