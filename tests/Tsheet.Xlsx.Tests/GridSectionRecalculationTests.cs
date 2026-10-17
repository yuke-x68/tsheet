using System.Text;
using Tsheet.Core;
using static Tsheet.Xlsx.Tests.Fixtures;
using static Tsheet.Xlsx.Tests.XlsxXmlInspector;

namespace Tsheet.Xlsx.Tests;

/// <summary>
/// task019 (R15, D21): a grid section's sheet must never enter ClosedXML's recalculation at all
/// (C7 §7.2 -- "取り込み器は格子節を読まない"), not merely never be read back into text. Before
/// this fix, <c>XlsxReader.ReadBack</c> handed the whole workbook -- grid sheets included -- to
/// <c>XLWorkbook.RecalculateAllFormulas()</c>, which builds a whole-book dependency graph that
/// parses every sheet's formulas up front; a grid sheet commonly carries a structured reference
/// into a real Excel Table that only ever existed in whatever spreadsheet the file was originally
/// imported from (tsheet's own generated xlsx never creates that ListObject, D15), so the
/// reference is a permanently unresolvable name -- and once a real spreadsheet program re-saves
/// the file and happens to lowercase the ASCII inside a token like <c>[#This Row]</c> (measured:
/// LibreOffice does this), ClosedXML's formula parser throws even on a completely unedited round
/// trip. The fixtures below reproduce that shape by editing the raw xlsx XML directly (zip/XML
/// surgery, not ClosedXML's own API -- the owner's own note in handoff/019-to-design.md: writing a
/// deliberately broken formula through ClosedXML's API can itself throw before the file is even
/// saved).
/// </summary>
public sealed class GridSectionRecalculationTests
{
    /// <summary>Mirrors the exact shape from handoff/019-to-design.md's D21 background: a
    /// structured reference into a table that does not exist as a real Excel Table in this
    /// workbook, with its <c>[#This Row]</c> token lowercased the way LibreOffice's re-save does
    /// it -- confirmed (spikes/task019-eval) to make ClosedXML's own formula parser throw
    /// <c>ExpressionParseException</c> ("Unable to determine token for ... at index ...").</summary>
    private const string LibreOfficeStyleBrokenFormula = "テーブル3[[#this row],[前タグid]]";

    private static (TsheetReadResult Original, byte[] XlsxBytes) GenerateFixtureWithBrokenGridFormula()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemyForXlsxRoundTrip);
        Assert.True(original.Ok, string.Join("; ", original.Errors.Select(e => e.Message)));
        byte[] xlsxBytes = XlsxGenerator.Generate(original);

        // Confirm the cell actually has a formula to break, so a false pass (nothing was really
        // corrupted) can't hide as a true one.
        Assert.Equal("A1+B1", CellFormulaText(FindCell(WorksheetXmlBySheetName(xlsxBytes, "計算メモ"), "C1")));

        byte[] corrupted = WithFormulaTextReplaced(xlsxBytes, "計算メモ", "C1", LibreOfficeStyleBrokenFormula);
        return (original, corrupted);
    }

    /// <summary>A1: a grid section's sheet is dropped from the in-memory workbook before
    /// recalculation, so an unparseable formula there (this fixture's C1) can no longer make
    /// <c>ReadBack</c> throw at all -- the whole book is otherwise unedited.</summary>
    [Fact]
    public void Absorb_GridFormulaRewrittenByAnotherEditor_StillAbsorbs()
    {
        (TsheetReadResult original, byte[] corrupted) = GenerateFixtureWithBrokenGridFormula();

        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, corrupted);

        Assert.True(roundTripped.Ok, string.Join("; ", roundTripped.Errors.Select(e => e.ToString())));
    }

    /// <summary>A2: the grid section's text is the *original* document's own text, 1 byte
    /// unmoved (C7 §7.2/§10) -- even though the xlsx's grid formula was corrupted, the corrupted
    /// text never entered the read-back result at all (grid sections are never read from the
    /// xlsx), so the whole document comes back byte-identical to the original.</summary>
    [Fact]
    public void Absorb_GridSectionStaysByteIdentical_WhenTheXlsxGridFormulasWereRewritten()
    {
        (TsheetReadResult original, byte[] corrupted) = GenerateFixtureWithBrokenGridFormula();

        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, corrupted);

        Assert.True(roundTripped.Ok, string.Join("; ", roundTripped.Errors.Select(e => e.ToString())));
        Assert.Equal(Encoding.UTF8.GetBytes(EnemyForXlsxRoundTrip), roundTripped.WriteBytes());
    }

    /// <summary>A1: a grid section named in the front matter that no longer has a corresponding
    /// sheet in the xlsx (a person deleted the sheet tab directly) must not make absorb throw
    /// either.</summary>
    [Fact]
    public void Absorb_GridSheetDeletedFromXlsx_StillAbsorbs()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemyForXlsxRoundTrip);
        Assert.True(original.Ok, string.Join("; ", original.Errors.Select(e => e.Message)));
        byte[] xlsxBytes = XlsxGenerator.Generate(original);

        byte[] withoutGridSheet;
        using (var workbook = new ClosedXML.Excel.XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            workbook.Worksheet("計算メモ").Delete();
            using var ms = new MemoryStream();
            workbook.SaveAs(ms, new ClosedXML.Excel.SaveOptions { EvaluateFormulasBeforeSaving = true });
            withoutGridSheet = ms.ToArray();
        }

        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, withoutGridSheet);

        Assert.True(roundTripped.Ok, string.Join("; ", roundTripped.Errors.Select(e => e.ToString())));
        // ★ The grid section's text is still preserved from `original` -- its absence from the
        // xlsx does not make it disappear from the text (nothing reads it from the xlsx anyway).
        Assert.Contains("sheet: 計算メモ", roundTripped.Write(), StringComparison.Ordinal);
    }
}
