namespace Tsheet.Cli.Tests;

/// <summary>task015 R13/C1-C3: `tsheet --version` prints the commit and C7 contract version,
/// exits 0, is not counted among the 11 commands, and never fabricates a commit it did not
/// actually embed.</summary>
public sealed class VersionCommandTests
{
    [Fact]
    public void Version_PrintsCommitAndC7Version()
    {
        (int exitCode, string stdout, string stderr) = CliRunner.Run("--version");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains($"c7: {Core.AllowedFunctionsDocument.SupportedC7Version}", stdout, StringComparison.Ordinal);
        // The commit line is either a real hash (this build ran inside a git checkout -- measured
        // 2026-09-21: the .NET SDK auto-embeds it with no extra property needed) or "unknown" (it
        // did not); either is a valid line here, but the label plus *some* non-empty value after
        // it must always be present.
        Assert.Matches(@"(?m)^  commit: (unknown|[0-9a-f]{7,40})$", stdout.ReplaceLineEndings("\n"));
        // Not built from a release tag here, so the version must say so.
        Assert.Contains("\n  version: 0.1.0-dev\n", stdout.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void Version_IsThePartBeforePlus()
    {
        Assert.Equal("0.2.0", VersionInfo.VersionFrom("0.2.0+deadbeef1234"));
        Assert.Equal("0.2.0", VersionInfo.VersionFrom("0.2.0"));
        Assert.Equal("unknown", VersionInfo.VersionFrom(null));
        Assert.Equal("unknown", VersionInfo.VersionFrom(""));
    }

    [Fact]
    public void Version_IsNotCountedAmongTheElevenCommands()
    {
        // task015 C3: --version must not appear as a 12th entry in --help's command list, i.e.
        // --help's own surface is unchanged by this task.
        (_, string helpStdout, _) = CliRunner.Run("--help");
        Assert.DoesNotContain("--version", helpStdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Version_WithoutSourceRevision_PrintsUnknown()
    {
        // task015 C2: the direct proof that VersionInfo does not fabricate a commit -- a bare
        // "{version}" informational-version string (no '+revision' suffix, which is exactly what
        // the .NET SDK produces when SourceRevisionId was never set -- measured 2026-09-21 by
        // building with and without -p:SourceRevisionId, and separately with
        // -p:EnableSourceControlManagerQueries=false to defeat the SDK's own git auto-detection)
        // must fall back to "unknown", not an empty string, not a truncated version, not a throw.
        Assert.Equal("unknown", VersionInfo.CommitFrom("1.0.0"));
        Assert.Equal("unknown", VersionInfo.CommitFrom(null));
        Assert.Equal("unknown", VersionInfo.CommitFrom(""));
        // A trailing '+' with nothing after it is the same "nothing was embedded" case, not a
        // zero-length commit.
        Assert.Equal("unknown", VersionInfo.CommitFrom("1.0.0+"));
    }

    [Fact]
    public void Commit_ParsesRevisionAfterPlus()
    {
        // Paired with the "unknown" test above so the '+' split logic is proven in both
        // directions, not just the fallback direction.
        Assert.Equal("deadbeef1234", VersionInfo.CommitFrom("1.0.0+deadbeef1234"));
    }
}
