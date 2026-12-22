using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Floorplan.Analyzers;
using Floorplan.Spec;
using Floorplan.Tool;
using Floorplan.Tool.Verification;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tests;

public sealed class ForeignAxiomsMutableInvariantsAndPureBytesTests
{
    [Fact]
    public async Task ForeignAxioms_WithAttestationsBundleAndSidecars_ProvesConsumerFromForeignContracts()
    {
        string dir = CreateTempDir();
        try
        {
            string rustSpec = Path.Combine(dir, "pricing.rs.v.md");
            File.WriteAllText(rustSpec, """
                # rust/pricing

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked
                - Fuel: 50000

                ## Constants
                - `HANDLING_FEE = 10`

                ## Unsafe
                - Zero unsafe blocks

                ## Behavior

                ### `compute_base(cents: i64) -> i64`
                - Given `0 <= cents <= 100000`
                - Returns `result >= cents + HANDLING_FEE`
                - Returns `result <= cents + 100`
                - When `cents == 0`, returns `result == HANDLING_FEE`

                #### Case: sample
                - `cents`: `0`
                - `returns`: `10`
                """);

            string wasmSpec = Path.Combine(dir, "discount.trn.v.md");
            File.WriteAllText(wasmSpec, """
                # wasm/discount

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked
                - Wasm size: 64 KB

                ## Behavior

                ### `ApplyCap(total: i64) -> i64`
                - Given `0 <= total <= 200000`
                - Returns `result >= 0`
                - Returns `result <= total`
                """);

            string rustBlake3 = "blake3:" + Blake3Hash.HashHexLower(File.ReadAllBytes(rustSpec));
            string wasmSha256 = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(wasmSpec)));

            string bundlePath = Path.Combine(dir, "attestations.json");
            File.WriteAllText(bundlePath, $$"""
                [
                  {
                    "spec": "pricing.rs.v.md",
                    "report": {
                      "schema_version": "verifiedmark-report/0.3",
                      "profile": "verifiedmark-rust/0.3",
                      "passed": true,
                      "stage": "ok",
                      "diagnostics": [],
                      "digests": {
                        "pricing.rs.v.md": "{{rustBlake3}}"
                      },
                      "evidence": [
                        {
                          "spec": "pricing.rs.v.md",
                          "spec_digest": "{{rustBlake3}}",
                          "core": "verifiedmark-core/0.3",
                          "profile": "verifiedmark-rust/0.3",
                          "effective_policy": {
                            "permissions": { "mode": "only", "capabilities": ["pure"] },
                            "overflow": "checked"
                          },
                          "checked_inputs": {},
                          "eligible": true
                        }
                      ]
                    }
                  },
                  {
                    "spec": "discount.trn.v.md",
                    "report": {
                      "schema_version": "verifiedmark-report/0.3",
                      "profile": "verifiedmark-wasm/0.3",
                      "passed": true,
                      "stage": "ok",
                      "diagnostics": [],
                      "digests": {
                        "discount.trn.v.md": "{{wasmSha256}}"
                      },
                      "evidence": [
                        {
                          "spec": "discount.trn.v.md",
                          "spec_digest": "{{wasmSha256}}",
                          "core": "verifiedmark-core/0.3",
                          "profile": "verifiedmark-wasm/0.3",
                          "effective_policy": {
                            "permissions": { "mode": "only", "capabilities": ["pure"] },
                            "overflow": "checked"
                          },
                          "checked_inputs": {},
                          "eligible": true
                        }
                      ]
                    }
                  }
                ]
                """);

            string consumerSpec = Path.Combine(dir, "Checkout.cs.v.md");
            File.WriteAllText(consumerSpec, """
                # Billing/Checkout

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Imports
                - `Pricing` from `pricing.rs.v.md` (allow: `pure`)
                - `Discount` from `discount.trn.v.md` (allow: `pure`)

                ## Behavior

                ### `FinalTotal(cents: long) -> long`
                - Given `0 <= cents <= 100000`
                - Returns `result >= 0`
                - Returns `result <= cents + 100`

                | cents | returns |
                | --- | --- |
                | 50 | 60 |

                ### `BaseWithCongruence(cents: long) -> long`
                - Given `0 <= cents <= 100000`
                - Returns `result == 1`
                - When `cents == 0`, returns `result == 1`

                ### `ZeroPrice() -> long`
                - Returns `result == 10`
                """);

