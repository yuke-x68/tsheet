namespace Tsheet.Cli;

/// <summary>★(依頼 2026-09-24「利用者が気づいて、エラー内容を私に報告するための経路が
/// 欲しい」): what `open` tells a front end *while it is still watching* -- the person is at the
/// spreadsheet, not at a terminal, and the double-click build (tsheetw) has no terminal at all, so
/// until now a failed save said nothing until the editor was closed, and an edit that could not be
/// kept said nothing ever. Every call is made on `open`'s own thread and must return promptly (a
/// front end that shows a dialog does so without blocking the watch). The same text also goes to
/// stderr, so a terminal user sees exactly what a front end is told.</summary>
public interface IOpenObserver
{
    /// <summary>A save could not be taken into <paramref name="file"/>; the text is unchanged and
    /// the edit is still only in the xlsx. <paramref name="details"/> is what absorb printed.</summary>
    void SaveNotTaken(string file, string details);

    /// <summary>A save was taken, but these edits in it were not kept -- only ones not already
    /// reported earlier in this same `open` session.</summary>
    void EditsNotKept(string file, IReadOnlyList<string> messages);

    /// <summary>An xlsx already where `open` generates held something that is not in <paramref
    /// name="file"/> (most likely a save from an earlier session that could not be taken); instead
    /// of generating over it, it was renamed to <paramref name="movedTo"/>.</summary>
    void XlsxMovedAside(string file, string movedTo);

    /// <summary>★(依頼 2026-09-25「監視が何も言わずに回り続ける問題は直して欲しい」): taking a
    /// save into <paramref name="file"/> kept failing with an error inside tsheet -- the same xlsx,
    /// long enough that it is not a save still being written -- so it is treated as not taken and the
    /// xlsx is kept. Unless the error itself says what to do, this is most likely a defect in tsheet.
    /// <paramref name="details"/> carries the error in full (stack trace included), for a report.</summary>
    void SaveFailedWithAnError(string file, string details);

    /// <summary>The watch goes on, but something is off that a person at the spreadsheet would not
    /// otherwise see: the xlsx cannot be opened for reading, or neither a save nor the editor's lock
    /// file has appeared at all. <paramref name="message"/> is what went to stderr.</summary>
    void StillWatching(string file, string message);
}
