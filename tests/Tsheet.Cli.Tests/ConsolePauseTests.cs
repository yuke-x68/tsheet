using System.Diagnostics;

namespace Tsheet.Cli.Tests;

/// <summary>task025 (D27 item B, R20): <see cref="ConsolePause"/> is Windows-only behavior (its
/// own doc comment is explicit that it has never run on a real Windows console) -- everything
/// this test file can actually prove, running on Linux, is the negative space: every gate that
/// must make it do nothing. B1 (the "am I the console's only process" check) is unreachable here,
/// since <see cref="OperatingSystem.IsWindows"/> is false on this environment and that check is
/// gated behind it -- so it cannot be exercised, positively or negatively, outside Windows.</summary>
public sealed class ConsolePauseTests
{
    /// <summary>B2 (this is not Windows) and B4 (the explicit env var escape hatch) both lead to
    /// the same observable outcome here: <see cref="ConsolePause.WaitIfNeeded"/> returns
    /// immediately without writing anything or blocking on input, for a failing exit code -- the
    /// one case (B3 already covers "succeeded" separately) where a real Windows console would
    /// actually wait. Proven two ways: it returns well under any plausible human reaction time
    /// (rules out it having actually blocked on Console.ReadLine, which nothing in this headless
    /// test run would ever satisfy), and the passed-in writer receives no "press Enter" line.</summary>
    [Fact]
    public void ConsolePause_DoesNothing_WhenNotWindows_OrWhenDisabled()
    {
        Assert.False(OperatingSystem.IsWindows(), "this test's whole premise is running on a non-Windows host.");

        var stderrWithoutEnvVar = new StringWriter();
        var stopwatchWithoutEnvVar = Stopwatch.StartNew();
        ConsolePause.WaitIfNeeded(exitCode: 1, stderrWithoutEnvVar);
        stopwatchWithoutEnvVar.Stop();

        Assert.True(stopwatchWithoutEnvVar.Elapsed < TimeSpan.FromSeconds(5),
            $"expected ConsolePause to do nothing (not Windows) instead of blocking; took {stopwatchWithoutEnvVar.Elapsed}.");
        Assert.Equal(string.Empty, stderrWithoutEnvVar.ToString());

        string? originalEnvVar = Environment.GetEnvironmentVariable("TSHEET_NO_PAUSE");
        try
        {
            Environment.SetEnvironmentVariable("TSHEET_NO_PAUSE", "1");

            var stderrWithEnvVar = new StringWriter();
            var stopwatchWithEnvVar = Stopwatch.StartNew();
            ConsolePause.WaitIfNeeded(exitCode: 1, stderrWithEnvVar);
            stopwatchWithEnvVar.Stop();

            Assert.True(stopwatchWithEnvVar.Elapsed < TimeSpan.FromSeconds(5),
                $"expected ConsolePause to do nothing (TSHEET_NO_PAUSE=1) instead of blocking; took {stopwatchWithEnvVar.Elapsed}.");
            Assert.Equal(string.Empty, stderrWithEnvVar.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("TSHEET_NO_PAUSE", originalEnvVar);
        }
    }

    /// <summary>B3: a successful run (exit code 0) never pauses -- checked separately from the
    /// gates above since exit-code-0 is its own short-circuit, reached before the Windows check.</summary>
    [Fact]
    public void ConsolePause_DoesNothing_WhenExitCodeIsZero()
    {
        var stderr = new StringWriter();
        var stopwatch = Stopwatch.StartNew();
        ConsolePause.WaitIfNeeded(exitCode: 0, stderr);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            $"expected ConsolePause to do nothing on a successful exit code instead of blocking; took {stopwatch.Elapsed}.");
        Assert.Equal(string.Empty, stderr.ToString());
    }
}
