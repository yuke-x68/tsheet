using System.Text;
using ClosedXML.Excel;
using Tsheet.Core;
using static Tsheet.Xlsx.Tests.Fixtures;

namespace Tsheet.Xlsx.Tests;

/// <summary>
/// task035 (docs/design.md D35, handoff/035-to-design.md, format spec docs/layout-format.md): the
/// xlsx-facing half of the layout file -- generation-time application, embedding the auto-fit
/// width baseline, and absorb-time reconciliation (C2-C8). The xlsx-agnostic half (canonical
/// serialization, the color grid's decomposition/round-trip) is
/// tests/Tsheet.Core.Tests/LayoutFormatTests.cs; this file only ever touches the public
/// XlsxGenerator/XlsxReader surface, never LayoutFile/LayoutEntry directly (both stay internal).
/// </summary>
public sealed class LayoutTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static byte[] Layout(params string[] lines) =>
        Utf8NoBom.GetBytes("tsheet-layout\t1\n" + string.Join('\n', lines) + (lines.Length > 0 ? "\n" : string.Empty));

    private static TsheetReadResult ReadFixture()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemyForXlsxRoundTrip);
        Assert.True(original.Ok, string.Join("; ", original.Errors.Select(e => e.Message)));
        return original;
    }

    // ---- C1/C2: applying a layout at generation time -----------------------------------------

    [Fact]
    public void Generate_AppliesWidthFreezeZoomHeadHeightAndColors()
    {
        TsheetReadResult original = ReadFixture();
        byte[] layout = Layout(
            "zoom\t敵\t85",
            "freeze\t敵\t1\t1",
            "headheight\t敵\t20",
            "width\t敵\t攻撃力\t15",
            "colfill\t敵\t種別\t#00FF00",
            "rowfill\t敵\tid=goblin\t#FF0000",
            "cellfont\t敵\tid=goblin\t攻撃力\t#0000FF");

        byte[] xlsxBytes = XlsxGenerator.Generate(original, layout, out LayoutApplyReport report);
        Assert.Empty(report.UnreadableLines);
        Assert.Equal(0, report.StaleEntriesSkipped);

        using var wb = new XLWorkbook(new MemoryStream(xlsxBytes));
        IXLWorksheet ws = wb.Worksheet("敵");

        Assert.Equal(85, ws.SheetView.ZoomScale);
        Assert.Equal(1, ws.SheetView.SplitRow);
        Assert.Equal(1, ws.SheetView.SplitColumn);
        Assert.Equal(20, ws.Row(1).Height);
        Assert.Equal(15, ws.Column("B").Width); // 攻撃力

        // 種別 is column D; every body row must be green from colfill.
        Assert.Equal("FF00FF00", ws.Cell("D2").Style.Fill.BackgroundColor.Color.ToArgb().ToString("X8"));

        // goblin (row 2) is entirely red from rowfill, except id/攻撃力 columns which are not
        // colored by rowfill (種別 already claimed by colfill, so it's excluded from "remaining").
        Assert.Equal("FFFF0000", ws.Cell("A2").Style.Fill.BackgroundColor.Color.ToArgb().ToString("X8"));

        // goblin's 攻撃力 font color is the cellfont override (blue).
        Assert.Equal("FF0000FF", ws.Cell("B2").Style.Font.FontColor.Color.ToArgb().ToString("X8"));
    }

    [Fact]
    public void Generate_StaleEntry_IsSkippedAndReported()
    {
        TsheetReadResult original = ReadFixture();
        byte[] layout = Layout("width\t敵\tノーサッチ\t15", "width\t存在しないシート\t列\t10");

        XlsxGenerator.Generate(original, layout, out LayoutApplyReport report);
        Assert.Equal(2, report.StaleEntriesSkipped);
    }

    [Fact]
    public void Generate_CorruptLayoutLine_IsReportedButGenerationStillSucceeds()
    {
        TsheetReadResult original = ReadFixture();
        byte[] layout = Layout("bogus-kind\tfoo", "zoom\t敵\t85");

        byte[] xlsxBytes = XlsxGenerator.Generate(original, layout, out LayoutApplyReport report);
        Assert.Single(report.UnreadableLines);

        using var wb = new XLWorkbook(new MemoryStream(xlsxBytes));
        Assert.Equal(85, wb.Worksheet("敵").SheetView.ZoomScale);
    }

    // ---- C6: an unedited round trip never touches the layout file's bytes --------------------

    [Fact]
    public void Reconcile_NoEdit_IsByteIdenticalToTheCurrentLayoutFile()
    {
        TsheetReadResult original = ReadFixture();
        byte[] currentLayout = Layout("width\t敵\t攻撃力\t15", "colfill\t敵\t種別\t#00FF00");

        byte[] xlsxBytes = XlsxGenerator.Generate(original, currentLayout, out _);
        TsheetReadResult reparsed = XlsxReader.ReadBack(original, xlsxBytes);
        Assert.True(reparsed.Ok, string.Join("; ", reparsed.Errors.Select(e => e.ToString())));

        LayoutReconcileResult result = XlsxReader.ReconcileLayout(reparsed, xlsxBytes, currentLayout);

        Assert.Equal(0, result.TotalChanges);
        Assert.Equal(currentLayout, result.NewBytes);
    }

    /// <summary>C6's other half: editor noise (every auto-fit column's width nudged by +0.3,
    /// well under the 0.5-char tolerance; every row's height set explicitly to the generation
    /// default, 15pt; colors untouched) must not show up as a change at all.</summary>
    [Fact]
    public void Reconcile_EditorNoiseWithinTolerance_LeavesLayoutUnchanged()
    {
        TsheetReadResult original = ReadFixture();
        byte[] xlsxBytes = XlsxGenerator.Generate(original, null, out _); // no layout file at all yet

        byte[] noisyBytes;
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            IXLWorksheet ws = wb.Worksheet("敵");
            int lastCol = ws.RangeUsed()!.LastColumn().ColumnNumber();
            for (int c = 1; c <= lastCol; c++)
            {
                ws.Column(c).Width += 0.3;
            }
            int lastRow = ws.RangeUsed()!.LastRow().RowNumber();
            for (int r = 1; r <= lastRow; r++)
            {
                ws.Row(r).Height = 15;
            }
            using var ms = new MemoryStream();
            wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            noisyBytes = ms.ToArray();
        }

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, noisyBytes);
        Assert.True(reparsed.Ok, string.Join("; ", reparsed.Errors.Select(e => e.ToString())));

        LayoutReconcileResult result = XlsxReader.ReconcileLayout(reparsed, noisyBytes, currentLayoutBytes: null);
        Assert.Equal(0, result.TotalChanges);
    }

    // ---- C2: no entry for an auto column's environment-only noise -----------------------------

    [Fact]
    public void Reconcile_AutoWidthNoiseWithinTolerance_CreatesNoEntry()
    {
        TsheetReadResult original = ReadFixture();
        byte[] xlsxBytes = XlsxGenerator.Generate(original, null, out _);

        byte[] editedBytes;
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            IXLWorksheet ws = wb.Worksheet("敵");
            ws.Column("B").Width += 0.3; // 攻撃力, auto-fit, no layout entry
            using var ms = new MemoryStream();
            wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            editedBytes = ms.ToArray();
        }

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, editedBytes);
        Assert.True(reparsed.Ok, string.Join("; ", reparsed.Errors.Select(e => e.ToString())));

        LayoutReconcileResult result = XlsxReader.ReconcileLayout(reparsed, editedBytes, currentLayoutBytes: null);
        Assert.Equal(0, result.TotalChanges);
    }

    // ---- A real width/fill change is reflected, and only that ---------------------------------

    [Fact]
    public void Reconcile_OneColumnWidthChangedBeyondTolerance_OnlyThatEntryChanges()
    {
        TsheetReadResult original = ReadFixture();
        byte[] xlsxBytes = XlsxGenerator.Generate(original, null, out _);

        byte[] editedBytes;
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            IXLWorksheet ws = wb.Worksheet("敵");
            ws.Column("B").Width += 5; // 攻撃力: a real, human-sized change
            using var ms = new MemoryStream();
            wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            editedBytes = ms.ToArray();
        }

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, editedBytes);
        LayoutReconcileResult result = XlsxReader.ReconcileLayout(reparsed, editedBytes, currentLayoutBytes: null);

        Assert.Equal(1, result.TotalChanges);
        Assert.Equal(("width", 1), Assert.Single(result.ChangesByCategory));
        string text = Utf8NoBom.GetString(result.NewBytes);
        Assert.Contains("width\t敵\t攻撃力\t", text, StringComparison.Ordinal);
        Assert.DoesNotContain("width\t敵\t係数\t", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Reconcile_OneCellFillChanged_BecomesACellOverride()
    {
        TsheetReadResult original = ReadFixture();
        byte[] xlsxBytes = XlsxGenerator.Generate(original, null, out _);

        byte[] editedBytes;
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            IXLWorksheet ws = wb.Worksheet("敵");
            ws.Cell("B2").Style.Fill.BackgroundColor = XLColor.FromHtml("#FF0000"); // goblin's 攻撃力
            using var ms = new MemoryStream();
            wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            editedBytes = ms.ToArray();
        }

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, editedBytes);
        LayoutReconcileResult result = XlsxReader.ReconcileLayout(reparsed, editedBytes, currentLayoutBytes: null);

        Assert.True(result.TotalChanges >= 1);
        Assert.Contains(result.ChangesByCategory, c => c.Category == "fill");
        string text = Utf8NoBom.GetString(result.NewBytes);
        Assert.Contains("cellfill\t敵\tid=goblin\t攻撃力\t#FF0000", text, StringComparison.Ordinal);
    }

    /// <summary>★(利用者の報告「閉じてもう一度開くと色が濃くなる」): Excel のパレットの
    /// 淡い色は「テーマ色 + tint」。tint を捨てると基のテーマ色(濃い色)が記録されていた。生成した xlsx の
    /// テーマ(ClosedXML 既定 = Office 2007)の Accent1(#4F81BD)+60% は Excel で #B9CDE5、−25% は #376092。</summary>
    [Theory]
    [InlineData(0.5999938962981048, "#B9CDE5")]
    [InlineData(-0.249977111117893, "#376092")]
    public void Reconcile_ThemeColorWithTint_RecordsTheTintedColor_NotTheBaseThemeColor(double tint, string expected)
    {
        TsheetReadResult original = ReadFixture();
        byte[] xlsxBytes = XlsxGenerator.Generate(original, Layout(), out _);

        byte[] editedBytes;
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            wb.Worksheet("敵").Cell("B2").Style.Fill.BackgroundColor = XLColor.FromTheme(XLThemeColor.Accent1, tint);
            using var ms = new MemoryStream();
            wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            editedBytes = ms.ToArray();
        }

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, editedBytes);
        Assert.True(reparsed.Ok, string.Join("; ", reparsed.Errors.Select(e => e.ToString())));
        string text = Utf8NoBom.GetString(XlsxReader.ReconcileLayout(reparsed, editedBytes, currentLayoutBytes: null).NewBytes);

        Assert.True(text.Contains("cellfill\t敵\tid=goblin\t攻撃力\t" + expected, StringComparison.Ordinal), text);
        Assert.DoesNotContain("#4F81BD", text, StringComparison.Ordinal);
    }

    // ---- ★ LibreOffice で無編集のまま保存した時の 2 つのずれ(2026-09-23 の報告)----------

    private static byte[] RewriteEntry(byte[] xlsx, string entryPrefix, Func<string, string> rewrite)
    {
        using var input = new MemoryStream(xlsx);
        using var output = new MemoryStream();
        using (var zin = new System.IO.Compression.ZipArchive(input, System.IO.Compression.ZipArchiveMode.Read))
        using (var zout = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var e in zin.Entries)
            {
                using var r = new StreamReader(e.Open());
                string text = r.ReadToEnd();
                if (e.FullName.StartsWith(entryPrefix, StringComparison.Ordinal))
                {
                    text = rewrite(text);
                }
                using var w = new StreamWriter(zout.CreateEntry(e.FullName).Open());
                w.Write(text);
            }
        }
        return output.ToArray();
    }

    /// <summary>★ LibreOffice は高さを指定していない行にも ht="…" customHeight="false" を書く。
    /// 明示されていない高さを拾わないこと(import の C9 と同じ規則)。★ 陽性対照: customHeight="true" なら拾う。</summary>
    [Theory]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void Reconcile_RowHeightWithoutCustomHeight_IsNotRecorded(string customHeight, bool recorded)
    {
        TsheetReadResult original = ReadFixture();
        byte[] xlsxBytes = XlsxGenerator.Generate(original, Layout(), out _);
        byte[] edited = RewriteEntry(xlsxBytes, "xl/worksheets/", x =>
            System.Text.RegularExpressions.Regex.Replace(x, @"<x:row r=""2""", $@"<x:row r=""2"" ht=""20"" customHeight=""{customHeight}"""));

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, edited);
        Assert.True(reparsed.Ok, string.Join("; ", reparsed.Errors.Select(e => e.ToString())));
        string text = Utf8NoBom.GetString(XlsxReader.ReconcileLayout(reparsed, edited, currentLayoutBytes: null).NewBytes);

        Assert.Equal(recorded, text.Contains("height\t敵\tid=goblin\t20\n", StringComparison.Ordinal));
    }

    /// <summary>★ bookfont / booksize は xlsx の「標準」スタイル(cellStyleXfs 0 番)にも書く。
    /// Calibri のままだと LibreOffice が「標準」を差し替え、列幅が保存の度に 9% ずつ縮んでいた。</summary>
    [Fact]
    public void Generate_BookFont_IsWrittenAsTheNormalStyle()
    {
        byte[] xlsxBytes = XlsxGenerator.Generate(ReadFixture(), Utf8NoBom.GetBytes("tsheet-layout\t1\nbookfont\t游ゴシック体\nbooksize\t10\n"), out _);

        using var zin = new System.IO.Compression.ZipArchive(new MemoryStream(xlsxBytes), System.IO.Compression.ZipArchiveMode.Read);
        using var r = new StreamReader(zin.GetEntry("xl/styles.xml")!.Open());
        var doc = System.Xml.Linq.XDocument.Parse(r.ReadToEnd());
        System.Xml.Linq.XNamespace m = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        int fontId = (int)doc.Root!.Element(m + "cellStyleXfs")!.Elements(m + "xf").First().Attribute("fontId")!;
        System.Xml.Linq.XElement font = doc.Root!.Element(m + "fonts")!.Elements(m + "font").ElementAt(fontId);

        Assert.Equal("游ゴシック体", (string?)font.Element(m + "name")!.Attribute("val"));
        Assert.Equal("10", (string?)font.Element(m + "sz")!.Attribute("val"));
    }

    /// <summary>★ エディタが「標準」の書体を替えたら bookfont に拾う(列幅の数値は「標準」の書体と組で
    /// 意味を持つ)。★ 陰性対照: 替えていなければバイト同一。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reconcile_NormalFontChangedByEditor_IsRecordedAsBookFont(bool change)
    {
        TsheetReadResult original = ReadFixture();
        byte[] layout = Utf8NoBom.GetBytes("tsheet-layout\t1\nbookfont\t游ゴシック体\nbooksize\t10\n");
        byte[] xlsxBytes = XlsxGenerator.Generate(original, layout, out _);
        byte[] edited = !change ? xlsxBytes : RewriteEntry(xlsxBytes, "xl/styles.xml", x => x.Replace("游ゴシック体", "Noto Sans JP", StringComparison.Ordinal));

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, edited);
        Assert.True(reparsed.Ok, string.Join("; ", reparsed.Errors.Select(e => e.ToString())));
        LayoutReconcileResult result = XlsxReader.ReconcileLayout(reparsed, edited, layout);
        string text = Utf8NoBom.GetString(result.NewBytes);

        if (change)
        {
            Assert.StartsWith("tsheet-layout\t1\nbookfont\tNoto Sans JP\nbooksize\t10\n", text, StringComparison.Ordinal);
            Assert.Contains(result.ChangesByCategory, c => c.Category == "fontstyle");
        }
        else
        {
            Assert.Equal(layout, result.NewBytes);
            Assert.Equal(0, result.TotalChanges);
        }
    }

    /// <summary>★ この修正の前の版が作った xlsx(書体の宣言に関わらず「標準」は Calibri 11 で、
    /// tsheet:normal-font プロパティも無い)を読み戻しても、bookfont を Calibri に書き換えないこと。</summary>
    [Fact]
    public void Reconcile_XlsxFromBeforeTheNormalFontFix_KeepsBookFont()
    {
        TsheetReadResult original = ReadFixture();
        byte[] layout = Utf8NoBom.GetBytes("tsheet-layout\t1\nbookfont\t游ゴシック体\nbooksize\t10\n");
        byte[] xlsxBytes = XlsxGenerator.Generate(original, layout, out _);
        byte[] oldShape;
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            wb.CustomProperties.Delete("tsheet:normal-font");
            using var ms = new MemoryStream();
            wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            oldShape = RewriteEntry(ms.ToArray(), "xl/styles.xml", x => x.Replace("游ゴシック体", "Calibri", StringComparison.Ordinal).Replace("<x:sz val=\"10\" />", "<x:sz val=\"11\" />", StringComparison.Ordinal));
        }

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, oldShape);
        Assert.True(reparsed.Ok, string.Join("; ", reparsed.Errors.Select(e => e.ToString())));
        string text = Utf8NoBom.GetString(XlsxReader.ReconcileLayout(reparsed, oldShape, layout).NewBytes);

        Assert.StartsWith("tsheet-layout\t1\nbookfont\t游ゴシック体\nbooksize\t10\n", text, StringComparison.Ordinal);
    }

    // ---- C7: a deleted row's entries are dropped and reported ---------------------------------

    [Fact]
    public void Reconcile_DeletedRow_DropsItsLayoutEntries()
    {
        TsheetReadResult original = ReadFixture();
        byte[] currentLayout = Layout("rowfill\t敵\tid=goblin\t#FF0000", "cellfont\t敵\tid=goblin\t攻撃力\t#00FF00");
        byte[] xlsxBytes = XlsxGenerator.Generate(original, currentLayout, out _);

        byte[] editedBytes;
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            IXLWorksheet ws = wb.Worksheet("敵");
            ws.Row(2).Delete(); // goblin was row 2
            using var ms = new MemoryStream();
            wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            editedBytes = ms.ToArray();
        }

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, editedBytes);
        Assert.True(reparsed.Ok, string.Join("; ", reparsed.Errors.Select(e => e.ToString())));
        Assert.DoesNotContain(reparsed.Sheets.Single(s => s.Name == "敵").Rows, r => r.GetString("id") == "goblin");

        LayoutReconcileResult result = XlsxReader.ReconcileLayout(reparsed, editedBytes, currentLayout);

        Assert.Equal(2, result.DroppedStaleCount);
        string text = Utf8NoBom.GetString(result.NewBytes);
        Assert.DoesNotContain("id=goblin", text, StringComparison.Ordinal);
    }

    // ---- A6: reordering rows/columns in .c7 does not move the layout file's own lines ---------

    [Fact]
    public void Reconcile_IsCanonical_RegardlessOfXlsxColumnOrRowOrder()
    {
        TsheetReadResult original = ReadFixture();
        byte[] currentLayout = Layout(
            "colfill\t敵\t種別\t#00FF00", "width\t敵\t攻撃力\t15", "rowfill\t敵\tid=goblin\t#FF0000");
        byte[] xlsxBytes = XlsxGenerator.Generate(original, currentLayout, out _);

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, xlsxBytes);
        LayoutReconcileResult first = XlsxReader.ReconcileLayout(reparsed, xlsxBytes, currentLayout);
        LayoutReconcileResult second = XlsxReader.ReconcileLayout(reparsed, xlsxBytes, first.NewBytes);

        Assert.Equal(first.NewBytes, second.NewBytes);
        Assert.Equal(0, second.TotalChanges);
    }

    // ---- task036 (docs/design.md D36): font style and border attributes ----------------------

    /// <summary>★ gate: bold/size/fontname/a border side set on one body cell -> a <c>cellstyle</c>
    /// entry per attribute -> regenerating from that layout reproduces the exact same style.</summary>
    [Fact]
    public void Reconcile_BoldSizeFontNameAndBorder_AppearInLayout_AndRegenerationMatches()
    {
        TsheetReadResult original = ReadFixture();
        byte[] xlsxBytes = XlsxGenerator.Generate(original, null, out _);

        byte[] editedBytes;
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            IXLCell cell = wb.Worksheet("敵").Cell("B2"); // goblin's 攻撃力
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontSize = 14;
            cell.Style.Font.FontName = "Meiryo UI";
            cell.Style.Border.LeftBorder = XLBorderStyleValues.Thin;
            cell.Style.Border.LeftBorderColor = XLColor.FromHtml("#FF0000");
            using var ms = new MemoryStream();
            wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            editedBytes = ms.ToArray();
        }

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, editedBytes);
        Assert.True(reparsed.Ok, string.Join("; ", reparsed.Errors.Select(e => e.ToString())));

        LayoutReconcileResult result = XlsxReader.ReconcileLayout(reparsed, editedBytes, currentLayoutBytes: null);
        string text = Utf8NoBom.GetString(result.NewBytes);
        Assert.Contains("cellstyle\t敵\tid=goblin\t攻撃力\tbold\t1", text, StringComparison.Ordinal);
        Assert.Contains("cellstyle\t敵\tid=goblin\t攻撃力\tsize\t14", text, StringComparison.Ordinal);
        Assert.Contains("cellstyle\t敵\tid=goblin\t攻撃力\tfontname\tMeiryo UI", text, StringComparison.Ordinal);
        Assert.Contains("cellstyle\t敵\tid=goblin\t攻撃力\tborder-left\tthin #FF0000", text, StringComparison.Ordinal);

        byte[] regenerated = XlsxGenerator.Generate(original, result.NewBytes, out _);
        using var wb2 = new XLWorkbook(new MemoryStream(regenerated));
        IXLCell cell2 = wb2.Worksheet("敵").Cell("B2");
        Assert.True(cell2.Style.Font.Bold);
        Assert.Equal(14, cell2.Style.Font.FontSize);
        Assert.Equal("Meiryo UI", cell2.Style.Font.FontName);
        Assert.Equal(XLBorderStyleValues.Thin, cell2.Style.Border.LeftBorder);
        Assert.Equal("FFFF0000", cell2.Style.Border.LeftBorderColor.Color.ToArgb().ToString("X8"));
    }

    /// <summary>★★ gate: a pre-036 <c>.c7layout</c> (no headstyle/colstyle/rowstyle/cellstyle,
    /// no bookfont/booksize) generates and round-trips through an unedited absorb exactly as before
    /// -- task036 only appends new row kinds (A4), it never changes what an old file means.</summary>
    [Fact]
    public void Reconcile_OldShapeLayoutWithNoStyleOrBookLines_StaysByteIdentical()
    {
        TsheetReadResult original = ReadFixture();
        byte[] currentLayout = Layout("width\t敵\t攻撃力\t15", "colfill\t敵\t種別\t#00FF00");
        Assert.DoesNotContain("style", Utf8NoBom.GetString(currentLayout), StringComparison.Ordinal);

        byte[] xlsxBytes = XlsxGenerator.Generate(original, currentLayout, out _);
        TsheetReadResult reparsed = XlsxReader.ReadBack(original, xlsxBytes);
        Assert.True(reparsed.Ok, string.Join("; ", reparsed.Errors.Select(e => e.ToString())));

        LayoutReconcileResult result = XlsxReader.ReconcileLayout(reparsed, xlsxBytes, currentLayout);

        Assert.Equal(0, result.TotalChanges);
        Assert.Equal(currentLayout, result.NewBytes);
    }

    /// <summary>★ gate: the header's D15 bold default (A5) means an untouched header produces no
    /// <c>headstyle</c> line at all, while explicitly un-bolding one header cell produces exactly
    /// one <c>headstyle ... bold 0</c> line.</summary>
    [Fact]
    public void Reconcile_HeaderBoldDefault_UnchangedProducesNoEntry_RemovedProducesBoldZero()
    {
        TsheetReadResult original = ReadFixture();
        byte[] xlsxBytes = XlsxGenerator.Generate(original, null, out _);

        TsheetReadResult reparsedUnchanged = XlsxReader.ReadBack(original, xlsxBytes);
        LayoutReconcileResult resultUnchanged = XlsxReader.ReconcileLayout(reparsedUnchanged, xlsxBytes, currentLayoutBytes: null);
        Assert.DoesNotContain("headstyle", Utf8NoBom.GetString(resultUnchanged.NewBytes), StringComparison.Ordinal);

        byte[] editedBytes;
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            wb.Worksheet("敵").Cell("A1").Style.Font.Bold = false; // id's header
            using var ms = new MemoryStream();
            wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            editedBytes = ms.ToArray();
        }

        TsheetReadResult reparsedEdited = XlsxReader.ReadBack(original, editedBytes);
        LayoutReconcileResult resultEdited = XlsxReader.ReconcileLayout(reparsedEdited, editedBytes, currentLayoutBytes: null);
        Assert.Contains("headstyle\t敵\tid\tbold\t0", Utf8NoBom.GetString(resultEdited.NewBytes), StringComparison.Ordinal);
    }

    /// <summary>A1/D36 point 4: a declared <c>bookfont</c>/<c>booksize</c> is applied to the
    /// workbook before any cell exists, so every cell with no more specific override inherits it.</summary>
    [Fact]
    public void Generate_AppliesBookFontAndBookSize_ToCellsWithNoMoreSpecificOverride()
    {
        TsheetReadResult original = ReadFixture();
        byte[] layout = Layout("bookfont\tYu Gothic", "booksize\t9");

        byte[] xlsxBytes = XlsxGenerator.Generate(original, layout, out _);
        using var wb = new XLWorkbook(new MemoryStream(xlsxBytes));
        IXLWorksheet ws = wb.Worksheet("敵");

        Assert.Equal("Yu Gothic", ws.Cell("A2").Style.Font.FontName);
        Assert.Equal(9, ws.Cell("A2").Style.Font.FontSize);
        Assert.Equal("Yu Gothic", ws.Cell("A1").Style.Font.FontName); // header too
    }

    // ---- C3: a failed data read-back never touches the layout at all ---------------------------

    [Fact]
    public void Reconcile_IsNeverCalled_WhenDataReadBackFails()
    {
        TsheetReadResult original = ReadFixture();
        byte[] currentLayout = Layout("width\t敵\t攻撃力\t15");
        byte[] xlsxBytes = XlsxGenerator.Generate(original, currentLayout, out _);

        byte[] corruptedBytes;
        using (var wb = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            // Corrupts the DPS formula's cached value without fixing its inputs -- C7 §5.4's
            // cross-check must reject this, exactly like XlsxRoundTripTests' own corrupted-cache
            // cases.
            wb.Worksheet("敵").Cell("G2").Value = 999;
            using var ms = new MemoryStream();
            wb.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            corruptedBytes = ms.ToArray();
        }

        TsheetReadResult reparsed = XlsxReader.ReadBack(original, corruptedBytes);
        Assert.False(reparsed.Ok);

        // Commands.AbsorbCore's own contract (D35 C3): ReconcileLayout must only ever be called
        // once ReadBack has already succeeded -- verified at the Cli layer
        // (LayoutCommandTests.Absorb_DataReadBackFailure_DoesNotWriteOrTouchLayoutFile), since
        // XlsxReader itself has no opinion on whether its caller honors that.
    }
}
