using ClosedXML.Excel;

namespace Tsheet.Cli.Tests;

/// <summary>task006a2 completion criteria: `xlsx` -> `absorb` round trips the text byte-for-byte
/// with no edits, `absorb` fails (and leaves the text untouched) when the xlsx's cached formula
/// value has been corrupted, and both commands' exit codes are 0/1.</summary>
public sealed class XlsxAbsorbTests
{
    [Fact]
    public void XlsxThenAbsorb_WithNoEdits_LeavesTextByteIdentical()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        (int xlsxExit, _, string xlsxErr) = CliRunner.Run("xlsx", file);
        Assert.Equal(0, xlsxExit);
        Assert.Equal(string.Empty, xlsxErr);

        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        Assert.True(File.Exists(xlsxPath));

        (int absorbExit, _, string absorbErr) = CliRunner.Run("absorb", file);
        Assert.Equal(0, absorbExit);
        // task019 A3: EnemyForXlsxRoundTrip has a grid section ('計算メモ'), which a successful
        // absorb always reports as not taken back (C7 §7.2) -- expected here, not a failure.
        Assert.Contains("計算メモ", absorbErr, StringComparison.Ordinal);

        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    /// <summary>task019 A3 (C7 §7.2): a grid section is never taken back from the xlsx -- absorb
    /// must report it by name, unconditionally, while still exiting 0 (reporting a fact is not a
    /// failure) and still actually writing the file.</summary>
    [Fact]
    public void Absorb_ReportsGridSectionsNotTakenBack_AndStillExitsZero()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        (int xlsxExit, _, _) = CliRunner.Run("xlsx", file);
        Assert.Equal(0, xlsxExit);

        (int absorbExit, _, string absorbErr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, absorbExit);
        Assert.Contains("計算メモ", absorbErr, StringComparison.Ordinal);
        Assert.Contains("grid section", absorbErr, StringComparison.Ordinal);
        // ★ Reported as a fact, not an error -- the file still absorbed successfully (no edits
        // here, so it comes back byte-identical).
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    [Fact]
    public void Xlsx_FailsOnInvalidDocument_AndWritesNoOutput()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("bad.c7", Fixtures.UnknownVersion);
        string expectedXlsxPath = Path.ChangeExtension(file, ".xlsx");

