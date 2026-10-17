using System.Xml.Linq;
using ClosedXML.Excel;
using Tsheet.Core;

namespace Tsheet.Xlsx;

/// <summary>docs/design.md D35 C9: builds one table sheet's layout entries directly from the
/// source workbook it is being imported from -- unlike <see cref="XlsxLayoutReconciler"/>, there
/// is no "what tsheet itself already applied" baseline to diff against here, so every
/// customWidth/customHeight/color/freeze/zoom actually present is carried over as-is (no
/// tolerance, no "unchanged from default" suppression).</summary>
internal static class XlsxLayoutImportBuilder
{
    public static IReadOnlyList<LayoutEntry> BuildForSheet(
        XLWorkbook workbook, IXLWorksheet ws, XDocument sheetXml, string sheetName,
        int headerRow, int firstCol, IReadOnlyList<string> columnNames,
        int dataFirstRow, int dataLastRow, IReadOnlyList<string> rowKeyDisplays,
        string bookFontDefault, string bookSizeDefault,
        out int unresolvedColorCount)
    {
        var entries = new List<LayoutEntry>();
        unresolvedColorCount = 0;

        IReadOnlyDictionary<int, double> customWidths = XlsxLayoutRawXml.CustomColumnWidths(sheetXml);
        IReadOnlyDictionary<int, double> customHeights = XlsxLayoutRawXml.CustomRowHeights(sheetXml);

        double zoom = ws.SheetView.ZoomScale;
        if (zoom != 100)
        {
            entries.Add(LayoutEntry.ForZoom(sheetName, LayoutNumber.Format(zoom)));
        }

        int splitRow = ws.SheetView.SplitRow;
        int splitCol = ws.SheetView.SplitColumn;
        if (splitRow != 0 || splitCol != 0)
        {
            entries.Add(LayoutEntry.ForFreeze(sheetName, splitRow, splitCol));
        }

        if (customHeights.TryGetValue(headerRow, out double headHeight))
        {
            entries.Add(LayoutEntry.ForHeadHeight(sheetName, LayoutNumber.Format(headHeight)));
        }

        IReadOnlyList<XlsxLayoutStyleAttributes.Spec> styleSpecs = XlsxLayoutStyleAttributes.BuildSpecs(bookFontDefault, bookSizeDefault);

        for (int c = 0; c < columnNames.Count; c++)
        {
            int sheetCol = firstCol + c;
            // ★(利用者側の報告「列幅が約 0.71 文字広くなる」2026-09-23): 「明示されていたか」は
            // 生 XML で決めるが、★ 値は ClosedXML の読んだ幅を使う。生 XML の width は余白込みの値で、
            // ClosedXML は生成の時にその余白(0.710625)を足して書く ∴ 生の値を記録すると import の度に
            // 0.71 広がっていた。生成(XlsxLayoutWriter)も読み戻し(XlsxLayoutReconciler)も ClosedXML の
            // Column.Width で数えている ∴ import も同じ物差しに揃える。
            if (customWidths.ContainsKey(sheetCol))
            {
                entries.Add(LayoutEntry.ForWidth(sheetName, columnNames[c], LayoutNumber.Format(ws.Column(sheetCol).Width)));
            }

            IXLCell headCell = ws.Cell(headerRow, sheetCol);
            if (ResolveFillOrNone(workbook, headCell, ref unresolvedColorCount) is { } headFill && headFill != LayoutColor.None)
            {
                entries.Add(LayoutEntry.ForColumnColor(LayoutEntryKind.HeadFill, sheetName, columnNames[c], headFill));
            }
            if (ResolveFontOrDefault(workbook, headCell, ref unresolvedColorCount) is { } headFont && headFont != LayoutColor.None)
            {
                entries.Add(LayoutEntry.ForColumnColor(LayoutEntryKind.HeadFont, sheetName, columnNames[c], headFont));
            }

            // task036 A5: flat, like head fill/font above (a header has one row, no layering).
            foreach (XlsxLayoutStyleAttributes.Spec spec in styleSpecs)
            {
                string? actual = spec.Read(workbook, headCell, ref unresolvedColorCount);
                if (actual is not null && actual != spec.HeaderDefault)
                {
                    entries.Add(LayoutEntry.ForColumnStyle(LayoutEntryKind.HeadStyle, sheetName, columnNames[c], spec.Attribute, actual));
                }
            }
        }

        for (int r = dataFirstRow; r <= dataLastRow; r++)
        {
            string rowKey = rowKeyDisplays[r - dataFirstRow];
            if (customHeights.TryGetValue(r, out double height))
            {
                entries.Add(LayoutEntry.ForHeight(sheetName, rowKey, LayoutNumber.Format(height)));
            }
        }

        var fillGrid = new Dictionary<(string RowKey, string Column), string>();
        var fontGrid = new Dictionary<(string RowKey, string Column), string>();
        var rowKeysOrdered = new List<string>(dataLastRow - dataFirstRow + 1);
        for (int r = dataFirstRow; r <= dataLastRow; r++)
        {
            string rowKey = rowKeyDisplays[r - dataFirstRow];
            rowKeysOrdered.Add(rowKey);
            for (int c = 0; c < columnNames.Count; c++)
            {
                IXLCell cell = ws.Cell(r, firstCol + c);
                fillGrid[(rowKey, columnNames[c])] = ResolveFillOrNone(workbook, cell, ref unresolvedColorCount) ?? LayoutColor.None;
                fontGrid[(rowKey, columnNames[c])] = ResolveFontOrDefault(workbook, cell, ref unresolvedColorCount) ?? LayoutColor.None;
            }
        }

        AddDecomposed(entries, sheetName, LayoutEntryKind.ColFill, LayoutEntryKind.RowFill, LayoutEntryKind.CellFill,
            rowKeysOrdered, columnNames, (r, c) => fillGrid[(r, c)]);
        AddDecomposed(entries, sheetName, LayoutEntryKind.ColFont, LayoutEntryKind.RowFont, LayoutEntryKind.CellFont,
            rowKeysOrdered, columnNames, (r, c) => fontGrid[(r, c)]);

        foreach (XlsxLayoutStyleAttributes.Spec spec in styleSpecs)
        {
            var styleGrid = new Dictionary<(string RowKey, string Column), string>();
            for (int r = dataFirstRow; r <= dataLastRow; r++)
            {
                string rowKey = rowKeyDisplays[r - dataFirstRow];
                for (int c = 0; c < columnNames.Count; c++)
                {
                    IXLCell cell = ws.Cell(r, firstCol + c);
                    styleGrid[(rowKey, columnNames[c])] = spec.Read(workbook, cell, ref unresolvedColorCount) ?? spec.BodyDefault;
                }
            }
            AddDecomposedStyle(entries, sheetName, spec.Attribute, rowKeysOrdered, columnNames, (r, c) => styleGrid[(r, c)], spec.BodyDefault);
        }

        return entries;
    }

