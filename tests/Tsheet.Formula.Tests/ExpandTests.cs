using Xunit;

namespace Tsheet.Formula.Tests;

public class ExpandTests
{
    [Theory]
    [InlineData("[@攻撃力]", "B8")]
    [InlineData("[@係数]", "C8")]
    [InlineData("[@出力]", "D8")]
    [InlineData("[@攻撃力]*[@係数]", "B8*C8")]
    [InlineData("[@攻撃力] * [@係数] / 60", "B8 * C8 / 60")]
    public void ExpandsThisRowReferences(string formula, string expectedA1)
    {
        string actual = StructuredReferenceConverter.ExpandToA1(formula, TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal(expectedA1, actual);
    }

    [Theory]
    [InlineData("Table1[攻撃力]", "B5:B20")]
    [InlineData("Table1[係数]", "C5:C20")]
    [InlineData("SUM(Table1[攻撃力])", "SUM(B5:B20)")]
    [InlineData("SUM(Table1[攻撃力])+SUM(Table1[係数])", "SUM(B5:B20)+SUM(C5:C20)")]
    public void ExpandsWholeColumnReferences(string formula, string expectedA1)
    {
        string actual = StructuredReferenceConverter.ExpandToA1(formula, TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal(expectedA1, actual);
    }

    [Fact]
    public void ExpandsBracketedColumnNames_ThisRow()
    {
        string actual = StructuredReferenceConverter.ExpandToA1(
            "[@[Column Name]] & [@[Rate,X]] & [@PlainCol]", TestTables.Table2, TestTables.Table2TargetRow);
        Assert.Equal("A3 & B3 & C3", actual);
    }

    [Fact]
    public void ExpandsBracketedColumnNames_WholeColumn()
    {
        string actual = StructuredReferenceConverter.ExpandToA1(
            "SUM(Table2[[Rate,X]])", TestTables.Table2, TestTables.Table2TargetRow);
        Assert.Equal("SUM(B2:B6)", actual);
    }

    [Fact]
    public void LeavesNonStructuredTextUntouched()
    {
        string formula = "IF([@攻撃力]>10, [@係数], 0) + 1";
        string actual = StructuredReferenceConverter.ExpandToA1(formula, TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal("IF(B8>10, C8, 0) + 1", actual);
    }

    [Fact]
    public void UnknownColumnNameThrows()
    {
        var ex = Assert.Throws<UnknownColumnException>(() =>
            StructuredReferenceConverter.ExpandToA1("[@NoSuchColumn]", TestTables.Table1, TestTables.Table1TargetRow));
        Assert.Equal("Table1", ex.TableName);
        Assert.Equal("NoSuchColumn", ex.ColumnName);
    }

    [Fact]
    public void UnknownColumnNameInsideLargerFormulaThrows()
    {
        Assert.Throws<UnknownColumnException>(() =>
            StructuredReferenceConverter.ExpandToA1("[@攻撃力] + [@NoSuchColumn]", TestTables.Table1, TestTables.Table1TargetRow));
    }

    [Fact]
    public void DoesNotConvertStructuredRefLookingTextInsideStringLiteral()
    {
        string formula = "IF([@攻撃力]>10,\"[@注記]\",[@係数])";
        // 注記 is not a column of Table1: if the converter mistakenly parsed inside the string
        // literal, this would throw UnknownColumnException instead of succeeding.
        string actual = StructuredReferenceConverter.ExpandToA1(formula, TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal("IF(B8>10,\"[@注記]\",C8)", actual);
    }

    [Fact]
    public void PureStringLiteralIsUntouched()
    {
        string formula = "\"[@攻撃力]\"";
        string actual = StructuredReferenceConverter.ExpandToA1(formula, TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal(formula, actual);
    }

    [Fact]
    public void PreservesEscapedQuotesInsideStringLiterals()
    {
        string formula = "IF([@攻撃力]>10,\"say \"\"hi\"\" [@攻撃力]\",0)";
        string actual = StructuredReferenceConverter.ExpandToA1(formula, TestTables.Table1, TestTables.Table1TargetRow);
        Assert.Equal("IF(B8>10,\"say \"\"hi\"\" [@攻撃力]\",0)", actual);
    }

    [Fact]
    public void TargetRowOutsideDataRangeThrows()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StructuredReferenceConverter.ExpandToA1("[@攻撃力]", TestTables.Table1, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StructuredReferenceConverter.ExpandToA1("[@攻撃力]", TestTables.Table1, 21));
    }
}
