using System.Text;

namespace Tsheet.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        UseUtf8Console();
        int exitCode = CliApp.Run(args, Console.Out, Console.Error);
        // ★ D27 item B: only ever blocks on a failed run, on Windows, with exactly one process
        // attached to the console (see ConsolePause's own doc comment -- unverified here).
        // ★(2026-09-26): never for `merge` -- git runs it as a merge driver, unattended, and a
        // conflict exits 1; a git started without a console (a GUI client) could hand it a console of
        // its own, and waiting for Enter there would hang the whole merge. Measured: exactly this wait
        // fired on a `check` run through WSL interop with its output piped.
        if (args.Length == 0 || args[0] != "merge")
        {
            ConsolePause.WaitIfNeeded(exitCode, Console.Error);
        }
        return exitCode;
    }

    /// <summary>★ Windows consoles default to the machine's OEM code page (932 on a Japanese
    /// install), so every non-ASCII sheet name, column name and value in the report came out as
    /// mojibake -- measured 2026-09-10 by running the published win-x64 binary against a real
    /// workbook: a sheet named 説明 printed as "????". The files tsheet writes were always correct
    /// UTF-8; it was only what a human reads on screen that was wrong, which is the worse half to
    /// get wrong in a tool whose whole job is telling you what it dropped.
    ///
    /// Setting the console encoding can fail when stdout is redirected to something that has no
    /// console attached; that is not a reason to refuse to run, so it is best-effort.</summary>
    private static void UseUtf8Console()
    {
        try
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            Console.OutputEncoding = utf8;
            Console.InputEncoding = utf8;
        }
        catch (Exception e) when (e is IOException or PlatformNotSupportedException or ArgumentException)
        {
        }
    }
}
