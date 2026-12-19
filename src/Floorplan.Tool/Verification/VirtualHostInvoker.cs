#pragma warning disable CA2007 // Continuations inside Faultline SimWorld MUST stay on SimSynchronizationContext
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Constructs <c>[FloorplanSpec]</c> targets using capabilities supplied
/// by a <see cref="FaultlineVirtualHost"/> and invokes synchronous or asynchronous target methods.
/// </summary>
internal static class VirtualHostInvoker
{
    public static object? CreateTargetInstance(FaultlineVirtualHost host, Type targetType)
    {
        if (targetType.IsAbstract && targetType.IsSealed)
        {
            return null;
        }

        if (!TryPlanConstruction(host, targetType, new HashSet<Type>(), out ConstructionPlan? plan, out string? error) || plan is null)
        {
            throw new InvalidOperationException(error ?? $"No public constructor on '{targetType.Name}' can be satisfied by the Floorplan virtual host.");
        }

        return ExecutePlan(host, plan);
    }

    public static async Task<object?> InvokeMethodCoreAsync(object? instance, MethodInfo method, object?[] args)
    {
        object? raw;
        try
        {
            raw = method.Invoke(instance, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            return null;
        }

        if (raw is null)
        {
            return null;
        }

        if (raw is Task task)
        {
            await task;
            return IsGenericTaskType(method.ReturnType) ? task.GetType().GetProperty("Result")?.GetValue(task) : null;
        }

        if (raw is ValueTask valueTask)
        {
            await valueTask;
            return null;
        }

        Type rawType = raw.GetType();
        if (rawType.IsGenericType && rawType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            if (rawType.GetMethod("AsTask", Type.EmptyTypes)?.Invoke(raw, null) is Task converted)
            {
                await converted;
                return converted.GetType().GetProperty("Result")?.GetValue(converted);
            }
        }

        return raw;
    }

    public static Type UnwrapAsyncReturnType(Type returnType)
    {
        if (returnType == typeof(Task) || returnType == typeof(ValueTask))
        {
            return typeof(void);
        }

        if (returnType.IsGenericType)
        {
            Type def = returnType.GetGenericTypeDefinition();
            if (def == typeof(Task<>) || def == typeof(ValueTask<>))
            {
                return returnType.GetGenericArguments()[0];
            }
        }

        return returnType;
    }

    private static bool IsGenericTaskType(Type returnType)
    {
        return returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>);
    }

    private static bool TryPlanConstruction(
        FaultlineVirtualHost host,
        Type type,
        HashSet<Type> visiting,
        out ConstructionPlan? plan,
        out string? error)
    {
        plan = null;
        if (!visiting.Add(type))
        {
            error = $"Cyclic constructor dependency detected while constructing '{type.Name}'.";
            return false;
        }

        try
        {
            ConstructorInfo[] ctors = type
                .GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .OrderByDescending(static c => c.GetParameters().Length)
                .ThenBy(static c => string.Join(",", c.GetParameters().Select(static p => p.ParameterType.FullName ?? p.ParameterType.Name)), StringComparer.Ordinal)
                .ToArray();

            string? firstError = null;
            foreach (ConstructorInfo ctor in ctors)
            {
                if (TryPlanConstructor(host, ctor, visiting, out ConstructionPlan? candidate, out string? candidateError))
                {
                    plan = candidate;
                    error = null;
                    return true;
                }

                firstError ??= candidateError;
            }

            error = firstError ?? $"No public constructor on '{type.Name}' can be satisfied by the Floorplan virtual host.";
            return false;
        }
        finally
        {
            visiting.Remove(type);
        }
    }

    private static bool TryPlanConstructor(
        FaultlineVirtualHost host,
        ConstructorInfo ctor,
        HashSet<Type> visiting,
        out ConstructionPlan? plan,
        out string? error)
    {
        ParameterInfo[] parameters = ctor.GetParameters();
        var argPlans = new ArgumentPlan[parameters.Length];

        for (int i = 0; i < parameters.Length; i++)
        {
            Type pType = parameters[i].ParameterType;
            if (host.TryResolveCapability(pType, out _))
            {
                argPlans[i] = new ArgumentPlan(ArgumentPlanKind.Capability, pType, null, null);
                continue;
            }

            if (IsFloorplanComponentType(pType, ctor.DeclaringType?.Assembly)
                && TryPlanConstruction(host, pType, visiting, out ConstructionPlan? nestedPlan, out _))
            {
                argPlans[i] = new ArgumentPlan(ArgumentPlanKind.NestedType, pType, nestedPlan, null);
                continue;
            }

            if (parameters[i].HasDefaultValue)
            {
                argPlans[i] = new ArgumentPlan(ArgumentPlanKind.DefaultValue, pType, null, parameters[i].DefaultValue);
                continue;
            }

            plan = null;
            error = $"Cannot satisfy constructor parameter '{parameters[i].Name}' of type '{pType.Name}' on '{ctor.DeclaringType?.Name}'. Supported virtual host capabilities: IFloorplanKeyValueStore, IFloorplanFileSystem, IFloorplanHttpClient, IFloorplanConsole, IFloorplanRandom, TimeProvider.";
            return false;
        }

        plan = new ConstructionPlan(ctor, argPlans);
        error = null;
        return true;
    }

    private static object ExecutePlan(FaultlineVirtualHost host, ConstructionPlan plan)
    {
        object?[] args = new object?[plan.Arguments.Length];
        for (int i = 0; i < plan.Arguments.Length; i++)
        {
            ArgumentPlan arg = plan.Arguments[i];
            args[i] = arg.Kind switch
            {
                ArgumentPlanKind.Capability when host.TryResolveCapability(arg.ParameterType, out object? cap) => cap,
                ArgumentPlanKind.NestedType when arg.NestedPlan is not null => ExecutePlan(host, arg.NestedPlan),
                ArgumentPlanKind.DefaultValue => arg.DefaultValue,
                _ => null,
            };
        }

        try
        {
            return plan.Constructor.Invoke(args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static bool IsFloorplanComponentType(Type candidate, Assembly? ownerAssembly)
    {
        if (!candidate.IsClass || candidate.IsAbstract || ownerAssembly is null)
        {
            return false;
        }

        bool sameScope = candidate.Assembly == ownerAssembly;
        if (!sameScope)
        {
            AssemblyLoadContext? ownerAlc = AssemblyLoadContext.GetLoadContext(ownerAssembly);
            AssemblyLoadContext? candidateAlc = AssemblyLoadContext.GetLoadContext(candidate.Assembly);
            sameScope = ownerAlc is not null
                && !ReferenceEquals(ownerAlc, AssemblyLoadContext.Default)
                && ReferenceEquals(ownerAlc, candidateAlc);
        }

        if (!sameScope)
        {
            return false;
        }

        foreach (CustomAttributeData attr in candidate.CustomAttributes)
        {
            string? fullName = attr.AttributeType.FullName;
            if (string.Equals(fullName, "Floorplan.FloorplanSpecAttribute", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private enum ArgumentPlanKind
    {
        Capability,
        NestedType,
        DefaultValue,
    }

    private sealed record ArgumentPlan(
        ArgumentPlanKind Kind,
        Type ParameterType,
        ConstructionPlan? NestedPlan,
        object? DefaultValue);

    private sealed record ConstructionPlan(ConstructorInfo Constructor, ArgumentPlan[] Arguments);
}
