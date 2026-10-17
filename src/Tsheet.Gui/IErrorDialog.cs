namespace Tsheet.Gui;

/// <summary>
/// ★ D28 item 3 / A7 (task026): the boundary between <see cref="GuiApp"/>'s own logic --
/// which output to show, when, truncated how -- and the one platform call
/// (<c>MessageBoxW</c>, see <see cref="MessageBoxErrorDialog"/>) that actually needs Windows to
/// exist. Tests pass a fake implementation that records what was asked for instead of a real
/// dialog, so the failure-reporting behavior is provable without a Windows host in this
/// environment -- <c>MessageBoxW</c> itself is never called from a test.
/// </summary>
public interface IErrorDialog
{
    void Show(string title, string message);

    /// <summary>★(依頼 2026-09-24): the same, for something that did not fail but
    /// should still be seen (an edit that could not be kept).</summary>
    void ShowWarning(string title, string message);
}