        (int exitCode, _, string stderr) = CliRunner.Run("xlsx", file);

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.False(File.Exists(expectedXlsxPath));
    }

    [Fact]
    public void Absorb_FailsOnCorruptedCachedValue_AndDoesNotWriteText()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        (int xlsxExit, _, _) = CliRunner.Run("xlsx", file);
        Assert.Equal(0, xlsxExit);

        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        byte[] xlsxBytes = File.ReadAllBytes(xlsxPath);

        // goblin's DPS (100 * 1.50 / 60 = 2.5), per Fixtures.EnemyForXlsxRoundTrip's doc comment.
        string oldDps = XlsxCorruption.ReadCachedValue(xlsxBytes, "敵", "G2");
        Assert.Equal("2.5", oldDps);

        // ★ Also edit a *data* cell (goblin's 攻撃力, column B) alongside the cache corruption.
        // Without this, "did the file's bytes change" cannot distinguish a correct
        // no-write-on-failure implementation from a buggy one that writes anyway: with no data
        // edit, the read-back text absorb *would* produce is identical to the original text
        // regardless of whether the implementation writes it, so the byte-equality assertion
        // below would pass even if the "never write on failure" rule were silently broken.
        // Editing 攻撃力 gives the wrongly-written text a visible difference (150 vs 100) that a
        // real write-on-failure bug cannot hide from.
        string oldAttack = XlsxCorruption.ReadCachedValue(xlsxBytes, "敵", "B2");
        Assert.Equal("100", oldAttack);
        byte[] corrupted = XlsxCorruption.WithCachedValueReplaced(xlsxBytes, "敵", "G2", "999");
        corrupted = XlsxCorruption.WithCachedValueReplaced(corrupted, "敵", "B2", "150");
        File.WriteAllBytes(xlsxPath, corrupted);

        (int absorbExit, _, string absorbErr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, absorbExit);
        Assert.NotEmpty(absorbErr);
        Assert.Contains("Evaluation", absorbErr, StringComparison.Ordinal);

        // ★ The failure must not have written the text file at all -- verified byte-for-byte
        // against the pre-absorb original (which still says goblin's 攻撃力 is 100, not the
        // edited 150), not just "still parses the same way".
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
        Assert.Contains("goblin\t100\t", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }

    [Fact]
    public void Absorb_FailsWhenXlsxFileIsMissing_AndDoesNotWriteText()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    // ---- task013: C7 §10.1 (D13) row reconciliation by key -----------------------------------
    //
    // Each test below is the direct evidence for one row of the P0 table task013 was opened
    // against (handoff/013-to-design.md): before this fix, `XlsxReader.ReadBack` walked
    // `original.Rows.Count` rows starting at the original document's own row numbers, so an
    // appended row was silently dropped, an inserted row silently dropped the original last row,
    // and a deleted row left an all-\N row behind -- all exit 0. "Exit 0" alone proves nothing
    // here; every test asserts the *exact resulting text*, since that is the only way to show the
    // row count actually moved the right way (an unedited or wrongly-edited absorb can just as
    // easily exit 0).

    [Fact]
    public void Absorb_CellValueChanged_IsReflected()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);

        byte[] xlsxBytes = GenerateXlsx(file);
        byte[] edited = EditWorkbook(xlsxBytes, ws => ws.Cell("B2").SetValue(99)); // apple: 数量 10 -> 99
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        string expected = Fixtures.GoodSimple.Replace("apple\t10\t120.50", "apple\t99\t120.50", StringComparison.Ordinal);
        Assert.Equal(expected, File.ReadAllText(file));
    }

    [Fact]
    public void Absorb_RowAppendedInXlsx_IsAdded()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);

        byte[] xlsxBytes = GenerateXlsx(file);
        byte[] edited = EditWorkbook(xlsxBytes, ws =>
        {
            ws.Cell(4, 1).SetValue("cherry");
            ws.Cell(4, 2).SetValue(7);
            ws.Cell(4, 3).SetValue(15.25);
        });
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        string expected = Fixtures.GoodSimple.TrimEnd('\n') + "\ncherry\t7\t15.25\n";
        Assert.Equal(expected, File.ReadAllText(file));
    }

    [Fact]
    public void Absorb_RowInsertedInXlsx_KeepsAllOtherRows()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);

        byte[] xlsxBytes = GenerateXlsx(file);
        byte[] edited = EditWorkbook(xlsxBytes, ws =>
        {
            // Insert a row above banana (row 3): banana shifts down to row 4, and the new blank
            // row 3 is filled with cherry -- so the xlsx order becomes apple, cherry, banana.
            ws.Row(3).InsertRowsAbove(1);
            ws.Cell(3, 1).SetValue("cherry");
            ws.Cell(3, 2).SetValue(7);
            ws.Cell(3, 3).SetValue(15.25);
        });
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        string expected = Fixtures.GoodSimple.Replace(
            "apple\t10\t120.50\nbanana\t5\t80.00",
            "apple\t10\t120.50\ncherry\t7\t15.25\nbanana\t5\t80.00",
            StringComparison.Ordinal);
        Assert.Equal(expected, File.ReadAllText(file));
    }

    [Fact]
    public void Absorb_RowDeletedInXlsx_IsRemoved()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimpleThreeRows);

        byte[] xlsxBytes = GenerateXlsx(file);
        // Deletes banana's row (3), shifting cherry up to row 3 -- a real Excel "delete row", not
        // just clearing a row's cells (which would leave a blank row = a missing-key row, C7 §6).
        byte[] edited = EditWorkbook(xlsxBytes, ws => ws.Row(3).Delete());
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        string text = File.ReadAllText(file);
        string expected = Fixtures.GoodSimpleThreeRows.Replace("banana\t5\t80.00\n", string.Empty, StringComparison.Ordinal);
        Assert.Equal(expected, text);
        // ★ The bug this closes: no all-\N row left behind for the deleted key.
        Assert.DoesNotContain("\\N", text, StringComparison.Ordinal);
        Assert.DoesNotContain("banana", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Absorb_RowsReorderedInXlsx_FollowsXlsxOrder()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimpleThreeRows);

        byte[] xlsxBytes = GenerateXlsx(file);
        // Swap apple's (row 2) and banana's (row 3) cell contents in place -- the shape a person
        // reordering rows by cut/paste leaves: same key set, different physical row order.
        byte[] edited = EditWorkbook(xlsxBytes, ws =>
        {
            string appleId = ws.Cell(2, 1).GetString();
            double appleQty = ws.Cell(2, 2).GetValue<double>();
            double applePrice = ws.Cell(2, 3).GetValue<double>();
            string bananaId = ws.Cell(3, 1).GetString();
            double bananaQty = ws.Cell(3, 2).GetValue<double>();
            double bananaPrice = ws.Cell(3, 3).GetValue<double>();

            ws.Cell(2, 1).SetValue(bananaId);
            ws.Cell(2, 2).SetValue(bananaQty);
            ws.Cell(2, 3).SetValue(bananaPrice);
            ws.Cell(3, 1).SetValue(appleId);
            ws.Cell(3, 2).SetValue(appleQty);
            ws.Cell(3, 3).SetValue(applePrice);
        });
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        string expected = Fixtures.GoodSimpleThreeRows.Replace(
            "apple\t10\t120.50\nbanana\t5\t80.00\ncherry\t7\t15.25",
            "banana\t5\t80.00\napple\t10\t120.50\ncherry\t7\t15.25",
            StringComparison.Ordinal);
        Assert.Equal(expected, File.ReadAllText(file));
    }

    [Fact]
    public void Absorb_UnknownColumnWithData_FailsNamingTheColumn()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);
        byte[] originalBytes = File.ReadAllBytes(file);

        byte[] xlsxBytes = GenerateXlsx(file);
        byte[] edited = EditWorkbook(xlsxBytes, ws =>
        {
            ws.Cell(1, 4).SetValue("備考");
            ws.Cell(2, 4).SetValue("note text");
        });
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("備考", stderr, StringComparison.Ordinal);
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    [Fact]
    public void Absorb_ExceptionEntryForDeletedKey_FailsNamingTheKey()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        byte[] xlsxBytes = GenerateXlsx(file);
        // boss (row 3) has two exception entries overriding DPS and 表示 (C7 §7.1); deleting its
        // row must fail and name the "boss" key it can no longer resolve to.
        byte[] edited = EditWorkbook(xlsxBytes, ws => ws.Row(3).Delete());
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("boss", stderr, StringComparison.Ordinal);
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    // ---- task027: C7 §10.3 (v1.7, R23) -- an editor-dropped empty-string cell is not missing ---
    //
    // ★ Out of turn: the provided 2026-09-21 field report measured LibreOffice dropping the <c>
    // element for a cell tsheet wrote as an empty shared string, turning it into \N on absorb even
    // though nothing was actually edited (exit 0, data still changed). This environment has no
    // LibreOffice to reproduce that save with -- every fixture below builds the "cell dropped"
    // xlsx directly via XlsxCorruption.WithCellsRemoved (raw XML surgery, bypassing ClosedXML
    // entirely so nothing "fixes" the missing cell back up before absorb ever sees it).

    /// <summary>★★ A1 (the main case): apple's 備考 was an empty string in the text: dropping its
    /// xlsx cell entirely must still read back as an empty string, not \N.</summary>
    [Fact]
    public void Absorb_MissingCellThatWasEmptyStringInTheText_StaysEmptyString()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodsWithNoteColumn);

        byte[] xlsxBytes = GenerateXlsx(file);
        byte[] edited = XlsxCorruption.WithCellsRemoved(xlsxBytes, "商品", "B2"); // apple's 備考
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        // ★ Byte-identical to the original: the dropped cell held an empty string, so restoring it
        // must reproduce that exact text, not leave a trailing \N in apple's row.
        Assert.Equal(Fixtures.GoodsWithNoteColumn, File.ReadAllText(file));
        Assert.Contains("apple\t\n", File.ReadAllText(file), StringComparison.Ordinal);
    }

    /// <summary>A2 (negative control): banana's 備考 was already missing (\N) in the text -- an
    /// unedited round trip (its xlsx cell was never written in the first place, C7 §3.1) must
    /// still read it back as \N, not get swept into the empty-string restoration.</summary>
    [Fact]
    public void Absorb_MissingCellThatWasMissingInTheText_StaysMissing()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodsWithNoteColumn);

        GenerateXlsx(file); // no edits at all -- banana's 備考 cell was never in the xlsx to begin with.

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(Fixtures.GoodsWithNoteColumn, File.ReadAllText(file));
        Assert.Contains("banana\t\\N\n", File.ReadAllText(file), StringComparison.Ordinal);
    }

    /// <summary>A2/A4: a row added directly in the spreadsheet has no counterpart in the original
    /// text at all, so a cell the xlsx never got a value for on that row is missing regardless --
    /// there is nothing to compare it against, so §3.1's plain default still applies (C7 §10.3
    /// only restores an *existing* row's cell).</summary>
    [Fact]
    public void Absorb_MissingCellInAnAddedRow_IsMissing()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodsWithNoteColumn);

        byte[] xlsxBytes = GenerateXlsx(file);
        // durian's id is filled but its 備考 cell is never touched at all -- no <c> element, same
        // shape a person leaving a new row's cell untouched leaves behind.
        byte[] edited = EditWorkbook(xlsxBytes, ws => ws.Cell(5, 1).SetValue("durian"));
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        string expected = Fixtures.GoodsWithNoteColumn.TrimEnd('\n') + "\ndurian\t\\N\n";
        Assert.Equal(expected, File.ReadAllText(file));
    }

    /// <summary>A3: every restored cell must be reported by (sheet, column) and count -- never a
    /// silent fix. Drops two cells (apple's and cherry's 備考, both originally empty strings) in
    /// the same absorb to prove the count is a real aggregate, not just "at least one".</summary>
    [Fact]
    public void Absorb_RestoredEmptyStrings_AreReported()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodsWithNoteColumn);

        byte[] xlsxBytes = GenerateXlsx(file);
        byte[] edited = XlsxCorruption.WithCellsRemoved(xlsxBytes, "商品", "B2", "B4"); // apple's + cherry's 備考
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        // ★ Reported as a fact, not a failure (same shape as C7 §7.2's grid-section report).
        Assert.Equal(0, exitCode);
        Assert.Contains("商品", stderr, StringComparison.Ordinal);
        Assert.Contains("備考", stderr, StringComparison.Ordinal);
        Assert.Contains("2 cell", stderr, StringComparison.Ordinal);
        Assert.Contains("§10.3", stderr, StringComparison.Ordinal);
        Assert.Equal(Fixtures.GoodsWithNoteColumn, File.ReadAllText(file));
    }

    /// <summary>★★ The provided field report itself (2026-09-21): every empty-string cell the
    /// editor dropped comes back byte-identical to the original text -- not merely "no \N
    /// anywhere", but the exact bytes, the same standard XlsxRoundTripTests.NoEditRoundTrip_
    /// IsByteIdentical_IncludingGridSection already holds an untouched xlsx to.</summary>
    [Fact]
    public void Absorb_AfterCellsWereDropped_TextIsByteIdentical()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodsWithNoteColumn);
        byte[] originalBytes = File.ReadAllBytes(file);

        byte[] xlsxBytes = GenerateXlsx(file);
        // Drops every empty-string cell's <c> element -- exactly what the field report measured
        // LibreOffice doing to an otherwise no-edit save.
        byte[] edited = XlsxCorruption.WithCellsRemoved(xlsxBytes, "商品", "B2", "B4");
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    // ---- task013: C7 §10.2 (D14) xlsx fingerprint --------------------------------------------

    /// <summary>task022 A5 (C7 §10.2 v1.6, D24): a standalone `absorb` (unlike `open`) has no
    /// session lineage at all -- its lineage is exactly the one fingerprint of the text it is
    /// being run against right now, so this is unchanged by v1.6: an xlsx generated from a text
    /// that was since edited by some other path is still rejected exactly as before.</summary>
    [Fact]
    public void Absorb_StaleXlsxFromAnotherGeneration_IsStillRejected()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);

        // The xlsx is generated from the *original* text, embedding its fingerprint...
        GenerateXlsx(file);

        // ...then the text is edited through a different path entirely (not via xlsx/absorb),
        // the exact "テキストを別経路で編集" scenario C7 §10.2 exists to catch.
        string editedText = Fixtures.GoodSimple.Replace("banana\t5\t80.00", "banana\t6\t80.00", StringComparison.Ordinal);
        File.WriteAllBytes(file, System.Text.Encoding.UTF8.GetBytes(editedText));

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("fingerprint", stderr, StringComparison.Ordinal);
        // ★ The stale xlsx must not have been allowed to silently overwrite the text edit.
        Assert.Equal(editedText, File.ReadAllText(file));
    }

    [Fact]
    public void Absorb_StaleXlsx_WithForce_Succeeds()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);

        GenerateXlsx(file);

        string editedText = Fixtures.GoodSimple.Replace("banana\t5\t80.00", "banana\t6\t80.00", StringComparison.Ordinal);
        File.WriteAllBytes(file, System.Text.Encoding.UTF8.GetBytes(editedText));

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file, "--force");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        // --force means the human explicitly chose to let the (stale) xlsx win: its original
        // banana=5 overwrites the text-side edit (banana=6).
        Assert.Equal(Fixtures.GoodSimple, File.ReadAllText(file));
    }

    [Fact]
    public void Absorb_XlsxWithoutFingerprint_Fails()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);
        byte[] originalBytes = File.ReadAllBytes(file);

        byte[] xlsxBytes = GenerateXlsx(file);
        // "tsheet:source-fingerprint" mirrors XlsxFingerprint.PropertyName (Tsheet.Xlsx, internal)
        // -- duplicated here rather than exposed via InternalsVisibleTo, matching this repo's
        // existing convention (see e.g. XlsxXmlInspector / XlsxCorruption).
        byte[] withoutFingerprint;
        using (var workbook = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            workbook.CustomProperties.Delete("tsheet:source-fingerprint");
            using var ms = new MemoryStream();
            workbook.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
            withoutFingerprint = ms.ToArray();
        }
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), withoutFingerprint);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("fingerprint", stderr, StringComparison.Ordinal);
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    // ---- task014 C: xlsx-side type violations report Sheet/RowKey/Column, not a raw .NET
    // exception ("Specified cast is not valid.", R7's exact real-world symptom) -------------------

    [Fact]
    public void Absorb_TypeViolation_ReportsSheetRowKeyAndColumn()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("check.c7", Fixtures.TypeCheckAllTypes);

        byte[] xlsxBytes = GenerateXlsx(file);
        // r1's 数量 (int, B2) gets a plain text value directly, the way typing over a cell in
        // Excel (bypassing whatever input validation tsheet set up) would leave it.
        byte[] edited = EditWorkbook(xlsxBytes, ws => ws.Cell(2, 2).SetValue("abc"));
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("[Type]", stderr, StringComparison.Ordinal);
        Assert.Contains("検査", stderr, StringComparison.Ordinal);
        Assert.Contains("r1", stderr, StringComparison.Ordinal);
        Assert.Contains("数量", stderr, StringComparison.Ordinal);
        // C3: the error must say what was actually there, in a form a person can act on.
        Assert.Contains("abc", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Absorb_MultipleTypeViolations_AreAllReported()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("check.c7", Fixtures.TypeCheckAllTypes);

        byte[] xlsxBytes = GenerateXlsx(file);
        byte[] edited = EditWorkbook(xlsxBytes, ws =>
        {
            ws.Cell(2, 2).SetValue("abc");  // r1's 数量 (int)
            ws.Cell(3, 3).SetValue("xyz");  // r2's 単価 (fixed(2))
        });
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        // C7 §8.2: both defects must be collected, not just the first found.
        Assert.Contains("r1", stderr, StringComparison.Ordinal);
        Assert.Contains("数量", stderr, StringComparison.Ordinal);
        Assert.Contains("abc", stderr, StringComparison.Ordinal);
        Assert.Contains("r2", stderr, StringComparison.Ordinal);
        Assert.Contains("単価", stderr, StringComparison.Ordinal);
        Assert.Contains("xyz", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Absorb_TypeViolation_InFixedDateAndEnum_AreReported()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("check.c7", Fixtures.TypeCheckAllTypes);

        byte[] xlsxBytes = GenerateXlsx(file);
        byte[] edited = EditWorkbook(xlsxBytes, ws =>
        {
            ws.Cell(2, 3).SetValue("not-fixed");  // r1's 単価 (fixed(2))
            ws.Cell(3, 4).SetValue("not-a-date"); // r2's 発売日 (date)
            ws.Cell(2, 5).SetValue("z");           // r1's 種別 (enum(a,b)) -- valid text, not in the list
        });
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("[Type]", stderr, StringComparison.Ordinal);
        Assert.Contains("単価", stderr, StringComparison.Ordinal);
        Assert.Contains("not-fixed", stderr, StringComparison.Ordinal);
        Assert.Contains("発売日", stderr, StringComparison.Ordinal);
        Assert.Contains("not-a-date", stderr, StringComparison.Ordinal);
        Assert.Contains("種別", stderr, StringComparison.Ordinal);
    }

    // ---- task014 D: reading an xlsx that another process still has open for writing -------------

    [Fact]
    public void Absorb_XlsxOpenedWithSharedWriteAccess_CanBeRead()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);

        GenerateXlsx(file);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");

        // Simulates a spreadsheet application that still has the xlsx open for writing but shares
        // read access with other programs -- the R8 hypothesis for why Excel and `absorb`/`open`
        // could collide. Measured on this Linux environment (docs/research/task014-eval.md): a
        // plain File.ReadAllBytes already tolerates this exact share combination here (Linux does
        // not enforce Windows' fine-grained share-compatibility matrix), so this test cannot show
        // the fix changes anything on Linux -- it shows only that `absorb` still works correctly
        // while another handle is concurrently open on the file, which must remain true after D1's
        // change to how the xlsx is read.
        using var otherHandle = new FileStream(xlsxPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
    }

    // ---- task014 E: a formula folded back from the xlsx must name whichever column *actually*
    // occupies a given physical position now, not whichever column the front matter's declared
    // order says used to sit there -------------------------------------------------------------

    [Fact]
    public void Absorb_ReorderedColumns_DoesNotFoldExceptionFormulaToWrongColumn()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.ReorderableWithException);

        byte[] xlsxBytes = GenerateXlsx(file);
        byte[] edited = EditWorkbook(xlsxBytes, ws =>
        {
            // Swap 攻撃力 (B) and 係数 (C) -- header and data -- the shape a person dragging
            // columns around in Excel leaves behind: goblin's 攻撃力 (100) ends up physically at
            // C, its 係数 (1.50) physically at B.
            string headerB = ws.Cell(1, 2).GetString();
            string headerC = ws.Cell(1, 3).GetString();
            ws.Cell(1, 2).SetValue(headerC);
            ws.Cell(1, 3).SetValue(headerB);
            double dataB = ws.Cell(2, 2).GetValue<double>();
            double dataC = ws.Cell(2, 3).GetValue<double>();
            ws.Cell(2, 2).SetValue(dataC);
            ws.Cell(2, 3).SetValue(dataB);

            // Directly edit the exception-overridden 表示 formula (D2) to reference the physical
            // column that now holds 係数's data (B, after the swap above) -- simulating a person
            // editing the override formula in Excel after reordering columns.
            ws.Cell(2, 4).FormulaA1 = "CONCAT(A2,\"-\",B2)";
        });
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        string text = File.ReadAllText(file);
        // ★★ B2 now physically holds 係数's data -- the folded structured reference must name
        // 係数 (whatever the cell *actually* is now), never 攻撃力 (whatever the pre-swap
        // declared order would have said belonged at column B). Getting this backwards is
        // task014 E's exact defect: a formula that re-parses fine but silently means something
        // else. (The unrelated "[@攻撃力]" in 表示's own front-matter-declared default formula
        // is expected to remain -- only the exception entry's *folded* formula is under test.)
        string exceptionsSection = text[text.IndexOf("mode: exceptions", StringComparison.Ordinal)..];
        Assert.Contains("goblin\t表示\tCONCAT([@id],\"-\",[@係数])\t\\N", exceptionsSection, StringComparison.Ordinal);
        Assert.DoesNotContain("[@攻撃力]", exceptionsSection, StringComparison.Ordinal);
    }

    [Fact]
    public void Absorb_NonContiguousDeclaredColumns_FailsNamingTheSheet_InsteadOfGuessingAFold()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.ReorderableWithException);

        byte[] xlsxBytes = GenerateXlsx(file);
        byte[] edited = EditWorkbook(xlsxBytes, ws =>
        {
            // Insert an undeclared column between 攻撃力 (B) and 係数 (now shifted to D) with no
            // data -- the declared columns (id, 攻撃力, 係数, 表示) no longer occupy one
            // contiguous block in the xlsx, so there is no single TableContext that correctly
            // describes this layout.
            ws.Column(3).InsertColumnsBefore(1);
            ws.Cell(1, 3).SetValue("メモ欄");

            // Still edit the override formula directly, the same way the reordering test above
            // does -- proving this fails loudly instead of silently folding to *some* column.
            ws.Cell(2, 5).FormulaA1 = "CONCAT(A2,\"-\",D2)";
        });
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("敵", stderr, StringComparison.Ordinal);
        Assert.Contains("contiguous", stderr, StringComparison.Ordinal);
    }

    // ---- task016: C7 §10.1 (A1-A5, D13 追補) -- a formula column's cell in an *appended* row is
    // not the same failure as one in an *existing* row that lost its formula. Every fixture here
    // uses Fixtures.GoodWithFormula (sheet 注文, key [id], columns id/数量/単価/小計 where
    // 小計 = [@数量] * [@単価] sits at column D), and every edit goes through EditWorkbook, which
    // -- like a real spreadsheet save -- recalculates and re-saves with
    // EvaluateFormulasBeforeSaving before absorb ever sees the bytes (task016's own note:
    // measuring against an xlsx that was never recalculated confounds "the fix works" with "the
    // fixture never exercised the cached-value path" at all).

    [Fact]
    public void Absorb_RowAppendedToSheetWithFormulaColumn_IsAddedAndEvaluated()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("orders.c7", Fixtures.GoodWithFormula);

        byte[] xlsxBytes = GenerateXlsx(file);
        // A1: a person appends a row by typing only the input columns (id/数量/単価) and leaves
        // 小計 (the formula column) untouched -- a spreadsheet does not fill a formula into a
        // plain range's new row by itself, so D4 ends up with neither a formula nor a cached
        // value. This is the owner's own repro (handoff/016-to-design.md's "C5 formula after
        // append = ''").
        byte[] edited = EditWorkbook(xlsxBytes, ws =>
        {
            ws.Cell(4, 1).SetValue("a3");
            ws.Cell(4, 2).SetValue(7);
            ws.Cell(4, 3).SetValue(10.00);
        });
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        // ★ The added row lands in the text with its formula-column field empty (C7 §4), exactly
        // like every other row -- not a failure, and not a stored value either.
        string expected = Fixtures.GoodWithFormula.TrimEnd('\n') + "\na3\t7\t10.00\t\n";
        Assert.Equal(expected, File.ReadAllText(file));

        // ★★ The real proof of A1: the appended row's formula column is evaluated by the
        // *column's* formula ([@数量] * [@単価] = 7 * 10.00 = 70.00), not left blank or dropped.
        (int evalExit, string evalStdout, string evalStderr) = CliRunner.Run("eval", file);
        Assert.Equal(0, evalExit);
        Assert.Equal(string.Empty, evalStderr);
        Assert.Contains("a3\t70.00", evalStdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Absorb_AppendedRowWithCopiedFormula_IsCrossChecked()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("orders.c7", Fixtures.GoodWithFormula);

        byte[] xlsxBytes = GenerateXlsx(file);
        // A2: unlike A1, this appended row's formula cell carries an actual formula (a person
        // copied it down) -- C7 §10.1 says this goes through the *ordinary* §5.4 cross-check, not
        // a free pass just because the row is new. Corrupting its cached value must still fail
        // the same way it would for a pre-existing row (Absorb_FailsOnCorruptedCachedValue).
        byte[] edited = EditWorkbook(xlsxBytes, ws =>
        {
            ws.Cell(4, 1).SetValue("a3");
            ws.Cell(4, 2).SetValue(7);
            ws.Cell(4, 3).SetValue(10.00);
            ws.Cell(4, 4).FormulaA1 = "=B4*C4";
        });

        byte[] corrupted = XlsxCorruption.WithCachedValueReplaced(edited, "注文", "D4", "999999");
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), corrupted);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("D4", stderr, StringComparison.Ordinal);
        Assert.Contains("disagrees", stderr, StringComparison.Ordinal);
        // ★ A2 must reuse the normal §5.4 wording, not A1's "column formula applies" silence, and
        // not A3/A4's "no formula" wording either -- the cell *has* a formula here.
        Assert.DoesNotContain("no cached value", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Absorb_AppendedRowWithLiteralInFormulaColumn_FailsNamingTheCell()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("orders.c7", Fixtures.GoodWithFormula);
        byte[] originalBytes = File.ReadAllBytes(file);

        byte[] xlsxBytes = GenerateXlsx(file);
        // A3: the appended row's formula cell has a typed-in literal value but no formula at all
        // -- unlike A1 (nothing there), this cannot be silently accepted as the row's value (C7
        // §4: a formula column's value is always computed), so it must fail and name the cell.
        byte[] edited = EditWorkbook(xlsxBytes, ws =>
        {
            ws.Cell(4, 1).SetValue("a3");
            ws.Cell(4, 2).SetValue(7);
            ws.Cell(4, 3).SetValue(10.00);
            ws.Cell(4, 4).SetValue(70.00);
        });
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("D4", stderr, StringComparison.Ordinal);
        Assert.Contains("value but no formula", stderr, StringComparison.Ordinal);
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    [Fact]
    public void Absorb_FormulaClearedInExistingRow_FailsWithAccurateReason()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("orders.c7", Fixtures.GoodWithFormula);
        byte[] originalBytes = File.ReadAllBytes(file);

        byte[] xlsxBytes = GenerateXlsx(file);
        // A4/A5: a1 (row 2) already existed before this edit -- clearing its formula cell (D2)
        // entirely (no formula, no value left behind) must still fail, but the reason must not be
        // the "no cached value" wording (C7 §10.1 reserves that for "formula present, value
        // missing", A2/A5) -- it must say the formula was removed instead.
        byte[] edited = EditWorkbook(xlsxBytes, ws => ws.Cell(2, 4).Clear());
        File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), edited);

        (int exitCode, _, string stderr) = CliRunner.Run("absorb", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("D2", stderr, StringComparison.Ordinal);
        Assert.Contains("removed", stderr, StringComparison.Ordinal);
        Assert.Contains("exception entry", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("no cached value", stderr, StringComparison.Ordinal);
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    /// <summary>Runs 'tsheet xlsx' for <paramref name="file"/> and returns the generated xlsx's
    /// bytes (the CLI already wrote them to disk too; this just avoids every caller re-reading the
    /// file itself).</summary>
    private static byte[] GenerateXlsx(string file)
    {
        (int exitCode, _, string stderr) = CliRunner.Run("xlsx", file);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        return File.ReadAllBytes(Path.ChangeExtension(file, ".xlsx"));
    }

    /// <summary>Opens <paramref name="xlsxBytes"/> via ClosedXML (standing in for a person editing
    /// it in Excel/LibreOffice), applies <paramref name="edit"/> to its one worksheet, and returns
    /// the re-saved bytes -- mirrors XlsxRoundTripTests.EditedRoundTrip_OnlyTheEditedRowChanges's
    /// pattern (Tsheet.Xlsx.Tests) for the same reason: a real save is internally consistent, so
    /// recalculating before saving is what "the edit a real editor would have produced" means.</summary>
    private static byte[] EditWorkbook(byte[] xlsxBytes, Action<IXLWorksheet> edit)
    {
        using var workbook = new XLWorkbook(new MemoryStream(xlsxBytes));
        IXLWorksheet ws = workbook.Worksheets.First();
        edit(ws);
        workbook.RecalculateAllFormulas();

        using var ms = new MemoryStream();
        workbook.SaveAs(ms, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        return ms.ToArray();
    }
}
