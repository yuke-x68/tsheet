namespace Tsheet.Cli.Tests;

/// <summary>task006a2 completion criteria: `check` succeeds on a healthy file and fails on each of
/// the five named defect shapes, never writing the file either way; a file with more than one
/// defect reports all of them, not just the first (C7 §8.2).</summary>
public sealed class CheckCommandTests
{
    [Fact]
    public void Succeeds_OnHealthyFile_AndDoesNotWrite()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, string stdout, string stderr) = CliRunner.Run("check", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.NotEmpty(stdout);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void Fails_OnDuplicateKey()
    {
        AssertCheckFails(Fixtures.DuplicateKeyOnly, "Duplicate key");
    }

    [Fact]
    public void Fails_OnDisallowedFunction()
    {
        AssertCheckFails(Fixtures.DisallowedFunction, "disallowed function");
    }

    [Fact]
    public void Fails_OnOutOfScopeReference()
    {
        AssertCheckFails(Fixtures.OutOfScopeReference, "out of v1 scope");
    }

    [Fact]
    public void Fails_OnUnknownC7Version()
    {
        AssertCheckFails(Fixtures.UnknownVersion, "Unsupported c7 version");
    }

    [Fact]
    public void Fails_OnColumnNameWithBracket()
    {
        AssertCheckFails(Fixtures.ColumnNameWithBracket, "must not contain");
    }

    /// <summary>task013 B1/B2 (C7 §6, v1.4): a missing (\N) key column value is a Key error, the
    /// same as a duplicate -- and both rows in the fixture must be reported, not just the first
    /// (C7 §8.2).</summary>
    [Fact]
    public void Check_MissingKeyValue_IsKeyError()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("bad.c7", Fixtures.MissingKeyValue);
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, _, string stderr) = CliRunner.Run("check", file);

        Assert.Equal(1, exitCode);
        string[] errorLines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, errorLines.Count(l => l.StartsWith("[Key]", StringComparison.Ordinal)));
        Assert.Contains(errorLines, l => l.Contains("missing", StringComparison.Ordinal));
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    /// <summary>C7 §7.1 (v1.5, D20) / task018 A5, A6: an exception entry whose key names no row in
    /// the target table must fail `check` through the real CLI path (not just the library API),
    /// exit non-zero, and print the dangling key so a person who wrote this file today -- when it
    /// used to pass -- knows exactly which line to fix.</summary>
    [Fact]
    public void Check_FileWithDanglingExceptionEntry_ExitsNonZeroAndPrintsTheKey()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("dangling.c7", Fixtures.F(
            "---",
            "c7: \"1.4\"",
            "sheet: 敵",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  攻撃力: { type: int }",
            "---",
            "id\t攻撃力",
            "goblin\t100",
            "---",
            "c7: \"1.4\"",
            "sheet: 敵",
            "mode: exceptions",
            "---",
            "id\tcolumn\tformula\tnote",
            "ghost\t攻撃力\t999\t\\N"));
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, _, string stderr) = CliRunner.Run("check", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("[Key]", stderr, StringComparison.Ordinal);
        Assert.Contains("ghost", stderr, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void FailureOutput_ListsEveryError_NotJustTheFirst()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("bad.c7", Fixtures.MultipleDefects);

        (int exitCode, _, string stderr) = CliRunner.Run("check", file);

        Assert.Equal(1, exitCode);
        string[] errorLines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(errorLines.Length >= 2, $"expected at least 2 error lines (one per defect), got:\n{stderr}");
        Assert.Contains(errorLines, l => l.Contains("Duplicate key", StringComparison.Ordinal));
        Assert.Contains(errorLines, l => l.Contains("not a valid", StringComparison.Ordinal));
    }

    /// <summary>task028 A3/D30 (R22, ★★本命): a same-section bare A1 reference (no leading
    /// identifier, no `!`) that leaked into stored text must fail `check` -- before this fix it
    /// passed straight through (the validator's net only covered a *sheet-qualified* A1 leak).</summary>
    [Fact]
    public void Check_BareA1RefThatCannotBeFolded_Fails()
    {
        AssertCheckFails(Fixtures.BareA1WholeColumnFormula, "out of v1 scope");
    }

    /// <summary>task028 A2/D30: the same net also catches the single-cell shape.</summary>
    [Fact]
    public void Check_BareSingleCellA1Ref_AlsoFails()
    {
        AssertCheckFails(Fixtures.BareA1SingleCellFormula, "out of v1 scope");
    }

    /// <summary>task028 A4/D30: the failure names the fix, not just the defect -- re-running
    /// `import` on the source workbook folds it automatically.</summary>
    [Fact]
    public void Check_BareA1RefFailure_SaysHowToFixIt()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("bad.c7", Fixtures.BareA1WholeColumnFormula);

        (int exitCode, _, string stderr) = CliRunner.Run("check", file);

        Assert.Equal(1, exitCode);
        Assert.Contains("import", stderr, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>task028 A6/D30 (★陰性対照): a grid section's cell *value* that happens to look
    /// like a bare A1 reference must never trip this net -- grid mode (§7.2) has no formula
    /// columns for it to check at all.</summary>
    [Fact]
    public void Check_GridSectionA1Formulas_AreUntouched()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("grid.c7", Fixtures.GridSectionWithA1LookingFormula);
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, _, string stderr) = CliRunner.Run("check", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    private static void AssertCheckFails(string fileText, string expectedMessageSubstring)
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("bad.c7", fileText);
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, _, string stderr) = CliRunner.Run("check", file);

        Assert.Equal(1, exitCode);
        Assert.Contains(expectedMessageSubstring, stderr, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(file));
    }
}
