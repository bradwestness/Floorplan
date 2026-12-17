using Floorplan.Spec;
using Floorplan.Tool;
using Floorplan.Verification;

namespace Floorplan.Tests;

public sealed class BitVectorOverflowTests
{
    [Fact]
    public void BitVecSmt_FormatsAndDecodes32And64BitTwoComplementValues()
    {
        Assert.Equal(0, BitVecSmt.GetBitWidth(OverflowMode.Unbounded));
        Assert.Equal(0, BitVecSmt.GetBitWidth(OverflowMode.Checked));
        Assert.Equal(32, BitVecSmt.GetBitWidth(OverflowMode.BitVec32));
        Assert.Equal(64, BitVecSmt.GetBitWidth(OverflowMode.BitVec64));

        Assert.Equal("(_ BitVec 32)", BitVecSmt.SortName(32));
        Assert.Equal("(_ BitVec 64)", BitVecSmt.SortName(64));
        Assert.Equal("#x00000000", BitVecSmt.Zero(32));
        Assert.Equal("#x80000000", BitVecSmt.SignedMinValue(32));
        Assert.Equal("#xffffffff", BitVecSmt.MinusOne(32));
        Assert.Equal("#x0000001f", BitVecSmt.ShiftMask(32));
        Assert.Equal("#x000000000000003f", BitVecSmt.ShiftMask(64));
        Assert.Equal("#x8000000000000000", BitVecSmt.SignedMinValue(64));
        Assert.Equal("#xffffffffffffffff", BitVecSmt.MinusOne(64));

        Assert.Throws<ArgumentOutOfRangeException>(() => BitVecSmt.SortName(16));
        Assert.Throws<NotSupportedException>(() => BitVecSmt.FormatLiteral(long.MaxValue, 32));

        Assert.True(BitVecSmt.TryDecodeModelValue("#x80000000", out string min32));
        Assert.Equal("-2147483648", min32);
        Assert.True(BitVecSmt.TryDecodeModelValue("#x7fffffff", out string max32));
        Assert.Equal("2147483647", max32);
        Assert.True(BitVecSmt.TryDecodeModelValue("#xffffffffffffffff", out string negOne64));
        Assert.Equal("-1", negOne64);
        Assert.True(BitVecSmt.TryDecodeModelValue("#b11111111111111111111111111111111", out string binNegOne32));
        Assert.Equal("-1", binNegOne32);
        Assert.True(BitVecSmt.TryDecodeModelValue("#b1000000000000000000000000000000000000000000000000000000000000000", out string binMin64));
        Assert.Equal(long.MinValue.ToString(System.Globalization.CultureInfo.InvariantCulture), binMin64);
        Assert.False(BitVecSmt.TryDecodeModelValue("42", out _));
        Assert.False(BitVecSmt.TryDecodeModelValue("#b102", out _));

        // Z3Solver.ParseOutput decodes single-line and multi-line BV counterexamples
        Z3Verdict parsed = Z3Solver.ParseOutput("""
            sat
            (
              (define-fun a () (_ BitVec 32)
                #x7fffffff)
              (define-fun result () (_ BitVec 32) #x80000000)
            )
            """);
        Assert.Equal(Z3Status.Counterexample, parsed.Status);
        Assert.Equal("2147483647", parsed.Counterexample["a"]);
        Assert.Equal("-2147483648", parsed.Counterexample["result"]);
    }

