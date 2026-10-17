using Tsheet.Core;
using Tsheet.Xlsx;

namespace Tsheet.Cli.Tests;

/// <summary>task009's completion criteria for the <c>import</c> command (D10): every xlsx fixture
/// here is built directly with ClosedXML (<see cref="ImportFixtures"/>), never through
/// <c>Tsheet.Xlsx.XlsxGenerator</c>, so these genuinely exercise "a tsheet-foreign xlsx" rather than
/// tsheet's own round trip.</summary>
public sealed class ImportCommandTests
{
    [Fact]
    public void Import_ProducesFileThatPassesCheckAndFmtCheck()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.PlainTypedTable());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.True(File.Exists(outPath));

        (int checkExit, _, string checkErr) = CliRunner.Run("check", outPath);
        Assert.Equal(0, checkExit);
        Assert.Equal(string.Empty, checkErr);

        // fmt --check: the file import wrote must already be canonical (C7 section 4.1), not just
        // parseable.
        (int fmtExit, _, string fmtErr) = CliRunner.Run("fmt", outPath, "--check");
        Assert.Equal(0, fmtExit);
        Assert.Equal(string.Empty, fmtErr);
    }

    [Fact]
    public void Import_InfersIntFixedDateStr()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.PlainTypedTable());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);
        Assert.Equal("商品", sheet.Name);

        Assert.Equal("str", Col(sheet, "id").Type.ToSpec());
        Assert.Equal("int", Col(sheet, "数量").Type.ToSpec());
        Assert.Equal("fixed(2)", Col(sheet, "単価").Type.ToSpec());
        Assert.Equal("date", Col(sheet, "発売日").Type.ToSpec());

        TsheetRow apple = sheet.Rows.Single(r => r.GetString("id") == "apple");
        Assert.Equal(10L, apple.GetInt("数量"));
        Assert.Equal(120.50m, apple.GetFixed("単価"));
        Assert.Equal(new DateOnly(2024, 1, 15), apple.GetDate("発売日"));
    }

    [Fact]
    public void Import_FewDistinctValues_NeverBecomesEnum()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.FewDistinctValuesNoValidation());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);

        // A2: three rows, only two distinct values ("normal" x2, "boss" x1) -- still str, never
        // enum, since these are observed values, not a declared input rule.
        Assert.Equal("str", Col(sheet, "種別").Type.ToSpec());
        Assert.DoesNotContain("enum(", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_DataValidationListBecomesEnum()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.DataValidationListBecomesEnum());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);

        ColumnType type = Col(sheet, "種別").Type;
        Assert.Equal(ColumnTypeKind.Enum, type.Kind);
        Assert.Equal(new[] { "normal", "boss" }, type.EnumValues);

        // B4: the report names the column and explains the type came from the source file's own
        // data-validation list, not from observed values.
        Assert.Contains("種別", stdout, StringComparison.Ordinal);
        Assert.Contains("data-validation", stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Import_UniformFormulaColumn_FoldsToColumnFormula_NoExceptions()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.UniformFormulaColumn());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);

        TsheetColumn subtotal = Col(sheet, "小計");
        Assert.True(subtotal.IsFormula);
        Assert.Equal("[@数量]*[@単価]", subtotal.Formula);
        Assert.Empty(result.ExceptionSections);

        (int checkExit, _, string checkErr) = CliRunner.Run("check", outPath);
        Assert.Equal(0, checkExit);
        Assert.Equal(string.Empty, checkErr);
    }

    [Fact]
    public void Import_OneDifferingFormulaCell_BecomesException()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.OneDifferingFormulaCell());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);

        TsheetColumn subtotal = Col(sheet, "小計");
        Assert.True(subtotal.IsFormula);
        Assert.Equal("[@数量]*[@単価]", subtotal.Formula); // majority (2 of 3 rows) wins

        TsheetExceptionSection exceptions = Assert.Single(result.ExceptionSections);
        TsheetExceptionEntry entry = Assert.Single(exceptions.Entries);
        Assert.Equal("a2", entry.Key["id"]);
        Assert.Equal("小計", entry.Column);
        Assert.Equal("[@数量]*[@単価]*2", entry.Formula);
    }

    /// <summary>task022 B3 / task027: import declares the latest C7 version in every section's
    /// front matter -- and, since an imported exception entry's key is always built from a row
    /// import just read off the same sheet (task018 A1/D20), the output still passes `check`
    /// under the v1.5 rule that an exception entry's key must resolve to an existing row (a later
    /// bump that adds no new front-matter vocabulary changes nothing here, so this is still
    /// exactly what task018 B3 already proved, just at whatever the current version is -- per
    /// task027's handoff note, the version-in-test-name form does not scale across bumps, so this
    /// asserts against <see cref="AllowedFunctionsDocument.SupportedC7Version"/> instead of a
    /// literal).</summary>
    [Fact]
    public void Import_DeclaresLatestC7Version()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.OneDifferingFormulaCell());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        string text = File.ReadAllText(outPath);
        string expectedC7Line = $"c7: \"{AllowedFunctionsDocument.SupportedC7Version}\"";
        Assert.DoesNotContain("c7: \"1.5\"", text, StringComparison.Ordinal);
        int c7LineCount = text.Split('\n').Count(l => l.StartsWith("c7: ", StringComparison.Ordinal));
        Assert.True(c7LineCount >= 2, $"expected at least a table and an exceptions section, got:\n{text}");
        Assert.DoesNotContain(text.Split('\n'), l => l.StartsWith("c7: ", StringComparison.Ordinal) && l != expectedC7Line);

        (int checkExit, _, string checkErr) = CliRunner.Run("check", outPath);
        Assert.Equal(0, checkExit);
        Assert.Equal(string.Empty, checkErr);
    }

    [Fact]
    public void Import_FormulasOutsideV1Scope_DropsFormulaKeepsValue_ReportsOriginalText()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.FormulasOutsideV1Scope());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = result.Sheets.Single(s => s.Name == "計算");

        // Both z1 (SUMPRODUCT, disallowed function) and z2 (cross-sheet reference, out of v1
        // scope) must have lost their formula -- the column becomes a plain, typed data column
        // carrying the value the source file's own cache had.
        TsheetColumn z1 = Col(sheet, "z1");
        Assert.False(z1.IsFormula);
        Assert.Equal("int", z1.Type.ToSpec());
        TsheetRow rowA = sheet.Rows.Single(r => r.GetString("id") == "a");
        Assert.Equal(5L, rowA.GetInt("z1")); // SUMPRODUCT(1,2 . 1,2) = 1*1 + 2*2 = 5

        TsheetColumn z2 = Col(sheet, "z2");
        Assert.False(z2.IsFormula);
        Assert.Equal(99L, rowA.GetInt("z2"));

        // A5: the report carries the original formula text, verbatim, since the file itself no
        // longer does.
        Assert.Contains("SUMPRODUCT(B2:C2,B2:C2)", stdout, StringComparison.Ordinal);
        Assert.Contains("Other!A2", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_NoUniqueColumn_FallsBackToGrid_ReportsReasonAndKeyHint()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.NoUniqueColumn());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        Assert.DoesNotContain(result.Sheets, s => s.Name == "重複");
        Assert.Contains("重複", result.SkippedGridSections);

        Assert.Contains("--key", stdout, StringComparison.Ordinal);
    }

    /// <summary>task035 D35 C9: fill color and column width on a table sheet are no longer a
    /// dropped "loss" (root's task009 line still applies to merged cells and conditional
    /// formatting, which stay reported the old way) -- they are carried into the sibling
    /// <c>.c7layout</c> file instead. <c>.c7</c> itself still never carries any of this
    /// (unchanged: C7 §1's "書式を保存しない" line).</summary>
    [Fact]
    public void Import_AppearanceAndMergedCells_NotInFile_LayoutCarriesFillAndWidth_ReportHasTheRest()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.WithAppearanceAndMergedCells());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        string outText = File.ReadAllText(outPath);
        Assert.DoesNotContain("Yellow", outText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("merge", outText, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("merged cell", stdout, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("conditional formatting", stdout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cell fill color is not carried over", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("column width (", stdout, StringComparison.Ordinal);
        Assert.Matches(@"[\d,]+ item\(s\) written to the sibling \.c7layout file", stdout);

        string layoutPath = LayoutPaths.SiblingPath(outPath);
        Assert.True(File.Exists(layoutPath));
        string layoutText = File.ReadAllText(layoutPath);
        Assert.Contains("width\t商品\tnote\t40", layoutText, StringComparison.Ordinal);
        Assert.Contains("cellfill\t商品\tid=apple\t数量\t#FFFF00", layoutText, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_NothingDropped_ReportSaysSo_Explicitly()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.PlainTypedTable());
        string outPath = dir.FilePath("out.c7");
        string reportPath = dir.FilePath("report.json");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report", reportPath);
        Assert.Equal(0, exitCode);

        // B3: said outright on stdout, not left to an empty/absent section.
        Assert.Contains("Nothing was dropped", stdout, StringComparison.Ordinal);

        string json = File.ReadAllText(reportPath);
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("nothing_dropped").GetBoolean());
        Assert.Equal(0, doc.RootElement.GetProperty("losses").GetArrayLength());
    }

    [Fact]
    public void Import_ReportPath_WritesMachineReadableJson()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.FormulasOutsideV1Scope());
        string outPath = dir.FilePath("out.c7");
        string reportPath = dir.FilePath("report.json");

        (int exitCode, _, _) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report", reportPath);
        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(reportPath));

        string json = File.ReadAllText(reportPath);
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(json); // must not throw
        Assert.False(doc.RootElement.GetProperty("nothing_dropped").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("losses").GetArrayLength() >= 2);
        Assert.True(doc.RootElement.GetProperty("inferred_columns").GetArrayLength() > 0);
    }

    // ---- task010 A: the report stays readable when losses are numerous ----------------------

    [Fact]
    public void Import_ManyLosses_StdoutIsAggregated_FewLinesDespiteThousandsOfLosses()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.LargeAppearanceAndFormulaWorkbook());
        string outPath = dir.FilePath("out.c7");
        string reportPath = dir.FilePath("report.json");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report", reportPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        string json = File.ReadAllText(reportPath);
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(json);
        int totalLosses = doc.RootElement.GetProperty("losses").GetArrayLength();
        Assert.True(totalLosses >= 1000, $"expected at least 1,000 individual losses in the JSON detail, got {totalLosses}.");

        int stdoutLines = stdout.Split('\n').Length;
        Assert.True(stdoutLines < 100, $"expected the default aggregated stdout report to stay under 100 lines despite {totalLosses} losses, got {stdoutLines}.");

        // A5: even collapsed, what was dropped must still be nameable and countable from stdout.
        // task035 D35 C9: fill color and column width are carried into the layout file now, not
        // dropped. task036 D36: bold font joins them (this fixture's "bold" column is a colstyle
        // entry, one line, not a loss per row) -- SUMPRODUCT is the one thing this fixture still
        // drops.
        Assert.DoesNotContain("bold font", stdout, StringComparison.Ordinal);
        Assert.Contains("SUMPRODUCT", stdout, StringComparison.Ordinal);
        Assert.Matches(@"1,000 formula\(s\) dropped", stdout);
        Assert.Matches(@"[\d,]+ item\(s\) written to the sibling \.c7layout file", stdout);
    }

    [Fact]
    public void Import_DroppedFormulas_Aggregated_ShowsExamplesOnStdout_FullListInJson()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.LargeAppearanceAndFormulaWorkbook());
        string outPath = dir.FilePath("out.c7");
        string reportPath = dir.FilePath("report.json");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report", reportPath);
        Assert.Equal(0, exitCode);

        // A2: stdout (default, aggregated) still names the dropped function and shows a handful
        // of real original formulas, not just a bare count.
        Assert.Contains("outside allow list: SUMPRODUCT", stdout, StringComparison.Ordinal);
        Assert.Contains("e.g. big!D2: column 'bad', formula `=SUMPRODUCT(B2:B2,B2:B2)`", stdout, StringComparison.Ordinal);
        Assert.Contains("more; see --report-detail", stdout, StringComparison.Ordinal);

        // A4: the JSON always carries the full per-instance detail (every dropped formula, with
        // its original text), never just the aggregated counts.
        string json = File.ReadAllText(reportPath);
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(json);
        System.Text.Json.JsonElement losses = doc.RootElement.GetProperty("losses");
        int droppedFormulaCount = losses.EnumerateArray().Count(e => e.GetProperty("kind").GetString() == "DroppedFormula");
        Assert.Equal(1000, droppedFormulaCount);
        Assert.Contains(losses.EnumerateArray(), e =>
            e.GetProperty("kind").GetString() == "DroppedFormula" &&
            e.GetProperty("detail").GetString()!.Contains("SUMPRODUCT(B501:B501,B501:B501)", StringComparison.Ordinal));

        System.Text.Json.JsonElement summary = doc.RootElement.GetProperty("losses_summary");
        Assert.Contains(summary.EnumerateArray(), e =>
            e.GetProperty("kind").GetString() == "DroppedFormula" && e.GetProperty("count").GetInt32() == 1000);
    }

    [Fact]
    public void Import_ReportDetail_PrintsEveryLossIndividuallyOnStdout()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.LargeAppearanceAndFormulaWorkbook(rowCount: 20));
        string outPath = dir.FilePath("out.c7");

        (int aggExit, string aggStdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, aggExit);

        (int detailExit, string detailStdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report-detail");
        Assert.Equal(0, detailExit);

        // --report-detail must show substantially more lines than the aggregated default for the
        // same file (every one of the 20 dropped-formula instances individually, instead of the
        // aggregated view's 3-example cap).
        int aggLines = aggStdout.Split('\n').Length;
        int detailLines = detailStdout.Split('\n').Length;
        Assert.True(detailLines > aggLines + 10, $"expected --report-detail ({detailLines} lines) to be longer than the aggregated default ({aggLines} lines).");
        // task035 D35 C9 / task036 D36: fill color and bold font are both carried into the layout
        // file now, not a "loss" -- this fixture's bold column has no remaining loss to show.
        Assert.DoesNotContain("bold font", detailStdout, StringComparison.Ordinal);
    }

    // ---- task010 B: a mostly-literal column with a few formula cells -------------------------

    [Fact]
    public void Import_ValuePrimaryColumnWithFewFormulaCells_StaysValueColumn_FormulasMoveToExceptions()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.MixedValuePrimaryFormulaColumn());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);

        // B1's core claim: the column does NOT become formula-driven.
        TsheetColumn amount = Col(sheet, "amount");
        Assert.False(amount.IsFormula);

        // Every row -- formula or not -- keeps a real literal value; nothing was dropped to blank.
        Assert.Equal(20L, sheet.Rows.Single(r => r.GetString("id") == "a1").GetInt("amount"));
        Assert.Equal(30L, sheet.Rows.Single(r => r.GetString("id") == "a2").GetInt("amount")); // 3*10, from the formula's cached value
        Assert.Equal(40L, sheet.Rows.Single(r => r.GetString("id") == "a3").GetInt("amount"));
        Assert.Equal(50L, sheet.Rows.Single(r => r.GetString("id") == "a4").GetInt("amount")); // 5*10
        Assert.Equal(60L, sheet.Rows.Single(r => r.GetString("id") == "a5").GetInt("amount"));

        // The two formula cells' real formulas surface in the exceptions section instead of being
        // dropped -- this is what makes it not a "silent" drop even though the column stays plain.
        TsheetExceptionSection exceptions = Assert.Single(result.ExceptionSections);
        Assert.Equal(2, exceptions.Entries.Count);
        TsheetExceptionEntry a2Entry = exceptions.Entries.Single(e => e.Key["id"] == "a2");
        Assert.Equal("amount", a2Entry.Column);
        Assert.Equal("[@qty]*[@price]", a2Entry.Formula);

        // Nothing was silently dropped: no DroppedFormula loss exists for this column.
        Assert.DoesNotContain("DroppedFormula", stdout, StringComparison.Ordinal);

        (int checkExit, _, string checkErr) = CliRunner.Run("check", outPath);
        Assert.Equal(0, checkExit);
        Assert.Equal(string.Empty, checkErr);
    }

    [Fact]
    public void Import_FormulaMajorityColumn_BecomesFormulaColumn_LiteralRowsDroppedAndReported()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.MixedFormulaMajorityColumn());
        string outPath = dir.FilePath("out.c7");
        string reportPath = dir.FilePath("report.json");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report", reportPath);
        Assert.Equal(0, exitCode);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);

        // B3: 3 of 5 rows are formulas, a strict majority -- the column becomes formula-driven.
        TsheetColumn amount = Col(sheet, "amount");
        Assert.True(amount.IsFormula);
        Assert.Equal("[@qty]*[@price]", amount.Formula);

        // The 2 literal-value rows cannot live in a formula column's body -- dropped, and reported
        // (never silently, even though there are only 2 of them so stdout's aggregated view
        // collapses them to a count); the JSON detail still names the actual value that was lost.
        Assert.Contains("DroppedLiteralValue", stdout, StringComparison.Ordinal);
        Assert.Contains("literal value in formula-majority column 2", stdout, StringComparison.Ordinal);

        string json = File.ReadAllText(reportPath);
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Contains(doc.RootElement.GetProperty("losses").EnumerateArray(), e =>
            e.GetProperty("kind").GetString() == "DroppedLiteralValue" &&
            e.GetProperty("detail").GetString()!.Contains("999", StringComparison.Ordinal));

        // B3: the report says which way the split decision went.
        Assert.Contains("kept as a formula column", stdout, StringComparison.Ordinal);
    }

    // ---- task010 C: header row detection -------------------------------------------------------

    /// <summary>★ Replaces task010's automatic header-row scan, removed after measuring it on the
    /// real files: it rescued none of the 29 sheets there, and it can promote a fully-populated
    /// first data row into a header, which makes that row vanish from the output. A banner row now
    /// stops the sheet loudly -- it becomes a grid with a reason naming what is wrong -- and the
    /// human answers with --header-row: the same capability without the guess.</summary>
    [Fact]
    public void Import_HeaderNotOnFirstRow_FallsBackToGrid_AndHeaderRowOptionRescuesIt()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.HeaderOnSecondRow());

        string gridOut = dir.FilePath("grid.c7");
        (int gridExit, string gridStdout, _) = CliRunner.Run("import", xlsxPath, "-o", gridOut);
        Assert.Equal(0, gridExit);
        Assert.Contains("mode: grid", File.ReadAllText(gridOut), StringComparison.Ordinal);
        Assert.Contains("--header-row", gridStdout, StringComparison.Ordinal);

        string tableOut = dir.FilePath("table.c7");
        (int tableExit, _, string tableErr) = CliRunner.Run("import", xlsxPath, "-o", tableOut, "--header-row", "2");
        Assert.Equal(0, tableExit);
        Assert.Equal(string.Empty, tableErr);

        TsheetReadResult result = TsheetReadResult.Read(tableOut);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);
        Assert.Equal(new[] { "id", "val" }, sheet.Columns.Select(c => c.Name));
        Assert.Equal(2, sheet.Rows.Count);
        Assert.Equal(10L, sheet.Rows.Single(r => r.GetString("id") == "p1").GetInt("val"));
    }

    [Fact]
    public void Import_HeaderRowOption_WinsOverInference()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.HeaderRowNeedsExplicitOverride());
        string outPath = dir.FilePath("out.c7");

        // Without --header-row, row 1 (colX/colY) is itself a usable header, so inference stops
        // there -- it never even tries row 2, let alone picks it.
        (int defaultExit, _, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, defaultExit);
        TsheetReadResult defaultResult = TsheetReadResult.Read(outPath);
        Assert.True(defaultResult.Ok, string.Join("; ", defaultResult.Errors));
        Assert.Equal(new[] { "colX", "colY" }, defaultResult.Sheets.Single().Columns.Select(c => c.Name));

        // With --header-row 2, the human's choice wins: row 2 becomes the header instead.
        (int forcedExit, string forcedStdout, string forcedStderr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--header-row", "2");
        Assert.Equal(0, forcedExit);
        Assert.Equal(string.Empty, forcedStderr);
        TsheetReadResult forcedResult = TsheetReadResult.Read(outPath);
        Assert.True(forcedResult.Ok, string.Join("; ", forcedResult.Errors));
        TsheetSheet forcedSheet = Assert.Single(forcedResult.Sheets);
        Assert.Equal(new[] { "id", "val" }, forcedSheet.Columns.Select(c => c.Name));
        Assert.Equal(10L, forcedSheet.Rows.Single(r => r.GetString("id") == "s1").GetInt("val"));
        Assert.Contains("status: row 2", forcedStdout, StringComparison.Ordinal);
        Assert.Contains("forced by --header-row", forcedStdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Import_DuplicateHeaderNames_FallsBackToGrid_NeverRenames_NeverScansPastIt()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.DuplicateHeaderNames());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));

        // C3: falls back to a grid section -- never becomes a table with the duplicate name.
        Assert.DoesNotContain(result.Sheets, s => s.Name == "報酬テーブル");
        Assert.Contains("報酬テーブル", result.SkippedGridSections);

        // C3's failure mode this guards against: silently inventing a name to disambiguate
        // (e.g. "種別2_2", "種別2 (1)") instead of falling back. No such invented name may appear
        // anywhere in the output -- only the original, still-duplicated "種別2" text (inside the
        // preserved grid section) is allowed.
        string outText = File.ReadAllText(outPath);
        Assert.DoesNotContain("種別2_2", outText, StringComparison.Ordinal);
        Assert.DoesNotContain("種別2(1)", outText, StringComparison.Ordinal);
        Assert.DoesNotContain("種別2 (1)", outText, StringComparison.Ordinal);
        Assert.DoesNotContain("種別3", outText, StringComparison.Ordinal);

        // C4: grid-fallback guidance mentions both escape hatches.
        Assert.Contains("--key", stdout, StringComparison.Ordinal);
        Assert.Contains("--header-row", stdout, StringComparison.Ordinal);
    }

    // ---- task016 B: `--key` / `--header-row` per sheet (R11) -------------------------------------

    [Fact]
    public void Import_PerSheetCompositeKey_IsApplied()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.CompositeKeyNeeded());
        string outPath = dir.FilePath("out.c7");

        // Baseline: neither グループ nor 項目 is unique alone, so without --key this falls back
        // to a grid section -- confirms the composite key is actually needed here, not just
        // accepted alongside a key auto-detection would have found anyway.
        (int baseExit, _, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, baseExit);
        TsheetReadResult baseResult = TsheetReadResult.Read(outPath);
        Assert.True(baseResult.Ok, string.Join("; ", baseResult.Errors));
        Assert.Contains("プログラム構成", baseResult.SkippedGridSections);

        // B1: a sheet-qualified --key with a comma-separated column list becomes a composite key.
        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--key", "プログラム構成=グループ,項目");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = result.Sheets.Single(s => s.Name == "プログラム構成");
        Assert.Equal(new[] { "グループ", "項目" }, sheet.Key);
        Assert.Equal(3, sheet.Rows.Count);
    }

    [Fact]
    public void Import_PerSheetHeaderRow_AffectsOnlyThatSheet()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.TwoSheetsHeaderRowVariesBySheet());
        string outPath = dir.FilePath("out.c7");

        // Baseline: A (header at row 1) becomes a table; B (banner row 1) cannot and falls back
        // to a grid section.
        (int baseExit, _, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, baseExit);
        TsheetReadResult baseResult = TsheetReadResult.Read(outPath);
        Assert.True(baseResult.Ok, string.Join("; ", baseResult.Errors));
        Assert.Contains(baseResult.Sheets, s => s.Name == "A");
        Assert.Contains("B", baseResult.SkippedGridSections);

        // B2/B3: a sheet-qualified --header-row for B only rescues B into a table, while A --
        // which never needed an override -- comes out exactly the same as the baseline.
        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--header-row", "B=2");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheetA = result.Sheets.Single(s => s.Name == "A");
        TsheetSheet sheetB = result.Sheets.Single(s => s.Name == "B");
        Assert.Equal(new[] { "id", "val" }, sheetA.Columns.Select(c => c.Name));
        Assert.Equal(2, sheetA.Rows.Count);
        Assert.Equal(new[] { "id", "val" }, sheetB.Columns.Select(c => c.Name));
        Assert.Equal(2, sheetB.Rows.Count);
        Assert.Equal(100L, sheetB.Rows.Single(r => r.GetString("id") == "b1").GetInt("val"));
    }

    [Fact]
    public void Import_UnknownSheetInOption_FailsNamingIt()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.PlainTypedTable()); // sheet name is "商品".
        string outPath = dir.FilePath("out.c7");

        // B4: a typo'd sheet name in --key must never be silently ignored (it would otherwise
        // just never match anything and do nothing) -- it fails and names the sheet.
        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--key", "存在しないシート=id");

        Assert.Equal(1, exitCode);
        Assert.Contains("存在しないシート", stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(outPath));
    }

    [Fact]
    public void Import_UnknownKeyColumn_FailsInsteadOfInferring()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        // "id" is unique here, so auto-detection *would* succeed if this fell back to it --
        // B5 requires that an explicit, sheet-qualified --key naming a bad column fails instead
        // of silently re-inferring a different key.
        File.WriteAllBytes(xlsxPath, ImportFixtures.PlainTypedTable());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--key", "商品=no_such_column");

        Assert.Equal(1, exitCode);
        Assert.Contains("商品", stderr, StringComparison.Ordinal);
        Assert.Contains("no_such_column", stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(outPath));
    }

    private static TsheetColumn Col(TsheetSheet sheet, string name) => sheet.Columns.Single(c => c.Name == name);

    /// <summary>★ D10's B4 lists charts alongside pivot tables and pictures, but ClosedXML 0.105.1
    /// exposes no chart API, so charts were the one item that would have been dropped in silence --
    /// the single thing root's line forbids. Detection is package-level (an OOXML chart is its own
    /// <c>xl/charts/chartN.xml</c> part), so this fixture injects such a part into an otherwise
    /// ordinary ClosedXML workbook. ★ What is measured here is "a workbook whose package carries a
    /// chart part is reported"; that a chart authored in real Excel produces exactly that part is
    /// read from the OOXML layout, not measured -- there is no GUI Excel in this environment (the
    /// same limit already recorded for D4).</summary>
    [Fact]
    public void Import_WorkbookContainingAChartPart_IsReported_NotDroppedSilently()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.WithChartPart());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("chart(s) are not carried over", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing was dropped", stdout, StringComparison.Ordinal);

        // The chart itself must not have leaked into the C7 text -- reporting it is the whole
        // handling; carrying it would break "no formatting is stored".
        string text = File.ReadAllText(outPath);
        Assert.DoesNotContain("chart", text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>★ task010 follow-up, found by running on real data: Excel stores a sheet-wide
    /// default column width, so every column can look like it carries one. Layout outside the used
    /// range describes nothing that was dropped -- there was nothing there to drop.
    /// task035 D35 C9: the column inside the used range is now carried into the layout file
    /// instead of being reported as a JSON "loss" (the original 32,735-width-entry problem this
    /// test was written against is solved the same way either way -- the far-outside column never
    /// shows up in either place).</summary>
    [Fact]
    public void Import_ColumnWidthOutsideTheUsedRange_IsNotInLayout_InsideItIsCarried()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.WidthsInsideAndOutsideTheUsedRange());
        string outPath = dir.FilePath("out.c7");
        string reportPath = dir.FilePath("report.json");

        (int exitCode, _, _) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report", reportPath, "--report-detail");
        Assert.Equal(0, exitCode);

        string json = File.ReadAllText(reportPath);
        Assert.DoesNotContain("\"B\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"AX\"", json, StringComparison.Ordinal); // column 50, far outside

        string layoutText = File.ReadAllText(LayoutPaths.SiblingPath(outPath));
        // ★ 以前は "…\t42" の部分一致で、42.71(余白込みの生の値)でも通っていた。行末まで見る。
        Assert.Contains("width\tdata\tname\t42\n", layoutText, StringComparison.Ordinal);
        Assert.DoesNotContain("99", layoutText, StringComparison.Ordinal);
    }

    /// <summary>★(利用者側の報告「列幅が約 0.71 文字広くなる」): import した列幅で生成し直すと、
    /// 元の xlsx と同じ生の width に戻ること(以前は import の度に余白 0.71 が足されていた)。
    /// ★ `customWidth="true"` / `customHeight="true"`(xsd:boolean の別の綴り)でも持ち越すこと。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Import_ColumnWidth_RoundTripsToTheSameRawWidth(bool spellTrue)
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        byte[] source = ImportFixtures.WidthsInsideAndOutsideTheUsedRange();
        if (spellTrue)
        {
            source = RewriteSheetXml(source, x => x.Replace("customWidth=\"1\"", "customWidth=\"true\"", StringComparison.Ordinal));
        }
        File.WriteAllBytes(xlsxPath, source);
        string outPath = dir.FilePath("out.c7");

        (int importExit, _, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, importExit);
        Assert.Contains("width\tdata\tname\t42\n", File.ReadAllText(LayoutPaths.SiblingPath(outPath)), StringComparison.Ordinal);

        (int xlsxExit, _, _) = CliRunner.Run("xlsx", outPath);
        Assert.Equal(0, xlsxExit);
        Assert.Equal(RawColumnWidth(source, 2), RawColumnWidth(File.ReadAllBytes(Path.ChangeExtension(outPath, ".xlsx")), 2));
    }

    private static byte[] RewriteSheetXml(byte[] xlsx, Func<string, string> rewrite)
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
                if (e.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal))
                {
                    text = rewrite(text);
                }
                using var w = new StreamWriter(zout.CreateEntry(e.FullName).Open());
                w.Write(text);
            }
        }
        return output.ToArray();
    }

    private static string RawColumnWidth(byte[] xlsx, int column)
    {
        using var zin = new System.IO.Compression.ZipArchive(new MemoryStream(xlsx), System.IO.Compression.ZipArchiveMode.Read);
        using var r = new StreamReader(zin.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var doc = System.Xml.Linq.XDocument.Parse(r.ReadToEnd());
        return doc.Descendants().Where(e => e.Name.LocalName == "col")
            .Single(e => (int)e.Attribute("min")! <= column && column <= (int)e.Attribute("max")!)
            .Attribute("width")!.Value;
    }

    /// <summary>★ task010 follow-up: the opposite shape. An unnamed column that *holds data* is the
    /// blocking one -- no header row fixes it and tsheet will not invent a name (C3) -- so the
    /// reason must name that column rather than pointing at a blank header cell, which sent the
    /// reader looking for a different header row on the real files.</summary>
    [Fact]
    public void Import_UnnamedColumnHoldingData_IsNamedInTheReason_AndNothingIsRenamed()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.UnnamedColumnThatHoldsData());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);

        Assert.Equal(0, exitCode);
        Assert.Contains("column(s) C", stdout, StringComparison.Ordinal);
        Assert.Contains("hold data but have no header name", stdout, StringComparison.Ordinal);

        // C3: no invented name reaches the output, and the sheet stays a grid.
        string text = File.ReadAllText(outPath);
        Assert.Contains("mode: grid", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Column3", text, StringComparison.Ordinal);
        Assert.DoesNotContain("column3", text, StringComparison.Ordinal);
    }

    /// <summary>task012 A1: a real Excel-authored [#This Row] compound reference
    /// (<c>テーブル1[[#This Row],[Col]]</c>) folds to C7's own <c>[@Col]</c> form.</summary>
    [Fact]
    public void Import_FoldsThisRowIntoAtColumn()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.ThisRowSelfReference());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);
        Assert.Equal("CONCAT([@ID],\"-\",[@タグ名])", Col(sheet, "表示").Formula);
    }

    /// <summary>task012 A2: a structured reference naming an Excel Table's own internal name
    /// (<c>テーブル1</c>), which lives on a *different* sheet, folds to that sheet's own C7 section
    /// name (<c>ai_tag[Col]</c>) -- never the Excel-internal table name.</summary>
    [Fact]
    public void Import_FoldsForeignTableNameIntoSectionName()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.ForeignExcelTableNameReference());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet aiTransition = result.Sheets.Single(s => s.Name == "ai_transition");
        Assert.Equal("XLOOKUP([@前タグID], ai_tag[ID], ai_tag[タグ名], \"\")", Col(aiTransition, "ラベル").Formula);
    }

    /// <summary>task012 A3: a plain A1 whole-column cross-sheet reference
    /// (<c>chip_data!A:A</c>/<c>chip_data!C:C</c>) folds to a structured reference, the column
    /// *letters* resolved against chip_data's own header row.</summary>
    [Fact]
    public void Import_FoldsA1CrossSheetRangeIntoStructuredReference()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.CrossSheetA1WholeColumnReference());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = result.Sheets.Single(s => s.Name == "ai_chip_tag");
        Assert.Equal("XLOOKUP([@チップID], chip_data[ID], chip_data[Name], \"(unknown)\")", Col(sheet, "名前").Formula);
    }

    /// <summary>task012 A4: a whole-column structured reference naming the Excel Table's *own*
    /// section (<c>テーブル1[ID]</c>, no [#This Row] involved) has its table-name prefix dropped
    /// entirely (<c>[ID]</c>) -- distinct from A1's this-row case.</summary>
    [Fact]
    public void Import_FoldsOwnSectionPrefixAway()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.OwnExcelTableNamePrefixDropped());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);
        Assert.Equal("COUNTA([ID])", Col(sheet, "集計").Formula);
    }

    /// <summary>task012 A5: a structured reference naming an Excel table that does not exist
    /// anywhere in the workbook cannot be resolved to any C7 section, so it is dropped -- and the
    /// report carries the *original* (unfolded) formula text, never a guess (D10's
    /// "捏造しない").</summary>
    [Fact]
    public void Import_UnfoldableFormulaIsDroppedWithOriginalTextInReport()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.UnfoldableTableReference());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        // The report shows the original Excel-authored text verbatim, not a folded/guessed form.
        Assert.Contains("NoSuchTable[id]", stdout, StringComparison.Ordinal);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);
        Assert.Null(Col(sheet, "bad").Formula);
    }

    /// <summary>★ task012's "A の本当の証拠": folding alone is not enough -- the folded formula
    /// must pass `check` and `eval` must compute the expected value, for both the found and the
    /// not-found row of a formula that combines A1's [#This Row] self reference with A2's foreign
    /// Excel-table lookup, the real-data shape task012 exists to unblock.</summary>
    [Fact]
    public void Import_FoldedFormulaPassesCheckAndEvaluatesToExpectedValue()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.CrossSectionThisRowAndForeignLookup());
        string outPath = dir.FilePath("out.c7");

        (int importExit, _, string importErr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, importExit);
        Assert.Equal(string.Empty, importErr);

        (int checkExit, _, string checkErr) = CliRunner.Run("check", outPath);
        Assert.Equal(0, checkExit);
        Assert.Equal(string.Empty, checkErr);

        (int evalExit, string evalOut, string evalErr) = CliRunner.Run("eval", outPath);
        Assert.Equal(0, evalExit);
        Assert.Equal(string.Empty, evalErr);
        Assert.Contains("e1\tたぐ2", evalOut, StringComparison.Ordinal);
        Assert.Contains("e2\t(none)", evalOut, StringComparison.Ordinal);
    }

    /// <summary>task028 A1/D30 (R22, ★★本命): a bare (no sheet name) whole-column A1 reference
    /// within the formula's own section (<c>A:A</c>/<c>B:B</c>) folds to that section's own
    /// column -- before this fix, the folder only recognized a *sheet-qualified* whole column, so
    /// this shape survived import unfolded and silently passed `check` (see
    /// <see cref="CheckCommandTests.Check_BareA1RefThatCannotBeFolded_Fails"/> for that half of
    /// the bug, exercised directly against a hand-written `.c7`).</summary>
    [Fact]
    public void Import_BareWholeColumnRef_IsFoldedToTheOwnSectionsColumn()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.BareWholeColumnSelfReference());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);
        Assert.Equal("XLOOKUP([@ステータス種類], [種類ID], [種類名], \"\")", Col(sheet, "表示").Formula);

        (int checkExit, _, string checkErr) = CliRunner.Run("check", outPath);
        Assert.Equal(0, checkExit);
        Assert.Equal(string.Empty, checkErr);
    }

    /// <summary>task028 B1/D30 (R21, ★本命): <c>chip_data!$A:$A</c> folds identically to
    /// <c>chip_data!A:A</c> -- before this fix, a dollar-anchored whole-column reference failed to
    /// fold at all and the formula was dropped with "Cross-sheet reference ('!') is out of v1
    /// scope".</summary>
    [Fact]
    public void Import_DollarSignedCrossSheetWholeColumn_IsFoldedTheSameAsWithout()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.DollarSignedCrossSheetWholeColumn());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = result.Sheets.Single(s => s.Name == "ai_chip_tag");
        Assert.Equal("XLOOKUP([@チップID], chip_data[ID], chip_data[Name], \"(unknown)\")", Col(sheet, "名前").Formula);
    }

    /// <summary>task028 B2/D30 (R21): a fully dollar-anchored *bounded* cross-sheet range that
    /// spans exactly the target section's own data rows folds the same as the whole-column
    /// form.</summary>
    [Fact]
    public void Import_DollarSignedBoundedRangeMatchingTheTable_IsFolded()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.DollarSignedBoundedRangeMatchingTable());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = result.Sheets.Single(s => s.Name == "ai_chip_tag");
        Assert.Equal("XLOOKUP([@チップID], chip_data[ID], chip_data[Name], \"(unknown)\")", Col(sheet, "名前").Formula);
    }

    /// <summary>task028 B2/D30's negative control (★捏造しない): a bounded range whose last row
    /// does not match the target section's real last data row must NOT be folded -- it is dropped,
    /// same as any other unresolvable cross-sheet reference.</summary>
    [Fact]
    public void Import_DollarSignedBoundedRangeNotMatchingTheTable_IsStillDropped()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.DollarSignedBoundedRangeNotMatchingTable());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Contains("chip_data!$A$2:$A$99", stdout, StringComparison.Ordinal);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = result.Sheets.Single(s => s.Name == "ai_chip_tag");
        Assert.Null(Col(sheet, "名前").Formula);
    }

    /// <summary>task028 B3/D30 (R21): a this-row self reference written with Excel's habitual
    /// absolute-reference <c>$</c> folds exactly like the relative form.</summary>
    [Fact]
    public void Import_AbsoluteSingleCellRef_IsTreatedLikeRelative()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.AbsoluteSingleCellSelfReference());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);
        Assert.Equal("CONCAT([@ID],\"-\",[@タグ名])", Col(sheet, "表示").Formula);
    }

    /// <summary>★★ task028 B3 の訂正 (2026-09-21): a <c>$</c> on the ROW is not the same
    /// habit -- <c>$A$2</c> means "always row 2", which <c>[@Column]</c> cannot express. Folding it
    /// would silently change what the formula computes for every row but the second, so it must
    /// stay unfolded and be dropped/reported like any other reference C7 v1 cannot represent.
    /// ★ This is the negative control for Import_AbsoluteSingleCellRef_IsTreatedLikeRelative.</summary>
    [Fact]
    public void Import_RowAbsoluteSingleCellRef_IsNotFolded()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.RowAbsoluteSingleCellSelfReference());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);
        // ★ Never folded to [@ID]: that would turn "always row 2" into "this row".
        Assert.DoesNotContain("[@ID]", Col(sheet, "表示").Formula ?? string.Empty, StringComparison.Ordinal);
        // ★ And it is never silently dropped -- the import report says so (C7 §8.2).
        Assert.Contains("formula", stdout, StringComparison.OrdinalIgnoreCase);
    }

    // ---- task029/D31 A: range-backed data validation never crashes import (R20) ------------------

    /// <summary>D31 A1 (R20, the "本命"): before this fix, importing this exact fixture threw
    /// <c>System.NullReferenceException</c> straight out of <c>import</c> -- confirmed directly
    /// (see the task029 handoff) by running this fixture through <c>import</c> before making any
    /// code change. root's own words: "import は不完全な入力シートで失敗しない" (stated in
    /// --help) -- a same-sheet range-backed data-validation list is exactly the kind of
    /// imperfection that promise is about, not a reason to crash with no location at all.</summary>
    [Fact]
    public void Import_RangeBackedDataValidation_DoesNotThrow()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.RangeBackedDataValidationAllIntegers());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.True(File.Exists(outPath));
    }

    /// <summary>D31 A4 (the "本命"): once the range-backed list is actually read, a column whose
    /// every declared choice is a whole number must become <c>int</c>, not <c>enum(...)</c> -- the
    /// fixed choice set is real information, so it is not silently discarded either (it surfaces
    /// in the reported type reason, asserted below).</summary>
    [Fact]
    public void Import_RangeBackedDataValidation_AllIntegers_BecomesInt_NotEnum()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.RangeBackedDataValidationAllIntegers());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = result.Sheets.Single(s => s.Name == "S");

        Assert.Equal("int", Col(sheet, "ステータス種類").Type.ToSpec());
        TsheetRow e1 = sheet.Rows.Single(r => r.GetString("id") == "e1");
        Assert.Equal(1L, e1.GetInt("ステータス種類"));

        Assert.Contains("ステータス種類", stdout, StringComparison.Ordinal);
        Assert.Contains("data-validation", stdout, StringComparison.OrdinalIgnoreCase);
        // The declared front matter itself must never actually become enum(...) -- unlike stdout's
        // reason text, which is allowed to mention "enum(...)" only as a hand-declare suggestion.
        string outText = File.ReadAllText(outPath);
        Assert.DoesNotContain("enum(", outText, StringComparison.Ordinal);
    }

    /// <summary>D31 A5's negative control for A4: a range-backed list whose declared choices are
    /// not whole numbers must still resolve without throwing (A1/A3) and must still become
    /// enum(...), same as a literal-list data-validation rule already did before this task.</summary>
    [Fact]
    public void Import_RangeBackedDataValidation_MixedValues_BecomesEnum()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.RangeBackedDataValidationNonIntegerChoices());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = result.Sheets.Single(s => s.Name == "S");

        ColumnType type = Col(sheet, "種別").Type;
        Assert.Equal(ColumnTypeKind.Enum, type.Kind);
        Assert.Equal(new[] { "normal", "boss" }, type.EnumValues);
    }

    /// <summary>D31 A2: a data-validation list that cannot actually be read as a set of choices
    /// (here: its source range resolves but has nothing in it) is reported via the report's
    /// existing <c>UnreadableDataValidation</c> mouth -- no new vocabulary -- and import still
    /// succeeds, falling back to whatever the column's own values infer.</summary>
    [Fact]
    public void Import_UnreadableDataValidation_IsReported_AndImportSucceeds()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.RangeBackedDataValidationEmptyRange());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = result.Sheets.Single(s => s.Name == "S");

        Assert.Equal("str", Col(sheet, "種別").Type.ToSpec());
        Assert.Contains("UnreadableDataValidation", stdout, StringComparison.Ordinal);
        Assert.Contains("種別", stdout, StringComparison.Ordinal);
    }

    // ---- task029 B: `import --type` (R17's residual "人が決める口") -------------------------------

    /// <summary>B1/B4 (the "本命"): a sheet-qualified <c>--type</c> overrides an otherwise clear
    /// inference (数量 would normally become <c>int</c>).</summary>
    [Fact]
    public void Import_TypeOverride_BeatsInference()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.PlainTypedTable());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--type", "商品.数量=str");
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);

        Assert.Equal("str", Col(sheet, "数量").Type.ToSpec());
        TsheetRow apple = sheet.Rows.Single(r => r.GetString("id") == "apple");
        Assert.Equal("10", apple.GetString("数量"));

        Assert.Contains("--type", stdout, StringComparison.Ordinal);
    }

    /// <summary>B2: a bare (no-sheet) <c>--type</c> reaches every sheet that has the named column --
    /// same flavor as <c>--key</c>'s bare form. Baselined first against R17's actual residual bug
    /// (an entirely empty column defaults to str on both sheets) so this proves the override
    /// changed something, not just that str/int both happen to satisfy an empty column.</summary>
    [Fact]
    public void Import_TypeOverride_WithoutSheet_AppliesToEverySheet()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.TwoSheetsWithEmptyColumn());
        string outPath = dir.FilePath("out.c7");

        (int baseExit, _, _) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, baseExit);
        TsheetReadResult baseResult = TsheetReadResult.Read(outPath);
        Assert.True(baseResult.Ok, string.Join("; ", baseResult.Errors));
        Assert.Equal("str", Col(baseResult.Sheets.Single(s => s.Name == "A"), "memo").Type.ToSpec());
        Assert.Equal("str", Col(baseResult.Sheets.Single(s => s.Name == "B"), "memo").Type.ToSpec());

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--type", "memo=int");
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        Assert.Equal("int", Col(result.Sheets.Single(s => s.Name == "A"), "memo").Type.ToSpec());
        Assert.Equal("int", Col(result.Sheets.Single(s => s.Name == "B"), "memo").Type.ToSpec());
    }

    /// <summary>B5: a <c>--type</c> naming a sheet or a column that does not exist fails
    /// immediately, naming it -- same "打ち間違いが黙って何もしないのが最悪" discipline as
    /// <c>--key</c>. Never falls back to inference or writes the output file.</summary>
    [Fact]
    public void Import_TypeOverride_UnknownSheetOrColumn_FailsImmediately()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.PlainTypedTable()); // sheet name is "商品".
        string outPath = dir.FilePath("out.c7");

        (int sheetExit, _, string sheetErr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--type", "存在しないシート.id=str");
        Assert.Equal(1, sheetExit);
        Assert.Contains("存在しないシート", sheetErr, StringComparison.Ordinal);
        Assert.False(File.Exists(outPath));

        (int colExit, _, string colErr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--type", "商品.no_such_column=str");
        Assert.Equal(1, colExit);
        Assert.Contains("商品", colErr, StringComparison.Ordinal);
        Assert.Contains("no_such_column", colErr, StringComparison.Ordinal);
        Assert.False(File.Exists(outPath));
    }

    /// <summary>B6 (the "本命"): <c>--type</c> overwrites the declared type, never the data -- if a
    /// value already in the column would not survive the requested type (here: id already holds
    /// real text, and int cannot represent it), the override is refused and reported, the column
    /// keeps its inferred type, and every value is untouched.</summary>
    [Fact]
    public void Import_TypeOverride_ThatWouldLoseValues_IsReported_AndInferenceKept()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.PlainTypedTable());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--type", "商品.id=int");
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);

        Assert.Equal("str", Col(sheet, "id").Type.ToSpec());
        Assert.Contains(sheet.Rows, r => r.GetString("id") == "apple");
        Assert.Contains(sheet.Rows, r => r.GetString("id") == "banana");

        Assert.Contains("TypeOverrideRejected", stdout, StringComparison.Ordinal);
    }

    /// <summary>B7: <c>--type</c> is documented in <c>--help</c>'s <c>import</c> section, same as
    /// <c>--key</c>/<c>--header-row</c>.</summary>
    [Fact]
    public void Help_MentionsTypeOverride()
    {
        (int exitCode, string stdout, _) = CliRunner.Run("--help");
        Assert.Equal(0, exitCode);
        Assert.Contains("--type", stdout, StringComparison.Ordinal);
        Assert.Contains("<sheet>.<column>=<type>", stdout, StringComparison.Ordinal);
    }
}
