using System.Globalization;
using Floorplan.Spec;

namespace Floorplan.Verification;

/// <summary>
/// Helpers for SMT-LIB2 fixed-width signed two's-complement bit-vectors (<c>(_ BitVec 32)</c> and <c>(_ BitVec 64)</c>).
/// </summary>
public static class BitVecSmt
{
    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="mode"/> is <see cref="OverflowMode.BitVec"/>.
    /// </summary>
    /// <param name="mode">Configured overflow mode.</param>
    /// <returns><see langword="true"/> for bit-vector mode; otherwise <see langword="false"/>.</returns>
    public static bool IsBitVec(OverflowMode mode) => mode == OverflowMode.BitVec;

    /// <summary>
    /// Returns the SMT-LIB2 sort name for a fixed-width bit-vector (<c>(_ BitVec 32)</c> or <c>(_ BitVec 64)</c>).
    /// </summary>
    /// <param name="width">Bit width (32 or 64).</param>
    /// <returns>SMT-LIB2 bit-vector sort string.</returns>
    public static string SortName(int width)
    {
        ValidateWidth(width);
        return $"(_ BitVec {width})";
    }

    /// <summary>
    /// Formats a signed decimal integer value as a fixed-width SMT-LIB2 hexadecimal bit-vector literal,
    /// rejecting values outside the signed range of <paramref name="width"/>.
    /// </summary>
    /// <param name="value">Signed integer value.</param>
    /// <param name="width">Bit width (32 or 64).</param>
    /// <returns>Hexadecimal bit-vector literal (<c>#x...</c>).</returns>
    public static string FormatLiteral(long value, int width)
    {
        ValidateWidth(width);
        if (width == 32)
        {
            if (value < int.MinValue || value > int.MaxValue)
            {
                throw new NotSupportedException(
                    $"Signed integer literal '{value}' is outside Int32 range for 'Overflow: bv' (use a hex literal like '0x...' for unsigned bit patterns).");
            }

            uint bits = unchecked((uint)(int)value);
            return $"#x{bits:x8}";
        }

        ulong bits64 = unchecked((ulong)value);
        return $"#x{bits64:x16}";
    }

    /// <summary>
    /// Formats an unsigned hexadecimal bit-pattern literal as a fixed-width SMT-LIB2 bit-vector literal.
    /// </summary>
    /// <param name="value">Unsigned bit-pattern value.</param>
    /// <param name="width">Bit width (32 or 64).</param>
    /// <returns>Hexadecimal bit-vector literal (<c>#x...</c>).</returns>
    public static string FormatHexLiteral(ulong value, int width)
    {
        ValidateWidth(width);
        if (width == 32)
        {
            if (value > uint.MaxValue)
            {
                throw new NotSupportedException($"Hexadecimal literal '0x{value:x}' exceeds 32-bit width for 'Overflow: bv'.");
            }

            return $"#x{checked((uint)value):x8}";
        }

        return $"#x{value:x16}";
    }

    /// <summary>
    /// Returns the C# shift-count mask literal (<c>#x0000001f</c> for 32-bit, <c>#x000000000000003f</c> for 64-bit).
    /// </summary>
    /// <param name="width">Bit width (32 or 64).</param>
    /// <returns>Bit-vector shift mask literal.</returns>
    public static string ShiftMask(int width) => FormatLiteral(width - 1, width);

    /// <summary>
    /// Returns the zero literal for the given bit-vector width.
    /// </summary>
    /// <param name="width">Bit width (32 or 64).</param>
    /// <returns>Bit-vector zero literal.</returns>
    public static string Zero(int width) => FormatLiteral(0, width);

    /// <summary>
    /// Returns the signed minimum value literal (<c>int.MinValue</c> or <c>long.MinValue</c>) for the given width.
    /// </summary>
    /// <param name="width">Bit width (32 or 64).</param>
    /// <returns>Bit-vector signed minimum literal.</returns>
    public static string SignedMinValue(int width) => FormatLiteral(width == 32 ? int.MinValue : long.MinValue, width);

    /// <summary>
    /// Returns the <c>-1</c> literal for the given bit-vector width.
    /// </summary>
    /// <param name="width">Bit width (32 or 64).</param>
    /// <returns>Bit-vector <c>-1</c> literal.</returns>
    public static string MinusOne(int width) => FormatLiteral(-1, width);

