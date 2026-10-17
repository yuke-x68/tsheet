using System.Diagnostics;
using System.Runtime.Versioning;

namespace Tsheet.Gui;

/// <summary>★(依頼「Mac 版も tsheetw を」2026-09-24): <see cref="MessageBoxErrorDialog"/> の
/// macOS 版。macOS に必ず入っている <c>/usr/bin/osascript</c> で警告ダイアログを出す。
/// ★ タイトルと本文は AppleScript のソースに埋め込まず、<c>on run argv</c> の引数として渡す ——
/// ∴ 本文にどんな文字(引用符・バックスラッシュ・改行)が入っていても、エスケープの規則を持たない。
/// ★ Mac の実機では確かめていない(こちらに Mac が無い)—— テストは引数の組み立てだけを見る。</summary>
[SupportedOSPlatform("macos")]
public sealed class OsascriptErrorDialog : IErrorDialog
{
    public void Show(string title, string message) => Run(BuildArguments(title, message));

    public void ShowWarning(string title, string message) => Run(BuildArguments(title, message, critical: false));

    private static void Run(IReadOnlyList<string> arguments)
    {
        var psi = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false };
        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }
        using Process? p = Process.Start(psi);
        p?.WaitForExit();
    }

    /// <summary>★ <c>activate</c> first: a dialog shown while Excel is still in front (a save that
    /// could not be taken, 依頼 2026-09-24) must come to the front, not open behind it.</summary>
    public static IReadOnlyList<string> BuildArguments(string title, string message, bool critical = true) =>
    [
        "-e", "on run argv",
        "-e", "activate",
        "-e", "display alert (item 1 of argv) message (item 2 of argv) as " + (critical ? "critical" : "warning") + " buttons {\"OK\"} default button \"OK\"",
        "-e", "end run",
        title,
        message,
    ];
}