            File.WriteAllText(Path.Combine(dir, "Checkout.g.cs"), """
                using Floorplan;

                namespace Billing;

                [FloorplanSpec("pricing.rs.v.md")]
                public static class Pricing
                {
                    public static long ComputeBase(long cents) => cents + 10;
                }

                public static class Discount
                {
                    public static long ApplyCap(long total) => total;
                }

                [FloorplanSpec("Checkout.cs.v.md")]
                public static class Checkout
                {
                    public static long FinalTotal(long cents)
                    {
                        long baseAmount = Pricing.ComputeBase(cents);
                        return Discount.ApplyCap(baseAmount);
                    }

                    public static long BaseWithCongruence(long cents)
                    {
                        long first = Pricing.ComputeBase(cents);
                        long second = Pricing.ComputeBase(cents);
                        return first - second + 1;
                    }

                    public static long ZeroPrice() => Pricing.ComputeBase(0);
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode = await Program.RunAsync(["verify", consumerSpec, "--attestations", bundlePath], stdout, stderr);
            Assert.True(exitCode == 0, $"exit={exitCode}, stdout={stdout}, stderr={stderr}");
            Assert.Empty(stderr.ToString());
            Assert.Contains("PASS", stdout.ToString(), StringComparison.Ordinal);

            // Also verify sibling sidecar works without --attestations
            File.WriteAllText(rustSpec + ".verified.json", $$"""
                {
                  "schema_version": "verifiedmark-report/0.3",
                  "profile": "verifiedmark-rust/0.3",
                  "passed": true,
                  "stage": "ok",
                  "diagnostics": [],
                  "digests": { "pricing.rs.v.md": "{{rustBlake3}}" },
                  "evidence": [
                    {
                      "spec": "pricing.rs.v.md",
                      "spec_digest": "{{rustBlake3}}",
                      "core": "verifiedmark-core/0.3",
                      "profile": "verifiedmark-rust/0.3",
                      "effective_policy": {
                        "permissions": { "mode": "only", "capabilities": ["pure"] },
                        "overflow": "checked"
                      },
                      "checked_inputs": {},
                      "eligible": true
                    }
                  ]
                }
                """);
            File.WriteAllText(wasmSpec + ".verified.json", $$"""
                {
                  "schema_version": "verifiedmark-report/0.3",
                  "profile": "verifiedmark-wasm/0.3",
                  "passed": true,
                  "stage": "ok",
                  "diagnostics": [],
                  "digests": { "discount.trn.v.md": "{{wasmSha256}}" },
                  "evidence": [
                    {
                      "spec": "discount.trn.v.md",
                      "spec_digest": "{{wasmSha256}}",
                      "core": "verifiedmark-core/0.3",
                      "profile": "verifiedmark-wasm/0.3",
                      "effective_policy": {
                        "permissions": { "mode": "only", "capabilities": ["pure"] },
                        "overflow": "checked"
                      },
                      "checked_inputs": {},
                      "eligible": true
                    }
                  ]
                }
                """);

            VerifyReport sidecarReport = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver());
            Assert.True(sidecarReport.Passed, string.Join("; ", sidecarReport.Issues.Select(static i => i.Message)));
            Assert.True(sidecarReport.ProofsProved >= 6);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ForeignAxioms_FailsClosedOnViolatedGivenStaleReceiptsOverflowAndBadAttestations()
    {
        string dir = CreateTempDir();
        try
        {
            string pySpec = Path.Combine(dir, "rates.py.v.md");
            File.WriteAllText(pySpec, """
                # python/rates

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Behavior

                ### `Rate(x: i32) -> i32`
                - Given `x >= 10`
                - Returns `result >= x`
                """);
            string pyDigest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(pySpec)));
            string bundlePath = Path.Combine(dir, "bundle.json");
            File.WriteAllText(bundlePath, $$"""
                [
                  {
                    "spec": "rates.py.v.md",
                    "report": {
                      "schema_version": "verifiedmark-report/0.3",
                      "profile": "verifiedmark-python/0.2",
                      "passed": true,
                      "stage": "ok",
                      "diagnostics": [],
                      "digests": { "rates.py.v.md": "{{pyDigest}}" },
                      "evidence": [
                        {
                          "spec": "rates.py.v.md",
                          "spec_digest": "{{pyDigest}}",
                          "core": "verifiedmark-core/0.3",
                          "profile": "verifiedmark-python/0.2",
                          "effective_policy": {
                            "permissions": { "mode": "only", "capabilities": ["pure"] },
                            "overflow": "checked"
                          },
                          "checked_inputs": {},
                          "eligible": true
                        }
                      ]
                    }
                  }
                ]
                """);

            string consumerSpec = Path.Combine(dir, "Caller.cs.v.md");
            File.WriteAllText(consumerSpec, """
                # Demo/Caller

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Imports
                - `Rates` from `rates.py.v.md` (allow: `pure`)

                ## Behavior

                ### `BadPre(x: int) -> int`
                - Given `0 <= x <= 100`
                - Returns `result >= 0`

                ### `TooStrongPost(x: int) -> int`
                - Given `10 <= x <= 100`
                - Returns `result >= x + 1`
                """);
            File.WriteAllText(Path.Combine(dir, "Caller.g.cs"), """
                using Floorplan;

                namespace Demo;

                public static class Rates
                {
                    public static int Rate(int x) => x;
                }

                [FloorplanSpec("Caller.cs.v.md")]
                public static class Caller
                {
                    public static int BadPre(int x) => Rates.Rate(x);

                    public static int TooStrongPost(int x) => Rates.Rate(x);
                }
                """);

            VerifyReport proofFail = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver(), attestationsPath: bundlePath);
            Assert.False(proofFail.Passed);
            Assert.Contains(proofFail.Issues, static i => i.Stage == "proof" && i.Target == "BadPre" && i.Message.Contains("Foreign precondition", StringComparison.Ordinal));
            Assert.Contains(proofFail.Issues, static i => i.Stage == "proof" && i.Target == "TooStrongPost");

            // Overflow incompatibility at dependencies stage (bv vs checked)
            string bvConsumer = Path.Combine(dir, "BvCaller.cs.v.md");
            File.WriteAllText(bvConsumer, """
                # Demo/BvCaller
                ## Permissions
                - Only: `pure`
                ## Limits
                - Overflow: bv
                ## Imports
                - `Rates` from `rates.py.v.md` (allow: `pure`)
                ## Behavior
                ### `Go(x: int) -> int`
                - Given `10 <= x <= 100`
                - Returns `result >= x`
                """);
            File.WriteAllText(Path.Combine(dir, "BvCaller.g.cs"), """
                using Floorplan;
                namespace Demo;
                [FloorplanSpec("BvCaller.cs.v.md")]
                public static class BvCaller
                {
                    public static int Go(int x) => Rates.Rate(x);
                }
                """);
            VerifyReport bvFail = await CoreProofRunner.VerifyTargetAsync(bvConsumer, new Z3Solver(), attestationsPath: bundlePath);
            Assert.False(bvFail.Passed);
            Assert.Contains(bvFail.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("incompatible", StringComparison.Ordinal));

            // Stale digest in bundle fails closed at dependencies stage
            File.WriteAllText(pySpec, File.ReadAllText(pySpec) + "\n");
            VerifyReport staleFail = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver(), attestationsPath: bundlePath);
            Assert.False(staleFail.Passed);
            Assert.Contains(staleFail.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("unverified", StringComparison.Ordinal));

            // Missing and malformed --attestations bundles fail closed at dependencies stage
            VerifyReport missingBundle = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver(), attestationsPath: Path.Combine(dir, "nope.json"));
            Assert.False(missingBundle.Passed);
            Assert.Contains(missingBundle.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("was not found", StringComparison.Ordinal));

            string badBundle = Path.Combine(dir, "bad.json");
            File.WriteAllText(badBundle, "{}");
            VerifyReport notArrayBundle = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver(), attestationsPath: badBundle);
            Assert.False(notArrayBundle.Passed);
            Assert.Contains(notArrayBundle.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("JSON array", StringComparison.Ordinal));

            File.WriteAllText(badBundle, """[{"spec": ""}]""");
            VerifyReport badEntryBundle = await CoreProofRunner.VerifyTargetAsync(consumerSpec, new Z3Solver(), attestationsPath: badBundle);
            Assert.False(badEntryBundle.Passed);
            Assert.Contains(badEntryBundle.Issues, static i => i.Stage == "dependencies" && i.Message.Contains("entry [0]", StringComparison.Ordinal));

            // CLI usage error when --attestations misses argument
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            int usageCode = await Program.RunAsync(["verify", consumerSpec, "--attestations"], outWriter, errWriter);
            Assert.Equal(2, usageCode);
            Assert.Contains("--attestations", errWriter.ToString(), StringComparison.Ordinal);

            // ForeignSpecParser handles BOM, Interface, and profile-specific H2 sections
            FloorplanSpec parsedForeign = SpecParser.ParseForeignSpec(
                "\uFEFF# ts/calc\n\n## Permissions\n- Only: `pure`\n\n## Limits\n- Timeout: 5s\n- Overflow: unbounded\n\n## Custom\n```\n# fake\n```\n\n## Interface\n### `add(a: i32, b: i32) -> i32`\n- Given `a >= 0`\n- Returns `result == a + b`\n",
                "calc.ts.v.md");
            Assert.Equal("ts/calc", parsedForeign.Name);
            Assert.Single(parsedForeign.Functions);
            Assert.Equal(2, parsedForeign.Functions[0].Contracts.Count);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task MutableInvariants_ProvesRecordStructRecordClassAndClassAndRejectsViolations()
    {
        string dir = CreateTempDir();
        try
        {
            string spec = Path.Combine(dir, "MutableRules.cs.v.md");
            File.WriteAllText(spec, """
                # Demo/MutableRules

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Invariants
                - `MutableCounter`: `0 <= Value <= 1000`
                - `RecordAccount`: `Balance >= 0 and Balance <= Limit`
                - `LedgerBox`: `Balance >= 0 and Reserved >= 0 and Balance >= Reserved`

                ## Behavior

                ### `BumpCounter(c: MutableCounter, delta: int) -> MutableCounter`
                - Given `0 <= delta <= 100`
                - Returns `result.Value >= c.Value`

                ### `DepositRecord(a: RecordAccount, amount: int) -> RecordAccount`
                - Given `0 <= amount <= 1000`
                - Given `a.Balance <= 1000000`
                - Given `a.Limit <= 1000000`
                - Returns `result.Balance >= a.Balance`

                ### `CreditLedger(box: LedgerBox, amount: int) -> unit`
                - Given `0 <= amount <= 1000`
                - Given `box.Balance <= 1000000`

                ### `ReserveLedger(box: LedgerBox, amount: int) -> int`
                - Given `0 <= amount <= 1000`
                - Given `box.Reserved <= 1000000`
                - Given `box.Balance >= box.Reserved + amount`
                - Returns `result == box.Reserved + amount`
                """);

            File.WriteAllText(Path.Combine(dir, "MutableRules.g.cs"), """
                using Floorplan;

                namespace Demo;

                public record struct MutableCounter(int Value);

                public sealed record class RecordAccount(int Balance, int Limit);

                public sealed class LedgerBox
                {
                    public int Balance { get; set; }
                    public int Reserved;
                }

                [FloorplanSpec("MutableRules.cs.v.md")]
                public static class MutableRules
                {
                    public static MutableCounter BumpCounter(MutableCounter c, int delta)
                    {
                        int next = c.Value + delta;
                        c.Value = next > 1000 ? 1000 : next;
                        return c;
                    }

                    public static RecordAccount DepositRecord(RecordAccount a, int amount)
                    {
                        int next = a.Balance + amount;
                        return a with { Balance = next > a.Limit ? a.Limit : next };
                    }

                    public static void CreditLedger(LedgerBox box, int amount)
                    {
                        box.Balance += amount;
                    }

                    public static int ReserveLedger(LedgerBox box, int amount)
                    {
                        box.Reserved += amount;
                        return box.Reserved;
                    }
                }
                """);

            var solver = new Z3Solver();
            VerifyReport passReport = await CoreProofRunner.VerifyTargetAsync(spec, solver);
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));
            Assert.True(passReport.ProofsProved >= 6);

            // Negative 1: void mutation & class mutation & record with violating invariants fail Z3 proof!
            File.WriteAllText(Path.Combine(dir, "MutableRules.g.cs"), """
                using Floorplan;

                namespace Demo;

                public record struct MutableCounter(int Value);

                public sealed record class RecordAccount(int Balance, int Limit);

                public sealed class LedgerBox
                {
                    public int Balance { get; set; }
                    public int Reserved;
                }

                [FloorplanSpec("MutableRules.cs.v.md")]
                public static class MutableRules
                {
                    public static MutableCounter BumpCounter(MutableCounter c, int delta)
                    {
                        c.Value += delta; // violates <= 1000!
                        return c;
                    }

                    public static RecordAccount DepositRecord(RecordAccount a, int amount)
                    {
                        return a with { Balance = a.Balance + amount }; // violates Balance <= Limit!
                    }

                    public static void CreditLedger(LedgerBox box, int amount)
                    {
                        box.Balance = -1; // violates Balance >= 0 in void method!
                    }

                    public static int ReserveLedger(LedgerBox box, int amount)
                    {
                        box.Reserved += amount;
                        box.Balance = -5; // violates Balance >= 0 even though return type is int!
                        return box.Reserved;
                    }
                }
                """);

            VerifyReport failReport = await CoreProofRunner.VerifyTargetAsync(spec, solver);
            Assert.False(failReport.Passed);
            Assert.Contains(failReport.Issues, static i => i.Stage == "proof" && i.Target == "BumpCounter");
            Assert.Contains(failReport.Issues, static i => i.Stage == "proof" && i.Target == "DepositRecord");
            Assert.Contains(failReport.Issues, static i => i.Stage == "proof" && i.Target == "CreditLedger" && i.Message.Contains("Post-mutation invariant", StringComparison.Ordinal));
            Assert.Contains(failReport.Issues, static i => i.Stage == "proof" && i.Target == "ReserveLedger" && i.Message.Contains("Post-mutation invariant", StringComparison.Ordinal));

            // Negative 2: reference-type aliasing rejected soundly!
            File.WriteAllText(Path.Combine(dir, "MutableRules.g.cs"), """
                using Floorplan;

                namespace Demo;

                public record struct MutableCounter(int Value);
                public sealed record class RecordAccount(int Balance, int Limit);
                public sealed class LedgerBox
                {
                    public int Balance { get; set; }
                    public int Reserved;
                }

                [FloorplanSpec("MutableRules.cs.v.md")]
                public static class MutableRules
                {
                    public static MutableCounter BumpCounter(MutableCounter c, int delta) => c;
                    public static RecordAccount DepositRecord(RecordAccount a, int amount) => a;
                    public static void CreditLedger(LedgerBox box, int amount)
                    {
                        LedgerBox alias = box;
                        alias.Balance = -1;
                    }

                    public static int ReserveLedger(LedgerBox box, int amount) => box.Reserved + amount;
                }
                """);
            VerifyReport aliasFail = await CoreProofRunner.VerifyTargetAsync(spec, solver);
            Assert.False(aliasFail.Passed);
            Assert.Contains(aliasFail.Issues, static i => i.Stage == "proof" && i.Target == "CreditLedger" && i.Message.Contains("Aliasing mutable reference type", StringComparison.Ordinal));

            // Negative 3: vacuous class & unknown field rejected at invariants stage!
            string badInvSpec = Path.Combine(dir, "Vacuous.cs.v.md");
            File.WriteAllText(badInvSpec, """
                # Demo/Vacuous
                ## Permissions
                - Only: `alloc`
                ## Invariants
                - `EmptyClass`: `true`
                - `RealBox`: `NoSuchField >= 0`
                ## Behavior
                ### `Ping() -> int`
                - Returns `result == 1`
                """);
            File.WriteAllText(Path.Combine(dir, "Vacuous.g.cs"), """
                using Floorplan;
                namespace Demo;
                public sealed class EmptyClass { }
                public sealed class RealBox { public int Count { get; set; } }
                [FloorplanSpec("Vacuous.cs.v.md")]
                public static class Vacuous
                {
                    public static int Ping() => 1;
                }
                """);
            VerifyReport vacuousFail = await CoreProofRunner.VerifyTargetAsync(badInvSpec, solver);
            Assert.False(vacuousFail.Passed);
            Assert.Contains(vacuousFail.Issues, static i => i.Stage == "invariants" && i.Target == "EmptyClass" && i.Message.Contains("non-vacuous", StringComparison.Ordinal));
            Assert.Contains(vacuousFail.Issues, static i => i.Stage == "invariants" && i.Target == "RealBox" && i.Message.Contains("NoSuchField", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task PureBytes_AllowsReadOnlyBytesWithAtFileFixturesAndForbidsAllocationsAndMutations()
    {
        string dir = CreateTempDir();
        try
        {
            string fixturesDir = Path.Combine(dir, "fixtures");
            Directory.CreateDirectory(fixturesDir);
            File.WriteAllBytes(Path.Combine(fixturesDir, "payload.bin"), [10, 20, 30]);

            string spec = Path.Combine(dir, "ByteChecksum.cs.v.md");
            File.WriteAllText(spec, """
                # Demo/ByteChecksum

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `SumArray(data: bytes) -> int`

                | data | returns |
                | --- | --- |
                | `@file("fixtures/payload.bin")` | 60 |
                | `b"AB"` | 131 |

                #### Case: binary file array
                - `data`: `@file("fixtures/payload.bin")`
                - `returns`: `60`

                ### `SumSpan(data: bytes) -> int`

                | data | returns |
                | --- | --- |
                | `@file("fixtures/payload.bin")` | 60 |

                #### Case: fenced span
                - `data`:
                ```text
                AB
                ```
                - `returns`: `131`

                ### `SumMemory(data: bytes) -> int`

                | data | returns |
                | --- | --- |
                | `@file("fixtures/payload.bin")` | 60 |

                #### Case: binary file memory
                - `data`: `@file("fixtures/payload.bin")`
                - `returns`: `60`
                """);

            File.WriteAllText(Path.Combine(dir, "ByteChecksum.g.cs"), """
                using System;
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("ByteChecksum.cs.v.md")]
                public static class ByteChecksum
                {
                    public static int SumArray(byte[] data)
                    {
                        int sum = 0;
                        for (int i = 0; i < data.Length; i++)
                        {
                            sum += data[i];
                        }

                        return sum;
                    }

