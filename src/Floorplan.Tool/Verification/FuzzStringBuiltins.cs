namespace Floorplan.Tool.Verification;

/// <summary>
/// Evaluates the VerifiedMark Core v0.2 portable string/byte built-in predicates inside <see cref="FuzzExprEvaluator"/>.
/// </summary>
internal static class FuzzStringBuiltins
{
    public static bool TryEvaluate(string name, List<object?> args, out object? result)
    {
        result = null;
        if (args.Count == 1)
        {
            switch (name)
            {
                case "len":
                    result = args[0] switch
                    {
                        string s => s.Length,
                        byte[] b => b.Length,
                        Array a => a.Length,
                        _ => throw new NotSupportedException("len() expects a string, byte[], or array."),
                    };
                    return true;
                case "is_empty":
                    result = args[0] switch
                    {
                        string s => s.Length == 0,
                        byte[] b => b.Length == 0,
                        Array a => a.Length == 0,
                        _ => throw new NotSupportedException("is_empty() expects a string, byte[], or array."),
                    };
                    return true;
                case "is_ascii":
                    result = CheckAllChars(args[0], static c => c <= 0x7F, name);
                    return true;
                case "is_ascii_printable":
                    result = CheckAllChars(args[0], static c => c is >= 0x20 and <= 0x7E, name);
                    return true;
                case "is_ascii_alphanumeric":
                    result = CheckAllChars(args[0], static c => (c is >= '0' and <= '9') || (c is >= 'A' and <= 'Z') || (c is >= 'a' and <= 'z'), name);
                    return true;
                case "has_control_chars":
                    result = !CheckAllChars(args[0], static c => c is > 0x1F and not 0x7F, name);
                    return true;
            }
        }

        if (args.Count == 2 && name is "starts_with" or "ends_with" or "contains")
        {
            if (args[0] is string s && args[1] is string p)
            {
                result = name switch
                {
                    "starts_with" => s.StartsWith(p, StringComparison.Ordinal),
                    "ends_with" => s.EndsWith(p, StringComparison.Ordinal),
                    _ => s.Contains(p, StringComparison.Ordinal),
                };
                return true;
            }

            if (args[0] is byte[] sb && args[1] is byte[] pb)
            {
                result = name switch
                {
                    "starts_with" => sb.AsSpan().StartsWith(pb),
                    "ends_with" => sb.AsSpan().EndsWith(pb),
                    _ => sb.AsSpan().IndexOf(pb) >= 0,
                };
                return true;
            }

            throw new NotSupportedException($"{name}() expects two strings or two byte[].");
        }

        return false;
    }

    private static bool CheckAllChars(object? value, Func<int, bool> predicate, string name)
    {
        if (value is string s)
        {
            foreach (char ch in s)
            {
                if (!predicate(ch))
                {
                    return false;
                }
            }

            return true;
        }

        if (value is byte[] bytes)
        {
            foreach (byte b in bytes)
            {
                if (!predicate(b))
                {
                    return false;
                }
            }

            return true;
        }

        throw new NotSupportedException($"{name}() expects a string or byte[].");
    }
}
