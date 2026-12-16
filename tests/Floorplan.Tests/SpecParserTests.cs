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
            - Only: `pure`

            ## Behavior

            ### `CanRefund(amountCents: long, capturedCents: long, refundedCents: long) -> bool`

            - Given `capturedCents >= 0`
            - When `amountCents <= 0`, returns `result == false`
            - Returns `result == (amountCents > 0 and amountCents <= capturedCents - refundedCents)`

            | amountCents | capturedCents | refundedCents | returns |
            | --- | --- | --- | --- |
            | 500 | 1000 | 0 | true |
            | 1500 | 1000 | 0 | false |
            """;

        FloorplanSpec spec = SpecParser.Parse(markdown);

        Assert.Equal("Orders/RefundRules", spec.Name);
        Assert.Equal("Determines whether an order refund is permitted.", spec.Summary);
        Assert.Equal(["pure"], spec.Permissions);

        SpecFunction fn = Assert.Single(spec.Functions);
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
    }

    [Fact]
    public void Parse_MissingTitle_ThrowsSpecParseException()
    {
        SpecParseException ex = Assert.Throws<SpecParseException>(() => SpecParser.Parse("## Permissions\n- Only: `pure`\n"));
        Assert.Equal(1, ex.LineNumber);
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
}
