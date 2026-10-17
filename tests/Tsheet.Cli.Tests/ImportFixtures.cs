using System.IO.Compression;
using ClosedXML.Excel;

namespace Tsheet.Cli.Tests;

/// <summary>
/// Builds xlsx workbooks directly with ClosedXML for task009's <c>import</c> command tests --
/// deliberately never through <c>Tsheet.Xlsx.XlsxGenerator</c>, since the whole point of these
/// fixtures is to exercise <c>import</c> against a file tsheet did not produce (task009's
/// completion criteria: "入力の xlsx は ClosedXML で直に組み立てること"). Every workbook is saved
/// with <see cref="SaveOptions.EvaluateFormulasBeforeSaving"/> so formula cells carry a real cached
/// value, the same way a real Excel-authored file always would.
/// </summary>
internal static class ImportFixtures
{
    public static byte[] Save(XLWorkbook wb)
    {
        using var ms = new MemoryStream();
        wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        return ms.ToArray();
    }

    /// <summary>A plain, tidy table: unique <c>id</c> (str), <c>数量</c> (int), <c>単価</c>
    /// (fixed(2): 120.5 and 80.25 need 1 and 2 fractional digits respectively, so the column-wide
    /// max is 2), <c>発売日</c> (date). No formulas, no data validation, no formatting -- used both
    /// for the plain type-inference/round-trip tests and for the "nothing was dropped" test, since
    /// it genuinely carries nothing C7 cannot represent.</summary>
    public static byte[] PlainTypedTable()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("商品");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "数量";
        ws.Cell(1, 3).Value = "単価";
        ws.Cell(1, 4).Value = "発売日";

        ws.Cell(2, 1).Value = "apple"; ws.Cell(2, 2).Value = 10; ws.Cell(2, 3).Value = 120.5; ws.Cell(2, 4).Value = DateTime.Parse("2024-01-15");
        ws.Cell(3, 1).Value = "banana"; ws.Cell(3, 2).Value = 5; ws.Cell(3, 3).Value = 80.25; ws.Cell(3, 4).Value = DateTime.Parse("2024-03-01");

