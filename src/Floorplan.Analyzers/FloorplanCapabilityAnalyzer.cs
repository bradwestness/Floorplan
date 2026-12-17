using System.Collections.Immutable;
using Floorplan.Analyzers.Permissions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Analyzers;

/// <summary>
/// Roslyn analyzer that forbids ambient clock, I/O, randomness, network, and environment escapes inside
/// pure <c>[FloorplanSpec]</c> types (and derived subclasses)—including agent-authored <c>*.g.cs</c> implementations.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FloorplanCapabilityAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> ForbiddenTypes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "System.Console",
        "System.Environment",
        "System.Diagnostics.Process",
        "System.IO.File",
        "System.IO.Directory",
        "System.IO.FileInfo",
        "System.IO.DirectoryInfo",
        "System.IO.FileStream",
        "System.IO.StreamReader",
        "System.IO.StreamWriter",
        "System.IO.RandomAccess",
        "System.Net.Http.HttpClient",
        "System.Net.Http.SocketsHttpHandler",
        "System.Net.WebSockets.ClientWebSocket",
        "System.Net.Dns",
        "System.Net.Sockets.Socket",
        "System.Net.Sockets.TcpClient",
        "System.Net.Sockets.TcpListener",
        "System.Net.Sockets.UdpClient",
        "System.Random",
        "System.Security.Cryptography.RandomNumberGenerator");

    private static readonly ImmutableHashSet<string> ForbiddenMembers = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "System.DateTime.Now",
        "System.DateTime.UtcNow",
        "System.DateTime.Today",
        "System.DateTimeOffset.Now",
        "System.DateTimeOffset.UtcNow",
        "System.TimeProvider.System",
        "System.Diagnostics.Stopwatch.GetTimestamp",
        "System.Environment.TickCount",
        "System.Environment.TickCount64",
        "System.Guid.NewGuid",
        "System.Guid.CreateVersion7",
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

        context.RegisterCompilationStartAction(static compilationContext =>
        {
            SpecPermissionIndex index = SpecPermissionIndex.Build(
                compilationContext.Compilation,
                compilationContext.Options.AdditionalFiles,
                compilationContext.CancellationToken);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeOperation(opContext, index),
                OperationKind.Invocation,
                OperationKind.PropertyReference,
                OperationKind.ObjectCreation,
                OperationKind.MethodReference);
        });
    }

    private static void AnalyzeOperation(OperationAnalysisContext context, SpecPermissionIndex index)
    {
        if (!IsInsidePureFloorplanSpec(context.ContainingSymbol, index))
        {
            return;
        }

        if (!TryExtractTarget(context.Operation, out string? containingType, out string? memberName)
            || containingType is null)
        {
            return;
        }

        string fullName = $"{containingType}.{memberName}";
        if (ForbiddenTypes.Contains(containingType) || ForbiddenMembers.Contains(fullName))
        {
            string display = memberName == "new" ? $"new {containingType}()" : fullName;
            ReportEscape(context, context.Operation.Syntax.GetLocation(), display);
        }
    }

    private static bool TryExtractTarget(IOperation operation, out string? containingType, out string? memberName)
    {
        containingType = null;
        memberName = null;
        switch (operation)
        {
            case IInvocationOperation invocation:
                containingType = invocation.TargetMethod.ContainingType?.ToDisplayString();
                memberName = invocation.TargetMethod.Name;
                return true;
            case IPropertyReferenceOperation propertyRef:
                containingType = propertyRef.Property.ContainingType?.ToDisplayString();
                memberName = propertyRef.Property.Name;
                return true;
            case IObjectCreationOperation creation:
                containingType = creation.Type?.ToDisplayString();
                memberName = "new";
                return true;
            case IMethodReferenceOperation methodRef:
                containingType = methodRef.Method.ContainingType?.ToDisplayString();
                memberName = methodRef.Method.Name;
                return true;
            default:
                return false;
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

    private static bool IsInsidePureFloorplanSpec(ISymbol? symbol, SpecPermissionIndex index)
    {
        for (INamedTypeSymbol? type = symbol?.ContainingType; type is not null; type = type.ContainingType)
        {
            if (SpecPermissionIndex.FindAttributedShellType(type) is not null)
            {
                return !index.IsEffectfulSpec(type);
            }
        }

        return false;
    }
}
