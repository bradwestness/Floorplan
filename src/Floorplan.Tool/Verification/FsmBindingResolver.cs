using System.Diagnostics.CodeAnalysis;
using Floorplan.Spec;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Supported C# method signature patterns for Mermaid <c>stateDiagram-v2</c> verification.
/// </summary>
internal enum FsmMethodKind
{
    EdgePredicate,
    EventPredicate,
    TotalTransition,
    OutcomeTransition,
}

/// <summary>
/// Resolved binding between a <see cref="SpecStateMachine"/> and a C# method on a pure <c>[FloorplanSpec]</c> type.
/// </summary>
internal sealed record FsmMethodBinding(
    FsmMethodKind Kind,
    IMethodSymbol Method,
    MethodDeclarationSyntax Syntax,
    INamedTypeSymbol StateEnum,
    INamedTypeSymbol? EventEnum,
    string? BoolFieldName,
    string? StateFieldName);

/// <summary>
/// Resolves pure <c>[FloorplanSpec]</c> methods matching a Mermaid <c>stateDiagram-v2</c>
/// via explicit <c>- Verify:</c> directives or public signature auto-discovery.
/// </summary>
internal static class FsmBindingResolver
{
    public static List<(INamedTypeSymbol StateEnum, FsmEnumMap StateMap)> ResolveTerminalStateEnums(
        string specFileName,
        SpecStateMachine fsm,
        CoreBinding core)
    {
        List<(INamedTypeSymbol, FsmEnumMap)> results = [];
        List<FsmMethodBinding> bindings = ResolveBindings(specFileName, fsm, core, []);
        HashSet<INamedTypeSymbol> checkedEnums = new(SymbolEqualityComparer.Default);
        foreach (FsmMethodBinding binding in bindings)
        {
            if (!checkedEnums.Add(binding.StateEnum))
            {
                continue;
            }

            FsmEnumMap? stateMap = FsmEnumValidator.TryBuildEnumMap(specFileName, binding.Method.Name, binding.StateEnum, []);
            if (stateMap is not null && FsmEnumValidator.ValidateStateEnumCompleteness(specFileName, binding.Method.Name, fsm, stateMap, []))
            {
                results.Add((binding.StateEnum, stateMap));
            }
        }

        return results;
    }

    public static bool TryFindTerminalMethod(
        CoreBinding core,
        string methodName,
        INamedTypeSymbol stateEnum,
        string specFileName,
        List<VerifyIssue> issues,
        out MethodDeclarationSyntax? foundSyntax,
        out IMethodSymbol? foundMethod)
    {
        foundSyntax = null;
        foundMethod = null;
        bool sawAnyNameMatch = false;

        foreach (IMethodSymbol candidate in core.Type.GetMembers(methodName).OfType<IMethodSymbol>())
        {
            sawAnyNameMatch = true;
            if (candidate.IsStatic
                && candidate.Parameters.Length == 1
                && SymbolEqualityComparer.Default.Equals(candidate.Parameters[0].Type, stateEnum)
                && candidate.ReturnType.SpecialType == SpecialType.System_Boolean)
            {
                IMethodSymbol impl = candidate.PartialImplementationPart ?? candidate;
                MethodDeclarationSyntax? syntax = FindMethodSyntax(impl) ?? FindMethodSyntax(candidate);
                if (syntax is not null)
                {
                    foundSyntax = syntax;
                    foundMethod = impl;
                    return true;
                }
            }
        }

        string message = sawAnyNameMatch
            ? $"FSM terminal check method '{methodName}' must have signature '({stateEnum.Name}) -> bool'."
            : $"FSM terminal check method '{methodName}' declared via '- Terminal check:' was not found on '{core.Type.Name}'.";
        issues.Add(new VerifyIssue("fsm", specFileName, methodName, message));
        return false;
    }

    public static List<FsmMethodBinding> ResolveBindings(
        string specFileName,
        SpecStateMachine fsm,
        CoreBinding core,
        List<VerifyIssue> issues)
    {
        if (fsm.TargetMethod is not null)
        {
            return ResolveExplicitBinding(specFileName, fsm.TargetMethod, core, issues);
        }

        List<FsmMethodBinding> allClassified = [];
        foreach (IMethodSymbol method in core.Type.GetMembers().OfType<IMethodSymbol>())
        {
            if (method.DeclaredAccessibility == Accessibility.Public
                && !method.IsImplicitlyDeclared
                && TryClassifySymbol(method, out FsmMethodBinding? binding))
            {
                allClassified.Add(binding);
            }
        }

        var stateSet = new HashSet<string>(fsm.States, StringComparer.Ordinal);
        List<FsmMethodBinding> overlapping = allClassified
            .Where(b => HasAnyEnumMemberInSet(b.StateEnum, stateSet))
            .ToList();

        if (overlapping.Count > 0)
        {
            return overlapping;
        }

        if (allClassified.Count == 1)
        {
            return allClassified;
        }

        issues.Add(new VerifyIssue(
            "fsm",
            specFileName,
            core.Type.Name,
            $"No matching FSM verification method found on '{core.Type.Name}' for stateDiagram-v2 (expected (TState, TState) -> bool, (TState, TEvent) -> bool, (TState, TEvent) -> TState, or (TState, TEvent) -> readonly record struct(bool, TState); or declare '- Verify: `MethodName`')."));
        return [];
    }

