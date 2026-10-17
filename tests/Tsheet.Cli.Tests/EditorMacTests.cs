namespace Tsheet.Cli.Tests;

/// <summary>★(依頼「Mac 用のビルド」2026-09-24): macOS でだけ通る分岐を、ファイルの有無を
/// 差し替えて Linux の上で確かめる。★ Mac の実機での起動そのものは確かめていない(こちらに Mac が無い)。</summary>
public sealed class EditorMacTests
{
    [Fact]
    public void DetectMac_PrefersLibreOffice_ThenExcel_ThenNothing()
    {
        Assert.Equal(EditorAutoDetector.MacLibreOfficePath,
            EditorAutoDetector.DetectMac(f => f == EditorAutoDetector.MacLibreOfficePath, d => d == EditorAutoDetector.MacExcelAppPath));
        Assert.Equal("open -a \"Microsoft Excel\"",
            EditorAutoDetector.DetectMac(_ => false, d => d == EditorAutoDetector.MacExcelAppPath));
        Assert.Null(EditorAutoDetector.DetectMac(_ => false, _ => false));
    }

    /// <summary>★ Excel の形は丸ごとはファイルでないので分けられ、引用符の中の空白は保たれる。</summary>
    [Fact]
    public void MacExcelCommand_SplitsIntoOpenDashAAndTheAppName()
    {
        Assert.Equal(new[] { "open", "-a", "Microsoft Excel" }, Commands.ResolveEditorTokensForLaunch(EditorAutoDetector.MacExcelCommand));
    }

    [Fact]
    public void OsDefault_IsOpenOnMac_XdgOpenOnLinux_ShellAssociationOnWindows()
    {
        Assert.Equal(("open", "open"), EditorResolver.OsDefault(isWindows: false, isMac: true));
        Assert.Equal(("xdg-open", "xdg-open"), EditorResolver.OsDefault(isWindows: false, isMac: false));
        Assert.Null(EditorResolver.OsDefault(isWindows: true, isMac: false).Command);
    }
}
