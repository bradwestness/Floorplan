using System.Globalization;
using System.Reflection;
using System.Text;
using Floorplan.Spec;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Classifies exceptions thrown during <c>#### Scenario:</c> <c>When</c> invocations into
/// modeled failures (eligible to satisfy <c>Then fails with "&lt;fault&gt;"</c>) versus
/// non-modeled infrastructure, budget, linkage, or precondition failures (which MUST NEVER
/// satisfy <c>fails with</c>, per VerifiedMark Core §8.3 / #68).
/// </summary>
internal static class ScenarioFaultClassifier
{
    public static bool IsModeledFailure(Exception ex, FaultlineVirtualHost host, out string canonicalFault)
    {
        canonicalFault = string.Empty;

        if (ex is OutOfMemoryException
            or StackOverflowException
            or AccessViolationException
            or MissingMethodException
            or MissingMemberException
            or TypeLoadException
            or BadImageFormatException
            or InvalidProgramException
            or NotImplementedException)
        {
            return false;
        }

        if (host.World.StepCount >= FaultlineVirtualHost.DefaultMaxSteps)
        {
            return false;
        }

        string? ns = ex.GetType().Namespace;
        if (ns is not null
            && (string.Equals(ns, "Faultline", StringComparison.Ordinal)
                || ns.StartsWith("Faultline.", StringComparison.Ordinal)))
        {
            return false;
        }

        if (ex is ArgumentException argEx
            && argEx.Message.StartsWith("Precondition violated for ", StringComparison.Ordinal))
        {
            return false;
        }

        canonicalFault = GetCanonicalFaultName(ex.GetType());
        return true;
    }

    public static bool MatchesFault(Exception ex, string expectedFault)
    {
        Type exType = ex.GetType();
        if (string.Equals(expectedFault, exType.Name, StringComparison.Ordinal))
        {
            return true;
        }

        string shortName = StripExceptionSuffix(exType.Name);
        if (string.Equals(expectedFault, shortName, StringComparison.Ordinal))
        {
            return true;
        }

        string canonical = GetCanonicalFaultName(exType);
        if (string.Equals(expectedFault, canonical, StringComparison.Ordinal))
        {
            return true;
        }

        foreach (string alias in GetAliases(exType))
        {
            if (string.Equals(expectedFault, alias, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static string GetCanonicalFaultName(Type exceptionType)
    {
        if (exceptionType == typeof(ArgumentException))
        {
            return "invalid_argument";
        }

        if (exceptionType == typeof(HttpRequestException))
        {
            return "http_error";
        }

        if (exceptionType == typeof(IOException))
        {
            return "io_error";
        }

        if (exceptionType == typeof(FormatException))
        {
            return "format_error";
        }

        if (exceptionType == typeof(UnauthorizedAccessException))
        {
            return "unauthorized";
        }

        if (exceptionType == typeof(OperationCanceledException) || exceptionType == typeof(TaskCanceledException))
        {
            return "canceled";
        }

        return ToSnakeCase(StripExceptionSuffix(exceptionType.Name));
    }

    public static bool TryCheckPreconditions(
        IReadOnlyList<SpecFunction> specFunctions,
        MethodInfo method,
        object?[] args,
        Assembly assembly,
        Type targetType,
        Dictionary<string, string> constants,
        out string? violatedClause)
    {
        violatedClause = null;
        SpecFunction? matchedFn = specFunctions.FirstOrDefault(f =>
            string.Equals(f.Name, method.Name, StringComparison.Ordinal)
            && f.Parameters.Count == args.Length);
        if (matchedFn is null)
        {
            return true;
        }

        List<SpecContract> givens = matchedFn.Contracts.Where(static c => c.Kind == SpecContractKind.Given).ToList();
        if (givens.Count == 0)
        {
            return true;
        }

        var env = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach ((string k, string rawVal) in constants)
        {
            if (long.TryParse(rawVal.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
            {
                env[k] = l;
            }
            else if (bool.TryParse(rawVal.Trim(), out bool b))
            {
                env[k] = b;
            }
            else if (decimal.TryParse(rawVal.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d))
            {
                env[k] = d;
            }
        }

        ParameterInfo[] parameters = method.GetParameters();
        for (int i = 0; i < parameters.Length && i < args.Length; i++)
        {
            string? paramName = parameters[i].Name;
            if (!string.IsNullOrEmpty(paramName))
            {
                env[paramName] = args[i];
            }

            if (i < matchedFn.Parameters.Count)
            {
                env[matchedFn.Parameters[i].Name] = args[i];
            }
        }

        foreach (SpecContract given in givens)
        {
            if (TryEvaluateBooleanPrecondition(given.Expression, assembly, targetType, env) == false)
            {
                violatedClause = given.Expression;
                return false;
            }
        }

        return true;
    }

    private static bool? TryEvaluateBooleanPrecondition(
        string expression,
        Assembly assembly,
        Type targetType,
        Dictionary<string, object?> env)
    {
        try
        {
            return FuzzExprEvaluator.Evaluate(expression, assembly, targetType, env) as bool?;
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or NotSupportedException or InvalidCastException)
        {
            return null;
        }
    }

    private static IEnumerable<string> GetAliases(Type exceptionType)
    {
        string snake = ToSnakeCase(StripExceptionSuffix(exceptionType.Name));
        yield return snake;

        if (exceptionType == typeof(ArgumentException))
        {
            yield return "argument";
            yield return "invalid_argument";
        }
        else if (exceptionType == typeof(UnauthorizedAccessException))
        {
            yield return "unauthorized";
            yield return "unauthorized_access";
        }
        else if (exceptionType == typeof(OperationCanceledException) || exceptionType == typeof(TaskCanceledException))
        {
            yield return "canceled";
            yield return "cancelled";
        }
        else if (exceptionType == typeof(HttpRequestException))
        {
            yield return "http_error";
            yield return "http_request";
        }
        else if (exceptionType == typeof(IOException))
        {
            yield return "io_error";
        }
        else if (exceptionType == typeof(FormatException))
        {
            yield return "format_error";
        }
    }

    private static string StripExceptionSuffix(string typeName)
    {
        return typeName.Length > "Exception".Length && typeName.EndsWith("Exception", StringComparison.Ordinal)
            ? typeName[..^"Exception".Length]
            : typeName;
    }

    private static string ToSnakeCase(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (char.IsUpper(c))
            {
                bool prevLowerOrDigit = i > 0 && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]));
                bool nextLower = i > 0 && i + 1 < name.Length && char.IsUpper(name[i - 1]) && char.IsLower(name[i + 1]);
                if (prevLowerOrDigit || nextLower)
                {
                    sb.Append('_');
                }

                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}
