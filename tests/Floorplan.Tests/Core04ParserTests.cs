using Floorplan.Spec;
using Xunit;

namespace Floorplan.Tests;

public sealed class Core04ParserTests
{
    [Fact]
    public void ParseCase_AcceptsReturnsFieldAndAfterMutParam()
    {
        string md = """
            # core04/breaker

            ## Permissions
            - Only: `pure`

            ## Behavior

            ### `Step(breaker: mut Breaker) -> CheckResult`

            #### Case: structured result and post-call mutation
            - `breaker`: `Breaker { state: 0 }`
            - `returns.ok`: `true`
            - `returns.code`: `200`
            - `after breaker.state`: `1`
            """;

        FloorplanSpec doc = SpecParser.Parse(md);
        Assert.Single(doc.Functions);
        Assert.Single(doc.Functions[0].Cases);
        Assert.Equal("true", doc.Functions[0].Cases[0].Bindings["returns.ok"]);
        Assert.Equal("1", doc.Functions[0].Cases[0].Bindings["after breaker.state"]);
    }

    [Theory]
    [InlineData("- `returns`: `1`\n- `returns.ok`: `true`")]
    [InlineData("- `returns.ok`: `true`\n- `returns`: `1`")]
    [InlineData("- `returns.`: `true`")]
    [InlineData("- `returns.1bad`: `true`")]
    [InlineData("- `after missing`: `1`")]
    [InlineData("- `after 1bad`: `1`")]
    [InlineData("- `x`")]
    [InlineData("- ``: `1`")]
    public void ParseCase_RejectsInvalidCore04Bindings(string bullets)
    {
        string md = $"""
            # core04/bad_case

            ## Permissions
            - Only: `pure`

            ## Behavior

            ### `Step(x: i32) -> i32`

            #### Case: bad
            {bullets}
            """;

        Assert.Throws<SpecParseException>(() => SpecParser.Parse(md));
    }

    [Fact]
    public void ParseCase_AcceptsFencedValueAndProcCapability()
    {
        string md = """
            # core04/proc_case

            ## Permissions
            - Only: `proc, io`

            ## Behavior

            ### `Run(input: string) -> string`

            #### Case: fenced
            - `input`:
            ```text
            hello
            ```
            - `returns`: `"hello"`
            """;

        FloorplanSpec doc = SpecParser.Parse(md);
        Assert.Contains("proc", doc.Permissions);
        Assert.Equal("hello", doc.Functions[0].Cases[0].Bindings["input"]);
    }

    [Fact]
    public void ParseScenario_AcceptsValidProcCountAndHttpResponseStatus()
    {
        string md = """
            # core04/scenarios

            ## Permissions
            - Only: `proc, http, io`

            ## Behavior

            ### `Run(x: i32) -> i32`

            #### Scenario: valid core 0.4 assertions
            - Given `stdin = "hi\n"`
            - When `Run(1)`
            - Then `stderr == ""`
            - Then `proc "git" was called 1 times`
            - Then `proc "git" was called 0 times in last call`
            - Then `http response status == 200`
            """;

        FloorplanSpec doc = SpecParser.Parse(md);
        Assert.Single(doc.Functions[0].Scenarios);
    }

    [Theory]
    [InlineData("proc \"git\" was called -1 times")]
    [InlineData("proc \"git\" was called abc times")]
    [InlineData("proc \"git\" was called  times")]
    [InlineData("proc \"git\" was called 1 times extra")]
    [InlineData("proc was called 1 times")]
    [InlineData("http response status == 999")]
    [InlineData("http response status == 99")]
    [InlineData("http response status != 200")]
    [InlineData("http response status == ok")]
    public void ParseScenario_RejectsInvalidCore04Assertions(string thenClause)
    {
        string md = $"""
            # core04/bad_scenario

            ## Permissions
            - Only: `proc, http`

            ## Behavior

            ### `Run(x: i32) -> i32`

            #### Scenario: bad
            - When `Run(1)`
            - Then `{thenClause}`
            """;

        Assert.Throws<SpecParseException>(() => SpecParser.Parse(md));
    }
}
