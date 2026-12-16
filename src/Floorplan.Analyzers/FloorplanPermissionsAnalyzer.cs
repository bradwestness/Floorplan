using System.Collections.Immutable;
using Floorplan.Analyzers.Permissions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Analyzers;

/// <summary>
/// Roslyn analyzer (<c>FP0005</c>) enforcing per-slice <c>## Permissions</c> rules on
/// <c>[FloorplanShell("Spec.cs.v.md")]</c> types (and derived subclasses)—including injected
/// <c>[FloorplanCapability]</c> interfaces, generic/array/field/property/method capabilities,
/// <c>TimeProvider</c>, transitive <c>[FloorplanShell]</c> dependencies, and ambient BCL calls.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FloorplanPermissionsAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableDictionary<string, string> AmbientTypeCapabilities =
        ImmutableDictionary.CreateRange(
            StringComparer.Ordinal,
            [
                new KeyValuePair<string, string>("System.Console", "io"),
                new KeyValuePair<string, string>("System.Environment", "io"),
                new KeyValuePair<string, string>("System.Diagnostics.Process", "io"),
                new KeyValuePair<string, string>("System.IO.File", "fs"),
                new KeyValuePair<string, string>("System.IO.Directory", "fs"),
                new KeyValuePair<string, string>("System.IO.FileInfo", "fs"),
                new KeyValuePair<string, string>("System.IO.DirectoryInfo", "fs"),
                new KeyValuePair<string, string>("System.IO.FileStream", "fs"),
                new KeyValuePair<string, string>("System.IO.StreamReader", "fs"),
                new KeyValuePair<string, string>("System.IO.StreamWriter", "fs"),
                new KeyValuePair<string, string>("System.IO.RandomAccess", "fs"),
                new KeyValuePair<string, string>("System.Net.Http.HttpClient", "http"),
                new KeyValuePair<string, string>("System.Net.Http.SocketsHttpHandler", "http"),
                new KeyValuePair<string, string>("System.Net.WebSockets.ClientWebSocket", "http"),
                new KeyValuePair<string, string>("System.Net.Dns", "net"),
                new KeyValuePair<string, string>("System.Net.Sockets.Socket", "net"),
                new KeyValuePair<string, string>("System.Net.Sockets.TcpClient", "net"),
                new KeyValuePair<string, string>("System.Net.Sockets.TcpListener", "net"),
                new KeyValuePair<string, string>("System.Net.Sockets.UdpClient", "net"),
                new KeyValuePair<string, string>("System.Random", "rng"),
                new KeyValuePair<string, string>("System.Security.Cryptography.RandomNumberGenerator", "rng"),
            ]);

    private static readonly ImmutableDictionary<string, string> AmbientMemberCapabilities =
        ImmutableDictionary.CreateRange(
            StringComparer.Ordinal,
            [
                new KeyValuePair<string, string>("System.DateTime.Now", "clock"),
                new KeyValuePair<string, string>("System.DateTime.UtcNow", "clock"),
                new KeyValuePair<string, string>("System.DateTime.Today", "clock"),
                new KeyValuePair<string, string>("System.DateTimeOffset.Now", "clock"),
                new KeyValuePair<string, string>("System.DateTimeOffset.UtcNow", "clock"),
                new KeyValuePair<string, string>("System.TimeProvider.System", "clock"),
                new KeyValuePair<string, string>("System.Diagnostics.Stopwatch.GetTimestamp", "clock"),
                new KeyValuePair<string, string>("System.Environment.TickCount", "clock"),
                new KeyValuePair<string, string>("System.Environment.TickCount64", "clock"),
                new KeyValuePair<string, string>("System.Guid.NewGuid", "rng"),
                new KeyValuePair<string, string>("System.Guid.CreateVersion7", "rng"),
                new KeyValuePair<string, string>("System.Random.Shared", "rng"),
            ]);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(DiagnosticDescriptors.DisallowedShellPermission);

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

            compilationContext.RegisterSymbolAction(
                symbolContext => AnalyzeNamedType(symbolContext, index),
                SymbolKind.NamedType);
            compilationContext.RegisterOperationAction(
                opContext => AnalyzeOperation(opContext, index),
                OperationKind.Invocation,
                OperationKind.PropertyReference,
                OperationKind.ObjectCreation,
                OperationKind.MethodReference);
        });
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context, SpecPermissionIndex index)
    {
        if (context.Symbol is not INamedTypeSymbol shellType
            || SpecPermissionIndex.FindAttributedShellType(shellType) is null)
        {
            return;
        }

        if (!index.TryResolveForShell(shellType, out SpecPermissionPolicy? policy, out string? specPath, out string? error))
        {
            if (error is not null && specPath is not null && SpecPermissionIndex.HasAttribute(shellType, SpecPermissionIndex.ShellAttributeName))
            {
                Location loc = shellType.Locations.Length > 0 ? shellType.Locations[0] : Location.None;
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.DisallowedShellPermission,
                    loc,
                    shellType.Name,
                    specPath,
                    error));
            }

            return;
        }

        if (policy is null)
        {
            return;
        }

        var memberDeps = new List<(ISymbol Site, ITypeSymbol Type)>();
        ShellCapabilityCollector.CollectShellMemberDependencyTypes(shellType, memberDeps);

        var reportedPerSite = new HashSet<(ISymbol Site, string Display)>();
        foreach ((ISymbol site, ITypeSymbol depType) in memberDeps)
        {
            var required = new List<(string Display, List<string> Tokens, string? CustomViolation)>();
            var visitedTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            var visitedShells = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default) { shellType };
            ShellCapabilityCollector.CollectFromType(depType, index, policy, required, visitedTypes, visitedShells);

            foreach ((string display, List<string> tokens, string? customViolation) in required)
            {
                if (!reportedPerSite.Add((site, display)))
                {
                    continue;
                }

                if (customViolation is not null)
                {
                    Location customLoc = site.Locations.Length > 0 ? site.Locations[0] : Location.None;
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.DisallowedShellPermission,
                        customLoc,
                        shellType.Name,
                        policy.SpecFileName,
                        customViolation));
                    continue;
                }

                if (!policy.IsCapabilityPermitted(tokens, out bool explicitlyDenied))
                {
                    Location loc = site.Locations.Length > 0 ? site.Locations[0] : Location.None;
                    string reason = explicitlyDenied
                        ? $"capability '{display}' is explicitly denied"
                        : $"capability '{display}' is not allowed";
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.DisallowedShellPermission,
                        loc,
                        shellType.Name,
                        policy.SpecFileName,
                        reason));
                }
            }
        }
    }

    private static void AnalyzeOperation(OperationAnalysisContext context, SpecPermissionIndex index)
    {
        INamedTypeSymbol? shellType = FindEnclosingShell(context.ContainingSymbol);
        if (shellType is null
            || !index.TryResolveForShell(shellType, out SpecPermissionPolicy? policy, out _, out _)
            || policy is null)
        {
            return;
        }

        if (TryGetAmbientCapability(context.Operation, out string? capability, out string? symbolDisplay)
            && capability is not null
            && symbolDisplay is not null)
        {
            if (!policy.IsCapabilityPermitted([capability], out bool explicitlyDenied))
            {
                string reason = explicitlyDenied
                    ? $"ambient '{symbolDisplay}' ({capability}) is explicitly denied"
                    : $"ambient '{symbolDisplay}' ({capability}) is not allowed";
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.DisallowedShellPermission,
                    context.Operation.Syntax.GetLocation(),
                    shellType.Name,
                    policy.SpecFileName,
                    reason));
            }

            return;
        }

        CheckDirectCapabilityOperation(context, shellType, policy, index);
    }

    private static void CheckDirectCapabilityOperation(
        OperationAnalysisContext context,
        INamedTypeSymbol shellType,
        SpecPermissionPolicy policy,
        SpecPermissionIndex index)
    {
        INamedTypeSymbol? targetType = context.Operation switch
        {
            IInvocationOperation invocation => invocation.TargetMethod.ContainingType,
            IPropertyReferenceOperation propRef => propRef.Property.ContainingType,
            IMethodReferenceOperation methodRef => methodRef.Method.ContainingType,
            _ => null,
        };

        if (targetType is null || SymbolEqualityComparer.Default.Equals(targetType, shellType))
        {
            return;
        }

        var required = new List<(string Display, List<string> Tokens, string? CustomViolation)>();
        var visitedTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var visitedShells = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default) { shellType };
        ShellCapabilityCollector.CollectFromType(targetType, index, policy, required, visitedTypes, visitedShells);

        foreach ((string display, List<string> tokens, string? customViolation) in required)
        {
            if (customViolation is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.DisallowedShellPermission,
                    context.Operation.Syntax.GetLocation(),
                    shellType.Name,
                    policy.SpecFileName,
                    customViolation));
                continue;
            }

            if (!policy.IsCapabilityPermitted(tokens, out bool explicitlyDenied))
            {
                string reason = explicitlyDenied
                    ? $"capability '{display}' is explicitly denied"
                    : $"capability '{display}' is not allowed";
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.DisallowedShellPermission,
                    context.Operation.Syntax.GetLocation(),
                    shellType.Name,
                    policy.SpecFileName,
                    reason));
            }
        }
    }

    private static bool TryGetAmbientCapability(IOperation operation, out string? capability, out string? symbolDisplay)
    {
        capability = null;
        symbolDisplay = null;

        string? containingType = null;
        string? memberName = null;

        switch (operation)
        {
            case IInvocationOperation invocation:
                containingType = invocation.TargetMethod.ContainingType?.ToDisplayString();
                memberName = invocation.TargetMethod.Name;
                break;
            case IPropertyReferenceOperation propRef:
                containingType = propRef.Property.ContainingType?.ToDisplayString();
                memberName = propRef.Property.Name;
                break;
            case IObjectCreationOperation creation:
                containingType = creation.Type?.ToDisplayString();
                memberName = "new";
                break;
            case IMethodReferenceOperation methodRef:
                containingType = methodRef.Method.ContainingType?.ToDisplayString();
                memberName = methodRef.Method.Name;
                break;
        }

        if (containingType is null)
        {
            return false;
        }

        string fullMember = $"{containingType}.{memberName}";
        if (AmbientMemberCapabilities.TryGetValue(fullMember, out string? memberCap))
        {
            capability = memberCap;
            symbolDisplay = fullMember;
            return true;
        }

        if (AmbientTypeCapabilities.TryGetValue(containingType, out string? typeCap))
        {
            capability = typeCap;
            symbolDisplay = memberName == "new" ? $"new {containingType}()" : fullMember;
            return true;
        }

        return false;
    }

    private static INamedTypeSymbol? FindEnclosingShell(ISymbol? symbol)
    {
        for (INamedTypeSymbol? type = symbol?.ContainingType; type is not null; type = type.ContainingType)
        {
            if (SpecPermissionIndex.FindAttributedShellType(type) is not null)
            {
                return type;
            }
        }

        return null;
    }
}
