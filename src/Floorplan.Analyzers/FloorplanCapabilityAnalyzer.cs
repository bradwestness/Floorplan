using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Analyzers;

/// <summary>
/// Roslyn analyzer that forbids ambient clock, I/O, randomness, and environment escapes inside
/// <c>[FloorplanCore]</c> types—including agent-authored <c>*.g.cs</c> implementations.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FloorplanCapabilityAnalyzer : DiagnosticAnalyzer
{
    private const string CoreAttributeMetadataName = "Floorplan.FloorplanCoreAttribute";

    private static readonly ImmutableHashSet<string> ForbiddenTypes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "System.Console",
        "System.Environment",
        "System.IO.File",
        "System.IO.Directory",
        "System.Net.Http.HttpClient");

    private static readonly ImmutableHashSet<string> ForbiddenMembers = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "System.DateTime.Now",
        "System.DateTime.UtcNow",
        "System.DateTime.Today",
        "System.DateTimeOffset.Now",
        "System.DateTimeOffset.UtcNow",
        "System.Guid.NewGuid",
        "System.Random.Shared");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(DiagnosticDescriptors.AmbientCapabilityEscape);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();

        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
        context.RegisterOperationAction(AnalyzePropertyReference, OperationKind.PropertyReference);
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        if (context.Operation is not IInvocationOperation invocation)
        {
            return;
        }

        if (!IsInsideFloorplanCore(context.ContainingSymbol))
        {
            return;
        }

        IMethodSymbol target = invocation.TargetMethod;
        string? containingType = target.ContainingType?.ToDisplayString();
        if (containingType is null)
        {
            return;
        }

        string fullName = $"{containingType}.{target.Name}";
        if (ForbiddenTypes.Contains(containingType) || ForbiddenMembers.Contains(fullName))
        {
            ReportEscape(context, invocation.Syntax.GetLocation(), fullName);
        }
    }

    private static void AnalyzePropertyReference(OperationAnalysisContext context)
    {
        if (context.Operation is not IPropertyReferenceOperation propertyRef)
        {
            return;
        }

        if (!IsInsideFloorplanCore(context.ContainingSymbol))
        {
            return;
        }

        IPropertySymbol property = propertyRef.Property;
        string? containingType = property.ContainingType?.ToDisplayString();
        if (containingType is null)
        {
            return;
        }

        string fullName = $"{containingType}.{property.Name}";
        if (ForbiddenTypes.Contains(containingType) || ForbiddenMembers.Contains(fullName))
        {
            ReportEscape(context, propertyRef.Syntax.GetLocation(), fullName);
        }
    }

    private static void ReportEscape(OperationAnalysisContext context, Location location, string symbolName)
    {
        string caller = context.ContainingSymbol.Name;
        context.ReportDiagnostic(Diagnostic.Create(
            DiagnosticDescriptors.AmbientCapabilityEscape,
            location,
            caller,
            symbolName));
    }

    private static bool IsInsideFloorplanCore(ISymbol? symbol)
    {
        for (INamedTypeSymbol? type = symbol?.ContainingType; type is not null; type = type.ContainingType)
        {
            if (HasCoreAttribute(type))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasCoreAttribute(INamedTypeSymbol type)
    {
        foreach (AttributeData attribute in type.GetAttributes())
        {
            if (string.Equals(attribute.AttributeClass?.ToDisplayString(), CoreAttributeMetadataName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
