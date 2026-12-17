using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Runtime reflection, struct instantiation, checked arithmetic, and comparison helpers for
/// <see cref="FuzzExprEvaluator"/>.
/// </summary>
internal static class FuzzValueOps
{
    public static Type? FindAssemblyType(Assembly assembly, string simpleName)
    {
        Type? direct = assembly.GetTypes().FirstOrDefault(t => string.Equals(t.Name, simpleName, StringComparison.Ordinal));
        if (direct is not null)
        {
            return direct;
        }

        AssemblyLoadContext? loadContext = AssemblyLoadContext.GetLoadContext(assembly);
        if (loadContext is null || ReferenceEquals(loadContext, AssemblyLoadContext.Default))
        {
            return null;
        }

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<Assembly>();
        if (assembly.GetName().Name is string rootName)
        {
            visited.Add(rootName);
        }

        queue.Enqueue(assembly);
        while (queue.Count > 0)
        {
            Assembly current = queue.Dequeue();
            foreach (AssemblyName refName in current.GetReferencedAssemblies())
            {
                if (refName.Name is not string depName || !visited.Add(depName) || IsSystemAssemblyName(depName))
                {
                    continue;
                }

                Assembly? loadedDep = TryLoadInContext(loadContext, refName);
                if (loadedDep is null || !ReferenceEquals(AssemblyLoadContext.GetLoadContext(loadedDep), loadContext))
                {
                    continue;
                }

                Type? match = loadedDep.GetTypes().FirstOrDefault(t => string.Equals(t.Name, simpleName, StringComparison.Ordinal));
                if (match is not null)
                {
                    return match;
                }

                queue.Enqueue(loadedDep);
            }
        }

        return null;
    }

    private static Assembly? TryLoadInContext(AssemblyLoadContext loadContext, AssemblyName assemblyName)
    {
        try
        {
            return loadContext.LoadFromAssemblyName(assemblyName);
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return null;
        }
    }

    private static bool IsSystemAssemblyName(string assemblyName)
    {
        return string.Equals(assemblyName, "System", StringComparison.OrdinalIgnoreCase)
            || assemblyName.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
            || string.Equals(assemblyName, "Microsoft", StringComparison.OrdinalIgnoreCase)
            || assemblyName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
            || string.Equals(assemblyName, "netstandard", StringComparison.OrdinalIgnoreCase)
            || string.Equals(assemblyName, "mscorlib", StringComparison.OrdinalIgnoreCase)
            || ProjectGraphRules.IsHostProvidedAssembly(assemblyName.ToLowerInvariant());
    }

