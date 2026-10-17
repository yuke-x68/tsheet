using Tsheet.Cli;

namespace Tsheet.Gui;

/// <summary>★(依頼 2026-09-24): what the double-click build does with `open`'s news
/// while the editor is still open -- record it in the <see cref="ReportLog"/>, then show a dialog
/// *without* stopping the watch (the next save must still be taken while a dialog sits on screen).
/// Dialogs are shown one at a time, in order, on a thread of their own; a failure that has not been
/// shown yet is replaced by a newer one (the person only needs the latest reason a save failed --
/// every one of them is in the report anyway).</summary>
internal sealed class GuiOpenObserver : IOpenObserver
{
    private readonly object _gate = new();
    private readonly IErrorDialog _dialog;
    private readonly ReportLog _report;
    private readonly List<(bool IsError, string Body)> _pending = new();
    private Thread? _worker;

    public GuiOpenObserver(IErrorDialog dialog, ReportLog report)
    {
        _dialog = dialog;
        _report = report;
    }

    public void SaveNotTaken(string file, string details)
    {
        string name = Path.GetFileName(file);
        string? reportPath = _report.Append($"a save could not be taken into '{name}'", details);
        string body =
            $"Your last save could not be taken into '{name}'. The text is unchanged -- your edits are still only in the spreadsheet.\n" +
            "Fix what is described below and save again.\n\n" +
            details.TrimEnd('\n');
        Enqueue(isError: true, GuiApp.Truncate(body) + GuiApp.ReportFooter(reportPath));
    }

    public void EditsNotKept(string file, IReadOnlyList<string> messages)
    {
        string name = Path.GetFileName(file);
        string list = string.Join('\n', messages.Select(m => "- " + m));
        string? reportPath = _report.Append($"a save was taken into '{name}', but some edits were not kept", list);
        string body = $"Your save was taken into '{name}', but these edits in it were not kept:\n\n" + list;
        Enqueue(isError: false, GuiApp.Truncate(body) + GuiApp.ReportFooter(reportPath));
    }

    public void XlsxMovedAside(string file, string movedTo)
    {
        string name = Path.GetFileName(file);
        string xlsxName = Path.GetFileName(Path.ChangeExtension(file, ".xlsx"));
        string text =
            $"'{xlsxName}' held something that is not in '{name}' -- most likely edits from an earlier save that could not be taken -- " +
            $"so instead of being overwritten it was kept as:\n{movedTo}\n\n" +
            $"The spreadsheet opening now is generated fresh from '{name}'.";
        string? reportPath = _report.Append($"an earlier '{xlsxName}' was kept aside instead of being overwritten", text);
        Enqueue(isError: false, text + GuiApp.ReportFooter(reportPath));
    }

    /// <summary>★(依頼 2026-09-25「監視が何も言わずに回り続ける問題は直して欲しい」).</summary>
    public void SaveFailedWithAnError(string file, string details)
    {
        string name = Path.GetFileName(file);
        string? reportPath = _report.Append($"taking a save into '{name}' failed with an error", details);
        string body =
            $"tsheet ran into an error taking your last save into '{name}', so it was not taken. Your edits are still in the spreadsheet.\n" +
            "If the error below does not tell you what to do, it is most likely a defect in tsheet, not in your edit -- " +
            "send the file named at the end.\n\n" +
            details.TrimEnd('\n');
        Enqueue(isError: true, GuiApp.Truncate(body) + GuiApp.ReportFooter(reportPath));
    }

    /// <summary>★(2026-09-25): what the watch says on stderr and keeps going -- the double-click
    /// build has no stderr, so without this it was never seen.</summary>
    public void StillWatching(string file, string message)
    {
        string name = Path.GetFileName(file);
        string? reportPath = _report.Append($"still watching '{name}', but", message);
        Enqueue(isError: false, GuiApp.Truncate(message.TrimEnd('\n')) + GuiApp.ReportFooter(reportPath));
    }

    /// <summary>The run is ending with a failure of its own, whose dialog says everything a
    /// not-yet-shown failure would -- do not show the same thing twice in a row.</summary>
    public void DropPendingFailures()
    {
        lock (_gate)
        {
            _pending.RemoveAll(p => p.IsError);
        }
    }

    /// <summary>Blocks until every queued dialog has been shown and dismissed -- the process must
    /// not exit (taking an open dialog down with it) the moment the editor is closed.</summary>
    public void WaitUntilAllShown()
    {
        Thread? worker;
        lock (_gate)
        {
            worker = _worker;
        }
        worker?.Join();
    }

    private void Enqueue(bool isError, string body)
    {
        lock (_gate)
        {
            if (isError)
            {
                _pending.RemoveAll(p => p.IsError);
            }
            _pending.Add((isError, body));
            if (_worker is null)
            {
                _worker = new Thread(Drain) { IsBackground = true, Name = "tsheet dialogs" };
                _worker.Start();
            }
        }
    }

    private void Drain()
    {
        while (true)
        {
            (bool IsError, string Body) next;
            lock (_gate)
            {
                if (_pending.Count == 0)
                {
                    _worker = null;
                    return;
                }
                next = _pending[0];
                _pending.RemoveAt(0);
            }
            try
            {
                if (next.IsError)
                {
                    _dialog.Show("tsheet", next.Body);
                }
                else
                {
                    _dialog.ShowWarning("tsheet", next.Body);
                }
            }
            catch (Exception)
            {
                // A dialog that cannot be shown must not take the watch down; the report has it.
            }
        }
    }
}
