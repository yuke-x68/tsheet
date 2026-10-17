using ClosedXML.Excel;
using Tsheet.Core;

namespace Tsheet.Xlsx;

/// <summary>
/// docs/design.md D35 C3-C8: after a successful <c>absorb</c>/`open`-save (C3: this is only ever
/// called once the data read-back itself has already succeeded), compares the current
/// <c>.c7layout</c> file against what the just-absorbed xlsx actually contains, and produces the
/// layout file's new canonical bytes -- byte-identical to the input when nothing about the layout
/// itself changed (C6).
/// </summary>
internal static class XlsxLayoutReconciler
{
    /// <summary>D35 C4: width/height tolerances -- a difference at or below these is "the same
    /// value, re-rendered by an editor", never a real change.</summary>
    private const double WidthTolerance = 0.5;
    private const double HeightTolerance = 0.75;

    private const double DefaultZoom = 100;
    private const double DefaultRowHeight = 15;
    private const int DefaultFreezeRows = 1;
    private const int DefaultFreezeCols = 0;

    public static LayoutReconcileResult Reconcile(TsheetReadResult reconciledDocument, byte[] xlsxBytes, byte[]? currentLayoutBytes)
    {
        LayoutParseResult parsed = currentLayoutBytes is null ? LayoutParseResult.Empty : LayoutFile.Parse(currentLayoutBytes);

        // task036 (D36 B3 judgment call, handoff/036-from-design.md): bookfont/booksize are carried
        // forward unchanged by reconciliation, never re-derived from the edited xlsx -- there is no
        // reliable object-model signal for "the workbook's new default font" after a save (the same
        // ClosedXML limitation XlsxLayoutRawXml.BookDefaultFont's own doc comment measures), so a
        // person editing every cell's font instead surfaces through the ordinary col/row/cell style
        // layers below, just less compactly than a single bookfont/booksize line would.
        string? bookFont = parsed.BookFont;
        string? bookSize = parsed.BookSize;
        string bookFontDefault = bookFont ?? XlsxLayoutStyleAttributes.DefaultBookFontName;
        string bookSizeDefault = bookSize is not null && LayoutNumber.TryParse(bookSize, out double bs) ? LayoutNumber.Format(bs) : XlsxLayoutStyleAttributes.DefaultBookFontSizeText;

        var validSheets = new HashSet<string>(reconciledDocument.Sheets.Select(s => s.Name), StringComparer.Ordinal);
        var rowKeysBySheet = reconciledDocument.Sheets.ToDictionary(
            s => s.Name,
            s => (IReadOnlySet<string>)(s.Key.Count == 0
                ? new HashSet<string>()
                : new HashSet<string>(s.Rows.Select(r => RowKeying.Display(s.Key, r)), StringComparer.Ordinal)),
            StringComparer.Ordinal);
        var columnsBySheet = reconciledDocument.Sheets.ToDictionary(
            s => s.Name, s => (IReadOnlySet<string>)new HashSet<string>(s.Columns.Select(c => c.Name), StringComparer.Ordinal), StringComparer.Ordinal);

        (IReadOnlyList<LayoutEntry> validCurrentEntries, int staleCount) = LayoutStaleness.Filter(
            parsed.Entries, validSheets, s => columnsBySheet[s], s => rowKeysBySheet[s]);

        Dictionary<string, LayoutSheetView> currentBySheet = validCurrentEntries
            .GroupBy(e => e.Sheet, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => LayoutSheetView.Build(g), StringComparer.Ordinal);

        using var workbook = new XLWorkbook(new MemoryStream(xlsxBytes));
        IReadOnlyDictionary<(string Sheet, string Column), string> autoWidthBaseline = XlsxLayoutAutoWidths.TryRead(workbook);

        // ★ 上の B3 の判断を改めた —— エディタが「標準」の書体を替えたら、それも拾う
        // (理由は XlsxLayoutNormalFont の説明。列幅の数値は「標準」の書体と組で意味を持つ)。
        bool normalFontChanged = false;
        if (XlsxLayoutNormalFont.Changed(workbook, xlsxBytes) is { } newNormal)
        {
            bookFont = newNormal.BookFont;
            bookSize = newNormal.BookSize;
            (bookFontDefault, bookSizeDefault) = XlsxLayoutNormalFont.Effective(bookFont, bookSize);
            normalFontChanged = true;
        }

        var newEntries = new List<LayoutEntry>();
        foreach (TsheetSheet sheet in reconciledDocument.Sheets)
        {
            LayoutSheetView current = currentBySheet.TryGetValue(sheet.Name, out LayoutSheetView? v) ? v : LayoutSheetView.Empty;
            if (!workbook.TryGetWorksheet(sheet.Name, out IXLWorksheet? ws))
            {
                // The sheet itself vanished from the xlsx entirely (should already have failed the
                // data read-back before layout reconciliation is ever reached) -- nothing to
                // reconcile; whatever the sheet's own entries were, LayoutStaleness already
                // dropped them the moment the sheet stopped being in reconciledDocument too.
                continue;
            }
            newEntries.AddRange(ReconcileSheet(workbook, xlsxBytes, ws, sheet, current, autoWidthBaseline, bookFontDefault, bookSizeDefault));
        }

        (int totalChanges, IReadOnlyList<(string, int)> byCategory) = CountChanges(validCurrentEntries, newEntries, normalFontChanged);

        IReadOnlyList<string> sheetOrder = reconciledDocument.Sheets.Select(s => s.Name).ToList();
        byte[] newBytes = LayoutFile.WriteBytes(sheetOrder, newEntries, bookFont, bookSize);

        var unreadable = parsed.Errors.Select(e => $"{e.Line}: {e.Message}").ToList();
        return new LayoutReconcileResult(newBytes, totalChanges, byCategory, staleCount, unreadable);
    }

