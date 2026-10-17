using ClosedXML.Excel;
using Tsheet.Core;

namespace Tsheet.Xlsx;

/// <summary>docs/design.md D35 C1: applies a parsed <c>.c7layout</c> file to the workbook
/// <see cref="XlsxGenerator"/> is building -- zoom, freeze, head row height, per-column width
/// (only for a column with an entry; every other column keeps whatever <c>AdjustToContents</c>
/// already gave it), and the B1/B2 fill/font color layers. Xlsx-agnostic staleness filtering and
/// entry indexing live in <c>Tsheet.Core</c> (<see cref="LayoutSheetView"/>/<see
/// cref="LayoutStaleness"/>); this type is the one place that actually touches
/// <see cref="IXLWorksheet"/>.</summary>
internal static class XlsxLayoutWriter
{
    /// <summary>Parses <paramref name="layoutBytes"/> (if any) and splits its entries into a
    /// per-sheet <see cref="LayoutSheetView"/> plus a report of what could not be applied --
    /// called once per generation, before the per-sheet loop, since every sheet's staleness check
    /// needs the whole document's sheets/rows up front.</summary>
    public static (IReadOnlyDictionary<string, LayoutSheetView> BySheet, LayoutApplyReport Report, string? BookFont, string? BookSize) Prepare(
        TsheetReadResult document, byte[]? layoutBytes)
    {
        if (layoutBytes is null)
        {
            return (new Dictionary<string, LayoutSheetView>(StringComparer.Ordinal), LayoutApplyReport.None, null, null);
        }

        LayoutParseResult parsed = LayoutFile.Parse(layoutBytes);
        var validSheets = new HashSet<string>(document.Sheets.Select(s => s.Name), StringComparer.Ordinal);
        var columnCache = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var rowKeyCache = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);

        IReadOnlySet<string> ColumnsFor(string sheetName)
        {
            if (!columnCache.TryGetValue(sheetName, out IReadOnlySet<string>? set))
            {
                TsheetSheet sheet = document.Sheets.First(s => s.Name == sheetName);
                set = new HashSet<string>(sheet.Columns.Select(c => c.Name), StringComparer.Ordinal);
                columnCache[sheetName] = set;
            }
            return set;
        }

        IReadOnlySet<string> RowKeysFor(string sheetName)
        {
            if (!rowKeyCache.TryGetValue(sheetName, out IReadOnlySet<string>? set))
            {
                TsheetSheet sheet = document.Sheets.First(s => s.Name == sheetName);
                set = sheet.Key.Count == 0
                    ? new HashSet<string>()
                    : new HashSet<string>(sheet.Rows.Select(r => RowKeying.Display(sheet.Key, r)), StringComparer.Ordinal);
                rowKeyCache[sheetName] = set;
            }
            return set;
        }

        (IReadOnlyList<LayoutEntry> valid, int stale) = LayoutStaleness.Filter(parsed.Entries, validSheets, ColumnsFor, RowKeysFor);

        var bySheet = valid
            .GroupBy(e => e.Sheet, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => LayoutSheetView.Build(g), StringComparer.Ordinal);

