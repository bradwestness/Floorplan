using System.Text;
using System.Text.Json;

namespace Floorplan.Tool;

/// <summary>
/// Byte-span JSONC formatting, comment-aware trailing-comma detection, and surgical
/// edit application helpers that preserve comments and unrelated settings byte-for-byte.
/// </summary>
internal static class JsoncPatcher
{
    public readonly record struct ObjectSpan(
        int StartBraceIndex,
        int EndBraceIndex,
        int LastValueEndIndex,
        bool HasProperties,
        string? PropertyIndent);

    public readonly record struct InsertionGeometry(
        int InsertStart,
        int InsertEnd,
        bool CloseBraceOnOwnLine,
        string CloseIndent,
        string MemberIndent);

    public readonly record struct ByteEdit(int Start, int End, byte[] Replacement, int Order);

    public static void QueueObjectInsertion(
        ReadOnlySpan<byte> utf8,
        ObjectSpan obj,
        InsertionGeometry geom,
        string newline,
        string payload,
        List<ByteEdit> edits)
    {
        if (obj.HasProperties && !HasTrailingComma(utf8, obj.LastValueEndIndex, obj.EndBraceIndex))
        {
            edits.Add(new ByteEdit(obj.LastValueEndIndex, obj.LastValueEndIndex, [(byte)','], edits.Count));
        }

        string textToInsert = geom.CloseBraceOnOwnLine
            ? payload + newline
            : string.Concat(newline, payload, newline, geom.CloseIndent);

        edits.Add(new ByteEdit(
            geom.InsertStart,
            geom.InsertEnd,
            Encoding.UTF8.GetBytes(textToInsert),
            edits.Count));
    }

    public static InsertionGeometry ResolveInsertionGeometry(
        ReadOnlySpan<byte> utf8,
        ObjectSpan obj,
        string indentUnit)
    {
        int closeIndentStart = obj.EndBraceIndex;
        while (closeIndentStart > obj.StartBraceIndex && utf8[closeIndentStart - 1] is (byte)' ' or (byte)'\t')
        {
            closeIndentStart--;
        }

        bool closeBraceOnOwnLine = closeIndentStart > obj.StartBraceIndex
            && utf8[closeIndentStart - 1] == (byte)'\n';

        if (closeBraceOnOwnLine)
        {
            string closeIndent = Encoding.UTF8.GetString(utf8[closeIndentStart..obj.EndBraceIndex]);
            string memberIndent = obj.PropertyIndent ?? (closeIndent + indentUnit);
            return new InsertionGeometry(closeIndentStart, closeIndentStart, CloseBraceOnOwnLine: true, closeIndent, memberIndent);
        }

        string openLineIndent = GetLeadingLineIndent(utf8, obj.StartBraceIndex);
        string inlineMemberIndent = obj.PropertyIndent ?? (openLineIndent + indentUnit);
        int trimStart = Math.Max(closeIndentStart, obj.StartBraceIndex + 1);
        if (obj.HasProperties)
        {
            trimStart = Math.Max(trimStart, obj.LastValueEndIndex);
        }

        return new InsertionGeometry(trimStart, obj.EndBraceIndex, CloseBraceOnOwnLine: false, openLineIndent, inlineMemberIndent);
    }

    public static string DetectNewLine(ReadOnlySpan<byte> utf8)
    {
        int lfIndex = utf8.IndexOf((byte)'\n');
        return lfIndex > 0 && utf8[lfIndex - 1] == (byte)'\r' ? "\r\n" : "\n";
    }

    public static string DetectIndentUnit(ReadOnlySpan<byte> utf8, ObjectSpan root)
    {
        if (string.IsNullOrEmpty(root.PropertyIndent))
        {
            return "  ";
        }

        string rootIndent = GetLeadingLineIndent(utf8, root.StartBraceIndex);
        string candidate = root.PropertyIndent.StartsWith(rootIndent, StringComparison.Ordinal)
            ? root.PropertyIndent[rootIndent.Length..]
            : root.PropertyIndent;

        if (candidate.Length > 0 && candidate[0] == '\t')
        {
            return "\t";
        }

        return candidate.Length is >= 2 and <= 8 ? candidate : "  ";
    }