    private static IEnumerable<LayoutEntry> ReconcileSheet(
        XLWorkbook workbook, byte[] xlsxBytes, IXLWorksheet ws, TsheetSheet sheet, LayoutSheetView current,
        IReadOnlyDictionary<(string Sheet, string Column), string> autoWidthBaseline,
        string bookFontDefault, string bookSizeDefault)
    {
        var result = new List<LayoutEntry>();
        IReadOnlyList<XlsxLayoutStyleAttributes.Spec> styleSpecs = XlsxLayoutStyleAttributes.BuildSpecs(bookFontDefault, bookSizeDefault);

        double actualZoom = ws.SheetView.ZoomScale;
        LayoutEntry? zoom = ReconcileNumeric(current.Zoom is { } z0 ? LayoutEntry.ForZoom(sheet.Name, z0) : null,
            actualZoom, DefaultZoom, tolerance: 0, v => LayoutEntry.ForZoom(sheet.Name, v));
        if (zoom is not null) result.Add(zoom);

        LayoutEntry? freeze = ReconcileFreeze(sheet.Name, current.FreezeRows, current.FreezeCols, ws.SheetView.SplitRow, ws.SheetView.SplitColumn);
        if (freeze is not null) result.Add(freeze);

        // ★(LibreOffice の報告 2026-09-23): LibreOffice は高さを指定していない行にも、自分で決めた
        // 高さを ht="16.4" customHeight="false" の形で書く。それを拾うと、無編集でも行高が付いた。
        // ★ import(D35 C9)と同じく、customHeight の付いた行だけを「明示された高さ」として読む。
        IReadOnlyDictionary<int, double> customHeights = XlsxLayoutRawXml.CustomRowHeights(XlsxPackage.WorksheetXmlBySheetName(xlsxBytes, sheet.Name));
        double ExplicitHeight(int sheetRow) => customHeights.ContainsKey(sheetRow) ? ws.Row(sheetRow).Height : DefaultRowHeight;

        double actualHeadHeight = ExplicitHeight(1);
        LayoutEntry? headHeight = ReconcileNumeric(current.HeadHeight is { } hh0 ? LayoutEntry.ForHeadHeight(sheet.Name, hh0) : null,
            actualHeadHeight, DefaultRowHeight, HeightTolerance, v => LayoutEntry.ForHeadHeight(sheet.Name, v));
        if (headHeight is not null) result.Add(headHeight);

        // Column name -> its actual position in this xlsx's header row (C7 §10.1: a column can
        // move if a person reordered the header; every declared column must still be present,
        // already guaranteed by this point since the data read-back succeeded first, C3).
        var xlsxColIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        int lastCol = ws.RangeUsed()?.LastColumn().ColumnNumber() ?? sheet.Columns.Count;
        for (int c = 1; c <= lastCol; c++)
        {
            string name = ws.Cell(1, c).GetString();
            if (name.Length > 0)
            {
                xlsxColIndexByName[name] = c;
            }
        }

        int unresolvedColors = 0;

        foreach (TsheetColumn col in sheet.Columns)
        {
            if (!xlsxColIndexByName.TryGetValue(col.Name, out int xlsxCol))
            {
                continue;
            }
            IXLColumn column = ws.Column(xlsxCol);
            double baseline = autoWidthBaseline.TryGetValue((sheet.Name, col.Name), out string? baselineText) && LayoutNumber.TryParse(baselineText, out double b)
                ? b
                : double.NaN;
            LayoutEntry? existingWidth = current.Widths.TryGetValue(col.Name, out string? w0) ? LayoutEntry.ForWidth(sheet.Name, col.Name, w0) : null;
            if (existingWidth is null && double.IsNaN(baseline))
            {
                // Neither a declared entry nor a recorded auto-fit baseline exists for this column
                // (e.g. this xlsx predates D35, or the column was added to the layout file's
                // sheet since the xlsx this baseline came from) -- nothing to compare the actual
                // width against, so it is left alone rather than guessed at.
            }
            else
            {
                LayoutEntry? width = ReconcileNumeric(existingWidth, column.Width, double.IsNaN(baseline) ? column.Width : baseline,
                    WidthTolerance, v => LayoutEntry.ForWidth(sheet.Name, col.Name, v));
                if (width is not null) result.Add(width);
            }

            IXLCell headCell = ws.Cell(1, xlsxCol);
            string? actualHeadFill = ResolveFill(workbook, headCell, ref unresolvedColors);
            if (actualHeadFill is not null)
            {
                LayoutEntry? e = ReconcileColor(current.HeadFill.TryGetValue(col.Name, out string? hf0) ? hf0 : null,
                    actualHeadFill, LayoutColor.None, v => LayoutEntry.ForColumnColor(LayoutEntryKind.HeadFill, sheet.Name, col.Name, v));
                if (e is not null) result.Add(e);
            }
            string? actualHeadFont = ResolveFont(workbook, headCell, ref unresolvedColors);
            if (actualHeadFont is not null)
            {
                LayoutEntry? e = ReconcileColor(current.HeadFont.TryGetValue(col.Name, out string? hft0) ? hft0 : null,
                    actualHeadFont, LayoutColor.None, v => LayoutEntry.ForColumnColor(LayoutEntryKind.HeadFont, sheet.Name, col.Name, v));
                if (e is not null) result.Add(e);
            }

            // task036 A5: a header cell is flat, like head fill/font above -- no col/row/cell
            // layering, since the header is a single row.
            foreach (XlsxLayoutStyleAttributes.Spec spec in styleSpecs)
            {
                string? actual = spec.Read(workbook, headCell, ref unresolvedColors);
                if (actual is null)
                {
                    continue;
                }
                LayoutEntry? e = ReconcileColor(current.HeadStyle.TryGetValue((col.Name, spec.Attribute), out string? hs0) ? hs0 : null,
                    actual, spec.HeaderDefault, v => LayoutEntry.ForColumnStyle(LayoutEntryKind.HeadStyle, sheet.Name, col.Name, spec.Attribute, v));
                if (e is not null) result.Add(e);
            }
        }

        if (sheet.Rows.Count == 0 || sheet.Key.Count == 0)
        {
            return result;
        }

        var rowKeys = new List<string>(sheet.Rows.Count);
        var heightEntries = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int r = 0; r < sheet.Rows.Count; r++)
        {
            int sheetRow = r + 2;
            string rowKey = RowKeying.Display(sheet.Key, sheet.Rows[r]);
            rowKeys.Add(rowKey);

            double actualHeight = ExplicitHeight(sheetRow);
            LayoutEntry? existingHeight = current.Height.TryGetValue(rowKey, out string? h0) ? LayoutEntry.ForHeight(sheet.Name, rowKey, h0) : null;
            LayoutEntry? height = ReconcileNumeric(existingHeight, actualHeight, DefaultRowHeight, HeightTolerance,
                v => LayoutEntry.ForHeight(sheet.Name, rowKey, v));
            if (height is not null) result.Add(height);
        }

