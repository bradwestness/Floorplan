using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Floorplan.Analyzers;

/// <summary>
/// Roslyn analyzer enforcing the Floorplan 3-tier boundary on <c>[FloorplanCore]</c> and
/// <c>[FloorplanShell]</c> types—including agent-authored <c>*.g.cs</c> files:
/// <list type="bullet">
/// <item><description><c>FP0003</c>: Restricts <c>[FloorplanCore]</c> members to Z3-provable value types and other <c>[FloorplanCore]</c> types.</description></item>
/// <item><description><c>FP0004</c>: Restricts injected constructor dependencies on <c>[FloorplanCore]</c> and <c>[FloorplanShell]</c> to Floorplan types and safe deterministic BCL capabilities.</description></item>
/// </list>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FloorplanBoundaryAnalyzer : DiagnosticAnalyzer
{
    private const string CoreAttributeName = "Floorplan.FloorplanCoreAttribute";
    private const string ShellAttributeName = "Floorplan.FloorplanShellAttribute";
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

        context.RegisterSymbolAction(AnalyzeNamedType, SymbolKind.NamedType);
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context)
    {
        if (context.Symbol is not INamedTypeSymbol type)
        {
            return;
        }

        if (HasAttribute(type, CoreAttributeName))
        {
            AnalyzeCoreType(context, type);
            return;
        }

        if (HasAttribute(type, ShellAttributeName))
        {
            AnalyzeShellType(context, type);
        }
    }

    private static void AnalyzeCoreType(SymbolAnalysisContext context, INamedTypeSymbol type)
    {
        foreach (ISymbol member in type.GetMembers())
        {
            if (member.IsImplicitlyDeclared)
            {
                continue;
            }

            switch (member)
            {
                case IFieldSymbol field:
                    CheckCoreFieldOrProperty(context, field, field.Type);
                    break;
                case IPropertySymbol property:
                    CheckCoreFieldOrProperty(context, property, property.Type);
                    break;
                case IMethodSymbol method:
                    AnalyzeCoreMethod(context, method);
                    break;
            }
        }
    }

    private static void AnalyzeCoreMethod(SymbolAnalysisContext context, IMethodSymbol method)
    {
        if (method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet)
        {
            return;
        }

        if (method.MethodKind == MethodKind.Constructor)
        {
            foreach (IParameterSymbol parameter in method.Parameters)
            {
                if (!IsAllowedCoreConstructorParameter(parameter.Type))
                {
                    ReportDependencyViolation(context, parameter, method.ContainingType.Name, parameter.Type);
                }
            }

            return;
        }

        if (!IsProvableType(method.ReturnType, CreateVisitedSet()))
        {
            ReportCoreTypeViolation(context, method, method.Name, method.ReturnType);
        }

        foreach (IParameterSymbol parameter in method.Parameters)
        {
            if (!IsProvableType(parameter.Type, CreateVisitedSet()))
            {
                ReportCoreTypeViolation(context, parameter, $"{method.Name}({parameter.Name})", parameter.Type);
            }
        }
    }

    private static void AnalyzeShellType(SymbolAnalysisContext context, INamedTypeSymbol type)
    {
        foreach (IMethodSymbol ctor in type.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared)
            {
                continue;
            }

            foreach (IParameterSymbol parameter in ctor.Parameters)
            {
                if (!IsAllowedShellDependency(parameter.Type))
                {
                    ReportDependencyViolation(context, parameter, type.Name, parameter.Type);
                }
            }
        }
    }

    private static void CheckCoreFieldOrProperty(SymbolAnalysisContext context, ISymbol member, ITypeSymbol type)
    {
        if (!IsProvableType(type, CreateVisitedSet()))
        {
            ReportCoreTypeViolation(context, member, member.Name, type);
        }
    }

    private static bool IsAllowedCoreConstructorParameter(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named && HasAttribute(named, CoreAttributeName))
        {
            return true;
        }

        return IsProvableType(type, CreateVisitedSet());
    }

    private static bool IsAllowedShellDependency(ITypeSymbol type)
    {
        if (IsProvableType(type, CreateVisitedSet()))
        {
            return true;
        }

        string display = type.ToDisplayString();
        if (AllowedShellBclTypes.Contains(display))
        {
            return true;
        }

        return type is INamedTypeSymbol named
            && (HasAttribute(named, CoreAttributeName)
                || HasAttribute(named, CapabilityAttributeName)
                || HasAttribute(named, ShellAttributeName));
    }

    private static bool IsProvableType(ITypeSymbol type, HashSet<ITypeSymbol> visited)
    {
        if (ProvableSpecialTypes.Contains(type.SpecialType) || type.TypeKind == TypeKind.Enum)
        {
            return true;
        }

        if (type is not INamedTypeSymbol named)
        {
            return false;
        }

        if (HasAttribute(named, CoreAttributeName))
        {
            return true;
        }

        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && named.TypeArguments.Length == 1)
        {
            return IsProvableType(named.TypeArguments[0], visited);
        }

        if (IsReadOnlySpan(named) && named.TypeArguments.Length == 1)
        {
            return IsProvableType(named.TypeArguments[0], visited);
        }

        return IsProvableReadOnlyStruct(named, visited);
    }

    private static bool IsProvableReadOnlyStruct(INamedTypeSymbol named, HashSet<ITypeSymbol> visited)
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
            if (member is IFieldSymbol { IsStatic: false } field && !IsProvableType(field.Type, visited))
            {
                return false;
            }
        }

        return true;
    }

    private static HashSet<ITypeSymbol> CreateVisitedSet() => new(SymbolEqualityComparer.Default);

    private static bool IsReadOnlySpan(INamedTypeSymbol named)
    {
        return named.Name == "ReadOnlySpan"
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
