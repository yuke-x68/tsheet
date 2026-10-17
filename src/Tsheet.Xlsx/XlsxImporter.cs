using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using ClosedXML.Excel;
using Tsheet.Core;
using Tsheet.Core.FrontMatter;
using Tsheet.Formula;

namespace Tsheet.Xlsx;

/// <summary>The result of <see cref="XlsxImporter.Import"/>: C7 text for an xlsx that was not
/// produced by tsheet, plus the report task009/D10 requires (root's line: completeness is not
/// required, but incompleteness must never be silent).</summary>
public sealed class XlsxImportResult
{
    /// <summary>Valid C7 text (not necessarily byte-canonical -- the caller round-trips it through
    /// <see cref="TsheetReadResult"/> to get canonical bytes, the same way every other tsheet
    /// command does).</summary>
    public string C7Text { get; }

    public ImportReport Report { get; }

    /// <summary>task035 D35 C9: the sibling <c>.c7layout</c> file's bytes (already canonical,
    /// layout-format.md A6), or <see langword="null"/> when there is nothing to write (every
    /// sheet fell back to a grid section, or no sheet had any customWidth/customHeight/color/
    /// freeze/zoom to carry over).</summary>
    public byte[]? LayoutBytes { get; }

    public XlsxImportResult(string c7Text, ImportReport report, byte[]? layoutBytes = null)
    {
        C7Text = c7Text;
        Report = report;
        LayoutBytes = layoutBytes;
    }
}

/// <summary>task029 B1/B2 (R17's residual "人が決める口"): one <c>--type</c> override.
/// <see cref="Sheet"/> null is the bare, all-sheets form (B2, same flavor as <c>--key</c>'s bare
/// form); non-null is the sheet-qualified form (B1), which wins over a bare override naming the
/// same column (B2's "シート指定が勝つ"). Always stronger than inference and stronger than a type
/// a data-validation rule would otherwise have produced (B4) -- unless applying it would silently
/// change an already-present value's meaning, in which case it is refused and reported instead
/// (B6, checked at apply time in <see cref="XlsxImporter"/>, not here).</summary>
public sealed class XlsxTypeOverride
{
    public string? Sheet { get; }
    public string Column { get; }
    public ColumnType Type { get; }

    public XlsxTypeOverride(string? sheet, string column, ColumnType type)
    {
        Sheet = sheet;
        Column = column;
        Type = type;
    }
}

/// <summary>
/// Converts an arbitrary xlsx workbook -- one tsheet did not generate -- into C7 text (task009,
/// design decision D10). This is a different entry point from <see cref="XlsxReader"/>: that type
/// reads back edits to an xlsx *tsheet itself generated* against the original C7 document that
/// produced it (task005b2), so it can lean on that original document for everything an xlsx
/// cannot carry. Here there is no original C7 document -- every column's type, every formula's
/// shape, every row's key has to be *inferred* from the workbook alone, and D10's one rule governs
/// every judgment call below: dropping something is fine, dropping it silently is not
/// (<see cref="ImportReport"/> carries every drop).
///
/// ★ D10.2: type inference never produces <c>enum</c> from observed values alone -- only a real
/// xlsx data-validation list (the source file's own declaration, not this importer's guess)
/// becomes <c>enum(...)</c>. A column of few distinct string values still becomes <c>str</c>.
/// </summary>
public static class XlsxImporter
{
    // task012: bumped from "1.2" -- import can now emit cross-section references (C7 §5.1) and
    // XLOOKUP (§5.3), both v1.3-only shapes (D10.6 is about never inventing new front-matter
    // *vocabulary*, not about under-declaring an already-current contract version; declaring the
    // version the output's content actually needs is what C7 §9 asks for).
    // task013: bumped from "1.3" to "1.4" -- v1.4 added no new front-matter vocabulary (its
    // changes are all reader/writer judgment: missing-key rejection, key-based read-back, the
    // xlsx fingerprint), so every file this importer can produce is already v1.4-legal; naming
    // the version the current tooling actually implements is what C7 §9 asks for (D10.6 addendum
    // 4 / §12's precedent: each bump before this one also just named the writer's own version).
    // task018: bumped from "1.4" to "1.5" -- v1.5 added no new front-matter vocabulary either (it
    // is a reader-side judgment: an exception entry's key must resolve to a row that exists,
    // C7 §7.1/D20); import always builds an exception entry's key from a row it just read off the
    // same sheet, so every file this importer can produce is already v1.5-legal (same precedent as
    // task013's bump above).
    // task022: bumped from "1.5" to "1.6" -- v1.6 added no new front-matter vocabulary either (it
    // is entirely about `absorb`/`open`'s own fingerprint-lineage judgment, C7 §10.2/D24); import
    // never reconciles against an xlsx fingerprint lineage at all, so every file this importer can
    // produce is already v1.6-legal (same precedent as the two bumps above).
    // task027: bumped from "1.6" to "1.7" -- v1.7's §10.3 (this task) is implemented; import still
    // has no xlsx read-back of its own to apply it to (§10.3 explicitly does not apply to import,
    // D29/A4), so every file this importer can produce is already v1.7-legal. §5.1's stricter
    // A1-form check (v1.7's other half) is not yet implemented (task028), but that is a pre-existing
    // gap the version was already silently carrying under "1.6" (D29's "R22 は契約の変更ではなく、
    // 明確化である") -- naming this importer's own output "1.7" adds no new claim about it.
    private const string C7Version = "1.7";

    /// <summary>task010 C1: how many rows below the used range's first row to try, when that first
    /// row is not itself a usable header (an empty cell -- the shape a title/banner row or a
    /// merged group-header row leaves). "数行" (a few rows) per the design; generous enough for a
    /// couple of banner rows, small enough that a genuinely non-table sheet still falls back to a
    /// grid quickly rather than scanning deep into data.</summary>

    /// <summary>C7 §7.1's next-actionable-step guidance for a grid fallback (task010 C4): named
    /// regardless of which specific reason caused the fallback, since both options are always a
    /// legitimate next move for the caller to try.</summary>
    private const string GridFallbackNextStep =
        "pass --key <column> to force a row key, and/or --header-row <N> to force which row is the header, and re-run.";

    private static readonly char[] ForbiddenColumnNameChars = { '[', ']', '\t', '\n', '\\' };