        // D35 C5: the actual fill grid and the grid the *current* declared entries imply are
        // compared as a whole; only when they disagree somewhere is the B2 decomposition redone
        // and every col/row/cell fill (or font) entry for this sheet replaced. Any single
        // unresolvable color (C10) falls back to "whatever the current entries already imply" for
        // that one cell, so it can never manufacture a spurious difference on its own.
        var expectedFillOverrides = current.CellFill.ToDictionary(kv => kv.Key, kv => kv.Value);
        var expectedFontOverrides = current.CellFont.ToDictionary(kv => kv.Key, kv => kv.Value);

        string ExpectedFill(string rowKey, string column) => LayoutColorGrid.Recompose(current.ColFill, current.RowFill, expectedFillOverrides, rowKey, column);
        string ExpectedFont(string rowKey, string column) => LayoutColorGrid.Recompose(current.ColFont, current.RowFont, expectedFontOverrides, rowKey, column);

        // D15/C4: a formula column's body cells always carry XlsxGenerator's own derived tint
        // (ApplyFormulaColumnTint) -- a decoration re-applied unconditionally on every
        // generation, never stored anywhere C7 reads back (C6 there). It must not be mistaken for
        // a person's own fill, so formula columns are excluded from the body color grid entirely
        // (their *header* cell is never tinted, so head fill/font above is unaffected).
        List<TsheetColumn> colorableColumns = sheet.Columns.Where(c => !c.IsFormula).ToList();