                    public static int SumSpan(ReadOnlySpan<byte> data)
                    {
                        int sum = 0;
                        for (int i = 0; i < data.Length; i++)
                        {
                            sum += data[i];
                        }

                        return sum;
                    }

                    public static int SumMemory(ReadOnlyMemory<byte> data)
                    {
                        ReadOnlySpan<byte> span = data.Span;
                        int sum = 0;
                        for (int i = 0; i < span.Length; i++)
                        {
                            sum += span[i];
                        }

                        return sum;
                    }
                }
                """);

            VerifyReport passReport = await CoreProofRunner.VerifyTargetAsync(spec, new Z3Solver());
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => i.Message)));
            Assert.Equal(7, passReport.ExampleRowsChecked);

            // Structural equality & formatting for ReadOnlyMemory<byte>
            Assert.True(CaseFixtureRunner.ValuesEqual(new ReadOnlyMemory<byte>([1, 2]), new ReadOnlyMemory<byte>([1, 2])));
            Assert.Equal("0102", CaseFixtureRunner.FormatValue(new ReadOnlyMemory<byte>([1, 2])));

            // Analyzer negative tests: every allocation, element mutation, and writable view under pure triggers FP0003!
            const string violatingSource = """
                using System;
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("PureBad.cs.v.md")]
                public static class PureBad
                {
                    private static readonly byte[] BadField = [];

                    public static byte[] BadReturn(byte[] data) => data;

                    public static int BadAlloc()
                    {
                        byte[] buf = new byte[4];
                        return buf.Length;
                    }

                    public static int BadCollectionExpr()
                    {
                        byte[] buf = [1, 2, 3];
                        return buf.Length;
                    }

                    public static int BadAssign(byte[] data)
                    {
                        data[0] = 1;
                        return data[0];
                    }

                    public static int BadCompound(byte[] data)
                    {
                        data[0] += 1;
                        return data[0];
                    }

                    public static int BadIncrement(byte[] data)
                    {
                        data[0]++;
                        return data[0];
                    }

                    public static int BadArrayClear(byte[] data)
                    {
                        Array.Clear(data);
                        return data.Length;
                    }

                    public static int BadBlockCopy(byte[] data)
                    {
                        Buffer.BlockCopy(data, 0, data, 0, 1);
                        return data.Length;
                    }

                    public static int BadAsSpan(byte[] data)
                    {
                        Span<byte> writable = data.AsSpan();
                        return writable.Length;
                    }

                    public static int BadNewSpan(byte[] data)
                    {
                        var writable = new Span<byte>(data);
                        return writable.Length;
                    }

                    public static int BadRefElem(byte[] data)
                    {
                        Touch(ref data[0]);
                        return data[0];
                    }

                    private static void Touch(ref byte b) => b = 0;
                }

                [FloorplanSpec("AllocOk.cs.v.md")]
                public static class AllocOk
                {
                    public static byte[] CloneAndTouch(byte[] data)
                    {
                        byte[] copy = new byte[data.Length];
                        if (copy.Length > 0)
                        {
                            copy[0] = 1;
                        }

                        return copy;
                    }
                }
                """;

            SyntaxTree tree = CSharpSyntaxTree.ParseText(violatingSource, path: "PureBad.g.cs");
            MetadataReference[] refs =
            [
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(FloorplanSpecAttribute).Assembly.Location),
            ];
            string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location) ?? string.Empty;
            string sysRuntime = Path.Combine(runtimeDir, "System.Runtime.dll");
            if (File.Exists(sysRuntime))
            {
                refs = [.. refs, MetadataReference.CreateFromFile(sysRuntime)];
            }

            CSharpCompilation comp = CSharpCompilation.Create(
                "PureBytesTestAsm",
                [tree],
                refs,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            ImmutableArray<AdditionalText> addFiles = ImmutableArray.Create<AdditionalText>(
                new MemoryAdditionalText("PureBad.cs.v.md", "# Demo/PureBad\n## Permissions\n- Only: `pure`\n"),
                new MemoryAdditionalText("AllocOk.cs.v.md", "# Demo/AllocOk\n## Permissions\n- Only: `alloc`\n"));

            ImmutableArray<Diagnostic> diags = await comp
                .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new FloorplanBoundaryAnalyzer()), new AnalyzerOptions(addFiles))
                .GetAnalyzerDiagnosticsAsync();

            List<string> fp0003 = diags
                .Where(static d => d.Id == "FP0003")
                .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
                .ToList();

            Assert.Contains(fp0003, static m => m.Contains("BadField", StringComparison.Ordinal));
            Assert.Contains(fp0003, static m => m.Contains("BadReturn", StringComparison.Ordinal));
            Assert.Contains(fp0003, static m => m.Contains("array allocation", StringComparison.Ordinal));
            Assert.Contains(fp0003, static m => m.Contains("array element mutation", StringComparison.Ordinal));
            Assert.Contains(fp0003, static m => m.Contains("System.Array.Clear", StringComparison.Ordinal));
            Assert.Contains(fp0003, static m => m.Contains("System.Buffer.BlockCopy", StringComparison.Ordinal));
            Assert.Contains(fp0003, static m => m.Contains("writable view", StringComparison.Ordinal));
            Assert.Contains(fp0003, static m => m.Contains("writable span/memory view", StringComparison.Ordinal));
            Assert.Contains(fp0003, static m => m.Contains("by-ref array element mutation", StringComparison.Ordinal));
            Assert.DoesNotContain(fp0003, static m => m.Contains("CloneAndTouch", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ForeignAxiomsAndMutableInvariants_CoverBitVecStringDecimalIncrementAndErrorBranches()
    {
        string dir = CreateTempDir();
        try
        {
            // 1. Foreign spec exercising decimal, string (with len()), bool, and bv mode
            string goSpec = Path.Combine(dir, "math.go.v.md");
            File.WriteAllText(goSpec, """
                # go/math

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: unbounded

                ## Behavior

                ### `Scale(v: decimal, flag: bool) -> decimal`
                - Given `v >= 0.0`
                - When `flag == true`, returns `result >= v`
                - Returns `result >= 0.0`

                ### `Tag(s: str) -> str`
                - Given `len(s) >= 1`
                - Returns `len(result) >= 1`
                """);
            string goDigest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(goSpec)));
            File.WriteAllText(goSpec + ".verified.json", $$"""
                {
                  "schema_version": "verifiedmark-report/0.3",
                  "profile": "verifiedmark-go/0.2",
                  "passed": true,
                  "stage": "ok",
                  "diagnostics": [],
                  "digests": { "math.go.v.md": "{{goDigest}}" },
                  "evidence": [
                    {
                      "spec": "math.go.v.md",
                      "spec_digest": "{{goDigest}}",
                      "core": "verifiedmark-core/0.3",
                      "profile": "verifiedmark-go/0.2",
                      "effective_policy": {
                        "permissions": { "mode": "only", "capabilities": ["pure"] },
                        "overflow": "unbounded"
                      },
                      "checked_inputs": {},
                      "eligible": true
                    }
                  ]
                }
                """);

            string bvForeign = Path.Combine(dir, "bits.wasm.v.md");
            File.WriteAllText(bvForeign, """
                # wasm/bits

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: bv

                ## Behavior

                ### `Mask(x: i32) -> i32`
                - Returns `result == (x & 255)`
                """);
            string bvDigest = "blake3:" + Blake3Hash.HashHexLower(File.ReadAllBytes(bvForeign));
            File.WriteAllText(bvForeign + ".verified.json", $$"""
                {
                  "schema_version": "verifiedmark-report/0.3",
                  "profile": "verifiedmark-wasm/0.3",
                  "passed": true,
                  "stage": "ok",
                  "diagnostics": [],
                  "digests": { "bits.wasm.v.md": "{{bvDigest}}" },
                  "evidence": [
                    {
                      "spec": "bits.wasm.v.md",
                      "spec_digest": "{{bvDigest}}",
                      "core": "verifiedmark-core/0.3",
                      "profile": "verifiedmark-wasm/0.3",
                      "effective_policy": {
                        "permissions": { "mode": "only", "capabilities": ["pure"] },
                        "overflow": "bv"
                      },
                      "checked_inputs": {},
                      "eligible": true
                    }
                  ]
                }
                """);

            string consumerSpec = Path.Combine(dir, "Poly.cs.v.md");
            File.WriteAllText(consumerSpec, """
                # Demo/Poly

                ## Permissions
                - Only: `pure`

                ## Imports
                - `GoMath` from `math.go.v.md` (allow: `pure`)

                ## Invariants
                - `StepBox`: `Count >= 0`

                ## Behavior

                ### `ApplyScale(v: decimal) -> decimal`
                - Given `v >= 0.0`
                - Returns `result >= v`

                ### `WrapTag(s: string) -> string`
                - Given `is_ascii(s)`
                - Given `len(s) >= 1`
                - Returns `len(result) >= 1`

                ### `Adjust(box: StepBox) -> unit`
                - Given `box.Count >= 2`
                """);
            File.WriteAllText(Path.Combine(dir, "Poly.g.cs"), """
                using Floorplan;

                namespace Demo;

                public sealed class StepBox
                {
                    public int Count { get; set; }
                }

                public static class GoMath
                {
                    public static decimal Scale(decimal v, bool flag) => v;
                    public static string Tag(string s) => s;
                }

                [FloorplanSpec("Poly.cs.v.md")]
                public static class Poly
                {
                    public static decimal ApplyScale(decimal v) => GoMath.Scale(v, true);

                    public static string WrapTag(string s) => GoMath.Tag(s);

                    public static void Adjust(StepBox box)
                    {
                        int local = 2;
                        local += 1;
                        local -= 1;
                        local *= 2;
                        local /= 2;
                        local %= 5;
                        local++;
                        local--;
                        box.Count++;
                        box.Count--;
                        box.Count = local;
                        if (box.Count == 0)
                        {
                            return;
                        }
                    }
                }
                """);

            var solver = new Z3Solver();
            VerifyReport okPoly = await CoreProofRunner.VerifyTargetAsync(consumerSpec, solver);
            Assert.True(okPoly.Passed, string.Join("; ", okPoly.Issues.Select(static i => i.Message)));

            // 2. BitVec foreign axiom + bv compound assignment
            string bvSpec = Path.Combine(dir, "BvUse.cs.v.md");
            File.WriteAllText(bvSpec, """
                # Demo/BvUse

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: bv

                ## Imports
                - `Bits` from `bits.wasm.v.md` (allow: `pure`)

                ## Behavior

                ### `LowByte(x: int) -> int`
                - Returns `result == (x & 255)`
                """);
            File.WriteAllText(Path.Combine(dir, "BvUse.g.cs"), """
                using Floorplan;

                namespace Demo;

                public static class Bits
                {
                    public static int Mask(int x) => x & 255;
                }

                [FloorplanSpec("BvUse.cs.v.md")]
                public static class BvUse
                {
                    public static int LowByte(int x)
                    {
                        int r = Bits.Mask(x);
                        r += 0;
                        r -= 0;
                        r *= 1;
                        return r;
                    }
                }
                """);

            VerifyReport okBv = await CoreProofRunner.VerifyTargetAsync(bvSpec, solver);
            Assert.True(okBv.Passed, string.Join("; ", okBv.Issues.Select(static i => i.Message)));

            // 3. Unimported foreign binding & return-type mismatch fail closed
            string badSpec = Path.Combine(dir, "BadForeign.cs.v.md");
            File.WriteAllText(badSpec, """
                # Demo/BadForeign

                ## Permissions
                - Only: `pure`

                ## Imports
                - `GoMath` from `math.go.v.md` (allow: `pure`)

                ## Behavior

                ### `CallUnimported(x: int) -> int`
                - Returns `result >= 0`

                ### `WrongReturn(s: string) -> int`
                - Given `len(s) >= 1`
                - Returns `result >= 0`

                ### `MissingFn(x: int) -> int`
                - Returns `result >= 0`
                """);
            File.WriteAllText(Path.Combine(dir, "BadForeign.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("unimported.rs.v.md")]
                public static class SecretRust
                {
                    public static int Magic(int x) => x;
                }

                public static class GoMathBad
                {
                    public static int Tag(string s) => 0;
                }

                [FloorplanSpec("BadForeign.cs.v.md")]
                public static class BadForeign
                {
                    public static int CallUnimported(int x) => SecretRust.Magic(x);
                    public static int WrongReturn(string s) => GoMath.Tag(s).Length;
                    public static int MissingFn(int x) => GoMath.Scale(x, true) > 0m ? 1 : 0;
                }
                """);

            VerifyReport badForeign = await CoreProofRunner.VerifyTargetAsync(badSpec, solver);
            Assert.False(badForeign.Passed);
            Assert.Contains(badForeign.Issues, static i => i.Target == "CallUnimported" && i.Message.Contains("not backed by a verified", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"floorplan-fu-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private sealed class MemoryAdditionalText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}
