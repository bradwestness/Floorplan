using Floorplan.Spec;

namespace Floorplan.Tests;

public sealed class SpecParserTests
{
    [Fact]
    public void Parse_ValidSpec_ExtractsPermissionsContractsAndExamples()
    {
        const string markdown = """
            # Orders/RefundRules

            Determines whether an order refund is permitted.

            ## Permissions
            - Note: pure domain logic
            - Only: `pure`, `time`

            ## Notes
            Arbitrary narrative section ignored by the parser.

            ## Behavior

            Narrative before first function.

            ### `CanRefund(amountCents: long, capturedCents: long, refundedCents: long) -> bool`

            Checks refund eligibility.

            - Given `capturedCents >= 0`
            - When `amountCents <= 0`, returns `result == false`
            - Returns `result == (amountCents > 0 and amountCents <= capturedCents - refundedCents)`

            | amountCents | capturedCents | refundedCents | returns |
            | --- | --- | --- | --- |
            | 500 | 1000 | 0 | true |
            | 1500 | 1000 | 0 | false |

            ### `Version() -> int`
            - Returns `result == 1`
            """;

        FloorplanSpec spec = SpecParser.Parse(markdown);

        Assert.Equal("Orders/RefundRules", spec.Name);
        Assert.Equal("Determines whether an order refund is permitted.", spec.Summary);
        Assert.Equal(["pure", "time"], spec.Permissions);

        Assert.Equal(2, spec.Functions.Count);
        SpecFunction fn = spec.Functions[0];
        Assert.Equal("CanRefund", fn.Name);
        Assert.Equal("bool", fn.ReturnType);
        Assert.Equal(3, fn.Parameters.Count);
        Assert.Equal(new SpecParameter("amountCents", "long"), fn.Parameters[0]);

        Assert.Equal(3, fn.Contracts.Count);
        Assert.Equal(SpecContractKind.Given, fn.Contracts[0].Kind);
        Assert.Equal(SpecContractKind.WhenThen, fn.Contracts[1].Kind);
        Assert.Equal("amountCents <= 0", fn.Contracts[1].Condition);
        Assert.Equal("result == false", fn.Contracts[1].Expression);
        Assert.Equal(SpecContractKind.Returns, fn.Contracts[2].Kind);

        Assert.NotNull(fn.Examples);
        Assert.Equal(["amountCents", "capturedCents", "refundedCents", "returns"], fn.Examples.Headers);
        Assert.Equal(2, fn.Examples.Rows.Count);
        Assert.Equal(["500", "1000", "0", "true"], fn.Examples.Rows[0]);

        SpecFunction zeroArg = spec.Functions[1];
        Assert.Equal("Version", zeroArg.Name);
        Assert.Empty(zeroArg.Parameters);
        Assert.Null(zeroArg.Examples);
    }

    [Fact]
    public void Parse_MissingTitle_ThrowsSpecParseException()
    {
        SpecParseException ex = Assert.Throws<SpecParseException>(() => SpecParser.Parse("## Permissions\n- Only: `pure`\n"));
        Assert.Equal(1, ex.LineNumber);
    }

    [Fact]
    public void Parse_InvalidFunctionHeading_ThrowsSpecParseException()
    {
        const string markdown = """
            # BadFn

            ## Behavior

            ### `NotAValidSignature`
            """;

        SpecParseException ex = Assert.Throws<SpecParseException>(() => SpecParser.Parse(markdown));
        Assert.Equal(5, ex.LineNumber);
    }

    [Fact]
    public void Parse_InvalidParameterDeclaration_ThrowsSpecParseException()
    {
        const string markdown = """
            # BadParam

            ## Behavior

            ### `Broken(missingType) -> int`
            """;

        SpecParseException ex = Assert.Throws<SpecParseException>(() => SpecParser.Parse(markdown));
        Assert.Equal(5, ex.LineNumber);
    }

    [Fact]
    public void Parse_MalformedTableRow_ThrowsSpecParseException()
    {
        const string markdown = """
            # BadTable

            ## Behavior

            ### `Add(a: int, b: int) -> int`

            | a | b | returns |
            | --- | --- | --- |
            | 1 | 2 |
            """;

        SpecParseException ex = Assert.Throws<SpecParseException>(() => SpecParser.Parse(markdown));
        Assert.Equal(9, ex.LineNumber);
    }

    [Fact]
    public void Attributes_ExposeConfiguredSpecPath()
    {
        var core = new FloorplanCoreAttribute("Orders/RefundRules.cs.v.md");
        var shell = new FloorplanShellAttribute("Orders/RefundHandler.cs.v.md");

        Assert.Equal("Orders/RefundRules.cs.v.md", core.SpecPath);
        Assert.Equal("Orders/RefundHandler.cs.v.md", shell.SpecPath);
    }
}
