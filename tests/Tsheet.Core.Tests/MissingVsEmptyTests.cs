using static Tsheet.Core.Tests.Fixtures;

namespace Tsheet.Core.Tests;

/// <summary>C7 section 3.1: missing (\N) and empty string are never the same thing.</summary>
public class MissingVsEmptyTests
{
    [Fact]
    public void IntColumnMissing_IsDistinctFromStrColumnEmpty()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(MissingVsEmpty);
        Assert.True(result.Ok, string.Join("; ", result.Errors));

        TsheetSheet sheet = Assert.Single(result.Sheets);
        TsheetRow r1 = sheet.Rows.Single(r => r.GetString("id") == "r1");

        Assert.True(r1.IsMissing("n"), "int column with literal \\N must read as missing");
        Assert.False(r1.IsMissing("s"), "str column with an empty field must NOT read as missing");
        Assert.Equal(string.Empty, r1.GetString("s"));

        Assert.Throws<InvalidOperationException>(() => r1.GetInt("n"));
    }

    [Fact]
    public void OrdinaryRow_HasNeitherMissingNorEmpty()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(MissingVsEmpty);
        TsheetSheet sheet = Assert.Single(result.Sheets);
        TsheetRow r2 = sheet.Rows.Single(r => r.GetString("id") == "r2");

        Assert.False(r2.IsMissing("n"));
        Assert.Equal(5, r2.GetInt("n"));
        Assert.Equal("hello", r2.GetString("s"));
    }
}
