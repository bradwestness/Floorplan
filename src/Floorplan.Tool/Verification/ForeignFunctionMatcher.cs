using Floorplan.Spec;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Resolves declared cross-profile foreign imports, enforces <c>## Limits</c> overflow monotonicity,
/// and matches C# binding methods to portable-type foreign <c>## Behavior</c> signatures.
/// </summary>
internal static class ForeignFunctionMatcher
{
    public static VerifiedForeignImport? ResolveForeignImportOrThrow(IMethodSymbol target, LoweringContext context)
    {
        string? attrPath = LoweringContext.GetSpecAttributePath(target.ContainingType);
        bool hasForeignSpecAttr = attrPath is not null
            && attrPath.EndsWith(".v.md", StringComparison.OrdinalIgnoreCase)
            && !attrPath.EndsWith(".cs.v.md", StringComparison.OrdinalIgnoreCase);

        VerifiedForeignImport? matched = TryMatchForeignImport(target.ContainingType, context.ForeignImports);
        if (matched is not null)
        {
            return matched;
        }

        if (hasForeignSpecAttr)
        {
            throw new NotSupportedException(
                $"Cross-profile foreign binding '{target.ContainingType.Name}.{target.Name}' ('{attrPath}') is not backed by a verified '## Imports' entry on the caller.");
        }

        return null;
    }

