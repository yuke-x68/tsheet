namespace Tsheet.Cli;

/// <summary>task024 A3 (docs/design.md D26 item 2): checks a short list of *known* locations a
/// spreadsheet editor is likely to already be installed at -- never an exhaustive filesystem
/// search ("総当たりの探索をしない"). Placed ahead of the OS's own `.xlsx` file association in
/// the resolution order because that association is not uncommonly a *viewer* (a browser, a
/// preview pane) rather than something that can actually edit and save -- exactly the failure
/// mode task024 exists to fix (the provost's own machine opens Chrome). Returning nothing here is
/// an expected, silent outcome (not every machine has one of these installed); the caller falls
/// through to the OS default in that case.</summary>
internal static class EditorAutoDetector
{
    /// <summary>A handful of install locations LibreOffice and Excel commonly use on Windows.
    /// ★ Unverified in this environment (Linux; no Windows machine to check real install paths
    /// against) -- these are the conventional default paths, not measured ones.</summary>
    private static readonly string[] WindowsCandidatePaths =
    [
        @"C:\Program Files\LibreOffice\program\scalc.exe",
        @"C:\Program Files (x86)\LibreOffice\program\scalc.exe",
        @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE",
        @"C:\Program Files (x86)\Microsoft Office\root\Office16\EXCEL.EXE",
    ];

    /// <summary>★(依頼「Mac 用のビルド」2026-09-24): macOS の既定の置き場。
    /// ★ LibreOffice は中の <c>soffice</c> を直接起動する(引数のファイルを受け取る)。
    /// ★ Excel for Mac は起動時の引数でファイルを受け取らない(Mac のアプリはファイルを Apple Events で
    /// 受け取る)∴ <c>open -a "Microsoft Excel"</c> の形で返す —— 丸ごとはファイルでないので、
    /// ResolveEditorTokensForLaunch が引用符を保って分ける。★ OS の既定(<c>open</c> だけ)に任せないのは、
    /// Excel の無い Mac では .xlsx の既定が Numbers で、Numbers は xlsx に保存しない(D26 の「閲覧器が開く」
    /// と同じ失敗)から。★ Mac の実機では確かめていない(こちらに Mac が無い)。</summary>
    internal const string MacLibreOfficePath = "/Applications/LibreOffice.app/Contents/MacOS/soffice";
    internal const string MacExcelAppPath = "/Applications/Microsoft Excel.app";
    internal const string MacExcelCommand = "open -a \"Microsoft Excel\"";

    internal static string? DetectMac(Func<string, bool> fileExists, Func<string, bool> directoryExists)
    {
        if (fileExists(MacLibreOfficePath))
        {
            return MacLibreOfficePath;
        }
        if (directoryExists(MacExcelAppPath))
        {
            return MacExcelCommand;
        }
        return null;
    }

    /// <summary>Executable names checked against every directory on $PATH on Linux/macOS --
    /// <c>localc</c> is LibreOffice Calc's own launcher (distinct from the <c>libreoffice</c>
    /// umbrella launcher, checked second since it opens the full suite chooser first on some
    /// distributions rather than going straight to Calc).</summary>
    private static readonly string[] PosixCandidateNames = ["localc", "libreoffice"];

    /// <summary>Returns a launchable command (an absolute path on Windows, a bare name resolved
    /// via $PATH at launch time on Linux/macOS) for the first known editor found, or null if none
    /// of the known locations exist.</summary>
    public static string? Detect()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (string candidate in WindowsCandidatePaths)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            return null;
        }

        if (OperatingSystem.IsMacOS() && DetectMac(File.Exists, Directory.Exists) is { } mac)
        {
            return mac;
        }

        string? pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVariable))
        {
            return null;
        }

        foreach (string directory in pathVariable.Split(Path.PathSeparator))
        {
            if (directory.Length == 0)
            {
                continue;
            }
            foreach (string name in PosixCandidateNames)
            {
                if (File.Exists(Path.Combine(directory, name)))
                {
                    // Returned as a bare name (not the resolved absolute path): the process
                    // launcher (Commands.Open) starts it the same way a shell would look it up on
                    // $PATH again at that point, which is what a real invocation looks like too.
                    return name;
                }
            }
        }
        return null;
    }
}
