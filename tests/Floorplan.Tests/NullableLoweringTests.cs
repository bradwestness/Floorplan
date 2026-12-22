using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Floorplan.Analyzers;
using Floorplan.Tool.Verification;
using Floorplan.Verification;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tests;

public sealed class NullableLoweringTests
{
    [Fact]
    public async Task NullablePropertiesMethodsCoalesceAndConversions_ProveWithZ3()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-nullable-core-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "NullableCore.cs.v.md"), """
                # Demo/NullableCore

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Behavior

                ### `ClampWithCap(qty: int, cap: int?) -> int`
                - Given `qty >= 0`
                - Given `cap != null implies cap.Value >= 0`
                - When `cap == null`, returns `result == qty`
                - When `cap != null and qty > cap.Value`, returns `result == cap.Value`
                - Returns `result >= 0`

                ### `CoalesceShortCircuit(cap: int?, divisor: int) -> int`
                - Given `cap == null implies divisor != 0`
                - When `cap != null`, returns `result == cap.Value`
                - When `cap == null`, returns `result == 100 / divisor`

                ### `FallbackChain(a: int?, b: int?) -> int?`
                - When `a != null`, returns `result == a`
                - When `a == null`, returns `result == b`

                ### `TryPositive(x: int) -> int?`
                - When `x <= 0`, returns `result == null`
                - When `x > 0`, returns `result != null and result.Value == x`

                ### `UnwrapAndLiftDecimal(n: int?) -> decimal?`
                - Given `n != null`
                - Returns `result != null and result.Value == n.Value`

                ### `GetOrFallback(x: int?, fallback: int) -> int`
                - When `x.HasValue`, returns `result == x.Value`
                - When `not x.HasValue`, returns `result == fallback`

                ### `DefaultZero(x: int?) -> int`
                - When `not x.HasValue`, returns `result == 0`
                - When `x.HasValue`, returns `result == x.Value`

                ### `IsDraftStatus(status: NullableStatus?) -> bool`
                - Returns `result == (status.HasValue and status.Value == NullableStatus.Draft)`
                """);

            File.WriteAllText(Path.Combine(tempDir, "NullableCore.g.cs"), """
                using Floorplan;

                namespace Demo;

                public enum NullableStatus { Draft, Confirmed }

                [FloorplanSpec("NullableCore.cs.v.md")]
                public static class NullableCore
                {
                    public static int ClampWithCap(int qty, int? cap)
                    {
                        if (cap.HasValue && qty > cap.Value)
                        {
                            return cap.Value;
                        }

                        return qty;
                    }

                    public static int CoalesceShortCircuit(int? cap, int divisor)
                    {
                        return cap ?? (100 / divisor);
                    }

                    public static int? FallbackChain(int? a, int? b)
                    {
                        return a ?? b;
                    }

                    public static int? TryPositive(int x)
                    {
                        if (x <= 0)
                        {
                            return null;
                        }

                        return new int?(x);
                    }

                    public static decimal? UnwrapAndLiftDecimal(int? n)
                    {
                        int unwrapped = (int)n;
                        decimal? lifted = unwrapped;
                        return lifted;
                    }

                    public static int GetOrFallback(int? x, int fallback)
                    {
                        return x.GetValueOrDefault(fallback);
                    }

                    public static int DefaultZero(int? x)
                    {
                        return x.GetValueOrDefault();
                    }

                    public static bool IsDraftStatus(NullableStatus? status)
                    {
                        return status == NullableStatus.Draft;
                    }
                }
                """);

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(tempDir, new Z3Solver());
            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => $"[{i.Stage}] {i.Target}: {i.Message}")));
            Assert.True(report.ProofsProved >= 15);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task NullableValueAccessSafety_CatchesUnguardedValueAndCast()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-nullable-unsafe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "UnsafeNullable.cs.v.md"), """
                # Demo/UnsafeNullable

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `BadProp(x: int?) -> int`
                - Returns `result == x.Value`

                ### `BadCast(x: int?) -> int`
                - Returns `result == x.Value`
                """);

            File.WriteAllText(Path.Combine(tempDir, "UnsafeNullable.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("UnsafeNullable.cs.v.md")]
                public static class UnsafeNullable
                {
                    public static int BadProp(int? x) => x.Value;
                    public static int BadCast(int? x) => (int)x;
                }
                """);

            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(tempDir, new Z3Solver());
            Assert.False(report.Passed);
            Assert.Contains(report.Issues, static i => i.Target == "BadProp" && i.Message.Contains("Nullable<T>.Value access safety", StringComparison.Ordinal));
            Assert.Contains(report.Issues, static i => i.Target == "BadCast" && i.Message.Contains("Nullable<T>.Value access safety", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task NullableLiftedOperatorsThreeValuedBoolAndBitVec_ProveWithZ3()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-nullable-lifted-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "LiftedOps.cs.v.md"), """
                # Demo/LiftedOps

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: checked

                ## Behavior

                ### `LiftedDiv(a: int?, b: int?) -> int?`
                - Given `a != null and b != null implies (b.Value != 0 and not (a.Value == -2147483648 and b.Value == -1))`
                - When `a == null or b == null`, returns `result == null`
                - When `a != null and b != null`, returns `result != null and result.Value == a.Value / b.Value`

                ### `LiftedNegate(a: int?) -> int?`
                - Given `a != null implies a.Value > -2147483648`
                - When `a == null`, returns `result == null`
                - When `a != null`, returns `result != null and result.Value == -a.Value`

                ### `LiftedLessOrEqual(a: int?, b: int?) -> bool`
                - When `a == null or b == null`, returns `result == false`
                - When `a != null and b != null`, returns `result == (a.Value <= b.Value)`

                ### `BoolAnd3Valued(a: bool?, b: bool?) -> bool?`
                - When `(a != null and not a.Value) or (b != null and not b.Value)`, returns `result != null and result.Value == false`
                - When `a != null and a.Value and b != null and b.Value`, returns `result != null and result.Value == true`
                - When `(a == null and (b == null or b.Value)) or (b == null and (a == null or a.Value))`, returns `result == null`

                ### `BoolOr3Valued(a: bool?, b: bool?) -> bool?`
                - When `(a != null and a.Value) or (b != null and b.Value)`, returns `result != null and result.Value == true`
                - When `a != null and not a.Value and b != null and not b.Value`, returns `result != null and result.Value == false`
                - When `(a == null and (b == null or not b.Value)) or (b == null and (a == null or not a.Value))`, returns `result == null`

                ### `BoolNotAndXor(a: bool?, b: bool?) -> bool?`
                - When `a == null or b == null`, returns `result == null`
                - When `a != null and b != null`, returns `result != null and result.Value == (not a.Value != b.Value)`
                """);

            File.WriteAllText(Path.Combine(tempDir, "LiftedOps.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("LiftedOps.cs.v.md")]
                public static class LiftedOps
                {
                    public static int? LiftedDiv(int? a, int? b) => a / b;
                    public static int? LiftedNegate(int? a) => -a;
                    public static bool LiftedLessOrEqual(int? a, int? b) => a <= b;
                    public static bool? BoolAnd3Valued(bool? a, bool? b) => a & b;
                    public static bool? BoolOr3Valued(bool? a, bool? b) => a | b;
                    public static bool? BoolNotAndXor(bool? a, bool? b) => (!a) ^ b;
                }
                """);

            File.WriteAllText(Path.Combine(tempDir, "LiftedBitVec.cs.v.md"), """
                # Demo/LiftedBitVec

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: bv

                ## Behavior

                ### `MaskOrNull(a: int?, b: int?) -> int?`
                - When `a == null or b == null`, returns `result == null`
                - When `a != null and b != null`, returns `result != null and result.Value == (~a.Value & b.Value)`
                """);

            File.WriteAllText(Path.Combine(tempDir, "LiftedBitVec.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("LiftedBitVec.cs.v.md")]
                public static class LiftedBitVec
                {
                    public static int? MaskOrNull(int? a, int? b) => (~a) & b;
                }
                """);

            var solver = new Z3Solver();
            VerifyReport report = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.True(report.Passed, string.Join("; ", report.Issues.Select(static i => $"[{i.Stage}] {i.Target}: {i.Message}")));
            Assert.True(report.ProofsProved >= 14);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task NullablePatternsAndExhaustiveSwitches_ProveAndCatchMissingNull()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-nullable-pat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "NullablePatterns.cs.v.md"), """
                # Demo/NullablePatterns

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `SwitchExhaustive(x: int?) -> int`
                - When `x == null`, returns `result == 0`
                - When `x != null and x.Value > 100`, returns `result == 100`
                - When `x != null and x.Value <= 100`, returns `result == x.Value`

                ### `IfPatternBind(x: int?) -> int`
                - When `x != null and x.Value > 0`, returns `result == x.Value`
                - When `x == null or x.Value <= 0`, returns `result == 0`

                ### `TernaryAndTypePattern(x: int?) -> int`
                - When `x != null`, returns `result == x.Value`
                - When `x == null`, returns `result == -1`

                ### `IsNullChecks(x: int?) -> bool`
                - Returns `result == (x != null and x.Value != 5)`
                """);

            File.WriteAllText(Path.Combine(tempDir, "NullablePatterns.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("NullablePatterns.cs.v.md")]
                public static class NullablePatterns
                {
                    public static int SwitchExhaustive(int? x) => x switch
                    {
                        null => 0,
                        > 100 => 100,
                        int v => v,
                    };

                    public static int IfPatternBind(int? x)
                    {
                        if (x is int v && v > 0)
                        {
                            return v;
                        }

                        return 0;
                    }

                    public static int TernaryAndTypePattern(int? x)
                    {
                        if (x is not int)
                        {
                            return -1;
                        }

                        return x is int v ? v : -1;
                    }

                    public static bool IsNullChecks(int? x) => x is not null && x is not 5;
                }
                """);

            var solver = new Z3Solver();
            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => $"[{i.Stage}] {i.Target}: {i.Message}")));

            // Switch missing null case must fail switch exhaustiveness obligation!
            File.WriteAllText(Path.Combine(tempDir, "NullablePatterns.cs.v.md"), """
                # Demo/NullablePatterns

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `MissingNullSwitch(x: int?) -> int`
                - Returns `result >= -1`
                """);

            File.WriteAllText(Path.Combine(tempDir, "NullablePatterns.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("NullablePatterns.cs.v.md")]
                public static class NullablePatterns
                {
                    public static int MissingNullSwitch(int? x) => x switch
                    {
                        > 0 => 1,
                        <= 0 => -1,
                    };
                }
                """);

            VerifyReport missingNullReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.False(missingNullReport.Passed);
            Assert.Contains(missingNullReport.Issues, static i => i.Stage == "proof" && i.Message.Contains("switch expression exhaustiveness", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void NullableContractsAndGuards_EmitWorkingGuardsAndRejectInvalidUsage()
    {
        const string validSpec = """
            # Demo/NullableGuards

            ## Permissions
            - Only: `pure`

            ## Behavior

            ### `Clamp(qty: int, cap: int?, other: int?) -> int`
            - Given `qty >= 0`
            - Given `cap != null implies cap.Value >= 0`
            - Given `cap.HasValue implies cap.Value <= 100`
            - Given `cap == other or other == null`
            - Returns `result >= 0`
            """;

        const string validCode = """
            using Floorplan;

            namespace Demo;

            [FloorplanSpec("NullableGuards.cs.v.md")]
            public static class NullableGuards
            {
                public static int Clamp(int qty, int? cap, int? other) => cap.HasValue && qty > cap.Value ? cap.Value : qty;
            }
            """;

        string trustedAssemblies = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        List<MetadataReference> references = trustedAssemblies
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(FloorplanSpecAttribute).Assembly.Location));

        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName: "FloorplanNullableGuardTest_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            syntaxTrees: [CSharpSyntaxTree.ParseText(validCode, path: "NullableGuards.g.cs")],
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: [new MemoryAdditionalText("NullableGuards.cs.v.md", validSpec)]);

        driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updatedCompilation, out ImmutableArray<Diagnostic> diags);
        Assert.Empty(diags);

        using var peStream = new MemoryStream();
        EmitResult emit = updatedCompilation.Emit(peStream);
        Assert.True(emit.Success, string.Join("; ", emit.Diagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture))));

        peStream.Position = 0;
        var loadContext = new CollectibleContext();
        try
        {
            Assembly assembly = loadContext.LoadFromStream(peStream);
            Type guardsType = assembly.GetType("Demo.NullableGuardsGuards")!;
            MethodInfo checkMethod = guardsType.GetMethod("CheckClamp", BindingFlags.Public | BindingFlags.Static)!;

            Assert.Equal(true, checkMethod.Invoke(null, [10, null, null]));
            Assert.Equal(true, checkMethod.Invoke(null, [10, 50, 50]));
            Assert.Equal(true, checkMethod.Invoke(null, [10, 50, null]));
            Assert.Equal(false, checkMethod.Invoke(null, [10, -1, null]));
            Assert.Equal(false, checkMethod.Invoke(null, [10, 101, null]));
            Assert.Equal(false, checkMethod.Invoke(null, [10, 50, 60]));
        }
        finally
        {
            loadContext.Unload();
        }

        // Invalid nullable contract expressions must fail closed in SmtEncoder AND GuardExprLowerer.
        var nullables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["cap"] = "int",
            ["flag"] = "bool",
        };
        Assert.Equal("(not cap.HasValue)", SmtEncoder.Encode(ContractExprParser.Parse("cap == null"), nullableUnderlyingTypes: nullables));
        Assert.Equal("cap.HasValue", SmtEncoder.Encode(ContractExprParser.Parse("null != cap"), nullableUnderlyingTypes: nullables));
        Assert.Equal("true", SmtEncoder.Encode(ContractExprParser.Parse("null == null"), nullableUnderlyingTypes: nullables));
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(ContractExprParser.Parse("cap > 0"), nullableUnderlyingTypes: nullables));
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(ContractExprParser.Parse("cap == 5"), nullableUnderlyingTypes: nullables));
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(ContractExprParser.Parse("cap == flag"), nullableUnderlyingTypes: nullables));
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(ContractExprParser.Parse("x == null"), nullableUnderlyingTypes: nullables));
        Assert.Throws<NotSupportedException>(() => SmtEncoder.Encode(ContractExprParser.Parse("cap + 1 == 2"), nullableUnderlyingTypes: nullables));

        const string invalidCapSpec = """
            # Demo/NullableGuards

            ## Behavior

            ### `Clamp(qty: int, cap: int?, other: int?) -> int`
            - Given `cap == 5`
            """;

        GeneratorDriver badDriver1 = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: [new MemoryAdditionalText("NullableGuards.cs.v.md", invalidCapSpec)]);
        badDriver1.RunGeneratorsAndUpdateCompilation(compilation, out _, out ImmutableArray<Diagnostic> badDiags1);
        Assert.Contains(badDiags1, static d => d.Id == "FP0001");

        const string invalidQtySpec = """
            # Demo/NullableGuards

            ## Behavior

            ### `Clamp(qty: int, cap: int?, other: int?) -> int`
            - Given `qty == null`
            """;

        GeneratorDriver badDriver2 = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: [new MemoryAdditionalText("NullableGuards.cs.v.md", invalidQtySpec)]);
        badDriver2.RunGeneratorsAndUpdateCompilation(compilation, out _, out ImmutableArray<Diagnostic> badDiags2);
        Assert.Contains(badDiags2, static d => d.Id == "FP0001");

        // C3: Generated Check* / Ensure* must catch InvalidOperationException from unguarded cap.Value access.
        const string unguardedValueSpec = """
            # Demo/UnguardedValueGuard

            ## Behavior

            ### `CheckVal(cap: int?) -> int`
            - Given `cap.Value >= 0`
            - Returns `result >= 0`
            """;

        const string unguardedValueCode = """
            using Floorplan;

            namespace Demo;

            [FloorplanSpec("UnguardedValueGuard.cs.v.md")]
            public static class UnguardedValueGuard
            {
                public static int CheckVal(int? cap) => cap.GetValueOrDefault();
            }
            """;

        CSharpCompilation unguardedComp = CSharpCompilation.Create(
            assemblyName: "FloorplanUnguardedGuardTest_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            syntaxTrees: [CSharpSyntaxTree.ParseText(unguardedValueCode, path: "UnguardedValueGuard.g.cs")],
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver unguardedDriver = CSharpGeneratorDriver.Create(
            generators: [new FloorplanSpecGenerator().AsSourceGenerator()],
            additionalTexts: [new MemoryAdditionalText("UnguardedValueGuard.cs.v.md", unguardedValueSpec)]);
        unguardedDriver.RunGeneratorsAndUpdateCompilation(unguardedComp, out Compilation updatedUnguarded, out ImmutableArray<Diagnostic> unguardedDiags);
        Assert.Empty(unguardedDiags);

        using var unguardedPe = new MemoryStream();
        Assert.True(updatedUnguarded.Emit(unguardedPe).Success);
        unguardedPe.Position = 0;
        var unguardedCtx = new CollectibleContext();
        try
        {
            Assembly asm = unguardedCtx.LoadFromStream(unguardedPe);
            Type gType = asm.GetType("Demo.UnguardedValueGuardGuards")!;
            MethodInfo checkVal = gType.GetMethod("CheckCheckVal", BindingFlags.Public | BindingFlags.Static)!;
            MethodInfo ensureVal = gType.GetMethod("EnsureCheckVal", BindingFlags.Public | BindingFlags.Static)!;

            Assert.Equal(false, checkVal.Invoke(null, [null]));
            Assert.Equal(true, checkVal.Invoke(null, [5]));
            TargetInvocationException tie = Assert.Throws<TargetInvocationException>(() => ensureVal.Invoke(null, [null]));
            ArgumentException argEx = Assert.IsType<ArgumentException>(tie.InnerException);
            Assert.IsType<InvalidOperationException>(argEx.InnerException);
        }
        finally
        {
            unguardedCtx.Unload();
        }
    }

    [Fact]
    public async Task AuditRegressions_AllNullableSoundnessAndEdgeCases()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"floorplan-nullable-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // Positive proofs: H6 (int? ?? decimal), H7 (narrowed and-patterns), M12 (bv64 lifted shift), L13 (expr && / is not int v flow), C2 ((decimal?)5).
            File.WriteAllText(Path.Combine(tempDir, "AuditPass.cs.v.md"), """
                # Demo/AuditPass

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `CoalesceIntToDecimal(a: int?, fallback: decimal) -> decimal`
                - When `a != null`, returns `result == a.Value`
                - When `a == null`, returns `result == fallback`

                ### `CoalesceIntToNullableDecimal(a: int?, fallback: decimal?) -> decimal?`
                - When `a != null`, returns `result != null and result.Value == a.Value`
                - When `a == null`, returns `result == fallback`

                ### `LiftConstDecimal() -> decimal?`
                - Returns `result != null and result.Value == 5.0`

                ### `InRangePattern(x: int?) -> bool`
                - Returns `result == (x != null and x.Value > 0 and x.Value < 10)`

                ### `BoundAndPattern(x: int?) -> int`
                - When `x != null and x.Value > 0`, returns `result == x.Value`
                - When `x == null or x.Value <= 0`, returns `result == 0`

                ### `NotNullAndPattern(x: int?) -> int`
                - When `x != null`, returns `result == x.Value`
                - When `x == null`, returns `result == -1`

                ### `ExprAndPattern(x: int?) -> bool`
                - Returns `result == (x != null and x.Value > 0)`

                ### `NegatedFlowPattern(x: int?) -> int`
                - When `x != null`, returns `result == x.Value`
                - When `x == null`, returns `result == 0`

                ### `OrAndNotPattern(x: int?) -> bool`
                - Returns `result == (x == null or x.Value > 0)`

                ### `NullOnLeftEquality(x: int?) -> bool`
                - Returns `result == (x == null)`
                """);

            File.WriteAllText(Path.Combine(tempDir, "AuditPass.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("AuditPass.cs.v.md")]
                public static class AuditPass
                {
                    public static decimal CoalesceIntToDecimal(int? a, decimal fallback) => a ?? fallback;
                    public static decimal? CoalesceIntToNullableDecimal(int? a, decimal? fallback) => a ?? fallback;
                    public static decimal? LiftConstDecimal() => (decimal?)5;
                    public static bool InRangePattern(int? x) => x is > 0 and < 10;
                    public static int BoundAndPattern(int? x) => x is int v and > 0 ? v : 0;
                    public static int NotNullAndPattern(int? x) => x is not null and int v ? v : -1;
                    public static bool ExprAndPattern(int? x) => x is int v && v > 0;

                    public static int NegatedFlowPattern(int? x)
                    {
                        if (x is not int v)
                        {
                            return 0;
                        }

                        return v;
                    }

                    public static bool OrAndNotPattern(int? x) => !(x is int v) || v > 0;

                    public static bool NullOnLeftEquality(int? x) => null == x;
                }
                """);

            File.WriteAllText(Path.Combine(tempDir, "AuditShift64.cs.v.md"), """
                # Demo/AuditShift64

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: bv

                ## Behavior

                ### `ShiftLeftOne(x: long?) -> long?`
                - When `x == null`, returns `result == null`
                - When `x != null`, returns `result != null and result.Value == (x.Value << 1)`

                ### `ShiftCheckedNarrow(x: long?, s: long?) -> long?`
                - Given `s != null implies (s.Value >= 0 and s.Value <= 63)`
                - When `x == null or s == null`, returns `result == null`
                - When `x != null and s != null`, returns `result != null and result.Value == (x.Value >> s.Value)`

                ### `ShiftNullCount(x: long?) -> long?`
                - Returns `result == null`
                """);

            File.WriteAllText(Path.Combine(tempDir, "AuditShift64.g.cs"), """
                using Floorplan;

                namespace Demo;

                [FloorplanSpec("AuditShift64.cs.v.md")]
                public static class AuditShift64
                {
                    public static long? ShiftLeftOne(long? x) => x << 1;
                    public static long? ShiftCheckedNarrow(long? x, long? s) => x >> checked((int?)s);
                    public static long? ShiftNullCount(long? x) => x << (int?)null;
                }
                """);

            var solver = new Z3Solver();
            VerifyReport passReport = await CoreProofRunner.VerifyDirectoryAsync(tempDir, solver);
            Assert.True(passReport.Passed, string.Join("; ", passReport.Issues.Select(static i => $"[{i.Stage}] {i.Target}: {i.Message}")));

            // Negative soundness regressions: C1, C2, H4, H5, H9, H10, M11 MUST all be rejected!
            string negDir = Path.Combine(tempDir, "neg");
            Directory.CreateDirectory(negDir);

            File.WriteAllText(Path.Combine(negDir, "AuditReject.cs.v.md"), """
                # Demo/AuditReject

                ## Permissions
                - Only: `pure`

                ## Behavior

                ### `C1UnwrapDefault() -> int?`
                - Returns `result == null`

                ### `C1UnwrapDefaultEq() -> bool`
                - Returns `result == true`

                ### `C2NarrowLong(x: long?) -> int`
                - Given `x != null`
                - Returns `result == x.Value`

                ### `C2TruncDec() -> int?`
                - Returns `result != null and result.Value == 2`

                ### `H4DropRelationalLeft(x: int?) -> bool`
                - Returns `result == false`

                ### `H5ContractlessUnsafe(x: int?) -> int`
                | x | returns |
                | --- | --- |
                | 5 | 5 |

                ### `H9NullableStruct() -> bool`
                - Returns `result == false`

                ### `H10UnsignedNullable(a: uint?, b: uint?) -> uint?`
                - Returns `result == a`
                """);

            File.WriteAllText(Path.Combine(negDir, "AuditReject.g.cs"), """
                using Floorplan;

                namespace Demo;

                public readonly record struct FlagStruct(bool HasValue);

                [FloorplanSpec("AuditReject.cs.v.md")]
                public static class AuditReject
                {
                    public static int? C1UnwrapDefault() => (int)default(int?);
                    public static bool C1UnwrapDefaultEq() => (int)default(int?) == null;
                    public static int C2NarrowLong(long? x) => (int)x;
                    public static int? C2TruncDec() => (int?)1.9m;
                    public static bool H4DropRelationalLeft(int? x) => x.Value < default(int?);
                    public static int H5ContractlessUnsafe(int? x) => x.Value;

                    public static bool H9NullableStruct()
                    {
                        FlagStruct? f = new FlagStruct(false);
                        return f.HasValue;
                    }

                    public static uint? H10UnsignedNullable(uint? a, uint? b) => a - b;
                }
                """);

            File.WriteAllText(Path.Combine(negDir, "AuditBvReject.cs.v.md"), """
                # Demo/AuditBvReject

                ## Permissions
                - Only: `pure`

                ## Limits
                - Overflow: bv

                ## Behavior

                ### `M11EnumArith(e: BvKind?, x: int?) -> BvKind?`
                - Returns `result == e`
                """);

            File.WriteAllText(Path.Combine(negDir, "AuditBvReject.g.cs"), """
                using Floorplan;

                namespace Demo;

                public enum BvKind { Zero = 0, One = 1 }

                [FloorplanSpec("AuditBvReject.cs.v.md")]
                public static class AuditBvReject
                {
                    public static BvKind? M11EnumArith(BvKind? e, int? x) => e + x;
                }
                """);

            VerifyReport rejectReport = await CoreProofRunner.VerifyDirectoryAsync(negDir, solver);
            Assert.False(rejectReport.Passed);
            string[] expectedTargets =
            [
                "C1UnwrapDefault",
                "C1UnwrapDefaultEq",
                "C2NarrowLong",
                "C2TruncDec",
                "H4DropRelationalLeft",
                "H5ContractlessUnsafe",
                "H9NullableStruct",
                "H10UnsignedNullable",
                "M11EnumArith",
            ];
            foreach (string target in expectedTargets)
            {
                Assert.Contains(rejectReport.Issues, i => i.Target == target);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class CollectibleContext() : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }

    private sealed class MemoryAdditionalText(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }
}