    public static VerifiedForeignImport? TryMatchForeignImport(
        INamedTypeSymbol? containingType,
        IReadOnlyList<VerifiedForeignImport>? imports)
    {
        if (containingType is null || imports is not { Count: > 0 })
        {
            return null;
        }

        string? attrPath = LoweringContext.GetSpecAttributePath(containingType);
        if (attrPath is not null)
        {
            string normAttr = attrPath.Replace('\\', '/');
            string attrFile = Path.GetFileName(normAttr);
            foreach (VerifiedForeignImport imp in imports)
            {
                string normRel = imp.RelativeImportPath.Replace('\\', '/');
                string normResolved = imp.ResolvedPath.Replace('\\', '/');
                if (string.Equals(normRel, normAttr, StringComparison.OrdinalIgnoreCase)
                    || normResolved.EndsWith("/" + normAttr, StringComparison.OrdinalIgnoreCase)
                    || (!normAttr.Contains('/', StringComparison.Ordinal)
                        && string.Equals(Path.GetFileName(normResolved), attrFile, StringComparison.OrdinalIgnoreCase)))
                {
                    return imp;
                }
            }
        }

        foreach (VerifiedForeignImport imp in imports)
        {
            if (string.Equals(imp.Alias, containingType.Name, StringComparison.Ordinal))
            {
                return imp;
            }
        }

        List<VerifiedForeignImport> ciMatches = imports
            .Where(imp => string.Equals(imp.Alias, containingType.Name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return ciMatches.Count == 1 ? ciMatches[0] : null;
    }

    public static void CheckOverflowCompatibility(IMethodSymbol target, FloorplanSpec foreignSpec, OverflowMode callerOverflow)
    {
        bool violates = callerOverflow != foreignSpec.Overflow
            && !(callerOverflow == OverflowMode.Checked && foreignSpec.Overflow == OverflowMode.Unbounded);
        if (violates)
        {
            throw new NotSupportedException(
                $"Cross-profile foreign call to '{target.ContainingType.Name}.{target.Name}' ('Overflow: {foreignSpec.Overflow}') from '{callerOverflow}' mode violates Limits monotonicity.");
        }
    }

    public static SpecFunction MatchForeignFunction(IMethodSymbol target, FloorplanSpec foreignSpec, OverflowMode overflowMode)
    {
        List<SpecFunction> exact = [];
        List<SpecFunction> normalized = [];
        string targetNorm = NormalizeMethodName(target.Name);

        foreach (SpecFunction fn in foreignSpec.Functions)
        {
            if (fn.Parameters.Count != target.Parameters.Length)
            {
                continue;
            }

            if (string.Equals(fn.Name, target.Name, StringComparison.Ordinal))
            {
                exact.Add(fn);
            }
            else if (string.Equals(NormalizeMethodName(fn.Name), targetNorm, StringComparison.OrdinalIgnoreCase))
            {
                normalized.Add(fn);
            }
        }

        List<SpecFunction> pool = exact.Count > 0 ? exact : normalized;
        List<SpecFunction> typeCompatible = pool
            .Where(fn => AreParametersCompatible(fn, target, overflowMode))
            .ToList();

        if (typeCompatible.Count == 1)
        {
            return typeCompatible[0];
        }

        if (typeCompatible.Count > 1)
        {
            throw new NotSupportedException(
                $"Ambiguous foreign function match for '{target.ContainingType.Name}.{target.Name}' in '{foreignSpec.Name}'.");
        }

        throw new NotSupportedException(
            $"Foreign function '{target.ContainingType.Name}.{target.Name}' with compatible portable parameter types was not found in '## Behavior' of '{foreignSpec.Name}'.");
    }

    public static void ValidatePortableReturnType(IMethodSymbol target, SpecFunction specFn, OverflowMode overflowMode)
    {
        if (!IsPortableScalarTypeCompatible(specFn.ReturnType, target.ReturnType, overflowMode))
        {
            throw new NotSupportedException(
                $"Foreign function '{target.ContainingType.Name}.{target.Name}' return type '{specFn.ReturnType}' is incompatible with C# return type '{target.ReturnType.ToDisplayString()}' in '{overflowMode}' mode.");
        }
    }

    private static bool AreParametersCompatible(SpecFunction fn, IMethodSymbol target, OverflowMode overflowMode)
    {
        for (int i = 0; i < fn.Parameters.Count; i++)
        {
            if (!IsPortableScalarTypeCompatible(fn.Parameters[i].TypeName, target.Parameters[i].Type, overflowMode))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPortableScalarTypeCompatible(string foreignType, ITypeSymbol csType, OverflowMode overflowMode)
    {
        if (csType.SpecialType == SpecialType.System_Void)
        {
            return false;
        }

        string norm = foreignType.Trim().ToLowerInvariant();
        if (overflowMode == OverflowMode.BitVec)
        {
            StructSmtHelper.ValidateBitVecIntegerType(csType, overflowMode);
        }

        return csType.SpecialType switch
        {
            SpecialType.System_Boolean => norm is "bool" or "boolean",
            SpecialType.System_String => norm is "string" or "str",
            SpecialType.System_Decimal => norm is "decimal",
            SpecialType.System_Char => norm is "char",
            SpecialType.System_Int32 => norm is "i32" or "int" or "int32",
            SpecialType.System_Int64 => overflowMode == OverflowMode.Unbounded
                ? norm is "i64" or "long" or "int64" or "int"
                : norm is "i64" or "long" or "int64",
            SpecialType.System_Int16 => norm is "i16" or "short" or "int16",
            SpecialType.System_SByte => norm is "i8" or "sbyte",
            SpecialType.System_Byte => norm is "u8" or "byte",
            SpecialType.System_UInt16 => norm is "u16" or "ushort" or "uint16",
            SpecialType.System_UInt32 => norm is "u32" or "uint" or "uint32",
            SpecialType.System_UInt64 => norm is "u64" or "ulong" or "uint64",
            _ => false,
        };
    }

    private static string NormalizeMethodName(string name)
    {
        return name.Replace("_", string.Empty, StringComparison.Ordinal);
    }

    public static HashSet<string> CollectForeignRealIds(IMethodSymbol target, SpecFunction specFn)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (OverflowObligations.IsDecimalType(target.ReturnType))
        {
            ids.Add("result");
        }

        for (int i = 0; i < specFn.Parameters.Count; i++)
        {
            if (OverflowObligations.IsDecimalType(target.Parameters[i].Type))
            {
                ids.Add(specFn.Parameters[i].Name);
            }
        }

        return ids;
    }

    public static HashSet<string> CollectForeignStringIds(IMethodSymbol target, SpecFunction specFn)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (target.ReturnType.SpecialType == SpecialType.System_String)
        {
            ids.Add("result");
        }

        for (int i = 0; i < specFn.Parameters.Count; i++)
        {
            if (target.Parameters[i].Type.SpecialType == SpecialType.System_String)
            {
                ids.Add(specFn.Parameters[i].Name);
            }
        }

        return ids;
    }

    public static Dictionary<string, int> CollectForeignBitVecWidths(IMethodSymbol target, SpecFunction specFn, OverflowMode overflowMode)
    {
        var widths = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!Floorplan.Verification.BitVecSmt.IsBitVec(overflowMode))
        {
            return widths;
        }

        int retWidth = StructSmtHelper.GetBitVecWidth(target.ReturnType, overflowMode);
        if (retWidth > 0)
        {
            widths["result"] = retWidth;
        }

        for (int i = 0; i < specFn.Parameters.Count; i++)
        {
            int pWidth = StructSmtHelper.GetBitVecWidth(target.Parameters[i].Type, overflowMode);
            if (pWidth > 0)
            {
                widths[specFn.Parameters[i].Name] = pWidth;
            }
        }

        return widths;
    }
}
