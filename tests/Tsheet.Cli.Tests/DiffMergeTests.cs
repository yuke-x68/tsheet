namespace Tsheet.Cli.Tests;

/// <summary>
/// task006b completion criteria: <c>diff</c> and <c>merge</c> correspond columns by name and rows
/// by key (C7 §6) -- never by position. Every fixture here uses a Japanese sheet name, column
/// names, and key values (task006b criterion 3): sheet <c>在庫</c> ("inventory"), key column
/// <c>商品ID</c> ("product ID"), data columns <c>数量</c> ("quantity") and <c>単価</c> ("unit
/// price"), key values 商品ID one of りんご/バナナ/みかん/いちご (apple/banana/mandarin/strawberry).
/// </summary>
public sealed class DiffMergeTests
{
    private static readonly (string Name, string Type)[] NormalColumns =
    [
        ("商品ID", "str"),
        ("数量", "int"),
        ("単価", "fixed(2)"),
    ];

    private static readonly (string Name, string Type)[] SwappedColumns =
    [
        ("商品ID", "str"),
        ("単価", "fixed(2)"),
        ("数量", "int"),
    ];

    private static string BuildDoc((string Name, string Type)[] columns, IEnumerable<IReadOnlyList<string>> rows)
    {
        var lines = new List<string>
        {
            "---",
            "c7: \"1.1\"",
            "sheet: 在庫",
            "mode: table",
            "key: [商品ID]",
            "columns:",
        };
        foreach ((string name, string type) in columns)
        {
            lines.Add($"  {name}: {{ type: {type} }}");
        }
        lines.Add("---");
        lines.Add(string.Join('\t', columns.Select(c => c.Name)));
        foreach (IReadOnlyList<string> row in rows)
        {
            lines.Add(string.Join('\t', row));
        }
        return string.Join('\n', lines) + "\n";
    }

    private static string BaseDoc() => BuildDoc(NormalColumns,
    [
        ["りんご", "10", "120.50"],
        ["バナナ", "5", "80.00"],
        ["みかん", "20", "50.00"],
    ]);

    // -------------------------------------------------------------------
    // diff
    // -------------------------------------------------------------------