        var unreadable = parsed.Errors.Select(e => $"{e.Line}: {e.Message}").ToList();
        return (bySheet, new LayoutApplyReport(unreadable, stale), parsed.BookFont, parsed.BookSize);
    }

    /// <summary>Applies <paramref name="layout"/> to <paramref name="ws"/> (already carrying its
    /// header row and body from <see cref="XlsxGenerator.WriteTableSheet"/>, decorations already
    /// applied -- in particular, <c>AdjustToContents</c> already ran, so every column not named by
    /// a <c>width</c> entry already holds its auto-fit width). Every auto-fit column's resulting
    /// width is appended to <paramref name="autoWidthsOut"/> for <see
    /// cref="XlsxLayoutAutoWidths.Embed"/> to store (D35 C2).</summary>
    public static void Apply(IXLWorksheet ws, TsheetSheet sheet, LayoutSheetView layout, List<(string Sheet, string Column, string Width)> autoWidthsOut)
    {
        if (layout.Zoom is { } zoomText && LayoutNumber.TryParse(zoomText, out double zoom))
        {
            ws.SheetView.ZoomScale = (int)Math.Round(zoom, MidpointRounding.AwayFromZero);
        }

        if (layout.FreezeRows is { } freezeRows && layout.FreezeCols is { } freezeCols)
        {
            ws.SheetView.Freeze(freezeRows, freezeCols);
        }
        // else: XlsxGenerator.ApplyTableSheetDecorations already froze just the header row (D15),
        // which stays the default absent an explicit freeze entry.

        if (layout.HeadHeight is { } headHeightText && LayoutNumber.TryParse(headHeightText, out double headHeight))
        {
            ws.Row(1).Height = headHeight;
        }

        for (int c = 0; c < sheet.Columns.Count; c++)
        {
            string columnName = sheet.Columns[c].Name;
            IXLColumn column = ws.Column(c + 1);
            if (layout.Widths.TryGetValue(columnName, out string? widthText) && LayoutNumber.TryParse(widthText, out double width))
            {
                column.Width = width;
            }
            else
            {
                autoWidthsOut.Add((sheet.Name, columnName, LayoutNumber.Format(column.Width)));
            }

            IXLCell headCell = ws.Cell(1, c + 1);
            if (layout.HeadFill.TryGetValue(columnName, out string? headFill))
            {
                ApplyFill(headCell, headFill);
            }
            if (layout.HeadFont.TryGetValue(columnName, out string? headFont))
            {
                ApplyFont(headCell, headFont);
            }
            foreach (string attribute in LayoutStyleAttribute.All)
            {
                if (layout.HeadStyle.TryGetValue((columnName, attribute), out string? headStyleValue))
                {
                    XlsxLayoutStyleAttributes.Apply(headCell, attribute, headStyleValue);
                }
            }
        }

        if (sheet.Rows.Count == 0 || sheet.Key.Count == 0)
        {
            return;
        }

        for (int r = 0; r < sheet.Rows.Count; r++)
        {
            int sheetRow = r + 2;
            string rowKey = RowKeying.Display(sheet.Key, sheet.Rows[r]);

            if (layout.Height.TryGetValue(rowKey, out string? heightText) && LayoutNumber.TryParse(heightText, out double height))
            {
                ws.Row(sheetRow).Height = height;
            }

            // B1 priority (cell > col > row): apply row color first (broadest), then column color
            // (overrides row for cells in that column), then cell overrides last (win over both,
            // including an explicit "none").
            if (layout.RowFill.TryGetValue(rowKey, out string? rowFill))
            {
                for (int c = 0; c < sheet.Columns.Count; c++)
                {
                    ApplyFill(ws.Cell(sheetRow, c + 1), rowFill);
                }
            }
            if (layout.RowFont.TryGetValue(rowKey, out string? rowFont))
            {
                for (int c = 0; c < sheet.Columns.Count; c++)
                {
                    ApplyFont(ws.Cell(sheetRow, c + 1), rowFont);
                }
            }
            foreach (string attribute in LayoutStyleAttribute.All)
            {
                if (layout.RowStyle.TryGetValue((rowKey, attribute), out string? rowStyleValue))
                {
                    for (int c = 0; c < sheet.Columns.Count; c++)
                    {
                        XlsxLayoutStyleAttributes.Apply(ws.Cell(sheetRow, c + 1), attribute, rowStyleValue);
                    }
                }
            }

            for (int c = 0; c < sheet.Columns.Count; c++)
            {
                string columnName = sheet.Columns[c].Name;
                if (layout.ColFill.TryGetValue(columnName, out string? colFill))
                {
                    ApplyFill(ws.Cell(sheetRow, c + 1), colFill);
                }
                if (layout.ColFont.TryGetValue(columnName, out string? colFont))
                {
                    ApplyFont(ws.Cell(sheetRow, c + 1), colFont);
                }
                foreach (string attribute in LayoutStyleAttribute.All)
                {
                    if (layout.ColStyle.TryGetValue((columnName, attribute), out string? colStyleValue))
                    {
                        XlsxLayoutStyleAttributes.Apply(ws.Cell(sheetRow, c + 1), attribute, colStyleValue);
                    }
                }
            }

            for (int c = 0; c < sheet.Columns.Count; c++)
            {
                string columnName = sheet.Columns[c].Name;
                if (layout.CellFill.TryGetValue((rowKey, columnName), out string? cellFill))
                {
                    ApplyFill(ws.Cell(sheetRow, c + 1), cellFill);
                }
                if (layout.CellFont.TryGetValue((rowKey, columnName), out string? cellFont))
                {
                    ApplyFont(ws.Cell(sheetRow, c + 1), cellFont);
                }
                foreach (string attribute in LayoutStyleAttribute.All)
                {
                    if (layout.CellStyle.TryGetValue((rowKey, columnName, attribute), out string? cellStyleValue))
                    {
                        XlsxLayoutStyleAttributes.Apply(ws.Cell(sheetRow, c + 1), attribute, cellStyleValue);
                    }
                }
            }
        }
    }

    /// <summary>The automatic/default font color, used both as the "no override" baseline this
    /// module compares actual colors against and as what a <see cref="LayoutColor.None"/> font
    /// entry resets a cell back to (there is no real "no font color" in Excel, unlike fill).</summary>
    internal const string DefaultFontColor = "#000000";

    private static void ApplyFill(IXLCell cell, string color) =>
        cell.Style.Fill.BackgroundColor = color == LayoutColor.None ? XLColor.NoColor : XLColor.FromHtml(color);

    private static void ApplyFont(IXLCell cell, string color) =>
        cell.Style.Font.FontColor = XLColor.FromHtml(color == LayoutColor.None ? DefaultFontColor : color);
}
