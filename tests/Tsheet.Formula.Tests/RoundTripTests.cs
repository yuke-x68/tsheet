using System.Collections.Generic;
using Xunit;

namespace Tsheet.Formula.Tests;

/// <summary>
/// Round-trip: expand(original) -> A1, then collapse(A1) -> must reproduce the original
/// formula text byte-for-byte, including whitespace. This is the property that matters most
/// (requirement A3.12): if a single space moves during the round trip, the text side is no
/// longer the source of truth.
/// </summary>
public class RoundTripTests
{
    public static IEnumerable<object[]> RepresentativeFormulas()
    {
        // Table1: B=攻撃力, C=係数, D=出力; data rows 5..20; target row 8.
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "[@攻撃力]" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "[@係数]" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "[@出力]" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "[@攻撃力]*[@係数]" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "[@攻撃力] * [@係数] / 60" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "  [@攻撃力]  +  [@係数]  " };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "IF([@攻撃力]>10, [@係数], 0)" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "IF([@攻撃力]>10,\"[@注記]\",[@係数])" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "ROUND([@攻撃力]/[@係数],2)" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "SUM(Table1[攻撃力])" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "SUM(Table1[係数])" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "SUM(Table1[攻撃力])+SUM(Table1[係数])" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "SUM(Table1[攻撃力]) / COUNT(Table1[係数])" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "[@攻撃力]&\"pt\"" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "CONCAT([@攻撃力],\"-\",[@係数])" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "IFERROR([@攻撃力]/[@係数],0)" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "[@攻撃力]*2+[@係数]*3-[@出力]" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "MAX([@攻撃力],[@係数],[@出力])" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "AVERAGE(Table1[攻撃力])" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "TEXT([@攻撃力],\"0.00\")" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "[@攻撃力] = [@係数]" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "IF([@攻撃力]=[@係数],\"eq\",\"ne\")" };
        yield return new object[] { TestTables.Table1, TestTables.Table1TargetRow, "([@攻撃力]+[@係数])*([@出力]-1)" };

        // Table2: A="Column Name", B="Rate,X", C="PlainCol"; data rows 2..6; target row 3.
        yield return new object[] { TestTables.Table2, TestTables.Table2TargetRow, "[@[Column Name]]" };
        yield return new object[] { TestTables.Table2, TestTables.Table2TargetRow, "[@[Column Name]] & [@[Rate,X]]" };
        yield return new object[] { TestTables.Table2, TestTables.Table2TargetRow, "Table2[[Column Name]]" };
        yield return new object[] { TestTables.Table2, TestTables.Table2TargetRow, "SUM(Table2[[Rate,X]])" };
        yield return new object[] { TestTables.Table2, TestTables.Table2TargetRow, "[@PlainCol]" };
        yield return new object[] { TestTables.Table2, TestTables.Table2TargetRow, "[@[Rate,X]]*2" };
        yield return new object[] { TestTables.Table2, TestTables.Table2TargetRow, "IF([@PlainCol]=\"x\",[@[Column Name]],[@[Rate,X]])" };
    }

    [Theory]
    [MemberData(nameof(RepresentativeFormulas))]
    public void ExpandThenCollapseReproducesOriginalByteForByte(TableContext table, int targetRow, string original)
    {
        string a1 = StructuredReferenceConverter.ExpandToA1(original, table, targetRow);
        string roundTripped = StructuredReferenceConverter.CollapseToStructuredRef(a1, table, targetRow);

        Assert.Equal(original, roundTripped);
    }

    [Fact]
    public void RepresentativeFormulaCountIsAtLeastTwenty()
    {
        Assert.True(new List<object[]>(RepresentativeFormulas()).Count >= 20);
    }
}
