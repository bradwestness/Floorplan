using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Floorplan.Tool;

/// <summary>
/// Creates and surgically patches <c>.vscode/settings.json</c> (JSONC) to enable Floorplan
/// <c>*.cs.v.md</c> file nesting while preserving user comments, formatting, line endings,
/// duplicate keys, and unrelated settings byte-for-byte.
/// </summary>
internal static class VsCodeSettingsMerger
{
    public const string NestingEnabledKey = "explorer.fileNesting.enabled";
    public const string NestingPatternsKey = "explorer.fileNesting.patterns";
    public const string SpecPatternKey = "*.cs.v.md";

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
        SkippedUnexpectedPatternsType,
    }

    public readonly record struct MergeResult(MergeOutcome Outcome, string? UpdatedContent);

    public static string BuildFreshSettingsJson()
    {
        var fresh = new JsonObject
        {
            [NestingEnabledKey] = true,
            [NestingPatternsKey] = new JsonObject
            {
                [SpecPatternKey] = FloorplanGuide.VsCodeFileNestingValue,
            },
        };
        return fresh.ToJsonString(WriteJsonOptions) + "\n";
    }

    public static MergeResult Merge(string rawJson, bool sync)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(rawJson);
        if (!TryScanDocument(utf8, out DocumentScan scan))
        {
            return new MergeResult(MergeOutcome.SkippedInvalidJson, UpdatedContent: null);
        }

        if (scan.PatternsHasInvalidType)
        {
            return new MergeResult(MergeOutcome.SkippedUnexpectedPatternsType, UpdatedContent: null);
        }

        string newline = JsoncPatcher.DetectNewLine(utf8);
        string serializedSpecValue = JsonSerializer.Serialize(FloorplanGuide.VsCodeFileNestingValue, WriteJsonOptions);
        string indentUnit = JsoncPatcher.DetectIndentUnit(utf8, scan.Root);
        var edits = new List<JsoncPatcher.ByteEdit>();

        if (scan.Patterns is { } patterns)
        {
            if (patterns.HasSpecPattern)
            {
                bool matches = string.Equals(
                    patterns.SpecPatternValue,
                    FloorplanGuide.VsCodeFileNestingValue,
                    StringComparison.Ordinal);
                ManagedFileAction action = CliRoutingRules.DecideManagedFileAction(fileExists: true, matches, sync);

                if (action == ManagedFileAction.KeepExisting)
                {
                    return new MergeResult(MergeOutcome.Exists, UpdatedContent: null);
                }

                if (action == ManagedFileAction.Update)
                {
                    edits.Add(new JsoncPatcher.ByteEdit(
                        patterns.SpecValueStart,
                        patterns.SpecValueEnd,
                        Encoding.UTF8.GetBytes(serializedSpecValue),
                        edits.Count));
                }
            }
            else
            {
                JsoncPatcher.InsertionGeometry geom = JsoncPatcher.ResolveInsertionGeometry(utf8, patterns.Span, indentUnit);
                string entry = $"{geom.MemberIndent}\"{SpecPatternKey}\": {serializedSpecValue}";
                JsoncPatcher.QueueObjectInsertion(utf8, patterns.Span, geom, newline, entry, edits);
            }
        }

        QueueRootInsertions(utf8, scan, indentUnit, newline, serializedSpecValue, edits);

        if (edits.Count == 0)
        {
            return new MergeResult(MergeOutcome.Unchanged, UpdatedContent: null);
        }

        byte[] updatedBytes = JsoncPatcher.ApplyEdits(utf8, edits);
        return new MergeResult(MergeOutcome.Updated, Encoding.UTF8.GetString(updatedBytes));
    }

    private static void QueueRootInsertions(
        ReadOnlySpan<byte> utf8,
        DocumentScan scan,
        string indentUnit,
        string newline,
        string serializedSpecValue,
        List<JsoncPatcher.ByteEdit> edits)
    {
        bool needEnabled = !scan.HasEnabled;
        bool needPatterns = scan.Patterns is null;
        if (!needEnabled && !needPatterns)
        {
            return;
        }

        JsoncPatcher.InsertionGeometry geom = JsoncPatcher.ResolveInsertionGeometry(utf8, scan.Root, indentUnit);
        string memberIndent = geom.MemberIndent;
        string patternsBlock = string.Concat(
            memberIndent,
            $"\"{NestingPatternsKey}\": {{",
            newline,
            memberIndent,
            indentUnit,
            $"\"{SpecPatternKey}\": {serializedSpecValue}",
            newline,
            memberIndent,
            "}");

        string payload = (needEnabled, needPatterns) switch
        {
            (true, true) => $"{memberIndent}\"{NestingEnabledKey}\": true,{newline}{patternsBlock}",
            (true, false) => $"{memberIndent}\"{NestingEnabledKey}\": true",
            (false, true) => patternsBlock,
            _ => string.Empty,
        };

        JsoncPatcher.QueueObjectInsertion(utf8, scan.Root, geom, newline, payload, edits);
    }

    private static bool TryScanDocument(ReadOnlySpan<byte> utf8, out DocumentScan scan)
    {
        scan = default;
        try
        {
            var reader = new Utf8JsonReader(utf8, JsoncReaderOptions);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            int rootStart = Offset(reader.TokenStartIndex);
            int rootLastValueEnd = -1;
            bool rootHasProperties = false;
            string? rootPropertyIndent = null;
            bool hasEnabled = false;
            bool patternsHasInvalidType = false;
            PatternsScan? patternsScan = null;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    int rootEnd = Offset(reader.TokenStartIndex);
                    if (reader.Read())
                    {
                        return false;
                    }

                    var rootSpan = new JsoncPatcher.ObjectSpan(
                        rootStart,
                        rootEnd,
                        rootLastValueEnd,
                        rootHasProperties,
                        rootPropertyIndent);
                    scan = new DocumentScan(rootSpan, hasEnabled, patternsHasInvalidType, patternsScan);
                    return true;
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return false;
                }

                rootPropertyIndent ??= JsoncPatcher.TryGetLineIndent(utf8, Offset(reader.TokenStartIndex));
                string propertyName = reader.GetString() ?? string.Empty;

                if (!reader.Read())
                {
                    return false;
                }

                if (string.Equals(propertyName, NestingPatternsKey, StringComparison.Ordinal))
                {
                    if (reader.TokenType == JsonTokenType.StartObject)
                    {
                        if (!TryScanPatternsObject(utf8, ref reader, out PatternsScan parsedPatterns))
                        {
                            return false;
                        }

                        patternsScan = parsedPatterns;
                        patternsHasInvalidType = false;
                    }
                    else
                    {
                        SkipCompositeValue(ref reader);
                        patternsScan = null;
                        patternsHasInvalidType = true;
                    }
                }
                else
                {
                    if (string.Equals(propertyName, NestingEnabledKey, StringComparison.Ordinal))
                    {
                        hasEnabled = true;
                    }

                    SkipCompositeValue(ref reader);
                }

                rootLastValueEnd = Offset(reader.BytesConsumed);
                rootHasProperties = true;
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryScanPatternsObject(
        ReadOnlySpan<byte> utf8,
        ref Utf8JsonReader reader,
        out PatternsScan patterns)
    {
        patterns = default;
        int startBrace = Offset(reader.TokenStartIndex);
        int lastValueEnd = -1;
        bool hasProperties = false;
        string? propertyIndent = null;
        bool hasSpecPattern = false;
        int specValueStart = -1;
        int specValueEnd = -1;
        string? specPatternValue = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                var span = new JsoncPatcher.ObjectSpan(
                    startBrace,
                    Offset(reader.TokenStartIndex),
                    lastValueEnd,
                    hasProperties,
                    propertyIndent);
                patterns = new PatternsScan(span, hasSpecPattern, specValueStart, specValueEnd, specPatternValue);
                return true;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                return false;
            }

            propertyIndent ??= JsoncPatcher.TryGetLineIndent(utf8, Offset(reader.TokenStartIndex));
            string key = reader.GetString() ?? string.Empty;

            if (!reader.Read())
            {
                return false;
            }

            bool isSpecPattern = string.Equals(key, SpecPatternKey, StringComparison.Ordinal);
            int valueStart = Offset(reader.TokenStartIndex);
            string? stringValue = isSpecPattern && reader.TokenType == JsonTokenType.String
                ? reader.GetString()
                : null;
            SkipCompositeValue(ref reader);
            int valueEnd = Offset(reader.BytesConsumed);

            if (isSpecPattern)
            {
                hasSpecPattern = true;
                specValueStart = valueStart;
                specValueEnd = valueEnd;
                specPatternValue = stringValue;
            }

            lastValueEnd = valueEnd;
            hasProperties = true;
        }

        return false;
    }

    private static int Offset(long value) => checked((int)value);

    private static void SkipCompositeValue(ref Utf8JsonReader reader)
    {
        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
        {
            reader.Skip();
        }
    }

    private readonly record struct PatternsScan(
        JsoncPatcher.ObjectSpan Span,
        bool HasSpecPattern,
        int SpecValueStart,
        int SpecValueEnd,
        string? SpecPatternValue);

    private readonly record struct DocumentScan(
        JsoncPatcher.ObjectSpan Root,
        bool HasEnabled,
        bool PatternsHasInvalidType,
        PatternsScan? Patterns);
}
