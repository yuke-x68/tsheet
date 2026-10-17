namespace Tsheet.Core;

/// <summary>
/// docs/design.md D35 B: the deterministic 3-layer decomposition of one sheet's effective value
/// grid into column / row / cell-override layers, and its inverse. Originally written for fill/font
/// color alone; task036 (D36 B2) generalized it to any attribute whose values are plain strings
/// with a single "not overridden here" sentinel (<paramref name="defaultValue"/>, defaulting to
/// <see cref="LayoutColor.None"/> so every color call site is unchanged) -- bold/italic/underline/
/// strike/size/fontname/border-* all reuse this same procedure rather than repeating it ten times
/// (B2's own instruction). Pure and xlsx-agnostic on purpose -- <c>Tsheet.Xlsx</c> is the only
/// caller that ever builds a real grid (from cell styles) or applies one (back onto cell styles);
/// this type only ever sees already-formatted text.
/// </summary>
internal static class LayoutColorGrid
{
    /// <summary>D35 B1/B2 (generalized by D36 B2): given every body cell's actual effective value
    /// (<paramref name="colorAt"/>, called once per (row, column) in <paramref
    /// name="rowKeysInOrder"/> x <paramref name="columnsInOrder"/>; never <see langword="null"/>,
    /// <paramref name="defaultValue"/> for "not overridden here"), splits it into:
    /// 1. a column's value, when every row's cell in that column shares the same non-default value;
    /// 2. among the cells not already explained by (1), a row's value, when every one of those
    ///    remaining cells in that row shares the same non-default value;
    /// 3. every remaining cell whose actual value still disagrees with what (1)/(2) alone would
    ///    produce -- including an explicit override back to <paramref name="defaultValue"/> itself
    ///    (A5, e.g. an explicit "none" fill overriding a column/row fill).
    /// D35 B3: <see cref="Recompose"/> applied to this method's own output always reconstructs
    /// <paramref name="colorAt"/> exactly, for *any* grid (not just ones that happen to already be
    /// layered) -- (3) is defined as "wherever the two disagree", so nothing can ever fall through.</summary>
    public static (IReadOnlyDictionary<string, string> ColColors,
                   IReadOnlyDictionary<string, string> RowColors,
                   IReadOnlyList<(string RowKey, string Column, string Color)> CellOverrides)
        Decompose(IReadOnlyList<string> rowKeysInOrder, IReadOnlyList<string> columnsInOrder, Func<string, string, string> colorAt, string defaultValue = LayoutColor.None)
    {
        var colColors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string col in columnsInOrder)
        {
            if (rowKeysInOrder.Count == 0)
            {
                continue;
            }
            string? common = null;
            bool uniform = true;
            foreach (string rowKey in rowKeysInOrder)
            {
                string color = colorAt(rowKey, col);
                if (color == defaultValue || (common is not null && common != color))
                {
                    uniform = false;
                    break;
                }
                common = color;
            }
            if (uniform && common is not null)
            {
                colColors[col] = common;
            }
        }

        List<string> remainingColumns = columnsInOrder.Where(c => !colColors.ContainsKey(c)).ToList();
        var rowColors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string rowKey in rowKeysInOrder)
        {
            if (remainingColumns.Count == 0)
            {
                continue;
            }
            string? common = null;
            bool uniform = true;
            foreach (string col in remainingColumns)
            {
                string color = colorAt(rowKey, col);
                if (color == defaultValue || (common is not null && common != color))
                {
                    uniform = false;
                    break;
                }
                common = color;
            }
            if (uniform && common is not null)
            {
                rowColors[rowKey] = common;
            }
        }

        var cellOverrides = new List<(string, string, string)>();
        foreach (string rowKey in rowKeysInOrder)
        {
            foreach (string col in columnsInOrder)
            {
                string actual = colorAt(rowKey, col);
                string effective = EffectiveColor(colColors, rowColors, rowKey, col, defaultValue);
                if (actual != effective)
                {
                    cellOverrides.Add((rowKey, col, actual));
                }
            }
        }

        return (colColors, rowColors, cellOverrides);
    }

    /// <summary>D35 B1's priority (cell &gt; column &gt; row), as a single lookup -- used both by
    /// <see cref="Decompose"/> (to know what a cell would be *without* an override) and by
    /// <see cref="Recompose"/> (to rebuild the whole grid).</summary>
    public static string EffectiveColor(
        IReadOnlyDictionary<string, string> colColors, IReadOnlyDictionary<string, string> rowColors, string rowKey, string column, string defaultValue = LayoutColor.None) =>
        colColors.TryGetValue(column, out string? cc) ? cc
        : rowColors.TryGetValue(rowKey, out string? rc) ? rc
        : defaultValue;

    public static string Recompose(
        IReadOnlyDictionary<string, string> colColors, IReadOnlyDictionary<string, string> rowColors,
        IReadOnlyDictionary<(string RowKey, string Column), string> cellOverrides, string rowKey, string column, string defaultValue = LayoutColor.None) =>
        cellOverrides.TryGetValue((rowKey, column), out string? overridden) ? overridden : EffectiveColor(colColors, rowColors, rowKey, column, defaultValue);
}
