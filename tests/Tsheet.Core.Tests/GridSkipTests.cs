using static Tsheet.Core.Tests.Fixtures;

namespace Tsheet.Core.Tests;

/// <summary>C7 section 7.2: grid sections are not read, but the fact that one was skipped is
/// never silent -- it must be enumerable by name.</summary>
public class GridSkipTests
{
    [Fact]
    public void GridSection_IsListedByNameAndNotTreatedAsATable()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(GridAndTable);

        Assert.True(result.Ok, string.Join("; ", result.Errors));
        Assert.Equal(new[] { "calc_scratch" }, result.SkippedGridSections);
        Assert.DoesNotContain(result.Sheets, s => s.Name == "calc_scratch");
    }

    [Fact]
    public void TableSectionAfterAGridSection_StillReadsNormally()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(GridAndTable);

        TsheetSheet enemy = Assert.Single(result.Sheets, s => s.Name == "敵");
        Assert.Equal(2, enemy.Rows.Count);
        Assert.Equal(100, enemy.Rows.Single(r => r.GetString("id") == "goblin").GetInt("攻撃力"));
    }

    [Fact]
    public void NoGridSections_YieldsAnEmptyList()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(Enemy);

        Assert.Empty(result.SkippedGridSections);
    }
}
