using System.Text;

namespace Tsheet.Cli.Tests;

/// <summary>★(依頼 2026-09-24「新規作成して編集に入るコマンドを作って欲しい」→ 選択
/// 「Excel で見出しから書く」、「Windows のコンテキストメニューから c7 ファイルを新規作成」): `tsheet new`
/// opens an empty workbook and reads each save the way `import` does; `open` of an empty file
/// (what Explorer's New menu makes) is the same session.</summary>
public sealed class NewCommandTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly string TypedItems =
        $"{FakeEditorPath.ExecutablePath} typecells A1 id B1 name C1 price A2 potion B2 ポーション C2 50 A3 ether B3 エーテル C3 120";

    private static readonly string ExpectedItems = string.Join('\n',
        "---",
        "c7: \"1.7\"",
        "sheet: Items",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  name: { type: str }",
        "  price: { type: int }",
        "---",
        "id\tname\tprice",
        "potion\tポーション\t50",
        "ether\tエーテル\t120") + "\n";

    [Fact]
    public void New_WritesTheBookFromWhatIsTypedAndSaved()
    {
        using var dir = new TempDir();
        string file = dir.FilePath("Items.c7");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("new", file, "--editor", TypedItems, "--once");

        Assert.True(exitCode == 0, stderr);
        Assert.Equal(Utf8NoBom.GetBytes(ExpectedItems), File.ReadAllBytes(file));
        Assert.Contains("Inferred column types:", stdout, StringComparison.Ordinal);
        // A header typed into the empty workbook's (bold) row 1 is tsheet's own default look.
        Assert.False(File.Exists(dir.FilePath("Items.c7layout")), "a new book with no look of its own must not get a layout file.");

        // ... and from then on it is an ordinary book.
        Assert.Equal(0, CliRunner.Run("check", file).ExitCode);
    }

    [Fact]
    public void New_TakesImportsOverrides_AndASheetName()
    {
        using var dir = new TempDir();
        string file = dir.FilePath("Items.c7");

        (int exitCode, _, string stderr) = CliRunner.Run(
            "new", file, "--sheet", "items", "--type", "price=fixed(2)", "--editor", TypedItems, "--once");

        Assert.True(exitCode == 0, stderr);
        string text = File.ReadAllText(file);
        Assert.Contains("sheet: items\n", text, StringComparison.Ordinal);
        Assert.Contains("price: { type: fixed(2) }", text, StringComparison.Ordinal);
        Assert.Contains("potion\tポーション\t50.00\n", text, StringComparison.Ordinal);
    }

    /// <summary>★ 報告 2026-09-25: typed a few cells into the new workbook in LibreOffice and saved
    /// -- no .c7. LibreOffice rewrites its lock file on every save, before the content lands; the
    /// watch took that for the editor closing, said "nothing was saved", and the save landed after.</summary>
    [Fact]
    public void New_LockRewrittenDuringTheSave_StillWritesTheBook()
    {
        using var dir = new TempDir();
        string file = dir.FilePath("Items.c7");
        string xlsxPath = dir.FilePath("Items.xlsx");
        string lockPath = dir.FilePath(".~lock.Items.xlsx#");
        string typed = TypedItems.Replace(" typecells ", $" relock {lockPath} 300 typecells ", StringComparison.Ordinal);

        (int exitCode, _, string stderr) = CliRunner.Run("new", file, "--editor", typed, "--timeout", "15");

        Assert.True(exitCode == 0, stderr);
        Assert.Equal(Utf8NoBom.GetBytes(ExpectedItems), File.ReadAllBytes(file));
        Assert.False(File.Exists(xlsxPath), "expected the xlsx to be removed once the editor really closed, every save taken.");
    }

    /// <summary>★ 依頼 2026-09-25: a save that cannot be taken ends a new book's session with where
    /// the typing is -- not with "nothing was saved".</summary>
    [Fact]
    public void New_SaveThatKeepsFailing_SaysWhereTheTypingIs()
    {
        using var dir = new TempDir();
        string file = dir.FilePath("Items.c7");
        string xlsxPath = dir.FilePath("Items.xlsx");
        string editorCmd = $"{FakeEditorPath.ExecutablePath} relock {dir.FilePath(".~lock.Items.xlsx#")} 0 garbage";

        (int exitCode, string stdout, _) = CliRunner.Run("new", file, "--editor", editorCmd, "--timeout", "30");

        Assert.Equal(1, exitCode);
        Assert.False(File.Exists(file));
        Assert.Equal("this is not an xlsx", File.ReadAllText(xlsxPath));
        Assert.Contains($"no save could be taken, so '{file}' was not created -- what was typed is still in '{xlsxPath}'", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("nothing was saved", stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(file + ".tsheet-status.json"), "the status file keeps why the save was not taken.");
    }

    /// <summary>The Windows Explorer path: New → an empty .c7 → double-click (= `tsheet &lt;file&gt;`).</summary>
    [Fact]
    public void Open_OfAnEmptyFile_IsANewBook()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("Items.c7", "");

        (int exitCode, _, string stderr) = CliRunner.Run(file, "--editor", TypedItems, "--once");

        Assert.True(exitCode == 0, stderr);
        Assert.Equal(Utf8NoBom.GetBytes(ExpectedItems), File.ReadAllBytes(file));
    }

    [Fact]
    public void New_RefusesAFileThatAlreadyHoldsABook()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);

        (int exitCode, _, string stderr) = CliRunner.Run("new", file, "--editor", TypedItems, "--once");

        Assert.Equal(1, exitCode);
        Assert.Contains("already exists -- to edit it: tsheet open", stderr, StringComparison.Ordinal);
        Assert.Equal(Utf8NoBom.GetBytes(Fixtures.EnemyForXlsxRoundTrip), File.ReadAllBytes(file));
        Assert.False(File.Exists(dir.FilePath("enemy.xlsx")));
    }

    [Fact]
    public void New_WhenNothingIsSaved_LeavesNothingBehind()
    {
        using var dir = new TempDir();
        string file = dir.FilePath("Items.c7");

        (int exitCode, string stdout, _) = CliRunner.Run("new", file, "--editor", $"{FakeEditorPath.ExecutablePath} noop 0", "--timeout", "1");

        Assert.Equal(0, exitCode);
        Assert.Contains("nothing was saved, so", stdout, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(dir.Path));
    }

    [Fact]
    public void New_AnXlsxAlreadyThere_IsKeptAside_NotOverwritten()
    {
        using var dir = new TempDir();
        string file = dir.FilePath("Items.c7");
        dir.WriteFile("Items.xlsx", "somebody's own workbook");

        (int exitCode, _, string stderr) = CliRunner.Run("new", file, "--editor", TypedItems, "--once");

        Assert.True(exitCode == 0, stderr);
        string kept = Assert.Single(Directory.GetFiles(dir.Path, "Items.kept-*.xlsx"));
        Assert.Equal("somebody's own workbook", File.ReadAllText(kept));
        Assert.Contains("tsheet import", stderr, StringComparison.Ordinal);
        Assert.Equal(Utf8NoBom.GetBytes(ExpectedItems), File.ReadAllBytes(file));
    }

    [Fact]
    public void BlankWorkbook_SheetName_IsTheFileName_MadeAcceptableToASpreadsheet()
    {
        Assert.Equal("Items", Tsheet.Xlsx.XlsxBlankWorkbook.SheetNameFor("/x/Items.c7"));
        Assert.Equal("新しい tsheet C7 table", Tsheet.Xlsx.XlsxBlankWorkbook.SheetNameFor(@"新しい tsheet C7 table.c7"));
        Assert.Equal("a_b_c", Tsheet.Xlsx.XlsxBlankWorkbook.SheetNameFor("a[b]c.c7"));
        Assert.Equal(31, Tsheet.Xlsx.XlsxBlankWorkbook.SheetNameFor(new string('x', 40) + ".c7").Length);
        Assert.Equal("Sheet1", Tsheet.Xlsx.XlsxBlankWorkbook.SheetNameFor("''.c7"));
    }
}
