namespace Tsheet.Core;

/// <summary>The row kinds <c>docs/layout-format.md</c> §A4 defines, in the file's canonical order
/// (A6: a sheet's entries are grouped and ordered by this enum's declaration order, never by write
/// order). task036 (D36) appends the four attribute-row kinds after the original thirteen -- A4's
/// "既存の種類の後に" -- so an old <c>.c7layout</c> with none of these still writes back byte-
/// identical (the new kinds simply never appear).</summary>
internal enum LayoutEntryKind
{
    Zoom,
    Freeze,
    HeadHeight,
    Width,
    HeadFill,
    HeadFont,
    ColFill,
    ColFont,
    RowFill,
    RowFont,
    Height,
    CellFill,
    CellFont,

    /// <summary>task036 A2/A4: one row per (column, attribute) on the header row -- flat, like
    /// <see cref="HeadFill"/>/<see cref="HeadFont"/>, since a header has only one row to begin
    /// with (no col/row/cell layering needed there).</summary>
    HeadStyle,

    /// <summary>task036 B1: the outermost of the body's 3 layers for a style attribute (bold,
    /// italic, underline, strike, size, fontname, or a border side) -- same priority as
    /// <see cref="ColFill"/> (cell &gt; column &gt; row).</summary>
    ColStyle,

    /// <summary>task036 B1: the middle body layer, same priority as <see cref="RowFill"/>.</summary>
    RowStyle,

    /// <summary>task036 B1: the innermost body layer (wins over both), same priority as
    /// <see cref="CellFill"/>.</summary>
    CellStyle,
}

/// <summary>
/// One row of a <c>.c7layout</c> file (task035, docs/design.md D35; format spec in
/// <c>docs/layout-format.md</c>). A single flexible shape rather than one type per
/// <see cref="LayoutEntryKind"/>: every kind is (sheet, an optional column, an optional row key,
/// a value), except <see cref="LayoutEntryKind.Freeze"/>, whose two integers do not fit that
/// (value, unit) shape at all and get their own fields instead. Line numbers are only present for
/// an entry actually read from a file on disk (layout-format.md C11's "ファイル:行番号"); an entry
/// built in memory (generation, reconciliation) has no line to report.
/// </summary>
internal sealed class LayoutEntry
{
    public LayoutEntryKind Kind { get; }
    public string Sheet { get; }

    /// <summary>Column name, for every kind except <see cref="LayoutEntryKind.Zoom"/>,
    /// <see cref="LayoutEntryKind.Freeze"/>, <see cref="LayoutEntryKind.HeadHeight"/>,
    /// <see cref="LayoutEntryKind.RowFill"/>, <see cref="LayoutEntryKind.RowFont"/>, and
    /// <see cref="LayoutEntryKind.Height"/> (none of which name a single column).</summary>
    public string? Column { get; }

    /// <summary>Row key in the same textual form C7 §10.1's own row reconciliation already uses
    /// (<see cref="RowKeying.Display"/>, layout-format.md A7) -- present only for
    /// <see cref="LayoutEntryKind.RowFill"/>, <see cref="LayoutEntryKind.RowFont"/>,
    /// <see cref="LayoutEntryKind.Height"/>, <see cref="LayoutEntryKind.CellFill"/>, and
    /// <see cref="LayoutEntryKind.CellFont"/>.</summary>
    public string? RowKey { get; }

    /// <summary>The entry's payload: a percent (Zoom), a point size (HeadHeight, Height), a
    /// character width (Width), a color (the Fill/Font kinds) -- everything except Freeze, which
    /// has no single value (see <see cref="FreezeRows"/>/<see cref="FreezeCols"/>).</summary>
    public string? Value { get; }

    /// <summary>Freeze's two counts (layout-format.md A4: "生成 xlsx の行・列の数え方で") -- how
    /// many leading rows/columns are frozen, i.e. exactly <c>IXLSheetView.SplitRow</c>/
    /// <c>SplitColumn</c>. Set only for <see cref="LayoutEntryKind.Freeze"/>.</summary>
    public int? FreezeRows { get; }
    public int? FreezeCols { get; }

    /// <summary>task036 A3: one of the ten style attribute names (<see cref="LayoutStyleAttribute"/>)
    /// -- present only for <see cref="LayoutEntryKind.HeadStyle"/>, <see cref="LayoutEntryKind.ColStyle"/>,
    /// <see cref="LayoutEntryKind.RowStyle"/>, and <see cref="LayoutEntryKind.CellStyle"/>, where
    /// <see cref="Value"/> alone is not enough to say *which* attribute it is.</summary>
    public string? Attribute { get; }