        var actualFill = new Dictionary<(string, string), string>();
        var actualFont = new Dictionary<(string, string), string>();
        bool fillChanged = false, fontChanged = false;
        for (int r = 0; r < sheet.Rows.Count; r++)
        {
            int sheetRow = r + 2;
            string rowKey = rowKeys[r];
            foreach (TsheetColumn col in colorableColumns)
            {
                if (!xlsxColIndexByName.TryGetValue(col.Name, out int xlsxCol))
                {
                    continue;
                }
                IXLCell cell = ws.Cell(sheetRow, xlsxCol);

                string expectedFillHere = ExpectedFill(rowKey, col.Name);
                string fill = ResolveFill(workbook, cell, ref unresolvedColors) ?? expectedFillHere;
                actualFill[(rowKey, col.Name)] = fill;
                if (fill != expectedFillHere) fillChanged = true;

                string expectedFontHere = ExpectedFont(rowKey, col.Name);
                string font = ResolveFont(workbook, cell, ref unresolvedColors) ?? expectedFontHere;
                actualFont[(rowKey, col.Name)] = font;
                if (font != expectedFontHere) fontChanged = true;
            }
        }

        IReadOnlyList<string> columnNames = colorableColumns.Select(c => c.Name).ToList();
        if (!fillChanged)
        {
            AddColorEntries(result, sheet.Name, LayoutEntryKind.ColFill, LayoutEntryKind.RowFill, LayoutEntryKind.CellFill,
                current.ColFill, current.RowFill, current.CellFill);
        }
        else
        {
            var (colColors, rowColors, cellOverrides) = LayoutColorGrid.Decompose(rowKeys, columnNames, (r, c) => actualFill[(r, c)]);
            AddColorEntries(result, sheet.Name, LayoutEntryKind.ColFill, LayoutEntryKind.RowFill, LayoutEntryKind.CellFill,
                colColors, rowColors, cellOverrides.ToDictionary(o => (o.RowKey, o.Column), o => o.Color));
        }

        if (!fontChanged)
        {
            AddColorEntries(result, sheet.Name, LayoutEntryKind.ColFont, LayoutEntryKind.RowFont, LayoutEntryKind.CellFont,
                current.ColFont, current.RowFont, current.CellFont);
        }
        else
        {
            var (colColors, rowColors, cellOverrides) = LayoutColorGrid.Decompose(rowKeys, columnNames, (r, c) => actualFont[(r, c)]);
            AddColorEntries(result, sheet.Name, LayoutEntryKind.ColFont, LayoutEntryKind.RowFont, LayoutEntryKind.CellFont,
                colColors, rowColors, cellOverrides.ToDictionary(o => (o.RowKey, o.Column), o => o.Color));
        }

