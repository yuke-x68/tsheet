using System.Globalization;
using ClosedXML.Excel;
using Tsheet.Core;
using Tsheet.Formula;

namespace Tsheet.Xlsx;

/// <summary>
/// Generates an xlsx workbook from a C7 document (C7 §10's "テキスト → xlsx" half; task005b1).
/// This is generation only -- nothing here reads xlsx back into C7 text (that is task005b2).
///
/// What this writes, and why (see C7 §1 "動かさない線" and design decisions D3/D4/D5/D8):
/// - Formulas go out as A1, never as structured references (D3: ClosedXML cannot evaluate
///   <c>Table1[@col]</c>) -- see <see cref="StructuredReferenceConverter.ExpandToA1"/>.
/// - <see cref="SaveOptions.EvaluateFormulasBeforeSaving"/> is set so formula cells carry a
///   cached <c>&lt;v&gt;</c> (D4: ClosedXML does not write one by default), while ClosedXML's own
///   choice to never emit <c>calcPr</c> means opening the file does not mark it dirty (also D4).
/// - A column's C7 type becomes an xlsx *display* concern only: <c>fixed(n)</c> -> a number
///   format with n decimal digits, <c>enum(...)</c> -> a dropdown data validation, <c>date</c> ->
///   a date number format -- in particular this deliberately does NOT create a real Excel Table
///   (ListObject): ClosedXML's <c>CreateTable</c> applies a default banded TableStyle, which
///   would be exactly the kind of look C7 §1's "書式(色・幅・条件付き書式)を保存しない" line
///   forbids. A <see cref="TableContext"/> is used purely as the coordinate math structured-
///   reference expansion needs; no ListObject is ever created on the sheet.
/// - D15 (task016, C7 §1's line is about *storage*, not *display*): a table section's header
///   row is frozen and bold, an autofilter covers the header + data range, a formula column's
///   data cells get a light tint, and every column's width is auto-fit -- none of this is stored
///   anywhere in the C7 text (nothing here is read back by <see cref="XlsxReader"/>, D15/C6), so
///   it is re-derived identically every time this method runs on the same document; conditional
///   formatting, cell color, and a real Excel Table remain unwritten. See
///   <see cref="ApplyTableSheetDecorations"/>.
/// </summary>
public static class XlsxGenerator
{
    /// <summary>Generates the workbook's bytes, with no layout file applied (every column
    /// auto-fit, no color/freeze/zoom/height overrides) -- the pre-task035 behavior, kept for
    /// every caller that has no <c>.c7layout</c> to offer.</summary>
    public static byte[] Generate(TsheetReadResult document) => Generate(document, null, out _);

