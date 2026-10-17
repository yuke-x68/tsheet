namespace Tsheet.Gui.Tests;

/// <summary>task026 (D28 items 3/4/5, R21): <see cref="GuiApp.Run"/> is the one piece of
/// GUI-specific logic this project has -- deciding where <c>CliApp.Run</c>'s own stdout/stderr
/// go. Every test here drives it through <see cref="FakeErrorDialog"/> (A7) so nothing here ever
/// calls the real <c>MessageBoxW</c>, which does not exist to call on this (Linux) host -- see
/// <see cref="MessageBoxErrorDialog"/>'s own doc comment.</summary>
public sealed class GuiAppTests
{
    /// <summary>A4, the load-bearing case: a failing run's captured stdout/stderr must actually
    /// reach the dialog, not be swallowed along with the console nobody sees.</summary>
    [Fact]
    public void Gui_FailedRun_ShowsTheCapturedOutput()
    {
        using var reports = new TempReportDir();
        var dialog = new FakeErrorDialog();

        // `check` with no <file> argument fails inside Commands.Check's own argument parsing
        // (CliUsageException) before it ever touches a filesystem -- deterministic, no fixture.
        int exitCode = GuiApp.Run(["check"], dialog, reports.Path);

        Assert.Equal(1, exitCode);
        Assert.True(dialog.Shown, "expected a failing run to show a dialog.");
        Assert.NotNull(dialog.Message);
        Assert.Contains("usage: tsheet check", dialog.Message, StringComparison.Ordinal);
    }

    /// <summary>A4, the other half: a successful run must stay completely silent -- a dialog
    /// popping up after an ordinary, uneventful double-click would itself be the annoyance D28
    /// item 3 exists to avoid.</summary>
    [Fact]
    public void Gui_SuccessfulRun_ShowsNothing()
    {
        using var reports = new TempReportDir();
        var dialog = new FakeErrorDialog();

        int exitCode = GuiApp.Run(["--help"], dialog, reports.Path);

        Assert.Equal(0, exitCode);
        Assert.False(dialog.Shown, "expected a successful run to stay silent (D28 item 3).");
    }

    /// <summary>A2/D28 item 4: proves GuiApp does not reimplement any part of what a command does
    /// -- calling the same argument through the real <see cref="Tsheet.Cli.CliApp.Run"/> directly
    /// must produce the exact same exit code and the exact same message text that ends up in the
    /// dialog, byte for byte (modulo the "tsheet exited with code N" header GuiApp itself adds).
    /// If GuiApp ever grew a second, parallel implementation of any command, this would be the
    /// test to catch the text drifting apart.</summary>
    [Fact]
    public void Gui_DelegatesToTheSameCliApp_NotASecondImplementation()
    {
        var cliStdout = new StringWriter();
        var cliStderr = new StringWriter();
        int cliExitCode = Tsheet.Cli.CliApp.Run(["check"], cliStdout, cliStderr);

        using var reports = new TempReportDir();
        var dialog = new FakeErrorDialog();
        int guiExitCode = GuiApp.Run(["check"], dialog, reports.Path);

        Assert.Equal(cliExitCode, guiExitCode);
        Assert.NotNull(dialog.Message);
        Assert.Contains(cliStderr.ToString().TrimEnd('\n'), dialog.Message, StringComparison.Ordinal);
    }

    /// <summary>A5: an unknown command's own message includes the full multi-page help text --
    /// real CLI output, not a synthetic fixture -- which is well over
    /// <see cref="GuiApp.MaxDialogBodyLength"/>. The dialog must not simply hand that whole thing
    /// to the user unexamined: it must be capped, and it must say so.</summary>
    [Fact]
    public void Gui_VeryLongOutput_IsTruncated_AndSaysSo()
    {
        using var reports = new TempReportDir();
        var dialog = new FakeErrorDialog();

        int exitCode = GuiApp.Run(["this-command-does-not-exist"], dialog, reports.Path);

        Assert.Equal(1, exitCode);
        Assert.True(dialog.Shown);
        Assert.NotNull(dialog.Message);
        // ★(2026-09-24): plus the fixed footer naming the report file, which is never cut.
        string footer = GuiApp.ReportFooter(Assert.Single(Directory.GetFiles(reports.Path)));
        Assert.EndsWith(footer, dialog.Message, StringComparison.Ordinal);
        Assert.True(
            dialog.Message!.Length - footer.Length <= GuiApp.MaxDialogBodyLength + 200,
            $"expected the dialog body to be capped near MaxDialogBodyLength ({GuiApp.MaxDialogBodyLength}), was {dialog.Message.Length}.");
        Assert.Contains("truncated", dialog.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>★(依頼 2026-09-24): a failed run's dialog names a report file that
    /// holds the whole output -- not truncated like the dialog -- plus tsheet's version.</summary>
    [Fact]
    public void Gui_FailedRun_WritesTheWholeOutputToAReportFile_AndTheDialogNamesIt()
    {
        using var reports = new TempReportDir();
        var dialog = new FakeErrorDialog();

        GuiApp.Run(["this-command-does-not-exist"], dialog, reports.Path);

        string report = Assert.Single(Directory.GetFiles(reports.Path));
        Assert.Contains(report, dialog.Message!, StringComparison.Ordinal);
        string text = File.ReadAllText(report);
        Assert.Contains("commit:", text, StringComparison.Ordinal);
        Assert.Contains("command: tsheetw this-command-does-not-exist", text, StringComparison.Ordinal);
        Assert.Contains(Tsheet.Cli.CliApp.HelpText.TrimEnd('\n'), text, StringComparison.Ordinal);
        Assert.DoesNotContain("truncated", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Gui_SuccessfulRun_WritesNoReportFile()
    {
        using var reports = new TempReportDir();

        GuiApp.Run(["--help"], new FakeErrorDialog(), reports.Path);

        Assert.False(Directory.Exists(reports.Path) && Directory.EnumerateFileSystemEntries(reports.Path).Any());
    }
}

internal sealed class TempReportDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tsheet-gui-reports-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }
}