    /// <summary>1-based source line, when this entry was read from a file on disk; null for an
    /// entry built in memory (generation defaults, reconciliation results not yet written).</summary>
    public int? Line { get; }

    private LayoutEntry(LayoutEntryKind kind, string sheet, string? column, string? rowKey, string? value, int? freezeRows, int? freezeCols, string? attribute, int? line)
    {
        Kind = kind;
        Sheet = sheet;
        Column = column;
        RowKey = rowKey;
        Value = value;
        FreezeRows = freezeRows;
        FreezeCols = freezeCols;
        Attribute = attribute;
        Line = line;
    }

    public static LayoutEntry ForZoom(string sheet, string percent, int? line = null) =>
        new(LayoutEntryKind.Zoom, sheet, null, null, percent, null, null, null, line);

    public static LayoutEntry ForFreeze(string sheet, int rows, int cols, int? line = null) =>
        new(LayoutEntryKind.Freeze, sheet, null, null, null, rows, cols, null, line);

    public static LayoutEntry ForHeadHeight(string sheet, string pt, int? line = null) =>
        new(LayoutEntryKind.HeadHeight, sheet, null, null, pt, null, null, null, line);

    public static LayoutEntry ForWidth(string sheet, string column, string charWidth, int? line = null) =>
        new(LayoutEntryKind.Width, sheet, column, null, charWidth, null, null, null, line);

    public static LayoutEntry ForColumnColor(LayoutEntryKind kind, string sheet, string column, string color, int? line = null)
    {
        if (kind is not (LayoutEntryKind.HeadFill or LayoutEntryKind.HeadFont or LayoutEntryKind.ColFill or LayoutEntryKind.ColFont))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "expected a head*/col* color kind.");
        }
        return new LayoutEntry(kind, sheet, column, null, color, null, null, null, line);
    }

    public static LayoutEntry ForRowColor(LayoutEntryKind kind, string sheet, string rowKey, string color, int? line = null)
    {
        if (kind is not (LayoutEntryKind.RowFill or LayoutEntryKind.RowFont))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "expected a row* color kind.");
        }
        return new LayoutEntry(kind, sheet, null, rowKey, color, null, null, null, line);
    }

    public static LayoutEntry ForHeight(string sheet, string rowKey, string pt, int? line = null) =>
        new(LayoutEntryKind.Height, sheet, null, rowKey, pt, null, null, null, line);

    public static LayoutEntry ForCellColor(LayoutEntryKind kind, string sheet, string rowKey, string column, string color, int? line = null)
    {
        if (kind is not (LayoutEntryKind.CellFill or LayoutEntryKind.CellFont))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "expected a cell* color kind.");
        }
        return new LayoutEntry(kind, sheet, column, rowKey, color, null, null, null, line);
    }

    /// <summary>task036 A2: <paramref name="kind"/> is <see cref="LayoutEntryKind.HeadStyle"/>
    /// (flat, one row per header cell) or <see cref="LayoutEntryKind.ColStyle"/> (the outermost of
    /// the body's 3 layers) -- both name a single column, never a row key.</summary>
    public static LayoutEntry ForColumnStyle(LayoutEntryKind kind, string sheet, string column, string attribute, string value, int? line = null)
    {
        if (kind is not (LayoutEntryKind.HeadStyle or LayoutEntryKind.ColStyle))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "expected headstyle/colstyle.");
        }
        return new LayoutEntry(kind, sheet, column, null, value, null, null, attribute, line);
    }

    public static LayoutEntry ForRowStyle(string sheet, string rowKey, string attribute, string value, int? line = null) =>
        new(LayoutEntryKind.RowStyle, sheet, null, rowKey, value, null, null, attribute, line);

    public static LayoutEntry ForCellStyle(string sheet, string rowKey, string column, string attribute, string value, int? line = null) =>
        new(LayoutEntryKind.CellStyle, sheet, column, rowKey, value, null, null, attribute, line);

    /// <summary>Rebuilds this entry with a source line attached -- used only by the parser
    /// (<see cref="LayoutFile.Parse"/>), which builds an entry's value first and then knows its
    /// line number from the loop it is inside.</summary>
    internal LayoutEntry WithLine(int line) =>
        new(Kind, Sheet, Column, RowKey, Value, FreezeRows, FreezeCols, Attribute, line);
}