        // task036 B3: unlike fill, a style attribute (bold, border, ...) applies to a formula
        // column's body cells too -- generation never auto-derives any of these ten for a formula
        // column (only the fill tint, D15/C4), so every one of them is a real, distinguishable
        // person's choice there.
        IReadOnlyList<string> allColumnNames = sheet.Columns.Select(c => c.Name).ToList();
        foreach (XlsxLayoutStyleAttributes.Spec spec in styleSpecs)
        {
            IReadOnlyDictionary<string, string> expectedCol = FilterByAttribute(current.ColStyle, spec.Attribute);
            IReadOnlyDictionary<string, string> expectedRow = FilterByAttribute(current.RowStyle, spec.Attribute);
            IReadOnlyDictionary<(string, string), string> expectedCell = FilterCellByAttribute(current.CellStyle, spec.Attribute);

            string ExpectedStyle(string rowKey, string column) => LayoutColorGrid.Recompose(expectedCol, expectedRow, expectedCell, rowKey, column, spec.BodyDefault);

            var actualStyle = new Dictionary<(string, string), string>();
            bool styleChanged = false;
            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                int sheetRow = r + 2;
                string rowKey = rowKeys[r];
                foreach (TsheetColumn col in sheet.Columns)
                {
                    if (!xlsxColIndexByName.TryGetValue(col.Name, out int xlsxCol))
                    {
                        continue;
                    }
                    IXLCell cell = ws.Cell(sheetRow, xlsxCol);
                    string expected = ExpectedStyle(rowKey, col.Name);
                    string actual = spec.Read(workbook, cell, ref unresolvedColors) ?? expected;
                    actualStyle[(rowKey, col.Name)] = actual;
                    if (actual != expected) styleChanged = true;
                }
            }

