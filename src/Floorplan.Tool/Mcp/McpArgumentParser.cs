using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Floorplan.Spec;

namespace Floorplan.Tool.Mcp;

/// <summary>
/// Validates MCP JSON tool arguments (enforcing <c>additionalProperties: false</c>) and
/// reads bounded specification files safely from disk.
/// </summary>
internal static class McpArgumentParser
{
    private const int MaxSpecFileBytes = 2 * 1024 * 1024;

    public static bool TryRejectUnknownProperties(JsonElement obj, ImmutableArray<string> allowed, out string? error)
    {
        error = null;
        if (obj.ValueKind != JsonValueKind.Object)
        {
            return true;
        }

        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (!allowed.Contains(prop.Name, StringComparer.Ordinal))
            {
                error = $"Unexpected argument '{prop.Name}'. Allowed arguments: {string.Join(", ", allowed)}.";
                return false;
            }
        }

        return true;
    }

    public static bool TryReadRequiredString(JsonElement obj, string property, out string value, out string error)
    {
        value = string.Empty;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(property, out JsonElement prop))
        {
            error = $"Missing required string argument '{property}'.";
            return false;
        }

        if (prop.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.GetString()))
        {
            error = $"Argument '{property}' must be a non-empty string.";
            return false;
        }

        value = prop.GetString() ?? string.Empty;
        error = string.Empty;
        return true;
    }

    public static bool TryGetOptionalString(JsonElement obj, string property, out string? value, out string? error)
    {
        value = null;
        error = null;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(property, out JsonElement prop))
        {
            return false;
        }

        if (prop.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.GetString()))
        {
            error = $"Argument '{property}' must be a non-empty string.";
            return false;
        }

        value = prop.GetString();
        return true;
    }

    public static bool TryReadOptionalBool(JsonElement obj, string property, out bool value, out string? error)
    {
        value = false;
        error = null;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(property, out JsonElement prop))
        {
            return true;
        }

        if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            error = $"Argument '{property}' must be a boolean.";
            return false;
        }

        value = prop.GetBoolean();
        return true;
    }

    public static bool TryReadOptionalOverflow(JsonElement obj, out OverflowMode? mode, out string? error)
    {
        mode = null;
        error = null;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty("overflow", out JsonElement prop))
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = "Argument 'overflow' must be one of: unbounded, checked, bv.";
            return false;
        }

        string raw = (prop.GetString() ?? string.Empty).Trim().ToLowerInvariant();
        mode = raw switch
        {
            "unbounded" => OverflowMode.Unbounded,
            "checked" => OverflowMode.Checked,
            "bv" => OverflowMode.BitVec,
            _ => null,
        };

        if (mode is null)
        {
            error = $"Unknown overflow mode '{raw}'. Expected one of: unbounded, checked, bv.";
            return false;
        }

        return true;
    }

    public static bool TryReadOptionalSeed(JsonElement obj, out ulong? seed, out string? error)
    {
        seed = null;
        error = null;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty("seed", out JsonElement prop))
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetUInt64(out ulong parsed))
        {
            error = "Argument 'seed' must be a non-negative integer.";
            return false;
        }

        seed = parsed;
        return true;
    }

    public static bool TryReadFunctionFilter(JsonElement obj, out HashSet<string>? filter, out string? error)
    {
        filter = null;
        error = null;
        if (obj.ValueKind != JsonValueKind.Object)
        {
            return true;
        }

        var collected = new HashSet<string>(StringComparer.Ordinal);
        if (obj.TryGetProperty("function", out JsonElement single))
        {
            if (single.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(single.GetString()))
            {
                error = "Argument 'function' must be a non-empty string.";
                return false;
            }

            collected.Add((single.GetString() ?? string.Empty).Trim());
        }

        if (obj.TryGetProperty("functions", out JsonElement list))
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
            {
                error = "Argument 'functions' must be a non-empty array of strings.";
                return false;
            }

            foreach (JsonElement item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                {
                    error = "Every entry in 'functions' must be a non-empty string.";
                    return false;
                }

                collected.Add((item.GetString() ?? string.Empty).Trim());
            }
        }

        filter = collected.Count > 0 ? collected : null;
        return true;
    }

    public static bool TryResolveFullPath(string rawPath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(rawPath);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static bool TryReadBoundedTextFile(string fullPath, out string? content, out string? error)
    {
        content = null;
        error = null;
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                error = $"Spec file not found: {fullPath}";
                return false;
            }

            if (info.Length > MaxSpecFileBytes)
            {
                error = $"Spec file exceeds maximum allowed size ({MaxSpecFileBytes} bytes): {fullPath}";
                return false;
            }

            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] buffer = new byte[MaxSpecFileBytes + 1];
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            if (totalRead > MaxSpecFileBytes)
            {
                error = $"Spec file exceeds maximum allowed size ({MaxSpecFileBytes} bytes): {fullPath}";
                return false;
            }

            content = Encoding.UTF8.GetString(buffer, 0, totalRead);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"Unable to read spec file '{fullPath}': {ex.Message}";
            return false;
        }
    }
}
