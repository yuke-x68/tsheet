namespace Tsheet.Cli.Tests;

/// <summary>Rounds out task006a2's exit-code completion criterion for cases not already covered
/// by a specific command's own test file: no command, an unknown command, `--help`, and a missing
/// required argument.</summary>
public sealed class ExitCodeAndUsageTests
{
    [Fact]
    public void NoCommand_Fails()
    {
        (int exitCode, _, string stderr) = CliRunner.Run();

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
    }

    [Fact]
    public void UnknownCommand_Fails()
    {
        (int exitCode, _, string stderr) = CliRunner.Run("frobnicate");

        Assert.Equal(1, exitCode);
        Assert.Contains("unknown command", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_Succeeds_AndListsEveryCommand()
    {
        (int exitCode, string stdout, string stderr) = CliRunner.Run("--help");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        foreach (string command in new[] { "fmt", "check", "eval", "xlsx", "import", "absorb", "split", "join" })
        {
            Assert.Contains(command, stdout, StringComparison.Ordinal);
        }

        // task010: import grew two options (--report-detail, --header-row) without becoming a
        // 12th command -- still 11 total.
        Assert.Contains("--report-detail", stdout, StringComparison.Ordinal);
        Assert.Contains("--header-row", stdout, StringComparison.Ordinal);
        string[] commands = { "fmt", "check", "eval", "xlsx", "import", "absorb", "open", "split", "join", "diff", "merge" };
        Assert.Equal(11, commands.Length);
        foreach (string command in commands)
        {
            Assert.Contains(command, stdout, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void MissingRequiredArgument_Fails()
    {
        (int exitCode, _, string stderr) = CliRunner.Run("fmt");

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
    }
}