    /// <summary>task016 B (R11): <paramref name="perSheetKeys"/> / <paramref
    /// name="perSheetHeaderRows"/> are the sheet-qualified forms of <c>--key</c> /
    /// <c>--header-row</c> (<c>シート名=列[,列]</c> / <c>シート名=N</c>) -- when a sheet has an
    /// entry here, it wins over <paramref name="explicitKeyColumn"/> / <paramref
    /// name="explicitHeaderRow"/> (the bare, all-sheets form, kept for backward compatibility,
    /// B3). Unlike the bare form, a sheet-qualified key/sheet name that does not resolve is a
    /// hard failure (B4/B5) -- the whole point of naming a sheet explicitly is that a typo there
    /// should never be silently re-interpreted as "infer something else for that sheet
    /// instead".</summary>
    public static XlsxImportResult Import(
        byte[] xlsxBytes,
        string? explicitKeyColumn,
        int? explicitHeaderRow,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? perSheetKeys = null,
        IReadOnlyDictionary<string, int>? perSheetHeaderRows = null,
        IReadOnlyList<XlsxTypeOverride>? typeOverrides = null)
    {
        ArgumentNullException.ThrowIfNull(xlsxBytes);
        perSheetKeys ??= new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        perSheetHeaderRows ??= new Dictionary<string, int>(StringComparer.Ordinal);
        typeOverrides ??= Array.Empty<XlsxTypeOverride>();

        using var workbook = new XLWorkbook(new MemoryStream(xlsxBytes));

        // B4: a sheet name that does not exist in this workbook is a hard failure, named
        // immediately -- a typo here is the one case root singled out as the worst outcome
        // ("打ち間違いが黙って何もしないのが最悪"), so it is checked before any per-sheet work
        // starts, not discovered partway through processing an unrelated sheet.
        var actualSheetNames = new HashSet<string>(workbook.Worksheets.Select(w => w.Name), StringComparer.Ordinal);
        foreach (string sheetName in perSheetKeys.Keys)
        {
            if (!actualSheetNames.Contains(sheetName))
            {
                throw new ArgumentException(
                    $"--key names sheet '{sheetName}', but the workbook has no sheet with that name (sheets present: {string.Join(", ", workbook.Worksheets.Select(w => w.Name))}).");
            }
        }
        foreach (string sheetName in perSheetHeaderRows.Keys)
        {
            if (!actualSheetNames.Contains(sheetName))
            {
                throw new ArgumentException(
                    $"--header-row names sheet '{sheetName}', but the workbook has no sheet with that name (sheets present: {string.Join(", ", workbook.Worksheets.Select(w => w.Name))}).");
            }
        }
        // task029 B5: same "打ち間違いが黙って何もしないのが最悪" discipline as --key/--header-row
        // above -- a --type naming a sheet that does not exist fails immediately, before any
        // per-sheet work starts. The column half of B5 (a --type naming a column that does not
        // exist) needs each sheet's resolved header names, which are not known yet at this point
        // -- checked further below, right after the header pre-pass builds them.
        foreach (XlsxTypeOverride ov in typeOverrides)
        {
            if (ov.Sheet is not null && !actualSheetNames.Contains(ov.Sheet))
            {
                throw new ArgumentException(
                    $"--type names sheet '{ov.Sheet}', but the workbook has no sheet with that name (sheets present: {string.Join(", ", workbook.Worksheets.Select(w => w.Name))}).");
            }
        }

        int? EffectiveHeaderRow(string sheetName) =>
            perSheetHeaderRows.TryGetValue(sheetName, out int forced) ? forced : explicitHeaderRow;

        var inferredColumns = new List<ImportedColumnInfo>();
        var headerRowChoices = new List<ImportHeaderRowChoice>();
        var losses = new List<ImportLoss>();
        var sectionTexts = new List<string>();

        // task023/D25 A1: every kept formula cell (column formula or exception override that
        // became a live formula) that is a candidate for the C7 §5.4 cross-check, gathered while
        // planning each sheet below and resolved against the source's raw XML once the whole
        // document's text has been built (CrossCheckAgainstSourceCache).
        var formulaCellsToVerify = new List<(string Sheet, int Row, int Col, string CellRef, string Column, string RowKeyDisplay)>();

        // task035 D35 C9: every table sheet's layout entries, gathered in sheet-declaration order
        // (layout-format.md A6) so the layout file's own canonical serialization does not have to
        // guess at an order to fall back to.
        var layoutSheetOrder = new List<string>();
        var layoutEntries = new List<LayoutEntry>();
        int unresolvedColorTotal = 0;

        // task036 A1/C4: the source workbook's own default cell style ("標準"/Normal), read once
        // for the whole book -- bookfont/booksize is a book-wide declaration (A1: "シート名を持たない
        // 行"), not a per-sheet one, and it also doubles as the decomposition baseline every sheet's
        // fontname/size grid below is compared against (bold/italic/.../border-* all have a fixed
        // A5 default; fontname/size default to whatever this book's own style already is).
        (string? sourceBookFontName, double? sourceBookFontSize) = XlsxLayoutRawXml.BookDefaultFont(XlsxPackage.StylesXml(xlsxBytes));
        string bookFontDefault = sourceBookFontName ?? XlsxLayoutStyleAttributes.DefaultBookFontName;
        string bookSizeDefault = sourceBookFontSize is { } sbfs ? LayoutNumber.Format(sbfs) : XlsxLayoutStyleAttributes.DefaultBookFontSizeText;

        ReportCharts(xlsxBytes, losses);

        // C7 §5.1 (v1.3, D12/task012 A2-A3): a formula may name a *different* section, so every
        // sheet's header shape has to be known before any formula is folded -- not just the one
        // sheet currently being planned (a reference may point at a sheet earlier or later in
        // workbook order). This mirrors ResolveHeaderRow's own logic exactly (task012 does not
        // reconsider a sheet's key column after cross-section folding becomes available -- see
        // the handoff for what that leaves untested), so it is a light pre-pass, not a second copy
        // of the whole per-column planning loop below.
        var allTables = new Dictionary<string, TableContext>(StringComparer.Ordinal);
        foreach (IXLWorksheet preWs in workbook.Worksheets)
        {
            IXLRange? preUsed = preWs.RangeUsed();
            if (preUsed is null)
            {
                continue;
            }
            int preFirstRow = preUsed.RangeAddress.FirstAddress.RowNumber;
            int preLastRow = preUsed.RangeAddress.LastAddress.RowNumber;
            int preFirstCol = preUsed.RangeAddress.FirstAddress.ColumnNumber;
            int preLastCol = preUsed.RangeAddress.LastAddress.ColumnNumber;

            (IReadOnlyList<string>? preHeaderNames, int preHeaderRow, _, _) =
                ResolveHeaderRow(preWs, preFirstRow, preLastRow, preFirstCol, preLastCol, EffectiveHeaderRow(preWs.Name));
            if (preHeaderNames is null)
            {
                continue;
            }

            int preDataFirstRow = preHeaderRow + 1;
            int preRowCount = Math.Max(0, preLastRow - preDataFirstRow + 1);
            allTables[preWs.Name] = new TableContext(
                preWs.Name, preHeaderNames, preFirstCol, preDataFirstRow, preDataFirstRow + Math.Max(preRowCount, 1) - 1);
        }

        var knownSections = allTables.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlySet<string>)new HashSet<string>(kv.Value.Columns, StringComparer.Ordinal),
            StringComparer.Ordinal);

        // task029 B5 (continued): the column half of --type's existence check, now that every
        // sheet's own header names are known. A sheet that fell back to a grid section here has
        // no columns at all (it is not in knownSections) -- naming it in a sheet-qualified --type
        // fails the same way a genuinely unknown column would, since there is no typed column
        // there to override either way.
        var perSheetTypeOverrides = new Dictionary<string, Dictionary<string, ColumnType>>(StringComparer.Ordinal);
        var bareTypeOverrides = new Dictionary<string, ColumnType>(StringComparer.Ordinal);
        foreach (XlsxTypeOverride ov in typeOverrides)
        {
            if (ov.Sheet is not null)
            {
                if (!knownSections.TryGetValue(ov.Sheet, out IReadOnlySet<string>? cols) || !cols.Contains(ov.Column))
                {
                    string colsMsg = knownSections.TryGetValue(ov.Sheet, out IReadOnlySet<string>? cols2)
                        ? $"columns present: {string.Join(", ", cols2)}"
                        : "the sheet is not table-shaped (no header row could be resolved), so it has no columns";
                    throw new ArgumentException(
                        $"--type '{ov.Sheet}.{ov.Column}={ov.Type.ToSpec()}' names a column that does not exist on sheet '{ov.Sheet}' ({colsMsg}).");
                }
                if (!perSheetTypeOverrides.TryGetValue(ov.Sheet, out Dictionary<string, ColumnType>? bySheet))
                {
                    bySheet = new Dictionary<string, ColumnType>(StringComparer.Ordinal);
                    perSheetTypeOverrides[ov.Sheet] = bySheet;
                }
                bySheet[ov.Column] = ov.Type;
            }
            else
            {
                if (!knownSections.Values.Any(cols => cols.Contains(ov.Column)))
                {
                    throw new ArgumentException(
                        $"--type '{ov.Column}={ov.Type.ToSpec()}' does not name a column on any sheet (sheets with a table: {string.Join(", ", knownSections.Keys)}).");
                }
                bareTypeOverrides[ov.Column] = ov.Type;
            }
        }

        // task012 A2: an Excel Table's (ListObject) internal name -> the sheet it lives on.
        // Measured 2026-09-10 (spikes/task012-eval): available directly off the object model
        // (ws.Tables), no raw xl/tables/*.xml reading required.
        var excelTableNameToSheet = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (IXLWorksheet preWs in workbook.Worksheets)
        {
            foreach (IXLTable t in preWs.Tables)
            {
                excelTableNameToSheet[t.Name] = preWs.Name;
            }
        }

        foreach (IXLWorksheet ws in workbook.Worksheets)
        {
            ReportAppearance(ws, losses);

            IXLRange? used = ws.RangeUsed();
            if (used is null)
            {
                losses.Add(new ImportLoss(ImportLossKind.GridFallback, ws.Name, null,
                    "sheet has no cells at all; imported as an empty grid section.", null, "empty sheet"));
                sectionTexts.Add(BuildGridSection(ws, cellsUsed: Array.Empty<IXLCell>()));
                ReportWidthAndFillLosses(ws, losses);
                continue;
            }

            int firstRow = used.RangeAddress.FirstAddress.RowNumber;
            int lastRow = used.RangeAddress.LastAddress.RowNumber;
            int firstCol = used.RangeAddress.FirstAddress.ColumnNumber;
            int lastCol = used.RangeAddress.LastAddress.ColumnNumber;

            (IReadOnlyList<string>? headerNames, int headerRow, string? gridReason, ImportHeaderRowChoice? headerChoice) =
                ResolveHeaderRow(ws, firstRow, lastRow, firstCol, lastCol, EffectiveHeaderRow(ws.Name));
            if (headerNames is null)
            {
                losses.Add(new ImportLoss(ImportLossKind.GridFallback, ws.Name, null,
                    $"sheet is not shaped like a table ({gridReason}); imported as a grid section instead.",
                    GridFallbackNextStep, "no usable header row"));
                sectionTexts.Add(BuildGridSection(ws, used.CellsUsed().ToList()));
                ReportWidthAndFillLosses(ws, losses);
                continue;
            }
            if (headerChoice is not null)
            {
                headerRowChoices.Add(headerChoice);
            }

            int dataFirstRow = headerRow + 1;
            int dataLastRow = lastRow;
            int rowCount = Math.Max(0, dataLastRow - dataFirstRow + 1);

            // TableContext requires lastDataRow >= firstDataRow even when the table has zero data
            // rows (rowCount == 0); StructuredReferenceConverter is never actually called with a
            // row outside the real data in that case, since there is no row to loop over below.
            var table = new TableContext(ws.Name, headerNames, firstCol, dataFirstRow, dataFirstRow + Math.Max(rowCount, 1) - 1);

            var plans = new ColumnPlan[headerNames.Count];
            for (int c = 0; c < headerNames.Count; c++)
            {
                int sheetCol = firstCol + c;
                IXLCell[] dataCells = new IXLCell[rowCount];
                for (int r = 0; r < rowCount; r++)
                {
                    dataCells[r] = ws.Cell(dataFirstRow + r, sheetCol);
                }
                plans[c] = PlanColumn(ws, headerNames[c], dataCells, table, dataFirstRow, workbook, excelTableNameToSheet, allTables, knownSections,
                    perSheetTypeOverrides, bareTypeOverrides);
            }

            int[] keyColumnIndices;
            if (perSheetKeys.TryGetValue(ws.Name, out IReadOnlyList<string>? sheetKeyColumns))
            {
                // task016 B1/B5: a sheet-qualified --key is authoritative for this sheet -- it
                // does not compete with auto-detection (unlike the legacy bare form just below),
                // and a name that does not resolve fails loudly instead of falling back to a
                // grid section (B5: "黙って推論に戻らない").
                keyColumnIndices = ResolveExplicitKeyColumns(plans, sheetKeyColumns, out string? sheetKeyReason);
                if (keyColumnIndices.Length == 0)
                {
                    throw new ArgumentException(
                        $"--key '{ws.Name}={string.Join(",", sheetKeyColumns)}': {sheetKeyReason}");
                }
            }
            else
            {
                keyColumnIndices = FindKeyColumns(plans, explicitKeyColumn, out string? keyFallbackReason);
                if (keyColumnIndices.Length == 0)
                {
                    string reason = keyFallbackReason ?? "no column has a unique, non-missing value in every row.";
                    losses.Add(new ImportLoss(ImportLossKind.GridFallback, ws.Name, null,
                        $"could not choose a row key ({reason}); imported as a grid section instead.",
                        GridFallbackNextStep, "no unique key column"));
                    sectionTexts.Add(BuildGridSection(ws, used.CellsUsed().ToList()));
                    ReportWidthAndFillLosses(ws, losses);
                    continue;
                }
            }

            foreach (ColumnPlan plan in plans)
            {
                inferredColumns.Add(new ImportedColumnInfo(ws.Name, plan.Name, plan.Type.ToSpec(), plan.TypeReason));
            }
            foreach (ImportLoss loss in plans.SelectMany(p => p.Losses))
            {
                losses.Add(loss);
            }

            // task023/D25 A1: row-key display needs keyColumnIndices, which is only known once we
            // get here (past both the grid-fallback continues above), so this cannot be gathered
            // any earlier than PlanColumn itself.
            // task035 D35 A7: the layout-format's own row-key text (RowKeying.Display's
            // "column=value[,column=value...]" form) is built alongside the bare-value form
            // formulaCellsToVerify already used, since the two calls need the same
            // keyColumnIndices/BodyValues but layout-format.md A7 requires the fuller form.
            var rowKeyDisplaysForLayout = new string[rowCount];
            for (int r = 0; r < rowCount; r++)
            {
                rowKeyDisplaysForLayout[r] = string.Join(",", keyColumnIndices.Select(ki =>
                    $"{plans[ki].Name}={(plans[ki].BodyValues[r].IsMissing ? "\\N" : plans[ki].BodyValues[r].Text)}"));
            }
            for (int c = 0; c < plans.Length; c++)
            {
                foreach ((int row, string cellRef) in plans[c].ValidFormulaCells)
                {
                    string rowKeyDisplay = string.Join(",", keyColumnIndices.Select(ki => plans[ki].BodyValues[row].IsMissing ? "\\N" : plans[ki].BodyValues[row].Text));
                    formulaCellsToVerify.Add((ws.Name, row, c, cellRef, plans[c].Name, rowKeyDisplay));
                }
            }

            sectionTexts.Add(BuildTableSection(ws.Name, plans, keyColumnIndices, rowCount));

            string? exceptionsSection = BuildExceptionsSectionIfAny(ws.Name, plans, keyColumnIndices, rowCount);
            if (exceptionsSection is not null)
            {
                sectionTexts.Add(exceptionsSection);
            }

            // task035 D35 C9: a table sheet's width/height/color/freeze/zoom state is carried into
            // the layout file instead of being dropped (layout-format.md A9 only excludes grid
            // sections, which never reach this branch).
            XDocument sheetXml = XlsxPackage.WorksheetXmlBySheetName(xlsxBytes, ws.Name);
            int unresolvedColors;
            layoutSheetOrder.Add(ws.Name);
            layoutEntries.AddRange(XlsxLayoutImportBuilder.BuildForSheet(
                workbook, ws, sheetXml, ws.Name, headerRow, firstCol, plans.Select(p => p.Name).ToList(),
                dataFirstRow, dataLastRow, rowKeyDisplaysForLayout, bookFontDefault, bookSizeDefault, out unresolvedColors));
            unresolvedColorTotal += unresolvedColors;
        }

        if (unresolvedColorTotal > 0)
        {
            losses.Add(new ImportLoss(ImportLossKind.UnresolvableColor, "(workbook)", null,
                $"{unresolvedColorTotal} cell color(s) could not be resolved to RGB (an unrecognized theme/indexed color, C7 layout-format.md C10); left out of the layout file rather than guessed at.",
                null, "unresolvable color"));
        }

        // task036 A1: only declared when it actually differs from the hardcoded generation default
        // (the same "not worth a line" threshold zoom/freeze/etc. already use) -- and only when at
        // least one sheet actually got a layout at all (layoutSheetOrder.Count > 0), since a
        // bookfont/booksize line with no sheet content under it would be meaningless.
        string? bookFontEntry = layoutSheetOrder.Count > 0 && sourceBookFontName is not null && sourceBookFontName != XlsxLayoutStyleAttributes.DefaultBookFontName
            ? sourceBookFontName : null;
        string? bookSizeEntry = layoutSheetOrder.Count > 0 && bookSizeDefault != XlsxLayoutStyleAttributes.DefaultBookFontSizeText
            ? bookSizeDefault : null;
        int bookLevelEntryCount = (bookFontEntry is not null ? 1 : 0) + (bookSizeEntry is not null ? 1 : 0);

        string text = string.Concat(sectionTexts);
        (int formulaCellsChecked, int unverifiedFormulaCells) =
            CrossCheckAgainstSourceCache(text, xlsxBytes, formulaCellsToVerify, losses);
        byte[]? layoutBytes = layoutEntries.Count > 0 || bookLevelEntryCount > 0
            ? LayoutFile.WriteBytes(layoutSheetOrder, layoutEntries, bookFontEntry, bookSizeEntry)
            : null;
        return new XlsxImportResult(text, new ImportReport(inferredColumns, headerRowChoices, losses, formulaCellsChecked, unverifiedFormulaCells, layoutEntries.Count + bookLevelEntryCount), layoutBytes);
    }

    // ---- C7 §5.4 cross-check at import time (task023/D25, R17) -----------------------------

    /// <summary>C7 §5.4's own-evaluator-vs-cached-value cross-check, run here for the first time
    /// (D25: "§5.4 が書き戻しでやっていることを、取り込みでもやるだけである"). R17's failure mode
    /// (a type-inference mismatch made an XLOOKUP silently start returning "" instead of a real
    /// name) is one way a kept formula's meaning can change; this check does not need to know the
    /// cause -- it catches any kept formula whose value tsheet computes differently from what the
    /// source workbook cached, which is the whole point of "cast a net over every symptom" (D25).
    ///
    /// ★ Measured (spikes/task023-eval): recalculating the *original* workbook in place --
    /// translating XLOOKUP and calling <c>RecalculateAllFormulas()</c> on it directly, the way
    /// <see cref="XlsxReader.ReadBack"/> does -- is not safe here. That original workbook is a
    /// third party's own file and can contain a real Excel Table (ListObject); ClosedXML's
    /// dependency analysis over a cross-sheet structured reference into a real table either throws
    /// a false "part of a cycle" exception or (no exception at all) silently returns 0 instead of
    /// the correct value. <see cref="XlsxReader"/> and <see cref="FormulaEvaluator"/> never hit
    /// this because they only ever recalculate a workbook <see cref="XlsxGenerator"/> itself
    /// produced, which never creates a real table and always expands every reference to plain A1
    /// first. So this reuses exactly that path instead: reparse the text this method just built,
    /// regenerate an xlsx from *that* (no real tables, everything already A1), and recalculate
    /// that copy -- never the caller's own <paramref name="sourceXlsxBytes"/>-backed workbook.
    /// </summary>
    private static (int Checked, int Unverified) CrossCheckAgainstSourceCache(
        string generatedText,
        byte[] sourceXlsxBytes,
        IReadOnlyList<(string Sheet, int Row, int Col, string CellRef, string Column, string RowKeyDisplay)> candidates,
        List<ImportLoss> losses)
    {
        if (candidates.Count == 0)
        {
            return (0, 0);
        }

        // Commands.Import re-parses this same text right after Import returns and fails loudly
        // (exit 1, "internal error") if it does not parse; nothing meaningful to cross-check
        // against text that cannot even be read back.
        TsheetReadResult parsed = TsheetReadResult.ReadText(generatedText);
        if (!parsed.Ok)
        {
            return (0, candidates.Count);
        }

        XLWorkbook workbook;
        try
        {
            byte[] regenerated = XlsxGenerator.Generate(parsed);
            workbook = new XLWorkbook(new MemoryStream(regenerated));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // A3: import still does not fail for this -- "could not verify" is itself a fact
            // (A6), not a reason to abort the whole command.
            return (0, candidates.Count);
        }

        using (workbook)
        {
            // Pristine cached values from the *original* source workbook, read from raw XML (not
            // IXLCell.CachedValue) -- RecalculateAllFormulas below overwrites CachedValue in
            // place on the regenerated copy, but this reads the untouched original bytes, so the
            // order does not matter here the way it does in XlsxReader.ReadBack.
            var pristineNumeric = new Dictionary<(string Sheet, int Row, int Col), double>();
            var pristineText = new Dictionary<(string Sheet, int Row, int Col), string>();
            var toVerify = new List<(string Sheet, int Row, int Col, string Column, string RowKeyDisplay)>();
            int unverified = 0;

            foreach (IGrouping<string, (string Sheet, int Row, int Col, string CellRef, string Column, string RowKeyDisplay)> bySheet
                in candidates.GroupBy(c => c.Sheet, StringComparer.Ordinal))
            {
                XDocument sheetXml = XlsxPackage.WorksheetXmlBySheetName(sourceXlsxBytes, bySheet.Key);
                Dictionary<string, XElement> cellsByRef = XlsxPackage.IndexCellsByRef(sheetXml);

                foreach ((string sheet, int row, int col, string cellRef, string column, string rowKeyDisplay) in bySheet)
                {
                    cellsByRef.TryGetValue(cellRef, out XElement? cellEl);
                    XElement? valueEl = cellEl?.Element(XlsxPackage.Main + "v");
                    if (valueEl is null)
                    {
                        // A6: the source never cached a value for this formula cell at all (it was
                        // never (re)calculated before saving) -- "could not verify" is a fact,
                        // distinct from a disagreement.
                        unverified++;
                        continue;
                    }

                    // ★ Measured (spikes/task023-eval, Experiment 1): ClosedXML's own
                    // EvaluateFormulasBeforeSaving cannot evaluate XLOOKUP and caches "#NAME?"
                    // with t="e" (error) -- there is no correct value to compare an error cell
                    // against, so it counts as unverified rather than being parsed as a number
                    // (which would throw) or compared as text.
                    string? cellType = (string?)cellEl!.Attribute("t");
                    var key = (sheet, row, col);
                    if (cellType == "e")
                    {
                        unverified++;
                        continue;
                    }
                    if (cellType == "str")
                    {
                        pristineText[key] = valueEl.Value;
                    }
                    else
                    {
                        pristineNumeric[key] = double.Parse(valueEl.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                    }
                    toVerify.Add((sheet, row, col, column, rowKeyDisplay));
                }
            }

            if (toVerify.Count == 0)
            {
                return (0, unverified);
            }

            // C7 §7.2/D21: a grid sheet's formulas are never read by the importer and may contain
            // anything (including a reference that no longer resolves) -- RecalculateAllFormulas
            // walks the whole workbook's dependency graph regardless of which sheet a cell is on,
            // so grid sheets are dropped from this in-memory copy first (mirrors
            // XlsxReader.ReadBack's own handling of the same hazard, R15).
            foreach (string gridSheetName in parsed.SkippedGridSections)
            {
                if (workbook.TryGetWorksheet(gridSheetName, out IXLWorksheet? gridWorksheet))
                {
                    gridWorksheet.Delete();
                }
            }

            try
            {
                // D11: ClosedXML cannot evaluate XLOOKUP natively; swap it for its translated
                // equivalent before recalculating, same as XlsxReader.ReadBack and
                // FormulaEvaluator. Safe here because the regenerated workbook's structured
                // references are already plain A1 (XlsxGenerator never creates a real table).
                XLookupRecalculation.PrepareForRecalculation(workbook.Worksheets);
                workbook.RecalculateAllFormulas();
            }
            catch (ClosedXML.Excel.CalcEngine.ExpressionParseException)
            {
                return (0, unverified + toVerify.Count);
            }

            foreach ((string sheet, int row, int col, string column, string rowKeyDisplay) in toVerify)
            {
                IXLWorksheet ws = workbook.Worksheet(sheet);
                IXLCell cell = ws.Cell(2 + row, col + 1);

                if (cell.Value.IsError)
                {
                    // An evaluation error here would surface through C7 §8.2 wherever this text
                    // is next read with its formulas evaluated; nothing to compare against.
                    continue;
                }

                var key = (sheet, row, col);
                if (pristineText.TryGetValue(key, out string? expectedText))
                {
                    string actualText = cell.Value.IsText ? cell.Value.GetText() : cell.Value.ToString(CultureInfo.InvariantCulture);
                    if (!string.Equals(expectedText, actualText, StringComparison.Ordinal))
                    {
                        losses.Add(new ImportLoss(ImportLossKind.EvaluationDisagreement, sheet, rowKeyDisplay,
                            $"column '{column}': the source's cached value '{expectedText}' disagrees with tsheet's own evaluator's '{actualText}' (C7 section 5.4); the formula's meaning was changed, not preserved by the import.",
                            null, "evaluation disagreement"));
                    }
                    continue;
                }

                if (pristineNumeric.TryGetValue(key, out double expectedNumber))
                {
                    double actualNumber = cell.Value.GetNumber();
                    if (!RelativelyClose(actualNumber, expectedNumber))
                    {
                        losses.Add(new ImportLoss(ImportLossKind.EvaluationDisagreement, sheet, rowKeyDisplay,
                            $"column '{column}': the source's cached value {expectedNumber} disagrees with tsheet's own evaluator's {actualNumber} beyond relative tolerance (C7 section 5.4); the formula's meaning was changed, not preserved by the import.",
                            null, "evaluation disagreement"));
                    }
                }
            }

            return (toVerify.Count, unverified);
        }
    }

    /// <summary>C7 §5.4: not bit-for-bit (D7 -- ClosedXML's own evaluator returns things like
    /// 4.140000000000001 for values a hand computation would call 4.14), the same tolerance
    /// <see cref="XlsxReader"/>'s own cross-check uses.</summary>
    private const double RelativeTolerance = 1e-9;

    private static bool RelativelyClose(double actual, double expected)
    {
        if (expected == 0)
        {
            return Math.Abs(actual) < RelativeTolerance;
        }
        return Math.Abs((actual - expected) / expected) < RelativeTolerance;
    }

    // ---- table shape -----------------------------------------------------------------------

    /// <summary>True when no cell in <paramref name="col"/> between the two rows holds anything.
    /// Used both to trim trailing empty columns and to tell "this header cell happens to be blank"
    /// apart from "this column has data but no name" -- two situations that need different advice
    /// (task010 follow-up, measured on real data).</summary>
    private static bool ColumnIsEmpty(IXLWorksheet ws, int col, int firstRow, int lastRow)
    {
        for (int r = firstRow; r <= lastRow; r++)
        {
            if (!ws.Cell(r, col).IsEmpty())
            {
                return false;
            }
        }
        return true;
    }

    private enum HeaderProblemKind { Empty, ForbiddenChar, Duplicate }

    private static (IReadOnlyList<string>? Names, string? Problem, HeaderProblemKind ProblemKind) TryReadHeader(IXLWorksheet ws, int headerRow, int firstCol, int lastCol)
    {
        var names = new List<string>(lastCol - firstCol + 1);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int col = firstCol; col <= lastCol; col++)
        {
            IXLCell cell = ws.Cell(headerRow, col);
            string name = cell.IsEmpty() ? string.Empty : cell.GetString();
            if (name.Length == 0)
            {
                // ★ Two different shapes hide behind "the header cell is blank", and they need
                // different advice, so the reason names the one the reader can act on. A blank
                // header over an *empty* column is cosmetic; a blank header over a column that
                // *holds data* is the blocking one -- no choice of header row fixes it, and tsheet
                // will not invent a name (C3). When both are present the data-bearing columns are
                // reported, because those are what the reader has to go and name.
                // (Measured on real data 2026-09-10: status_data has E blank and empty but F, G, H
                // blank with data further down; naming E sent the reader the wrong way.)
                int lastUsedRow = ws.LastRowUsed()?.RowNumber() ?? headerRow;
                var unnamedWithData = new List<string>();
                for (int c2 = firstCol; c2 <= lastCol; c2++)
                {
                    if (ws.Cell(headerRow, c2).IsEmpty() && !ColumnIsEmpty(ws, c2, headerRow, lastUsedRow))
                    {
                        unnamedWithData.Add(ws.Column(c2).ColumnLetter());
                    }
                }

                string detail = unnamedWithData.Count > 0
                    ? $"column(s) {string.Join(", ", unnamedWithData.Take(6))}{(unnamedWithData.Count > 6 ? ", ..." : string.Empty)} hold data but have no header name in row {headerRow}; tsheet will not invent a column name"
                    : $"header cell {cell.Address} is empty";
                return (null, detail, HeaderProblemKind.Empty);
            }
            if (name.IndexOfAny(ForbiddenColumnNameChars) >= 0)
            {
                return (null, $"header '{name}' contains a character C7 forbids in column names ('[', ']', tab, newline, or backslash)", HeaderProblemKind.ForbiddenChar);
            }
            if (!seen.Add(name))
            {
                return (null, $"header '{name}' is duplicated", HeaderProblemKind.Duplicate);
            }
            names.Add(name);
        }
        return (names, null, default);
    }

    /// <summary>task010 C1/C2: picks which row is the header. <paramref name="explicitHeaderRow"/>
    /// (<c>--header-row</c>) always wins when given -- a human's stated choice over inference,
    /// still subject to the same shape checks <see cref="TryReadHeader"/> applies (an explicit row
    /// with a duplicate name still cannot become a table, C7 §3.3). Otherwise, row 1 of the used
    /// range is tried first; if -- and only if -- it fails because a cell is *empty* (the shape a
    /// banner row or a merged group-header row leaves), a few rows below are tried in turn (C1).
    /// ★ A *duplicate* or forbidden-character problem never triggers scanning (C3: that failure is
    /// reported and the sheet falls back to a grid, not silently walked past looking for a
    /// different row that happens to avoid it).</summary>
    private static (IReadOnlyList<string>? Names, int HeaderRow, string? GridReason, ImportHeaderRowChoice? Choice) ResolveHeaderRow(
        IXLWorksheet ws, int firstRow, int lastRow, int firstCol, int lastCol, int? explicitHeaderRow)
    {
        if (explicitHeaderRow is int forced)
        {
            (IReadOnlyList<string>? names, string? problem, _) = TryReadHeader(ws, forced, firstCol, lastCol);
            if (names is not null)
            {
                ImportHeaderRowChoice? choice = forced == firstRow
                    ? null
                    : new ImportHeaderRowChoice(ws.Name, forced, "forced by --header-row.");
                return (names, forced, null, choice);
            }
            return (null, forced, $"--header-row {forced} does not name a usable header row ({problem})", null);
        }

        (IReadOnlyList<string>? names0, string? problem0, HeaderProblemKind kind0) = TryReadHeader(ws, firstRow, firstCol, lastCol);
        if (names0 is not null)
        {
            return (names0, firstRow, null, null);
        }

        // ★ There is deliberately no automatic scan for a header row further down (task010 C1 asked
        // for one; measured on the real files afterwards, it was wrong on both counts).
        //   (1) It rescued nothing: across 29 sheets in three real workbooks it never once turned a
        //       grid fallback into a table -- every sheet that failed row 1 failed every row below.
        //   (2) It can silently eat a data row. A fully-populated, all-distinct first data row is
        //       indistinguishable from a header, so scanning promotes it and that row vanishes from
        //       the output -- wrong in the shape this project refuses (quietly wrong beats loudly
        //       stuck only if you never look). A caught example is in ImportCommandTests.
        // The reason strings above name exactly what is wrong, so a human can answer with
        // --header-row, which always wins. Being stuck loudly with a usable instruction is the
        // better failure.
        _ = kind0;
        return (null, firstRow, problem0, null);
    }

    // ---- per-column planning ----------------------------------------------------------------

    private sealed class ColumnPlan
    {
        public required string Name;
        public required ColumnType Type;
        public required string TypeReason;
        public required string? Formula;
        public required FieldValue[] BodyValues;
        public required IReadOnlyList<ImportLoss> Losses;

        /// <summary>Row -> its exception-section override formula (C7 §7.1): either a differing
        /// formula shape within an otherwise-uniform formula column (task009), or -- task010 B1 --
        /// a formula cell preserved this way *because* the column stayed a plain value column.
        /// Consumed by <see cref="BuildExceptionsSectionIfAny"/> regardless of which case produced
        /// it; the exceptions-section parser does not require its target column to itself be
        /// declared as a formula column (only that the column exists).</summary>
        public required IReadOnlyDictionary<int, string> ExceptionFormulasByRow;

        /// <summary>task023/D25 A1: rows whose kept formula becomes a *live* formula in whatever
        /// xlsx is regenerated from this plan's output -- i.e. only when this column ended up
        /// formula-driven (<see cref="Formula"/> is not null); a formula cell demoted to a plain
        /// value (B1, this column stayed a value column) has nothing left to recompute, since its
        /// body is just the source's own cached value copied verbatim (<see cref="EffectiveValue"/>)
        /// with no independent computation to disagree with. Cell references are captured against
        /// the *original* source workbook, for pulling that cell's pristine cached value back out
        /// of the source's raw XML (C7 §5.4's cross-check).</summary>
        public required IReadOnlyList<(int Row, string CellRef)> ValidFormulaCells;
    }

    /// <summary>task010 B: decides, per column, whether it becomes a formula column or a value
    /// column, then plans every row accordingly. Each formula cell is judged independently (fold +
    /// allow-list + scope check) -- unlike task009, one cell's formula being outside v1 scope no
    /// longer poisons every other, otherwise-valid, formula cell in the same column into being
    /// dropped (that blanket drop was exactly the "実装の穴" this task closes).
    ///
    /// B1 (the common real-data shape: a column that is mostly literal values, with only a few
    /// formula cells): the column stays a plain value column. Every valid formula cell's folded
    /// text is preserved in the exceptions section (C7 §7.1) rather than the column; every row,
    /// formula or not, still gets a real literal body value (its cached value, for a formula
    /// cell) -- nothing about this path drops a value.
    ///
    /// B3 (formula cells are a strict majority of the column, and at least one folds to a valid
    /// shape to anchor a column formula): the column becomes a formula column, same as task009's
    /// all-formula case, except literal-value rows can now coexist with it -- and since C7 §4 gives
    /// a formula column's body no way to carry a stored literal for one row, those rows are
    /// individually dropped and reported (<see cref="ImportLossKind.DroppedLiteralValue"/>).
    /// The 50% split is this implementation's choice (task010 B3 leaves the threshold to it);
    /// either way, <see cref="ColumnPlan.TypeReason"/> says which way it went.</summary>
    private static ColumnPlan PlanColumn(
        IXLWorksheet ws, string name, IXLCell[] dataCells, TableContext table, int dataFirstRow, XLWorkbook workbook,
        IReadOnlyDictionary<string, string> excelTableNameToSheet,
        IReadOnlyDictionary<string, TableContext> allTables,
        IReadOnlyDictionary<string, IReadOnlySet<string>> knownSections,
        IReadOnlyDictionary<string, Dictionary<string, ColumnType>> perSheetTypeOverrides,
        IReadOnlyDictionary<string, ColumnType> bareTypeOverrides)
    {
        int rowCount = dataCells.Length;
        var columnLosses = new List<ImportLoss>();
        var exceptionFormulasByRow = new Dictionary<int, string>();
        var validFormulaCells = new List<(int Row, string CellRef)>();

        bool[] hasFormula = dataCells.Select(c => c.HasFormula).ToArray();
        int formulaCount = hasFormula.Count(f => f);
        bool isFormulaMajority = formulaCount > 0 && formulaCount * 2 > rowCount;

        var collapsed = new string?[rowCount];
        var originals = new string?[rowCount];
        var valid = new bool[rowCount];
        for (int r = 0; r < rowCount; r++)
        {
            if (!hasFormula[r])
            {
                continue;
            }
            int sheetRow = dataFirstRow + r;
            string raw = XlfnPrefix.Strip(dataCells[r].FormulaA1);
            originals[r] = raw;
            // task012 A1-A3: fold real Excel-authored structured references ([#This Row], a
            // foreign Excel Table name, a cross-sheet A1 whole column) into C7's normal form
            // *before* the existing A1->structured collapse below -- these are disjoint syntax
            // shapes (ExcelStructuredRefFolder only recognizes Excel's own table-qualified/
            // sheet-qualified forms; CollapseToStructuredRef only recognizes plain unqualified A1
            // cell/range refs), so chaining them is safe: whichever one applies to a given piece
            // of the formula folds it, the other passes that piece through unchanged.
            string excelFolded = ExcelStructuredRefFolder.Fold(raw, ws.Name, excelTableNameToSheet, allTables);
            string folded;
            try
            {
                folded = StructuredReferenceConverter.CollapseToStructuredRef(excelFolded, table, sheetRow, allTables);
            }
            catch (UnknownColumnException)
            {
                folded = excelFolded;
            }
            collapsed[r] = folded;
            valid[r] = FormulaFunctionAllowList.Check(folded).IsAllowed
                && FormulaFunctionAllowList.CheckRestrictions(folded).IsOk
                && FormulaScopeValidator.CheckV1Scope(folded, ws.Name, knownSections).IsInScope;
        }

        string? columnFormula = null;
        string? splitNote = null;

        if (isFormulaMajority)
        {
            var validGroups = Enumerable.Range(0, rowCount)
                .Where(r => hasFormula[r] && valid[r])
                .GroupBy(r => collapsed[r], StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .ToList();

            if (validGroups.Count > 0)
            {
                string majority = validGroups[0].Key!;
                columnFormula = majority;
                int droppedValueRows = 0;
                for (int r = 0; r < rowCount; r++)
                {
                    if (hasFormula[r] && valid[r])
                    {
                        // task023/D25 A1: both the majority-matching rows (live via the shared
                        // column formula) and the differing rows (live via their own exception
                        // entry, below) end up as a real formula in whatever xlsx is regenerated
                        // from this plan's output -- both are candidates for the §5.4 cross-check.
                        validFormulaCells.Add((r, dataCells[r].Address.ToString()!));
                        if (!string.Equals(collapsed[r], majority, StringComparison.Ordinal))
                        {
                            exceptionFormulasByRow[r] = collapsed[r]!;
                        }
                    }
                    else if (hasFormula[r])
                    {
                        columnLosses.Add(DroppedFormulaLoss(ws.Name, name, dataCells[r], originals[r]!, collapsed[r]!, knownSections));
                    }
                    else
                    {
                        droppedValueRows++;
                        columnLosses.Add(new ImportLoss(ImportLossKind.DroppedLiteralValue, ws.Name, dataCells[r].Address.ToString(),
                            $"column '{name}', value '{TextOf(EffectiveValue(dataCells[r]))}' was dropped; most of this column's rows ({formulaCount} of {rowCount}) are formulas, so it became a formula column, and a formula column's cells are always computed (C7 section 4).",
                            null, "literal value in formula-majority column"));
                    }
                }
                splitNote = $"most of this column's rows ({formulaCount} of {rowCount}) are formulas, so it was kept as a formula column"
                    + (droppedValueRows > 0 ? $"; {droppedValueRows} literal-value row(s) could not be represented and were dropped (see the report)" : string.Empty);
            }
        }

        if (columnFormula is null)
        {
            // B1 (the default), and the fallback when a formula-majority column had no validly
            // foldable shape to anchor a column formula on at all.
            for (int r = 0; r < rowCount; r++)
            {
                if (!hasFormula[r])
                {
                    continue;
                }
                if (valid[r])
                {
                    exceptionFormulasByRow[r] = collapsed[r]!;
                }
                else
                {
                    columnLosses.Add(DroppedFormulaLoss(ws.Name, name, dataCells[r], originals[r]!, collapsed[r]!, knownSections));
                }
            }
            if (formulaCount > 0)
            {
                splitNote = isFormulaMajority
                    ? $"most of this column's rows ({formulaCount} of {rowCount}) are formulas, but none could be folded into a shared column formula, so it was kept as a value column; formula cell(s) were moved to the exceptions section instead"
                    : $"most of this column's rows are literal values (only {formulaCount} of {rowCount} are formulas), so it was kept as a value column; formula cell(s) were moved to the exceptions section instead of becoming a column formula";
            }
        }

        // ---- type inference -----------------------------------------------------------------
        ColumnType type;
        string typeReason;

        if (columnFormula is not null)
        {
            IReadOnlyList<XLCellValue> cachedValues = dataCells.Select(c => c.CachedValue).ToList();
            (type, typeReason, _) = InferType(cachedValues, "the formula's cached values");
        }
        else
        {
            IReadOnlyList<XLCellValue> values = dataCells.Select(EffectiveValue).ToList();
            (ColumnType? enumType, string? enumReason, ImportLoss? enumLoss) =
                TryResolveEnum(ws, dataCells, values, workbook, name);
            if (enumLoss is not null)
            {
                columnLosses.Add(enumLoss);
            }
            if (enumType is not null)
            {
                type = enumType;
                typeReason = enumReason!;
            }
            else
            {
                int emptyStringCount;
                (type, typeReason, emptyStringCount) = InferType(values, "the column's values");
                if (emptyStringCount > 0)
                {
                    // task023/D25 B2: this is a real change in meaning (an empty string and \N
                    // are different things, C7 §3.1), so it is reported even though it is not a
                    // drop in the usual sense -- nothing here is dropped, but the empty-string
                    // cells' original distinction from "missing" is.
                    columnLosses.Add(new ImportLoss(ImportLossKind.EmptyStringTreatedAsMissing, ws.Name, name,
                        $"column '{name}': {emptyStringCount} empty-string cell(s) were treated as missing (\\N) rather than str, because every other value in this column is a whole number, so the column was inferred as int; C7 §3.1 gives int no way to carry an empty field.",
                        "declare this column str by hand in the .c7 if the empty string should stay distinct from missing.", "empty string coerced to missing"));
                }
            }
        }

        // task029 B4/B6: a --type override always wins over whatever was just inferred above --
        // including a type a data-validation rule produced -- unless it would silently change the
        // meaning of a value already present, in which case it is refused (reported) and the
        // inferred type from above is kept untouched (B6: "--type は型を上書きするのであって値を
        // 変換するのではない"). Checked against every effective value regardless of whether this
        // ended up a formula or a value column -- EffectiveValue mirrors exactly what
        // BuildTableSection/BuildGridSection would otherwise carry for the same row.
        ColumnType? typeOverride = ResolveTypeOverride(ws.Name, name, perSheetTypeOverrides, bareTypeOverrides);
        if (typeOverride is not null)
        {
            IReadOnlyList<XLCellValue> overrideCheckValues = dataCells.Select(EffectiveValue).ToList();
            (bool fits, string? badExample) = ValuesFitType(overrideCheckValues, typeOverride);
            if (fits)
            {
                typeReason = $"column '{name}': type forced to {typeOverride.ToSpec()} by --type (overriding the inferred {type.ToSpec()} -- {typeReason})";
                type = typeOverride;
            }
            else
            {
                columnLosses.Add(new ImportLoss(ImportLossKind.TypeOverrideRejected, ws.Name, name,
                    $"column '{name}': --type asked for {typeOverride.ToSpec()}, but the value '{badExample}' already in this column does not fit that type; kept the inferred type ({type.ToSpec()}) instead, and no value was touched.",
                    "fix or remove the value that does not fit, or drop this column from --type, if the inferred type is acceptable.", "type override rejected"));
            }
        }

        if (splitNote is not null)
        {
            typeReason = typeReason + " " + char.ToUpperInvariant(splitNote[0]) + splitNote[1..] + ".";
        }

        // ---- body text --------------------------------------------------------------------
        var bodyValues = new FieldValue[rowCount];
        for (int r = 0; r < rowCount; r++)
        {
            bodyValues[r] = columnFormula is not null
                ? FieldValue.Of(string.Empty)
                : FormatAsField(EffectiveValue(dataCells[r]), type);
        }

        return new ColumnPlan
        {
            Name = name,
            Type = type,
            TypeReason = typeReason,
            Formula = columnFormula,
            BodyValues = bodyValues,
            Losses = columnLosses,
            ExceptionFormulasByRow = exceptionFormulasByRow,
            ValidFormulaCells = validFormulaCells,
        };
    }

    /// <summary>task029 B2: a sheet-qualified <c>--type</c> wins over a bare one naming the same
    /// column (the same precedence <c>--key</c>'s two forms already have).</summary>
    private static ColumnType? ResolveTypeOverride(
        string sheetName, string columnName,
        IReadOnlyDictionary<string, Dictionary<string, ColumnType>> perSheetTypeOverrides,
        IReadOnlyDictionary<string, ColumnType> bareTypeOverrides)
    {
        if (perSheetTypeOverrides.TryGetValue(sheetName, out Dictionary<string, ColumnType>? bySheet)
            && bySheet.TryGetValue(columnName, out ColumnType? sheetOverride))
        {
            return sheetOverride;
        }
        return bareTypeOverrides.TryGetValue(columnName, out ColumnType? bare) ? bare : null;
    }

    /// <summary>task029 B6: whether every already-present value in <paramref name="values"/> can be
    /// represented as <paramref name="type"/> without silently changing what it means -- e.g. a
    /// text value that is not a whole number cannot become <c>int</c> without inventing or
    /// discarding something. A blank cell always fits (missing stays missing under any type).
    /// Deliberately mirrors <see cref="FormatAsField"/>'s own per-kind rules, but as a yes/no check
    /// with no formatting side effect -- this runs *before* the override is accepted, so nothing
    /// here may ever alter <paramref name="values"/>.</summary>
    private static (bool Fits, string? BadExample) ValuesFitType(IReadOnlyList<XLCellValue> values, ColumnType type)
    {
        foreach (XLCellValue v in values)
        {
            if (v.IsBlank)
            {
                continue;
            }
            switch (type.Kind)
            {
                case ColumnTypeKind.Int:
                    if (!v.IsNumber || v.GetNumber() != Math.Truncate(v.GetNumber()))
                    {
                        return (false, TextOf(v));
                    }
                    break;
                case ColumnTypeKind.Fixed:
                    if (!v.IsNumber)
                    {
                        return (false, TextOf(v));
                    }
                    break;
                case ColumnTypeKind.Date:
                    if (!v.IsDateTime)
                    {
                        return (false, TextOf(v));
                    }
                    break;
                case ColumnTypeKind.Enum:
                    if (!type.EnumValues.Contains(TextOf(v).Trim(), StringComparer.Ordinal))
                    {
                        return (false, TextOf(v));
                    }
                    break;
                case ColumnTypeKind.Str:
                default:
                    break; // str can always represent any value's text form.
            }
        }
        return (true, null);
    }

    private static ImportLoss DroppedFormulaLoss(
        string sheetName, string columnName, IXLCell cell, string original, string collapsedFormula,
        IReadOnlyDictionary<string, IReadOnlySet<string>> knownSections)
    {
        (string reason, string category) = DescribeFormulaRejection(collapsedFormula, sheetName, knownSections);
        return new ImportLoss(ImportLossKind.DroppedFormula, sheetName, cell.Address.ToString(),
            $"column '{columnName}', formula `={original}` was dropped; {reason}", null, category);
    }

    /// <summary>task010 A2: the category half of this is a short, function-name-or-scope-shape
    /// label, deliberately coarser than the full sentence -- it is what the aggregated stdout view
    /// and the JSON summary group dropped formulas by ("理由(関数名)ごと").</summary>
    private static (string Reason, string Category) DescribeFormulaRejection(
        string collapsedFormula, string sheetName, IReadOnlyDictionary<string, IReadOnlySet<string>> knownSections)
    {
        FormulaCheckResult allowCheck = FormulaFunctionAllowList.Check(collapsedFormula);
        if (!allowCheck.IsAllowed)
        {
            string names = string.Join(", ", allowCheck.RejectedFunctionNames);
            return ($"it uses function(s) outside the C7 v1 allow list: {names} (C7 section 5.3).", $"outside allow list: {names}");
        }
        FormulaRestrictionCheckResult restrictionCheck = FormulaFunctionAllowList.CheckRestrictions(collapsedFormula);
        if (!restrictionCheck.IsOk)
        {
            return (restrictionCheck.Reason! + ".", "function restriction");
        }
        FormulaScopeCheckResult scopeCheck = FormulaScopeValidator.CheckV1Scope(collapsedFormula, sheetName, knownSections);
        string reason = scopeCheck.Reason ?? "it is out of C7 v1's formula scope.";
        string category = reason switch
        {
            _ when reason.Contains("Cross-sheet reference", StringComparison.Ordinal) => "cross-sheet reference",
            _ when reason.Contains("Same-section A1 reference", StringComparison.Ordinal) => "same-section A1 reference",
            _ when reason.Contains("unknown section", StringComparison.Ordinal) => "cross-sheet reference",
            _ when reason.Contains("This-row reference", StringComparison.Ordinal) => "cross-sheet reference",
            _ when reason.Contains("unknown column", StringComparison.Ordinal) => "unknown column",
            _ when reason.Contains("Table item specifier", StringComparison.Ordinal) => "table item specifier",
            _ when reason.Contains("Multi-column structured range", StringComparison.Ordinal) => "multi-column structured range",
            _ => "out of v1 scope",
        };
        return (reason, category);
    }

    private static XLCellValue EffectiveValue(IXLCell cell) => cell.HasFormula ? cell.CachedValue : cell.Value;

    // ---- type inference (A1) ----------------------------------------------------------------

    /// <summary>task023/D25 B: <paramref name="emptyStringTreatedAsMissingCount"/> is non-zero
    /// only for B1's specific rescue -- every *substantive* present value is a whole number, and
    /// the only reason the plain "every present value is a number" check below fails is that some
    /// cells hold an explicit empty string (not blank) rather than a number. B3 requires any
    /// *real* text value to still fall through to str (an empty string is the one and only
    /// exception carved out here); B4 requires fixed/date inference to stay exactly as before, so
    /// this rescue only ever produces int, never fixed -- a whole-number-plus-empty-string column
    /// becomes int, but a decimal-plus-empty-string column still falls through to str, same as
    /// before this task.</summary>
    private static (ColumnType Type, string Reason, int EmptyStringTreatedAsMissingCount) InferType(IReadOnlyList<XLCellValue> values, string sourceDescription)
    {
        List<XLCellValue> present = values.Where(v => !v.IsBlank).ToList();
        if (present.Count == 0)
        {
            return (ColumnType.Str(), $"column is empty; C7 A1 default for an empty column is str.", 0);
        }

        if (present.All(v => v.IsDateTime))
        {
            return (ColumnType.Date(), $"{sourceDescription} were all date-formatted cells.", 0);
        }

        if (present.All(v => v.IsNumber))
        {
            bool allInt = present.All(v => v.GetNumber() == Math.Truncate(v.GetNumber()));
            if (allInt)
            {
                return (ColumnType.Int(), $"{sourceDescription} were all whole numbers.", 0);
            }
            int maxDigits = present.Max(v => FractionalDigits(v.GetNumber()));
            return (ColumnType.Fixed(maxDigits), $"{sourceDescription} were numeric with up to {maxDigits} decimal digit(s) observed.", 0);
        }

        List<XLCellValue> nonNumericPresent = present.Where(v => !v.IsNumber).ToList();
        bool allNonNumericAreEmptyStrings = nonNumericPresent.All(v => v.Type == XLDataType.Text && v.GetText().Length == 0);
        if (allNonNumericAreEmptyStrings)
        {
            List<XLCellValue> numericPresent = present.Where(v => v.IsNumber).ToList();
            if (numericPresent.Count > 0 && numericPresent.All(v => v.GetNumber() == Math.Truncate(v.GetNumber())))
            {
                return (ColumnType.Int(),
                    $"{sourceDescription} were all whole numbers, aside from {nonNumericPresent.Count} empty-string cell(s) treated as missing (\\N) instead of str, since int cannot carry an empty field (C7 section 3.1).",
                    nonNumericPresent.Count);
            }
        }

        return (ColumnType.Str(), $"{sourceDescription} were not uniformly numeric or date-formatted, or an error value was present.", 0);
    }

    private static int FractionalDigits(double value)
    {
        decimal d;
        try
        {
            d = (decimal)value;
        }
        catch (OverflowException)
        {
            return 0;
        }
        string s = d.ToString(CultureInfo.InvariantCulture);
        int dot = s.IndexOf('.');
        return dot < 0 ? 0 : s.Length - dot - 1;
    }

    private static FieldValue FormatAsField(XLCellValue value, ColumnType type)
    {
        if (value.IsBlank)
        {
            return FieldValue.Missing;
        }

        // task023/D25 B1: only reachable when InferType actually took the empty-string rescue for
        // this column (int inference never otherwise coexists with an empty-string cell) -- an
        // empty string cannot be an int (C7 §3.1 gives int no way to carry an empty field), and
        // "0" would silently invent a value that was never there, so missing is the only honest
        // choice left once the column has already committed to int over str.
        if (type.Kind == ColumnTypeKind.Int && value.Type == XLDataType.Text && value.GetText().Length == 0)
        {
            return FieldValue.Missing;
        }

        return type.Kind switch
        {
            ColumnTypeKind.Int => FieldValue.Of(((long)Math.Round(NumberOf(value), MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture)),
            ColumnTypeKind.Fixed => FieldValue.Of(FixedPointRounding.Format(NumberOf(value), type.FixedDigits)),
            ColumnTypeKind.Date => FieldValue.Of(value.IsDateTime ? DateOnly.FromDateTime(value.GetDateTime()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : TextOf(value)),
            ColumnTypeKind.Enum => FieldValue.Of(TextOf(value)),
            _ => FieldValue.Of(TextOf(value)),
        };
    }

    private static double NumberOf(XLCellValue value) => value.IsNumber ? value.GetNumber() : 0;

    private static string TextOf(XLCellValue value) => value.Type switch
    {
        XLDataType.Text => value.GetText(),
        XLDataType.Number => value.GetNumber().ToString("R", CultureInfo.InvariantCulture),
        XLDataType.DateTime => DateOnly.FromDateTime(value.GetDateTime()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        XLDataType.Boolean => value.GetBoolean() ? "TRUE" : "FALSE",
        XLDataType.Error => value.GetError().ToString(),
        _ => string.Empty,
    };

    // ---- data validation -> enum (A3) --------------------------------------------------------

    /// <summary>task029/D31 A1 (R20): the one place a real, foreign workbook's own data-validation
    /// rule is read -- and the one place root's "import は不完全な入力シートで失敗しない" promise
    /// was actually being broken (R20's exception had no location and no --help contradiction to
    /// point at; it just crashed). Everything <see cref="TryResolveEnumCore"/> can throw, of any
    /// kind -- <see cref="NullReferenceException"/> included, since ClosedXML does not document
    /// which exception a malformed or foreign data-validation range may raise -- is caught here and
    /// turned into exactly the same "could not be read" report A2 already has a mouth for (root's
    /// "報告の口は既にある。新しい流儀を作らない").</summary>
    private static (ColumnType? Type, string? Reason, ImportLoss? Loss) TryResolveEnum(
        IXLWorksheet ws, IXLCell[] dataCells, IReadOnlyList<XLCellValue> values, XLWorkbook workbook, string columnName)
    {
        try
        {
            return TryResolveEnumCore(ws, dataCells, values, workbook, columnName);
        }
        catch (Exception)
        {
            return (null, null, new ImportLoss(ImportLossKind.UnreadableDataValidation, ws.Name, columnName,
                $"column '{columnName}' has a data-validation input rule that could not be read; kept as the type inferred from its values instead.",
                "declare enum(...) by hand in the .c7 if the intended value set is known.", "unreadable data-validation list"));
        }
    }

    private static (ColumnType? Type, string? Reason, ImportLoss? Loss) TryResolveEnumCore(
        IXLWorksheet ws, IXLCell[] dataCells, IReadOnlyList<XLCellValue> values, XLWorkbook workbook, string columnName)
    {
        IXLDataValidation? dv = ws.DataValidations.FirstOrDefault(d =>
            d.AllowedValues == XLAllowedValues.List &&
            d.Ranges.Any(r => dataCells.Any(r.Contains)));
        if (dv is null)
        {
            return (null, null, null);
        }

        IReadOnlyList<string>? candidateValues = ResolveDataValidationListValues(ws, dv, workbook);
        if (candidateValues is null || candidateValues.Count == 0)
        {
            return (null, null, new ImportLoss(ImportLossKind.UnreadableDataValidation, ws.Name, columnName,
                $"column '{columnName}' has a data-validation input rule ('{dv.Value}') that could not be read as a literal list; kept as the type inferred from its values instead.",
                "declare enum(...) by hand in the .c7 if the intended value set is known.", "unreadable data-validation list"));
        }

        var distinctOrdered = candidateValues.Distinct(StringComparer.Ordinal).ToList();

        // task029/D31 A4/A5: a data-validation list whose every declared choice is a whole number
        // becomes int, not enum -- the column this decorates is typically compared against a
        // genuinely numeric column elsewhere (root's measured case: XLOOKUP), and a string-backed
        // enum would reintroduce exactly the kind of type mismatch R17 already found. The fixed
        // set of choices itself is real information and is not silently thrown away -- it is named
        // in the reason text below, which always surfaces in the "Inferred column types" section
        // of the report (root's "失うもの...は報告に書いて渡す").
        if (distinctOrdered.All(IsPlainInteger))
        {
            string reason = $"column '{columnName}' has a data-validation list ({string.Join(",", distinctOrdered)}) whose every declared choice is a whole number, so it was inferred as int rather than enum(...) -- comparable with the numeric column(s) it is matched against elsewhere. The fixed set of {distinctOrdered.Count} choice(s) itself is not preserved (declare enum(...) by hand in the .c7 instead, if that is what is wanted).";
            return (ColumnType.Int(), reason, null);
        }

        foreach (string v in distinctOrdered)
        {
            if (v.Length == 0 || v.IndexOfAny(new[] { ',', '\t', '\n', '\r', '"' }) >= 0)
            {
                return (null, null, new ImportLoss(ImportLossKind.UnreadableDataValidation, ws.Name, columnName,
                    $"column '{columnName}' has a data-validation list containing a value C7 cannot represent as enum(...) (empty, or containing a comma/tab/newline/quote); kept as the type inferred from its values instead.",
                    "declare enum(...) by hand in the .c7, excluding or rewriting the offending value, if desired.", "unreadable data-validation list"));
            }
        }

        var allowedSet = new HashSet<string>(distinctOrdered, StringComparer.Ordinal);
        foreach (XLCellValue v in values)
        {
            if (v.IsBlank)
            {
                continue;
            }
            string text = TextOf(v).Trim();
            if (!allowedSet.Contains(text))
            {
                return (null, null, new ImportLoss(ImportLossKind.UnreadableDataValidation, ws.Name, columnName,
                    $"column '{columnName}' has a data-validation list ({string.Join(",", distinctOrdered)}) that does not cover an actual value ('{text}') found in the data; kept as the type inferred from its values instead.",
                    "declare enum(...) by hand in the .c7 with a value set that covers the actual data, if desired.", "unreadable data-validation list"));
            }
        }

        return (ColumnType.Enum(distinctOrdered), $"column '{columnName}' carries the source file's own data-validation list.", null);
    }

    /// <summary>Whether <paramref name="s"/> is exactly a whole number's text form (optional
    /// leading sign, digits only -- no decimal point, so "1.0" is not one) -- task029/D31 A4/A5's
    /// dividing line between int and enum for a data-validation list's own declared choices.</summary>
    private static bool IsPlainInteger(string s) =>
        long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);

    /// <summary>Reads a data-validation list's literal values (measured 2026-09-09, D10.A3): a
    /// same-sheet or cross-sheet <em>literal</em> list (<c>dv.Value</c> with no '!') splits
    /// directly on comma; a <em>range-reference</em> list is resolved by reading that range's used
    /// cells back out of the workbook -- also confirmed readable by measurement.
    ///
    /// ★ task029/D31 A1/A6 (R20): <c>dv.Value</c> for a range-reference list does not always carry
    /// a <c>Sheet!</c> qualifier -- Excel never writes one for a source range on the *same* sheet
    /// as the validated cells (R20's real shape: <c>$G$6:$G$11</c>, not <c>S!$G$6:$G$11</c>).
    /// Measured: <c>workbook.Range(...)</c> requires a sheet-qualified address and throws
    /// <see cref="NullReferenceException"/> -- not any of the exception types this used to
    /// catch -- on a bare, unqualified one; that was R20's actual crash. A same-sheet address is
    /// now resolved through the validated cells' *own* sheet instead, which actually reads it
    /// rather than throwing; a sheet-qualified address (A6's cross-sheet case) still goes through
    /// <c>workbook.Range(...)</c>, unchanged. Returns null when nothing applies (unresolvable
    /// range, or a non-List allowed-values kind already filtered by the caller) -- <em>any</em>
    /// exception here means "could not read", caught broadly on purpose (A1: "どんな例外も").</summary>
    private static IReadOnlyList<string>? ResolveDataValidationListValues(IXLWorksheet ws, IXLDataValidation dv, XLWorkbook workbook)
    {
        string raw = dv.Value;
        if (raw.IndexOf('!') < 0 && raw.IndexOf(':') < 0)
        {
            return raw.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        }

        try
        {
            IXLRange range = raw.IndexOf('!') < 0 ? ws.Range(raw) : workbook.Range(raw);
            return range.CellsUsed().Select(c => c.GetString().Trim()).Where(s => s.Length > 0).ToList();
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- key selection (A6) -----------------------------------------------------------------

    /// <summary>D10.4's original order, unchanged: auto-detection (leftmost uniquely-valued
    /// column) always wins over an explicit key, and only falls back to it when no column
    /// qualifies on its own -- this is the *bare*, all-sheets form's back-compat path (task016
    /// B3), so it must keep behaving exactly as it did before B1's sheet-qualified form
    /// existed. Returns an empty array (with <paramref name="fallbackReason"/> set) when neither
    /// resolves -- the caller falls back to a grid section for that case, same as before.</summary>
    private static int[] FindKeyColumns(ColumnPlan[] plans, string? explicitKeyColumn, out string? fallbackReason)
    {
        for (int c = 0; c < plans.Length; c++)
        {
            if (plans[c].Formula is not null)
            {
                continue;
            }
            if (IsUniqueNonMissing(plans[c].BodyValues))
            {
                fallbackReason = null;
                return new[] { c };
            }
        }

        if (explicitKeyColumn is not null)
        {
            int[] resolved = ResolveExplicitKeyColumns(plans, new[] { explicitKeyColumn }, out string? explicitReason);
            fallbackReason = resolved.Length == 0 ? $"--key '{explicitKeyColumn}' {explicitReason}" : null;
            return resolved;
        }

        fallbackReason = null;
        return Array.Empty<int>();
    }

    /// <summary>task016 B1: resolves an explicit key -- one column or, for a sheet-qualified
    /// <c>--key</c>, a composite (<paramref name="explicitKeyColumns"/> in order) -- with no
    /// auto-detection involved. Unlike <see cref="FindKeyColumns"/>, this is also the path B5
    /// uses to fail hard rather than fall back to a grid section: the caller decides which
    /// behavior an empty result means.</summary>
    private static int[] ResolveExplicitKeyColumns(ColumnPlan[] plans, IReadOnlyList<string> explicitKeyColumns, out string? fallbackReason)
    {
        var indices = new List<int>(explicitKeyColumns.Count);
        foreach (string columnName in explicitKeyColumns)
        {
            int idx = Array.FindIndex(plans, p => string.Equals(p.Name, columnName, StringComparison.Ordinal));
            if (idx < 0)
            {
                fallbackReason = $"does not name a column in this sheet ('{columnName}').";
                return Array.Empty<int>();
            }
            if (plans[idx].Formula is not null)
            {
                fallbackReason = $"names a column that is entirely formula-driven, so it has no literal value to key by ('{columnName}').";
                return Array.Empty<int>();
            }
            indices.Add(idx);
        }

        if (!IsUniqueNonMissingComposite(plans, indices))
        {
            fallbackReason = $"does not have a unique, non-missing combination of values in every row ({string.Join(",", explicitKeyColumns)}).";
            return Array.Empty<int>();
        }

        fallbackReason = null;
        return indices.ToArray();
    }

    private static bool IsUniqueNonMissing(FieldValue[] values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (FieldValue v in values)
        {
            if (v.IsMissing)
            {
                return false;
            }
            if (!seen.Add(v.Text))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Composite-key uniqueness (task016 B1): a row qualifies only when *every* named
    /// column has a non-missing value there, and the joined combination is unique across rows.
    /// U+0001 mirrors <c>RowKeying.Token</c>'s separator (Tsheet.Core) -- an arbitrary control
    /// character outside C7's escape vocabulary, chosen only to make an accidental collision
    /// between adjacent columns' text extremely unlikely; not shared code since this operates on
    /// <see cref="ColumnPlan.BodyValues"/> (import's own in-progress model), not a parsed
    /// <c>TsheetRow</c>.</summary>
    private static bool IsUniqueNonMissingComposite(ColumnPlan[] plans, IReadOnlyList<int> columnIndices)
    {
        int rowCount = plans[columnIndices[0]].BodyValues.Length;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int r = 0; r < rowCount; r++)
        {
            var parts = new string[columnIndices.Count];
            for (int i = 0; i < columnIndices.Count; i++)
            {
                FieldValue v = plans[columnIndices[i]].BodyValues[r];
                if (v.IsMissing)
                {
                    return false;
                }
                parts[i] = v.Text;
            }
            if (!seen.Add(string.Join('\u0001', parts)))
            {
                return false;
            }
        }
        return true;
    }

    // ---- text emission -----------------------------------------------------------------------

    private static string BuildTableSection(string sheetName, ColumnPlan[] plans, int[] keyColumnIndices, int rowCount)
    {
        var columnSpecs = plans.Select(p => new ColumnSpec(p.Name, p.Type.ToSpec(), p.Formula)).ToList();
        var fm = new SectionFrontMatter(C7Version, sheetName, "table", ModeExplicit: true,
            Key: keyColumnIndices.Select(i => plans[i].Name).ToArray(), Columns: columnSpecs, NamedRangesRaw: null, ValidationsRaw: null);

        var lines = new List<string> { "---" };
        lines.AddRange(FrontMatterWriter.Write(fm));
        lines.Add("---");
        lines.Add(string.Join('\t', plans.Select(p => p.Name)));
        for (int r = 0; r < rowCount; r++)
        {
            var row = new FieldValue[plans.Length];
            for (int c = 0; c < plans.Length; c++)
            {
                row[c] = plans[c].BodyValues[r];
            }
            lines.Add(RowEscaping.EncodeRow(row));
        }
        return string.Join('\n', lines) + "\n";
    }

    private static string? BuildExceptionsSectionIfAny(string sheetName, ColumnPlan[] plans, int[] keyColumnIndices, int rowCount)
    {
        var entries = new List<(int Row, string Column, string Formula)>();
        foreach (ColumnPlan plan in plans)
        {
            foreach ((int row, string formula) in plan.ExceptionFormulasByRow)
            {
                entries.Add((row, plan.Name, formula));
            }
        }
        if (entries.Count == 0)
        {
            return null;
        }

        // C7 §7.1: "ヘッダ = 対象表の key 列名(順序そのまま) + column + formula + note" -- one
        // field per key column, in the table's own key order (composite keys, task016 B1).
        FieldValue[][] keyValuesByColumn = keyColumnIndices.Select(i => plans[i].BodyValues).ToArray();
        IReadOnlyList<string> keyColumnNames = keyColumnIndices.Select(i => plans[i].Name).ToList();

        var fm = new SectionFrontMatter(C7Version, sheetName, "exceptions", ModeExplicit: true,
            Key: null, Columns: null, NamedRangesRaw: null, ValidationsRaw: null);

        var lines = new List<string> { "---" };
        lines.AddRange(FrontMatterWriter.Write(fm));
        lines.Add("---");
        lines.Add(string.Join('\t', keyColumnNames.Concat(new[] { "column", "formula", "note" })));
        foreach ((int row, string column, string formula) in entries.OrderBy(e => e.Row).ThenBy(e => e.Column, StringComparer.Ordinal))
        {
            IEnumerable<FieldValue> keyFields = keyValuesByColumn.Select(kv => kv[row]);
            var fields = keyFields.Concat(new[] { FieldValue.Of(column), FieldValue.Of(formula), FieldValue.Missing }).ToArray();
            lines.Add(RowEscaping.EncodeRow(fields));
        }
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>C7 §7.2's "1セル1行" grid body, capturing every used cell verbatim (address,
    /// literal value, or formula with its leading '='). This is not the allow-list-checked,
    /// structured-reference path a table section's formula uses -- grid content is never read back
    /// by the importer that consumes C7 (C7 §7.2), so it is captured as-is rather than validated.</summary>
    private static string BuildGridSection(IXLWorksheet ws, IReadOnlyList<IXLCell> cellsUsed)
    {
        var fm = new SectionFrontMatter(C7Version, ws.Name, "grid", ModeExplicit: true,
            Key: null, Columns: null, NamedRangesRaw: null, ValidationsRaw: null);

        var lines = new List<string> { "---" };
        lines.AddRange(FrontMatterWriter.Write(fm));
        lines.Add("---");
        foreach (IXLCell cell in cellsUsed.OrderBy(c => c.Address.RowNumber).ThenBy(c => c.Address.ColumnNumber))
        {
            string address = cell.Address.ToString() ?? throw new InvalidOperationException("cell address had no text form.");
            FieldValue valueField;
            FieldValue formulaField;
            if (cell.HasFormula)
            {
                valueField = FieldValue.Of(string.Empty);
                formulaField = FieldValue.Of("=" + XlfnPrefix.Strip(cell.FormulaA1));
            }
            else
            {
                if (cell.IsEmpty())
                {
                    continue;
                }
                valueField = FieldValue.Of(TextOf(cell.Value));
                formulaField = FieldValue.Of(string.Empty);
            }
            lines.Add(RowEscaping.EncodeRow(new[] { FieldValue.Of(address), valueField, formulaField }));
        }
        return string.Join('\n', lines) + "\n";
    }

    // ---- appearance / structure not carried (B4) ---------------------------------------------

    /// <summary>★ Charts are the one thing in D10's B4 list that ClosedXML 0.105.1 does not expose
    /// on the object model at all (unlike pivot tables and pictures), so a workbook full of charts
    /// would have been dropped in silence -- exactly what root's one line forbids. They are found
    /// instead by looking at the xlsx package itself: a chart is always its own
    /// <c>xl/charts/chart*.xml</c> part. Counting parts is coarser than naming the sheet each chart
    /// sits on (that would mean walking drawing relationships), but it is honest about what is
    /// there, and "we cannot say which sheet" is itself written into the report rather than hidden.</summary>
    private static void ReportCharts(byte[] xlsxBytes, List<ImportLoss> losses)
    {
        int chartCount;
        try
        {
            using var archive = new ZipArchive(new MemoryStream(xlsxBytes), ZipArchiveMode.Read);
            chartCount = archive.Entries.Count(e =>
                e.FullName.StartsWith("xl/charts/chart", StringComparison.Ordinal) &&
                e.FullName.EndsWith(".xml", StringComparison.Ordinal));
        }
        catch (InvalidDataException)
        {
            // ClosedXML already opened this workbook, so the package is readable; if the raw zip
            // read still fails, say we could not look rather than implying there were no charts.
            losses.Add(new ImportLoss(ImportLossKind.ChartPivotOrImage, "(workbook)", null,
                "could not inspect the xlsx package for charts; whether this workbook contains charts is unknown.",
                "open the source workbook and check for charts by hand.", "chart (unknown)"));
            return;
        }

        if (chartCount > 0)
        {
            losses.Add(new ImportLoss(ImportLossKind.ChartPivotOrImage, "(workbook)", null,
                $"{chartCount} chart(s) are not carried over (no C7 representation); the sheet each chart sits on is not resolved.",
                "keep the original xlsx if the charts still matter -- tsheet will not regenerate them.", "chart"));
        }
    }

    /// <summary>Layout-independent appearance losses only (task035 D35 C9, task036 D36): merged
    /// cells, conditional formatting, hidden rows/columns, comments, pivot tables, pictures --
    /// none of these has any <c>.c7layout</c> representation, so they are always reported as
    /// dropped, for every sheet, table or grid alike. Column width, row height, fill color, font
    /// color, and (task036) bold/italic/underline/strike/size/fontname/border moved out to
    /// <see cref="ReportWidthAndFillLosses"/> (grid-fallback sheets only) and
    /// <see cref="XlsxLayoutImportBuilder"/> (table sheets, where they are carried into the
    /// layout file instead of dropped).</summary>
    private static void ReportAppearance(IXLWorksheet ws, List<ImportLoss> losses)
    {
        foreach (IXLRange range in ws.MergedRanges)
        {
            losses.Add(new ImportLoss(ImportLossKind.MergedCell, ws.Name, range.RangeAddress.ToString(),
                "merged cell range is not carried over (C7 does not store layout).", null, "merged cell"));
        }

        foreach (IXLConditionalFormat cf in ws.ConditionalFormats)
        {
            foreach (IXLRange range in cf.Ranges)
            {
                losses.Add(new ImportLoss(ImportLossKind.Appearance, ws.Name, range.RangeAddress.ToString(),
                    "conditional formatting rule is not carried over (C7 does not store formatting).", null, "conditional formatting"));
            }
        }

        foreach (IXLColumn col in ws.Columns())
        {
            if (col.IsHidden)
            {
                losses.Add(new ImportLoss(ImportLossKind.HiddenRowOrColumn, ws.Name, col.ColumnLetter(),
                    "column is hidden in the source file; hidden state is not carried over.", null, "hidden column"));
            }
        }

        foreach (IXLRow row in ws.Rows())
        {
            if (row.IsHidden)
            {
                losses.Add(new ImportLoss(ImportLossKind.HiddenRowOrColumn, ws.Name, row.RowNumber().ToString(CultureInfo.InvariantCulture),
                    "row is hidden in the source file; hidden state is not carried over.", null, "hidden row"));
            }
        }

        IXLRange? used = ws.RangeUsed();
        if (used is not null)
        {
            foreach (IXLCell cell in used.CellsUsed())
            {
                if (cell.HasComment)
                {
                    losses.Add(new ImportLoss(ImportLossKind.Comment, ws.Name, cell.Address.ToString(),
                        "cell comment is not carried over (comments have no C7 representation).", null, "comment"));
                }
            }
        }

        int pivotCount = ws.PivotTables.Count();
        if (pivotCount > 0)
        {
            losses.Add(new ImportLoss(ImportLossKind.ChartPivotOrImage, ws.Name, null,
                $"{pivotCount} pivot table(s) are not carried over (no C7 representation).", null, "pivot table"));
        }
        int pictureCount = ws.Pictures.Count();
        if (pictureCount > 0)
        {
            losses.Add(new ImportLoss(ImportLossKind.ChartPivotOrImage, ws.Name, null,
                $"{pictureCount} picture(s)/image(s) are not carried over (no C7 representation).", null, "picture/image"));
        }
    }

    /// <summary>task035 D35 C9/A9: a sheet that falls back to a grid section has no layout
    /// representation at all (layout-format.md A9 excludes grid sections outright), so unlike a
    /// table sheet, its column width and cell fill color are simply dropped -- reported the same
    /// way every other un-carried appearance detail already is.</summary>
    private static void ReportWidthAndFillLosses(IXLWorksheet ws, List<ImportLoss> losses)
    {
        IXLRange? appearanceRange = ws.RangeUsed();
        int appearanceFirstCol = appearanceRange?.RangeAddress.FirstAddress.ColumnNumber ?? 1;
        int appearanceLastCol = appearanceRange?.RangeAddress.LastAddress.ColumnNumber ?? 0;
        foreach (IXLColumn col in ws.Columns())
        {
            if (col.ColumnNumber() < appearanceFirstCol || col.ColumnNumber() > appearanceLastCol)
            {
                continue;
            }
            if (col.Width != ws.ColumnWidth)
            {
                losses.Add(new ImportLoss(ImportLossKind.Appearance, ws.Name, col.ColumnLetter(),
                    $"column width ({col.Width}) is not carried over (sheet has no layout representation; C7 §7.2/layout-format.md A9).", null, "column width"));
            }
        }

        if (appearanceRange is not null)
        {
            foreach (IXLCell cell in appearanceRange.CellsUsed())
            {
                if (cell.Style.Fill.PatternType != XLFillPatternValues.None)
                {
                    losses.Add(new ImportLoss(ImportLossKind.Appearance, ws.Name, cell.Address.ToString(),
                        "cell fill color is not carried over (sheet has no layout representation; C7 §7.2/layout-format.md A9).", null, "fill color"));
                }
                // task036: bold is the one style attribute a grid-fallback sheet still has no
                // representation for (A9 excludes grid sections outright, same as fill/width above).
                if (cell.Style.Font.Bold)
                {
                    losses.Add(new ImportLoss(ImportLossKind.Appearance, ws.Name, cell.Address.ToString(),
                        "bold font is not carried over (sheet has no layout representation; C7 §7.2/layout-format.md A9).", null, "bold font"));
                }
            }
        }
    }
}
