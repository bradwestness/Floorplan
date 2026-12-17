using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Floorplan.Tool;

/// <summary>
/// Creates and surgically patches <c>.mcp.json</c> (JSON / JSONC) to register the
/// Floorplan MCP verification oracle (<c>dotnet fp mcp</c>) while preserving user comments,
/// formatting, line endings, and unrelated MCP servers byte-for-byte.
/// </summary>
internal static class McpConfigMerger
{
    public const string McpServersKey = "mcpServers";
    public const string ServersKey = "servers";
    public const string FloorplanServerKey = "floorplan";
    public const string ServerCommand = "dotnet";

    private static readonly string[] ExpectedArgs = ["fp", "mcp"];

    private static readonly JsonReaderOptions JsoncReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public enum MergeOutcome
    {
        Updated,
        Unchanged,
        Exists,
        SkippedInvalidJson,
        SkippedUnexpectedServersType,
    }

    public readonly record struct MergeResult(MergeOutcome Outcome, string? UpdatedContent);

    public static string BuildFreshConfigJson()
    {
        var fresh = new JsonObject
        {
            [McpServersKey] = new JsonObject
            {
                [FloorplanServerKey] = new JsonObject
                {
                    ["command"] = ServerCommand,
                    ["args"] = new JsonArray("fp", "mcp"),
                },
            },
        };
        return fresh.ToJsonString(WriteJsonOptions) + "\n";
    }

    public static MergeResult Merge(string rawJson, bool sync)
    {
        byte[] utf8 = JsoncPatcher.ToUtf8Bytes(rawJson);
        if (!TryScanDocument(utf8, out DocumentScan scan))
        {
            return new MergeResult(MergeOutcome.SkippedInvalidJson, UpdatedContent: null);
        }

        McpContainerTarget target = CliRoutingRules.DecideMcpContainer(
            hasMcpServersObj: scan.McpServers is not null,
            hasMcpServersBadType: scan.McpServersHasInvalidType,
            hasServersObj: scan.Servers is not null,
            hasServersBadType: scan.ServersHasInvalidType);

        if (target == McpContainerTarget.Invalid)
        {
            return new MergeResult(MergeOutcome.SkippedUnexpectedServersType, UpdatedContent: null);
        }

        string newline = JsoncPatcher.DetectNewLine(utf8);
        string indentUnit = JsoncPatcher.DetectIndentUnit(utf8, scan.Root);
        var edits = new List<JsoncPatcher.ByteEdit>();

        if (target is McpContainerTarget.McpServers or McpContainerTarget.Servers)
        {
            ServersScan container = target == McpContainerTarget.McpServers
                ? scan.McpServers.GetValueOrDefault()
                : scan.Servers.GetValueOrDefault();
            if (QueueContainerUpdate(utf8, container, indentUnit, newline, sync, edits) is { } earlyOutcome)
            {
                return new MergeResult(earlyOutcome, UpdatedContent: null);
            }
        }
        else
        {
            QueueRootContainerInsertion(utf8, scan.Root, indentUnit, newline, edits);
        }

        if (edits.Count == 0)
        {
            return new MergeResult(MergeOutcome.Unchanged, UpdatedContent: null);
        }

        byte[] updatedBytes = JsoncPatcher.ApplyEdits(utf8, edits);
        return new MergeResult(MergeOutcome.Updated, Encoding.UTF8.GetString(updatedBytes));
    }

    private static MergeOutcome? QueueContainerUpdate(
        ReadOnlySpan<byte> utf8,
        ServersScan container,
        string indentUnit,
        string newline,
        bool sync,
        List<JsoncPatcher.ByteEdit> edits)
    {
        if (container.HasFloorplanEntry)
        {
            ManagedFileAction action = CliRoutingRules.DecideManagedFileAction(
                fileExists: true,
                contentMatches: container.FloorplanEntryMatches,
                syncRequested: sync);

            if (action == ManagedFileAction.Unchanged)
            {
                return MergeOutcome.Unchanged;
            }

            if (action == ManagedFileAction.KeepExisting)
            {
                return MergeOutcome.Exists;
            }

            string entryIndent = container.FloorplanPropertyIndent
                ?? JsoncPatcher.ResolveInsertionGeometry(utf8, container.Span, indentUnit).MemberIndent;
            string replacement = BuildServerObjectLiteral(entryIndent, indentUnit, newline);
            edits.Add(new JsoncPatcher.ByteEdit(
                container.FloorplanValueStart,
                container.FloorplanValueEnd,
                Encoding.UTF8.GetBytes(replacement),
                edits.Count));
            return null;
        }

        JsoncPatcher.InsertionGeometry geom = JsoncPatcher.ResolveInsertionGeometry(utf8, container.Span, indentUnit);
        string entry = $"{geom.MemberIndent}\"{FloorplanServerKey}\": {BuildServerObjectLiteral(geom.MemberIndent, indentUnit, newline)}";
        JsoncPatcher.QueueObjectInsertion(utf8, container.Span, geom, newline, entry, edits);
        return null;
    }

