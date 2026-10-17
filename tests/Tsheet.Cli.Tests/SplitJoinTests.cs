namespace Tsheet.Cli.Tests;

/// <summary>task006a2 completion criteria: `split` -> `join` round trips byte-for-byte, and both
/// commands' exit codes are 0/1.</summary>
public sealed class SplitJoinTests
{
    [Fact]
    public void SplitThenJoin_IsByteIdentical()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        string splitDir = Path.Combine(dir.Path, "sections");
        (int splitExit, string splitOut, string splitErr) = CliRunner.Run("split", file, "-d", splitDir);
        Assert.Equal(0, splitExit);
        Assert.Equal(string.Empty, splitErr);
        Assert.NotEmpty(splitOut);

        // Fixtures.EnemyForXlsxRoundTrip has 3 sections (table, exceptions, grid).
        Assert.Equal(3, Directory.GetFiles(splitDir).Length);

        string joined = dir.FilePath("joined.c7");
        (int joinExit, _, string joinErr) = CliRunner.Run("join", splitDir, "-o", joined);
        Assert.Equal(0, joinExit);
        Assert.Equal(string.Empty, joinErr);

        Assert.Equal(originalBytes, File.ReadAllBytes(joined));
    }

    [Fact]
    public void SplitThenJoin_OnSimpleSingleSectionFile_IsByteIdentical()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);
        byte[] originalBytes = File.ReadAllBytes(file);

        string splitDir = Path.Combine(dir.Path, "sections");
        (int splitExit, _, _) = CliRunner.Run("split", file, "-d", splitDir);
        Assert.Equal(0, splitExit);
        Assert.Single(Directory.GetFiles(splitDir));

        string joined = dir.FilePath("joined.c7");
        (int joinExit, _, _) = CliRunner.Run("join", splitDir, "-o", joined);
        Assert.Equal(0, joinExit);

        Assert.Equal(originalBytes, File.ReadAllBytes(joined));
    }

    [Fact]
    public void Split_FailsOnInvalidFile_AndWritesNothing()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("bad.c7", Fixtures.UnknownVersion);
        string splitDir = Path.Combine(dir.Path, "sections");

        (int exitCode, _, string stderr) = CliRunner.Run("split", file, "-d", splitDir);

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.False(Directory.Exists(splitDir));
    }

    [Fact]
    public void Join_FailsOnEmptyDirectory()
    {
        using var dir = new TempDir();
        string emptyDir = Path.Combine(dir.Path, "empty");
        Directory.CreateDirectory(emptyDir);
        string joined = dir.FilePath("joined.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("join", emptyDir, "-o", joined);

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
    }

    /// <summary>task012 B1/B2: a section holding a formula that references another section (C7
    /// §5.1 v1.3's cross-section reference, D12) is still split out successfully (exit 0, B2 --
    /// this is a fact being reported, not a failure), but `split` says it cannot be evaluated
    /// alone. The section it references (which has no cross-section formula of its own) is *not*
    /// flagged.</summary>
    [Fact]
    public void Split_ReportsSectionThatCannotBeEvaluatedAlone()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyWithCrossSectionReferenceForSplit);
        string splitDir = Path.Combine(dir.Path, "sections");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("split", file, "-d", splitDir);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("cannot be evaluated alone", stdout, StringComparison.Ordinal);

        string[] files = Directory.GetFiles(splitDir);
        Assert.Equal(2, files.Length);
        string enemyFileName = Path.GetFileName(files.Single(f => f.Contains('敵')));
        string aiTagFileName = Path.GetFileName(files.Single(f => f.Contains("ai_tag")));

        Assert.Contains(enemyFileName, stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(aiTagFileName, stdout, StringComparison.Ordinal);
    }
}
