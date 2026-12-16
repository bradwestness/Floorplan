using System.Globalization;
using Floorplan.Spec;
using Microsoft.CodeAnalysis;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Bidirectional lookup table between enum member names and distinct 64-bit integer values.
/// </summary>
internal sealed record FsmEnumMap(
    string TypeName,
    IReadOnlyDictionary<string, long> NameToValue,
    IReadOnlyDictionary<long, string> ValueToName,
    IReadOnlyList<long> ValuesInOrder);

/// <summary>
/// Builds FSM enum value maps, validates state completeness and event-label determinism,
/// and decodes Z3 numeric counterexamples back into qualified C# enum member names.
/// </summary>
internal static class FsmEnumValidator
{
    public static FsmEnumMap? TryBuildEnumMap(
        string specFileName,
        string methodName,
        INamedTypeSymbol enumType,
        List<VerifyIssue> issues)
    {
        if (enumType.EnumUnderlyingType?.SpecialType == SpecialType.System_UInt64)
        {
            issues.Add(new VerifyIssue(
                "fsm",
                specFileName,
                methodName,
                $"Enum '{enumType.Name}' uses unsupported underlying type 'ulong'; FSM verification requires signed 64-bit integer values."));
            return null;
        }

        var nameToValue = new Dictionary<string, long>(StringComparer.Ordinal);
        var valueToName = new Dictionary<long, string>();
        var valuesInOrder = new List<long>();
        bool hasError = false;

        foreach (ISymbol member in enumType.GetMembers())
        {
            if (member is not IFieldSymbol { HasConstantValue: true } field || field.ConstantValue is null)
            {
                continue;
            }

            if (field.ConstantValue is ulong unsignedVal && unsignedVal > long.MaxValue)
            {
                issues.Add(new VerifyIssue(
                    "fsm",
                    specFileName,
                    methodName,
                    $"Enum member '{enumType.Name}.{field.Name}' exceeds signed 64-bit integer range and is not supported in FSM verification."));
                hasError = true;
                continue;
            }

            long numeric = Convert.ToInt64(field.ConstantValue, CultureInfo.InvariantCulture);
            nameToValue[field.Name] = numeric;
            if (!valueToName.TryAdd(numeric, field.Name))
            {
                issues.Add(new VerifyIssue(
                    "fsm",
                    specFileName,
                    methodName,
                    $"Enum '{enumType.Name}' has duplicate numeric value {numeric} shared by '{valueToName[numeric]}' and '{field.Name}'; FSM verification requires distinct enum values."));
                hasError = true;
            }
            else
            {
                valuesInOrder.Add(numeric);
            }
        }

        if (valuesInOrder.Count == 0)
        {
            issues.Add(new VerifyIssue("fsm", specFileName, methodName, $"Enum '{enumType.Name}' declares no members."));
            return null;
        }

        return hasError ? null : new FsmEnumMap(enumType.Name, nameToValue, valueToName, valuesInOrder);
    }

    public static bool ValidateStateEnumCompleteness(
        string specFileName,
        string methodName,
        SpecStateMachine fsm,
        FsmEnumMap stateMap,
        List<VerifyIssue> issues)
    {
        int before = issues.Count;
        var diagramStates = new HashSet<string>(fsm.States, StringComparer.Ordinal);

        foreach (string state in fsm.States)
        {
            if (!stateMap.NameToValue.ContainsKey(state))
            {
                issues.Add(new VerifyIssue(
                    "fsm",
                    specFileName,
                    methodName,
                    $"State '{state}' declared in stateDiagram-v2 is missing from enum '{stateMap.TypeName}'."));
            }
        }

        foreach (string member in stateMap.NameToValue.Keys)
        {
            if (!diagramStates.Contains(member))
            {
                issues.Add(new VerifyIssue(
                    "fsm",
                    specFileName,
                    methodName,
                    $"Enum member '{stateMap.TypeName}.{member}' is not declared in stateDiagram-v2."));
            }
        }

        return issues.Count == before;
    }

    public static bool ValidateEventLabels(
        string specFileName,
        string methodName,
        SpecStateMachine fsm,
        FsmEnumMap eventMap,
        List<VerifyIssue> issues)
    {
        int before = issues.Count;
        var resolvedTargets = new Dictionary<(string From, long EventValue), (string To, string Label)>();
        foreach (SpecStateTransition transition in fsm.Transitions)
        {
            if (transition.Label is null)
            {
                issues.Add(new VerifyIssue(
                    "fsm",
                    specFileName,
                    methodName,
                    $"Transition '{transition.From} --> {transition.To}' (line {transition.LineNumber}) is missing an event label required for '{eventMap.TypeName}'."));
                continue;
            }

            if (!TryResolveEventValue(eventMap, transition.Label, out long evVal))
            {
                issues.Add(new VerifyIssue(
                    "fsm",
                    specFileName,
                    methodName,
                    $"Transition label '{transition.Label}' on '{transition.From} --> {transition.To}' does not match any member of enum '{eventMap.TypeName}'."));
                continue;
            }

            (string From, long EventValue) key = (transition.From, evVal);
            if (resolvedTargets.TryGetValue(key, out (string To, string Label) existing)
                && !string.Equals(existing.To, transition.To, StringComparison.Ordinal))
            {
                string canonicalEvent = eventMap.ValueToName.TryGetValue(evVal, out string? evName)
                    ? $"{eventMap.TypeName}.{evName}"
                    : transition.Label;
                issues.Add(new VerifyIssue(
                    "fsm",
                    specFileName,
                    methodName,
                    $"Nondeterministic transition from '{transition.From}' on event '{canonicalEvent}' (labels '{existing.Label}' and '{transition.Label}'): targets both '{existing.To}' and '{transition.To}'."));
            }
            else
            {
                resolvedTargets[key] = (transition.To, transition.Label);
            }
        }

        return issues.Count == before;
    }

    public static bool TryResolveEventValue(FsmEnumMap eventMap, string label, out long value)
    {
        if (eventMap.NameToValue.TryGetValue(label, out value))
        {
            return true;
        }

        string prefix = $"{eventMap.TypeName}.";
        if (label.StartsWith(prefix, StringComparison.Ordinal))
        {
            return eventMap.NameToValue.TryGetValue(label[prefix.Length..], out value);
        }

        value = 0;
        return false;
    }

    public static Dictionary<string, string> DecodeCounterexample(
        IReadOnlyDictionary<string, string> raw,
        Dictionary<string, FsmEnumMap> decodeMaps)
    {
        var decoded = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string val) in raw)
        {
            if (decodeMaps.TryGetValue(key, out FsmEnumMap? map)
                && long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out long numeric)
                && map.ValueToName.TryGetValue(numeric, out string? memberName))
            {
                decoded[key] = $"{map.TypeName}.{memberName}";
            }
            else
            {
                decoded[key] = val;
            }
        }

        return decoded;
    }
}