    private static void AddDecomposedStyle(
        List<LayoutEntry> entries, string sheetName, string attribute,
        IReadOnlyList<string> rowKeysOrdered, IReadOnlyList<string> columnNames, Func<string, string, string> valueAt, string defaultValue)
    {
        if (rowKeysOrdered.Count == 0)
        {
            return;
        }
        var (colValues, rowValues, cellOverrides) = LayoutColorGrid.Decompose(rowKeysOrdered, columnNames, valueAt, defaultValue);
        foreach ((string column, string value) in colValues)
        {
            entries.Add(LayoutEntry.ForColumnStyle(LayoutEntryKind.ColStyle, sheetName, column, attribute, value));
        }
        foreach ((string rowKey, string value) in rowValues)
        {
            entries.Add(LayoutEntry.ForRowStyle(sheetName, rowKey, attribute, value));
        }
        foreach ((string rowKey, string column, string value) in cellOverrides)
        {
            entries.Add(LayoutEntry.ForCellStyle(sheetName, rowKey, column, attribute, value));
        }
    }

    private static void AddDecomposed(
        List<LayoutEntry> entries, string sheetName, LayoutEntryKind colKind, LayoutEntryKind rowKind, LayoutEntryKind cellKind,
        IReadOnlyList<string> rowKeysOrdered, IReadOnlyList<string> columnNames, Func<string, string, string> colorAt)
    {
        if (rowKeysOrdered.Count == 0)
        {
            return;
        }
        var (colColors, rowColors, cellOverrides) = LayoutColorGrid.Decompose(rowKeysOrdered, columnNames, colorAt);
        foreach ((string column, string color) in colColors)
        {
            entries.Add(LayoutEntry.ForColumnColor(colKind, sheetName, column, color));
        }
        foreach ((string rowKey, string color) in rowColors)
        {
            entries.Add(LayoutEntry.ForRowColor(rowKind, sheetName, rowKey, color));
        }
        foreach ((string rowKey, string column, string color) in cellOverrides)
        {
            entries.Add(LayoutEntry.ForCellColor(cellKind, sheetName, rowKey, column, color));
        }
    }

    private static string? ResolveFillOrNone(XLWorkbook workbook, IXLCell cell, ref int unresolvedCounter)
    {
        if (cell.Style.Fill.PatternType != XLFillPatternValues.Solid)
        {
            return LayoutColor.None;
        }
        string? resolved = XlsxLayoutColors.Resolve(workbook, cell.Style.Fill.BackgroundColor);
        if (resolved is null)
        {
            unresolvedCounter++;
        }
        return resolved;
    }

    /// <summary>Folds the resolved color's default value (<see
    /// cref="XlsxLayoutWriter.DefaultFontColor"/>, automatic black) to <see cref="LayoutColor.None"/>
    /// so a font grid uses the same "no override" sentinel <see cref="LayoutColorGrid"/> already
    /// treats fill grids as using -- an entirely unstyled sheet must decompose to zero font
    /// entries, not one colfont entry per column reading "#000000".</summary>
    private static string? ResolveFontOrDefault(XLWorkbook workbook, IXLCell cell, ref int unresolvedCounter)
    {
        string? resolved = XlsxLayoutColors.Resolve(workbook, cell.Style.Font.FontColor);
        if (resolved is null)
        {
            unresolvedCounter++;
            return null;
        }
        return resolved == XlsxLayoutWriter.DefaultFontColor ? LayoutColor.None : resolved;
    }
}
