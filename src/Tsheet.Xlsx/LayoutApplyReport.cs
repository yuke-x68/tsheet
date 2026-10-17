namespace Tsheet.Xlsx;

/// <summary>What happened while applying a <c>.c7layout</c> file during xlsx generation
/// (<see cref="XlsxGenerator.Generate(Tsheet.Core.TsheetReadResult,byte[]?,out LayoutApplyReport)"/>):
/// docs/layout-format.md C11's "読めない行は報告して飛ばす" and C7's "当てる時は無視して報告する",
/// both non-fatal to generation itself.</summary>
public sealed class LayoutApplyReport
{
    /// <summary>One entry per unreadable layout-file line, already formatted as
    /// <c>"&lt;line&gt;: &lt;message&gt;"</c> (the caller knows the file path, this does not).</summary>
    public IReadOnlyList<string> UnreadableLines { get; }

    /// <summary>Entries that parsed fine but named a column/row/sheet the current document does
    /// not have (a stale entry, or one naming a grid section -- layout-format.md A9).</summary>
    public int StaleEntriesSkipped { get; }

    public LayoutApplyReport(IReadOnlyList<string> unreadableLines, int staleEntriesSkipped)
    {
        UnreadableLines = unreadableLines;
        StaleEntriesSkipped = staleEntriesSkipped;
    }

    public static readonly LayoutApplyReport None = new(Array.Empty<string>(), 0);

    public bool HasAnything => UnreadableLines.Count > 0 || StaleEntriesSkipped > 0;
}
