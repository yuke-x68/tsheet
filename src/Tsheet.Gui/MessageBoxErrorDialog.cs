using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tsheet.Gui;

/// <summary>
/// ★★ The real <see cref="IErrorDialog"/> -- the one Windows-specific call this project makes
/// (task026, D28 item 3: "失敗した時だけダイアログを出す"). This has never been exercised in this
/// environment: there is no Windows host here to run it on. The P/Invoke declaration itself
/// compiles fine on any platform (same as <c>Tsheet.Cli.ConsolePause.GetConsoleProcessList</c>) --
/// only the call itself needs Windows, and nothing in this repo's tests calls it (they exercise
/// <see cref="Tsheet.Gui.GuiApp.Run"/> through a fake <see cref="IErrorDialog"/> instead, per A7).
/// Do not read "it builds and the fake passes in CI here" as "confirmed working on Windows" --
/// that confirmation is the provost's to do, not this environment's (same standing note as
/// <c>ConsolePause</c>'s own doc comment for D27 item B).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MessageBoxErrorDialog : IErrorDialog
{
    private const uint MB_OK = 0x00000000;
    private const uint MB_ICONERROR = 0x00000010;
    private const uint MB_ICONWARNING = 0x00000030;
    // ★(依頼 2026-09-24): a dialog shown while Excel is still in front (a save that
    // could not be taken) must not open behind it -- there is no window of ours to own it.
    private const uint MB_SETFOREGROUND = 0x00010000;
    private const uint MB_TOPMOST = 0x00040000;

    public void Show(string title, string message)
    {
        MessageBoxW(IntPtr.Zero, message, title, MB_OK | MB_ICONERROR | MB_SETFOREGROUND | MB_TOPMOST);
    }

    public void ShowWarning(string title, string message)
    {
        MessageBoxW(IntPtr.Zero, message, title, MB_OK | MB_ICONWARNING | MB_SETFOREGROUND | MB_TOPMOST);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [SupportedOSPlatform("windows")]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
