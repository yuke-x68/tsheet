using ClosedXML.Excel;
using Xunit;

namespace Tsheet.Formula.Tests;

/// <summary>
/// Exercises the claims backing this unit against a real ClosedXML workbook (not the text
/// converter): that structured references don't evaluate, that A1 does, and that the
/// baseline allow-listed functions genuinely evaluate under ClosedXML 0.105.1. This is the
/// same measurement methodology as docs/research/closedxml-function-inventory.md, kept as a
/// live test so a ClosedXML upgrade that changes this behavior fails loudly here.
/// </summary>
public class ClosedXmlEvaluationTests
{
    [Fact]
    public void StructuredReferenceDoesNotEvaluate_ButA1Does()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("S");
        ws.Cell("A1").Value = "攻撃力";
        ws.Cell("B1").Value = "係数";
        ws.Cell("A2").Value = 10;
        ws.Cell("B2").Value = 2;
        ws.Range("A1:B2").CreateTable("Table1");

        var structuredCell = ws.Cell("C2");
        structuredCell.FormulaA1 = "=[@攻撃力]*[@係数]";
        Assert.True(structuredCell.Value.IsError);

        var a1Cell = ws.Cell("D2");
        a1Cell.FormulaA1 = "=A2*B2";
        Assert.False(a1Cell.Value.IsError);
        Assert.Equal(20, a1Cell.Value.GetNumber());
    }

    [Fact]
    public void WholeColumnAggregateFormEvaluates()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("S");
        ws.Cell("A1").Value = "攻撃力";
        ws.Cell("A2").Value = 10;
        ws.Cell("A3").Value = 20;
        ws.Range("A1:A3").CreateTable("Table1");

        var cell = ws.Cell("B1");
        cell.FormulaA1 = "=SUM(Table1[攻撃力])";
        Assert.False(cell.Value.IsError);
        Assert.Equal(30, cell.Value.GetNumber());
    }

    [Theory]
    [InlineData("SUM(A1:A3)", 60.0)]
    [InlineData("ROUND(3.14159,2)", 3.14)]
    [InlineData("IF(A1>5,1,0)", 1.0)]
    public void AllowListedFunctionsEvaluateUnderClosedXml(string formula, double expected)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("S");
        ws.Cell("A1").Value = 10;
        ws.Cell("A2").Value = 20;
        ws.Cell("A3").Value = 30;

        var cell = ws.Cell("Z1");
        cell.FormulaA1 = "=" + formula;

        Assert.False(cell.Value.IsError);
        Assert.Equal(expected, cell.Value.GetNumber(), precision: 6);
    }
}