        return Save(wb);
    }

    /// <summary>A column (<c>種別</c>) with only two distinct string values repeated across three
    /// rows, and no data-validation rule attached -- task009 A2's evidence that few distinct
    /// observed values must never be inferred as <c>enum</c>.</summary>
    public static byte[] FewDistinctValuesNoValidation()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("敵");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "種別";

        ws.Cell(2, 1).Value = "goblin"; ws.Cell(2, 2).Value = "normal";
        ws.Cell(3, 1).Value = "orc"; ws.Cell(3, 2).Value = "normal";
        ws.Cell(4, 1).Value = "dragon"; ws.Cell(4, 2).Value = "boss";

        return Save(wb);
    }

    /// <summary>Same shape as <see cref="FewDistinctValuesNoValidation"/>, but <c>種別</c> carries
    /// a real xlsx data-validation list covering every value that appears -- task009 A3's
    /// exception: a source file's own declared input rule may become <c>enum(...)</c>.</summary>
    public static byte[] DataValidationListBecomesEnum()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("敵");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "種別";

        ws.Cell(2, 1).Value = "goblin"; ws.Cell(2, 2).Value = "normal";
        ws.Cell(3, 1).Value = "orc"; ws.Cell(3, 2).Value = "normal";
        ws.Cell(4, 1).Value = "dragon"; ws.Cell(4, 2).Value = "boss";

        ws.Range("B2:B4").CreateDataValidation().List("normal,boss", inCellDropdown: true);

        return Save(wb);
    }

    /// <summary>A formula column (<c>小計</c>) whose every row is the same row-relative shape
    /// (<c>数量 * 単価</c>) -- task009 A4's "列全体が同形" case, expected to fold into a single
    /// column formula with no exceptions section.</summary>
    public static byte[] UniformFormulaColumn()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("注文");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "数量";
        ws.Cell(1, 3).Value = "単価";
        ws.Cell(1, 4).Value = "小計";

        ws.Cell(2, 1).Value = "a1"; ws.Cell(2, 2).Value = 3; ws.Cell(2, 3).Value = 100.0; ws.Cell(2, 4).FormulaA1 = "B2*C2";
        ws.Cell(3, 1).Value = "a2"; ws.Cell(3, 2).Value = 5; ws.Cell(3, 3).Value = 250.0; ws.Cell(3, 4).FormulaA1 = "B3*C3";
        ws.Cell(4, 1).Value = "a3"; ws.Cell(4, 2).Value = 2; ws.Cell(4, 3).Value = 40.0; ws.Cell(4, 4).FormulaA1 = "B4*C4";

        return Save(wb);
    }

    /// <summary>Same shape as <see cref="UniformFormulaColumn"/>, but row <c>a2</c>'s formula
    /// doubles the result -- task009 A4's "1セルだけ違う" case, expected to fold the majority shape
    /// into the column formula and push the one differing row into an exceptions section (C7
    /// §7.1).</summary>
    public static byte[] OneDifferingFormulaCell()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("注文");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "数量";
        ws.Cell(1, 3).Value = "単価";
        ws.Cell(1, 4).Value = "小計";

        ws.Cell(2, 1).Value = "a1"; ws.Cell(2, 2).Value = 3; ws.Cell(2, 3).Value = 100.0; ws.Cell(2, 4).FormulaA1 = "B2*C2";
        ws.Cell(3, 1).Value = "a2"; ws.Cell(3, 2).Value = 5; ws.Cell(3, 3).Value = 250.0; ws.Cell(3, 4).FormulaA1 = "B3*C3*2";
        ws.Cell(4, 1).Value = "a3"; ws.Cell(4, 2).Value = 2; ws.Cell(4, 3).Value = 40.0; ws.Cell(4, 4).FormulaA1 = "B4*C4";

        return Save(wb);
    }

    /// <summary>Two formula columns, neither representable in C7 v1: <c>z1</c> uses SUMPRODUCT (a
    /// function outside the v1 allow list, but one ClosedXML itself evaluates fine) and <c>z2</c>
    /// references another sheet (out of C7 v1's formula scope, C7 §5.1). Both are real, valid Excel
    /// formulas a real workbook would have a genuine cached value for -- task009 A5's evidence:
    /// dropped formula, cached value kept as a static input, original formula text reported.</summary>
    public static byte[] FormulasOutsideV1Scope()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet other = wb.Worksheets.Add("Other");
        other.Cell(1, 1).Value = "value";
        other.Cell(2, 1).Value = 99;

        IXLWorksheet ws = wb.Worksheets.Add("計算");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "x";
        ws.Cell(1, 3).Value = "y";
        ws.Cell(1, 4).Value = "z1";
        ws.Cell(1, 5).Value = "z2";

        ws.Cell(2, 1).Value = "a"; ws.Cell(2, 2).Value = 1; ws.Cell(2, 3).Value = 2;
        ws.Cell(2, 4).FormulaA1 = "SUMPRODUCT(B2:C2,B2:C2)";
        ws.Cell(2, 5).FormulaA1 = "Other!A2";

        ws.Cell(3, 1).Value = "b"; ws.Cell(3, 2).Value = 3; ws.Cell(3, 3).Value = 4;
        ws.Cell(3, 4).FormulaA1 = "SUMPRODUCT(B3:C3,B3:C3)";
        ws.Cell(3, 5).FormulaA1 = "Other!A2";

        return Save(wb);
    }

    /// <summary>No column has a unique, non-missing value in every row (both <c>id</c> and
    /// <c>val</c> repeat) -- task009 A6's "一意な列が無い" case, expected to fall back to a grid
    /// section with a reported reason and a <c>--key</c> hint.</summary>
    public static byte[] NoUniqueColumn()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("重複");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "val";

        ws.Cell(2, 1).Value = "x"; ws.Cell(2, 2).Value = 1;
        ws.Cell(3, 1).Value = "x"; ws.Cell(3, 2).Value = 1;

        return Save(wb);
    }

    /// <summary>A plain typed table (id/数量, same shape as <see cref="PlainTypedTable"/>) plus a
    /// decorative <c>note</c> column that carries a merged cell, a colored cell, a non-default
    /// column width, and a conditional-formatting rule -- task009 B4's evidence that
    /// appearance/structure is dropped from the file but shows up in the report. The merge/fill/CF
    /// are kept off the id/数量 columns so the table still shapes and keys the same way a plain
    /// table would; only the decorative column's own values are affected by the merge.</summary>
    public static byte[] WithAppearanceAndMergedCells()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("商品");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "数量";
        ws.Cell(1, 3).Value = "note";

        ws.Cell(2, 1).Value = "apple"; ws.Cell(2, 2).Value = 10; ws.Cell(2, 3).Value = "featured";
        ws.Cell(3, 1).Value = "banana"; ws.Cell(3, 2).Value = 5;

        ws.Range("C2:C3").Merge();
        ws.Cell(2, 2).Style.Fill.BackgroundColor = XLColor.Yellow;
        ws.Column(3).Width = 40;
        ws.Range("B2:B3").AddConditionalFormat().WhenGreaterThan(0).Fill.SetBackgroundColor(XLColor.Red);

        return Save(wb);
    }

    /// <summary>task010 A: a table with a handful of ordinary columns but 1,000 data rows, where
    /// every row's <c>fill</c> cell is colored, every row's <c>bold</c> cell is bold, and every
    /// row's <c>bad</c> cell holds a formula (SUMPRODUCT) C7 v1 cannot represent -- over 3,000 loss
    /// instances from one small, deliberately manufactured file, standing in for the real-data
    /// shape task010 was opened against (a 14KB xlsx whose import report was 32,862 lines). The
    /// "Inferred column types" section only ever lists the file's handful of real columns, so a
    /// report that stays short here is evidence the *losses* section is what got aggregated, not
    /// that the file was simply small.</summary>
    public static byte[] LargeAppearanceAndFormulaWorkbook(int rowCount = 1000)
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("big");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "fill";
        ws.Cell(1, 3).Value = "bold";
        ws.Cell(1, 4).Value = "bad";

        ws.Column(1).Width = 40; // one column-width loss, alongside the per-cell losses below.

        for (int r = 0; r < rowCount; r++)
        {
            int row = r + 2;
            ws.Cell(row, 1).Value = "r" + r.ToString(System.Globalization.CultureInfo.InvariantCulture);
            ws.Cell(row, 2).Value = r;
            ws.Cell(row, 2).Style.Fill.BackgroundColor = XLColor.Yellow;
            ws.Cell(row, 3).Value = r;
            ws.Cell(row, 3).Style.Font.Bold = true;
            ws.Cell(row, 4).FormulaA1 = $"SUMPRODUCT(B{row}:B{row},B{row}:B{row})";
        }

        return Save(wb);
    }

    /// <summary>task010 B1: <c>amount</c> is mostly a plain literal value (3 of 5 rows), with only
    /// two rows (<c>a2</c>, <c>a4</c>) computed by a valid, foldable formula (<c>qty*price</c>) --
    /// the "大半は値、一部だけ数式" shape task010 was opened against (real data: <c>object_data</c>
    /// column <c>AW</c> and others, 48 columns dropped whole under task009's blanket rule). Expected:
    /// <c>amount</c> stays a plain value column (never becomes formula-driven), every row keeps a
    /// real literal value, and the two formula cells' original formulas surface in the exceptions
    /// section instead of being dropped.</summary>
    public static byte[] MixedValuePrimaryFormulaColumn()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("注文");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "qty";
        ws.Cell(1, 3).Value = "price";
        ws.Cell(1, 4).Value = "amount";

        ws.Cell(2, 1).Value = "a1"; ws.Cell(2, 2).Value = 2; ws.Cell(2, 3).Value = 10.0; ws.Cell(2, 4).Value = 20;
        ws.Cell(3, 1).Value = "a2"; ws.Cell(3, 2).Value = 3; ws.Cell(3, 3).Value = 10.0; ws.Cell(3, 4).FormulaA1 = "B3*C3";
        ws.Cell(4, 1).Value = "a3"; ws.Cell(4, 2).Value = 4; ws.Cell(4, 3).Value = 10.0; ws.Cell(4, 4).Value = 40;
        ws.Cell(5, 1).Value = "a4"; ws.Cell(5, 2).Value = 5; ws.Cell(5, 3).Value = 10.0; ws.Cell(5, 4).FormulaA1 = "B5*C5";
        ws.Cell(6, 1).Value = "a5"; ws.Cell(6, 2).Value = 6; ws.Cell(6, 3).Value = 10.0; ws.Cell(6, 4).Value = 60;

        return Save(wb);
    }

    /// <summary>task010 B3: the mirror case -- <c>amount</c> is a valid formula (<c>qty*price</c>)
    /// in 3 of 5 rows (a strict majority) with only 2 literal-value rows. Expected: <c>amount</c>
    /// becomes a formula column (majority wins, same as task009's uniform case), and the 2
    /// literal-value rows -- which a formula column's body has no way to carry -- are dropped and
    /// reported, not silently discarded.</summary>
    public static byte[] MixedFormulaMajorityColumn()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("注文2");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "qty";
        ws.Cell(1, 3).Value = "price";
        ws.Cell(1, 4).Value = "amount";

        ws.Cell(2, 1).Value = "a1"; ws.Cell(2, 2).Value = 2; ws.Cell(2, 3).Value = 10.0; ws.Cell(2, 4).FormulaA1 = "B2*C2";
        ws.Cell(3, 1).Value = "a2"; ws.Cell(3, 2).Value = 3; ws.Cell(3, 3).Value = 10.0; ws.Cell(3, 4).Value = 999;
        ws.Cell(4, 1).Value = "a3"; ws.Cell(4, 2).Value = 4; ws.Cell(4, 3).Value = 10.0; ws.Cell(4, 4).FormulaA1 = "B4*C4";
        ws.Cell(5, 1).Value = "a4"; ws.Cell(5, 2).Value = 5; ws.Cell(5, 3).Value = 10.0; ws.Cell(5, 4).Value = 999;
        ws.Cell(6, 1).Value = "a5"; ws.Cell(6, 2).Value = 6; ws.Cell(6, 3).Value = 10.0; ws.Cell(6, 4).FormulaA1 = "B6*C6";

        return Save(wb);
    }

    /// <summary>task010 C1: row 1 is a banner with a gap (only <c>A1</c> is filled; the rest of row
    /// 1 across the used columns is blank), so it fails <c>TryReadHeader</c> on an empty cell --
    /// the real, usable header (<c>id</c>, <c>val</c>) is row 2. Real cases this stands in for:
    /// <c>parts_data</c>/<c>status_data</c>, where the current importer reported a specific empty
    /// header cell instead of finding the real header one row down.</summary>
    public static byte[] HeaderOnSecondRow()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("parts");
        ws.Cell(1, 1).Value = "memo"; // row 1: B1 left blank -> TryReadHeader(1,...) fails on B1.

        ws.Cell(2, 1).Value = "id";
        ws.Cell(2, 2).Value = "val";

        ws.Cell(3, 1).Value = "p1"; ws.Cell(3, 2).Value = 10;
        ws.Cell(4, 1).Value = "p2"; ws.Cell(4, 2).Value = 20;

        return Save(wb);
    }

    /// <summary>task010 C2: row 1 (<c>colX</c>/<c>colY</c>) is itself a perfectly usable header, so
    /// default inference would use it (wrongly, from the caller's point of view) and treat row 2's
    /// <c>id</c>/<c>val</c> text as an ordinary data row. <c>--header-row 2</c> must override that
    /// and use row 2 as the header instead -- proof that an explicit choice wins over inference,
    /// not just that scanning works.</summary>
    public static byte[] HeaderRowNeedsExplicitOverride()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("status");
        ws.Cell(1, 1).Value = "colX";
        ws.Cell(1, 2).Value = "colY";

        ws.Cell(2, 1).Value = "id";
        ws.Cell(2, 2).Value = "val";

        ws.Cell(3, 1).Value = "s1"; ws.Cell(3, 2).Value = 10;
        ws.Cell(4, 1).Value = "s2"; ws.Cell(4, 2).Value = 20;

        return Save(wb);
    }

    /// <summary>task010 C3: the header row itself (row 1) has a duplicated name (<c>種別2</c> twice)
    /// -- real case: <c>報酬テーブル</c>. Row 2 would parse as a perfectly fine, unique header, but
    /// C1's scan must never kick in here (only an *empty*-cell failure scans); a duplicate always
    /// falls back to a grid, and the duplicate name must never be silently renamed to make a table
    /// out of it (C3: renaming invents a name not in the source file).</summary>
    public static byte[] DuplicateHeaderNames()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("報酬テーブル");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "種別2";
        ws.Cell(1, 3).Value = "種別2";

        ws.Cell(2, 1).Value = "id2"; ws.Cell(2, 2).Value = "u1"; ws.Cell(2, 3).Value = "u2";

        ws.Cell(3, 1).Value = "r1"; ws.Cell(3, 2).Value = "a"; ws.Cell(3, 3).Value = "b";

        return Save(wb);
    }

    /// <summary>An ordinary table workbook with a chart part spliced into the package. ClosedXML
    /// cannot author a chart, so the part is added afterwards with <see cref="ZipArchive"/> -- the
    /// importer's chart detection is package-level, so this is the shape it has to see.</summary>
    public static byte[] WithChartPart()
    {
        byte[] baseline = PlainTypedTable();

        using var ms = new MemoryStream();
        ms.Write(baseline, 0, baseline.Length);
        ms.Position = 0;
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry entry = archive.CreateEntry("xl/charts/chart1.xml");
            using Stream s = entry.Open();
            using var w = new StreamWriter(s);
            w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?><c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\"/>");
        }

        return ms.ToArray();
    }

    /// <summary>A two-column table whose sheet also carries a column width far outside the used
    /// range, plus one inside it. Excel stores a sheet-wide default width, so every one of the
    /// 16,384 columns can look like it "has a width" -- reporting each buried the real losses on
    /// real data (JSON report: 8MB for a 14KB workbook).</summary>
    public static byte[] WidthsInsideAndOutsideTheUsedRange()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("data");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "name";
        ws.Cell(2, 1).Value = "a";
        ws.Cell(2, 2).Value = "alpha";

        ws.Column(2).Width = 42;    // inside the used range: a real loss
        ws.Column(50).Width = 99;   // far outside: describes nothing that was dropped

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>A sheet with an unnamed column that nevertheless holds data (the shape behind
    /// `parts_data` and `お題モード・お題グループ` in the real files: a label column paired with an
    /// id column, and a ragged spill-over list). No choice of header row fixes this.</summary>
    public static byte[] UnnamedColumnThatHoldsData()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("data");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "chip";
        // C1 deliberately left blank while C2/C3 hold values.
        ws.Cell(2, 1).Value = "a";
        ws.Cell(2, 2).Value = 10;
        ws.Cell(2, 3).Value = "move-f";
        ws.Cell(3, 1).Value = "b";
        ws.Cell(3, 2).Value = 11;
        ws.Cell(3, 3).Value = "move-b";

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>task012 A1: a real Excel Table (<c>テーブル1</c>) whose own <c>表示</c> column
    /// formula references its own row the way Excel's own autocomplete actually writes it --
    /// <c>テーブル1[[#This Row],[ID]]</c>, not the short <c>[@ID]</c> form -- for both of its own
    /// columns. Expected: folds to <c>CONCAT([@ID],"-",[@タグ名])</c> (the table-name qualifier
    /// dropped since it names ai_tag's own table, C7 §5.1's [#This Row] exception applied).</summary>
    public static byte[] ThisRowSelfReference()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("ai_tag");
        ws.Cell(1, 1).Value = "ID";
        ws.Cell(1, 2).Value = "タグ名";
        ws.Cell(1, 3).Value = "表示";

        ws.Cell(2, 1).Value = "t1"; ws.Cell(2, 2).Value = "alpha";
        ws.Cell(2, 3).FormulaA1 = "CONCAT(テーブル1[[#This Row],[ID]],\"-\",テーブル1[[#This Row],[タグ名]])";
        ws.Cell(3, 1).Value = "t2"; ws.Cell(3, 2).Value = "beta";
        ws.Cell(3, 3).FormulaA1 = "CONCAT(テーブル1[[#This Row],[ID]],\"-\",テーブル1[[#This Row],[タグ名]])";

        ws.Range("A1:C3").CreateTable("テーブル1");

        return Save(wb);
    }

    /// <summary>task012 A2: two sheets, each its own Excel Table -- <c>ai_transition</c>'s
    /// <c>ラベル</c> column looks up into <c>ai_tag</c>'s table by its Excel-internal name
    /// (<c>テーブル1</c>), which is not a C7 section name at all. Expected: folds to
    /// <c>XLOOKUP([@前タグID], ai_tag[ID], ai_tag[タグ名], "")</c> -- the Excel table name
    /// replaced by the sheet (= C7 section) it actually lives on.</summary>
    public static byte[] ForeignExcelTableNameReference()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet aiTag = wb.Worksheets.Add("ai_tag");
        aiTag.Cell(1, 1).Value = "ID";
        aiTag.Cell(1, 2).Value = "タグ名";
        aiTag.Cell(2, 1).Value = "t1"; aiTag.Cell(2, 2).Value = "alpha";
        aiTag.Cell(3, 1).Value = "t2"; aiTag.Cell(3, 2).Value = "beta";
        aiTag.Range("A1:B3").CreateTable("テーブル1");

        IXLWorksheet aiTransition = wb.Worksheets.Add("ai_transition");
        aiTransition.Cell(1, 1).Value = "前タグID";
        aiTransition.Cell(1, 2).Value = "ラベル";
        aiTransition.Cell(2, 1).Value = "t1";
        aiTransition.Cell(2, 2).FormulaA1 = "XLOOKUP(A2, テーブル1[ID], テーブル1[タグ名], \"\")";
        aiTransition.Cell(3, 1).Value = "t2";
        aiTransition.Cell(3, 2).FormulaA1 = "XLOOKUP(A3, テーブル1[ID], テーブル1[タグ名], \"\")";
        aiTransition.Range("A1:B3").CreateTable("テーブル2");

        return Save(wb);
    }

    /// <summary>task012 A3: <c>chip_data</c> is a plain sheet range (no Excel Table at all), and
    /// <c>ai_chip_tag</c> looks it up with a raw A1 whole-column reference
    /// (<c>chip_data!A:A</c>/<c>chip_data!C:C</c>), the way Excel writes a lookup into a range
    /// that was never turned into a Table. Expected: folds to
    /// <c>XLOOKUP([@チップID], chip_data[ID], chip_data[Name], "(unknown)")</c> -- the column
    /// *letters* resolved to chip_data's own header names, C column included so this cannot pass
    /// by accident by only ever resolving column A.</summary>
    public static byte[] CrossSheetA1WholeColumnReference()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet chip = wb.Worksheets.Add("chip_data");
        chip.Cell(1, 1).Value = "ID";
        chip.Cell(1, 2).Value = "Note";
        chip.Cell(1, 3).Value = "Name";
        chip.Cell(2, 1).Value = "c1"; chip.Cell(2, 2).Value = "n/a"; chip.Cell(2, 3).Value = "chip-one";
        chip.Cell(3, 1).Value = "c2"; chip.Cell(3, 2).Value = "n/a"; chip.Cell(3, 3).Value = "chip-two";

        IXLWorksheet ws = wb.Worksheets.Add("ai_chip_tag");
        ws.Cell(1, 1).Value = "チップID";
        ws.Cell(1, 2).Value = "名前";
        ws.Cell(2, 1).Value = "c1";
        ws.Cell(2, 2).FormulaA1 = "XLOOKUP(A2, chip_data!A:A, chip_data!C:C, \"(unknown)\")";
        ws.Cell(3, 1).Value = "c2";
        ws.Cell(3, 2).FormulaA1 = "XLOOKUP(A3, chip_data!A:A, chip_data!C:C, \"(unknown)\")";

        return Save(wb);
    }

    /// <summary>task012 A4: a whole-column self reference written with the Excel table's own
    /// internal name, no [#This Row] involved (<c>テーブル1[ID]</c>, distinct from A1's
    /// this-row case). Expected: folds to <c>COUNTA([ID])</c> -- the same-section qualifier just
    /// dropped.</summary>
    public static byte[] OwnExcelTableNamePrefixDropped()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("ai_tag");
        ws.Cell(1, 1).Value = "ID";
        ws.Cell(1, 2).Value = "タグ名";
        ws.Cell(1, 3).Value = "集計";

        ws.Cell(2, 1).Value = "t1"; ws.Cell(2, 2).Value = "alpha"; ws.Cell(2, 3).FormulaA1 = "COUNTA(テーブル1[ID])";
        ws.Cell(3, 1).Value = "t2"; ws.Cell(3, 2).Value = "beta"; ws.Cell(3, 3).FormulaA1 = "COUNTA(テーブル1[ID])";

        ws.Range("A1:C3").CreateTable("テーブル1");

        return Save(wb);
    }

    /// <summary>task012 A5: a structured reference naming an Excel table that does not exist
    /// anywhere in the workbook (never created via CreateTable, just typed as formula text --
    /// realistic for a formula left over from a deleted/renamed table). Cannot be resolved to any
    /// section ∴ must be dropped, with the original formula text (not the folded one) surfacing in
    /// the report (root's "捏造しない" -- this folder never invents a section for an unknown
    /// identifier).</summary>
    public static byte[] UnfoldableTableReference()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("misc");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "val";
        ws.Cell(1, 3).Value = "bad";

        ws.Cell(2, 1).Value = "u1"; ws.Cell(2, 2).Value = 1; ws.Cell(2, 3).FormulaA1 = "NoSuchTable[id]";
        ws.Cell(3, 1).Value = "u2"; ws.Cell(3, 2).Value = 2; ws.Cell(3, 3).FormulaA1 = "NoSuchTable[id]";

        return Save(wb);
    }

    /// <summary>task016 B1: a table where neither <c>グループ</c> nor <c>項目</c> is unique alone
    /// (g1 repeats in the first, x repeats in the second), but the (グループ, 項目) pair is --
    /// the real shape root reported for <c>プログラム構成</c> ("複合鍵が要るのに --key は1列しか受
    /// けない"). Without an explicit composite key, auto-detection finds no single unique column
    /// and this falls back to a grid section.</summary>
    public static byte[] CompositeKeyNeeded()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("プログラム構成");
        ws.Cell(1, 1).Value = "グループ";
        ws.Cell(1, 2).Value = "項目";
        ws.Cell(1, 3).Value = "値";

        // 値 also repeats (10 twice) so it cannot be auto-detected as a de-facto key either --
        // only the (グループ, 項目) pair is unique.
        ws.Cell(2, 1).Value = "g1"; ws.Cell(2, 2).Value = "x"; ws.Cell(2, 3).Value = 10;
        ws.Cell(3, 1).Value = "g1"; ws.Cell(3, 2).Value = "y"; ws.Cell(3, 3).Value = 20;
        ws.Cell(4, 1).Value = "g2"; ws.Cell(4, 2).Value = "x"; ws.Cell(4, 3).Value = 10;

        return Save(wb);
    }

    /// <summary>task016 B2: two sheets whose header sits in a different place -- <c>A</c>'s header
    /// is the ordinary row 1, <c>B</c>'s real header is row 2 behind a banner row (row 1 has only
    /// <c>memo</c> filled; <c>id</c>/<c>val</c> is blank there, so <see cref="ImportFixtures"/>'s
    /// own <c>TryReadHeader</c> path fails it the same way <c>HeaderOnSecondRow</c> does above).
    /// The real-data harm this stands in for: a single global <c>--header-row 2</c> "breaks" the
    /// sheets that were already fine at row 1 (root's report on <c>Message.xlsx</c> and others).</summary>
    public static byte[] TwoSheetsHeaderRowVariesBySheet()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet a = wb.Worksheets.Add("A");
        a.Cell(1, 1).Value = "id"; a.Cell(1, 2).Value = "val";
        a.Cell(2, 1).Value = "a1"; a.Cell(2, 2).Value = 10;
        a.Cell(3, 1).Value = "a2"; a.Cell(3, 2).Value = 20;

        IXLWorksheet b = wb.Worksheets.Add("B");
        b.Cell(1, 1).Value = "memo"; // banner row: B1 left blank -> row 1 fails as a header.
        b.Cell(2, 1).Value = "id"; b.Cell(2, 2).Value = "val";
        b.Cell(3, 1).Value = "b1"; b.Cell(3, 2).Value = 100;
        b.Cell(4, 1).Value = "b2"; b.Cell(4, 2).Value = 200;

        return Save(wb);
    }

    /// <summary>task023/D25 B1: <c>hp</c> is all whole numbers (10, 20) aside from one explicit
    /// empty-string cell (<c>orc</c>) and one cell left genuinely untouched (<c>slime</c>) --
    /// covers both flavors of "残りが空文字または空のセル" in the same column. Expected: <c>hp</c>
    /// is inferred as <c>int</c> (not the pre-task023 <c>str</c>), <c>orc</c>'s and <c>slime</c>'s
    /// <c>hp</c> both come back missing (<c>\N</c>), and the empty-string coercion is reported
    /// (B2) -- but only for <c>orc</c>'s cell, since <c>slime</c>'s was already missing before any
    /// coercion happened.</summary>
    public static byte[] ColumnOfWholeNumbersAndEmptyStrings()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("敵");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "hp";

        ws.Cell(2, 1).Value = "goblin"; ws.Cell(2, 2).Value = 10;
        ws.Cell(3, 1).Value = "orc"; ws.Cell(3, 2).Value = ""; // explicit empty string
        ws.Cell(4, 1).Value = "dragon"; ws.Cell(4, 2).Value = 20;
        ws.Cell(5, 1).Value = "slime"; // hp left genuinely untouched -- blank, not empty string

        return Save(wb);
    }

    /// <summary>task023/D25 B3 (撃ちすぎない): same shape as
    /// <see cref="ColumnOfWholeNumbersAndEmptyStrings"/>, but the non-numeric cell (<c>orc</c>)
    /// holds real text (<c>N/A</c>), not an empty string. Expected: <c>hp</c> stays <c>str</c> --
    /// B1's rescue must never fire for a column that genuinely mixes text and numbers.</summary>
    public static byte[] ColumnWithRealTextAmongNumbers()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("敵");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "hp";

        ws.Cell(2, 1).Value = "goblin"; ws.Cell(2, 2).Value = 10;
        ws.Cell(3, 1).Value = "orc"; ws.Cell(3, 2).Value = "N/A"; // real text, not empty
        ws.Cell(4, 1).Value = "dragon"; ws.Cell(4, 2).Value = 20;

        return Save(wb);
    }

    /// <summary>task023/D25 A6: the same shape as <see cref="UniformFormulaColumn"/> (a uniform
    /// <c>数量 * 単価</c> column formula), but saved *without*
    /// <see cref="SaveOptions.EvaluateFormulasBeforeSaving"/> -- measured (spikes/task023-eval,
    /// Experiment 9) that ClosedXML then writes each formula cell's <c>&lt;f&gt;</c> with no
    /// <c>&lt;v&gt;</c> at all, the exact "never calculated before saving" shape C7 §5.4's
    /// cross-check cannot compare against.</summary>
    public static byte[] UniformFormulaColumnWithNoCachedValues()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("注文");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "数量";
        ws.Cell(1, 3).Value = "単価";
        ws.Cell(1, 4).Value = "小計";

        ws.Cell(2, 1).Value = "a1"; ws.Cell(2, 2).Value = 3; ws.Cell(2, 3).Value = 100.0; ws.Cell(2, 4).FormulaA1 = "B2*C2";
        ws.Cell(3, 1).Value = "a2"; ws.Cell(3, 2).Value = 5; ws.Cell(3, 3).Value = 250.0; ws.Cell(3, 4).FormulaA1 = "B3*C3";
        ws.Cell(4, 1).Value = "a3"; ws.Cell(4, 2).Value = 2; ws.Cell(4, 3).Value = 40.0; ws.Cell(4, 4).FormulaA1 = "B4*C4";

        using var ms = new MemoryStream();
        wb.SaveAs(ms); // no SaveOptions -- ClosedXML leaves formula cells with no cached <v>.
        return ms.ToArray();
    }

    /// <summary>task012's "本当の証拠": the real-data shape combined in one formula -- a
    /// [#This Row] self reference (own key column) alongside a foreign Excel-table whole-column
    /// lookup, with both a found and a not-found row so the folded formula's *evaluated* result is
    /// checked, not just its folded text.</summary>
    public static byte[] CrossSectionThisRowAndForeignLookup()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet aiTag = wb.Worksheets.Add("ai_tag");
        aiTag.Cell(1, 1).Value = "ID";
        aiTag.Cell(1, 2).Value = "タグ名";
        aiTag.Cell(2, 1).Value = "t1"; aiTag.Cell(2, 2).Value = "たぐ1";
        aiTag.Cell(3, 1).Value = "t2"; aiTag.Cell(3, 2).Value = "たぐ2";
        aiTag.Range("A1:B3").CreateTable("テーブル1");

        IXLWorksheet aiTransition = wb.Worksheets.Add("ai_transition");
        aiTransition.Cell(1, 1).Value = "id";
        aiTransition.Cell(1, 2).Value = "前タグID";
        aiTransition.Cell(1, 3).Value = "タグ名";
        aiTransition.Cell(2, 1).Value = "e1"; aiTransition.Cell(2, 2).Value = "t2";
        aiTransition.Cell(2, 3).FormulaA1 = "XLOOKUP(テーブル2[[#This Row],[前タグID]], テーブル1[ID], テーブル1[タグ名], \"(none)\")";
        aiTransition.Cell(3, 1).Value = "e2"; aiTransition.Cell(3, 2).Value = "zzz";
        aiTransition.Cell(3, 3).FormulaA1 = "XLOOKUP(テーブル2[[#This Row],[前タグID]], テーブル1[ID], テーブル1[タグ名], \"(none)\")";
        aiTransition.Range("A1:C3").CreateTable("テーブル2");

        return Save(wb);
    }

    /// <summary>task028 A1/D30 (R22): the real-world bug -- a lookup into the *same sheet's own*
    /// column, written with the sheet name simply omitted (<c>A:A</c>/<c>B:B</c>, not
    /// <c>status_data!A:A</c>). Expected: folds to <c>XLOOKUP([@ステータス種類], [種類ID],
    /// [種類名], "")</c> -- the bare column letters resolved against this sheet's *own* header,
    /// no section prefix (it already is the owner's own column).</summary>
    public static byte[] BareWholeColumnSelfReference()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("status_data");
        ws.Cell(1, 1).Value = "種類ID";
        ws.Cell(1, 2).Value = "種類名";
        ws.Cell(1, 3).Value = "ステータス種類";
        ws.Cell(1, 4).Value = "表示";

        ws.Cell(2, 1).Value = "g1"; ws.Cell(2, 2).Value = "Group1"; ws.Cell(2, 3).Value = "g1";
        ws.Cell(2, 4).FormulaA1 = "XLOOKUP(C2, A:A, B:B, \"\")";
        ws.Cell(3, 1).Value = "g2"; ws.Cell(3, 2).Value = "Group2"; ws.Cell(3, 3).Value = "g2";
        ws.Cell(3, 4).FormulaA1 = "XLOOKUP(C3, A:A, B:B, \"\")";

        return Save(wb);
    }

    /// <summary>task028 B1/D30 (R21): the same cross-sheet whole-column lookup as
    /// <see cref="CrossSheetA1WholeColumnReference"/>, but written the way an Excel user who is in
    /// the habit of anchoring references actually types it (<c>chip_data!$A:$A</c>). Expected:
    /// folds identically to the non-dollar form -- <c>$</c> never changes what a whole-column
    /// reference means.</summary>
    public static byte[] DollarSignedCrossSheetWholeColumn()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet chip = wb.Worksheets.Add("chip_data");
        chip.Cell(1, 1).Value = "ID";
        chip.Cell(1, 2).Value = "Note";
        chip.Cell(1, 3).Value = "Name";
        chip.Cell(2, 1).Value = "c1"; chip.Cell(2, 2).Value = "n/a"; chip.Cell(2, 3).Value = "chip-one";
        chip.Cell(3, 1).Value = "c2"; chip.Cell(3, 2).Value = "n/a"; chip.Cell(3, 3).Value = "chip-two";

        IXLWorksheet ws = wb.Worksheets.Add("ai_chip_tag");
        ws.Cell(1, 1).Value = "チップID";
        ws.Cell(1, 2).Value = "名前";
        ws.Cell(2, 1).Value = "c1";
        ws.Cell(2, 2).FormulaA1 = "XLOOKUP(A2, chip_data!$A:$A, chip_data!$C:$C, \"(unknown)\")";
        ws.Cell(3, 1).Value = "c2";
        ws.Cell(3, 2).FormulaA1 = "XLOOKUP(A3, chip_data!$A:$A, chip_data!$C:$C, \"(unknown)\")";

        return Save(wb);
    }

    /// <summary>task028 B2/D30 (R21): a *bounded* cross-sheet range, fully dollar-anchored
    /// (<c>chip_data!$A$2:$A$3</c>), that happens to span exactly chip_data's own data rows
    /// (2..3). Expected: folds the same as the whole-column form, since it names exactly the same
    /// cells chip_data's whole column does.</summary>
    public static byte[] DollarSignedBoundedRangeMatchingTable()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet chip = wb.Worksheets.Add("chip_data");
        chip.Cell(1, 1).Value = "ID";
        chip.Cell(1, 2).Value = "Note";
        chip.Cell(1, 3).Value = "Name";
        chip.Cell(2, 1).Value = "c1"; chip.Cell(2, 2).Value = "n/a"; chip.Cell(2, 3).Value = "chip-one";
        chip.Cell(3, 1).Value = "c2"; chip.Cell(3, 2).Value = "n/a"; chip.Cell(3, 3).Value = "chip-two";

        IXLWorksheet ws = wb.Worksheets.Add("ai_chip_tag");
        ws.Cell(1, 1).Value = "チップID";
        ws.Cell(1, 2).Value = "名前";
        ws.Cell(2, 1).Value = "c1";
        ws.Cell(2, 2).FormulaA1 = "XLOOKUP(A2, chip_data!$A$2:$A$3, chip_data!$C$2:$C$3, \"(unknown)\")";
        ws.Cell(3, 1).Value = "c2";
        ws.Cell(3, 2).FormulaA1 = "XLOOKUP(A3, chip_data!$A$2:$A$3, chip_data!$C$2:$C$3, \"(unknown)\")";

        return Save(wb);
    }

    /// <summary>task028 B2/D30's negative control: the same shape as
    /// <see cref="DollarSignedBoundedRangeMatchingTable"/>, but the range's last row (99) does not
    /// match chip_data's real last data row (3). Expected: NOT folded (捏造しない -- never guess a
    /// range matches when it doesn't); the formula is dropped, same as any other unresolvable
    /// cross-sheet A1 reference.</summary>
    public static byte[] DollarSignedBoundedRangeNotMatchingTable()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet chip = wb.Worksheets.Add("chip_data");
        chip.Cell(1, 1).Value = "ID";
        chip.Cell(1, 2).Value = "Note";
        chip.Cell(1, 3).Value = "Name";
        chip.Cell(2, 1).Value = "c1"; chip.Cell(2, 2).Value = "n/a"; chip.Cell(2, 3).Value = "chip-one";
        chip.Cell(3, 1).Value = "c2"; chip.Cell(3, 2).Value = "n/a"; chip.Cell(3, 3).Value = "chip-two";

        IXLWorksheet ws = wb.Worksheets.Add("ai_chip_tag");
        ws.Cell(1, 1).Value = "チップID";
        ws.Cell(1, 2).Value = "名前";
        ws.Cell(2, 1).Value = "c1";
        ws.Cell(2, 2).FormulaA1 = "XLOOKUP(A2, chip_data!$A$2:$A$99, chip_data!$C$2:$C$99, \"(unknown)\")";
        ws.Cell(3, 1).Value = "c2";
        ws.Cell(3, 2).FormulaA1 = "XLOOKUP(A3, chip_data!$A$2:$A$99, chip_data!$C$2:$C$99, \"(unknown)\")";

        return Save(wb);
    }

    /// <summary>task028 B3/D30 (R21): a this-row self reference written with Excel's habitual
    /// absolute-reference <c>$</c> (<c>$A2</c>, not <c>A2</c>), no Excel Table involved at all --
    /// the same shape task012's <see cref="ThisRowSelfReference"/> covers for a real Excel Table's
    /// own <c>[#This Row]</c> syntax, but here as plain A1. Expected: folds to
    /// <c>CONCAT([@ID],"-",[@タグ名])</c> -- <c>$</c> is treated exactly like the relative form.</summary>
    /// <summary>★ task028 B3 の訂正: the same shape but with the ROW pinned
    /// (<c>A$2</c> / <c>$A$2</c>) -- that reference means "always row 2", which <c>[@Column]</c>
    /// cannot express, so it must NOT be folded.</summary>
    public static byte[] RowAbsoluteSingleCellSelfReference()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("ai_tag");
        ws.Cell(1, 1).Value = "ID";
        ws.Cell(1, 2).Value = "タグ名";
        ws.Cell(1, 3).Value = "表示";

        ws.Cell(2, 1).Value = "t1"; ws.Cell(2, 2).Value = "alpha";
        ws.Cell(2, 3).FormulaA1 = "CONCAT($A$2,\"-\",$B2)";
        ws.Cell(3, 1).Value = "t2"; ws.Cell(3, 2).Value = "beta";
        ws.Cell(3, 3).FormulaA1 = "CONCAT($A$2,\"-\",$B3)";

        return Save(wb);
    }

    /// <summary>task029/D31 A1/A4 (R20): reproduces the real shape root reported -- a same-sheet
    /// range-backed data-validation list (<c>$C$2:$C$7</c>, no "Sheet!" qualifier at all, since
    /// Excel never writes one for a source range on the same sheet as the validated cells) whose
    /// every declared choice is a whole number. Before the fix this threw
    /// <see cref="NullReferenceException"/> out of <c>import</c> entirely (measured directly against
    /// this exact fixture); after the fix, ステータス種類 must come back <c>int</c>, not
    /// <c>enum(1,2,3,4,5,6)</c> (A4 -- it is meant to be compared against a genuinely numeric
    /// column elsewhere, the same shape R17 already broke once).</summary>
    public static byte[] RangeBackedDataValidationAllIntegers()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("S");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "ステータス種類";
        ws.Cell(1, 3).Value = "choices"; // named, so the used range still resolves to a table.

        // Six data rows -- matching the choices range's own six rows -- so id (the auto-detected
        // key) stays unique and non-missing across every row; a shorter id column here would leave
        // rows 5-7 with a missing id (since the used range's last row is driven by the choices
        // column reaching row 7), which is an unrelated hazard this fixture is not about.
        ws.Cell(2, 1).Value = "e1"; ws.Cell(2, 2).Value = 1;
        ws.Cell(3, 1).Value = "e2"; ws.Cell(3, 2).Value = 2;
        ws.Cell(4, 1).Value = "e3"; ws.Cell(4, 2).Value = 3;
        ws.Cell(5, 1).Value = "e4"; ws.Cell(5, 2).Value = 4;
        ws.Cell(6, 1).Value = "e5"; ws.Cell(6, 2).Value = 5;
        ws.Cell(7, 1).Value = "e6"; ws.Cell(7, 2).Value = 6;

        ws.Cell(2, 3).Value = 1;
        ws.Cell(3, 3).Value = 2;
        ws.Cell(4, 3).Value = 3;
        ws.Cell(5, 3).Value = 4;
        ws.Cell(6, 3).Value = 5;
        ws.Cell(7, 3).Value = 6;

        ws.Range("B2:B7").CreateDataValidation().List("$C$2:$C$7", inCellDropdown: true);

        return Save(wb);
    }

    /// <summary>task029/D31 A5 (negative control for A4): same same-sheet range-backed shape as
    /// <see cref="RangeBackedDataValidationAllIntegers"/>, but the declared choices are not whole
    /// numbers (plain text) -- must still resolve without throwing (A1/A3) and must still become
    /// enum(...), not int (A5: "整数でない値が混じるなら従来どおり enum(...)").</summary>
    public static byte[] RangeBackedDataValidationNonIntegerChoices()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("S");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "種別";
        ws.Cell(1, 3).Value = "choices";

        ws.Cell(2, 1).Value = "e1"; ws.Cell(2, 2).Value = "normal";
        ws.Cell(3, 1).Value = "e2"; ws.Cell(3, 2).Value = "normal";
        ws.Cell(4, 1).Value = "e3"; ws.Cell(4, 2).Value = "boss";

        ws.Cell(2, 3).Value = "normal";
        ws.Cell(3, 3).Value = "boss";

        ws.Range("B2:B4").CreateDataValidation().List("$C$2:$C$3", inCellDropdown: true);

        return Save(wb);
    }

    /// <summary>task029/D31 A2: a data-validation list whose source range resolves to zero used
    /// cells (<c>$C$2:$C$7</c>, deliberately left empty) -- readable as a range (no exception), but
    /// with nothing in it to become a declared choice set, so it counts as unreadable the same as
    /// a range that could not be resolved at all: reported via
    /// <see cref="Tsheet.Xlsx.ImportLossKind.UnreadableDataValidation"/>, import still succeeds, and
    /// 種別 falls back to whatever its own values infer (here: str, since "normal"/"boss" are
    /// text).</summary>
    public static byte[] RangeBackedDataValidationEmptyRange()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("S");
        ws.Cell(1, 1).Value = "id";
        ws.Cell(1, 2).Value = "種別";
        ws.Cell(1, 3).Value = "choices"; // header only -- C2:C7 deliberately left empty.

        ws.Cell(2, 1).Value = "e1"; ws.Cell(2, 2).Value = "normal";
        ws.Cell(3, 1).Value = "e2"; ws.Cell(3, 2).Value = "normal";
        ws.Cell(4, 1).Value = "e3"; ws.Cell(4, 2).Value = "boss";

        ws.Range("B2:B4").CreateDataValidation().List("$C$2:$C$7", inCellDropdown: true);

        return Save(wb);
    }

    /// <summary>task029 B2: two sheets that each have a same-named, entirely empty column
    /// (<c>memo</c>) -- R17's residual shape (an empty column defaults to <c>str</c>) on two
    /// sheets at once, for proving a bare (no-sheet) <c>--type memo=int</c> reaches both.</summary>
    public static byte[] TwoSheetsWithEmptyColumn()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet a = wb.Worksheets.Add("A");
        a.Cell(1, 1).Value = "id";
        a.Cell(1, 2).Value = "値";
        a.Cell(1, 3).Value = "memo";
        a.Cell(2, 1).Value = "a1"; a.Cell(2, 2).Value = 10;
        a.Cell(3, 1).Value = "a2"; a.Cell(3, 2).Value = 20;

        IXLWorksheet b = wb.Worksheets.Add("B");
        b.Cell(1, 1).Value = "id";
        b.Cell(1, 2).Value = "値";
        b.Cell(1, 3).Value = "memo";
        b.Cell(2, 1).Value = "b1"; b.Cell(2, 2).Value = 30;

        return Save(wb);
    }

    public static byte[] AbsoluteSingleCellSelfReference()
    {
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("ai_tag");
        ws.Cell(1, 1).Value = "ID";
        ws.Cell(1, 2).Value = "タグ名";
        ws.Cell(1, 3).Value = "表示";

        ws.Cell(2, 1).Value = "t1"; ws.Cell(2, 2).Value = "alpha";
        ws.Cell(2, 3).FormulaA1 = "CONCAT($A2,\"-\",$B2)";
        ws.Cell(3, 1).Value = "t2"; ws.Cell(3, 2).Value = "beta";
        ws.Cell(3, 3).FormulaA1 = "CONCAT($A3,\"-\",$B3)";

        return Save(wb);
    }
}
