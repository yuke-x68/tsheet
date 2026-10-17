namespace Tsheet.Xlsx;

/// <summary>What <see cref="XlsxReader.ReconcileLayout"/> found while comparing a <c>.c7layout</c>
/// file against the xlsx it was just absorbed from (docs/design.md D35 C3-C8).</summary>
public sealed class LayoutReconcileResult
{
    /// <summary>The layout file's new canonical bytes. Compare against the current file's own
    /// bytes before writing -- when they are equal (nothing changed, D35 C6), the file must not be
    /// touched at all, not even rewritten with the same content (a write would still update the
    /// mtime, which C6 explicitly forbids).</summary>
    public byte[] NewBytes { get; }

    /// <summary>Total number of entries added, removed, or changed in value, across every
    /// category -- 0 means <see cref="NewBytes"/> is guaranteed byte-identical to whatever was
    /// parsed in.</summary>
    public int TotalChanges { get; }

    /// <summary>Change counts by category ("width", "height", "fill", "font", "freeze", "zoom"),
    /// in that order, for the D35 C8 stderr line (e.g. "3 change(s) -- width 2, fill 1").</summary>
    public IReadOnlyList<(string Category, int Count)> ChangesByCategory { get; }

    /// <summary>Entries dropped because their column/row/sheet no longer exists (D35 C7).</summary>
    public int DroppedStaleCount { get; }

    /// <summary>Current layout file lines this reader could not parse, as
    /// <c>"&lt;line&gt;: &lt;message&gt;"</c> (D35 C11).</summary>
    public IReadOnlyList<string> UnreadableLines { get; }

    public LayoutReconcileResult(
        byte[] newBytes, int totalChanges, IReadOnlyList<(string Category, int Count)> changesByCategory,
        int droppedStaleCount, IReadOnlyList<string> unreadableLines)
    {
        NewBytes = newBytes;
        TotalChanges = totalChanges;
        ChangesByCategory = changesByCategory;
        DroppedStaleCount = droppedStaleCount;
        UnreadableLines = unreadableLines;
    }
}