            if (!styleChanged)
            {
                AddStyleEntries(result, sheet.Name, spec.Attribute, expectedCol, expectedRow, expectedCell);
            }
            else
            {
                var (colValues, rowValues, cellOverrides) = LayoutColorGrid.Decompose(rowKeys, allColumnNames, (r, c) => actualStyle[(r, c)], spec.BodyDefault);
                AddStyleEntries(result, sheet.Name, spec.Attribute, colValues, rowValues,
                    cellOverrides.ToDictionary(o => (o.RowKey, o.Column), o => o.Color));
            }
        }

        return result;
    }

    private static Dictionary<string, string> FilterByAttribute(IReadOnlyDictionary<(string Target, string Attribute), string> source, string attribute)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (((string target, string attr), string value) in source)
        {
            if (attr == attribute) result[target] = value;
        }
        return result;
    }

    private static Dictionary<(string, string), string> FilterCellByAttribute(IReadOnlyDictionary<(string RowKey, string Column, string Attribute), string> source, string attribute)
    {
        var result = new Dictionary<(string, string), string>();
        foreach (((string rowKey, string column, string attr), string value) in source)
        {
            if (attr == attribute) result[(rowKey, column)] = value;
        }
        return result;
    }

    private static void AddStyleEntries(
        List<LayoutEntry> result, string sheet, string attribute,
        IReadOnlyDictionary<string, string> colValues, IReadOnlyDictionary<string, string> rowValues,
        IReadOnlyDictionary<(string RowKey, string Column), string> cellOverrides)
    {
        foreach ((string column, string value) in colValues)
        {
            result.Add(LayoutEntry.ForColumnStyle(LayoutEntryKind.ColStyle, sheet, column, attribute, value));
        }
        foreach ((string rowKey, string value) in rowValues)
        {
            result.Add(LayoutEntry.ForRowStyle(sheet, rowKey, attribute, value));
        }
        foreach (((string rowKey, string column), string value) in cellOverrides)
        {
            result.Add(LayoutEntry.ForCellStyle(sheet, rowKey, column, attribute, value));
        }
    }

    private static void AddColorEntries(
        List<LayoutEntry> result, string sheet, LayoutEntryKind colKind, LayoutEntryKind rowKind, LayoutEntryKind cellKind,
        IReadOnlyDictionary<string, string> colColors, IReadOnlyDictionary<string, string> rowColors,
        IReadOnlyDictionary<(string RowKey, string Column), string> cellOverrides)
    {
        foreach ((string column, string color) in colColors)
        {
            result.Add(LayoutEntry.ForColumnColor(colKind, sheet, column, color));
        }
        foreach ((string rowKey, string color) in rowColors)
        {
            result.Add(LayoutEntry.ForRowColor(rowKind, sheet, rowKey, color));
        }
        foreach (((string rowKey, string column), string color) in cellOverrides)
        {
            result.Add(LayoutEntry.ForCellColor(cellKind, sheet, rowKey, column, color));
        }
    }

    private static string? ResolveFill(XLWorkbook workbook, IXLCell cell, ref int unresolvedCounter)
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

    /// <summary>Folds the automatic/default font color to <see cref="LayoutColor.None"/> --
    /// see <see cref="XlsxLayoutImportBuilder"/>'s identical fold for why a font grid needs the
    /// same "no override" sentinel a fill grid already uses.</summary>
    private static string? ResolveFont(XLWorkbook workbook, IXLCell cell, ref int unresolvedCounter)
    {
        string? resolved = XlsxLayoutColors.Resolve(workbook, cell.Style.Font.FontColor);
        if (resolved is null)
        {
            unresolvedCounter++;
            return null;
        }
        return resolved == XlsxLayoutWriter.DefaultFontColor ? LayoutColor.None : resolved;
    }

    private static LayoutEntry? ReconcileNumeric(LayoutEntry? existing, double actual, double defaultValue, double tolerance, Func<string, LayoutEntry> make)
    {
        double expected = existing is not null && LayoutNumber.TryParse(existing.Value!, out double v) ? v : defaultValue;
        return LayoutNumber.DiffersBeyond(actual, expected, tolerance) ? make(LayoutNumber.Format(actual)) : existing;
    }

    private static LayoutEntry? ReconcileColor(string? existingValue, string actual, string defaultValue, Func<string, LayoutEntry> make)
    {
        string expected = existingValue ?? defaultValue;
        return actual == expected ? (existingValue is null ? null : make(existingValue)) : make(actual);
    }

    private static LayoutEntry? ReconcileFreeze(string sheet, int? existingRows, int? existingCols, int actualRows, int actualCols)
    {
        int expectedRows = existingRows ?? DefaultFreezeRows;
        int expectedCols = existingCols ?? DefaultFreezeCols;
        if (actualRows == expectedRows && actualCols == expectedCols)
        {
            return existingRows is null ? null : LayoutEntry.ForFreeze(sheet, existingRows.Value, existingCols!.Value);
        }
        return LayoutEntry.ForFreeze(sheet, actualRows, actualCols);
    }

    private static (int Total, IReadOnlyList<(string Category, int Count)> ByCategory) CountChanges(
        IReadOnlyList<LayoutEntry> oldEntries, IReadOnlyList<LayoutEntry> newEntries, bool normalFontChanged)
    {
        static string Identity(LayoutEntry e) => $"{e.Kind}|{e.Sheet}|{e.Column}|{e.RowKey}|{e.Attribute}";
        static string ValueOf(LayoutEntry e) => e.Kind == LayoutEntryKind.Freeze ? $"{e.FreezeRows}/{e.FreezeCols}" : e.Value ?? string.Empty;

        Dictionary<string, LayoutEntry> oldByIdentity = oldEntries.ToDictionary(Identity, e => e, StringComparer.Ordinal);
        Dictionary<string, LayoutEntry> newByIdentity = newEntries.ToDictionary(Identity, e => e, StringComparer.Ordinal);

        var byCategory = new Dictionary<string, int>(StringComparer.Ordinal);
        int total = 0;
        foreach (string id in oldByIdentity.Keys.Union(newByIdentity.Keys))
        {
            bool inOld = oldByIdentity.TryGetValue(id, out LayoutEntry? oldEntry);
            bool inNew = newByIdentity.TryGetValue(id, out LayoutEntry? newEntry);
            bool changed = !inOld || !inNew || ValueOf(oldEntry!) != ValueOf(newEntry!);
            if (!changed)
            {
                continue;
            }
            total++;
            LayoutEntry changed2 = (newEntry ?? oldEntry)!;
            string category = CategoryOf(changed2.Kind, changed2.Attribute);
            byCategory[category] = byCategory.GetValueOrDefault(category) + 1;
        }

        if (normalFontChanged)
        {
            total++;
            byCategory["fontstyle"] = byCategory.GetValueOrDefault("fontstyle") + 1;
        }

        // task036 C3: "fontstyle" and "border" appended after "zoom", in that order.
        IReadOnlyList<(string, int)> ordered = new[] { "width", "height", "fill", "font", "freeze", "zoom", "fontstyle", "border" }
            .Where(byCategory.ContainsKey)
            .Select(c => (c, byCategory[c]))
            .ToList();
        return (total, ordered);
    }

    private static string CategoryOf(LayoutEntryKind kind, string? attribute) => kind switch
    {
        LayoutEntryKind.Zoom => "zoom",
        LayoutEntryKind.Freeze => "freeze",
        LayoutEntryKind.HeadHeight or LayoutEntryKind.Height => "height",
        LayoutEntryKind.Width => "width",
        LayoutEntryKind.HeadFill or LayoutEntryKind.ColFill or LayoutEntryKind.RowFill or LayoutEntryKind.CellFill => "fill",
        LayoutEntryKind.HeadFont or LayoutEntryKind.ColFont or LayoutEntryKind.RowFont or LayoutEntryKind.CellFont => "font",
        LayoutEntryKind.HeadStyle or LayoutEntryKind.ColStyle or LayoutEntryKind.RowStyle or LayoutEntryKind.CellStyle =>
            attribute is not null && LayoutStyleAttribute.IsBorder(attribute) ? "border" : "fontstyle",
        _ => "other",
    };
}

