namespace Tsheet.Gui.Tests;

/// <summary>★(依頼 2026-09-24「利用者が気づいて、エラー内容を私に報告するための経路が欲しい」):
/// what the double-click build does with `open`'s news while the editor is still open.</summary>
public sealed class GuiOpenObserverTests
{
    [Fact]
    public void SaveNotTaken_IsRecorded_AndShownAsAnError_NamingTheReport()
    {
        using var reports = new TempReportDir();
        var dialog = new FakeErrorDialog();
        var observer = new GuiOpenObserver(dialog, new ReportLog(reports.Path, ["/data/GameData.c7"]));

        observer.SaveNotTaken("/data/GameData.c7", "[Evaluation] 敵[goblin].DPS: Formula cell G2's cached value 999 disagrees\n");
        observer.WaitUntilAllShown();

        string report = Assert.Single(Directory.GetFiles(reports.Path));
        Assert.EndsWith("-GameData.txt", report, StringComparison.Ordinal);
        Assert.Contains("Formula cell G2's cached value 999 disagrees", File.ReadAllText(report), StringComparison.Ordinal);
        (bool isWarning, string message) = Assert.Single(dialog.All);
        Assert.False(isWarning);
        Assert.Contains("could not be taken into 'GameData.c7'", message, StringComparison.Ordinal);
        Assert.Contains("Formula cell G2's cached value 999 disagrees", message, StringComparison.Ordinal);
        Assert.Contains(report, message, StringComparison.Ordinal);
    }

    [Fact]
    public void EditsNotKept_IsShownAsAWarning_AndAppendedToTheSameReport()
    {
        using var reports = new TempReportDir();
        var dialog = new FakeErrorDialog();
        var observer = new GuiOpenObserver(dialog, new ReportLog(reports.Path, ["/data/GameData.c7"]));

        observer.SaveNotTaken("/data/GameData.c7", "first problem");
        observer.EditsNotKept("/data/GameData.c7", ["sheet '敵': 1 merged cell range(s) (D2:D3) were not kept"]);
        observer.WaitUntilAllShown();

        string report = Assert.Single(Directory.GetFiles(reports.Path));
        string text = File.ReadAllText(report);
        Assert.True(text.IndexOf("first problem", StringComparison.Ordinal) < text.IndexOf("(D2:D3)", StringComparison.Ordinal));
        Assert.Equal(2, dialog.All.Count);
        Assert.True(dialog.All[1].IsWarning);
        Assert.Contains("- sheet '敵': 1 merged cell range(s) (D2:D3) were not kept", dialog.All[1].Message, StringComparison.Ordinal);
    }

    /// <summary>★(依頼 2026-09-25): a save that kept failing with an error is an error
    /// dialog asking for the report; what the watch says while going on is a warning.</summary>
    [Fact]
    public void SaveFailedWithAnError_AsksForTheReport_StillWatching_IsAWarning()
    {
        using var reports = new TempReportDir();
        var dialog = new FakeErrorDialog();
        var observer = new GuiOpenObserver(dialog, new ReportLog(reports.Path, ["/data/GameData.c7"]));

        observer.SaveFailedWithAnError("/data/GameData.c7", "tsheet open: taking this save ... kept failing with an error\nSystem.IO.InvalidDataException: File contains corrupted data.\n   at Somewhere()\n");
        observer.StillWatching("/data/GameData.c7", "tsheet open: still unable to read 'GameData.xlsx' after 2s");
        observer.WaitUntilAllShown();

        string report = Assert.Single(Directory.GetFiles(reports.Path));
        string text = File.ReadAllText(report);
        Assert.Contains("   at Somewhere()", text, StringComparison.Ordinal);
        Assert.Contains("still unable to read", text, StringComparison.Ordinal);
        Assert.Equal(2, dialog.All.Count);
        Assert.False(dialog.All[0].IsWarning);
        Assert.Contains("most likely a defect in tsheet", dialog.All[0].Message, StringComparison.Ordinal);
        Assert.Contains(report, dialog.All[0].Message, StringComparison.Ordinal);
        Assert.True(dialog.All[1].IsWarning);
        Assert.Contains("still unable to read", dialog.All[1].Message, StringComparison.Ordinal);
    }

    /// <summary>A dialog sitting on screen must not stop the watch: the observer returns at once
    /// (the dialog is shown on a thread of its own) even while a dialog is still open.</summary>
    [Fact]
    public void AnOpenDialog_DoesNotBlockTheCaller()
    {
        using var reports = new TempReportDir();
        var dialog = new BlockingDialog();
        var observer = new GuiOpenObserver(dialog, new ReportLog(reports.Path, ["a.c7"]));

        observer.SaveNotTaken("a.c7", "one");
        Assert.True(dialog.Opened.Wait(TimeSpan.FromSeconds(10)));
        observer.SaveNotTaken("a.c7", "two"); // returns although the first dialog is still open

        dialog.Release.Set();
        observer.WaitUntilAllShown();
        Assert.Equal(2, dialog.Count);
    }

    private sealed class BlockingDialog : IErrorDialog
    {
        public ManualResetEventSlim Opened { get; } = new();
        public ManualResetEventSlim Release { get; } = new();
        public int Count { get; private set; }

        public void Show(string title, string message)
        {
            Count++;
            Opened.Set();
            Release.Wait();
        }

        public void ShowWarning(string title, string message) => Show(title, message);
    }
}
