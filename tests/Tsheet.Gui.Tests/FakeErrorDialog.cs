namespace Tsheet.Gui.Tests;

/// <summary>A7: records what <see cref="GuiApp"/> asked to show, instead of calling the real
/// <c>MessageBoxW</c> (which does not exist to call on this, non-Windows, host).</summary>
internal sealed class FakeErrorDialog : IErrorDialog
{
    public bool Shown { get; private set; }
    public string? Title { get; private set; }
    public string? Message { get; private set; }

    /// <summary>Every dialog asked for, in order, including warnings (★ 2026-09-24).</summary>
    public List<(bool IsWarning, string Message)> All { get; } = new();

    public void Show(string title, string message)
    {
        Shown = true;
        Title = title;
        Message = message;
        lock (All)
        {
            All.Add((false, message));
        }
    }

    public void ShowWarning(string title, string message)
    {
        lock (All)
        {
            All.Add((true, message));
        }
    }
}
