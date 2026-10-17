namespace Tsheet.Core.Tests;

/// <summary>C7 section 3.2 / D8: fixed(n) rounding is half-away-from-zero, applied to the raw
/// double, never converted to decimal first.</summary>
public class FixedRoundingTests
{
    [Theory]
    [InlineData(2.5, 0, 3)]
    [InlineData(-0.5, 0, -1)]
    [InlineData(0.125, 2, 0.13)]
    [InlineData(1.005, 2, 1.00)] // The measured ClosedXML/double-domain case (C7 section 3.2): a
                                 // decimal-domain round of literal 1.005 would give 1.01.
    public void RoundAwayFromZero_MatchesC7Section3Point2(double value, int digits, decimal expected)
    {
        decimal actual = FixedPointRounding.RoundAwayFromZero(value, digits);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Format_PadsToDeclaredDigitCount()
    {
        Assert.Equal("1.00", FixedPointRounding.Format(1.005, 2));
        Assert.Equal("0.13", FixedPointRounding.Format(0.125, 2));
        Assert.Equal("3", FixedPointRounding.Format(2.5, 0));
    }

    [Fact]
    public void DecimalDomainRounding_WouldDisagreeOnTheMeasuredCase()
    {
        // This is the whole reason C7 section 3.2 fixes the rounding domain: converting to
        // decimal before rounding gives a different, non-C7-compliant answer for this input.
        decimal decimalDomainResult = Math.Round(1.005m, 2, MidpointRounding.AwayFromZero);
        Assert.Equal(1.01m, decimalDomainResult);
        Assert.NotEqual(decimalDomainResult, FixedPointRounding.RoundAwayFromZero(1.005, 2));
    }

    [Fact]
    public void GetFixed_RoundsOverPreciseTextInTheDoubleDomain()
    {
        string fixture = Fixtures.F(
            "---",
            "c7: \"1.0\"",
            "sheet: rounding",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  v: { type: fixed(2) }",
            "---",
            "id\tv",
            "r1\t1.005");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);
        Assert.True(result.Ok, string.Join("; ", result.Errors));

        TsheetRow row = Assert.Single(Assert.Single(result.Sheets).Rows);
        Assert.Equal(1.00m, row.GetFixed("v"));
    }
}