    /// <summary>Generates the workbook's bytes. Throws <see cref="ArgumentException"/> if
    /// <paramref name="document"/> has any read errors (C7 §8.2) -- there is no sensible xlsx to
    /// generate from a C7 document that failed to import.
    ///
    /// task035 (docs/design.md D35): <paramref name="layoutBytes"/> is the raw bytes of the
    /// document's sibling <c>.c7layout</c> file (<see cref="LayoutPaths.SiblingPath"/>), or
    /// <see langword="null"/> when none exists -- applied per-sheet by <see
    /// cref="XlsxLayoutWriter.Apply"/> (D35 C1), with the result of doing so (unreadable lines,
    /// stale entries) returned via <paramref name="layoutReport"/> rather than thrown, since a
    /// broken or stale layout file must never stop xlsx generation itself (D31, layout-format.md
    /// C11).</summary>
    public static byte[] Generate(TsheetReadResult document, byte[]? layoutBytes, out LayoutApplyReport layoutReport)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!document.Ok)
        {
            throw new ArgumentException(
                "Cannot generate xlsx from a C7 document with read errors: " + string.Join("; ", document.Errors.Select(e => e.Message)),
                nameof(document));
        }

        (IReadOnlyDictionary<string, LayoutSheetView> layoutBySheet, layoutReport, string? bookFont, string? bookSize) = XlsxLayoutWriter.Prepare(document, layoutBytes);
        var autoWidths = new List<(string Sheet, string Column, string Width)>();

        using var workbook = new XLWorkbook();

        // task036 A1: applied before any worksheet exists, so every cell this method goes on to
        // create inherits it (measured, spikes/task036-style-eval) -- absent an entry, this is left
        // untouched, so an old-shape .c7layout with neither line keeps generating exactly the
        // pre-036 default (ClosedXML's own Calibri 11).
        if (bookFont is not null)
        {
            workbook.Style.Font.FontName = bookFont;
        }
        if (bookSize is not null && LayoutNumber.TryParse(bookSize, out double bookSizeValue))
        {
            workbook.Style.Font.FontSize = bookSizeValue;
        }

        // C7 §5.1 (v1.3, D12): a formula may reference a *different* section's columns, and the
        // generated xlsx holds every section in one book, so every section's TableContext must be
        // known before any of them are written (a reference may point at a section that appears
        // later in the file).
        var allTables = new Dictionary<string, TableContext>(StringComparer.Ordinal);
        foreach (TsheetSheet sheet in document.Sheets)
        {
            if (sheet.Rows.Count == 0)
            {
                continue;
            }
            allTables[sheet.Name] = new TableContext(
                tableName: sheet.Name,
                columns: sheet.Columns.Select(c => c.Name).ToArray(),
                firstColumnIndex: 1,
                firstDataRow: 2,
                lastDataRow: 1 + sheet.Rows.Count);
        }

        var xlookupCells = new List<(string SheetName, string CellRef, string OriginalA1Formula)>();
        foreach (TsheetSheet sheet in document.Sheets)
        {
            LayoutSheetView layout = layoutBySheet.TryGetValue(sheet.Name, out LayoutSheetView? found) ? found : LayoutSheetView.Empty;
            WriteTableSheet(workbook, sheet, document.ExceptionSections, allTables, xlookupCells, layout, autoWidths);
        }

        foreach (TsheetGridSection grid in document.Grids)
        {
            WriteGridSheet(workbook, grid);
        }

        // C7 §10.2 (D14, v1.4): embed the fingerprint of the exact document this xlsx is being
        // generated from, so a later `absorb` can tell this xlsx apart from one generated by an
        // older version of the same text (task013 C1).
        XlsxFingerprint.Embed(workbook, document);

        // task035 D35 C2: embed every auto-fit column's resulting width, the one layout value a
        // regeneration cannot deterministically reproduce on its own (font-environment dependent).
        XlsxLayoutAutoWidths.Embed(workbook, autoWidths);

        // ★(LibreOffice の報告 2026-09-23): 「標準」スタイルとして実際に書く書体(下の
        // WithBookDefaultFont)を埋める —— 読み戻しは、エディタが「標準」を替えたかどうかをこれと比べて
        // 決める(D35: 人が変えたかは、tsheet がその同じ xlsx に書いた値と比べる)。
        XlsxLayoutNormalFont.Embed(workbook, bookFont, bookSize);

        // D11/C3: ClosedXML cannot evaluate XLOOKUP itself (measured: no public API to register a
        // function), so every XLOOKUP cell's formula is swapped to its translated equivalent
        // in-memory just for the save-time evaluation below, then the original (untranslated)
        // formula text is restored directly in the saved bytes' raw XML afterward -- the disk
        // file must show the XLOOKUP the user wrote, never the translation (C7 §5.3 forbids
        // saving the translated form).
        foreach ((string sheetName, string cellRef, string originalA1Formula) in xlookupCells)
        {
            if (!XLookupTranslator.TryTranslate(originalA1Formula, out string translated, out string? error))
            {
                throw new InvalidOperationException(
                    $"XLOOKUP formula at '{sheetName}'!{cellRef} failed to translate during generation; " +
                    $"this should already have been rejected by C7 section 5.3's restriction check before generation. " +
                    $"Formula: {originalA1Formula}. {error}");
            }
            workbook.Worksheet(sheetName).Cell(cellRef).FormulaA1 = "=" + translated;
        }

        using var stream = new MemoryStream();
        // D4: without this, formula cells are written with <f> but no <v> at all.
        workbook.SaveAs(stream, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        byte[] bytes = stream.ToArray();

        if (xlookupCells.Count > 0)
        {
            var restorations = xlookupCells
                .Select(x => (x.SheetName, x.CellRef, NewFormulaText: XLookupCalls.AddXlfnPrefix(x.OriginalA1Formula)))
                .ToList();
            bytes = XlsxPackage.WithFormulaTextReplaced(bytes, restorations);
        }

        // ★ 「標準」スタイルの書体も宣言どおりにする(理由は WithBookDefaultFont の説明)。
        bytes = XlsxPackage.WithBookDefaultFont(
            bytes, bookFont, bookSize is not null && LayoutNumber.TryParse(bookSize, out double normalSize) ? normalSize : null);

        return bytes;
    }

    public static void GenerateToFile(TsheetReadResult document, string path) =>
        File.WriteAllBytes(path, Generate(document));

    public static void GenerateToFile(TsheetReadResult document, string path, byte[]? layoutBytes, out LayoutApplyReport layoutReport) =>
        File.WriteAllBytes(path, Generate(document, layoutBytes, out layoutReport));

    private static void WriteTableSheet(
        XLWorkbook workbook, TsheetSheet sheet, IReadOnlyList<TsheetExceptionSection> exceptionSections,
        IReadOnlyDictionary<string, TableContext> allTables,
        List<(string SheetName, string CellRef, string OriginalA1Formula)> xlookupCells,
        LayoutSheetView layout, List<(string Sheet, string Column, string Width)> autoWidthsOut)
    {
        IXLWorksheet ws = workbook.Worksheets.Add(sheet.Name);

        for (int c = 0; c < sheet.Columns.Count; c++)
        {
            ws.Cell(1, c + 1).Value = sheet.Columns[c].Name;
        }

        if (sheet.Rows.Count > 0)
        {
            // Purely a coordinate helper for StructuredReferenceConverter -- no XLTable/ListObject
            // is ever created (that would bring a default visual TableStyle with it).
            TableContext table = allTables[sheet.Name];

            Dictionary<(string RowKey, string Column), TsheetExceptionEntry> overrides = BuildOverrideLookup(sheet, exceptionSections);

            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                TsheetRow row = sheet.Rows[r];
                int sheetRow = 2 + r;
                string? rowKey = sheet.Key.Count > 0 ? KeyToken(sheet, row) : null;

                for (int c = 0; c < sheet.Columns.Count; c++)
                {
                    TsheetColumn col = sheet.Columns[c];
                    IXLCell cell = ws.Cell(sheetRow, c + 1);

                    if (col.IsFormula)
                    {
                        string sourceFormula = col.Formula!;
                        if (rowKey is not null
                            && overrides.TryGetValue((rowKey, col.Name), out TsheetExceptionEntry? entry)
                            && entry.Formula is not null)
                        {
                            // C7 §7.1: an exception entry's formula replaces the column's declared
                            // formula for this one (key, column) cell only.
                            sourceFormula = entry.Formula;
                        }

                        string a1Formula = StructuredReferenceConverter.ExpandToA1(sourceFormula, table, sheetRow, allTables);
                        cell.FormulaA1 = "=" + a1Formula;
                        ApplyDisplayFormat(cell, col.Type);
                        ApplyFormulaColumnTint(cell); // D15/C4

                        if (XLookupCalls.TryFindFirst(a1Formula, 0, out _))
                        {
                            xlookupCells.Add((sheet.Name, cell.Address.ToString()!, a1Formula));
                        }

                        continue;
                    }

                    WriteDataCell(cell, row, col);
                }
            }
        }

        ApplyTableSheetDecorations(ws, sheet.Columns.Count, sheet.Rows.Count);

        // task035 D35 C1: applied after decorations, since AdjustToContents (inside
        // ApplyTableSheetDecorations) must run first for every non-overridden column's resulting
        // width to be something worth capturing into autoWidthsOut (D35 C2).
        XlsxLayoutWriter.Apply(ws, sheet, layout, autoWidthsOut);
    }

    /// <summary>D15 (task016 C1/C2/C3): every one of these is *derived* from the column
    /// declarations alone, never stored in C7 text, so it is safe to redo unconditionally on
    /// every generation -- the same document always produces the same decorations (C6: <see
    /// cref="XlsxReader"/> never reads any of this back). Applies to every table section; grid
    /// sections (C5, <see cref="WriteGridSheet"/>) deliberately get none of the header semantics
    /// here (no frozen/bold header, no autofilter -- a grid has no header row to begin with),
    /// only the column-width auto-fit, which is generic enough to apply there too.</summary>
    private static void ApplyTableSheetDecorations(IXLWorksheet ws, int columnCount, int rowCount)
    {
        if (columnCount == 0)
        {
            return;
        }

        // C1: the header row stays visible while scrolling, and reads as a header at a glance.
        ws.SheetView.FreezeRows(1);
        ws.Range(1, 1, 1, columnCount).Style.Font.Bold = true;

        // C3: covers the header plus every data row, even when there are zero data rows (a
        // freshly-declared, still-empty table still gets a working filter dropdown on its
        // header).
        ws.Range(1, 1, 1 + rowCount, columnCount).SetAutoFilter();

        AutofitColumnWidths(ws, columnCount);
    }

    /// <summary>D15/C4: marks a formula column's cells as "computed, not for typing into" --
    /// distinct from the plain-value input columns around it. A light, neutral tint rather than a
    /// named theme color, since C7 §1 forbids storing any color as *data*; this one is always
    /// re-derived, never read back (C6).</summary>
    private static void ApplyFormulaColumnTint(IXLCell cell)
    {
        cell.Style.Fill.BackgroundColor = FormulaColumnTint;
    }

    private static readonly XLColor FormulaColumnTint = XLColor.FromArgb(0xFF, 0xF2, 0xF2, 0xF2);

    /// <summary>D15/C2: auto-fits every column's width to its contents.
    /// ★ Measured 2026-09-21 (spikes/task016-xlsx-style-eval): <see
    /// cref="IXLColumns.AdjustToContents(double, double)"/> does NOT throw even in a genuinely
    /// font-less environment -- verified by re-running the exact same call inside a
    /// <c>bwrap</c> sandbox with <c>/usr/share/fonts</c>, <c>/usr/local/share/fonts</c>,
    /// <c>/etc/fonts</c>, and the fontconfig cache all replaced with empty mounts (confirmed via
    /// reflection that <c>SixLabors.Fonts.SystemFonts.Collection.Families.Count() == 0</c> in
    /// that run). ClosedXML 0.105.1 measures text with <c>SixLabors.Fonts</c>, not
    /// <c>System.Drawing</c>/libgdiplus, and has its own internal fallback when no font can be
    /// resolved -- it never threw here even with a bogus/nonexistent font name. So the try/catch
    /// below is not exercised by anything measured; it stays only as insurance against a future
    /// ClosedXML version or an environment this was not measured against -- ★ this is the one
    /// place C7 R12/C2 said "実測して、落ちるなら安全な幅にする", and the honest answer is it does
    /// not fall in this environment, not that it falls and was caught.</summary>
    private static void AutofitColumnWidths(IXLWorksheet ws, int columnCount)
    {
        try
        {
            ws.Columns(1, columnCount).AdjustToContents(minWidth: 8, maxWidth: 60);
        }
        catch (Exception)
        {
            for (int c = 1; c <= columnCount; c++)
            {
                IXLColumn column = ws.Column(c);
                int maxLen = 0;
                foreach (IXLCell cell in column.CellsUsed())
                {
                    string text;
                    try
                    {
                        text = cell.GetFormattedString();
                    }
                    catch (Exception)
                    {
                        // ExcelNumberFormat throws ArgumentOutOfRangeException when formatting an
                        // out-of-range numeric serial value as a date; fall back to raw text so
                        // column sizing never aborts generation or formula evaluation.
                        text = cell.Value.ToString();
                    }
                    maxLen = Math.Max(maxLen, text.Length);
                }
                column.Width = Math.Clamp(maxLen + 2, 8, 60);
            }
        }
    }

    private static void WriteDataCell(IXLCell cell, TsheetRow row, TsheetColumn col)
    {
        if (row.IsMissing(col.Name))
        {
            // Missing (\N, C7 §3.1) is "no value" -- leave the cell genuinely blank, distinct
            // from an empty string, which is written below for a str column.
            return;
        }

        switch (col.Type.Kind)
        {
            case ColumnTypeKind.Str:
                cell.SetValue(row.GetString(col.Name));
                break;
            case ColumnTypeKind.Int:
                cell.SetValue(row.GetInt(col.Name));
                break;
            case ColumnTypeKind.Fixed:
                cell.SetValue((double)row.GetFixed(col.Name));
                ApplyDisplayFormat(cell, col.Type);
                break;
            case ColumnTypeKind.Date:
                cell.SetValue(row.GetDate(col.Name).ToDateTime(TimeOnly.MinValue));
                ApplyDisplayFormat(cell, col.Type);
                break;
            case ColumnTypeKind.Enum:
                cell.SetValue(row.GetEnum(col.Name));
                ApplyEnumValidation(cell, col.Type.EnumValues);
                break;
            default:
                throw new InvalidOperationException($"Unknown column type kind {col.Type.Kind}.");
        }
    }

    /// <summary>C7 §3: a column's type becomes xlsx display digits / a date format -- never a
    /// value transformation (the underlying value is unaffected).</summary>
    private static void ApplyDisplayFormat(IXLCell cell, ColumnType type)
    {
        switch (type.Kind)
        {
            case ColumnTypeKind.Fixed:
                cell.Style.NumberFormat.Format = FixedNumberFormat(type.FixedDigits);
                break;
            case ColumnTypeKind.Date:
                cell.Style.DateFormat.Format = "yyyy-mm-dd";
                break;
        }
    }

    private static string FixedNumberFormat(int digits) => digits <= 0 ? "0" : "0." + new string('0', digits);

    /// <summary>C7 §3: an <c>enum(...)</c> column becomes a dropdown input restriction in Excel
    /// -- an input rule, not a look (C7 §1 line 2 forbids color/width/conditional formatting,
    /// not data validation). Excel's list-literal validation is itself a comma-separated string,
    /// so an enum value containing a double quote cannot round-trip through it losslessly; C7 §3
    /// already rules out commas in enum values, which is the only other special character here
    /// (flagged in handoff/005b1-from-design.md).</summary>
    private static void ApplyEnumValidation(IXLCell cell, IReadOnlyList<string> values)
    {
        // ★(報告 2026-09-24「Excel で開いたら修復され、入力規則が削除された」): 選択肢を
        // 直に並べる入力規則は、formula1 を **引用符で囲んだ文字列** にする決まり(`"normal,boss"`)。
        // ClosedXML の List() は渡した文字列をそのまま formula1 に書く ∴ 引用符なしでは Excel は数式
        // (名前の並び)として読み、壊れていると判断して削除していた。LibreOffice は許していたので、
        // task005b1 からずっと気づかなかった。C7 §3 と import の規則で、列挙の値は引用符を含まない。
        // ★ Excel はこの文字列を 255 文字までしか受け付けない。超える列挙には入力規則を付けない
        // (付ければ Excel がファイルごと修復に入る。データは失われない —— プルダウンが無くなるだけ)。
        string list = string.Join(',', values);
        if (list.Length > 255)
        {
            return;
        }
        IXLDataValidation dv = cell.CreateDataValidation();
        dv.List("\"" + list + "\"", inCellDropdown: true);
    }

    // '|' joins composite-key parts for this in-memory lookup only (never written to the xlsx);
    // a key column value containing a literal '|' could theoretically collide, which is an
    // accepted limitation for a lookup that only has to disambiguate rows within one sheet.
    private static Dictionary<(string RowKey, string Column), TsheetExceptionEntry> BuildOverrideLookup(
        TsheetSheet sheet, IReadOnlyList<TsheetExceptionSection> exceptionSections)
    {
        var map = new Dictionary<(string, string), TsheetExceptionEntry>();
        foreach (TsheetExceptionSection section in exceptionSections)
        {
            if (!string.Equals(section.TargetSheet, sheet.Name, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (TsheetExceptionEntry entry in section.Entries)
            {
                string keyToken = string.Join('|', sheet.Key.Select(k => entry.Key.TryGetValue(k, out string? v) ? v : string.Empty));
                map[(keyToken, entry.Column)] = entry;
            }
        }
        return map;
    }

    private static string KeyToken(TsheetSheet sheet, TsheetRow row)
    {
        var parts = new List<string>(sheet.Key.Count);
        foreach (string keyColumnName in sheet.Key)
        {
            TsheetColumn col = sheet.Columns.First(c => c.Name == keyColumnName);
            parts.Add(KeyValueText(row, col));
        }
        return string.Join('|', parts);
    }

    private static string KeyValueText(TsheetRow row, TsheetColumn col)
    {
        if (row.IsMissing(col.Name))
        {
            return string.Empty;
        }
        return col.Type.Kind switch
        {
            ColumnTypeKind.Str => row.GetString(col.Name),
            ColumnTypeKind.Int => row.GetInt(col.Name).ToString(CultureInfo.InvariantCulture),
            ColumnTypeKind.Fixed => row.GetFixed(col.Name).ToString(CultureInfo.InvariantCulture),
            ColumnTypeKind.Date => row.GetDate(col.Name).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ColumnTypeKind.Enum => row.GetEnum(col.Name),
            _ => throw new InvalidOperationException($"Unknown column type kind {col.Type.Kind}."),
        };
    }

    private static void WriteGridSheet(XLWorkbook workbook, TsheetGridSection grid)
    {
        IXLWorksheet ws = workbook.Worksheets.Add(grid.Name);

        foreach (TsheetGridCell cell in grid.Cells)
        {
            IXLCell xlCell = ws.Cell(cell.Address);

            if (cell.Formula is not null)
            {
                xlCell.FormulaA1 = cell.Formula; // already carries its leading '=' (C7 §7.2)
            }
            else if (cell.Value is not null)
            {
                if (double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
                {
                    xlCell.SetValue(number);
                }
                else
                {
                    xlCell.SetValue(cell.Value);
                }
            }
        }

        // C5/D15: a grid section gets no header semantics at all (no frozen/bold row, no
        // autofilter -- it has no header row, C7 §7.2), but a column-width auto-fit is
        // explicitly allowed ("列幅の調整はよい") since it is still purely derived, never stored.
        int lastCol = ws.RangeUsed()?.LastColumn().ColumnNumber() ?? 0;
        if (lastCol > 0)
        {
            AutofitColumnWidths(ws, lastCol);
        }
    }
}
