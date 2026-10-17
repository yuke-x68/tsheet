using Xunit;

namespace Tsheet.Formula.Tests;

public class CollapseTests
{
    [Theory]
    [InlineData("B8", "[@攻撃力]")]
    [InlineData("C8", "[@係数]")]
    [InlineData("D8", "[@出力]")]
    [InlineData("B8*C8", "[@攻撃力]*[@係数]")]
    [InlineData("B8 * C8 / 60", "[@攻撃力] * [@係数] / 60")]
    public void CollapsesThisRowCellReferences(string a1, string expectedStructured)
    {
        string actual = StructuredReferenceConverter.CollapseToStructuredRef(a1, TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal(expectedStructured, actual);
    }

    [Theory]
    [InlineData("B5:B20", "Table1[攻撃力]")]
    [InlineData("C5:C20", "Table1[係数]")]
    [InlineData("SUM(B5:B20)", "SUM(Table1[攻撃力])")]
    [InlineData("$B$5:$B$20", "Table1[攻撃力]")]
    public void CollapsesWholeColumnRanges(string a1, string expectedStructured)
    {
        string actual = StructuredReferenceConverter.CollapseToStructuredRef(a1, TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal(expectedStructured, actual);
    }

    [Fact]
    public void CollapsesBracketedColumnNames()
    {
        string actual = StructuredReferenceConverter.CollapseToStructuredRef(
            "A3 & B3 & C3", TestTables.Table2, TestTables.Table2TargetRow);
        Assert.Equal("[@[Column Name]] & [@[Rate,X]] & [@PlainCol]", actual);
    }

    [Fact]
    public void CollapsesColumnAbsoluteSingleCellReferences_ButNotRowAbsoluteOnes()
    {
        // ★★ task028 B3/D30 の訂正 (2026-09-21). `$` on the COLUMN (`$B8`) is an Excel
        // author's habit -- the row is still relative, so it still means "this row" and folds to
        // `[@Column]` like the bare form. `$` on the ROW (`B$8`, `$B$8`) is not habit: it pins the
        // reference to row 8, so from every other row it still reads row 8. `[@Column]` cannot
        // express that, so folding it would silently change the formula -- those two are left
        // exactly as found, and §5.1's own check rejects them downstream.
        // ★ The original instruction for this task said to treat `$B$8` like `B8`; that
        // instruction was the owner's and it was wrong.
        string actual = StructuredReferenceConverter.CollapseToStructuredRef(
            "B8+$B$8+B$8+$B8", TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal("[@攻撃力]+$B$8+B$8+[@攻撃力]", actual);
    }

    [Fact]
    public void DoesNotCollapseReferencesOutsideTheTable()
    {
        // Z1 is outside Table1's column range (B..D); must be left untouched.
        string actual = StructuredReferenceConverter.CollapseToStructuredRef(
            "B8+Z1", TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal("[@攻撃力]+Z1", actual);
    }

    [Fact]
    public void DoesNotCollapseSingleCellInADifferentRow()
    {
        // B9 is a table column but not the target row (8); a plain same-column-different-row
        // reference is not a this-row structured reference and must be left as A1.
        string actual = StructuredReferenceConverter.CollapseToStructuredRef(
            "B8+B9", TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal("[@攻撃力]+B9", actual);
    }

    [Fact]
    public void DoesNotCollapseInsideStringLiterals()
    {
        string formula = "IF(B8>10,\"B8 looks like a ref\",C8)";
        string actual = StructuredReferenceConverter.CollapseToStructuredRef(formula, TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal("IF([@攻撃力]>10,\"B8 looks like a ref\",[@係数])", actual);
    }
}