/// <summary>docs/design.md D35 C10: resolves a cell's actual color (direct RGB, theme, or
/// indexed) to <c>#RRGGBB</c>, or <see langword="null"/> when it cannot -- never a guess.</summary>
internal static class XlsxLayoutColors
{
    internal static string? Resolve(XLWorkbook workbook, XLColor color)
    {
        try
        {
            System.Drawing.Color resolved = color.ColorType switch
            {
                XLColorType.Color => color.Color,
                XLColorType.Theme => ApplyTint(workbook.Theme.ResolveThemeColor(color.ThemeColor).Color, color.ThemeTint),
                XLColorType.Indexed => color.Color,
                _ => throw new InvalidOperationException($"Unknown XLColorType {color.ColorType}."),
            };
            return LayoutColor.FromRgb(resolved.R, resolved.G, resolved.B);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>★(利用者の報告 2026-09-23「閉じてもう一度開くと色が濃くなる」):
    /// Excel のパレットの淡い色・濃い色は「テーマ色 + tint」で保存される。tint を捨てて基のテーマ色だけを
    /// 取ると、淡い色は濃く(負の tint なら薄く)記録され、次の生成でその色が塗られていた(実データ 3 冊中
    /// 2 冊に theme+tint の塗りがある)。ECMA-376 の tint = HSL の明度だけを動かす:
    /// tint &lt; 0 なら L·(1+tint)、tint &gt; 0 なら L·(1−tint)+tint。★ Excel 自身の値とは 1 チャンネルで
    /// 1 ずれることがある(例 Text2 +80% = Excel D6DCE4 / ここ D6DCE5)—— 目では区別できない。</summary>
    internal static System.Drawing.Color ApplyTint(System.Drawing.Color c, double tint)
    {
        if (tint == 0)
        {
            return c;
        }

        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, h = 0, s = 0;
        if (max != min)
        {
            double d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h /= 6;
        }

        l = tint < 0 ? l * (1 + tint) : l * (1 - tint) + tint;

        if (s == 0)
        {
            byte v = ToByte(l);
            return System.Drawing.Color.FromArgb(v, v, v);
        }

        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        return System.Drawing.Color.FromArgb(
            ToByte(HueToRgb(p, q, h + 1.0 / 3)), ToByte(HueToRgb(p, q, h)), ToByte(HueToRgb(p, q, h - 1.0 / 3)));

        static double HueToRgb(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 1.0 / 2) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }

        static byte ToByte(double v) => (byte)Math.Clamp(Math.Round(v * 255, MidpointRounding.AwayFromZero), 0, 255);
    }
}