    public static MethodInfo? ResolveStaticMethod(Type coreType, string name, int argCount)
    {
        return coreType
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal) && m.GetParameters().Length == argCount);
    }

    public static object? InvokeStaticMethod(MethodInfo method, List<object?> args)
    {
        ParameterInfo[] parameters = method.GetParameters();
        if (parameters.Length != args.Count)
        {
            throw new InvalidOperationException(
                $"Method '{method.Name}' expects {parameters.Length} argument(s) but got {args.Count}.");
        }

        object?[] converted = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            converted[i] = CoerceArgument(args[i], parameters[i].ParameterType);
        }

        return method.Invoke(null, converted);
    }

    public static object ConstructNamedStruct(Type structType, Dictionary<string, object?> fields)
    {
        ConstructorInfo? bestCtor = structType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(c => c.GetParameters().Length == fields.Count);

        if (bestCtor is not null)
        {
            ParameterInfo[] ctorParams = bestCtor.GetParameters();
            object?[] ctorArgs = new object?[ctorParams.Length];
            for (int i = 0; i < ctorParams.Length; i++)
            {
                string paramName = ctorParams[i].Name ?? string.Empty;
                if (!fields.TryGetValue(paramName, out object? rawVal))
                {
                    throw new FormatException($"Struct literal '{structType.Name}' is missing field '{paramName}'.");
                }

                ctorArgs[i] = CoerceArgument(rawVal, ctorParams[i].ParameterType);
            }

            return bestCtor.Invoke(ctorArgs);
        }

        object instance = Activator.CreateInstance(structType)
            ?? throw new InvalidOperationException($"Unable to instantiate '{structType.Name}'.");
        foreach ((string key, object? rawVal) in fields)
        {
            PropertyInfo? prop = structType.GetProperty(key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop is not null && prop.CanWrite)
            {
                prop.SetValue(instance, CoerceArgument(rawVal, prop.PropertyType));
                continue;
            }

            FieldInfo? field = structType.GetField(key, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (field is not null && !field.IsInitOnly && !field.IsLiteral)
            {
                field.SetValue(instance, CoerceArgument(rawVal, field.FieldType));
                continue;
            }

            throw new FormatException($"Unknown or read-only member '{key}' on struct '{structType.Name}'.");
        }

        return instance;
    }

    public static object ConstructPositionalStruct(Type structType, List<object?> args)
    {
        ConstructorInfo ctor = structType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(c => c.GetParameters().Length == args.Count)
            ?? throw new InvalidOperationException($"No constructor with {args.Count} argument(s) found on '{structType.Name}'.");

        ParameterInfo[] ctorParams = ctor.GetParameters();
        object?[] converted = new object?[ctorParams.Length];
        for (int i = 0; i < ctorParams.Length; i++)
        {
            converted[i] = CoerceArgument(args[i], ctorParams[i].ParameterType);
        }

        return ctor.Invoke(converted);
    }

    public static object? ReadMember(object? instance, string memberName)
    {
        if (instance is null)
        {
            throw new InvalidOperationException($"Cannot read member '{memberName}' on null.");
        }

        Type type = instance.GetType();
        PropertyInfo? prop = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (prop is not null && prop.GetIndexParameters().Length == 0)
        {
            return prop.GetValue(instance);
        }

        FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (field is not null)
        {
            return field.GetValue(instance);
        }

        throw new InvalidOperationException($"Member '{memberName}' not found on '{type.Name}'.");
    }

    public static object? CoerceArgument(object? value, Type targetType)
    {
        if (value is null)
        {
            return null;
        }

        Type effectiveType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (effectiveType.IsInstanceOfType(value))
        {
            return value;
        }

        if (effectiveType == typeof(char) && value is string { Length: 1 } singleChar)
        {
            return singleChar[0];
        }

        TypeCode targetCode = Type.GetTypeCode(effectiveType);
        if (targetCode is >= TypeCode.SByte and <= TypeCode.Decimal && value is not IConvertible)
        {
            throw new InvalidOperationException(
                $"Cannot convert fuzz value of type '{value.GetType().Name}' to '{effectiveType.Name}'.");
        }

        return targetCode switch
        {
            TypeCode.SByte => Convert.ToSByte(value, CultureInfo.InvariantCulture),
            TypeCode.Byte => Convert.ToByte(value, CultureInfo.InvariantCulture),
            TypeCode.Int16 => Convert.ToInt16(value, CultureInfo.InvariantCulture),
            TypeCode.UInt16 => Convert.ToUInt16(value, CultureInfo.InvariantCulture),
            TypeCode.Int32 => Convert.ToInt32(value, CultureInfo.InvariantCulture),
            TypeCode.UInt32 => Convert.ToUInt32(value, CultureInfo.InvariantCulture),
            TypeCode.Int64 => Convert.ToInt64(value, CultureInfo.InvariantCulture),
            TypeCode.UInt64 => Convert.ToUInt64(value, CultureInfo.InvariantCulture),
            TypeCode.Single => Convert.ToSingle(value, CultureInfo.InvariantCulture),
            TypeCode.Double => Convert.ToDouble(value, CultureInfo.InvariantCulture),
            TypeCode.Decimal => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
            _ => value,
        };
    }

    public static bool CompareValues(object? left, object? right, string op)
    {
        if (op is "==" or "!=")
        {
            bool eq = AreEqual(left, right);
            return op == "==" ? eq : !eq;
        }

        if (left is null || right is null || !IsNumeric(left) || !IsNumeric(right))
        {
            throw new InvalidOperationException($"Ordering operator '{op}' requires numeric operands.");
        }

        int cmp = Convert.ToDecimal(left, CultureInfo.InvariantCulture)
            .CompareTo(Convert.ToDecimal(right, CultureInfo.InvariantCulture));

        return op switch
        {
            "<" => cmp < 0,
            "<=" => cmp <= 0,
            ">" => cmp > 0,
            ">=" => cmp >= 0,
            _ => throw new NotSupportedException($"Unsupported comparison operator '{op}'."),
        };
    }

    public static object Negate(object? value)
    {
        if (value is null || !IsNumeric(value))
        {
            throw new InvalidOperationException("Unary '-' requires a numeric operand.");
        }

        return value is decimal d ? -d : checked(-ToInt64(value));
    }

    public static object ApplyArithmetic(object? left, object? right, char op)
    {
        if (left is null || right is null || !IsNumeric(left) || !IsNumeric(right))
        {
            throw new InvalidOperationException($"Arithmetic operator '{op}' requires numeric operands.");
        }

        if (left is decimal || right is decimal)
        {
            decimal a = Convert.ToDecimal(left, CultureInfo.InvariantCulture);
            decimal b = Convert.ToDecimal(right, CultureInfo.InvariantCulture);
            return op switch
            {
                '+' => a + b,
                '-' => a - b,
                '*' => a * b,
                '/' => a / b,
                '%' => a % b,
                _ => throw new NotSupportedException($"Unsupported arithmetic operator '{op}'."),
            };
        }

        long la = ToInt64(left);
        long lb = ToInt64(right);
        return checked(op switch
        {
            '+' => la + lb,
            '-' => la - lb,
            '*' => la * lb,
            '/' => la / lb,
            '%' => la % lb,
            _ => throw new NotSupportedException($"Unsupported arithmetic operator '{op}'."),
        });
    }

    public static long ToInt64(object? value) => Convert.ToInt64(value, CultureInfo.InvariantCulture);

    public static bool ToBool(object? value) => value is bool b ? b : throw new InvalidOperationException("Expected boolean expression.");

    private static bool AreEqual(object? left, object? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (IsNumeric(left) && IsNumeric(right))
        {
            return Convert.ToDecimal(left, CultureInfo.InvariantCulture)
                == Convert.ToDecimal(right, CultureInfo.InvariantCulture);
        }

        return Equals(left, right);
    }

    private static bool IsNumeric(object value)
    {
        return value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;
    }
}
