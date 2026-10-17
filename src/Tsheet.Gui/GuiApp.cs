using System.Text;

namespace Tsheet.Gui;

/// <summary>
/// task026 (D28): the GUI build's whole job is choosing where output goes, not re-deciding
/// what tsheet does -- it holds no C7 business logic of its own (item 4: "中身は CLI と同じ
/// CliApp.Run を呼ぶ -- 2つ目の実装を作らない"). Every command <see cref="Tsheet.Cli.CliApp"/> knows
/// about works here unchanged; what differs is that there is no console to write to, so
/// stdout/stderr are captured instead of going to <see cref="Console"/>, and shown in a dialog
/// only when the run failed (item 3) -- a successful double-click stays silent, same reasoning as
/// D27 item B3 (ConsolePause) for the CLI build.
/// </summary>
public static class GuiApp
{
    /// <summary>★ D28's own "未完": how long a dialog can stay readable before it needs scrolling
    /// is a guess, the same kind of guess D26's "一定時間" was -- not a measured limit.</summary>
    public const int MaxDialogBodyLength = 4000;

    public static int Run(string[] args, IErrorDialog dialog) => Run(args, dialog, ReportLog.DefaultDirectory());

    /// <summary>★(依頼 2026-09-24): everything a dialog says is also written to a
    /// report file under <paramref name="reportDirectory"/> (see <see cref="ReportLog"/>), and the
    /// dialog names that file. While `open` is watching, a failed save and an edit that could not be
    /// kept are said right away (<see cref="GuiOpenObserver"/>), not only once the editor closes.</summary>
    public static int Run(string[] args, IErrorDialog dialog, string reportDirectory)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var report = new ReportLog(reportDirectory, args);
        var observer = new GuiOpenObserver(dialog, report);

        int exitCode = Tsheet.Cli.CliApp.Run(args, stdout, stderr, observer);

        if (exitCode != 0)
        {
            observer.DropPendingFailures();
        }
        observer.WaitUntilAllShown();

        // D28 item 3: only a failed run gets a dialog; a successful one closes exactly as quietly
        // as an ordinary double-click, same as D27 item B3.
        if (exitCode != 0)
        {
            string body = BuildBody(exitCode, stdout.ToString(), stderr.ToString());
            string? reportPath = report.Append($"tsheet exited with code {exitCode}", body);
            dialog.Show("tsheet", Truncate(body) + ReportFooter(reportPath));
        }

        return exitCode;
    }

    /// <summary>What every dialog ends with: where the full text went, and what to do with it.</summary>
    internal static string ReportFooter(string? reportPath) =>
        reportPath is null
            ? ""
            : "\n\nRecorded in:\n" + reportPath + "\n" +
              "If you cannot sort this out yourself, send that file to whoever looks after tsheet for your project.";

    private static string BuildBody(int exitCode, string stdout, string stderr)
    {
        var sb = new StringBuilder();
        sb.Append("tsheet exited with code ").Append(exitCode).Append('.');
        if (stderr.Length > 0)
        {
            sb.Append("\n\n").Append(stderr.TrimEnd('\n'));
        }
        if (stdout.Length > 0)
        {
            sb.Append("\n\n").Append(stdout.TrimEnd('\n'));
        }
        return sb.ToString();
    }

    /// <summary>A5: caps the dialog body so a command that prints pages of output (e.g. an
    /// unknown command's message, which includes the full help text) cannot produce a dialog no
    /// screen can show -- and says that it did, rather than silently dropping the rest.</summary>
    internal static string Truncate(string body)
    {
        if (body.Length <= MaxDialogBodyLength)
        {
            return body;
        }

        string shown = body[..MaxDialogBodyLength];
        return shown + $"\n\n... (truncated: showing the first {MaxDialogBodyLength} of {body.Length} characters)";
    }
}
