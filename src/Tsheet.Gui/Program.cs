using System.Runtime.Versioning;

namespace Tsheet.Gui;

public static class Program
{
    // ★ D28 item 6: this whole assembly is only ever published for win-x64 (build-dist.sh) --
    // MessageBoxErrorDialog (the one Windows-only call, see its own doc comment) is only ever
    // constructed here, in the entry point that only ever runs on Windows.
    public static int Main(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            return GuiApp.Run(args, new MessageBoxErrorDialog());
        }
        // ★(Mac 版 tsheetw 2026-09-24): Finder から渡された .c7 を、tsheetw.app(register-c7-mac.sh
        // が作る AppleScript のアプリ)がこの実行ファイルに引数で渡す。ダイアログは osascript で出す。
        if (OperatingSystem.IsMacOS())
        {
            return GuiApp.Run(args, new OsascriptErrorDialog());
        }
        // Linux 用の GUI 版は作っていない(ダブルクリックの口が無い)—— 来たら CLI と同じに振る舞う。
        return Tsheet.Cli.CliApp.Run(args, Console.Out, Console.Error);
    }
}
