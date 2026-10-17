using System.Xml.Linq;
using ClosedXML.Excel;
using Tsheet.Core;
using static Tsheet.Xlsx.Tests.Fixtures;
using static Tsheet.Xlsx.Tests.XlsxXmlInspector;

namespace Tsheet.Xlsx.Tests;

/// <summary>
/// task005b1 completion criteria, each pinned to a bullet in handoff/005b1-to-design.md:
/// A1-only formulas, cached values present, no calcPr, fixed(n)/enum/date become xlsx display
/// concerns, no visual formatting is written, grid sections are emitted, and Japanese names
/// round through untouched. Generation only -- nothing here reads xlsx back into C7 text
/// (that is task005b2); see handoff/005b1-from-design.md for the scope note on the one
/// "negative" test (it demonstrates the tolerance check has teeth, since there is no importer
/// in this task's scope to point a "fails to import" test at).
/// </summary>
public sealed class GenerationTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("tsheet-xlsx-tests-").FullName;

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private static byte[] GenerateEnemyFixture()
    {
        TsheetReadResult doc = TsheetReadResult.ReadText(EnemyWithExceptionAndGrid);
        Assert.True(doc.Ok, string.Join("; ", doc.Errors.Select(e => e.Message)));
        return XlsxGenerator.Generate(doc);
    }

    [Fact]
    public void GeneratedFile_CanBeWrittenToATempDirectory_AndReopenedByClosedXml()
    {
        TsheetReadResult doc = TsheetReadResult.ReadText(EnemyWithExceptionAndGrid);
        string path = Path.Combine(_tempDir, "toy.xlsx");

        XlsxGenerator.GenerateToFile(doc, path);

        Assert.True(File.Exists(path));
        using var wb = new XLWorkbook(path);
        Assert.Contains("敵", wb.Worksheets.Select(w => w.Name));
    }

    [Fact]
    public void FormulaCells_AreWrittenAsA1_NotStructuredReferences()
    {
        byte[] bytes = GenerateEnemyFixture();
        XDocument sheetXml = WorksheetXmlBySheetName(bytes, "敵");

        // DPS is column F (id, 攻撃力, 係数, 種別, 発売日, DPS); goblin is row 2, boss is row 3.
        string? goblinFormula = CellFormulaText(FindCell(sheetXml, "F2"));
        string? bossFormula = CellFormulaText(FindCell(sheetXml, "F3"));

        Assert.Equal("B2 * C2 / 60", goblinFormula);
        Assert.Equal("B3 * C3 / 30", bossFormula); // C7 §7.1 exception override applied for boss
        Assert.DoesNotContain("[@", goblinFormula);
        Assert.DoesNotContain("[@", bossFormula);
    }

    [Fact]
    public void FormulaCells_HaveCachedValues()
    {
        byte[] bytes = GenerateEnemyFixture();
        XDocument sheetXml = WorksheetXmlBySheetName(bytes, "敵");

        string? goblinCached = CellCachedValueText(FindCell(sheetXml, "F2"));
        string? bossCached = CellCachedValueText(FindCell(sheetXml, "F3"));

        Assert.NotNull(goblinCached);
        Assert.NotNull(bossCached);
        Assert.True(RelativelyClose(double.Parse(goblinCached!), 100.0 * 1.50 / 60.0));
        Assert.True(RelativelyClose(double.Parse(bossCached!), 500.0 * 2.00 / 30.0));
    }

    [Fact]
    public void GeneratedWorkbook_HasNoCalcPr()
    {
        byte[] bytes = GenerateEnemyFixture();

        // ★ Opened and read for real -- not assumed. C7 §1/D4: opening the file must not mark it
        // dirty via a recalculation flag.
        string workbookXml = WorkbookXml(bytes);

        Assert.DoesNotContain("<calcPr", workbookXml);
    }

    [Fact]
    public void FixedColumn_HasDeclaredDecimalNumberFormat()
    {
        byte[] bytes = GenerateEnemyFixture();
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        IXLWorksheet ws = wb.Worksheet("敵");

        Assert.Equal("0.00", ws.Cell("C2").Style.NumberFormat.Format); // 係数 (plain fixed(2) data)
        Assert.Equal("0.00", ws.Cell("F2").Style.NumberFormat.Format); // DPS (formula, fixed(2))
    }

    [Fact]
    public void EnumColumn_HasDropdownDataValidation()
    {
        byte[] bytes = GenerateEnemyFixture();
        XDocument sheetXml = WorksheetXmlBySheetName(bytes, "敵");

        List<XElement> validations = sheetXml.Descendants(Main + "dataValidation").ToList();
        Assert.NotEmpty(validations);

        // ★ 以前は Contains で見ていて、引用符の無い(Excel が削除する)形でも通っていた。
        // Excel の決まりでは、選択肢を直に並べる formula1 は引用符で囲んだ文字列。
        XElement dv = Assert.Single(validations, e => (string?)e.Attribute("type") == "list"
            && e.Descendants(Main + "formula1").Any(f => f.Value == "\"normal,boss\""));
        // ClosedXML merges the two rows' identical per-cell validations into one range.
        Assert.Equal("D2:D3", (string?)dv.Attribute("sqref"));
    }

    [Fact]
    public void DateColumn_HasIso8601DisplayFormatAndCorrectDate()
    {
        byte[] bytes = GenerateEnemyFixture();
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        IXLWorksheet ws = wb.Worksheet("敵");

        IXLCell cell = ws.Cell("E2"); // 発売日, goblin row
        Assert.Equal("yyyy-mm-dd", cell.Style.DateFormat.Format);
        Assert.Equal(new DateTime(2024, 1, 15), cell.GetDateTime());
    }

    [Fact]
    public void NoVisualFormattingIsWritten_NoConditionalFormattingNoRealExcelTable()
    {
        byte[] bytes = GenerateEnemyFixture();
        XDocument sheetXml = WorksheetXmlBySheetName(bytes, "敵");

        Assert.Empty(sheetXml.Descendants(Main + "conditionalFormatting"));
        // ClosedXML's worksheet template always emits an empty <tableParts count="0"/>
        // placeholder; what matters is that it lists no actual <tablePart> (no ListObject was
        // ever attached to this sheet).
        Assert.Empty(sheetXml.Descendants(Main + "tablePart"));
        // No real Excel Table (ListObject) was ever created -- CreateTable's default banded
        // style is exactly the kind of look C7 §1 forbids.
        using var ms = new MemoryStream(bytes);
        using var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read);
        Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("xl/tables/", StringComparison.Ordinal));
    }

    [Fact]
    public void GridSection_IsWrittenToItsOwnSheet_WithValuesAndFormula()
    {
        byte[] bytes = GenerateEnemyFixture();
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        Assert.Contains("calc_scratch", wb.Worksheets.Select(w => w.Name));
        IXLWorksheet ws = wb.Worksheet("calc_scratch");

        Assert.Equal(100.0, ws.Cell("A1").Value.GetNumber());
        Assert.Equal(200.0, ws.Cell("B1").Value.GetNumber());
        Assert.Equal("A1+B1", ws.Cell("C1").FormulaA1);
        Assert.Equal(300.0, ws.Cell("C1").Value.GetNumber());

        // And the cached value made it into the actual bytes, not just ClosedXML's live re-eval.
        XDocument sheetXml = WorksheetXmlBySheetName(bytes, "calc_scratch");
        Assert.Equal("300", CellCachedValueText(FindCell(sheetXml, "C1")));
    }

    [Fact]
    public void JapaneseSheetAndColumnNames_AreUsedVerbatim()
    {
        byte[] bytes = GenerateEnemyFixture();
        using var wb = new XLWorkbook(new MemoryStream(bytes));

        Assert.Contains("敵", wb.Worksheets.Select(w => w.Name));
        IXLWorksheet ws = wb.Worksheet("敵");
        Assert.Equal("id", ws.Cell("A1").GetString());
        Assert.Equal("攻撃力", ws.Cell("B1").GetString());
        Assert.Equal("係数", ws.Cell("C1").GetString());
        Assert.Equal("種別", ws.Cell("D1").GetString());
        Assert.Equal("発売日", ws.Cell("E1").GetString());
    }

    [Fact]
    public void MissingValue_IsWrittenAsATrulyBlankCell()
    {
        TsheetReadResult doc = TsheetReadResult.ReadText(F(
            "---",
            "c7: \"1.1\"",
            "sheet: missing_demo",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  n: { type: int }",
            "---",
            "id\tn",
            "r1\t\\N"));
        Assert.True(doc.Ok, string.Join("; ", doc.Errors.Select(e => e.Message)));

        byte[] bytes = XlsxGenerator.Generate(doc);
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        IXLWorksheet ws = wb.Worksheet("missing_demo");

        Assert.True(ws.Cell("B2").IsEmpty());
    }

    [Fact]
    public void DocumentWithReadErrors_CannotBeGenerated()
    {
        TsheetReadResult doc = TsheetReadResult.ReadText(InvalidDocument);
        Assert.False(doc.Ok);

        Assert.Throws<ArgumentException>(() => XlsxGenerator.Generate(doc));
    }

    /// <summary>
    /// C7 §5.4's cross-check (自前の評価器で計算し、Excel が残した値と突き合わせる) belongs to
    /// task005b2 (read-back), which this task deliberately does not build. What generation *can*
    /// demonstrate here is that the relative-tolerance comparison this suite already relies on
    /// (see <see cref="FormulaCells_HaveCachedValues"/>) actually has teeth: corrupt the cached
    /// value that ClosedXML wrote, byte-for-byte, and show the same check now reports a
    /// mismatch. This is the negative half of that one check, not a substitute for task005b2's
    /// "import fails" test -- see handoff/005b1-from-design.md for why this line is drawn here.
    /// </summary>
    [Fact]
    public void CorruptedCachedValue_FailsTheRelativeToleranceCheck()
    {
        byte[] bytes = GenerateEnemyFixture();
        double expected = 100.0 * 1.50 / 60.0; // goblin's DPS, cell F2

        // The un-corrupted file passes the check (the net isn't just always-false).
        XDocument originalSheetXml = WorksheetXmlBySheetName(bytes, "敵");
        string? originalCached = CellCachedValueText(FindCell(originalSheetXml, "F2"));
        Assert.Equal("2.5", originalCached);
        Assert.True(RelativelyClose(double.Parse(originalCached!), expected));

        string sheetPath = WorksheetXmlPathBySheetName(bytes, "敵");
        byte[] corrupted = WithEntryTextReplaced(bytes, sheetPath, xml =>
        {
            XDocument doc = XDocument.Parse(xml);
            XElement valueEl = FindCell(doc, "F2").Element(Main + "v")!;
            Assert.Equal("2.5", valueEl.Value);
            valueEl.Value = "999"; // deliberately wrong -- not what B2 * C2 / 60 evaluates to
            return "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>"
                + doc.Root!.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
        });

        XDocument corruptedSheetXml = WorksheetXmlBySheetName(corrupted, "敵");
        string? corruptedCached = CellCachedValueText(FindCell(corruptedSheetXml, "F2"));

        Assert.Equal("999", corruptedCached);
        Assert.False(RelativelyClose(double.Parse(corruptedCached!), expected));
    }

    /// <summary>C7 §5.4: relative tolerance, not bit-for-bit equality (D7 -- ClosedXML's own
    /// evaluator returns things like 4.140000000000001).</summary>
    private static bool RelativelyClose(double actual, double expected, double relativeTolerance = 1e-9)
    {
        if (expected == 0)
        {
            return Math.Abs(actual) < relativeTolerance;
        }
        return Math.Abs((actual - expected) / expected) < relativeTolerance;
    }

    // ---- task016 C: D15's derived-only view (C1-C4) -----------------------------------------

    [Fact]
    public void Generate_TableSection_HasFrozenBoldHeaderFilterAndTintedFormulaColumns()
    {
        byte[] bytes = GenerateEnemyFixture();
        XDocument sheetXml = WorksheetXmlBySheetName(bytes, "敵");

        // C1: the header row is frozen (ySplit=1 in the sheet's <pane>).
        Assert.Contains(sheetXml.Descendants(Main + "pane"), p => (string?)p.Attribute("ySplit") == "1");

        // C3: the autofilter spans the header plus both data rows, across every declared column
        // (id, 攻撃力, 係数, 種別, 発売日, DPS = A:F; goblin/boss = rows 2-3).
        XElement? autoFilter = sheetXml.Descendants(Main + "autoFilter").SingleOrDefault();
        Assert.NotNull(autoFilter);
        Assert.Equal("A1:F3", (string?)autoFilter!.Attribute("ref"));

        using var wb = new XLWorkbook(new MemoryStream(bytes));
        IXLWorksheet ws = wb.Worksheet("敵");

        // C1: every header cell is bold; a data cell is not.
        for (int c = 1; c <= 6; c++)
        {
            Assert.True(ws.Cell(1, c).Style.Font.Bold, $"header cell column {c} should be bold.");
        }
        Assert.False(ws.Cell("A2").Style.Font.Bold);

        // C4: the formula column's (DPS, column F) data cells are tinted, distinguishing them
        // from an ordinary input column (攻撃力, column B), which carries no fill of its own.
        XLColor untinted = ws.Cell("B2").Style.Fill.BackgroundColor;
        Assert.NotEqual(untinted, ws.Cell("F2").Style.Fill.BackgroundColor);
        Assert.NotEqual(untinted, ws.Cell("F3").Style.Fill.BackgroundColor);
        Assert.Equal(ws.Cell("F2").Style.Fill.BackgroundColor, ws.Cell("F3").Style.Fill.BackgroundColor);

        // C2: column widths were actually auto-fit to content, not left at one uniform default
        // across every column.
        var widths = new HashSet<double>();
        for (int c = 1; c <= 6; c++)
        {
            widths.Add(Math.Round(ws.Column(c).Width, 2));
        }
        Assert.True(widths.Count > 1, "expected column widths to vary with content, got: " + string.Join(",", widths));
    }

    [Fact]
    public void Generate_GridSection_HasNoHeaderSemantics()
    {
        byte[] bytes = GenerateEnemyFixture();
        XDocument gridXml = WorksheetXmlBySheetName(bytes, "calc_scratch");

        // C5: a grid section gets none of the header decorations -- no frozen pane, no autofilter.
        Assert.Empty(gridXml.Descendants(Main + "pane"));
        Assert.Empty(gridXml.Descendants(Main + "autoFilter"));

        using var wb = new XLWorkbook(new MemoryStream(bytes));
        IXLWorksheet ws = wb.Worksheet("calc_scratch");

        // C5: no cell is bolded and no fill tint is applied anywhere on a grid sheet -- a grid
        // has no header row and no formula-vs-input column distinction to draw.
        Assert.False(ws.Cell("A1").Style.Font.Bold);
        Assert.False(ws.Cell("C1").Style.Font.Bold); // C1 carries the grid's own "=A1+B1" formula
        Assert.Equal(ws.Cell("A1").Style.Fill.BackgroundColor, ws.Cell("C1").Style.Fill.BackgroundColor);

        // C5 explicitly allows column-width adjustment for a grid section too.
        Assert.True(ws.Column(1).Width > 0);
    }
}
