namespace Tsheet.Core;

/// <summary>One sheet's worth of <see cref="LayoutEntry"/> rows, indexed by what they target
/// (column name / row key, layout-format.md A7's <see cref="RowKeying.Display"/> form) so both
/// generation (applying a layout to a freshly built worksheet) and reconciliation (comparing a
/// declared layout against a workbook's actual state) can look values up directly instead of
/// re-scanning the flat entry list for every cell.</summary>
internal sealed class LayoutSheetView
{
    public string? Zoom { get; private init; }
    public int? FreezeRows { get; private init; }
    public int? FreezeCols { get; private init; }
    public string? HeadHeight { get; private init; }
    public IReadOnlyDictionary<string, string> Widths { get; private init; } = Empty1;
    public IReadOnlyDictionary<string, string> HeadFill { get; private init; } = Empty1;
    public IReadOnlyDictionary<string, string> HeadFont { get; private init; } = Empty1;
    public IReadOnlyDictionary<string, string> ColFill { get; private init; } = Empty1;
    public IReadOnlyDictionary<string, string> ColFont { get; private init; } = Empty1;
    public IReadOnlyDictionary<string, string> RowFill { get; private init; } = Empty1;
    public IReadOnlyDictionary<string, string> RowFont { get; private init; } = Empty1;
    public IReadOnlyDictionary<string, string> Height { get; private init; } = Empty1;
    public IReadOnlyDictionary<(string RowKey, string Column), string> CellFill { get; private init; } = Empty2;
    public IReadOnlyDictionary<(string RowKey, string Column), string> CellFont { get; private init; } = Empty2;

    /// <summary>task036 A2: flat, like <see cref="HeadFill"/>/<see cref="HeadFont"/> -- a header
    /// has one row, so no col/row/cell layering applies to it.</summary>
    public IReadOnlyDictionary<(string Column, string Attribute), string> HeadStyle { get; private init; } = Empty2;
    public IReadOnlyDictionary<(string Column, string Attribute), string> ColStyle { get; private init; } = Empty2;
    public IReadOnlyDictionary<(string RowKey, string Attribute), string> RowStyle { get; private init; } = Empty2;
    public IReadOnlyDictionary<(string RowKey, string Column, string Attribute), string> CellStyle { get; private init; } = Empty3;

    private static readonly IReadOnlyDictionary<string, string> Empty1 = new Dictionary<string, string>(StringComparer.Ordinal);
    private static readonly IReadOnlyDictionary<(string, string), string> Empty2 = new Dictionary<(string, string), string>();
    private static readonly IReadOnlyDictionary<(string, string, string), string> Empty3 = new Dictionary<(string, string, string), string>();

    public static readonly LayoutSheetView Empty = new();

