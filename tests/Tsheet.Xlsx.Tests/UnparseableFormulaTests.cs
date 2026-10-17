using Tsheet.Core;
using static Tsheet.Xlsx.Tests.Fixtures;
using static Tsheet.Xlsx.Tests.XlsxXmlInspector;

namespace Tsheet.Xlsx.Tests;

/// <summary>
/// task019 B1: a formula ClosedXML's own parser cannot tokenize at all -- something no
/// legitimate tsheet-generated xlsx would ever contain, but a person can leave behind editing the
/// xlsx directly -- must not escape <see cref="XlsxReader.ReadBack"/> as a raw, unlocated
/// exception (C7 §5.4). This is the *table*-section counterpart to R15/D21's grid-section fix
/// (<see cref="GridSectionRecalculationTests"/>): A1 there stops a grid sheet's formula from ever
/// reaching recalculation, but a table sheet's formula cell always has to (C7 §5.4's whole
/// cross-check depends on it), so the same failure mode needs its own handling -- turning the
/// exception into a located <see cref="TsheetError"/> instead.
/// </summary>
public sealed class UnparseableFormulaTests
{
    /// <summary>Same broken-formula text as <see cref="GridSectionRecalculationTests"/>'s grid
    /// fixture (confirmed via spikes/task019-eval to make ClosedXML's parser throw
    /// <c>ExpressionParseException</c>), written into boss's DPS cell (G3) -- a *table*-sheet
    /// formula cell this time, via the same raw zip/XML surgery the owner's own handoff
    /// documents (writing this through ClosedXML's own API can throw before the file is even
    /// saved).</summary>
    [Fact]
    public void Absorb_UnparseableFormulaInTableSection_ReportsLocatedError_NotAnException()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemyForXlsxRoundTrip);
        Assert.True(original.Ok, string.Join("; ", original.Errors.Select(e => e.Message)));
        byte[] xlsxBytes = XlsxGenerator.Generate(original);

        // boss's DPS cell (row 3, column G) -- confirm it actually has a formula to break first.
        Assert.NotNull(CellFormulaText(FindCell(WorksheetXmlBySheetName(xlsxBytes, "敵"), "G3")));

        byte[] corrupted = WithFormulaTextReplaced(xlsxBytes, "敵", "G3", "テーブル3[[#this row],[前タグid]]");

        // ★★ The whole point: this must return a failed TsheetReadResult, not throw.
        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, corrupted);

        Assert.False(roundTripped.Ok);
        Assert.Contains(roundTripped.Errors, e =>
            e.Kind == TsheetErrorKind.Formula
            && e.Sheet == "敵"
            && e.Message.Contains("G3", StringComparison.Ordinal));
    }
}
