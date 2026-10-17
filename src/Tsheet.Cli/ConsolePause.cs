using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tsheet.Cli;

/// <summary>
/// ★★ D27 item B (handoff/025-to-design.md): when a <c>.c7</c> file is dropped directly onto
/// <c>tsheet-win-x64.exe</c> -- the CLI build -- Explorer opens a console window that belongs to
/// no other process. If the run fails, the error text this process already wrote to that console
/// is never read -- the window closes in the same instant the process exits. This holds that
/// window open, but only when it looks safe to assume nobody else is watching it and only when
/// the run actually failed; an ordinary successful double-click still closes immediately, same as
/// any other program.
///
/// ★ As of task026 (D28) the recommended <c>.c7</c> file association target is the separate
/// GUI build (<c>tsheetw-win-x64.exe</c>, <c>Tsheet.Gui</c>) instead -- it has no console to hold
/// open in the first place, and reports a failed run through a dialog instead (see
/// <c>Tsheet.Gui.GuiApp</c>). This class stays: someone can still double-click or associate the
/// CLI build's own exe directly, and this is the net for that path.
///
/// ★★ This is Windows-only and has never been exercised in this environment -- there is no
/// Windows host here to run it on. The P/Invoke call, the "this console has exactly one process
/// attached" detection, and the wait-for-input behavior itself are all unverified. Do not read
/// "it builds and the non-Windows/disabled paths pass in CI here" as "confirmed working on
/// Windows" -- that confirmation is the provost's to do, not this environment's (handoff/
/// 025-to-design.md B6: "動作確認済" は書かない).
/// </summary>
internal static class ConsolePause
{
    private const string DisableEnvVar = "TSHEET_NO_PAUSE";

    /// <summary>Called once, after the command has already finished and printed everything it is
    /// going to print. Returns immediately (never blocks) unless every one of B1-B4 holds: the run
    /// failed, this is Windows, the console has exactly one process attached to it (nobody who
    /// launched this from a shell that would otherwise keep the window open), and
    /// <c>TSHEET_NO_PAUSE</c> is not set.</summary>
    public static void WaitIfNeeded(int exitCode, TextWriter stderr)
    {
        // B3: a successful run closes immediately, exactly like an ordinary double-click.
        if (exitCode == 0)
        {
            return;
        }

        // B2: this behavior only exists for the Windows double-click path.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // B4: an explicit, always-available escape hatch so automation can never get stuck here.
        if (Environment.GetEnvironmentVariable(DisableEnvVar) == "1")
        {
            return;
        }

        bool soleOwner;
        try
        {
            soleOwner = IsSoleConsoleOwner();
        }
        catch (Exception)
        {
            // B2: an API failure (or no console attached at all) is not a reason to hang -- do
            // nothing, the same as "not Windows".
            return;
        }

        // B1: a console shared with the process that launched us (a shell) already stays open on
        // its own -- only wait when we are the only thing attached to this console.
        if (!soleOwner)
        {
            return;
        }

        // B5: say what happened in one line -- not the full help text -- before waiting.
        stderr.WriteLine($"tsheet: exited with code {exitCode}. Press Enter to close this window.");
        try
        {
            Console.ReadLine();
        }
        catch (IOException)
        {
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsSoleConsoleOwner()
    {
        var processIds = new uint[1];
        uint count = GetConsoleProcessList(processIds, (uint)processIds.Length);
        return count == 1;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [SupportedOSPlatform("windows")]
    private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);
}