    private static void QueueRootContainerInsertion(
        ReadOnlySpan<byte> utf8,
        JsoncPatcher.ObjectSpan root,
        string indentUnit,
        string newline,
        List<JsoncPatcher.ByteEdit> edits)
    {
        JsoncPatcher.InsertionGeometry geom = JsoncPatcher.ResolveInsertionGeometry(utf8, root, indentUnit);
        string innerIndent = geom.MemberIndent + indentUnit;
        string block = $"{geom.MemberIndent}\"{McpServersKey}\": {{{newline}"
            + $"{innerIndent}\"{FloorplanServerKey}\": {BuildServerObjectLiteral(innerIndent, indentUnit, newline)}{newline}"
            + $"{geom.MemberIndent}}}";
        JsoncPatcher.QueueObjectInsertion(utf8, root, geom, newline, block, edits);
    }

    private static string BuildServerObjectLiteral(string entryIndent, string indentUnit, string newline)
    {
        string prop = entryIndent + indentUnit;
        string item = prop + indentUnit;
        return $"{{{newline}{prop}\"command\": \"{ServerCommand}\",{newline}"
            + $"{prop}\"args\": [{newline}{item}\"fp\",{newline}{item}\"mcp\"{newline}{prop}]{newline}{entryIndent}}}";
    }

    private static bool TryScanDocument(ReadOnlySpan<byte> utf8, out DocumentScan scan)
    {
        scan = default;
        try
        {
            var reader = new Utf8JsonReader(utf8, JsoncReaderOptions);
            return reader.Read()
                && reader.TokenType == JsonTokenType.StartObject
                && TryScanRootObject(utf8, ref reader, out scan);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryScanRootObject(ReadOnlySpan<byte> utf8, ref Utf8JsonReader reader, out DocumentScan scan)
    {
        scan = default;
        int rootStart = JsoncPatcher.Offset(reader.TokenStartIndex);
        int rootLastValueEnd = -1;
        bool rootHasProps = false;
        string? rootPropIndent = null;
        ServersScan? mcpServers = null;
        bool mcpServersInvalid = false;
        ServersScan? servers = null;
        bool serversInvalid = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                int rootEnd = JsoncPatcher.Offset(reader.TokenStartIndex);
                if (reader.Read())
                {
                    return false;
                }

                var rootSpan = new JsoncPatcher.ObjectSpan(rootStart, rootEnd, rootLastValueEnd, rootHasProps, rootPropIndent);
                scan = new DocumentScan(rootSpan, mcpServers, mcpServersInvalid, servers, serversInvalid);
                return true;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return false;
            }

            rootPropIndent ??= JsoncPatcher.TryGetLineIndent(utf8, JsoncPatcher.Offset(reader.TokenStartIndex));
            string propertyName = reader.GetString() ?? string.Empty;
            if (!reader.Read())
            {
                return false;
            }

            if (string.Equals(propertyName, McpServersKey, StringComparison.Ordinal))
            {
                if (!TryReadContainerProperty(utf8, ref reader, out mcpServers, out mcpServersInvalid))
                {
                    return false;
                }
            }
            else if (string.Equals(propertyName, ServersKey, StringComparison.Ordinal))
            {
                if (!TryReadContainerProperty(utf8, ref reader, out servers, out serversInvalid))
                {
                    return false;
                }
            }
            else
            {
                JsoncPatcher.SkipCompositeValue(ref reader);
            }

            rootLastValueEnd = JsoncPatcher.Offset(reader.BytesConsumed);
            rootHasProps = true;
        }

        return false;
    }

    private static bool TryReadContainerProperty(
        ReadOnlySpan<byte> utf8,
        ref Utf8JsonReader reader,
        out ServersScan? container,
        out bool invalidType)
    {
        if (reader.TokenType == JsonTokenType.StartObject)
        {
            if (!TryScanServersObject(utf8, ref reader, out ServersScan parsed))
            {
                container = null;
                invalidType = false;
                return false;
            }

            container = parsed;
            invalidType = false;
            return true;
        }

        JsoncPatcher.SkipCompositeValue(ref reader);
        container = null;
        invalidType = true;
        return true;
    }

