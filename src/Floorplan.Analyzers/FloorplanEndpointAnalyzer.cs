using System.Collections.Concurrent;
using System.Collections.Immutable;
using Floorplan.Analyzers.Permissions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Floorplan.Analyzers;

/// <summary>
/// Roslyn analyzer (<c>FP0006</c>) enforcing ASP.NET Core Minimal API and MVC controller
/// endpoint authentication (<c>- Auth:</c>) and tenant isolation (<c>- Tenant:</c>) rules
/// declared in the governing <c>*.cs.v.md</c> specification of invoked <c>[FloorplanShell]</c> types.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FloorplanEndpointAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(DiagnosticDescriptors.EndpointSecurityViolation);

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
            var methodSummaries = new ConcurrentDictionary<IMethodSymbol, MethodEndpointSummary>(SymbolEqualityComparer.Default);
            var deferredSites = new ConcurrentBag<MinimalApiEndpointSite>();

            compilationContext.RegisterOperationAction(
                opContext =>
                {
                    if (opContext.Operation is IInvocationOperation invocation
                        && EndpointBindingExtractor.TryExtractMinimalApiSite(invocation) is MinimalApiEndpointSite site)
                    {
                        deferredSites.Add(site);
                    }
                },
                OperationKind.Invocation);

            compilationContext.RegisterOperationBlockAction(
                blockContext => RecordMethodAndMvcAction(blockContext, methodSummaries, deferredSites));

            compilationContext.RegisterCompilationEndAction(
                endContext => EvaluateAllEndpoints(endContext, index, methodSummaries, deferredSites));
        });
    }

    private static void RecordMethodAndMvcAction(
        OperationBlockAnalysisContext context,
        ConcurrentDictionary<IMethodSymbol, MethodEndpointSummary> methodSummaries,
        ConcurrentBag<MinimalApiEndpointSite> deferredSites)
    {
        if (context.OwningSymbol is not IMethodSymbol method)
        {
            return;
        }

        IOperation? body = EndpointBindingExtractor.FindBodyBlock(context.OperationBlocks);
        if (body is null)
        {
            return;
        }

        MethodEndpointSummary summary = EndpointTenantInspector.SummarizeMethod(method, body);
        methodSummaries[method.OriginalDefinition] = summary;

        // Also record local functions declared inside this method body
        foreach (IOperation op in body.Descendants())
        {
            if (op is ILocalFunctionOperation { Body: not null } localFn)
            {
                methodSummaries[localFn.Symbol.OriginalDefinition] =
                    EndpointTenantInspector.SummarizeMethod(localFn.Symbol, localFn.Body);
            }
        }

        if (EndpointBindingExtractor.IsMvcAction(method))
        {
            EndpointAuthMetadata authMeta = EndpointAuthInspector.CollectForMvcAction(method);
            Location location = method.Locations.Length > 0 ? method.Locations[0] : Location.None;
            string label = $"{method.ContainingType?.Name}.{method.Name}";
            deferredSites.Add(new MinimalApiEndpointSite(
                location,
                label,
                method.OriginalDefinition,
                summary,
                authMeta));
        }
    }

    private static void EvaluateAllEndpoints(
        CompilationAnalysisContext context,
        SpecPermissionIndex index,
        ConcurrentDictionary<IMethodSymbol, MethodEndpointSummary> methodSummaries,
        ConcurrentBag<MinimalApiEndpointSite> sites)
    {
        List<MinimalApiEndpointSite> ordered = [.. sites];
        ordered.Sort(CompareSitesDeterministically);

        foreach (MinimalApiEndpointSite site in ordered)
        {
            MethodEndpointSummary? rootSummary = site.InlineSummary;
            if (rootSummary is null && site.HandlerMethod is not null)
            {
                if (!methodSummaries.TryGetValue(site.HandlerMethod.OriginalDefinition, out rootSummary))
                {
                    rootSummary = EndpointTenantInspector.SummarizeMethod(site.HandlerMethod, null);
                }
            }

            if (rootSummary is null)
            {
                continue;
            }

            ResolveTransitiveSummary(
                rootSummary,
                methodSummaries,
                out List<INamedTypeSymbol> shells,
                out bool hasTrustedTenant,
                out string? spoofedAccess);

            if (shells.Count == 0)
            {
                continue;
            }

            ReportViolations(
                shells,
                index,
                site.AuthMetadata,
                hasTrustedTenant,
                spoofedAccess,
                site.EndpointLabel,
                site.Location,
                context.ReportDiagnostic);
        }
    }

    private static void ResolveTransitiveSummary(
        MethodEndpointSummary root,
        ConcurrentDictionary<IMethodSymbol, MethodEndpointSummary> methodSummaries,
        out List<INamedTypeSymbol> shells,
        out bool hasTrustedTenant,
        out string? spoofedAccess)
    {
        var shellSet = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        shells = [];
        hasTrustedTenant = root.HasTrustedTenantSource;
        spoofedAccess = root.SpoofedTenantAccess;

        AddShells(root.DirectShells, shellSet, shells);

        var visitedMethods = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var queue = new Queue<(IMethodSymbol Method, int Depth)>();
        foreach (IMethodSymbol callee in root.CalledMethods)
        {
            if (visitedMethods.Add(callee))
            {
                queue.Enqueue((callee, 1));
            }
        }

        while (queue.Count > 0)
        {
            (IMethodSymbol current, int depth) = queue.Dequeue();
            if (!methodSummaries.TryGetValue(current, out MethodEndpointSummary? calleeSummary))
            {
                continue;
            }

            AddShells(calleeSummary.DirectShells, shellSet, shells);
            hasTrustedTenant |= calleeSummary.HasTrustedTenantSource;
            spoofedAccess ??= calleeSummary.SpoofedTenantAccess;

            if (depth >= 3)
            {
                continue;
            }

            foreach (IMethodSymbol next in calleeSummary.CalledMethods)
            {
                if (visitedMethods.Add(next))
                {
                    queue.Enqueue((next, depth + 1));
                }
            }
        }
    }

    private static void AddShells(
        ImmutableArray<INamedTypeSymbol> source,
        HashSet<INamedTypeSymbol> seen,
        List<INamedTypeSymbol> target)
    {
        for (int i = 0; i < source.Length; i++)
        {
            if (seen.Add(source[i]))
            {
                target.Add(source[i]);
            }
        }
    }

    private static void ReportViolations(
        List<INamedTypeSymbol> shells,
        SpecPermissionIndex index,
        EndpointAuthMetadata authMeta,
        bool hasTrustedTenant,
        string? spoofedAccess,
        string endpointLabel,
        Location location,
        Action<Diagnostic> reportDiagnostic)
    {
        foreach (INamedTypeSymbol shell in shells)
        {
            if (!index.TryResolveForShell(shell, out SpecPermissionPolicy? policy, out string? specPath, out string? resolveError))
            {
                if (resolveError is not null && specPath is not null)
                {
                    reportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.EndpointSecurityViolation,
                        location,
                        endpointLabel,
                        specPath,
                        resolveError));
                }

                continue;
            }

            if (policy is null)
            {
                continue;
            }

            if (!EndpointAuthInspector.TryValidateAuth(policy, authMeta, out string? authError) && authError is not null)
            {
                reportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.EndpointSecurityViolation,
                    location,
                    endpointLabel,
                    policy.SpecFileName,
                    authError));
            }

            if (!EndpointTenantInspector.TryValidateTenant(policy, hasTrustedTenant, spoofedAccess, out string? tenantError)
                && tenantError is not null)
            {
                reportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.EndpointSecurityViolation,
                    location,
                    endpointLabel,
                    policy.SpecFileName,
                    tenantError));
            }
        }
    }

    private static int CompareSitesDeterministically(MinimalApiEndpointSite a, MinimalApiEndpointSite b)
    {
        string pathA = a.Location.SourceTree?.FilePath ?? string.Empty;
        string pathB = b.Location.SourceTree?.FilePath ?? string.Empty;
        int cmp = string.CompareOrdinal(pathA, pathB);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = a.Location.SourceSpan.Start.CompareTo(b.Location.SourceSpan.Start);
        if (cmp != 0)
        {
            return cmp;
        }

        return string.CompareOrdinal(a.EndpointLabel, b.EndpointLabel);
    }
}
