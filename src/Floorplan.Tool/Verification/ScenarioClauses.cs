namespace Floorplan.Tool.Verification;

internal abstract record ParsedScenarioClause;

internal sealed record GivenSeedClause(ulong Seed) : ParsedScenarioClause;

internal sealed record GivenClockClause(DateTimeOffset StartTime) : ParsedScenarioClause;

internal sealed record GivenDbSetClause(string Key, string Value) : ParsedScenarioClause;

internal sealed record GivenDbAbsentClause(string Key) : ParsedScenarioClause;

internal sealed record GivenFsSetClause(string Path, string Value) : ParsedScenarioClause;

internal sealed record GivenFsAbsentClause(string Path) : ParsedScenarioClause;

internal sealed record GivenHttpStubClause(string Method, string Url, int StatusCode, string Body) : ParsedScenarioClause;

internal sealed record GivenHttpTimeoutClause(string Method, string Url) : ParsedScenarioClause;

internal sealed record GivenStdinClause(string Input) : ParsedScenarioClause;

internal sealed record WhenInvokeClause(string MethodName, IReadOnlyList<string> RawArguments) : ParsedScenarioClause;

internal sealed record WhenAdvanceClockClause(TimeSpan Duration) : ParsedScenarioClause;

internal sealed record WhenCrashClause : ParsedScenarioClause;

internal sealed record FaultHttpFailRateClause(double Rate) : ParsedScenarioClause;

internal sealed record FaultHttpLatencyClause(TimeSpan Min, TimeSpan Max) : ParsedScenarioClause;

internal sealed record FaultFsDiskFullClause(bool IsDiskFull) : ParsedScenarioClause;

internal sealed record FaultFsTornWriteRateClause(double Rate) : ParsedScenarioClause;

internal sealed record FaultFsLatencyClause(TimeSpan Min, TimeSpan Max) : ParsedScenarioClause;

internal sealed record ThenReturnsEqualsClause(string ExpectedRaw) : ParsedScenarioClause;

internal sealed record ThenReturnsContainsClause(string Substring) : ParsedScenarioClause;

internal sealed record ThenStdoutEqualsClause(string Expected) : ParsedScenarioClause;

internal sealed record ThenStdoutContainsClause(string Substring) : ParsedScenarioClause;

internal sealed record ThenStderrEqualsClause(string Expected) : ParsedScenarioClause;

internal sealed record ThenStderrContainsClause(string Substring) : ParsedScenarioClause;

internal sealed record ThenDbEqualsClause(string Key, string Expected) : ParsedScenarioClause;

internal sealed record ThenDbAbsentClause(string Key) : ParsedScenarioClause;

internal sealed record ThenFsEqualsClause(string Path, string Expected) : ParsedScenarioClause;

internal sealed record ThenFsAbsentClause(string Path) : ParsedScenarioClause;

internal sealed record ThenHttpCalledClause(string Method, string Url) : ParsedScenarioClause;

internal sealed record ThenHttpCalledWithClause(string Method, string Url, string ExpectedBody) : ParsedScenarioClause;

internal sealed record ThenHttpNotCalledClause(string Method, string Url) : ParsedScenarioClause;

internal sealed record ThenHttpCalledCountClause(string Method, string Url, int ExpectedCount, bool LastCallOnly) : ParsedScenarioClause;

internal sealed record ThenFailsWithClause(string FaultName) : ParsedScenarioClause;