    public static string? TryGetLineIndent(ReadOnlySpan<byte> utf8, int tokenStart)
    {
        int index = tokenStart;
        while (index > 0 && utf8[index - 1] is (byte)' ' or (byte)'\t')
        {
            index--;
        }

        if (index == 0 || utf8[index - 1] == (byte)'\n')
        {
            return Encoding.UTF8.GetString(utf8[index..tokenStart]);
        }

        return null;
    }

    public static string GetLeadingLineIndent(ReadOnlySpan<byte> utf8, int offset)
    {
        int lineStart = offset;
        while (lineStart > 0 && utf8[lineStart - 1] != (byte)'\n')
        {
            lineStart--;
        }

        int indentEnd = lineStart;
        while (indentEnd < utf8.Length && utf8[indentEnd] is (byte)' ' or (byte)'\t')
        {
            indentEnd++;
        }

        return Encoding.UTF8.GetString(utf8[lineStart..indentEnd]);
    }

    public static bool HasTrailingComma(ReadOnlySpan<byte> utf8, int start, int end)
    {
        int i = start;
        while (i < end)
        {
            byte current = utf8[i];
            if (current is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                i++;
            }
            else if (current == (byte)'/' && i + 1 < end && utf8[i + 1] == (byte)'/')
            {
                i = SkipLineComment(utf8, i + 2, end);
            }
            else if (current == (byte)'/' && i + 1 < end && utf8[i + 1] == (byte)'*')
            {
                i = SkipBlockComment(utf8, i + 2, end);
            }
            else
            {
                return current == (byte)',';
            }
        }

        return false;
    }

    public static byte[] ApplyEdits(byte[] utf8, List<ByteEdit> edits)
    {
        edits.Sort(static (a, b) =>
        {
            int startCmp = a.Start.CompareTo(b.Start);
            if (startCmp != 0)
            {
                return startCmp;
            }

            int endCmp = a.End.CompareTo(b.End);
            return endCmp != 0 ? endCmp : a.Order.CompareTo(b.Order);
        });

        int finalLength = utf8.Length;
        foreach (ByteEdit edit in edits)
        {
            finalLength += edit.Replacement.Length - (edit.End - edit.Start);
        }

        byte[] output = new byte[finalLength];
        int srcCursor = 0;
        int dstCursor = 0;

        foreach (ByteEdit edit in edits)
        {
            int unchangedLen = edit.Start - srcCursor;
            if (unchangedLen > 0)
            {
                Buffer.BlockCopy(utf8, srcCursor, output, dstCursor, unchangedLen);
                dstCursor += unchangedLen;
            }

            if (edit.Replacement.Length > 0)
            {
                Buffer.BlockCopy(edit.Replacement, 0, output, dstCursor, edit.Replacement.Length);
                dstCursor += edit.Replacement.Length;
            }

            srcCursor = edit.End;
        }

        int tailLen = utf8.Length - srcCursor;
        if (tailLen > 0)
        {
            Buffer.BlockCopy(utf8, srcCursor, output, dstCursor, tailLen);
        }

        return output;
    }

    private static int SkipLineComment(ReadOnlySpan<byte> utf8, int index, int end)
    {
        while (index < end && utf8[index] != (byte)'\n')
        {
            index++;
        }

        return index;
    }

    private static int SkipBlockComment(ReadOnlySpan<byte> utf8, int index, int end)
    {
        while (index + 1 < end && !(utf8[index] == (byte)'*' && utf8[index + 1] == (byte)'/'))
        {
            index++;
        }

        return Math.Min(index + 2, end);
    }

    public static byte[] ToUtf8Bytes(string rawJson)
    {
        return Encoding.UTF8.GetBytes(rawJson.TrimStart('\uFEFF'));
    }

    public static int Offset(long value) => checked((int)value);

    public static void SkipCompositeValue(ref Utf8JsonReader reader)
    {
        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
        {
            reader.Skip();
        }
    }
}