    private static List<FsmMethodBinding> ResolveExplicitBinding(
        string specFileName,
        string methodName,
        CoreBinding core,
        List<VerifyIssue> issues)
    {
        List<IMethodSymbol> matching = core.Type.GetMembers(methodName)
            .OfType<IMethodSymbol>()
            .Where(static m => m.MethodKind == MethodKind.Ordinary && !m.IsImplicitlyDeclared)
            .ToList();

        if (matching.Count == 0)
        {
            issues.Add(new VerifyIssue(
                "fsm",
                specFileName,
                methodName,
                $"FSM target method '{methodName}' declared via '- Verify:' was not found on '{core.Type.Name}'."));
            return [];
        }

        List<FsmMethodBinding> bindings = [];
        foreach (IMethodSymbol method in matching)
        {
            if (TryClassifySymbol(method, out FsmMethodBinding? binding))
            {
                bindings.Add(binding);
            }
        }

        if (bindings.Count == 0)
        {
            issues.Add(new VerifyIssue(
                "fsm",
                specFileName,
                methodName,
                $"Method '{methodName}' does not have a supported FSM signature ((TState, TState) -> bool, (TState, TEvent) -> bool, (TState, TEvent) -> TState, or (TState, TEvent) -> readonly record struct(bool, TState))."));
            return [];
        }

        return bindings;
    }

    private static bool TryClassifySymbol(
        IMethodSymbol method,
        [NotNullWhen(true)] out FsmMethodBinding? binding)
    {
        binding = null;
        IMethodSymbol impl = method.PartialImplementationPart ?? method;
        MethodDeclarationSyntax? syntax = FindMethodSyntax(impl) ?? FindMethodSyntax(method);
        return syntax is not null && TryClassifyMethod(impl, syntax, out binding);
    }

    private static MethodDeclarationSyntax? FindMethodSyntax(IMethodSymbol symbol)
    {
        MethodDeclarationSyntax? fallback = null;
        foreach (SyntaxReference syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is not MethodDeclarationSyntax methodDecl)
            {
                continue;
            }

            if (methodDecl.Body is not null || methodDecl.ExpressionBody is not null)
            {
                return methodDecl;
            }

            fallback ??= methodDecl;
        }

        return fallback;
    }

    private static bool TryClassifyMethod(
        IMethodSymbol method,
        MethodDeclarationSyntax syntax,
        [NotNullWhen(true)] out FsmMethodBinding? binding)
    {
        binding = null;
        if (!HasSupportedFsmSignatureShape(method))
        {
            return false;
        }

        if (method.Parameters[0].Type is not INamedTypeSymbol { TypeKind: TypeKind.Enum } p0Enum
            || method.Parameters[1].Type is not INamedTypeSymbol { TypeKind: TypeKind.Enum } p1Enum)
        {
            return false;
        }

        bool sameEnum = SymbolEqualityComparer.Default.Equals(p0Enum, p1Enum);
        ITypeSymbol returnType = method.ReturnType;

        if (sameEnum && returnType.SpecialType == SpecialType.System_Boolean)
        {
            binding = new FsmMethodBinding(FsmMethodKind.EdgePredicate, method, syntax, p0Enum, null, null, null);
            return true;
        }

        if (sameEnum)
        {
            return false;
        }

        if (returnType.SpecialType == SpecialType.System_Boolean)
        {
            binding = new FsmMethodBinding(FsmMethodKind.EventPredicate, method, syntax, p0Enum, p1Enum, null, null);
            return true;
        }

        if (SymbolEqualityComparer.Default.Equals(returnType, p0Enum))
        {
            binding = new FsmMethodBinding(FsmMethodKind.TotalTransition, method, syntax, p0Enum, p1Enum, null, null);
            return true;
        }

        if (StructSmtHelper.IsProvableReadOnlyStruct(returnType))
        {
            IReadOnlyList<StructMemberInfo> members = StructSmtHelper.GetScalarMembers(returnType);
            List<StructMemberInfo> boolMembers = members.Where(static m => m.Type.SpecialType == SpecialType.System_Boolean).ToList();
            List<StructMemberInfo> stateMembers = members.Where(m => SymbolEqualityComparer.Default.Equals(m.Type, p0Enum)).ToList();

            if (members.Count == 2 && boolMembers.Count == 1 && stateMembers.Count == 1)
            {
                binding = new FsmMethodBinding(
                    FsmMethodKind.OutcomeTransition,
                    method,
                    syntax,
                    p0Enum,
                    p1Enum,
                    boolMembers[0].Name,
                    stateMembers[0].Name);
                return true;
            }
        }

        return false;
    }

    private static bool HasSupportedFsmSignatureShape(IMethodSymbol method)
    {
        return method.IsStatic
            && method.TypeParameters.Length == 0
            && !method.ReturnsByRef
            && !method.ReturnsByRefReadonly
            && method.Parameters.Length == 2
            && method.Parameters[0].RefKind == RefKind.None
            && method.Parameters[1].RefKind == RefKind.None;
    }

    private static bool HasAnyEnumMemberInSet(INamedTypeSymbol enumType, HashSet<string> states)
    {
        foreach (ISymbol member in enumType.GetMembers())
        {
            if (member is IFieldSymbol { HasConstantValue: true } field && states.Contains(field.Name))
            {
                return true;
            }
        }

        return false;
    }
}