    private static bool TryScanServersObject(ReadOnlySpan<byte> utf8, ref Utf8JsonReader reader, out ServersScan servers)
    {
        servers = default;
        int startBrace = JsoncPatcher.Offset(reader.TokenStartIndex);
        int lastValueEnd = -1;
        bool hasProps = false;
        string? propIndent = null;
        bool hasFloorplan = false;
        bool floorplanMatches = false;
        int floorplanStart = -1;
        int floorplanEnd = -1;
        string? floorplanIndent = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                var span = new JsoncPatcher.ObjectSpan(startBrace, JsoncPatcher.Offset(reader.TokenStartIndex), lastValueEnd, hasProps, propIndent);
                servers = new ServersScan(span, hasFloorplan, floorplanMatches, floorplanStart, floorplanEnd, floorplanIndent);
                return true;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return false;
            }

            string? lineIndent = JsoncPatcher.TryGetLineIndent(utf8, JsoncPatcher.Offset(reader.TokenStartIndex));
            propIndent ??= lineIndent;
            string key = reader.GetString() ?? string.Empty;
            if (!reader.Read())
            {
                return false;
            }

            bool isFloorplan = string.Equals(key, FloorplanServerKey, StringComparison.Ordinal);
            int valueStart = JsoncPatcher.Offset(reader.TokenStartIndex);
            bool matches = false;
            if (isFloorplan && reader.TokenType == JsonTokenType.StartObject)
            {
                if (!TryCheckFloorplanEntry(ref reader, out matches))
                {
                    return false;
                }
            }
            else
            {
                JsoncPatcher.SkipCompositeValue(ref reader);
            }

            int valueEnd = JsoncPatcher.Offset(reader.BytesConsumed);
            if (isFloorplan)
            {
                hasFloorplan = true;
                floorplanMatches = matches;
                floorplanStart = valueStart;
                floorplanEnd = valueEnd;
                floorplanIndent = lineIndent;
            }

            lastValueEnd = valueEnd;
            hasProps = true;
        }

        return false;
    }

    private static bool TryCheckFloorplanEntry(ref Utf8JsonReader reader, out bool matches)
    {
        matches = false;
        int commandCount = 0;
        bool commandMatches = false;
        int argsCount = 0;
        bool argsMatches = false;
        bool hasExtra = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                matches = commandCount == 1 && commandMatches && argsCount == 1 && argsMatches && !hasExtra;
                return true;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return false;
            }

            string prop = reader.GetString() ?? string.Empty;
            if (!reader.Read())
            {
                return false;
            }

            if (string.Equals(prop, "command", StringComparison.Ordinal))
            {
                commandCount++;
                commandMatches = reader.TokenType == JsonTokenType.String
                    && string.Equals(reader.GetString(), ServerCommand, StringComparison.Ordinal);
                JsoncPatcher.SkipCompositeValue(ref reader);
            }
            else if (string.Equals(prop, "args", StringComparison.Ordinal))
            {
                argsCount++;
                if (reader.TokenType == JsonTokenType.StartArray)
                {
                    if (!TryCheckExpectedArgsArray(ref reader, out argsMatches))
                    {
                        return false;
                    }
                }
                else
                {
                    argsMatches = false;
                    JsoncPatcher.SkipCompositeValue(ref reader);
                }
            }
            else
            {
                hasExtra = true;
                JsoncPatcher.SkipCompositeValue(ref reader);
            }
        }

        return false;
    }

    private static bool TryCheckExpectedArgsArray(ref Utf8JsonReader reader, out bool matches)
    {
        matches = false;
        int index = 0;
        bool allEqual = true;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                matches = allEqual && index == ExpectedArgs.Length;
                return true;
            }

            if (reader.TokenType != JsonTokenType.String
                || index >= ExpectedArgs.Length
                || !string.Equals(reader.GetString(), ExpectedArgs[index], StringComparison.Ordinal))
            {
                allEqual = false;
                JsoncPatcher.SkipCompositeValue(ref reader);
            }

            index++;
        }

        return false;
    }

    private readonly record struct ServersScan(
        JsoncPatcher.ObjectSpan Span,
        bool HasFloorplanEntry,
        bool FloorplanEntryMatches,
        int FloorplanValueStart,
        int FloorplanValueEnd,
        string? FloorplanPropertyIndent);

    private readonly record struct DocumentScan(
        JsoncPatcher.ObjectSpan Root,
        ServersScan? McpServers,
        bool McpServersHasInvalidType,
        ServersScan? Servers,
        bool ServersHasInvalidType);
}
