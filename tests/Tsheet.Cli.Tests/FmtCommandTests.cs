using Tsheet.Core;

namespace Tsheet.Cli.Tests;

/// <summary>task006a2 completion criteria: `fmt --check` succeeds on an already-canonical file and
/// fails on one that isn't (both the positive and negative case), `fmt` itself never writes on
/// failure, and `check`-style commands' exit codes are 0/1.</summary>
public sealed class FmtCommandTests
{
    [Fact]
    public void Check_SucceedsOnAlreadyCanonicalFile_AndDoesNotWrite()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, string stdout, string stderr) = CliRunner.Run("fmt", file, "--check");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.NotEmpty(stdout);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void Check_FailsOnNonCanonicalFile_AndDoesNotWrite()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimpleNonCanonicalVersion);
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, _, string stderr) = CliRunner.Run("fmt", file, "--check");

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void Fmt_RewritesNonCanonicalFileToExactlyTheCanonicalBytes()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimpleNonCanonicalVersion);

        (int exitCode, _, string stderr) = CliRunner.Run("fmt", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        byte[] expectedCanonical = TsheetReadResult.ReadText(Fixtures.GoodSimple).WriteBytes();
        Assert.Equal(expectedCanonical, File.ReadAllBytes(file));
    }

    [Fact]
    public void Fmt_OnAlreadyCanonicalFile_LeavesBytesUnchanged()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodSimple);
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, _, _) = CliRunner.Run("fmt", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void Fmt_FailsOnInvalidFile_AndDoesNotWrite()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("bad.c7", Fixtures.UnknownVersion);
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, _, string stderr) = CliRunner.Run("fmt", file);

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    /// <summary>task028 A3/D30 (R22): `fmt --check` runs the same scope validation as `check`, so
    /// a same-section bare A1 reference that leaked into stored text must fail it too, not just
    /// `check`.</summary>
    [Fact]
    public void FmtCheck_BareA1Ref_AlsoFails()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("bad.c7", Fixtures.BareA1WholeColumnFormula);
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, _, string stderr) = CliRunner.Run("fmt", file, "--check");

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.Equal(before, File.ReadAllBytes(file));
    }
}
