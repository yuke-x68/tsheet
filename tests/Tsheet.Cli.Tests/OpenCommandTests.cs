using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Tsheet.Cli.Tests;

/// <summary>task007 completion criteria for `open`: it wires `xlsx` (generate) and `absorb`
/// (read-back-and-cross-check) together around watching a save, without a real editor or GUI --
/// every test here points <c>--editor</c> at <see cref="FakeEditorPath.ExecutablePath"/>, a small
/// separately-launched .NET program that edits an xlsx package's raw XML directly
/// (Tsheet.Cli.Tests.FakeEditor/Program.cs).</summary>
public sealed class OpenCommandTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public void Open_WithOnce_AbsorbsFirstSave_AndLeavesEverythingElseByteIdentical()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);

        // The fake editor changes goblin's 攻撃力 (cell B2) from 100 to 150, same byte length so
        // any other byte moving at all would show up in the exact-bytes assertion below. It also
        // updates the two formula cells that depend on 攻撃力 (G2's DPS, H2's 表示) to the values
        // a real editor's own recalculation would have left -- a real save is internally
        // consistent, so this is what "the fake editor edited a cell" has to mean for the
        // cross-check (C7 §5.4) to accept it as a normal, uncorrupted save.
        string editorCmd = $"{FakeEditorPath.ExecutablePath} setcell 敵 B2 150 G2 3.75 H2 goblin-150";

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--once");

        Assert.Equal(0, exitCode);
        // task019 A3: EnemyForXlsxRoundTrip has a grid section ('計算メモ'), which a successful
        // absorb always reports as not taken back (C7 §7.2) -- expected here, not a failure.
        Assert.Contains("計算メモ", stderr, StringComparison.Ordinal);

        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        Assert.True(File.Exists(xlsxPath));

        // ★★ Not even one byte outside the edited cell's text may move: constructed by replacing
        // only the known substring in the known-canonical fixture, so any other drift fails this.
        string expectedText = Fixtures.EnemyForXlsxRoundTrip.Replace("goblin\t100\t", "goblin\t150\t", StringComparison.Ordinal);
        byte[] expectedBytes = Utf8NoBom.GetBytes(expectedText);
        Assert.Equal(expectedBytes, File.ReadAllBytes(file));
    }

    /// <summary>task027 (C7 §10.3, v1.7, R23/A5): `open` must apply the same "dropped
    /// empty-string cell is not missing" rule as a standalone `absorb` -- it routes every save
    /// through the exact same AbsorbCore path (see Commands.Open's doc comment), so this closes
    /// the loop on the field report's actual repro shape (open the xlsx, editor re-saves without
    /// really editing, the watched absorb still must not turn "" into \N).</summary>
    [Fact]
    public void Open_MissingCellThatWasEmptyString_StaysEmptyString()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("goods.c7", Fixtures.GoodsWithNoteColumn);

        // Drops apple's 備考 cell (B2, an empty string in the text) entirely -- what a real editor
        // (measured: LibreOffice) leaves behind on an otherwise no-edit save.
        string editorCmd = $"{FakeEditorPath.ExecutablePath} removecell 商品 B2";

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--once");

        Assert.Equal(0, exitCode);
        Assert.Equal(Fixtures.GoodsWithNoteColumn, File.ReadAllText(file));
    }

    [Fact]
    public void Open_WithTimeout_AndNoSave_ExitsZero_AndLeavesTextUntouched()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        // The fake editor sleeps well past --timeout without touching the xlsx at all --
        // simulates an editor that is still open with nothing saved yet.
        string editorCmd = $"{FakeEditorPath.ExecutablePath} noop 5";

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "1");

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        // ★ A save never arriving is not an error -- <file> must be untouched, byte for byte.
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    /// <summary>task014 B1: a failed absorb no longer ends `open`'s watch by itself (the old
    /// task007/013 behavior) -- it keeps watching for a later, correct save instead. Since the
    /// fake editor here only ever performs this one (corrupting) save and then exits, nothing
    /// will ever recover the failure within this test, so --timeout is what actually ends the
    /// watch; the exit code must still be 1, since the failure is still outstanding when it
    /// does (task014 B3).</summary>
    [Fact]
    public void Open_WithCorruptedCache_FailsAndLeavesTextUntouched()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        // The fake editor edits goblin's 攻撃力 (B2: 100 -> 150) *and* corrupts goblin's DPS
        // formula cache (G2: 2.5 -> 999) in the same save. Editing 攻撃力 too (not just the
        // cache) matters: DPS is a formula column, whose value is never stored in text at all, so
        // a cache-only corruption would leave the correctly-and-incorrectly-written text
        // indistinguishable by byte comparison alone (see XlsxAbsorbTests' identical rationale).
        string editorCmd = $"{FakeEditorPath.ExecutablePath} setcell 敵 B2 150 G2 999";

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--once", "--timeout", "2");

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.Contains("Evaluation", stderr, StringComparison.Ordinal);

        // ★★ The corrupted-cache network must hold via `open`, not just via `absorb` directly --
        // verified byte-for-byte, not just "still parses the same way".
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    [Fact]
    public void Open_WhenEditorFailsToLaunch_ExitsOneWithAnError_AndDoesNotWatch()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        (int exitCode, _, string stderr) = CliRunner.Run(
            "open", file, "--editor", "tsheet-open-test-nonexistent-editor-xyz", "--once", "--timeout", "1");

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);

        // ★ A launch failure must not silently fall through to watching anyway.
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    /// <summary>task008 item B: `xdg-open` and similar launchers return almost instantly while
    /// the real editor keeps running as a separate, untracked process. Without
    /// --until-editor-exits, `open` must not treat that return as "nothing left to watch for" --
    /// it must keep watching and still absorb a save that arrives afterward. "noop 0" is the fake
    /// editor exiting essentially immediately without touching the xlsx, standing in for the
    /// launcher; the later save is simulated by running the fake editor's "setcell" mode as a
    /// wholly separate process against the same xlsx path, after `open`'s own launched process is
    /// long gone.</summary>
    [Fact]
    public async Task Open_WithoutUntilEditorExits_KeepsWatchingPastEditorExit_AndAbsorbsALaterSave()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");

        string editorCmd = $"{FakeEditorPath.ExecutablePath} noop 0";

        // --timeout is only a safety net here (bounds the test if the fix regresses); --once
        // stops the watch as soon as the later save below is absorbed.
        Task<(int ExitCode, string Stdout, string Stderr)> openTask = Task.Run(() =>
            CliRunner.Run("open", file, "--editor", editorCmd, "--once", "--timeout", "10"));

        // Give the fake launcher plenty of time to start and exit on its own before the "real"
        // save is simulated -- this is the gap in which a broken implementation (stopping on
        // editorProcess.HasExited) would have already returned.
        await Task.Delay(500);

        var editPsi = new ProcessStartInfo(FakeEditorPath.ExecutablePath) { UseShellExecute = false };
        foreach (string a in new[] { "setcell", "敵", "B2", "150", "G2", "3.75", "H2", "goblin-150", xlsxPath })
        {
            editPsi.ArgumentList.Add(a);
        }
        using (Process editProcess = Process.Start(editPsi)!)
        {
            await editProcess.WaitForExitAsync();
            Assert.Equal(0, editProcess.ExitCode);
        }

        (int exitCode, _, string stderr) = await openTask.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(0, exitCode);
        // task019 A3: EnemyForXlsxRoundTrip has a grid section ('計算メモ'), which a successful
        // absorb always reports as not taken back (C7 §7.2) -- expected here, not a failure.
        Assert.Contains("計算メモ", stderr, StringComparison.Ordinal);

        string expectedText = Fixtures.EnemyForXlsxRoundTrip.Replace("goblin\t100\t", "goblin\t150\t", StringComparison.Ordinal);
        Assert.Equal(Utf8NoBom.GetBytes(expectedText), File.ReadAllBytes(file));
    }

    /// <summary>task008 item B: the opposite of the test above -- without --until-editor-exits,
    /// the editor process exiting must NOT stop the watch; only --timeout (or a save) may. Proven
    /// by timing: if editorProcess.HasExited were still checked unconditionally, this would return
    /// almost instantly instead of waiting out --timeout.</summary>
    [Fact]
    public void Open_WithoutUntilEditorExits_DoesNotStopWhenEditorProcessExits_WaitsForTimeoutInstead()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        string editorCmd = $"{FakeEditorPath.ExecutablePath} noop 0";

        var stopwatch = Stopwatch.StartNew();
        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "1");
        stopwatch.Stop();

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromSeconds(1),
            $"expected 'open' to wait out --timeout (the editor process exiting is not a stop condition by default); took {stopwatch.Elapsed}.");
    }

    /// <summary>task008 item B: --until-editor-exits opts back into the old default (stop as soon
    /// as the launched process exits). Proven by timing against a generous --timeout: if the
    /// process-exit check were missing, this would only return once the 10s timeout elapsed.</summary>
    [Fact]
    public void Open_WithUntilEditorExits_StopsAsSoonAsEditorProcessExits_NotAtTimeout()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        string editorCmd = $"{FakeEditorPath.ExecutablePath} noop 0";

        var stopwatch = Stopwatch.StartNew();
        (int exitCode, _, string stderr) = CliRunner.Run(
            "open", file, "--editor", editorCmd, "--until-editor-exits", "--timeout", "10");
        stopwatch.Stop();

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            $"expected 'open --until-editor-exits' to stop as soon as the editor process exited, not wait for --timeout; took {stopwatch.Elapsed}.");
    }

    /// <summary>task014 A2: --editor/TSHEET_EDITOR must accept a quoted path containing spaces as
    /// a single executable, the shape a Windows Excel install path takes
    /// (<c>"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE"</c>). Proven by actually
    /// launching the fake editor from a directory whose name contains a space: a naive
    /// whitespace-only split (the pre-task014 behavior) would tear the quoted path into several
    /// bogus tokens and fail to launch anything.</summary>
    /// <summary>task014 A2 (renamed from the original "Open_EditorPathWithSpaces_IsNotSplit" --
    /// task030/docs/design.md D32 reused that exact name for the *unquoted* case below, which is
    /// what the admiral's field report actually hit; this quoted case is a distinct, still-needed
    /// regression: a person who *does* quote a spaced path in --editor/$TSHEET_EDITOR/the config
    /// file must keep getting exactly the pre-task030 behavior).</summary>
    [Fact]
    public void Open_QuotedEditorCommand_StillWorksAsBefore()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);

        string spacedDir = Path.Combine(dir.Path, "fake editor dir");
        Directory.CreateDirectory(spacedDir);
        string sourceDir = Path.GetDirectoryName(FakeEditorPath.ExecutablePath)!;
        foreach (string srcFile in Directory.GetFiles(sourceDir))
        {
            File.Copy(srcFile, Path.Combine(spacedDir, Path.GetFileName(srcFile)));
        }
        string spacedExePath = Path.Combine(spacedDir, Path.GetFileName(FakeEditorPath.ExecutablePath));

        string editorCmd = $"\"{spacedExePath}\" setcell 敵 B2 150 G2 3.75 H2 goblin-150";

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--once", "--timeout", "10");

        Assert.Equal(0, exitCode);
        // task019 A3: EnemyForXlsxRoundTrip has a grid section ('計算メモ'), which a successful
        // absorb always reports as not taken back (C7 §7.2) -- expected here, not a failure.
        Assert.Contains("計算メモ", stderr, StringComparison.Ordinal);

        string expectedText = Fixtures.EnemyForXlsxRoundTrip.Replace("goblin\t100\t", "goblin\t150\t", StringComparison.Ordinal);
        Assert.Equal(Utf8NoBom.GetBytes(expectedText), File.ReadAllBytes(file));
    }

    /// <summary>task030 A2 (docs/design.md D32): the A1 fix below only ever applies when the
    /// *entire* resolved string is itself an existing file -- a command line that also carries
    /// arguments (exactly what --editor/$TSHEET_EDITOR/the config file are meant to allow, per
    /// D26) is not, as a whole string, a real path, so it must still be split exactly as before.
    /// Negative control for A1: without this, a fix that stopped splitting unconditionally would
    /// also pass every other test here, but would break every existing --editor invocation that
    /// passes arguments.</summary>
    [Fact]
    public void Open_EditorCommandWithArguments_IsStillSplit()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);

        string editorCmd = $"{FakeEditorPath.ExecutablePath} setcell 敵 B2 150 G2 3.75 H2 goblin-150";

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--once", "--timeout", "10");

        Assert.Equal(0, exitCode);
        Assert.Contains("計算メモ", stderr, StringComparison.Ordinal);

        string expectedText = Fixtures.EnemyForXlsxRoundTrip.Replace("goblin\t100\t", "goblin\t150\t", StringComparison.Ordinal);
        Assert.Equal(Utf8NoBom.GetBytes(expectedText), File.ReadAllBytes(file));
    }

    /// <summary>task030 A1 (docs/design.md D32, the field report's actual bug): a resolved editor
    /// string that is itself an existing file (the same File.Exists judgment D27's A1 already uses
    /// to route `tsheet &lt;file&gt;` to `open`) must be launched exactly as given, never split on
    /// its internal whitespace -- auto-detection and the OS default both hand back a bare path with
    /// no quoting of its own (unlike --editor/$TSHEET_EDITOR, which are meant to carry arguments),
    /// so a real Windows install path like `C:\Program Files\LibreOffice\program\scalc.exe` was
    /// torn into `C:\Program` + `Files\...` before this fix. No quotes here, and no extra
    /// arguments baked into --editor's value either -- exactly what an auto-detected or
    /// OS-default path looks like.</summary>
    [Fact]
    public void Open_EditorPathWithSpaces_IsNotSplit()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);

        string spacedDir = Path.Combine(dir.Path, "fake editor dir");
        Directory.CreateDirectory(spacedDir);
        string sourceDir = Path.GetDirectoryName(FakeEditorPath.ExecutablePath)!;
        foreach (string srcFile in Directory.GetFiles(sourceDir))
        {
            File.Copy(srcFile, Path.Combine(spacedDir, Path.GetFileName(srcFile)));
        }
        string spacedExePath = Path.Combine(spacedDir, Path.GetFileName(FakeEditorPath.ExecutablePath));

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", spacedExePath, "--timeout", "3");

        // ★★ The load-bearing assertion: before this fix, SplitEditorCommand tore the unquoted
        // spaced path into "<up-to-first-space>" plus more tokens, which Process.Start could not
        // find -- that failure surfaces as exactly this stderr line (Commands.Open's
        // launch-failure catch).
        Assert.DoesNotContain("failed to launch editor", stderr, StringComparison.Ordinal);
        Assert.Equal(0, exitCode);

        // Nothing was absorbed here: the fake editor, given only the appended xlsx path with no
        // mode argument of its own, does not recognize the invocation and touches nothing -- the
        // point of this test is entirely about *how* the editor was launched, not what it did
        // once running.
        Assert.Equal(Fixtures.EnemyForXlsxRoundTrip, File.ReadAllText(file));
    }

    /// <summary>task030 A3 (docs/design.md D32): the A1 fix is not special-cased per resolution
    /// stage -- Commands.Open funnels whatever EditorResolution.Command came back through exactly
    /// one File.Exists check (Commands.ResolveEditorTokensForLaunch) regardless of which of the
    /// five stages produced it, so proving it for --editor/$TSHEET_EDITOR/the config file here
    /// also proves it for auto-detection and the OS default -- neither of which this Linux
    /// environment can itself be driven to hand back a *spaced* string: EditorAutoDetector.Detect()
    /// on POSIX returns a bare, space-free name looked up on $PATH at launch time (never a full
    /// path), and its Windows candidate list (which does contain spaces, e.g. "C:\Program
    /// Files\...") cannot be exercised without a real Windows machine (neither available here,
    /// matching docs/design.md D32's own "本物のWindowsもLibreOfficeもこちらに無い"). The final
    /// assertion below calls the exact function those two stages' resolved strings would also
    /// pass through, with a real spaced path, so that shared code is exercised directly rather
    /// than merely argued to be shared.</summary>
    [Fact]
    public void Open_EditorPathWithSpaces_WorksWithoutQuotes_FromEveryStage()
    {
        using var dir = new TempDir();

        string spacedDir = Path.Combine(dir.Path, "fake editor dir");
        Directory.CreateDirectory(spacedDir);
        string sourceDir = Path.GetDirectoryName(FakeEditorPath.ExecutablePath)!;
        foreach (string srcFile in Directory.GetFiles(sourceDir))
        {
            File.Copy(srcFile, Path.Combine(spacedDir, Path.GetFileName(srcFile)));
        }
        string spacedExePath = Path.Combine(spacedDir, Path.GetFileName(FakeEditorPath.ExecutablePath));

        // --editor
        {
            string file = dir.WriteFile("via-flag.c7", Fixtures.EnemyForXlsxRoundTrip);
            (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", spacedExePath, "--timeout", "3");
            Assert.DoesNotContain("failed to launch editor", stderr, StringComparison.Ordinal);
            Assert.Equal(0, exitCode);
        }

        // $TSHEET_EDITOR
        {
            string file = dir.WriteFile("via-env.c7", Fixtures.EnemyForXlsxRoundTrip);
            using IDisposable envEditor = WithEnvironmentVariable("TSHEET_EDITOR", spacedExePath);
            (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--timeout", "3");
            Assert.DoesNotContain("failed to launch editor", stderr, StringComparison.Ordinal);
            Assert.Equal(0, exitCode);
        }

        // the config file
        {
            string file = dir.WriteFile("via-config.c7", Fixtures.EnemyForXlsxRoundTrip);
            string xdgHome = Path.Combine(dir.Path, "xdg-config-spaced");
            Directory.CreateDirectory(Path.Combine(xdgHome, "tsheet"));
            using IDisposable envXdg = WithEnvironmentVariable("XDG_CONFIG_HOME", xdgHome);
            using IDisposable envEditor = WithEnvironmentVariable("TSHEET_EDITOR", null);
            string configPath = EditorConfigFile.GetPath();
            File.WriteAllText(configPath, $"{{\"editor\": {JsonSerializer.Serialize(spacedExePath)}}}");

            (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--timeout", "3");
            Assert.DoesNotContain("failed to launch editor", stderr, StringComparison.Ordinal);
            Assert.Equal(0, exitCode);
        }

        // auto-detection / the OS default: both hand back a bare path/name with no quoting of
        // their own, routed through this exact same check -- exercised directly since this
        // environment cannot make either stage itself hand back a spaced string (see the doc
        // comment above).
        Assert.Equal(new[] { spacedExePath }, Commands.ResolveEditorTokensForLaunch(spacedExePath));
    }

    // ---- task030 B (docs/design.md D32): a failed editor launch cleans up after itself ---------

    /// <summary>task030 B1 (docs/design.md D32, the admiral's own field report: "この場合、
    /// `.c7.tsheet-status.json` や `.xlsx` ファイルも残ってしまう"): a launch failure happens
    /// before the watch loop even starts, so nothing was ever absorbed -- the xlsx `open` itself
    /// just generated is removed rather than left sitting next to the .c7 with no editor ever
    /// having touched it.</summary>
    [Fact]
    public void Open_EditorLaunchFails_RemovesTheXlsxItCreated()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");

        (int exitCode, _, string stderr) = CliRunner.Run(
            "open", file, "--editor", "tsheet-open-test-nonexistent-editor-xyz", "--once", "--timeout", "1");

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.False(File.Exists(xlsxPath), "expected the generated xlsx to be removed after a launch failure.");
    }

    /// <summary>task030 B2: the same cleanup applies to the status file `open` had already written
    /// (state "watching") before the launch attempt -- the admiral's report named this file
    /// specifically.</summary>
    [Fact]
    public void Open_EditorLaunchFails_RemovesTheStatusFileItWrote()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string statusPath = file + ".tsheet-status.json";

        (int exitCode, _, string stderr) = CliRunner.Run(
            "open", file, "--editor", "tsheet-open-test-nonexistent-editor-xyz", "--once", "--timeout", "1");

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.False(File.Exists(statusPath), "expected the status file to be removed after a launch failure.");
    }

    /// <summary>task030 B3 (docs/design.md D32, the same D22 line reused: "1回でも取り込んでいたら、
    /// どちらも残す"): once anything has ever been absorbed, the cleanup must not run at all.
    /// `open`'s only editor-launch attempt happens before its watch loop starts, so this guard can
    /// never actually be exercised by driving a real launch failure through `open` end-to-end --
    /// it is exercised directly against the same cleanup Commands.Open itself calls
    /// (Commands.CleanupAfterEditorLaunchFailure), with a pre-existing xlsx and status file
    /// standing in for ones a prior, successful absorb would have left behind.</summary>
    [Fact]
    public void Open_EditorLaunchFails_AfterASuccessfulAbsorb_KeepsBoth()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("enemy.xlsx");
        string statusPath = dir.FilePath("enemy.c7.tsheet-status.json");
        File.WriteAllText(xlsxPath, "xlsx content");
        File.WriteAllText(statusPath, "{}");

        IReadOnlyList<string> removed = Commands.CleanupAfterEditorLaunchFailure(
            xlsxPath, xlsxExistedBeforeThisRun: false, statusPath, everAbsorbed: true);

        Assert.Empty(removed);
        Assert.True(File.Exists(xlsxPath));
        Assert.True(File.Exists(statusPath));
    }

    /// <summary>task030 B4 (docs/design.md D32): only what this run itself created is removed --
    /// an xlsx that already existed before this run started is left in place. ★
    /// (2026-09-24): and now with its own bytes -- `open` moves an xlsx that is not its own aside
    /// before generating, and puts it back when the editor never launched (it used to be
    /// generated over).</summary>
    [Fact]
    public void Open_EditorLaunchFails_DoesNotRemoveAPreexistingXlsx()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        File.WriteAllText(xlsxPath, "pretend this is somebody's unrelated existing xlsx");

        (int exitCode, _, string stderr) = CliRunner.Run(
            "open", file, "--editor", "tsheet-open-test-nonexistent-editor-xyz", "--once", "--timeout", "1");

        Assert.Equal(1, exitCode);
        Assert.True(File.Exists(xlsxPath), "expected a pre-existing xlsx to be left in place, not deleted.");
        Assert.Equal("pretend this is somebody's unrelated existing xlsx", File.ReadAllText(xlsxPath));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.kept-*.xlsx"));
    }

    /// <summary>task030 B5: cleanup is never silent -- what was removed is named on stderr.</summary>
    [Fact]
    public void Open_EditorLaunchFails_SaysWhatItRemoved()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        string statusPath = file + ".tsheet-status.json";

        (int exitCode, _, string stderr) = CliRunner.Run(
            "open", file, "--editor", "tsheet-open-test-nonexistent-editor-xyz", "--once", "--timeout", "1");

        Assert.Equal(1, exitCode);
        Assert.Contains(xlsxPath, stderr, StringComparison.Ordinal);
        Assert.Contains(statusPath, stderr, StringComparison.Ordinal);
    }

    // ---- task014 B: a save that fails to absorb must not end `open`'s watch --------------------

    /// <summary>task014 B1, the load-bearing evidence for the whole item: a save that fails to
    /// absorb (here, a corrupted formula cache) must not end the watch -- a later, correct save
    /// must still be absorbed. Structured like
    /// <see cref="Open_WithoutUntilEditorExits_KeepsWatchingPastEditorExit_AndAbsorbsALaterSave"/>:
    /// `open`'s own launched editor performs the failing save and exits, then a wholly separate
    /// process performs the later correct save once `open`'s launched process is long gone.</summary>
    [Fact]
    public async Task Open_AbsorbFailure_KeepsWatchingAndRecovers()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");

        // Corrupts only goblin's DPS formula cache (G2: 2.5 -> 999), leaving 攻撃力 untouched --
        // a legitimate byte-level change that AbsorbCore must reject via the C7 §5.4 cross-check.
        string editorCmd = $"{FakeEditorPath.ExecutablePath} setcell 敵 G2 999";

        Task<(int ExitCode, string Stdout, string Stderr)> openTask = Task.Run(() =>
            CliRunner.Run("open", file, "--editor", editorCmd, "--once", "--timeout", "10"));

        await Task.Delay(500);

        await RunFakeEditorAsSeparateProcessAsync(xlsxPath, "setcell", "敵", "B2", "150", "G2", "3.75", "H2", "goblin-150");

        (int exitCode, _, string stderr) = await openTask.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(0, exitCode);
        // B1's "毎回報告する": the failed attempt must still have been reported before recovering.
        Assert.Contains("Evaluation", stderr, StringComparison.Ordinal);

        // ★★ The actual evidence for B1: the *later* correct save was absorbed despite the
        // earlier failure -- not just "exit 0", which a no-op could also produce.
        string expectedText = Fixtures.EnemyForXlsxRoundTrip.Replace("goblin\t100\t", "goblin\t150\t", StringComparison.Ordinal);
        Assert.Equal(Utf8NoBom.GetBytes(expectedText), File.ReadAllBytes(file));
    }

    /// <summary>task035 D1/D2: `&lt;file&gt;.absorb-error.txt` is gone -- a failed absorb during
    /// `open` now leaves its trail outside the terminal in the status file's own <c>errors</c>
    /// field instead (unflattened, R7), and a later successful absorb clears it back to empty the
    /// same way the sidecar used to disappear.</summary>
    [Fact]
    public async Task Open_AbsorbFailure_RecordsErrorsInStatusFile_AndClearsThemOnRecovery()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        string statusPath = file + ".tsheet-status.json";
        string sidecarPath = file + ".absorb-error.txt";

        string editorCmd = $"{FakeEditorPath.ExecutablePath} setcell 敵 G2 999";

        Task<(int ExitCode, string Stdout, string Stderr)> openTask = Task.Run(() =>
            CliRunner.Run("open", file, "--editor", editorCmd, "--once", "--timeout", "10"));

        bool sawFailureInStatus = false;
        for (int i = 0; i < 100 && !sawFailureInStatus; i++)
        {
            await Task.Delay(50);
            if (!File.Exists(statusPath))
            {
                continue;
            }
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(statusPath));
            if (doc.RootElement.GetProperty("state").GetString() == "failed")
            {
                sawFailureInStatus = true;
                JsonElement errors = doc.RootElement.GetProperty("errors");
                Assert.True(errors.GetArrayLength() > 0);
                Assert.Contains(errors.EnumerateArray(), e => e.GetProperty("kind").GetString() == "Evaluation");
            }
        }
        Assert.True(sawFailureInStatus, "expected the status file to report the failed absorb's errors.");
        Assert.False(File.Exists(sidecarPath), "task035 D1: .absorb-error.txt must never be written any more.");

        await RunFakeEditorAsSeparateProcessAsync(xlsxPath, "setcell", "敵", "B2", "150", "G2", "3.75", "H2", "goblin-150");

        (int exitCode, _, _) = await openTask.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(0, exitCode);
        using JsonDocument finalDoc = JsonDocument.Parse(File.ReadAllText(statusPath));
        Assert.Equal(0, finalDoc.RootElement.GetProperty("errors").GetArrayLength());
        Assert.False(File.Exists(sidecarPath));
    }

    /// <summary>task014 B3: recovering from an earlier failure is success, not failure -- the
    /// exit code must be 0 once the outstanding failure is resolved by a later correct save (the
    /// always-failing case -- exit 1 when nothing ever recovers -- is
    /// <see cref="Open_WithCorruptedCache_FailsAndLeavesTextUntouched"/>, unchanged in spirit but
    /// now needing --timeout since a failure alone no longer stops the watch).</summary>
    [Fact]
    public async Task Open_RecoveredAfterFailure_ExitsZero()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");

        string editorCmd = $"{FakeEditorPath.ExecutablePath} setcell 敵 G2 999";

        Task<(int ExitCode, string Stdout, string Stderr)> openTask = Task.Run(() =>
            CliRunner.Run("open", file, "--editor", editorCmd, "--once", "--timeout", "10"));

        await Task.Delay(500);

        await RunFakeEditorAsSeparateProcessAsync(xlsxPath, "setcell", "敵", "B2", "150", "G2", "3.75", "H2", "goblin-150");

        (int exitCode, _, _) = await openTask.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(0, exitCode);
    }

    /// <summary>Runs the fake editor's "setcell" mode as a wholly separate process against
    /// <paramref name="xlsxPath"/>, mirroring the pattern
    /// <see cref="Open_WithoutUntilEditorExits_KeepsWatchingPastEditorExit_AndAbsorbsALaterSave"/>
    /// already uses inline -- the later "someone else saved the file" step several task014 B
    /// tests need, factored out since three of them now repeat it.</summary>
    private static async Task RunFakeEditorAsSeparateProcessAsync(string xlsxPath, params string[] setcellArgs)
    {
        var editPsi = new ProcessStartInfo(FakeEditorPath.ExecutablePath) { UseShellExecute = false };
        foreach (string a in setcellArgs)
        {
            editPsi.ArgumentList.Add(a);
        }
        editPsi.ArgumentList.Add(xlsxPath);
        using Process editProcess = Process.Start(editPsi)!;
        await editProcess.WaitForExitAsync();
        Assert.Equal(0, editProcess.ExitCode);
    }

    /// <summary>task014 D2 (bonus coverage; not one of the named completion-criteria tests): a
    /// program holding the xlsx open exclusively (measured cross-process on this Linux
    /// environment to actually deny every other reader, unlike a merely write-sharing lock --
    /// docs/research/task014-eval.md) for longer than the retry-report threshold must not be
    /// retried in total silence -- `open` should say so once on stderr -- and must still recover
    /// once the lock clears, since the xlsx's content never actually changed.</summary>
    [Fact]
    public void Open_XlsxLockedExclusively_ReportsAfterThresholdThenReadsOnceReleased()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);

        // Locks for longer than Commands.IoRetryReportThreshold (2s) so the "still unable to
        // read" diagnostic must fire, but well within --timeout so the watch also gets a chance
        // to observe the xlsx again once the lock clears.
        string editorCmd = $"{FakeEditorPath.ExecutablePath} lock 3";

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "6");

        Assert.Equal(0, exitCode);
        Assert.Contains("still unable to read", stderr, StringComparison.Ordinal);
    }

    /// <summary>★(依頼 2026-09-25): the double-click build has no stderr -- what is said
    /// there while the watch goes on is told to the observer too.</summary>
    [Fact]
    public void Open_XlsxLockedExclusively_IsAlsoToldToTheObserver()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        var observer = new NotKeptEditsTests.RecordingObserver();

        int exitCode = CliApp.Run(["open", file, "--editor", $"{FakeEditorPath.ExecutablePath} lock 3", "--timeout", "6"],
            new StringWriter(), new StringWriter(), observer);

        Assert.Equal(0, exitCode);
        (string Kind, string _, string Text) said = Assert.Single(observer.Calls);
        Assert.Equal("StillWatching", said.Kind);
        Assert.Contains("still unable to read", said.Text, StringComparison.Ordinal);
    }

    /// <summary>★(依頼 2026-09-25): an unreadable xlsx used to skip the rest of every tick
    /// -- the editor closing (and --timeout) was never seen for as long as it lasted. Now the watch
    /// ends, as a failure (whether the xlsx holds a save not taken cannot be told), leaving it be.</summary>
    [Fact]
    public void Open_EditorClosedWhileTheXlsxStillCannotBeRead_EndsAsAFailure_LeavingItBe()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        string editorCmd = $"{FakeEditorPath.ExecutablePath} holdthenunlock {LibreOfficeLockPathFor(xlsxPath)} 8";

        var stopwatch = Stopwatch.StartNew();
        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "30");
        stopwatch.Stop();

        Assert.Equal(1, exitCode);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"expected the watch to end once the editor closed; took {stopwatch.Elapsed}.");
        Assert.Contains("still unable to read", stderr, StringComparison.Ordinal);
        Assert.Contains("the editor was closed while", stderr, StringComparison.Ordinal);
        Assert.True(File.Exists(xlsxPath));
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
    }

    // ---- task020 (R16/D22): `open` ends on its own once the editor's lock file appears and then
    // disappears, and cleans up the generated xlsx it no longer needs -- but only when nothing
    // unabsorbed would be lost by doing so. --------------------------------------------------

    /// <summary>task020 A1: the LibreOffice-style lock file (<c>.~lock.&lt;name&gt;.xlsx#</c>)
    /// appearing and then disappearing ends the watch on its own -- no --once/--timeout/
    /// --until-editor-exits needed -- having already absorbed the save that happened while it was
    /// present. --timeout is set generously (10s) purely as a hang safety net (task020's own
    /// "must not hang" requirement); the fake editor's own create-lock/save/delete-lock sequence
    /// takes ~600ms (two 300ms pauses), so the stopwatch assertion below (well under the 10s
    /// timeout) is what actually proves the *lock disappearing* ended the watch, not the
    /// --timeout falling back and happening to leave the same exit code / text.</summary>
    [Fact]
    public void Open_EndsWhenTheLockFileDisappears_AfterAbsorbingTheLastSave()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        string lockPath = LibreOfficeLockPathFor(xlsxPath);

        string editorCmd = $"{FakeEditorPath.ExecutablePath} editwithlock {lockPath} 敵 B2 150 G2 3.75 H2 goblin-150";

        var stopwatch = Stopwatch.StartNew();
        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "10");
        stopwatch.Stop();

        Assert.Equal(0, exitCode);
        // task019 A3: EnemyForXlsxRoundTrip has a grid section ('計算メモ'), which a successful
        // absorb always reports as not taken back (C7 §7.2) -- expected here, not a failure.
        Assert.Contains("計算メモ", stderr, StringComparison.Ordinal);

        string expectedText = Fixtures.EnemyForXlsxRoundTrip.Replace("goblin\t100\t", "goblin\t150\t", StringComparison.Ordinal);
        Assert.Equal(Utf8NoBom.GetBytes(expectedText), File.ReadAllBytes(file));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            $"expected 'open' to end as soon as the lock file disappeared, not wait for --timeout; took {stopwatch.Elapsed}.");
    }

    /// <summary>task020 A1: the Excel-style lock file name (<c>~$&lt;name&gt;.xlsx</c>) is
    /// recognised too, not just LibreOffice's -- same scenario as
    /// <see cref="Open_EndsWhenTheLockFileDisappears_AfterAbsorbingTheLastSave"/>, different lock
    /// file name.</summary>
    [Fact]
    public void Open_ExcelStyleLockFileName_IsAlsoRecognised()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        string lockPath = ExcelLockPathFor(xlsxPath);

        string editorCmd = $"{FakeEditorPath.ExecutablePath} editwithlock {lockPath} 敵 B2 150 G2 3.75 H2 goblin-150";

        var stopwatch = Stopwatch.StartNew();
        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "10");
        stopwatch.Stop();

        Assert.Equal(0, exitCode);
        Assert.Contains("計算メモ", stderr, StringComparison.Ordinal);

        string expectedText = Fixtures.EnemyForXlsxRoundTrip.Replace("goblin\t100\t", "goblin\t150\t", StringComparison.Ordinal);
        Assert.Equal(Utf8NoBom.GetBytes(expectedText), File.ReadAllBytes(file));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            $"expected 'open' to end as soon as the lock file disappeared, not wait for --timeout; took {stopwatch.Elapsed}.");
    }

    /// <summary>★(報告 2026-09-25, 実測): LibreOffice removes its lock file and writes it
    /// again on every save, before the content lands. That gap is not the editor closing -- the
    /// save that follows it must still be taken, and the xlsx must not be deleted under it.</summary>
    [Fact]
    public void Open_LockRewrittenDuringASave_IsNotTheEditorClosing()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        string lockPath = LibreOfficeLockPathFor(xlsxPath);

        string editorCmd = $"{FakeEditorPath.ExecutablePath} relock {lockPath} 300 setcell 敵 B2 150 G2 3.75 H2 goblin-150";

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "15");

        Assert.True(exitCode == 0, stderr);
        string expectedText = Fixtures.EnemyForXlsxRoundTrip.Replace("goblin\t100\t", "goblin\t150\t", StringComparison.Ordinal);
        Assert.Equal(Utf8NoBom.GetBytes(expectedText), File.ReadAllBytes(file));
        Assert.False(File.Exists(xlsxPath), "expected the xlsx to be removed once the editor really closed, every save taken.");
    }

    /// <summary>task020 A2: an editor that never produces a lock file at all must not be mistaken
    /// for one that closed instantly (★★ silence is never read as "done") -- `open` must keep
    /// watching exactly as before, all the way out to --timeout. Proven by timing, the same way
    /// <see cref="Open_WithoutUntilEditorExits_DoesNotStopWhenEditorProcessExits_WaitsForTimeoutInstead"/>
    /// proves the analogous task008 claim: if the lock-based stop condition fired on a lock that
    /// was never even created, this would return almost instantly instead of waiting out
    /// --timeout.</summary>
    [Fact]
    public void Open_LockFileNeverAppears_KeepsWatching()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        // "noop" never touches the xlsx and, critically, never creates any lock file either.
        string editorCmd = $"{FakeEditorPath.ExecutablePath} noop 0";

        var stopwatch = Stopwatch.StartNew();
        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "1");
        stopwatch.Stop();

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Equal(originalBytes, File.ReadAllBytes(file));
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromSeconds(1),
            $"expected 'open' to keep watching out to --timeout when no lock file ever appeared; took {stopwatch.Elapsed}.");
    }

    /// <summary>task020 B1: once the editor's lock file disappears with every save absorbed, the
    /// generated xlsx is no longer needed -- <file> already has everything it had -- so `open`
    /// deletes it (R0 item 4: a leftover xlsx invites a stray edit into a file `open` is no longer
    /// watching).</summary>
    [Fact]
    public void Open_DeletesTheGeneratedXlsx_WhenEverySaveWasAbsorbed()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        string lockPath = LibreOfficeLockPathFor(xlsxPath);

        string editorCmd = $"{FakeEditorPath.ExecutablePath} editwithlock {lockPath} 敵 B2 150 G2 3.75 H2 goblin-150";

        (int exitCode, _, _) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "10");

        Assert.Equal(0, exitCode);
        Assert.False(File.Exists(xlsxPath), "expected the generated xlsx to be deleted once every save was absorbed.");
    }

    /// <summary>task020 B2, ★★ the load-bearing case for this whole item: if the *last* save
    /// before the lock disappears failed to absorb, the edit it carries exists nowhere but that
    /// xlsx -- deleting it would erase the edit with no way to recover it. So unlike
    /// <see cref="Open_DeletesTheGeneratedXlsx_WhenEverySaveWasAbsorbed"/>, the xlsx must survive,
    /// and (matching every other data-safety assertion in this file) <c>&lt;file&gt;</c> itself
    /// must remain byte-for-byte untouched.</summary>
    [Fact]
    public void Open_KeepsTheGeneratedXlsx_WhenTheLastSaveFailedToAbsorb()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        string lockPath = LibreOfficeLockPathFor(xlsxPath);

        // Corrupts goblin's DPS formula cache (G2: 2.5 -> 999) without also correcting 攻撃力 (B2)
        // -- the same corrupted-cache shape used elsewhere in this file -- so AbsorbCore's C7 §5.4
        // cross-check rejects this save.
        string editorCmd = $"{FakeEditorPath.ExecutablePath} editwithlock {lockPath} 敵 G2 999";

        var stopwatch = Stopwatch.StartNew();
        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "10");
        stopwatch.Stop();

        Assert.Equal(1, exitCode);
        Assert.Contains("Evaluation", stderr, StringComparison.Ordinal);
        Assert.True(File.Exists(xlsxPath), "expected the generated xlsx to survive since the last save was never absorbed.");

        // ★★ The actual data-safety claim: the unabsorbed edit is not lost -- it is only reachable
        // via the still-present xlsx, and <file>'s own text was never touched by the failed absorb.
        Assert.Equal(originalBytes, File.ReadAllBytes(file));

        // Proves this exited because the lock disappeared, not because --timeout happened to
        // fall back to the same exit code/xlsx-left-alone shape the pre-task020 behavior already
        // had at timeout (see the doc comment above).
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            $"expected 'open' to end as soon as the lock file disappeared, not wait for --timeout; took {stopwatch.Elapsed}.");
    }

    /// <summary>task020 B3 + task035 D1/D2: when the xlsx is kept because the last save failed to
    /// absorb, that fact is on stderr (a person at the spreadsheet sees it there) and -- since
    /// `&lt;file&gt;.absorb-error.txt` is gone -- recorded in the status file's own
    /// <c>xlsx_kept</c> field instead, so a host polling the file (not the terminal) still learns
    /// it. The original absorb failure's own errors are still in the status file's <c>errors</c>
    /// field, unflattened, the same way task014 B2's sidecar text used to carry them as prose.</summary>
    [Fact]
    public void Open_StatusFileSaysTheXlsxWasKept_WhenAbsorbFailed()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        string lockPath = LibreOfficeLockPathFor(xlsxPath);
        string sidecarPath = file + ".absorb-error.txt";
        string statusPath = file + ".tsheet-status.json";

        string editorCmd = $"{FakeEditorPath.ExecutablePath} editwithlock {lockPath} 敵 G2 999";

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "10");

        Assert.Equal(1, exitCode);
        Assert.False(File.Exists(sidecarPath), "task035 D1: .absorb-error.txt must never be written any more.");
        Assert.Contains("kept", stderr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(xlsxPath, stderr, StringComparison.Ordinal);

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(statusPath));
        Assert.True(doc.RootElement.GetProperty("xlsx_kept").GetBoolean());
        Assert.Contains(doc.RootElement.GetProperty("errors").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "Evaluation");
    }

    private static string LibreOfficeLockPathFor(string xlsxPath)
    {
        string dir = Path.GetDirectoryName(xlsxPath)!;
        string name = Path.GetFileName(xlsxPath);
        return Path.Combine(dir, $".~lock.{name}#");
    }

    private static string ExcelLockPathFor(string xlsxPath)
    {
        string dir = Path.GetDirectoryName(xlsxPath)!;
        string name = Path.GetFileName(xlsxPath);
        return Path.Combine(dir, $"~${name}");
    }

    // ---- task022 (R18/D24, C7 §10.2 v1.6): `open` must not reject its own later saves against
    // the same generated xlsx just because absorbing an earlier one already changed <file> --
    // the embedded fingerprint stays fixed at generation time (task021's fake editor never
    // regenerates the xlsx, exactly like a real editor just re-saving the same open workbook), so
    // every save after the first used to fail with "fingerprint does not match" (the provost's
    // R18 report). The fix is that `open` tracks its own session lineage of fingerprints (task022
    // A1) instead of requiring an exact match to the single most recent one. ---------------------

    /// <summary>task022 A1-A3, ★★ the load-bearing case for this whole item: a second save within
    /// the same `open` session must still be absorbed, even though <c>&lt;file&gt;</c> was already
    /// rewritten by the first absorb (so its fingerprint no longer equals the one embedded in the
    /// xlsx, which never changes within one `open` session). Pre-task022 this failed with
    /// "fingerprint does not match" (R18). Ends via the lock-appears-then-disappears stop
    /// condition (task020/D22) rather than --once/--timeout, since --once would only ever let a
    /// *first* save through at all.</summary>
    [Fact]
    public async Task Open_SecondSaveInTheSameSession_IsAbsorbed()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");

        string editorCmd = $"{FakeEditorPath.ExecutablePath} noop 0";

        Task<(int ExitCode, string Stdout, string Stderr)> openTask = Task.Run(() =>
            CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "10"));

        await Task.Delay(500);

        // First save: an ordinary absorb, indistinguishable from any other first save -- this
        // extends the session's lineage from just the initial text to include this result too
        // (task022 A1).
        await RunFakeEditorAsSeparateProcessAsync(xlsxPath, "setcell", "敵", "B2", "110", "G2", "2.75", "H2", "goblin-110");
        await WaitForFileToContainAsync(file, "goblin\t110\t", TimeSpan.FromSeconds(10));

        // Second save: still against the very same xlsx generation (its embedded fingerprint is
        // still the one this session started with), but <file> on disk is now what the first
        // absorb itself produced -- ends the watch via the lock stop condition once absorbed.
        string lockPath = LibreOfficeLockPathFor(xlsxPath);
        await RunFakeEditorWithLockAsSeparateProcessAsync(xlsxPath, lockPath, "敵", "B2", "120", "G2", "3.00", "H2", "goblin-120");

        (int exitCode, _, string stderr) = await openTask.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("fingerprint", stderr, StringComparison.Ordinal);

        string expectedText = Fixtures.EnemyForXlsxRoundTrip.Replace("goblin\t100\t", "goblin\t120\t", StringComparison.Ordinal);
        Assert.Equal(Utf8NoBom.GetBytes(expectedText), File.ReadAllBytes(file));
    }

    /// <summary>task022 A1/A6: the session's lineage must keep growing, not just accept one extra
    /// fingerprint -- a third and fourth save (each again rewriting <c>&lt;file&gt;</c>, each
    /// still against the one unchanging xlsx generation) must also be absorbed. This is the test
    /// that would catch an implementation that only remembers "the previous" fingerprint instead
    /// of the whole lineage (task022 A1's "この編集の間に自分が作ったテキストの指紋" -- plural, not
    /// singular).</summary>
    [Fact]
    public async Task Open_ThirdAndFourthSaveInTheSameSession_AreAlsoAbsorbed()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");

        string editorCmd = $"{FakeEditorPath.ExecutablePath} noop 0";

        Task<(int ExitCode, string Stdout, string Stderr)> openTask = Task.Run(() =>
            CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "15"));

        await Task.Delay(500);

        await RunFakeEditorAsSeparateProcessAsync(xlsxPath, "setcell", "敵", "B2", "110", "G2", "2.75", "H2", "goblin-110");
        await WaitForFileToContainAsync(file, "goblin\t110\t", TimeSpan.FromSeconds(10));

        await RunFakeEditorAsSeparateProcessAsync(xlsxPath, "setcell", "敵", "B2", "120", "G2", "3.00", "H2", "goblin-120");
        await WaitForFileToContainAsync(file, "goblin\t120\t", TimeSpan.FromSeconds(10));

        await RunFakeEditorAsSeparateProcessAsync(xlsxPath, "setcell", "敵", "B2", "130", "G2", "3.25", "H2", "goblin-130");
        await WaitForFileToContainAsync(file, "goblin\t130\t", TimeSpan.FromSeconds(10));

        // The fourth save also ends the watch (via the lock stop condition) once absorbed.
        string lockPath = LibreOfficeLockPathFor(xlsxPath);
        await RunFakeEditorWithLockAsSeparateProcessAsync(xlsxPath, lockPath, "敵", "B2", "140", "G2", "3.50", "H2", "goblin-140");

        (int exitCode, _, string stderr) = await openTask.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("fingerprint", stderr, StringComparison.Ordinal);

        string expectedText = Fixtures.EnemyForXlsxRoundTrip.Replace("goblin\t100\t", "goblin\t140\t", StringComparison.Ordinal);
        Assert.Equal(Utf8NoBom.GetBytes(expectedText), File.ReadAllBytes(file));
    }

    /// <summary>task022 A2/A4, ★ the other half of D24 ("R3 の網はここ"): something *other than
    /// this session* editing <c>&lt;file&gt;</c> directly (not through the xlsx/absorb at all --
    /// e.g. a person editing the text in another program while `open` is running) must still be
    /// rejected. Its fingerprint was never added to this session's lineage, so it must not be
    /// mistaken for one of this session's own saves; the fingerprint-rejected save must also not
    /// silently overwrite the outside edit.</summary>
    [Fact]
    public async Task Open_TextChangedFromOutsideTheSession_IsStillRejected()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");

        string editorCmd = $"{FakeEditorPath.ExecutablePath} noop 0";

        Task<(int ExitCode, string Stdout, string Stderr)> openTask = Task.Run(() =>
            CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "10"));

        await Task.Delay(500);

        // First save: absorbed normally, extending this session's own lineage (task022 A1).
        await RunFakeEditorAsSeparateProcessAsync(xlsxPath, "setcell", "敵", "B2", "110", "G2", "2.75", "H2", "goblin-110");
        await WaitForFileToContainAsync(file, "goblin\t110\t", TimeSpan.FromSeconds(10));

        // Something other than this session edits <file> directly -- never through xlsx/absorb.
        string outsideEditedText = File.ReadAllText(file).Replace("要確認", "外から編集した", StringComparison.Ordinal);
        Assert.NotEqual(File.ReadAllText(file), outsideEditedText);
        File.WriteAllBytes(file, Utf8NoBom.GetBytes(outsideEditedText));

        // A later save, still against this session's one xlsx generation, must now be rejected --
        // ends the watch via the lock stop condition (task020 B2: the failed save's xlsx survives
        // since it was never absorbed).
        string lockPath = LibreOfficeLockPathFor(xlsxPath);
        await RunFakeEditorWithLockAsSeparateProcessAsync(xlsxPath, lockPath, "敵", "B2", "120", "G2", "3.00", "H2", "goblin-120");

        (int exitCode, _, string stderr) = await openTask.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(1, exitCode);
        Assert.Contains("lineage", stderr, StringComparison.Ordinal);

        // ★★ The rejection must not have silently overwritten the outside edit.
        Assert.Equal(outsideEditedText, File.ReadAllText(file));
    }

    private static async Task WaitForFileToContainAsync(string path, string expectedSubstring, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (File.Exists(path) && File.ReadAllText(path).Contains(expectedSubstring, StringComparison.Ordinal))
            {
                return;
            }
            await Task.Delay(25);
        }
        Assert.Fail($"expected '{path}' to contain '{expectedSubstring}' within {timeout}, but it did not.");
    }

    private static async Task RunFakeEditorWithLockAsSeparateProcessAsync(string xlsxPath, string lockPath, string sheetName, params string[] cellEdits)
    {
        var editPsi = new ProcessStartInfo(FakeEditorPath.ExecutablePath) { UseShellExecute = false };
        foreach (string a in new[] { "editwithlock", lockPath, sheetName }.Concat(cellEdits))
        {
            editPsi.ArgumentList.Add(a);
        }
        editPsi.ArgumentList.Add(xlsxPath);
        using Process editProcess = Process.Start(editPsi)!;
        await editProcess.WaitForExitAsync();
        Assert.Equal(0, editProcess.ExitCode);
    }

    // ---- task021 A (R0 item 6 / D23): `open` writes `<file>.tsheet-status.json` by default so a
    // host (a game engine's editor extension, an IDE) can poll process-independent, located state
    // instead of parsing stdout text or relying on the exit code alone. ------------------------

    /// <summary>task021 A1/A7: `open` writes the status file without any flag, and its terminal
    /// write carries real, parseable timestamps and the fields <see cref="Commands.Open"/>'s
    /// D23-shaped document promises -- <c>tsheet</c>/<c>c7</c> identify the build and contract
    /// version, <c>file</c>/<c>xlsx</c> name the two paths involved, and <c>absorbed_at</c> is set
    /// once a save has actually landed.</summary>
    [Fact]
    public void Open_WritesStatusFile_WithStateAndTimestamps()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string statusPath = file + ".tsheet-status.json";

        string editorCmd = $"{FakeEditorPath.ExecutablePath} setcell 敵 B2 150 G2 3.75 H2 goblin-150";

        (int exitCode, _, _) = CliRunner.Run("open", file, "--editor", editorCmd, "--once", "--timeout", "10");

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(statusPath), "expected `open` to write a status file by default (no flag).");

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(statusPath));
        JsonElement root = doc.RootElement;

        Assert.Equal("ended", root.GetProperty("state").GetString());
        Assert.Equal(0, root.GetProperty("exit_code").GetInt32());
        Assert.Equal(file, root.GetProperty("file").GetString());
        Assert.Equal(Path.ChangeExtension(file, ".xlsx"), root.GetProperty("xlsx").GetString());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("tsheet").GetString()));
        Assert.Equal(Core.AllowedFunctionsDocument.SupportedC7Version, root.GetProperty("c7").GetString());

        DateTime updated = DateTime.Parse(root.GetProperty("updated").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        Assert.True(DateTime.UtcNow - updated < TimeSpan.FromMinutes(1), "expected 'updated' to be a real, current UTC timestamp.");
        DateTime absorbedAt = DateTime.Parse(root.GetProperty("absorbed_at").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        Assert.True(DateTime.UtcNow - absorbedAt < TimeSpan.FromMinutes(1), "expected 'absorbed_at' to be set once a save landed.");

        Assert.Equal(0, root.GetProperty("errors").GetArrayLength());
        // task019 A3: EnemyForXlsxRoundTrip has a grid section ('計算メモ'), which a successful
        // absorb always reports as not taken back (C7 §7.2) -- expected here, not a failure.
        List<string> gridSections = root.GetProperty("grid_sections_not_taken").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Contains("計算メモ", gridSections);
    }

    /// <summary>task021 A6, the load-bearing test for the whole item: a failed absorb's own
    /// <see cref="Tsheet.Core.TsheetError"/> location must survive into the status file as
    /// structured fields (<c>sheet</c>/<c>row</c>/<c>key</c>/<c>column</c>/<c>kind</c>/
    /// <c>message</c>) -- not collapsed into <see cref="Tsheet.Core.TsheetError.ToString"/>'s
    /// single string, which is R7's whole complaint (a location a host cannot machine-parse back
    /// out of prose). Uses the same corrupted-formula-cache shape as
    /// <see cref="Open_WithCorruptedCache_FailsAndLeavesTextUntouched"/>.</summary>
    [Fact]
    public void Open_StatusFile_NamesTheSheetRowAndColumnOfAFailedAbsorb()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string statusPath = file + ".tsheet-status.json";

        // Corrupts only goblin's DPS formula cache (G2: 2.5 -> 999), leaving 攻撃力 untouched --
        // AbsorbCore's C7 §5.4 cross-check rejects this save with an [Evaluation] error located at
        // sheet=敵, key=goblin, column=DPS.
        string editorCmd = $"{FakeEditorPath.ExecutablePath} setcell 敵 G2 999";

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--once", "--timeout", "2");

        Assert.Equal(1, exitCode);
        Assert.Contains("Evaluation", stderr, StringComparison.Ordinal);

        Assert.True(File.Exists(statusPath));
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(statusPath));
        JsonElement root = doc.RootElement;

        Assert.Equal("ended_with_failure", root.GetProperty("state").GetString());
        Assert.Equal(1, root.GetProperty("exit_code").GetInt32());

        JsonElement errors = root.GetProperty("errors");
        Assert.True(errors.GetArrayLength() > 0, "expected the status file to carry the failed absorb's own errors.");
        JsonElement firstError = errors[0];

        // ★★ A6: the location survives as separate fields, not one flattened string.
        Assert.Equal("敵", firstError.GetProperty("sheet").GetString());
        Assert.Equal("goblin", firstError.GetProperty("key").GetString());
        Assert.Equal("DPS", firstError.GetProperty("column").GetString());
        Assert.Equal("Evaluation", firstError.GetProperty("kind").GetString());
        Assert.False(string.IsNullOrEmpty(firstError.GetProperty("message").GetString()));
        // "row" is present as a field even though it is null here (this is a runtime cross-check
        // against the xlsx, not a text-file line -- TsheetError.Line is null for this error kind);
        // its presence proves the shape was carried through unflattened, not that every field is
        // always non-null.
        Assert.True(firstError.TryGetProperty("row", out _));
    }

    /// <summary>task021 A5: the status file's terminal write is what a host actually reads --
    /// after the process has already exited, the same way task020's lock-disappears stop
    /// condition (D22) already ends `open` on its own. <c>exit_code</c> must match the process's
    /// real exit code, and the file must still be there to read once <see cref="CliRunner.Run"/>
    /// has already returned.</summary>
    [Fact]
    public void Open_StatusFile_SaysEndedWithExitCode_WhenTheLockDisappears()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        string statusPath = file + ".tsheet-status.json";
        string lockPath = LibreOfficeLockPathFor(xlsxPath);

        string editorCmd = $"{FakeEditorPath.ExecutablePath} editwithlock {lockPath} 敵 B2 150 G2 3.75 H2 goblin-150";

        (int exitCode, _, _) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "10");

        Assert.Equal(0, exitCode);

        Assert.True(File.Exists(statusPath), "expected the status file to still be there once `open` has already exited.");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(statusPath));
        JsonElement root = doc.RootElement;
        Assert.Equal("ended", root.GetProperty("state").GetString());
        Assert.Equal(exitCode, root.GetProperty("exit_code").GetInt32());
    }

    /// <summary>task021 A2/A3: every write replaces the whole document -- an earlier failed
    /// absorb's state must not linger (appended, or left as a stale field) once a later save
    /// recovers, and the file must stay exactly one valid JSON document the whole time (never a
    /// reader-visible half-written or doubled-up one). Structured like
    /// <see cref="Open_AbsorbFailure_KeepsWatchingAndRecovers"/>: a failing save, observed via the
    /// status file while `open`'s own launched process is still failing, followed by a wholly
    /// separate process performing the correcting save.</summary>
    [Fact]
    public async Task Open_StatusFile_IsOverwrittenNotAppended_AndStaysValidJson()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        string statusPath = file + ".tsheet-status.json";

        string editorCmd = $"{FakeEditorPath.ExecutablePath} setcell 敵 G2 999";

        Task<(int ExitCode, string Stdout, string Stderr)> openTask = Task.Run(() =>
            CliRunner.Run("open", file, "--editor", editorCmd, "--once", "--timeout", "10"));

        string? stateDuringFailure = null;
        for (int i = 0; i < 100 && stateDuringFailure is null; i++)
        {
            await Task.Delay(50);
            if (!File.Exists(statusPath))
            {
                continue;
            }
            using JsonDocument probe = JsonDocument.Parse(File.ReadAllText(statusPath));
            string state = probe.RootElement.GetProperty("state").GetString()!;
            if (state == "failed")
            {
                stateDuringFailure = state;
            }
        }
        Assert.Equal("failed", stateDuringFailure);

        await RunFakeEditorAsSeparateProcessAsync(xlsxPath, "setcell", "敵", "B2", "150", "G2", "3.75", "H2", "goblin-150");

        (int exitCode, _, _) = await openTask.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0, exitCode);

        // ★★ A2: exactly one JSON document -- JsonDocument.Parse rejects trailing non-whitespace
        // content by default, which is what a non-atomic in-place rewrite (old bytes followed by
        // new, shorter ones) or a naive append would leave behind.
        string text = File.ReadAllText(statusPath);
        using JsonDocument finalDoc = JsonDocument.Parse(text);
        JsonElement root = finalDoc.RootElement;

        // ★ A3: the recovery overwrote the earlier failure -- it is not still there, appended or
        // merged.
        Assert.Equal("ended", root.GetProperty("state").GetString());
        Assert.Equal(0, root.GetProperty("errors").GetArrayLength());

        // No leftover temp file from the atomic-write mechanism (task021 A2).
        Assert.DoesNotContain(Directory.GetFiles(dir.Path), f => f.Contains(".tmp-", StringComparison.Ordinal));
    }

    /// <summary>task021 A4: a status file left behind by an earlier, unrelated `open` run must
    /// never be read as this run's state -- even when this run fails before ever reaching the
    /// watch loop (here, the document itself fails to parse). "起動時に古いものを消す".</summary>
    [Fact]
    public void Open_DeletesAStaleStatusFileAtStartup()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("broken.c7", Fixtures.F(
            "---",
            "c7: \"99.9\"",
            "sheet: 敵",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "---",
            "id",
            "goblin"));
        string statusPath = file + ".tsheet-status.json";

        // A stale status file from a previous, successful `open` session -- must not still read
        // as "watching" once this run (which never gets far enough to watch anything) is done.
        File.WriteAllText(statusPath, "{\"state\":\"watching\",\"exit_code\":null,\"stale\":true}");

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", "irrelevant-unused-editor", "--once");

        Assert.Equal(1, exitCode);
        Assert.Contains("Unsupported c7 version", stderr, StringComparison.Ordinal);

        Assert.True(File.Exists(statusPath));
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(statusPath));
        JsonElement root = doc.RootElement;

        Assert.False(root.TryGetProperty("stale", out _), "expected the stale status file's own content to be gone, not merged with.");
        Assert.Equal("ended_with_failure", root.GetProperty("state").GetString());
        Assert.Equal(1, root.GetProperty("exit_code").GetInt32());
        Assert.True(root.GetProperty("errors").GetArrayLength() > 0);
    }

    // ---- task024 A (docs/design.md D26): editor resolution -- --editor > $TSHEET_EDITOR > the
    // config file > auto-detecting a known editor > the OS's own `.xlsx` association -- and
    // task024 B: `open` must say something once if it watches for a while with no sign an editor
    // is actually attached, without ever stopping the watch because of it. --------------------

    /// <summary>task024 A1/A2: with neither --editor nor $TSHEET_EDITOR set, the config file (a
    /// single, environment-variable-located JSON file -- overridden here via $XDG_CONFIG_HOME to
    /// a throwaway directory rather than ever touching a real person's actual config file) is
    /// what decides the editor.</summary>
    [Fact]
    public void Open_EditorFromConfigFile_IsUsed_WhenNoFlagOrEnv()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);

        string xdgHome = Path.Combine(dir.Path, "xdg-config");
        Directory.CreateDirectory(Path.Combine(xdgHome, "tsheet"));

        using IDisposable envXdg = WithEnvironmentVariable("XDG_CONFIG_HOME", xdgHome);
        using IDisposable envEditor = WithEnvironmentVariable("TSHEET_EDITOR", null);
        string configPath = EditorConfigFile.GetPath();
        File.WriteAllText(configPath, $"{{\"editor\": {JsonSerializer.Serialize(FakeEditorPath.ExecutablePath)}}}");

        (int exitCode, string stdout, _) = CliRunner.Run("open", file, "--timeout", "2");

        Assert.Equal(0, exitCode);
        Assert.Contains(
            $"using editor '{FakeEditorPath.ExecutablePath}' (source: config file '{configPath}').",
            stdout, StringComparison.Ordinal);
    }

    /// <summary>task024 A1: proves the whole priority chain, not just "a flag exists" -- --editor
    /// wins even with both $TSHEET_EDITOR and a config file also present (neither of those two is
    /// ever actually launched, which is itself part of the proof: they do not need to be
    /// launchable commands at all to lose), and with no --editor, $TSHEET_EDITOR wins over the
    /// config file the same way.</summary>
    [Fact]
    public void Open_FlagBeatsEnv_AndEnvBeatsConfigFile()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);

        string xdgHome = Path.Combine(dir.Path, "xdg-config");
        Directory.CreateDirectory(Path.Combine(xdgHome, "tsheet"));
        using IDisposable envXdg = WithEnvironmentVariable("XDG_CONFIG_HOME", xdgHome);
        string configPath = EditorConfigFile.GetPath();
        File.WriteAllText(configPath, "{\"editor\": \"tsheet-open-test-config-editor-never-launched\"}");

        string flagEditorCmd = $"{FakeEditorPath.ExecutablePath} noop 0";

        using (WithEnvironmentVariable("TSHEET_EDITOR", "tsheet-open-test-env-editor-never-launched"))
        {
            (int exitCode, string stdout, _) = CliRunner.Run("open", file, "--editor", flagEditorCmd, "--timeout", "2");
            Assert.Equal(0, exitCode);
            Assert.Contains($"using editor '{flagEditorCmd}' (source: flag --editor).", stdout, StringComparison.Ordinal);
        }

        string envEditorCmd = $"{FakeEditorPath.ExecutablePath} noop 0";
        using (WithEnvironmentVariable("TSHEET_EDITOR", envEditorCmd))
        {
            (int exitCode, string stdout, _) = CliRunner.Run("open", file, "--timeout", "2");
            Assert.Equal(0, exitCode);
            Assert.Contains(
                $"using editor '{envEditorCmd}' (source: environment variable TSHEET_EDITOR).",
                stdout, StringComparison.Ordinal);
        }
    }

    /// <summary>task024 A4: a config file that exists but cannot be used (here, invalid JSON) is
    /// named in a warning and skipped -- resolution keeps going, past auto-detection (also
    /// deterministically empty here, via an empty $PATH -- docs/design.md D26 says auto-detection
    /// only checks known locations, so this is not "hiding" a real editor, just guaranteeing this
    /// test's outcome does not depend on what happens to be installed on whatever machine runs
    /// it) all the way to attempting the OS default, which then itself fails to launch (`xdg-open`
    /// is not found on the emptied $PATH either) -- proving the broken config file did not halt
    /// resolution partway, only that this particular chain has nothing left to fall back to.</summary>
    [Fact]
    public void Open_BrokenConfigFile_WarnsByNameAndFallsThrough()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);

        string xdgHome = Path.Combine(dir.Path, "xdg-config");
        Directory.CreateDirectory(Path.Combine(xdgHome, "tsheet"));
        using IDisposable envXdg = WithEnvironmentVariable("XDG_CONFIG_HOME", xdgHome);
        string configPath = EditorConfigFile.GetPath();
        File.WriteAllText(configPath, "{ this is not valid json");

        string emptyPathDir = Path.Combine(dir.Path, "empty-path");
        Directory.CreateDirectory(emptyPathDir);

        using IDisposable envEditor = WithEnvironmentVariable("TSHEET_EDITOR", null);
        using IDisposable envPath = WithEnvironmentVariable("PATH", emptyPathDir);

        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--once", "--timeout", "3");

        Assert.Equal(1, exitCode);
        Assert.Contains($"config file '{configPath}'", stderr, StringComparison.Ordinal);
        Assert.Contains("not valid JSON", stderr, StringComparison.Ordinal);
        Assert.Contains("falling through to auto-detection", stderr, StringComparison.Ordinal);
        Assert.Contains("failed to launch editor", stderr, StringComparison.Ordinal);
    }

    /// <summary>task024 A5, the general case (a real save also happens here, proving this new
    /// announcement did not disturb the pre-existing behavior it was added alongside).</summary>
    [Fact]
    public void Open_PrintsWhichEditorItUsed_AndWhereThatCameFrom()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);

        string editorCmd = $"{FakeEditorPath.ExecutablePath} setcell 敵 B2 150 G2 3.75 H2 goblin-150";

        (int exitCode, string stdout, _) = CliRunner.Run("open", file, "--editor", editorCmd, "--once", "--timeout", "10");

        Assert.Equal(0, exitCode);
        Assert.Contains($"using editor '{editorCmd}' (source: flag --editor).", stdout, StringComparison.Ordinal);
    }

    /// <summary>task024 A3/A6: auto-detection only checks whether a program named 'localc' (or
    /// 'libreoffice') exists somewhere on $PATH (docs/design.md D26: known locations only, never
    /// an exhaustive search) -- exercised here with a trivial always-exiting shell script under
    /// that name rather than a real LibreOffice install (this environment has none, confirmed
    /// absent by `which localc libreoffice` beforehand). When this stage is what decides the
    /// editor, the line that would pin the same choice into the config file must also be printed.
    /// ★ task024 A3's Windows candidate list is a fixed set of absolute Program Files paths this
    /// cannot safely create in a test (and this environment has no Windows to verify against at
    /// all) -- untested there, same as docs/design.md D26 already says outright.</summary>
    [Fact]
    public void Open_AutoDetectedEditor_AlsoPrintsTheConfigLineToPinIt()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);

        string fakePathDir = Path.Combine(dir.Path, "fake-path");
        Directory.CreateDirectory(fakePathDir);
        string localcPath = Path.Combine(fakePathDir, "localc");
        File.WriteAllText(localcPath, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(
            localcPath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        string xdgHome = Path.Combine(dir.Path, "xdg-config-empty");
        Directory.CreateDirectory(Path.Combine(xdgHome, "tsheet")); // no config.json inside

        string? realPath = Environment.GetEnvironmentVariable("PATH");
        using IDisposable envPath = WithEnvironmentVariable("PATH", fakePathDir + Path.PathSeparator + realPath);
        using IDisposable envXdg = WithEnvironmentVariable("XDG_CONFIG_HOME", xdgHome);
        using IDisposable envEditor = WithEnvironmentVariable("TSHEET_EDITOR", null);
        string configPath = EditorConfigFile.GetPath();

        (int exitCode, string stdout, _) = CliRunner.Run("open", file, "--timeout", "2");

        Assert.Equal(0, exitCode);
        Assert.Contains("using editor 'localc' (source: auto-detected).", stdout, StringComparison.Ordinal);
        Assert.Contains($"add {{\"editor\": \"localc\"}} to '{configPath}'", stdout, StringComparison.Ordinal);
    }

    /// <summary>task024 B1/B2, the load-bearing test: if `open` watches for a while with no save
    /// and no editor lock file ever appearing, it must say so exactly once on stderr -- naming the
    /// editor it used and how to configure a different one -- and then keep watching regardless,
    /// proven here by timing (waiting out the full --timeout rather than stopping the instant it
    /// warns).</summary>
    [Fact]
    public void Open_NoSaveAndNoLock_WarnsOnce_ButKeepsWatching()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        byte[] originalBytes = File.ReadAllBytes(file);

        // Never touches the xlsx and never creates a lock file for the whole run. ★ The warn
        // threshold is 30s for a person (a cold GUI editor start easily exceeds a few seconds --
        // see Commands.NoActivityWarnThreshold); this test shortens it to 3s through the same
        // env var rather than making the human-facing default fast enough for a test.
        string editorCmd = $"{FakeEditorPath.ExecutablePath} noop 8";

        using var shortWarn = WithEnvironmentVariable("TSHEET_NO_ACTIVITY_WARN_SECONDS", "3");
        var stopwatch = Stopwatch.StartNew();
        (int exitCode, _, string stderr) = CliRunner.Run("open", file, "--editor", editorCmd, "--timeout", "8");
        stopwatch.Stop();

        Assert.Equal(0, exitCode);
        Assert.Equal(originalBytes, File.ReadAllBytes(file));

        const string warningText = "may not be a program you can edit the sheet with";
        Assert.Contains(warningText, stderr, StringComparison.Ordinal);
        Assert.Contains(editorCmd, stderr, StringComparison.Ordinal);
        Assert.Contains("--editor", stderr, StringComparison.Ordinal);
        Assert.Contains("TSHEET_EDITOR", stderr, StringComparison.Ordinal);

        // B2: said exactly once, not on every tick of the watch loop.
        int occurrences = 0;
        for (int index = stderr.IndexOf(warningText, StringComparison.Ordinal); index >= 0;
             index = stderr.IndexOf(warningText, index + 1, StringComparison.Ordinal))
        {
            occurrences++;
        }
        Assert.Equal(1, occurrences);

        // B2: the warning did not stop the watch -- it ran out the full --timeout instead.
        Assert.True(stopwatch.Elapsed >= TimeSpan.FromSeconds(8),
            $"expected 'open' to keep watching past its own no-activity warning out to --timeout; took {stopwatch.Elapsed}.");
    }

    /// <summary>★(依頼 2026-09-25): the same warning, told to the observer (the
    /// double-click build has no stderr to show it on).</summary>
    [Fact]
    public void Open_NoSaveAndNoLock_IsAlsoToldToTheObserver()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Fixtures.EnemyForXlsxRoundTrip);
        var observer = new NotKeptEditsTests.RecordingObserver();

        // ★ 3s, the same as Open_NoSaveAndNoLock_WarnsOnce_ButKeepsWatching: the variable is process-wide,
        // and a shorter one reached tests in other classes (run in parallel) that watch for 1s.
        using var shortWarn = WithEnvironmentVariable("TSHEET_NO_ACTIVITY_WARN_SECONDS", "3");
        int exitCode = CliApp.Run(["open", file, "--editor", $"{FakeEditorPath.ExecutablePath} noop 0", "--timeout", "5"],
            new StringWriter(), new StringWriter(), observer);

        Assert.Equal(0, exitCode);
        (string Kind, string _, string Text) said = Assert.Single(observer.Calls);
        Assert.Equal("StillWatching", said.Kind);
        Assert.Contains("may not be a program you can edit the sheet with", said.Text, StringComparison.Ordinal);
    }

    /// <summary>Sets an environment variable for the lifetime of the returned scope and restores
    /// whatever it was before, including "unset" (<paramref name="value"/> null) -- every task024
    /// editor-resolution test needs this to isolate itself from both the real machine's actual
    /// environment and from every other test in this class.</summary>
    private static IDisposable WithEnvironmentVariable(string name, string? value)
    {
        string? previous = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
        return new RestoreEnvironmentVariable(name, previous);
    }

    private sealed class RestoreEnvironmentVariable : IDisposable
    {
        private readonly string _name;
        private readonly string? _previous;

        public RestoreEnvironmentVariable(string name, string? previous)
        {
            _name = name;
            _previous = previous;
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
    }

    [Fact]
    public void Help_MentionsOpenCommand()
    {
        (int exitCode, string stdout, _) = CliRunner.Run("--help");

        Assert.Equal(0, exitCode);
        Assert.Contains("open <file>", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_MentionsUntilEditorExitsOption()
    {
        (int exitCode, string stdout, _) = CliRunner.Run("--help");

        Assert.Equal(0, exitCode);
        Assert.Contains("--until-editor-exits", stdout, StringComparison.Ordinal);
    }
}