    /// <summary>
    /// Encodes a unary contract operator over a bit-vector operand.
    /// </summary>
    /// <param name="op">Unary contract operator.</param>
    /// <param name="innerSmt">Encoded inner SMT-LIB2 operand.</param>
    /// <returns>SMT-LIB2 expression string.</returns>
    public static string EncodeUnary(ContractUnaryOp op, string innerSmt)
    {
        return op switch
        {
            ContractUnaryOp.Negate => $"(bvneg {innerSmt})",
            ContractUnaryOp.BitNot => $"(bvnot {innerSmt})",
            _ => throw new NotSupportedException($"Unary operator '{op}' is not supported on bit-vectors."),
        };
    }

    /// <summary>
    /// Encodes a binary contract operator over fixed-width bit-vector operands matching C# two's-complement semantics.
    /// </summary>
    /// <param name="op">Binary contract operator.</param>
    /// <param name="leftSmt">Encoded left operand.</param>
    /// <param name="rightSmt">Encoded right operand.</param>
    /// <param name="width">Bit width (32 or 64).</param>
    /// <returns>SMT-LIB2 expression string.</returns>
    public static string EncodeBinary(ContractBinaryOp op, string leftSmt, string rightSmt, int width)
    {
        ValidateWidth(width);
        return op switch
        {
            ContractBinaryOp.Add => $"(bvadd {leftSmt} {rightSmt})",
            ContractBinaryOp.Subtract => $"(bvsub {leftSmt} {rightSmt})",
            ContractBinaryOp.Multiply => $"(bvmul {leftSmt} {rightSmt})",
            ContractBinaryOp.Divide => $"(bvsdiv {leftSmt} {rightSmt})",
            ContractBinaryOp.Modulo => $"(bvsrem {leftSmt} {rightSmt})",
            ContractBinaryOp.BitAnd => $"(bvand {leftSmt} {rightSmt})",
            ContractBinaryOp.BitOr => $"(bvor {leftSmt} {rightSmt})",
            ContractBinaryOp.BitXor => $"(bvxor {leftSmt} {rightSmt})",
            ContractBinaryOp.ShiftLeft => $"(bvshl {leftSmt} (bvand {rightSmt} {ShiftMask(width)}))",
            ContractBinaryOp.ShiftRight => $"(bvashr {leftSmt} (bvand {rightSmt} {ShiftMask(width)}))",
            ContractBinaryOp.UnsignedShiftRight => $"(bvlshr {leftSmt} (bvand {rightSmt} {ShiftMask(width)}))",
            ContractBinaryOp.Equal => $"(= {leftSmt} {rightSmt})",
            ContractBinaryOp.NotEqual => $"(not (= {leftSmt} {rightSmt}))",
            ContractBinaryOp.LessThan => $"(bvslt {leftSmt} {rightSmt})",
            ContractBinaryOp.LessOrEqual => $"(bvsle {leftSmt} {rightSmt})",
            ContractBinaryOp.GreaterThan => $"(bvsgt {leftSmt} {rightSmt})",
            ContractBinaryOp.GreaterOrEqual => $"(bvsge {leftSmt} {rightSmt})",
            _ => throw new NotSupportedException($"Binary operator '{op}' is not supported on bit-vectors."),
        };
    }

    /// <summary>
    /// Decodes a Z3 bit-vector model literal (<c>#x...</c>, <c>#b...</c>, or <c>(_ bvN 32|64)</c>) into a signed decimal string.
    /// </summary>
    /// <param name="raw">Raw Z3 model literal.</param>
    /// <param name="decoded">Signed decimal string when decoded.</param>
    /// <returns><see langword="true"/> if <paramref name="raw"/> was a 32-bit or 64-bit bit-vector literal.</returns>
    public static bool TryDecodeModelValue(string raw, out string decoded)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (raw.StartsWith("#x", StringComparison.OrdinalIgnoreCase))
        {
            string hex = raw[2..];
            if (hex.Length == 8 && uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint u32))
            {
                decoded = unchecked((int)u32).ToString(CultureInfo.InvariantCulture);
                return true;
            }

