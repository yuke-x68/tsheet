using System.Text;
using ClosedXML.Excel;
using Tsheet.Xlsx;

namespace Tsheet.Cli.Tests;

/// <summary>
/// task035 (docs/design.md D35, handoff/035-to-design.md): CLI-level wiring for the
/// <c>.c7layout</c> sidecar -- <c>xlsx</c>/<c>absorb</c> actually reading and writing the file at
/// the right path, reporting on stderr, and (C3) never touching it when the data read-back itself
/// failed. The underlying generation/reconciliation logic itself is tested directly against
/// XlsxGenerator/XlsxReader in tests/Tsheet.Xlsx.Tests/LayoutTests.cs; this file only checks that
/// Commands.cs actually calls it, at the right time, with the right path.
/// </summary>
public sealed class LayoutCommandTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>D35 C3: a failed absorb (here, a corrupted formula cache -- the same shape
    /// XlsxAbsorbTests already uses for "fails and leaves the text untouched") must never write or
    /// modify the layout file, even when one already exists.</summary>
    [Fact]
    public void Absorb_DataReadBackFailure_DoesNotWriteOrTouchLayoutFile()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string layoutPath = LayoutPaths.SiblingPath(file);
        byte[] preexistingLayout = Utf8NoBom.GetBytes("tsheet-layout\t1\nwidth\t敵\t攻撃力\t15\n");
        File.WriteAllBytes(layoutPath, preexistingLayout);
        DateTime mtimeBefore = File.GetLastWriteTimeUtc(layoutPath);

        (int xlsxExit, _, _) = CliRunner.Run("xlsx", file);
        Assert.Equal(0, xlsxExit);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");

        using (var wb = new XLWorkbook(xlsxPath))
        {
            // Corrupts goblin's DPS cached value (2.5 -> 999) without touching its inputs, so C7
            // §5.4's cross-check rejects the absorb -- same shape XlsxAbsorbTests already uses.
            wb.Worksheet("敵").Cell("G2").Value = 999;
            wb.SaveAs(xlsxPath);
        }

        (int absorbExit, _, string stderr) = CliRunner.Run("absorb", file);
        Assert.Equal(1, absorbExit);
        Assert.Contains("Evaluation", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("layout", stderr, StringComparison.Ordinal);

        Assert.Equal(preexistingLayout, File.ReadAllBytes(layoutPath));
        Assert.Equal(mtimeBefore, File.GetLastWriteTimeUtc(layoutPath));
    }

    /// <summary>★(task035 受理時): 塗りを当てると値の無いセルにも書式だけの &lt;c&gt; ができる。
    /// それを「書かれた空文字列」と読むと、無編集の往復で \N が "" に化ける(int 列なら読み戻しが落ちる。
    /// 実データ 3 冊中 2 冊で実測)。boss の 備考 は \N —— 行ごと塗っても無編集なら本文はバイト同一。</summary>
    [Fact]
    public void XlsxThenAbsorb_RowFillOverMissingField_KeepsMissing()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] before = File.ReadAllBytes(file);
        File.WriteAllBytes(LayoutPaths.SiblingPath(file), Utf8NoBom.GetBytes("tsheet-layout\t1\nrowfill\t敵\tid=boss\t#FF0000\n"));

        (int xlsxExit, _, _) = CliRunner.Run("xlsx", file);
        Assert.Equal(0, xlsxExit);
        (int absorbExit, _, string absorbErr) = CliRunner.Run("absorb", file);
        Assert.True(absorbExit == 0, absorbErr);

        Assert.Equal(before, File.ReadAllBytes(file));
    }

    /// <summary>D35 C1/C8: `xlsx` applies an existing layout file and (C6-adjacent) a clean
    /// `absorb` with no edits leaves it byte-identical; an edit beyond tolerance is reflected and
    /// reported on stderr in the `layout: N change(s) -- ...` shape.</summary>
    [Fact]
    public void XlsxThenAbsorb_AppliesLayoutOnGeneration_AndReportsChangesOnAbsorb()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string layoutPath = LayoutPaths.SiblingPath(file);
        File.WriteAllBytes(layoutPath, Utf8NoBom.GetBytes("tsheet-layout\t1\nwidth\t敵\t攻撃力\t15\n"));

        (int xlsxExit, string xlsxStdout, string xlsxErr) = CliRunner.Run("xlsx", file);
        Assert.Equal(0, xlsxExit);
        Assert.Equal(string.Empty, xlsxErr);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");

        using (var wb = new XLWorkbook(xlsxPath))
        {
            Assert.Equal(15, wb.Worksheet("敵").Column("B").Width);
        }

        (int cleanAbsorbExit, _, string cleanAbsorbErr) = CliRunner.Run("absorb", file);
        Assert.Equal(0, cleanAbsorbExit);
        Assert.DoesNotContain("layout:", cleanAbsorbErr, StringComparison.Ordinal);

        using (var wb = new XLWorkbook(xlsxPath))
        {
            wb.Worksheet("敵").Column("B").Width = 30; // a real, human-sized change
            wb.SaveAs(xlsxPath, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        }

        (int editedAbsorbExit, _, string editedAbsorbErr) = CliRunner.Run("absorb", file);
        Assert.Equal(0, editedAbsorbExit);
        Assert.Contains("layout: 1 change(s) -- width 1", editedAbsorbErr, StringComparison.Ordinal);

        string layoutText = Utf8NoBom.GetString(File.ReadAllBytes(layoutPath));
        Assert.Contains("width\t敵\t攻撃力\t30", layoutText, StringComparison.Ordinal);
    }

    /// <summary>D35 C11: a layout file with one corrupted line still lets `xlsx` generate
    /// normally -- the bad line is reported by number, and every other entry still applies.</summary>
    [Fact]
    public void Xlsx_CorruptLayoutLine_IsReportedOnStderr_GenerationStillSucceeds()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string layoutPath = LayoutPaths.SiblingPath(file);
        File.WriteAllBytes(layoutPath, Utf8NoBom.GetBytes("tsheet-layout\t1\nbogus\nzoom\t敵\t85\n"));

        (int exitCode, string stdout, string stderr) = CliRunner.Run("xlsx", file);
        Assert.Equal(0, exitCode);
        Assert.Contains($"layout: {layoutPath}:2:", stderr, StringComparison.Ordinal);

        using var wb = new XLWorkbook(Path.ChangeExtension(file, ".xlsx"));
        Assert.Equal(85, wb.Worksheet("敵").SheetView.ZoomScale);
    }

    /// <summary>D35 C7: a deleted row's layout entries are dropped when the layout file is next
    /// rewritten, and the drop is reported on stderr, not silent.</summary>
    [Fact]
    public void Absorb_DeletedRow_DropsLayoutEntries_AndReportsTheCount()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string layoutPath = LayoutPaths.SiblingPath(file);
        File.WriteAllBytes(layoutPath, Utf8NoBom.GetBytes("tsheet-layout\t1\nrowfill\t敵\tid=goblin\t#FF0000\n"));

        (int xlsxExit, _, _) = CliRunner.Run("xlsx", file);
        Assert.Equal(0, xlsxExit);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");

        using (var wb = new XLWorkbook(xlsxPath))
        {
            wb.Worksheet("敵").Row(2).Delete(); // goblin
            wb.SaveAs(xlsxPath, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        }

        (int absorbExit, _, string stderr) = CliRunner.Run("absorb", file);
        Assert.Equal(0, absorbExit);
        Assert.Contains($"layout: 1 stale entry(ies) in '{layoutPath}' dropped", stderr, StringComparison.Ordinal);

        string layoutText = Utf8NoBom.GetString(File.ReadAllBytes(layoutPath));
        Assert.DoesNotContain("goblin", layoutText, StringComparison.Ordinal);
    }

    /// <summary>D35 C9: a from-scratch ClosedXML workbook (never touched by tsheet) carrying
    /// customWidth, customHeight, a fill color, a font color, a frozen pane, and a non-default
    /// zoom -- `import` must carry every one of them into the sibling <c>.c7layout</c> file.</summary>
    [Fact]
    public void Import_ClosedXmlWorkbookWithFullLayout_ProducesExpectedLayoutFile()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");

        using (var wb = new XLWorkbook())
        {
            IXLWorksheet ws = wb.Worksheets.Add("data");
            ws.Cell(1, 1).Value = "id";
            ws.Cell(1, 2).Value = "amount";
            ws.Cell(2, 1).Value = "a1"; ws.Cell(2, 2).Value = 10;
            ws.Cell(3, 1).Value = "a2"; ws.Cell(3, 2).Value = 20;

            ws.Column(2).Width = 25; // customWidth
            ws.Row(2).Height = 30;   // customHeight, on a1's row
            ws.Cell(2, 2).Style.Fill.BackgroundColor = XLColor.FromHtml("#FF0000");
            ws.Cell(2, 2).Style.Font.FontColor = XLColor.FromHtml("#0000FF");
            ws.SheetView.Freeze(1, 1);
            ws.SheetView.ZoomScale = 85;

            wb.SaveAs(xlsxPath);
        }

        string outPath = dir.FilePath("out.c7");
        (int exitCode, _, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        string layoutPath = LayoutPaths.SiblingPath(outPath);
        Assert.True(File.Exists(layoutPath));
        string layoutText = Utf8NoBom.GetString(File.ReadAllBytes(layoutPath));

        Assert.Contains("zoom\tdata\t85", layoutText, StringComparison.Ordinal);
        Assert.Contains("freeze\tdata\t1\t1", layoutText, StringComparison.Ordinal);
        Assert.Contains("width\tdata\tamount\t25", layoutText, StringComparison.Ordinal);
        Assert.Contains("height\tdata\tid=a1\t30", layoutText, StringComparison.Ordinal);
        Assert.Contains("cellfill\tdata\tid=a1\tamount\t#FF0000", layoutText, StringComparison.Ordinal);
        Assert.Contains("cellfont\tdata\tid=a1\tamount\t#0000FF", layoutText, StringComparison.Ordinal);
    }
}
