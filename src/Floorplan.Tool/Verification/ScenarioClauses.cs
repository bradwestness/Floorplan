namespace Floorplan.Tool.Verification;

internal abstract record ParsedScenarioClause;

internal sealed record GivenSeedClause(ulong Seed) : ParsedScenarioClause;

internal sealed record GivenDbSetClause(string Key, string Value) : ParsedScenarioClause;

internal sealed record GivenDbAbsentClause(string Key) : ParsedScenarioClause;

internal sealed record GivenFsSetClause(string Path, string Value) : ParsedScenarioClause;

internal sealed record GivenFsAbsentClause(string Path) : ParsedScenarioClause;

internal sealed record GivenHttpStubClause(string Method, string Url, int StatusCode, string Body) : ParsedScenarioClause;

internal sealed record WhenInvokeClause(string MethodName, IReadOnlyList<string> RawArguments) : ParsedScenarioClause;

internal sealed record ThenReturnsEqualsClause(string ExpectedRaw) : ParsedScenarioClause;

internal sealed record ThenReturnsContainsClause(string Substring) : ParsedScenarioClause;

internal sealed record ThenStdoutEqualsClause(string Expected) : ParsedScenarioClause;

internal sealed record ThenStdoutContainsClause(string Substring) : ParsedScenarioClause;

internal sealed record ThenDbEqualsClause(string Key, string Expected) : ParsedScenarioClause;

internal sealed record ThenDbAbsentClause(string Key) : ParsedScenarioClause;

internal sealed record ThenFsEqualsClause(string Path, string Expected) : ParsedScenarioClause;

internal sealed record ThenFsAbsentClause(string Path) : ParsedScenarioClause;

internal sealed record ThenHttpCalledClause(string Method, string Url) : ParsedScenarioClause;

internal sealed record ThenHttpCalledWithClause(string Method, string Url, string ExpectedBody) : ParsedScenarioClause;

internal sealed record ThenHttpNotCalledClause(string Method, string Url) : ParsedScenarioClause;
