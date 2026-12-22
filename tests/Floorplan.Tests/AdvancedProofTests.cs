using Floorplan.Tool;

namespace Floorplan.Tests;

public sealed class AdvancedProofTests
{
    [Fact]
    public async Task Verify_DecimalReadOnlyRecordStructAndCrossCoreComposition_ProvesAndExecutesExamples()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "DomainTypes.cs"), """
                namespace Commerce;

                public readonly record struct Actor(long TenantId, bool IsAdmin);

                public readonly record struct OrderSnapshot(long TenantId, decimal Subtotal, decimal Refunded);

                public readonly record struct CheckoutSummary(decimal Tax, decimal Total);
                """);

            File.WriteAllText(Path.Combine(tempDir, "TaxRules.cs.v.md"), """
                # Commerce/TaxRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `ComputeTax(subtotal: decimal, rate: decimal) -> decimal`
                - Given `subtotal >= 0.0`
                - Given `0.0 <= rate <= 0.25`
                - Returns `result >= 0.0`
                - Returns `result <= subtotal`

                | subtotal | rate | returns |
                | --- | --- | --- |
                | 100.00 | 0.08 | 8.00 |
                | 200.00 | 0.00 | 0.00 |
                """);

            File.WriteAllText(Path.Combine(tempDir, "TaxRules.g.cs"), """
                using Floorplan;

                namespace Commerce;

                [FloorplanSpec("TaxRules.cs.v.md")]
                public static class TaxRules
                {
                    public static decimal ComputeTax(decimal subtotal, decimal rate) => subtotal * rate;
                }
                """);

            File.WriteAllText(Path.Combine(tempDir, "CheckoutRules.cs.v.md"), """
                # Commerce/CheckoutRules

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `Summarize(order: OrderSnapshot, taxRate: decimal) -> CheckoutSummary`
                - Given `order.Subtotal >= 0.0`
                - Given `0.0 <= taxRate <= 0.25`
                - Returns `result.Tax >= 0.0`
                - Returns `result.Total >= order.Subtotal`
                - Returns `result.Total == order.Subtotal + result.Tax`

                | order | taxRate | returns |
                | --- | --- | --- |
                | OrderSnapshot(1, 100.00, 0.00) | 0.10 | CheckoutSummary { Tax: 10.00, Total: 110.00 } |

                ### `CanRefund(actor: Actor, order: OrderSnapshot, amount: decimal) -> bool`
                - Given `order.Subtotal >= order.Refunded`
                - When `actor.TenantId != order.TenantId`, returns `result == false`
                - When `amount <= 0.0`, returns `result == false`
                - When `amount > 500.00 and not actor.IsAdmin`, returns `result == false`
                - When `amount > order.Subtotal - order.Refunded`, returns `result == false`

                | actor | order | amount | returns |
                | --- | --- | --- | --- |
                | Actor(1, false) | OrderSnapshot(1, 200.00, 50.00) | 100.00 | true |
                | Actor(2, true) | OrderSnapshot(1, 200.00, 50.00) | 100.00 | false |
                | Actor(1, false) | OrderSnapshot(1, 1000.00, 0.00) | 600.00 | false |
                | Actor(1, true) | OrderSnapshot(1, 1000.00, 0.00) | 600.00 | true |
                """);

            File.WriteAllText(Path.Combine(tempDir, "CheckoutRules.g.cs"), """
                using Floorplan;

                namespace Commerce;

                [FloorplanSpec("CheckoutRules.cs.v.md")]
                public static class CheckoutRules
                {
                    public static CheckoutSummary Summarize(OrderSnapshot order, decimal taxRate)
                    {
                        decimal tax = TaxRules.ComputeTax(order.Subtotal, taxRate);
                        decimal total = order.Subtotal + tax;
                        return new CheckoutSummary(tax, total);
                    }

                    public static bool CanRefund(Actor actor, OrderSnapshot order, decimal amount)
                    {
                        if (actor.TenantId != order.TenantId)
                        {
                            return false;
                        }

                        if (amount <= 0m)
                        {
                            return false;
                        }

                        if (amount > 500m && !actor.IsAdmin)
                        {
                            return false;
                        }

                        return amount <= order.Subtotal - order.Refunded;
                    }
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode = await Program.RunAsync(["verify", tempDir], stdout, stderr);

            Assert.Equal(0, exitCode);
            Assert.Empty(stderr.ToString());
            Assert.Contains("PASS  Verified 2 spec(s):", stdout.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Verify_CheckedOverflowMode_CatchesOverflowDivZeroAndNegMinAndProvesBoundedSafe()
    {
        string tempDir = CreateTempDir();
        try
        {
            // 1) Unsafe unchecked addition + division + negation under `Overflow: checked`
            File.WriteAllText(Path.Combine(tempDir, "UnsafeMath.cs.v.md"), """
                # Math/UnsafeMath

                ## Limits
                - Overflow: checked

                ## Behavior

                ### `AddUnbounded(a: int, b: int) -> int`
                - Returns `result == a + b`

                ### `DivUnchecked(a: int, b: int) -> int`
                - Returns `result == a / b`

                ### `NegUnchecked(x: int) -> int`
                - Returns `result == -x`
                """);

            File.WriteAllText(Path.Combine(tempDir, "UnsafeMath.g.cs"), """
                using Floorplan;

                namespace MathDemo;

                [FloorplanSpec("UnsafeMath.cs.v.md")]
                public static class UnsafeMath
                {
                    public static int AddUnbounded(int a, int b) => a + b;
                    public static int DivUnchecked(int a, int b) => a / b;
                    public static int NegUnchecked(int x) => -x;
                }
                """);

            using var badOut = new StringWriter();
            using var badErr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["verify", tempDir], badOut, badErr));
            string errText = badErr.ToString();
            Assert.Contains("Checked arithmetic overflow", errText, StringComparison.Ordinal);
            Assert.Contains("Division by zero check", errText, StringComparison.Ordinal);
            Assert.Contains("Signed division overflow check", errText, StringComparison.Ordinal);
            Assert.Contains("Checked unary negation overflow", errText, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }

        // 2) Properly bounded code passes under --overflow CLI flag
        string safeDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(safeDir, "SafeMath.cs.v.md"), """
                # Math/SafeMath

                ## Behavior

                ### `SafeAdd(a: int, b: int) -> int`
                - Given `0 <= a <= 1000`
                - Given `0 <= b <= 1000`
                - Returns `result == a + b`

                ### `SafeDiv(a: int, b: int) -> int`
                - Given `0 <= a <= 1000`
                - When `b > 0`, returns `result == a / b`
                - Returns `result >= 0`

                ### `SafeDecimalRatio(num: decimal, den: decimal) -> decimal`
                - Given `num >= 0.0`
                - Given `den > 0.0`
                - Returns `result >= 0.0`

                ### `ShortCircuitDiv(a: int, b: int) -> bool`
                - Given `0 <= a <= 1000`
                - Returns `result == (b > 0 and a / b >= 0)`

                ### `SwitchSafeDiv(a: int, b: int) -> int`
                - Given `0 <= a <= 1000`
                - Given `0 <= b <= 1000`
                - When `b > 0`, returns `result == a / b`
                - Returns `result >= 0`
                """);

            File.WriteAllText(Path.Combine(safeDir, "SafeMath.g.cs"), """
                using Floorplan;

                namespace MathDemo;

                [FloorplanSpec("SafeMath.cs.v.md")]
                public static class SafeMath
                {
                    public static int SafeAdd(int a, int b) => a + b;

                    public static int SafeDiv(int a, int b)
                    {
                        if (b <= 0)
                        {
                            return 0;
                        }

                        return a / b;
                    }

                    public static decimal SafeDecimalRatio(decimal num, decimal den) => num / den;

                    public static bool ShortCircuitDiv(int a, int b) => b > 0 && a / b >= 0;

                    public static int SwitchSafeDiv(int a, int b) => b switch
                    {
                        0 => 0,
                        _ => a / b,
                    };
                }
                """);

            using var okOut = new StringWriter();
            using var okErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["verify", safeDir, "--overflow"], okOut, okErr));
            Assert.Empty(okErr.ToString());
            Assert.Contains("PASS", okOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(safeDir, recursive: true);
        }
    }

    [Fact]
    public async Task Verify_RecursiveCrossCoreCall_ReportsCleanErrorWithoutStackOverflow()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Rec.cs.v.md"), """
                # Sample/Rec

                ## Behavior

                ### `Loop(n: int) -> int`
                - Returns `result >= 0`
                """);

            File.WriteAllText(Path.Combine(tempDir, "Rec.g.cs"), """
                using Floorplan;

                namespace Sample;

                [FloorplanSpec("Rec.cs.v.md")]
                public static class Rec
                {
                    public static int Loop(int n) => n <= 0 ? 0 : Loop(n - 1);
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(1, await Program.RunAsync(["verify", tempDir], stdout, stderr));
            Assert.Contains("Recursive call", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"floorplan-adv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