    [Fact]
    public void Diff_IdenticalFiles_ReportsNoDifferences_AndExitCodeZeroEvenWithExitCodeFlag()
    {
        using var dir = new TempDir();
        string a = dir.WriteFile("a.c7", BaseDoc());
        string b = dir.WriteFile("b.c7", BaseDoc());

        (int exitCode, string stdout, string stderr) = CliRunner.Run("diff", a, b, "--exit-code");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("no differences", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Diff_ColumnOrderSwapped_ReportsNoDifferences()
    {
        using var dir = new TempDir();
        string a = dir.WriteFile("a.c7", BaseDoc());
        string b = dir.WriteFile("b.c7", BuildDoc(SwappedColumns,
        [
            ["りんご", "120.50", "10"],
            ["バナナ", "80.00", "5"],
            ["みかん", "50.00", "20"],
        ]));

        (int exitCode, string stdout, string stderr) = CliRunner.Run("diff", a, b, "--exit-code");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("no differences", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Diff_RowInsertedAtFront_OnlyReportsTheInsertedRow()
    {
        using var dir = new TempDir();
        string a = dir.WriteFile("a.c7", BaseDoc());
        string b = dir.WriteFile("b.c7", BuildDoc(NormalColumns,
        [
            ["いちご", "1", "300.00"], // inserted at the front
            ["りんご", "10", "120.50"],
            ["バナナ", "5", "80.00"],
            ["みかん", "20", "50.00"],
        ]));

        (int exitCode, string stdout, _) = CliRunner.Run("diff", a, b, "--exit-code");

        Assert.Equal(1, exitCode);
        Assert.Contains("いちご", stdout, StringComparison.Ordinal);
        Assert.Contains("only in the second file", stdout, StringComparison.Ordinal);
        // The unmoved rows must not be reported as changed just because a row was inserted ahead
        // of them -- this is the direct evidence that rows correspond by key, not by position.
        Assert.DoesNotContain("りんご", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("バナナ", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("みかん", stdout, StringComparison.Ordinal);
        Assert.Single(stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void Diff_RowRemoved_ReportsOnlyThatRow()
    {
        using var dir = new TempDir();
        string a = dir.WriteFile("a.c7", BaseDoc());
        string b = dir.WriteFile("b.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "10", "120.50"],
            ["バナナ", "5", "80.00"],
        ]));

        (int exitCode, string stdout, _) = CliRunner.Run("diff", a, b, "--exit-code");

        Assert.Equal(1, exitCode);
        Assert.Contains("みかん", stdout, StringComparison.Ordinal);
        Assert.Contains("only in the first file", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("りんご", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("バナナ", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Diff_CellChanged_ReportsOnlyThatCell()
    {
        using var dir = new TempDir();
        string a = dir.WriteFile("a.c7", BaseDoc());
        string b = dir.WriteFile("b.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "10", "120.50"],
            ["バナナ", "7", "80.00"], // 数量 changed 5 -> 7
            ["みかん", "20", "50.00"],
        ]));

        (int exitCode, string stdout, _) = CliRunner.Run("diff", a, b, "--exit-code");

        Assert.Equal(1, exitCode);
        Assert.Contains("バナナ", stdout, StringComparison.Ordinal);
        Assert.Contains("数量", stdout, StringComparison.Ordinal);
        Assert.Contains("changed", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("りんご", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("みかん", stdout, StringComparison.Ordinal);
        Assert.Single(stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void Diff_WithoutExitCodeFlag_AlwaysReturnsZero_EvenWhenDifferencesExist()
    {
        using var dir = new TempDir();
        string a = dir.WriteFile("a.c7", BaseDoc());
        string b = dir.WriteFile("b.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "10", "120.50"],
            ["バナナ", "7", "80.00"],
            ["みかん", "20", "50.00"],
        ]));

        (int exitCode, string stdout, _) = CliRunner.Run("diff", a, b);

        Assert.Equal(0, exitCode);
        Assert.Contains("changed", stdout, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------
    // merge
    // -------------------------------------------------------------------

    [Fact]
    public void Merge_NonOverlappingEdits_Succeeds_AndKeepsBothChanges()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", BaseDoc());
        string oursFile = dir.WriteFile("ours.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "10", "120.50"],
            ["バナナ", "7", "80.00"], // ours changes バナナ's 数量
            ["みかん", "20", "50.00"],
        ]));
        string theirsFile = dir.WriteFile("theirs.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "10", "120.50"],
            ["バナナ", "5", "80.00"],
            ["みかん", "20", "55.00"], // theirs changes みかん's 単価
        ]));
        string outFile = dir.FilePath("out.c7");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.True(File.Exists(outFile));

        string merged = File.ReadAllText(outFile);
        Assert.Contains("バナナ\t7\t80.00", merged, StringComparison.Ordinal);
        Assert.Contains("みかん\t20\t55.00", merged, StringComparison.Ordinal);
        Assert.Contains("りんご\t10\t120.50", merged, StringComparison.Ordinal);
    }

    [Fact]
    public void Merge_SameCellConflict_Fails_AndWritesTheConflictMarked_NotABook()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", BaseDoc());
        string oursFile = dir.WriteFile("ours.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "11", "120.50"], // ours changes りんご's 数量 to 11
            ["バナナ", "5", "80.00"],
            ["みかん", "20", "50.00"],
        ]));
        string theirsFile = dir.WriteFile("theirs.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "99", "120.50"], // theirs changes the *same* cell to 99
            ["バナナ", "5", "80.00"],
            ["みかん", "20", "50.00"],
        ]));
        string outFile = dir.FilePath("out.c7");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.Contains("りんご", stderr, StringComparison.Ordinal);
        Assert.Contains("数量", stderr, StringComparison.Ordinal);
        // The defining behavior under test: a conflict must never be resolved by silently taking
        // one side. ★ R24 (2026-09-26): <out> is written -- as a git driver it is %A, and leaving it
        // alone left "ours" there as a valid book -- but with both values marked, under a first
        // section that makes it fail to read until someone has resolved it.
        string marked = File.ReadAllText(outFile);
        Assert.StartsWith("---\ntsheet-merge-conflict: 1\n---\n", marked, StringComparison.Ordinal);
        Assert.Contains("<<<<<<< ours (sheet '在庫' row (商品ID=りんご))\nりんご\t11\t120.50\n=======\nりんご\t99\t120.50\n>>>>>>> theirs", marked, StringComparison.Ordinal);
        Assert.Equal(1, CliRunner.Run("check", outFile).ExitCode);
    }

    [Fact]
    public void Merge_Conflict_OverwritesTheOutputFile_AsAGitDriverMust()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", BaseDoc());
        string oursFile = dir.WriteFile("ours.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "11", "120.50"],
            ["バナナ", "5", "80.00"],
            ["みかん", "20", "50.00"],
        ]));
        string theirsFile = dir.WriteFile("theirs.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "99", "120.50"],
            ["バナナ", "5", "80.00"],
            ["みかん", "20", "50.00"],
        ]));
        string outFile = dir.WriteFile("out.c7", "unrelated pre-existing content\n");
        byte[] before = File.ReadAllBytes(outFile);

        (int exitCode, _, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.NotEqual(before, File.ReadAllBytes(outFile));
        Assert.Contains("tsheet-merge-conflict", File.ReadAllText(outFile), StringComparison.Ordinal);
    }

    [Fact]
    public void Merge_MultipleConflicts_ReportsAllOfThem_NotJustTheFirst()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", BaseDoc());
        string oursFile = dir.WriteFile("ours.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "11", "120.50"], // conflict 1: 数量
            ["バナナ", "5", "85.00"],   // conflict 2: 単価
            ["みかん", "20", "50.00"],
        ]));
        string theirsFile = dir.WriteFile("theirs.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "99", "120.50"],
            ["バナナ", "5", "90.00"],
            ["みかん", "20", "50.00"],
        ]));
        string outFile = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.Equal(1, exitCode);
        string[] conflictLines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(conflictLines.Length >= 2, $"expected at least 2 conflict lines, got:\n{stderr}");
        Assert.Contains(conflictLines, l => l.Contains("りんご", StringComparison.Ordinal) && l.Contains("数量", StringComparison.Ordinal));
        Assert.Contains(conflictLines, l => l.Contains("バナナ", StringComparison.Ordinal) && l.Contains("単価", StringComparison.Ordinal));
        Assert.Equal(1, CliRunner.Run("check", outFile).ExitCode);
    }

    [Fact]
    public void Merge_Output_IsCanonical_AndPassesCheck()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", BaseDoc());
        string oursFile = dir.WriteFile("ours.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "10", "120.50"],
            ["バナナ", "7", "80.00"],
            ["みかん", "20", "50.00"],
        ]));
        string theirsFile = dir.WriteFile("theirs.c7", BaseDoc());
        string outFile = dir.FilePath("out.c7");

        (int mergeExit, _, string mergeStderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);
        Assert.Equal(0, mergeExit);
        Assert.Equal(string.Empty, mergeStderr);

        (int fmtExit, _, string fmtStderr) = CliRunner.Run("fmt", outFile, "--check");
        Assert.Equal(0, fmtExit);
        Assert.Equal(string.Empty, fmtStderr);

        (int checkExit, _, string checkStderr) = CliRunner.Run("check", outFile);
        Assert.Equal(0, checkExit);
        Assert.Equal(string.Empty, checkStderr);
    }

    [Fact]
    public void Merge_RowAddedByOursOnly_IsIncludedInOutput()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", BaseDoc());
        string oursFile = dir.WriteFile("ours.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "10", "120.50"],
            ["バナナ", "5", "80.00"],
            ["みかん", "20", "50.00"],
            ["いちご", "3", "300.00"], // ours adds a new row
        ]));
        string theirsFile = dir.WriteFile("theirs.c7", BaseDoc());
        string outFile = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("いちご\t3\t300.00", File.ReadAllText(outFile), StringComparison.Ordinal);
    }

    [Fact]
    public void Merge_RowDeletedByTheirsOnly_UnmodifiedByOurs_IsDropped()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", BaseDoc());
        string oursFile = dir.WriteFile("ours.c7", BaseDoc()); // ours never touches みかん
        string theirsFile = dir.WriteFile("theirs.c7", BuildDoc(NormalColumns,
        [
            ["りんご", "10", "120.50"],
            ["バナナ", "5", "80.00"],
            // theirs deletes みかん
        ]));
        string outFile = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.DoesNotContain("みかん", File.ReadAllText(outFile), StringComparison.Ordinal);
    }

    // ---- ★(利用者の報告 R24/R25/R26, 2026-09-26): sheet by sheet first. -----------------

    private static string Section(string sheet, string mode, string columnsYaml, string body) =>
        $"---\nc7: \"1.7\"\nsheet: {sheet}\nmode: {mode}\n{columnsYaml}---\n{body}";

    private static string Table(string sheet, (string Name, string Type)[] columns, params string[] rows) =>
        Section(sheet, "table", "key: [id]\ncolumns:\n" + string.Concat(columns.Select(c => $"  {c.Name}: {{ type: {c.Type} }}\n")),
            string.Join('\t', columns.Select(c => c.Name)) + "\n" + string.Concat(rows.Select(r => r + "\n")));

    private static readonly (string Name, string Type)[] IdX = [("id", "str"), ("x", "int")];
    private static readonly (string Name, string Type)[] IdY = [("id", "str"), ("y", "int")];

    /// <summary>R25, the report's own shape: ours inserts a column into A and adds a sheet C; theirs
    /// only changes rows of B. Each sheet was changed by one side only, so each is taken from it.</summary>
    [Fact]
    public void Merge_SheetsChangedByOneSideOnly_AreTakenWhole_ColumnsAndAddedSheetsIncluded()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", Table("A", IdX, "a\t1", "b\t2") + Table("B", IdY, "p\t1", "q\t2"));
        string oursFile = dir.WriteFile("ours.c7",
            Table("A", [("id", "str"), ("z", "str"), ("x", "int")], "a\tza\t1", "b\tzb\t2") + Table("B", IdY, "p\t1", "q\t2") + Table("C", [("id", "str"), ("w", "int")], "c\t9"));
        string theirsFile = dir.WriteFile("theirs.c7", Table("A", IdX, "a\t1", "b\t2") + Table("B", IdY, "p\t1", "q\t5", "r\t3"));
        string outFile = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.True(exitCode == 0, stderr);
        string expected = Table("A", [("id", "str"), ("z", "str"), ("x", "int")], "a\tza\t1", "b\tzb\t2") + Table("B", IdY, "p\t1", "q\t5", "r\t3") + Table("C", [("id", "str"), ("w", "int")], "c\t9");
        Assert.Equal(expected, File.ReadAllText(outFile));
    }

    /// <summary>Found while doing R25: the merged file used to be base's text with only the rows
    /// replaced -- one side's change to a column's type, or to a grid section, was dropped without a
    /// word while the merge said it succeeded.</summary>
    [Fact]
    public void Merge_OneSidesFrontMatterAndGridChanges_AreKept_NotDroppedSilently()
    {
        using var dir = new TempDir();
        string grid = Section("memo", "grid", "", "note\there\n");
        string baseFile = dir.WriteFile("base.c7", Table("A", IdX, "a\t1", "b\t2") + grid);
        string oursFile = dir.WriteFile("ours.c7", Table("A", [("id", "str"), ("x", "str")], "a\t1", "b\t2") + Section("memo", "grid", "", "note\tchanged by ours\n"));
        string theirsFile = dir.WriteFile("theirs.c7", Table("A", IdX, "a\t1", "b\t3") + grid);
        string outFile = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.True(exitCode == 0, stderr);
        Assert.Equal(Table("A", [("id", "str"), ("x", "str")], "a\t1", "b\t3") + Section("memo", "grid", "", "note\tchanged by ours\n"), File.ReadAllText(outFile));
    }

    /// <summary>R26: a sheet both sides changed, one of them its columns -- the conflict says which
    /// side did what, and is written marked: whole sheet against whole sheet.</summary>
    [Fact]
    public void Merge_BothChangedASheet_OneItsColumns_SaysWhoDidWhat_AndMarksTheWholeSheet()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", Table("A", IdX, "a\t1", "b\t2") + Table("B", IdY, "p\t1"));
        string oursFile = dir.WriteFile("ours.c7", Table("A", [("id", "str"), ("x", "int"), ("u", "str")], "a\t1\tu1", "b\t2\tu2") + Table("B", IdY, "p\t1"));
        string theirsFile = dir.WriteFile("theirs.c7", Table("A", IdX, "a\t1", "b\t7", "c\t3") + Table("B", IdY, "p\t4"));
        string outFile = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.Equal(1, exitCode);
        Assert.Contains("sheet 'A': ours added column(s) u; theirs changed 1 row(s), added 1 row(s).", stderr, StringComparison.Ordinal);
        string marked = File.ReadAllText(outFile);
        Assert.Contains("<<<<<<< ours (sheet 'A')\n---\n", marked, StringComparison.Ordinal);
        Assert.Contains(">>>>>>> theirs (sheet 'A')\n", marked, StringComparison.Ordinal);
        Assert.Contains("id\ty\np\t4\n", marked, StringComparison.Ordinal); // B still merged (theirs only)
        Assert.Equal(1, CliRunner.Run("check", outFile).ExitCode);
    }

    /// <summary>A marked file is the merge as far as it went: resolving the marked rows and deleting
    /// the first section leaves a valid book with both sides' other changes in it.</summary>
    [Fact]
    public void Merge_MarkedRows_OnceResolved_LeaveAValidBookWithEverythingElseMerged()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", Table("A", IdX, "a\t1", "b\t2", "c\t3"));
        string oursFile = dir.WriteFile("ours.c7", Table("A", IdX, "a\t10", "b\t20", "c\t3"));
        string theirsFile = dir.WriteFile("theirs.c7", Table("A", IdX, "a\t1", "b\t21", "c\t30"));
        string outFile = dir.FilePath("out.c7");

        Assert.Equal(1, CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile).ExitCode);

        List<string> lines = File.ReadAllText(outFile).Split('\n').ToList();
        int second = lines.FindIndex(3, l => l == "---"); // the book's own first section starts here
        List<string> resolved = lines.Skip(second).ToList();
        int split = resolved.IndexOf("=======");
        resolved.RemoveRange(split, 3); // "=======", theirs' b, ">>>>>>> theirs" -- keep ours' b
        resolved.RemoveAll(l => l.StartsWith("<<<<<<< ", StringComparison.Ordinal));
        File.WriteAllText(outFile, string.Join('\n', resolved));

        Assert.Equal(0, CliRunner.Run("check", outFile).ExitCode);
        Assert.Equal(Table("A", IdX, "a\t10", "b\t20", "c\t30"), File.ReadAllText(outFile));
    }

    /// <summary>A side that is not a valid book cannot be compared at all: the whole of ours against
    /// the whole of theirs, still under the first section.</summary>
    [Fact]
    public void Merge_ASideThatIsNotAValidBook_IsWrittenWholeAgainstTheOther()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", Table("A", IdX, "a\t1"));
        string oursFile = dir.WriteFile("ours.c7", Table("A", IdX, "a\t2"));
        string theirsFile = dir.WriteFile("theirs.c7", Table("A", IdX, "a\tnot-a-number"));
        string outFile = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.Equal(1, exitCode);
        Assert.Contains("theirs is not a valid book", stderr, StringComparison.Ordinal);
        string marked = File.ReadAllText(outFile);
        Assert.Contains("<<<<<<< ours (the whole file)\n" + Table("A", IdX, "a\t2") + "=======\n" + Table("A", IdX, "a\tnot-a-number") + ">>>>>>> theirs (the whole file)\n", marked, StringComparison.Ordinal);
        Assert.Equal(1, CliRunner.Run("check", outFile).ExitCode);
    }

    /// <summary>No base (git hands a driver an empty one when both sides added the file): sections
    /// each side added are both taken.</summary>
    [Fact]
    public void Merge_EmptyBase_BothSidesAddedDifferentSheets_TakesBoth()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", "");
        string oursFile = dir.WriteFile("ours.c7", Table("A", IdX, "a\t1"));
        string theirsFile = dir.WriteFile("theirs.c7", Table("B", IdY, "p\t1"));
        string outFile = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.True(exitCode == 0, stderr);
        Assert.Equal(Table("A", IdX, "a\t1") + Table("B", IdY, "p\t1"), File.ReadAllText(outFile));
    }

    /// <summary>A side that only reordered the rows (or the columns) keeps its order when the other
    /// side changed values in the same sheet.</summary>
    [Fact]
    public void Merge_OneSidesReorderOfRowsAndColumns_IsKept()
    {
        using var dir = new TempDir();
        string baseFile = dir.WriteFile("base.c7", Table("A", [("id", "str"), ("x", "int"), ("y", "int")], "a\t1\t1", "b\t2\t2", "c\t3\t3"));
        string oursFile = dir.WriteFile("ours.c7", Table("A", [("id", "str"), ("y", "int"), ("x", "int")], "c\t3\t3", "b\t2\t2", "a\t1\t1"));
        string theirsFile = dir.WriteFile("theirs.c7", Table("A", [("id", "str"), ("x", "int"), ("y", "int")], "a\t1\t1", "b\t20\t2", "c\t3\t3"));
        string outFile = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("merge", baseFile, oursFile, theirsFile, "-o", outFile);

        Assert.True(exitCode == 0, stderr);
        Assert.Equal(Table("A", [("id", "str"), ("y", "int"), ("x", "int")], "c\t3\t3", "b\t2\t20", "a\t1\t1"), File.ReadAllText(outFile));
    }
}
