namespace Floorplan.Spec;

/// <summary>
/// Parses and validates VerifiedMark Core <c>#### Case:</c> binding bullets,
/// including Core 0.4 <c>returns.&lt;field&gt;</c> and <c>after &lt;param&gt;[.&lt;field&gt;]</c> assertions.
/// </summary>
internal static class SpecCaseParser
{
    public static void ParseCaseLine(SpecFunctionBuilder fn, SpecCaseBuilder currentCase, string trimmed, int lineNumber)
    {
        if (!trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return;
        }

        string body = trimmed[2..].Trim();
        if (!body.StartsWith('`'))
        {
            return;
        }

        int endKey = body.IndexOf('`', 1);
        if (endKey <= 1)
        {
            throw new SpecParseException($"Invalid '#### Case:' binding '{trimmed}'.", lineNumber);
        }

        string key = body[1..endKey].Trim();
        string rest = body[(endKey + 1)..].TrimStart();
        if (!rest.StartsWith(':'))
        {
            throw new SpecParseException($"Invalid '#### Case:' binding '{trimmed}'. Expected '- `name`: `value`'.", lineNumber);
        }

        ValidateCaseBindingKey(fn, currentCase, key, lineNumber);

        string valuePart = rest[1..].Trim();
        if (valuePart.Length == 0)
        {
            currentCase.PendingFenceKey = key;
            return;
        }

        string unwrapped = SpecParser.TryUnwrapBackticks(valuePart, out string inner) ? inner : valuePart;
        SpecLevel2Parser.ValidateAtFileValue(unwrapped, lineNumber);
        currentCase.Bindings[key] = unwrapped;
        currentCase.PendingFenceKey = null;
    }

    private static void ValidateCaseBindingKey(SpecFunctionBuilder fn, SpecCaseBuilder currentCase, string key, int lineNumber)
    {
        if (string.Equals(key, "returns", StringComparison.Ordinal))
        {
            if (currentCase.Bindings.Keys.Any(k => k.StartsWith("returns.", StringComparison.Ordinal)))
            {
                throw new SpecParseException("Cannot mix 'returns' and 'returns.<field>' in the same '#### Case:' block.", lineNumber);
            }

            return;
        }

        if (key.StartsWith("returns.", StringComparison.Ordinal))
        {
            if (currentCase.Bindings.ContainsKey("returns"))
            {
                throw new SpecParseException("Cannot mix 'returns' and 'returns.<field>' in the same '#### Case:' block.", lineNumber);
            }

            string fieldPath = key[8..];
            if (fieldPath.Length == 0 || !fieldPath.Split('.').All(SpecParser.IsValidIdentifier))
            {
                throw new SpecParseException($"Invalid field path '{key}' in '#### Case:' binding.", lineNumber);
            }

            return;
        }

        if (key.StartsWith("after ", StringComparison.Ordinal))
        {
            string target = key[6..].Trim();
            string[] parts = target.Split('.');
            if (parts.Length == 0 || !parts.All(SpecParser.IsValidIdentifier))
            {
                throw new SpecParseException($"Invalid post-call assertion target '{key}' in '#### Case:' binding.", lineNumber);
            }

            string paramName = parts[0];
            if (!fn.Parameters.Any(p => string.Equals(p.Name, paramName, StringComparison.Ordinal)))
            {
                throw new SpecParseException($"Unknown parameter '{paramName}' in '#### Case:' binding '{key}'.", lineNumber);
            }
        }
    }
}