    public static LayoutSheetView Build(IEnumerable<LayoutEntry> entriesForSheet)
    {
        string? zoom = null;
        int? freezeRows = null, freezeCols = null;
        string? headHeight = null;
        var widths = new Dictionary<string, string>(StringComparer.Ordinal);
        var headFill = new Dictionary<string, string>(StringComparer.Ordinal);
        var headFont = new Dictionary<string, string>(StringComparer.Ordinal);
        var colFill = new Dictionary<string, string>(StringComparer.Ordinal);
        var colFont = new Dictionary<string, string>(StringComparer.Ordinal);
        var rowFill = new Dictionary<string, string>(StringComparer.Ordinal);
        var rowFont = new Dictionary<string, string>(StringComparer.Ordinal);
        var height = new Dictionary<string, string>(StringComparer.Ordinal);
        var cellFill = new Dictionary<(string, string), string>();
        var cellFont = new Dictionary<(string, string), string>();
        var headStyle = new Dictionary<(string, string), string>();
        var colStyle = new Dictionary<(string, string), string>();
        var rowStyle = new Dictionary<(string, string), string>();
        var cellStyle = new Dictionary<(string, string, string), string>();

        foreach (LayoutEntry e in entriesForSheet)
        {
            switch (e.Kind)
            {
                case LayoutEntryKind.Zoom: zoom = e.Value; break;
                case LayoutEntryKind.Freeze: freezeRows = e.FreezeRows; freezeCols = e.FreezeCols; break;
                case LayoutEntryKind.HeadHeight: headHeight = e.Value; break;
                case LayoutEntryKind.Width: widths[e.Column!] = e.Value!; break;
                case LayoutEntryKind.HeadFill: headFill[e.Column!] = e.Value!; break;
                case LayoutEntryKind.HeadFont: headFont[e.Column!] = e.Value!; break;
                case LayoutEntryKind.ColFill: colFill[e.Column!] = e.Value!; break;
                case LayoutEntryKind.ColFont: colFont[e.Column!] = e.Value!; break;
                case LayoutEntryKind.RowFill: rowFill[e.RowKey!] = e.Value!; break;
                case LayoutEntryKind.RowFont: rowFont[e.RowKey!] = e.Value!; break;
                case LayoutEntryKind.Height: height[e.RowKey!] = e.Value!; break;
                case LayoutEntryKind.CellFill: cellFill[(e.RowKey!, e.Column!)] = e.Value!; break;
                case LayoutEntryKind.CellFont: cellFont[(e.RowKey!, e.Column!)] = e.Value!; break;
                case LayoutEntryKind.HeadStyle: headStyle[(e.Column!, e.Attribute!)] = e.Value!; break;
                case LayoutEntryKind.ColStyle: colStyle[(e.Column!, e.Attribute!)] = e.Value!; break;
                case LayoutEntryKind.RowStyle: rowStyle[(e.RowKey!, e.Attribute!)] = e.Value!; break;
                case LayoutEntryKind.CellStyle: cellStyle[(e.RowKey!, e.Column!, e.Attribute!)] = e.Value!; break;
            }
        }

        return new LayoutSheetView
        {
            Zoom = zoom,
            FreezeRows = freezeRows,
            FreezeCols = freezeCols,
            HeadHeight = headHeight,
            Widths = widths,
            HeadFill = headFill,
            HeadFont = headFont,
            ColFill = colFill,
            ColFont = colFont,
            RowFill = rowFill,
            RowFont = rowFont,
            Height = height,
            CellFill = cellFill,
            CellFont = cellFont,
            HeadStyle = headStyle,
            ColStyle = colStyle,
            RowStyle = rowStyle,
            CellStyle = cellStyle,
        };
    }
}

/// <summary>layout-format.md C7: an entry whose column/row key no longer exists on its sheet (the
/// column was removed from the front matter, or the row was deleted) is dropped rather than
/// carried forward -- reported by count, never silently. Also used for a whole sheet: A9's "格子節
/// は対象外" means every entry naming a grid section (or any other sheet the current document does
/// not have at all) is unconditionally stale.</summary>
internal static class LayoutStaleness
{
    public static (IReadOnlyList<LayoutEntry> Valid, int StaleCount) Filter(
        IReadOnlyList<LayoutEntry> entries, IReadOnlySet<string> validSheets, Func<string, IReadOnlySet<string>> columnNamesForSheet, Func<string, IReadOnlySet<string>> rowKeysForSheet)
    {
        var valid = new List<LayoutEntry>(entries.Count);
        int stale = 0;
        foreach (LayoutEntry e in entries)
        {
            if (!validSheets.Contains(e.Sheet))
            {
                stale++;
                continue;
            }
            bool columnOk = e.Column is null || columnNamesForSheet(e.Sheet).Contains(e.Column);
            bool rowOk = e.RowKey is null || rowKeysForSheet(e.Sheet).Contains(e.RowKey);
            if (columnOk && rowOk)
            {
                valid.Add(e);
            }
            else
            {
                stale++;
            }
        }
        return (valid, stale);
    }
}
