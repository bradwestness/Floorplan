using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Floorplan.Analyzers;

/// <summary>
/// Roslyn analyzer enforcing type and dependency boundaries on <c>[FloorplanSpec]</c> types—including
/// agent-authored <c>*.g.cs</c> files—based on each specification's <c>## Permissions</c>:
/// <list type="bullet">
/// <item><description><c>FP0003</c>: Restricts pure <c>[FloorplanSpec]</c> members to Z3-provable value types and other pure <c>[FloorplanSpec]</c> types.</description></item>
/// <item><description><c>FP0004</c>: Restricts injected constructor dependencies on <c>[FloorplanSpec]</c> types to Floorplan types and safe deterministic BCL capabilities.</description></item>
/// </list>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FloorplanBoundaryAnalyzer : DiagnosticAnalyzer
{
    private const string CapabilityAttributeName = "Floorplan.FloorplanCapabilityAttribute";

    private static readonly ImmutableHashSet<SpecialType> ProvableSpecialTypes = ImmutableHashSet.Create(
        SpecialType.System_Void,
        SpecialType.System_Boolean,
        SpecialType.System_SByte,
        SpecialType.System_Byte,
        SpecialType.System_Int16,
        SpecialType.System_UInt16,
        SpecialType.System_Int32,
        SpecialType.System_UInt32,
        SpecialType.System_Int64,
        SpecialType.System_UInt64,
        SpecialType.System_Decimal,
        SpecialType.System_Char,
        SpecialType.System_String);

    private static readonly ImmutableHashSet<string> AllowedShellBclTypes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "System.TimeProvider",
        "System.Threading.CancellationToken");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(
            DiagnosticDescriptors.DisallowedCoreType,
            DiagnosticDescriptors.DisallowedDependencyInjection);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static compilationContext =>
        {
            Permissions.SpecPermissionIndex index = Permissions.SpecPermissionIndex.Build(
                compilationContext.Compilation,
                compilationContext.Options.AdditionalFiles,
                compilationContext.CancellationToken);

            compilationContext.RegisterSymbolAction(
                symbolContext => AnalyzeNamedType(symbolContext, index),
                SymbolKind.NamedType);

            compilationContext.RegisterOperationAction(
                opContext => PureArrayMutationAnalyzer.AnalyzeOperation(opContext, index),
                OperationKind.ArrayCreation,
                OperationKind.CollectionExpression,
                OperationKind.SimpleAssignment,
                OperationKind.CompoundAssignment,
                OperationKind.Increment,
                OperationKind.Decrement,
                OperationKind.Invocation,
                OperationKind.ObjectCreation,
                OperationKind.Argument);
        });
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context, Permissions.SpecPermissionIndex index)
    {
        if (context.Symbol is not INamedTypeSymbol type
            || Permissions.SpecPermissionIndex.FindAttributedShellType(type) is null)
        {
            return;
        }

        if (index.IsEffectfulSpec(type))
        {
            AnalyzeCapabilitySpecType(context, type, index);
        }
        else
        {
            AnalyzePureSpecType(context, type, index);
        }
    }

    private static void AnalyzePureSpecType(SymbolAnalysisContext context, INamedTypeSymbol type, Permissions.SpecPermissionIndex index)
    {
        ImmutableHashSet<string>? invariantTypes = index.TryResolveForShell(type, out Permissions.SpecPermissionPolicy? policy, out _, out _)
            ? policy?.InvariantTypes
            : null;

        foreach (ISymbol member in type.GetMembers())
        {
            if (member.IsImplicitlyDeclared)
            {
                continue;
            }

            switch (member)
            {
                case IFieldSymbol field:
                    CheckPureFieldOrProperty(context, field, field.Type, index, invariantTypes);
                    break;
                case IPropertySymbol property:
                    CheckPureFieldOrProperty(context, property, property.Type, index, invariantTypes);
                    break;
                case IMethodSymbol method:
                    AnalyzePureMethod(context, method, index, invariantTypes);
                    break;
            }
        }
    }

    private static void AnalyzePureMethod(
        SymbolAnalysisContext context,
        IMethodSymbol method,
        Permissions.SpecPermissionIndex index,
        ImmutableHashSet<string>? invariantTypes)
    {
        if (method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet)
        {
            return;
        }

        if (method.MethodKind == MethodKind.Constructor)
        {
            foreach (IParameterSymbol parameter in method.Parameters)
            {
                if (!IsAllowedPureConstructorParameter(parameter.Type, index, invariantTypes))
                {
                    ReportDependencyViolation(context, parameter, method.ContainingType.Name, parameter.Type);
                }
            }

            return;
        }

        if (!IsProvableType(method.ReturnType, index, CreateVisitedSet(), invariantTypes))
        {
            ReportCoreTypeViolation(context, method, method.Name, method.ReturnType);
        }

        foreach (IParameterSymbol parameter in method.Parameters)
        {
            if (!IsByteArray(parameter.Type) && !IsProvableType(parameter.Type, index, CreateVisitedSet(), invariantTypes))
            {
                ReportCoreTypeViolation(context, parameter, $"{method.Name}({parameter.Name})", parameter.Type);
            }
        }
    }

    private static void AnalyzeCapabilitySpecType(SymbolAnalysisContext context, INamedTypeSymbol type, Permissions.SpecPermissionIndex index)
    {
        foreach (IMethodSymbol ctor in type.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared)
            {
                continue;
            }

            foreach (IParameterSymbol parameter in ctor.Parameters)
            {
                if (!IsAllowedCapabilityDependency(parameter.Type, index))
                {
                    ReportDependencyViolation(context, parameter, type.Name, parameter.Type);
                }
            }
        }
    }

    private static void CheckPureFieldOrProperty(
        SymbolAnalysisContext context,
        ISymbol member,
        ITypeSymbol type,
        Permissions.SpecPermissionIndex index,
        ImmutableHashSet<string>? invariantTypes)
    {
        if (!IsProvableType(type, index, CreateVisitedSet(), invariantTypes))
        {
            ReportCoreTypeViolation(context, member, member.Name, type);
        }
    }

    private static bool IsAllowedPureConstructorParameter(
        ITypeSymbol type,
        Permissions.SpecPermissionIndex index,
        ImmutableHashSet<string>? invariantTypes)
    {
        if (type is INamedTypeSymbol named && Permissions.SpecPermissionIndex.FindAttributedShellType(named) is not null)
        {
            return index.IsVerifiedPureSpec(named);
        }

        return IsProvableType(type, index, CreateVisitedSet(), invariantTypes);
    }

    private static bool IsAllowedCapabilityDependency(ITypeSymbol type, Permissions.SpecPermissionIndex index)
    {
        if (IsProvableType(type, index, CreateVisitedSet(), invariantTypes: null))
        {
            return true;
        }

        string display = type.ToDisplayString();
        if (AllowedShellBclTypes.Contains(display))
        {
            return true;
        }

        return type is INamedTypeSymbol named
            && (Permissions.SpecPermissionIndex.FindAttributedShellType(named) is not null
                || HasAttribute(named, CapabilityAttributeName));
    }

    private static bool IsProvableType(
        ITypeSymbol type,
        Permissions.SpecPermissionIndex index,
        HashSet<ITypeSymbol> visited,
        ImmutableHashSet<string>? invariantTypes)
    {
        if (ProvableSpecialTypes.Contains(type.SpecialType) || type.TypeKind == TypeKind.Enum)
        {
            return true;
        }

        if (type is not INamedTypeSymbol named)
        {
            return false;
        }

        if (Permissions.SpecPermissionIndex.FindAttributedShellType(named) is not null)
        {
            return index.IsVerifiedPureSpec(named);
        }

        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && named.TypeArguments.Length == 1)
        {
            return IsProvableType(named.TypeArguments[0], index, visited, invariantTypes);
        }

        if ((IsReadOnlySpan(named) || IsReadOnlyMemory(named)) && named.TypeArguments.Length == 1)
        {
            return IsProvableType(named.TypeArguments[0], index, visited, invariantTypes);
        }

        if (IsProvableReadOnlyStruct(named, index, visited, invariantTypes))
        {
            return true;
        }

        return IsDeclaredInvariantComposite(named, index, visited, invariantTypes);
    }

    private static bool IsProvableReadOnlyStruct(
        INamedTypeSymbol named,
        Permissions.SpecPermissionIndex index,
        HashSet<ITypeSymbol> visited,
        ImmutableHashSet<string>? invariantTypes)
    {
        if (!named.IsValueType || !named.IsReadOnly)
        {
            return false;
        }

        if (!visited.Add(named))
        {
            return true;
        }

        foreach (ISymbol member in named.GetMembers())
        {
            if (member is IFieldSymbol { IsStatic: false } field && !IsProvableType(field.Type, index, visited, invariantTypes))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsDeclaredInvariantComposite(
        INamedTypeSymbol named,
        Permissions.SpecPermissionIndex index,
        HashSet<ITypeSymbol> visited,
        ImmutableHashSet<string>? invariantTypes)
    {
        if (invariantTypes is null
            || !invariantTypes.Contains(named.Name)
            || named.IsStatic
            || named.IsAbstract
            || named.TypeKind is not (TypeKind.Struct or TypeKind.Class)
            || !visited.Add(named))
        {
            return false;
        }

        bool sawAnyMember = false;
        foreach (ISymbol member in named.GetMembers())
        {
            if (member is IFieldSymbol { IsStatic: false } field)
            {
                sawAnyMember = true;
                if (!IsProvableType(field.Type, index, visited, invariantTypes))
                {
                    return false;
                }
            }
        }

        return sawAnyMember;
    }

    private static bool IsByteArray(ITypeSymbol type)
    {
        return type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte };
    }

    private static HashSet<ITypeSymbol> CreateVisitedSet() => new(SymbolEqualityComparer.Default);

    private static bool IsReadOnlySpan(INamedTypeSymbol named)
    {
        return named.Name == "ReadOnlySpan"
            && named.ContainingNamespace?.ToDisplayString() == "System";
    }

    private static bool IsReadOnlyMemory(INamedTypeSymbol named)
    {
        return named.Name == "ReadOnlyMemory"
            && named.ContainingNamespace?.ToDisplayString() == "System";
    }

    private static bool HasAttribute(INamedTypeSymbol type, string attributeMetadataName)
    {
        foreach (AttributeData attribute in type.GetAttributes())
        {
            if (string.Equals(attribute.AttributeClass?.ToDisplayString(), attributeMetadataName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void ReportCoreTypeViolation(
        SymbolAnalysisContext context,
        ISymbol member,
        string memberDisplay,
        ITypeSymbol offendingType)
    {
        Location location = member.Locations.Length > 0 ? member.Locations[0] : Location.None;
        context.ReportDiagnostic(Diagnostic.Create(
            DiagnosticDescriptors.DisallowedCoreType,
            location,
            memberDisplay,
            offendingType.ToDisplayString()));
    }

    private static void ReportDependencyViolation(
        SymbolAnalysisContext context,
        ISymbol parameter,
        string typeName,
        ITypeSymbol offendingType)
    {
        Location location = parameter.Locations.Length > 0 ? parameter.Locations[0] : Location.None;
        context.ReportDiagnostic(Diagnostic.Create(
            DiagnosticDescriptors.DisallowedDependencyInjection,
            location,
            typeName,
            offendingType.ToDisplayString()));
    }
}