            if (hex.Length == 16 && ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong u64))
            {
                decoded = unchecked((long)u64).ToString(CultureInfo.InvariantCulture);
                return true;
            }
        }
        else if (raw.StartsWith("#b", StringComparison.OrdinalIgnoreCase))
        {
            string bits = raw[2..];
            if (bits.Length == 32 && TryParseBinary64(bits, out ulong u32Bits))
            {
                decoded = unchecked((int)(uint)u32Bits).ToString(CultureInfo.InvariantCulture);
                return true;
            }

            if (bits.Length == 64 && TryParseBinary64(bits, out ulong u64Bits))
            {
                decoded = unchecked((long)u64Bits).ToString(CultureInfo.InvariantCulture);
                return true;
            }
        }
        else if (TryDecodeIndexedBitVec(raw, out decoded))
        {
            return true;
        }

        decoded = raw;
        return false;
    }

    private static bool TryDecodeIndexedBitVec(string raw, out string decoded)
    {
        decoded = raw;
        if (!raw.StartsWith("(_ bv", StringComparison.Ordinal) || !raw.EndsWith(')'))
        {
            return false;
        }

        string body = raw["(_ bv".Length..^1].Trim();
        int space = body.IndexOf(' ', StringComparison.Ordinal);
        if (space <= 0)
        {
            return false;
        }

        string digits = body[..space];
        string widthText = body[(space + 1)..].Trim();
        if (widthText == "32" && uint.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out uint u32))
        {
            decoded = unchecked((int)u32).ToString(CultureInfo.InvariantCulture);
            return true;
        }

        if (widthText == "64" && ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out ulong u64))
        {
            decoded = unchecked((long)u64).ToString(CultureInfo.InvariantCulture);
            return true;
        }

        return false;
    }

    private static bool TryParseBinary64(string bits, out ulong result)
    {
        result = 0;
        foreach (char ch in bits)
        {
            if (ch is not ('0' or '1'))
            {
                return false;
            }

            result = (result << 1) | (ch == '1' ? 1UL : 0UL);
        }

        return true;
    }

    internal static string FormatNegatedLiteral(long value, int width)
    {
        if (width == 32 && value == 2147483648L)
        {
            return SignedMinValue(32);
        }

        if (value == long.MinValue)
        {
            return width == 64
                ? SignedMinValue(64)
                : throw new NotSupportedException("Integer literal '-(-9223372036854775808)' exceeds signed 32-bit range.");
        }

        return FormatLiteral(checked(-value), width);
    }

    internal static string AdjustIdentifierWidth(string name, int actualWidth, int expectWidth, bool hasBitVecInventory)
    {
        if (actualWidth == 0 && hasBitVecInventory)
        {
            throw new NotSupportedException(
                $"Identifier '{name}' is not a bit-vector and cannot be mixed into a {expectWidth}-bit bit-vector expression.");
        }

        if (actualWidth == 32 && expectWidth == 64)
        {
            return $"((_ sign_extend 32) {name})";
        }

        if (actualWidth > 0 && actualWidth != expectWidth)
        {
            throw new NotSupportedException(
                $"Cannot implicitly narrow {actualWidth}-bit identifier '{name}' to a {expectWidth}-bit bit-vector expression.");
        }

        return name;
    }

    internal static bool IsBitVecArithmeticOrBitwiseOp(ContractBinaryOp op)
    {
        return IsBitwiseBinaryOp(op)
            || op is ContractBinaryOp.Add
                or ContractBinaryOp.Subtract
                or ContractBinaryOp.Multiply
                or ContractBinaryOp.Divide
                or ContractBinaryOp.Modulo;
    }

    internal static bool IsBitwiseBinaryOp(ContractBinaryOp op)
    {
        return op is ContractBinaryOp.BitAnd
            or ContractBinaryOp.BitOr
            or ContractBinaryOp.BitXor
            or ContractBinaryOp.ShiftLeft
            or ContractBinaryOp.ShiftRight
            or ContractBinaryOp.UnsignedShiftRight;
    }

    private static void ValidateWidth(int width)
    {
        if (width is not (32 or 64))
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "Bit-vector width must be 32 or 64.");
        }
    }
}