    [Fact]
    public void ContractExprAndSmtEncoder_EncodeHexLiteralsBitwiseOpsAndLongMinValue()
    {
        HashSet<string> bv32Ids = ["x", "y", "result"];
        string smt = SmtEncoder.Encode(
            ContractExprParser.Parse("result == (((~x & 0xFF) | (y ^ 0x0F)) + ((x << 2) >> 1) + (x >>> 3))"),
            bitVecWidth: 32,
            bitVecIdentifiers: bv32Ids);

        Assert.Contains("(bvnot x)", smt, StringComparison.Ordinal);
        Assert.Contains("(bvand (bvnot x) #x000000ff)", smt, StringComparison.Ordinal);
        Assert.Contains("(bvxor y #x0000000f)", smt, StringComparison.Ordinal);
        Assert.Contains("(bvshl x (bvand #x00000002 #x0000001f))", smt, StringComparison.Ordinal);
        Assert.Contains("(bvashr", smt, StringComparison.Ordinal);
        Assert.Contains("(bvlshr x (bvand #x00000003 #x0000001f))", smt, StringComparison.Ordinal);

        // long.MinValue literal parses & encodes cleanly in both Int and bv64 modes
        ContractExpr min64Expr = ContractExprParser.Parse("x >= -9223372036854775808");
        Assert.Equal("(>= x (- 9223372036854775808))", SmtEncoder.Encode(min64Expr));
        Assert.Equal(
            "(bvsge x #x8000000000000000)",
            SmtEncoder.Encode(min64Expr, bitVecWidth: 64, bitVecIdentifiers: new HashSet<string>(["x"])));

        // Bitwise operators outside BV mode fail clearly
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(ContractExprParser.Parse("~x == 0")));
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(ContractExprParser.Parse("(x & 1) == 0")));
        Assert.Throws<FormatException>(() => ContractExprParser.Parse("x == 0x"));
    }

    [Fact]
    public async Task Verify_BitVec32Mode_ProvesExactWrappingBitwiseShiftsPatternsAndCatchesWrapBug()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "BitOps32.cs.v.md"), """
                # Crypto/BitOps32

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: bv32

                ## Behavior

                ### `WrapInc(x: int) -> int`
                - When `x == 2147483647`, returns `result == -2147483648`
                - When `x == -1`, returns `result == 0`
                - Returns `result == x + 1`

                | x | returns |
                | --- | --- |
                | 2147483647 | -2147483648 |
                | -1 | 0 |

                ### `NegateWrap(x: int) -> int`
                - When `x == -2147483648`, returns `result == -2147483648`
                - Returns `result == -x`

                ### `BitMix(x: int, y: int) -> int`
                - Returns `result == (((~x & 0xFF) | (y ^ 0x0F)) + ((x << 33) >>> 1))`
                - Returns `((x << 32) == x)`

                ### `ClassifySign(x: int) -> int`
                - When `x < 0`, returns `result == -1`
                - When `x == 0`, returns `result == 0`
                - When `x > 0`, returns `result == 1`

                ### `SafeDiv(a: int, b: int) -> int`
                - Given `b != 0`
                - Given `not (a == -2147483648 and b == -1)`
                - Returns `result == a / b`
                """);

            File.WriteAllText(Path.Combine(tempDir, "BitOps32.g.cs"), """
                // <auto-generated/>
                using Floorplan;

                namespace Crypto;

                [FloorplanSpec("BitOps32.cs.v.md")]
                public static class BitOps32
                {
                    public static int WrapInc(int x) => x + 1;

                    public static int NegateWrap(int x) => -x;

                    public static int BitMix(int x, int y) => ((~x & 0xFF) | (y ^ 0x0F)) + ((x << 33) >>> 1);

                    public static int ClassifySign(int x) => x switch
                    {
                        < 0 => -1,
                        0 => 0,
                        _ => 1,
                    };

                    public static int SafeDiv(int a, int b) => a / b;
                }
                """);

            // --overflow must preserve explicit bv32 mode instead of forcing checked overflow on wrapping WrapInc!
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode = await Program.RunAsync(["verify", tempDir, "--overflow", "--no-cache"], stdout, stderr);

            Assert.True(exitCode == 0, $"Expected pass.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
            Assert.Contains("PASS", stdout.ToString(), StringComparison.Ordinal);

            // Now verify that a false mathematical claim (a > 0 && b > 0 => a + b > 0) IS refuted with a 32-bit wrapping counterexample!
            File.WriteAllText(Path.Combine(tempDir, "WrapCounterexample.cs.v.md"), """
                # Crypto/WrapCounterexample

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: bv32

                ## Behavior

                ### `AddWrap(a: int, b: int) -> int`
                - Given `a > 0 and b > 0`
                - Returns `result > 0`

                ### `UnsafeDiv(a: int, b: int) -> int`
                - Given `b != 0`
                - Returns `result == a / b`
                """);

            File.WriteAllText(Path.Combine(tempDir, "WrapCounterexample.g.cs"), """
                // <auto-generated/>
                using Floorplan;

                namespace Crypto;

                [FloorplanSpec("WrapCounterexample.cs.v.md")]
                public static class WrapCounterexample
                {
                    public static int AddWrap(int a, int b) => a + b;
                    public static int UnsafeDiv(int a, int b) => a / b;
                }
                """);

            using var failOut = new StringWriter();
            using var failErr = new StringWriter();
            int failCode = await Program.RunAsync(["verify", tempDir, "--no-cache"], failOut, failErr);

            Assert.Equal(1, failCode);
            string errText = failErr.ToString();
            Assert.Contains("WrapCounterexample.cs.v.md :: AddWrap", errText, StringComparison.Ordinal);
            Assert.Contains("Signed division overflow check", errText, StringComparison.Ordinal);
            Assert.Contains("-2147483648", errText, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Verify_BitVec64Mode_Proves64BitWrappingShiftsAndRejectsMismatchedWidths()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "BitOps64.cs.v.md"), """
                # Crypto/BitOps64

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: bv64

                ## Behavior

                ### `WrapAdd64(a: long, b: long) -> long`
                - When `a == 9223372036854775807 and b == 1`, returns `result == -9223372036854775808`
                - Returns `result == a + b`

                | a | b | returns |
                | --- | --- | --- |
                | 9223372036854775807 | 1 | -9223372036854775808 |

                ### `ShiftMix64(x: long, n: long) -> long`
                - Returns `result == ((x << 65) ^ (x >> n) ^ (x >>> 4))`

                ### `SafeRem64(a: long, b: long) -> long`
                - Given `b != 0`
                - Given `not (a == -9223372036854775808 and b == -1)`
                - Returns `result == a % b`
                """);

            File.WriteAllText(Path.Combine(tempDir, "BitOps64.g.cs"), """
                // <auto-generated/>
                using Floorplan;

                namespace Crypto;

                [FloorplanSpec("BitOps64.cs.v.md")]
                public static class BitOps64
                {
                    public static long WrapAdd64(long a, long b) => a + b;

                    public static long ShiftMix64(long x, long n) => (x << 65) ^ (x >> (int)n) ^ (x >>> 4);

                    public static long SafeRem64(long a, long b) => a % b;
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode = await Program.RunAsync(["verify", tempDir, "--no-cache"], stdout, stderr);
            Assert.True(exitCode == 0, $"Expected pass.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");

            // Width mismatch: int parameter under bv64 MUST fail cleanly with a diagnostic (never silently widen)
            File.WriteAllText(Path.Combine(tempDir, "BadWidth.cs.v.md"), """
                # Crypto/BadWidth

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: bv64

                ## Behavior

                ### `BadInt(x: int) -> int`
                - Returns `result == x + 1`
                """);

            File.WriteAllText(Path.Combine(tempDir, "BadWidth.g.cs"), """
                // <auto-generated/>
                using Floorplan;

                namespace Crypto;

                [FloorplanSpec("BadWidth.cs.v.md")]
                public static class BadWidth
                {
                    public static int BadInt(int x) => x + 1;
                }
                """);

            using var mismatchOut = new StringWriter();
            using var mismatchErr = new StringWriter();
            int mismatchCode = await Program.RunAsync(["verify", tempDir, "--no-cache"], mismatchOut, mismatchErr);
            Assert.Equal(1, mismatchCode);
            Assert.Contains("incompatible with 'Overflow: bv64'", mismatchErr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Verify_ExplicitCheckedOpsInsideBitVecMode_CatchOverflowAndProveGuardedSafe()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "CheckedInBv.cs.v.md"), """
                # Crypto/CheckedInBv

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: bv32

                ## Behavior

                ### `AddCheckedUnsafe(a: int, b: int) -> int`
                - Returns `result == a + b`

                ### `NegCheckedUnsafe(x: int) -> int`
                - Returns `result == -x`

                ### `AddCheckedSafe(a: int, b: int) -> int`
                - Given `a >= -1000 and a <= 1000 and b >= -1000 and b <= 1000`
                - Returns `result == a + b`

                ### `MulCheckedSafe(a: int, b: int) -> int`
                - Given `a >= -1000 and a <= 1000 and b >= -1000 and b <= 1000`
                - Returns `result == a * b`
                """);

            File.WriteAllText(Path.Combine(tempDir, "CheckedInBv.g.cs"), """
                // <auto-generated/>
                using Floorplan;

                namespace Crypto;

                [FloorplanSpec("CheckedInBv.cs.v.md")]
                public static class CheckedInBv
                {
                    public static int AddCheckedUnsafe(int a, int b) => checked(a + b);
                    public static int NegCheckedUnsafe(int x) => checked(-x);
                    public static int AddCheckedSafe(int a, int b) { checked { return a + b; } }
                    public static int MulCheckedSafe(int a, int b) => checked(a * b);
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int code = await Program.RunAsync(["verify", tempDir, "--no-cache"], stdout, stderr);
            Assert.Equal(1, code);

            string err = stderr.ToString();
            Assert.Contains("CheckedInBv.cs.v.md :: AddCheckedUnsafe", err, StringComparison.Ordinal);
            Assert.Contains("CheckedInBv.cs.v.md :: NegCheckedUnsafe", err, StringComparison.Ordinal);
            Assert.DoesNotContain("AddCheckedSafe", err, StringComparison.Ordinal);
            Assert.DoesNotContain("MulCheckedSafe", err, StringComparison.Ordinal);

            // Also test bv64 checked shift narrowing & parenthesized shift count
            string tempDir64 = CreateTempDir();
            try
            {
                File.WriteAllText(Path.Combine(tempDir64, "ShiftChecked64.cs.v.md"), """
                    # Crypto/ShiftChecked64

                    ## Permissions
                    - Only: `pure`

                    ## Limits
                    - Overflow: bv64

                    ## Behavior

                    ### `ShiftCheckedUnsafe(x: long, n: long) -> long`
                    - Returns `result == (x << n)`

                    ### `ShiftParenSafe(x: long, n: long) -> long`
                    - Returns `result == (x << n)`
                    """);

                File.WriteAllText(Path.Combine(tempDir64, "ShiftChecked64.g.cs"), """
                    // <auto-generated/>
                    using Floorplan;

                    namespace Crypto;

                    [FloorplanSpec("ShiftChecked64.cs.v.md")]
                    public static class ShiftChecked64
                    {
                        public static long ShiftCheckedUnsafe(long x, long n) => x << checked((int)n);
                        public static long ShiftParenSafe(long x, long n) => x << ((int)n);
                    }
                    """);

                using var out64 = new StringWriter();
                using var err64 = new StringWriter();
                int code64 = await Program.RunAsync(["verify", tempDir64, "--no-cache"], out64, err64);
                Assert.Equal(1, code64);
                Assert.Contains("Checked shift-count narrowing overflow", err64.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("ShiftParenSafe", err64.ToString(), StringComparison.Ordinal);
            }
            finally
            {
                Directory.Delete(tempDir64, recursive: true);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task BitVecAuditRegressions_LiteralsMixedSortsOverflowParseAndSingleLineModels()
    {
        HashSet<string> bv32Ids = ["x", "result"];

        // 1) Base-10 literal 2147483648 in bv32 MUST fail instead of silently wrapping to -2147483648
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(
            ContractExprParser.Parse("x < 2147483648"),
            bitVecWidth: 32,
            bitVecIdentifiers: bv32Ids));

        // 2) Hex literals keep unsigned semantics in Int mode, enforce 32-bit width in bv32, and support -0xFFFFFFFF
        Assert.Equal("(= x 18446744073709551615)", SmtEncoder.Encode(ContractExprParser.Parse("x == 0xFFFFFFFFFFFFFFFF")));
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(
            ContractExprParser.Parse("x == 0xFFFFFFFFFFFFFFFF"),
            bitVecWidth: 32,
            bitVecIdentifiers: bv32Ids));
        Assert.Equal(
            "(= x (bvneg #xffffffff))",
            SmtEncoder.Encode(ContractExprParser.Parse("x == -0xFFFFFFFF"), bitVecWidth: 32, bitVecIdentifiers: bv32Ids));

        // 3) Mixed BV + len(s) / decimal / non-BV identifier fail closed with NotSupportedException
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(
            ContractExprParser.Parse("result == len(s)"),
            bitVecWidth: 32,
            bitVecIdentifiers: bv32Ids));
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(
            ContractExprParser.Parse("x + 1.5 == 0"),
            bitVecWidth: 32,
            bitVecIdentifiers: bv32Ids));
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(
            ContractExprParser.Parse("x == other"),
            bitVecWidth: 32,
            bitVecIdentifiers: bv32Ids));

        // 4) Oversized literals throw FormatException (never unhandled OverflowException), and leading zeros on long.MinValue work
        Assert.Throws<FormatException>(() => ContractExprParser.Parse("x == 9223372036854775808"));
        Assert.Throws<FormatException>(() => ContractExprParser.Parse("x == 0x10000000000000000"));
        Assert.Throws<FormatException>(() => ContractExprParser.Parse("x == 999999999999999999999999999999.0"));
        Assert.Equal("(= x (- 9223372036854775808))", SmtEncoder.Encode(ContractExprParser.Parse("x == -09223372036854775808")));

        // 5) Single-line Z3 models with spaces, negative terms, parens in strings, and indexed BV literals
        Z3Verdict singleLine = Z3Solver.ParseOutput(""""
            sat
            (
              (define-fun a () Int (- 5))
              (define-fun d () Real (/ 3.0 2.0))
              (define-fun s () String "hello (world) ""quoted""")
              (define-fun b32 () (_ BitVec 32) (_ bv42 32))
              (define-fun b64 () (_ BitVec 64) (_ bv18446744073709551615 64))
            )
            """");
        Assert.Equal("-5", singleLine.Counterexample["a"]);
        Assert.Equal("(/ 3.0 2.0)", singleLine.Counterexample["d"]);
        Assert.Equal("\"hello (world) \"\"quoted\"\"\"", singleLine.Counterexample["s"]);
        Assert.Equal("42", singleLine.Counterexample["b32"]);
        Assert.Equal("-1", singleLine.Counterexample["b64"]);

        // 6) Unsupported string.Length, enum<->int, char, decimal->int, and decimal % fail closed with clear diagnostics
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "UnsupportedMix.cs.v.md"), """
                # Crypto/UnsupportedMix

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: bv32

                ## Behavior

                ### `StrLen(s: string) -> int`
                - Returns `result >= 0`

                ### `EnumCast(e: Mode) -> int`
                - Returns `result >= 0`

                ### `CharCode(c: char) -> bool`
                - Returns `result == true`

                ### `DecToInt(d: decimal) -> int`
                - Returns `result >= 0`

                ### `DecMod(a: decimal, b: decimal) -> decimal`
                - Given `b != 0.0`
                - Returns `result >= 0.0`
                """);

            File.WriteAllText(Path.Combine(tempDir, "UnsupportedMix.g.cs"), """
                // <auto-generated/>
                using Floorplan;

                namespace Crypto;

                public enum Mode { A = 0, B = 1 }

                [FloorplanSpec("UnsupportedMix.cs.v.md")]
                public static class UnsupportedMix
                {
                    public static int StrLen(string s) => s.Length;
                    public static int EnumCast(Mode e) => (int)e;
                    public static bool CharCode(char c) => c == 'a';
                    public static int DecToInt(decimal d) => (int)d;
                    public static decimal DecMod(decimal a, decimal b) => a % b;
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int code = await Program.RunAsync(["verify", tempDir, "--no-cache"], stdout, stderr);
            Assert.Equal(1, code);
            string err = stderr.ToString();
            Assert.Contains("string.Length is not supported", err, StringComparison.Ordinal);
            Assert.Contains("Converting between enum and bit-vector", err, StringComparison.Ordinal);
            Assert.Contains("incompatible with 'Overflow: bv32'", err, StringComparison.Ordinal);
            Assert.Contains("Converting 'decimal' to 'Int32' is not supported", err, StringComparison.Ordinal);
            Assert.Contains("Decimal remainder '%' is not supported", err, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-bv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
