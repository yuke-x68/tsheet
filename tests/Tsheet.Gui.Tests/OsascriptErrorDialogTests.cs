namespace Tsheet.Gui.Tests;

/// <summary>★(Mac 版 tsheetw): osascript そのものはここ(Linux)では動かせない ——
/// 渡す引数の組み立てだけを見る。★ 本文はソースに埋め込まず argv で渡すので、引用符・バックスラッシュ・
/// 改行が入っていても、そのままの文字列が引数になること。</summary>
public sealed class OsascriptErrorDialogTests
{
    [Fact]
    public void BuildArguments_PassesTitleAndMessageVerbatim_AsRunArguments()
    {
        string message = "C:\\path \"quoted\"\nsecond line";
        IReadOnlyList<string> args = OsascriptErrorDialog.BuildArguments("tsheet", message);

        Assert.Equal("-e", args[0]);
        Assert.Equal("on run argv", args[1]);
        Assert.Equal("activate", args[3]);
        Assert.Contains("display alert (item 1 of argv) message (item 2 of argv) as critical", args[5], StringComparison.Ordinal);
        Assert.Equal("end run", args[7]);
        Assert.Equal("tsheet", args[8]);
        Assert.Equal(message, args[9]);
        Assert.Equal(10, args.Count);
    }

    [Fact]
    public void BuildArguments_Warning_IsShownAsAWarning_NotCritical()
    {
        IReadOnlyList<string> args = OsascriptErrorDialog.BuildArguments("tsheet", "m", critical: false);

        Assert.Contains("as warning", args[5], StringComparison.Ordinal);
        Assert.DoesNotContain("critical", args[5], StringComparison.Ordinal);
    }
}
