using System.Globalization;
using System.Xml.Linq;
using ClosedXML.Excel;
using Tsheet.Core;
using Tsheet.Formula;

namespace Tsheet.Xlsx;

/// <summary>
/// Reads an xlsx workbook back into C7 text (C7 §10's "xlsx → 編集 → テキスト" half; task005b2).
/// This is the return half of <see cref="XlsxGenerator"/> (task005b1's "テキスト → xlsx"), not a
/// standalone xlsx importer: an xlsx alone cannot carry everything a C7 file needs (front-matter
/// text, an exception entry's <c>note</c>, a grid section's exact bytes -- none of that is
/// written to the workbook by <see cref="XlsxGenerator"/> in the first place, C7 §1's "動かさない
/// 線"), so <paramref name="original"/> -- the same document <see cref="XlsxGenerator.Generate"/>
/// was called on -- supplies everything the xlsx cannot. Only what a spreadsheet edit can
/// actually change (a data cell's value; the row set itself, C7 §10.1; in principle a formula
/// cell's formula) is re-read from <paramref name="xlsxBytes"/>.
///
/// C7 §10.1 (D13, v1.4): the table body is reconciled by *key*, not by position -- this reader
/// used to walk <c>original.Rows.Count</c> rows starting at the original's own row numbers, which
/// silently dropped an appended row, silently dropped the original last row on an insert, and
/// left an all-<c>\N</c> row behind on a delete (all exit 0). It now reads the xlsx's actual used
/// rows and matches them to <paramref name="original"/> by key; see <see cref="ReadBack"/>.
/// </summary>
public static class XlsxReader
{
    /// <summary>C7 §5.4: not bit-for-bit (D7 -- ClosedXML's own evaluator returns things like
    /// 4.140000000000001 for values a hand computation would call 4.14), matching the tolerance
    /// GenerationTests already relies on for the same comparison's other half.</summary>
    private const double RelativeTolerance = 1e-9;

    /// <summary>C7 §10's contract-violation error location marker for a failure that is not
    /// scoped to any one sheet (the fingerprint check, C7 §10.2) -- mirrors DocumentParser's own
    /// use of <c>"(file)"</c> for whole-file failures.</summary>
    private const string FileLevelSheet = "(file)";

    /// <summary>C7 §10.2 v1.6 (D24, task022): <paramref name="sessionFingerprints"/> is the calling
    /// session's own lineage of fingerprints -- every text this same editing session has itself
    /// produced or started from (task022 A1/A6). Null (the default) means "no session at all",
    /// which is exactly what a standalone <c>absorb</c> has: its lineage is the one fingerprint of
    /// the text it is being run against right now, so the check falls back to the pre-v1.6
    /// "embedded fingerprint must equal the current text's" behavior (task022 A5).
    /// ★(依頼 2026-09-24): <paramref name="notKept"/>, when given, collects every edit
    /// the xlsx carries that this read-back could not keep (<see cref="NotKeptEdit"/>) -- never a
    /// failure by itself; the caller decides how to say it.</summary>
    public static TsheetReadResult ReadBack(TsheetReadResult original, byte[] xlsxBytes, bool force = false, IReadOnlySet<string>? sessionFingerprints = null, List<NotKeptEdit>? notKept = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(xlsxBytes);
        if (!original.Ok)
        {
            throw new ArgumentException(
                "Cannot read back an xlsx against a C7 document with read errors: " + string.Join("; ", original.Errors.Select(e => e.Message)),
                nameof(original));
        }

        using var workbook = new XLWorkbook(new MemoryStream(xlsxBytes));

        // C7 §10.2 (D14, v1.4; extended v1.6/D24): before reconciling anything, make sure this
        // xlsx was actually generated from a text this session recognizes -- an old xlsx silently
        // winning over newer text edits is the exact accident task013 was opened for; task022 only
        // widened "the text" from one fingerprint to this session's own lineage of them.
        if (!force)
        {
            TsheetError? fingerprintError = CheckFingerprint(workbook, original, sessionFingerprints);
            if (fingerprintError is not null)
            {
                return original.WithExtraErrors(new[] { fingerprintError });
            }
        }

        var newRowsBySheet = new Dictionary<string, IReadOnlyList<FieldValue[]>>();
        var newExceptionEntriesBySheet = new Dictionary<string, IReadOnlyList<TsheetExceptionEntry>>();
        var evaluationErrors = new List<TsheetError>();

        // (sheet, cellRef) -> the cached value the xlsx had *before* this method recalculates
        // anything. Captured from raw XML, not IXLCell.CachedValue: measured 2026-09-09 that
        // XLWorkbook.RecalculateAllFormulas() overwrites CachedValue in place once it runs, so an
        // object-model read taken after recalculation can no longer see what "Excel left behind"
        // (C7 §5.4) -- only the untouched raw XML still can.
        var pristineNumeric = new Dictionary<(string Sheet, string CellRef), double>();
        var pristineText = new Dictionary<(string Sheet, string CellRef), string>();
        var formulaCellsToVerify = new List<(string Sheet, string CellRef, string? RowKeyDisplay, string Column)>();

        // C7 §5.4 (task019 B1): every table-sheet cell that carries a <c>&lt;f&gt;</c> element at
        // all, regardless of whether it also has a cached value -- captured so that if ClosedXML's
        // parser later throws while building its recalculation dependency graph (below), the
        // exception's own formula text (the only thing it carries; ClosedXML gives back no
        // sheet/cell) can be matched back to a sheet and cell.
        var allFormulaCellsForErrorLocating = new List<(string Sheet, string CellRef, string? RowKeyDisplay, string Column, string FormulaText)>();

        // C7 §5.1 (v1.3, D12/task012 C1): an exception entry's override formula may reference
        // another section, so folding a cell's A1 text back to a structured reference (below) may
        // need every section's TableContext, not just the one being read back. C7 §10.1 (v1.4):
        // a section's row extent is now read from the *actual* xlsx, not from
        // original.Rows.Count, since a row insertion/deletion/append changes it.
        //
        // ★ task014 E1: each TableContext is built from where its declared columns *actually* sit
        // in the xlsx header row, not from the assumption that column i sits at sheet column i+1
        // in declaration order. That assumption used to silently break the moment a person
        // reordered columns directly in the spreadsheet: RegenerateExceptionFormulas (below) would
        // still fold a cell reference back to whichever column *name* the declaration order says
        // belongs there, not whichever column *actually* holds that data now -- a formula that
        // re-parses cleanly (so nothing fails) but quietly means something different (task014 E).
        // ★ E2: if the declared columns no longer occupy one contiguous block in the xlsx (e.g. an
        // undeclared column now sits between two of them), there is no single contiguous
        // TableContext that can describe the layout -- this fails loudly and names the sheet
        // instead of building one anyway from a guessed order.
        // C7 §10.1 (A1-A5, D13 追補/task016): a formula-column cell in a row the xlsx never had
        // before (an appended row) is treated differently from one in a row that already existed
        // -- "already existed" is answered from the *original* document's own keys, captured once
        // here (before any xlsx row is read) using the same '|'-joined token format the rest of
        // this file already uses for key matching (EntryKeyToken, newKeyTokens below).
        // C7 §10.3 (v1.7, R23): keyed by the same token, this also carries the original *row*
        // (not just its key) so a data cell missing from the xlsx can be compared against what
        // that same (key, column) was in the original text -- see the restore check below.
        var originalRowsByKeyTokenBySheet = new Dictionary<string, Dictionary<string, TsheetRow>>(StringComparer.Ordinal);
        foreach (TsheetSheet origSheet in original.Sheets)
        {
            if (origSheet.Key.Count == 0)
            {
                continue;
            }
            var rowsByToken = new Dictionary<string, TsheetRow>(StringComparer.Ordinal);
            foreach (TsheetRow origRow in origSheet.Rows)
            {
                // C7 §6: `original` already parsed cleanly, so a key field here is never missing.
                rowsByToken[string.Join('|', origSheet.Key.Select(k => origRow.RawField(k).Text))] = origRow;
            }
            originalRowsByKeyTokenBySheet[origSheet.Name] = rowsByToken;
        }

        // C7 §10.3 (v1.7, R23): every (sheet, column) where a cell absent from the xlsx was read
        // back as an empty string instead of missing, and how many times -- reported (never
        // silently) once ReadBack finishes, via TsheetReadResult.WithRestoredEmptyStrings below.
        var restoredEmptyStringCounts = new Dictionary<(string Sheet, string Column), int>();

        var allTables = new Dictionary<string, TableContext>(StringComparer.Ordinal);
        var lastRowBySheet = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (TsheetSheet s in original.Sheets)
        {
            IXLWorksheet sws = workbook.Worksheet(s.Name);
            int sLastRow = sws.RangeUsed()?.LastRow().RowNumber() ?? 1;
            lastRowBySheet[s.Name] = sLastRow;
            if (sLastRow < 2)
            {
                continue; // no data rows left; nothing to expose as a full-column reference target.
            }

            int sLastCol = sws.RangeUsed()?.LastColumn().ColumnNumber() ?? s.Columns.Count;
            var sheetIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int c = 1; c <= sLastCol; c++)
            {
                string name = sws.Cell(1, c).GetString();
                if (name.Length > 0)
                {
                    sheetIndexByName[name] = c;
                }
            }

            var positions = new List<(string Name, int Position)>(s.Columns.Count);
            bool allDeclaredPresent = true;
            foreach (TsheetColumn col in s.Columns)
            {
                if (!sheetIndexByName.TryGetValue(col.Name, out int idx))
                {
                    // A missing declared column already fails the whole read below (the per-sheet
                    // loop's own "missing declared column" check); nothing useful to build here.
                    allDeclaredPresent = false;
                    break;
                }
                positions.Add((col.Name, idx));
            }
            if (!allDeclaredPresent)
            {
                continue;
            }

            positions.Sort((a, b) => a.Position.CompareTo(b.Position));
            bool contiguous = true;
            for (int i = 1; i < positions.Count; i++)
            {
                if (positions[i].Position != positions[i - 1].Position + 1)
                {
                    contiguous = false;
                    break;
                }
            }
            if (!contiguous)
            {
                evaluationErrors.Add(new TsheetError(s.Name, null, null, null, TsheetErrorKind.Contract,
                    $"Sheet '{s.Name}''s declared columns no longer occupy a contiguous block in the xlsx header row (an undeclared column may have been inserted between them); cannot safely fold any formula on this sheet back to a structured reference (C7 §5.1, §10.1). Move the declared columns back together, or declare the extra column."));
                continue;
            }

            allTables[s.Name] = new TableContext(
                tableName: s.Name,
                columns: positions.Select(p => p.Name).ToArray(),
                firstColumnIndex: positions[0].Position,
                firstDataRow: 2,
                lastDataRow: sLastRow);
        }

        // ★(依頼 2026-09-24): what the spreadsheet carries that the text and the layout
        // file cannot -- looked for only when the caller asked (notKept), and never a failure.
        XlsxNotKeptEdits.AlignedXfs alignedXfs = notKept is null ? XlsxNotKeptEdits.AlignedXfs.None : XlsxNotKeptEdits.AlignedCellXfs(xlsxBytes);
        if (notKept is not null)
        {
            XlsxNotKeptEdits.ExtraSheets(workbook, original, notKept);
        }

        foreach (TsheetSheet sheet in original.Sheets)
        {
            IXLWorksheet ws = workbook.Worksheet(sheet.Name);
            XDocument sheetXml = XlsxPackage.WorksheetXmlBySheetName(xlsxBytes, sheet.Name);
            if (notKept is not null)
            {
                XlsxNotKeptEdits.Layout(xlsxBytes, ws, sheetXml, alignedXfs, notKept);
            }
            Dictionary<string, XElement> cellsByRef = XlsxPackage.IndexCellsByRef(sheetXml);
            // ★(task035 受理時): D35 のレイアウト(塗り・文字色)を当てると、値の無いセルにも
            // 書式だけの <c s=".."/> ができる。「<c> が無い = \N」(C7 §3.1)をそのまま読むと、無編集の
            // 往復で \N が空文字列に化け、int 列などで読み戻しが落ちた(実データ 3 冊中 2 冊で実測)。
            // ∴ 値(<v>/<is>)も式(<f>)も持たない <c> は「何も書かれていない」として数えない。
            foreach (string styleOnlyRef in cellsByRef
                .Where(kv => kv.Value.Element(XlsxPackage.Main + "v") is null
                    && kv.Value.Element(XlsxPackage.Main + "is") is null
                    && kv.Value.Element(XlsxPackage.Main + "f") is null)
                .Select(kv => kv.Key).ToList())
            {
                cellsByRef.Remove(styleOnlyRef);
            }

            int lastRow = lastRowBySheet[sheet.Name];
            int lastCol = ws.RangeUsed()?.LastColumn().ColumnNumber() ?? sheet.Columns.Count;

            // C7 §10.1: cells are looked up by the *name* a column has in the xlsx's own header
            // row, not by the position it had when the xlsx was generated -- a column can only
            // have moved if a person edited the header, and D1/D2 below decide what that means.
            var xlsxColIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int c = 1; c <= lastCol; c++)
            {
                string name = ws.Cell(1, c).GetString();
                if (name.Length > 0)
                {
                    xlsxColIndexByName[name] = c;
                }
            }

            bool missingDeclaredColumn = false;
            foreach (TsheetColumn col in sheet.Columns)
            {
                if (!xlsxColIndexByName.ContainsKey(col.Name))
                {
                    evaluationErrors.Add(new TsheetError(sheet.Name, null, null, col.Name, TsheetErrorKind.Contract,
                        $"Column '{col.Name}' is declared in the front matter but missing from the xlsx header row (C7 §10.1)."));
                    missingDeclaredColumn = true;
                }
            }

            // C7 §10.1 (D1/D2): a column the front matter never declared is fine to ignore *as
            // long as it carries no data* (a leftover empty header a person forgot to clear, D2)
            // -- but if it has data, silently dropping it on the floor is exactly the kind of
            // silent loss task013 exists to close, so it fails and names the column (D1).
            var declaredNames = new HashSet<string>(sheet.Columns.Select(c => c.Name), StringComparer.Ordinal);
            foreach ((string name, int idx) in xlsxColIndexByName)
            {
                if (declaredNames.Contains(name))
                {
                    continue;
                }
                bool hasData = false;
                for (int r = 2; r <= lastRow; r++)
                {
                    string probeRef = ws.Cell(r, idx).Address.ToString()!;
                    if (cellsByRef.ContainsKey(probeRef))
                    {
                        hasData = true;
                        break;
                    }
                }
                if (hasData)
                {
                    evaluationErrors.Add(new TsheetError(sheet.Name, null, null, name, TsheetErrorKind.Contract,
                        $"Column '{name}' has data in the xlsx but is not declared in the front matter's columns (C7 §10.1). Add it to the front matter before absorbing, or clear the column's data."));
                }
            }

            if (missingDeclaredColumn)
            {
                // Cells for this sheet cannot be safely located without every declared column's
                // xlsx position; the errors above already fail the whole read, so there is
                // nothing more to usefully collect for this sheet.
                continue;
            }

            var columnIndexByName = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int c = 0; c < sheet.Columns.Count; c++)
            {
                columnIndexByName[sheet.Columns[c].Name] = c;
            }
            int[] keyColIndex = sheet.Key.Select(k => columnIndexByName[k]).ToArray();

            // ★(依頼 2026-09-24): a formula-column cell whose (key, column) has an
            // exception entry with a formula is read back into that entry (RegenerateExceptionFormulas
            // below) -- every other formula-column cell must still hold the column's own formula, or
            // the change is silently lost.
            var exceptionFormulaCells = new HashSet<(string KeyToken, string Column)>();
            if (original.ExceptionSections.FirstOrDefault(e => e.TargetSheet == sheet.Name) is { } exceptionsHere)
            {
                foreach (TsheetExceptionEntry entry in exceptionsHere.Entries.Where(e => e.Formula is not null))
                {
                    exceptionFormulaCells.Add((EntryKeyToken(sheet, entry), entry.Column));
                }
            }
            allTables.TryGetValue(sheet.Name, out TableContext? tableForShape);

            var rows = new List<FieldValue[]>(Math.Max(0, lastRow - 1));
            var newKeyTokens = new HashSet<string>(StringComparer.Ordinal);
            var rowKeyTokenToSheetRow = new Dictionary<string, int>(StringComparer.Ordinal);

            // C7 §10.1 (D13): every row the xlsx actually has, in the xlsx's own order -- a row
            // this reader never saw in `original` is an addition, and a key from `original` that
            // never turns up here is a deletion (checked against exception entries below, A5).
            for (int sheetRow = 2; sheetRow <= lastRow; sheetRow++)
            {
                var fields = new FieldValue[sheet.Columns.Count];
                var formulaColsThisRow = new List<(TsheetColumn Col, string CellRef)>();
                var valueCellsWithFormula = new List<(TsheetColumn Col, string CellRef, int Index)>();

                for (int c = 0; c < sheet.Columns.Count; c++)
                {
                    TsheetColumn col = sheet.Columns[c];
                    int xlsxCol = xlsxColIndexByName[col.Name];
                    string cellRef = ws.Cell(sheetRow, xlsxCol).Address.ToString()!;

                    if (col.IsFormula)
                    {
                        // C7 §4: a formula column's cell is always an empty field -- the computed
                        // value never goes into the text, only into the §5.4 cross-check below.
                        fields[c] = FieldValue.Of(string.Empty);
                        formulaColsThisRow.Add((col, cellRef));
                        continue;
                    }

                    if (!cellsByRef.ContainsKey(cellRef))
                    {
                        // C7 §3.1: no <c> element at all means nothing was ever written here --
                        // missing (\N), distinct from a written empty string (which still has a
                        // <c> element, pointing at an empty shared string).
                        fields[c] = FieldValue.Missing;
                        continue;
                    }

                    fields[c] = ReadDataFieldValue(ws.Cell(sheetRow, xlsxCol), col.Type);
                    if (notKept is not null && cellsByRef[cellRef].Element(XlsxPackage.Main + "f") is not null)
                    {
                        valueCellsWithFormula.Add((col, cellRef, c));
                    }
                }

                string? rowKeyDisplay = null;
                // C7 §10.1 (A1-A5): true only when this row's key did not exist in the *original*
                // document -- i.e. a row a person added directly in the spreadsheet. A row whose
                // key is missing, or a sheet with no key at all, cannot be classified this way and
                // falls back to false (the pre-task016 strict behavior below), which is safe: a
                // missing key already fails the reparse independently (C7 §6), and a keyless
                // sheet has no notion of "added" to begin with.
                bool isAppendedRow = false;
                string? resolvedKeyToken = null;
                if (sheet.Key.Count > 0)
                {
                    rowKeyDisplay = string.Join(",", keyColIndex.Select(ki => fields[ki].IsMissing ? "\\N" : fields[ki].Text));
                    // C7 §6 (v1.4): a row whose key is missing here is left out of the "known
                    // keys" set -- it cannot be matched to an exception entry either way, and
                    // TableSectionParser's own missing-key check (B1) will fail the reparse below
                    // once this row lands in the rendered text.
                    bool rowKeyMissing = keyColIndex.Any(ki => fields[ki].IsMissing);
                    if (!rowKeyMissing)
                    {
                        string token = string.Join('|', keyColIndex.Select(ki => fields[ki].Text));
                        newKeyTokens.Add(token);
                        rowKeyTokenToSheetRow[token] = sheetRow;
                        resolvedKeyToken = token;
                        isAppendedRow = !(originalRowsByKeyTokenBySheet.TryGetValue(sheet.Name, out Dictionary<string, TsheetRow>? origRows) && origRows.ContainsKey(token));
                    }
                }

                foreach ((TsheetColumn col, string cellRef, int index) in valueCellsWithFormula)
                {
                    notKept!.Add(XlsxNotKeptEdits.FormulaInValueColumn(sheet.Name, rowKeyDisplay, col.Name, cellRef, FormulaText(ws, cellsByRef, cellRef), fields[index]));
                }

                // C7 §10.3 (v1.7, R23): a data cell the xlsx no longer has a <c> element for is
                // read as missing (\N) by default (C7 §3.1) -- UNLESS this exact row already
                // existed (not appended) and the original text already had an empty string at
                // this same (key, column). An editor that drops an empty-string cell on save
                // (measured: LibreOffice) must not be read as the person having cleared the
                // field. Only fires when the row's key resolved cleanly against the *original*
                // document -- an appended row (A2/A4) or an unresolved key has no original text
                // to compare against, so §3.1's plain default still applies to it.
                if (!isAppendedRow && resolvedKeyToken is not null
                    && originalRowsByKeyTokenBySheet.TryGetValue(sheet.Name, out Dictionary<string, TsheetRow>? originalRowsForSheet)
                    && originalRowsForSheet.TryGetValue(resolvedKeyToken, out TsheetRow? originalRow))
                {
                    for (int c = 0; c < sheet.Columns.Count; c++)
                    {
                        TsheetColumn col = sheet.Columns[c];
                        if (col.IsFormula || !fields[c].IsMissing)
                        {
                            // A7: a formula column never stores a value in the text (C7 §4), so it
                            // is never a candidate here. A non-missing field already has a real
                            // value from the xlsx and needs no restoring.
                            continue;
                        }

                        FieldValue originalField = originalRow.RawField(col.Name);
                        if (originalField.IsMissing || originalField.Text.Length != 0)
                        {
                            // A2: the original was itself \N, or a genuinely non-empty value the
                            // xlsx dropped for some other reason -- either way, still missing.
                            continue;
                        }

                        fields[c] = FieldValue.Of(string.Empty);
                        var restoredKey = (sheet.Name, col.Name);
                        restoredEmptyStringCounts[restoredKey] = restoredEmptyStringCounts.GetValueOrDefault(restoredKey) + 1;
                    }
                }

                foreach ((TsheetColumn col, string cellRef) in formulaColsThisRow)
                {
                    cellsByRef.TryGetValue(cellRef, out XElement? cellEl);
                    bool hasFormula = cellEl?.Element(XlsxPackage.Main + "f") is not null;
                    XElement? valueEl = cellEl?.Element(XlsxPackage.Main + "v");
                    bool hasCachedValue = valueEl is not null;

                    if (hasFormula)
                    {
                        allFormulaCellsForErrorLocating.Add(
                            (sheet.Name, cellRef, rowKeyDisplay, col.Name, cellEl!.Element(XlsxPackage.Main + "f")!.Value));

                        if (notKept is not null && tableForShape is not null
                            && !(resolvedKeyToken is not null && exceptionFormulaCells.Contains((resolvedKeyToken, col.Name))))
                        {
                            string actual = FormulaText(ws, cellsByRef, cellRef);
                            string? expected = TryExpandToA1(col.Formula!, tableForShape, sheetRow, allTables);
                            if (expected is not null && actual.Length > 0 && !XlsxNotKeptEdits.SameShape(actual, expected))
                            {
                                notKept.Add(XlsxNotKeptEdits.FormulaChanged(sheet.Name, rowKeyDisplay, col.Name, cellRef, actual, col.Formula!));
                            }
                        }
                    }

                    if (!hasFormula)
                    {
                        if (isAppendedRow)
                        {
                            if (!hasCachedValue)
                            {
                                // A1: an appended row's formula-column cell with neither a formula
                                // nor a value was never overridden -- a spreadsheet does not fill a
                                // formula into a plain range's new row by itself (this is the
                                // normal shape), so the column's own formula applies here instead.
                                // Not a failure, and nothing to cross-check against.
                                continue;
                            }

                            // A3: a literal value with no formula in an appended row -- a formula
                            // column's value is always computed, never typed (C7 §4), so this
                            // cannot be silently accepted as the row's value either.
                            evaluationErrors.Add(new TsheetError(sheet.Name, null, rowKeyDisplay, col.Name, TsheetErrorKind.Evaluation,
                                $"Formula cell {cellRef} in a newly added row has a value but no formula (C7 §10.1); a formula column's values are computed, not typed. Remove the value so the column's formula applies to this row, or fill in the formula if this row is meant to override it."));
                            continue;
                        }

                        // A4/A5: an existing row's formula cell no longer has a formula -- fail,
                        // but name the actual cause (the formula was removed) rather than reusing
                        // "no cached value", which C7 §5.4 reserves for a formula that is present
                        // but whose cached value is missing (a different failure).
                        evaluationErrors.Add(new TsheetError(sheet.Name, null, rowKeyDisplay, col.Name, TsheetErrorKind.Evaluation,
                            $"Formula cell {cellRef}'s formula was removed (C7 §10.1); a formula column's values are computed, not stored, so there is nothing left to read back. If you meant to change only this one cell, use an exception entry instead (C7 §7.1)."));
                        continue;
                    }

                    if (!hasCachedValue)
                    {
                        // A2/A5: the formula is present (copied down, or already existing), but
                        // was not evaluated before saving -- this is exactly what "no cached
                        // value" describes.
                        evaluationErrors.Add(new TsheetError(sheet.Name, null, rowKeyDisplay, col.Name, TsheetErrorKind.Evaluation,
                            $"Formula cell {cellRef} has no cached value in the xlsx (C7 §5.4)."));
                        continue;
                    }

                    if ((string?)cellEl!.Attribute("t") == "str")
                    {
                        pristineText[(sheet.Name, cellRef)] = valueEl!.Value;
                    }
                    else
                    {
                        pristineNumeric[(sheet.Name, cellRef)] = double.Parse(valueEl!.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                    }
                    formulaCellsToVerify.Add((sheet.Name, cellRef, rowKeyDisplay, col.Name));
                }

                rows.Add(fields);
            }
            newRowsBySheet[sheet.Name] = rows;

            // C7 §10.1/§7.1 (A5, v1.4): an exception entry names a row by key; if that key no
            // longer exists after reconciling the xlsx's rows, the entry now points at nothing,
            // and silently dropping it would silently discard "why this cell is different" --
            // fail instead and name the key, the same way §6 already fails a duplicate/missing
            // key rather than guessing.
            TsheetExceptionSection? exceptionsForSheet = original.ExceptionSections.FirstOrDefault(e => e.TargetSheet == sheet.Name);
            if (exceptionsForSheet is not null)
            {
                foreach (TsheetExceptionEntry entry in exceptionsForSheet.Entries)
                {
                    string entryToken = EntryKeyToken(sheet, entry);
                    if (!newKeyTokens.Contains(entryToken))
                    {
                        evaluationErrors.Add(new TsheetError(sheet.Name, entry.Line, FormatEntryKeyDisplay(sheet, entry), entry.Column, TsheetErrorKind.Key,
                            $"Exception entry references key ({FormatEntryKeyDisplay(sheet, entry)}) but that row is no longer present after absorbing the xlsx (C7 §10.1, §7.1)."));
                    }
                }
            }

            if (allTables.TryGetValue(sheet.Name, out TableContext? table))
            {
                RegenerateExceptionFormulas(original, sheet, table, cellsByRef, rowKeyTokenToSheetRow, xlsxColIndexByName, newExceptionEntriesBySheet, allTables);
            }
        }

        // C7 §7.2/D21 (task019 A1): a grid section's sheet is dropped from the in-memory workbook
        // before recalculation -- ClosedXML's RecalculateAllFormulas() builds a whole-book
        // dependency graph (DependencyTree.CreateFrom) that parses *every* remaining sheet's
        // formulas, including a grid sheet's, even though C7 §7.2 says the importer does not read
        // grid sections at all (measured 2026-09-21: handing the whole workbook to ClosedXML
        // handed it grid sheets too). A grid sheet commonly carries a structured reference into a
        // real Excel Table that only ever existed in whatever spreadsheet the file was originally
        // imported from -- XlsxGenerator never recreates that ListObject (D15), so the reference
        // is a permanently unresolvable name, and once a real spreadsheet program re-saves the
        // file and happens to lowercase the ASCII inside a token like [#This Row] (measured:
        // LibreOffice does this), ClosedXML's formula parser throws even on a completely unedited
        // round trip (R15) -- meaning that xlsx could never absorb again, on any sheet, at all.
        // Looked up by name (not iterated from the live workbook), so a grid sheet a person
        // deleted directly in the spreadsheet is simply not found (TryGetWorksheet) rather than
        // throwing.
        foreach (TsheetGridSection grid in original.Grids)
        {
            if (workbook.TryGetWorksheet(grid.Name, out IXLWorksheet? gridWorksheet))
            {
                gridWorksheet.Delete();
            }
        }

        // C7 §5.4 (task019 B1): a formula ClosedXML's own parser cannot tokenize at all -- a
        // person corrupted it directly in the xlsx (not necessarily a grid formula; A1 above only
        // rules that specific case out) -- must not escape this method as a raw, unlocated
        // exception (the same shape as R7's "Specified cast is not valid."). ClosedXML's
        // ExpressionParseException carries only the offending formula's own text, not a sheet or
        // cell, so the sheet/cell is recovered by matching that text against every formula cell
        // captured while scanning each table sheet above.
        try
        {
            // D11: ClosedXML cannot evaluate XLOOKUP natively, so any XLOOKUP cell's formula is
            // swapped (in memory only) to its translated equivalent before recalculation -- the
            // pristine values captured above already came from the raw XML, not from this
            // workbook object, so this cannot affect what C7 §5.4 compares against.
            XLookupRecalculation.PrepareForRecalculation(workbook.Worksheets);

            // C7 §5.4: recalculate with tsheet's own evaluator (ClosedXML, D1) and compare
            // against each formula cell's pristine cached value captured above. Must happen
            // after every pristine value has been captured (see the field comment on
            // pristineNumeric/pristineText).
            workbook.RecalculateAllFormulas();
        }
        catch (ClosedXML.Excel.CalcEngine.ExpressionParseException ex)
        {
            List<TsheetError> locatedErrors = allFormulaCellsForErrorLocating
                .Where(f => ex.Message.Contains(f.FormulaText, StringComparison.Ordinal))
                .Select(f => new TsheetError(f.Sheet, null, f.RowKeyDisplay, f.Column, TsheetErrorKind.Formula,
                    $"Formula cell {f.CellRef} could not be parsed while recalculating (C7 §5.4): {ex.Message}"))
                .ToList();

            if (locatedErrors.Count == 0)
            {
                // Could not match the exception back to a specific cell (e.g. the message shape
                // changed, or the offending formula was rewritten identically to something else's
                // text) -- still fails loudly and names the file, rather than letting the raw
                // exception itself escape ReadBack.
                locatedErrors.Add(new TsheetError(FileLevelSheet, null, null, null, TsheetErrorKind.Formula,
                    $"Formula recalculation failed while absorbing (C7 §5.4): {ex.Message}"));
            }

            return original.WithExtraErrors(locatedErrors);
        }

        foreach ((string sheetName, string cellRef, string? rowKeyDisplay, string column) in formulaCellsToVerify)
        {
            IXLWorksheet ws = workbook.Worksheet(sheetName);
            IXLCell cell = ws.Cell(cellRef);

            if (cell.Value.IsError)
            {
                evaluationErrors.Add(new TsheetError(sheetName, null, rowKeyDisplay, column, TsheetErrorKind.Evaluation,
                    $"Formula cell {cellRef} evaluates to an error ({cell.Value.GetError()}) (C7 §8.2)."));
                continue;
            }

            if (pristineText.TryGetValue((sheetName, cellRef), out string? expectedText))
            {
                string actualText = cell.Value.IsText ? cell.Value.GetText() : cell.Value.ToString(CultureInfo.InvariantCulture);
                if (!string.Equals(expectedText, actualText, StringComparison.Ordinal))
                {
                    evaluationErrors.Add(new TsheetError(sheetName, null, rowKeyDisplay, column, TsheetErrorKind.Evaluation,
                        $"Formula cell {cellRef}'s cached value '{expectedText}' disagrees with tsheet's own evaluator's '{actualText}' (C7 §5.4)."));
                }
                continue;
            }

            double expectedNumber = pristineNumeric[(sheetName, cellRef)];
            double actualNumber = cell.Value.GetNumber();
            if (!RelativelyClose(actualNumber, expectedNumber))
            {
                evaluationErrors.Add(new TsheetError(sheetName, null, rowKeyDisplay, column, TsheetErrorKind.Evaluation,
                    $"Formula cell {cellRef}'s cached value {expectedNumber} disagrees with tsheet's own evaluator's {actualNumber} beyond relative tolerance (C7 §5.4)."));
            }
        }

        string newText = original.RenderWithReplacements(newRowsBySheet, newExceptionEntriesBySheet);
        TsheetReadResult reparsed = TsheetReadResult.ReadText(newText);
        IReadOnlyList<RestoredEmptyStringColumn> restoredEmptyStrings = restoredEmptyStringCounts
            .Select(kv => new RestoredEmptyStringColumn(kv.Key.Sheet, kv.Key.Column, kv.Value))
            .ToList();
        return reparsed.WithExtraErrors(evaluationErrors).WithRestoredEmptyStrings(restoredEmptyStrings);
    }

    /// <summary>C7 §10.2 v1.6 (D24, task022): returns the failure to report, or null when this
    /// xlsx is safe to reconcile against <paramref name="original"/>. <paramref
    /// name="sessionFingerprints"/> is the calling session's lineage (task022 A1); null (a
    /// standalone <c>absorb</c>, task022 A5) falls back to a lineage of exactly one -- the current
    /// text's own fingerprint -- which collapses this to the pre-v1.6 "must match exactly" check.
    ///
    /// The order of the three checks below is the contract itself (task022 A2-A4), not an
    /// implementation choice:
    /// 1. The *current* text's fingerprint must be part of the lineage -- if it is not, something
    ///    other than this session changed the text since the lineage was last extended, and that
    ///    is the one thing §10.2 must still catch (task022's "R3 の網はここ").
    /// 2. The xlsx must carry a fingerprint at all.
    /// 3. That embedded fingerprint must also be part of the lineage -- if it is, this session
    ///    itself produced the text the xlsx was generated from at some point, so reconciling
    ///    against it cannot silently discard anyone else's edit (task022's "自分が作ったものを
    ///    他人と見なさない").</summary>
    private static TsheetError? CheckFingerprint(XLWorkbook workbook, TsheetReadResult original, IReadOnlySet<string>? sessionFingerprints)
    {
        string currentFingerprint = XlsxFingerprint.Compute(original);
        IReadOnlySet<string> lineage = sessionFingerprints ?? new HashSet<string>(StringComparer.Ordinal) { currentFingerprint };

        if (!lineage.Contains(currentFingerprint))
        {
            return new TsheetError(FileLevelSheet, null, null, null, TsheetErrorKind.Contract,
                "the current text's fingerprint is not part of this session's lineage (C7 §10.2 v1.6); the text was changed by something other than this session since the lineage was last extended. Re-run 'tsheet xlsx' to regenerate it from the current text, or pass --force to absorb it anyway.");
        }

        string? embedded = XlsxFingerprint.TryRead(workbook);
        if (embedded is null)
        {
            return new TsheetError(FileLevelSheet, null, null, null, TsheetErrorKind.Contract,
                "xlsx has no tsheet fingerprint (C7 §10.2); it was either generated by a version of tsheet before this check existed, or not generated by tsheet at all. Re-run 'tsheet xlsx' to regenerate it from the current text, or pass --force to absorb it anyway.");
        }

        if (!lineage.Contains(embedded))
        {
            return new TsheetError(FileLevelSheet, null, null, null, TsheetErrorKind.Contract,
                "xlsx's embedded fingerprint is not part of this session's lineage (C7 §10.2 v1.6); this xlsx was generated from a version of the text outside this session, and absorbing it would silently discard edits made to the text since then. Re-run 'tsheet xlsx' to regenerate it from the current text, or pass --force to absorb it anyway.");
        }

        return null;
    }

    /// <summary>C7 §10.2 v1.6 (D24, task022): exposes the same fingerprint computation <see
    /// cref="CheckFingerprint"/> uses internally, so a caller across the assembly boundary (task022
    /// A1/A6: <c>open</c>'s in-process session lineage, in <c>Tsheet.Cli</c>) can build and extend
    /// that lineage without recomputing the hash by a separate path that could drift from what
    /// this reader actually checks against.</summary>
    public static string ComputeFingerprint(TsheetReadResult document) => XlsxFingerprint.Compute(document);

    /// <summary>docs/design.md D35 C3: computes the layout file's new state after absorbing
    /// <paramref name="xlsxBytes"/>. Callers must only call this once the corresponding
    /// <see cref="ReadBack"/> has already succeeded (<paramref name="reconciledDocument"/> is that
    /// call's own successful result) -- a failed data read-back must never touch the layout file
    /// (C3's "データの読み戻しが成功した時だけレイアウトも扱う").</summary>
    public static LayoutReconcileResult ReconcileLayout(TsheetReadResult reconciledDocument, byte[] xlsxBytes, byte[]? currentLayoutBytes) =>
        XlsxLayoutReconciler.Reconcile(reconciledDocument, xlsxBytes, currentLayoutBytes);

    /// <summary>C7 §7.1: regenerates only the <c>formula</c> field of exception entries that are
    /// actual overrides (<c>entry.Formula is not null</c>), reading the cell's current A1 formula
    /// from the xlsx, stripping <c>_xlfn.</c> (D5), and collapsing it back to a structured
    /// reference (C7 §5.1) -- <paramref name="allTables"/> (task012 C1) lets this resolve a
    /// cross-section override back to <c>Section[Column]</c>, the same way a table column's own
    /// formula already could not (only exception entries are re-read from the xlsx at all; a
    /// table column's formula always comes from the original document, never regenerated).
    /// <c>note</c>-only entries and <c>note</c> itself are left untouched, since neither is written
    /// to the xlsx by <see cref="XlsxGenerator"/> at all. C7 §10.1 (v1.4): the target cell's
    /// position is found by the row the entry's key actually landed on after reconciliation
    /// (<paramref name="rowKeyTokenToSheetRow"/>) and by the column's actual xlsx position
    /// (<paramref name="xlsxColIndexByName"/>), not by the entry's original ordinal -- a row
    /// insertion/deletion/reorder can move both.</summary>
    private static void RegenerateExceptionFormulas(
        TsheetReadResult original,
        TsheetSheet sheet,
        TableContext table,
        Dictionary<string, XElement> cellsByRef,
        Dictionary<string, int> rowKeyTokenToSheetRow,
        Dictionary<string, int> xlsxColIndexByName,
        Dictionary<string, IReadOnlyList<TsheetExceptionEntry>> newExceptionEntriesBySheet,
        IReadOnlyDictionary<string, TableContext> allTables)
    {
        TsheetExceptionSection? exceptions = original.ExceptionSections.FirstOrDefault(e => e.TargetSheet == sheet.Name);
        if (exceptions is null)
        {
            return;
        }

        var newEntries = new List<TsheetExceptionEntry>(exceptions.Entries.Count);
        foreach (TsheetExceptionEntry entry in exceptions.Entries)
        {
            if (entry.Formula is null
                || !xlsxColIndexByName.TryGetValue(entry.Column, out int xlsxCol)
                || !rowKeyTokenToSheetRow.TryGetValue(EntryKeyToken(sheet, entry), out int sheetRow))
            {
                // Note-only entry (nothing to regenerate), or the entry's key no longer resolves
                // to a row -- the deleted-key check above already fails the whole read in that
                // case, so keeping the entry's old text here is harmless.
                newEntries.Add(entry);
                continue;
            }

            string cellRef = A1Cell(xlsxCol, sheetRow);

            string? rawFormula = cellsByRef.TryGetValue(cellRef, out XElement? cellEl) ? cellEl.Element(XlsxPackage.Main + "f")?.Value : null;
            if (rawFormula is null)
            {
                newEntries.Add(entry);
                continue;
            }

            string collapsed = StructuredReferenceConverter.CollapseToStructuredRef(XlfnPrefix.Strip(rawFormula), table, sheetRow, allTables);
            newEntries.Add(new TsheetExceptionEntry(entry.Key, entry.Column, collapsed, entry.Note, entry.Line));
        }
        newExceptionEntriesBySheet[sheet.Name] = newEntries;
    }

    /// <summary>The cell's formula as the spreadsheet saved it, without the leading <c>=</c>.
    /// ClosedXML's <c>FormulaA1</c> resolves a shared formula (<c>&lt;f t="shared"/&gt;</c>, what
    /// Excel writes for a filled-down range) into this cell's own text; the raw XML is the fallback.</summary>
    private static string FormulaText(IXLWorksheet ws, Dictionary<string, XElement> cellsByRef, string cellRef)
    {
        string fromModel;
        try
        {
            fromModel = ws.Cell(cellRef).FormulaA1;
        }
        catch (Exception)
        {
            fromModel = "";
        }
        if (fromModel.Length == 0 && cellsByRef.TryGetValue(cellRef, out XElement? cellEl))
        {
            fromModel = cellEl.Element(XlsxPackage.Main + "f")?.Value ?? "";
        }
        return XlfnPrefix.Strip(fromModel.TrimStart('='));
    }

    private static string? TryExpandToA1(string formula, TableContext table, int sheetRow, IReadOnlyDictionary<string, TableContext> allTables)
    {
        try
        {
            return StructuredReferenceConverter.ExpandToA1(formula, table, sheetRow, allTables);
        }
        catch (Exception)
        {
            // Cannot say what the column's formula would be here -- say nothing rather than guess.
            return null;
        }
    }

    private static bool RelativelyClose(double actual, double expected)
    {
        if (expected == 0)
        {
            return Math.Abs(actual) < RelativeTolerance;
        }
        return Math.Abs((actual - expected) / expected) < RelativeTolerance;
    }

    /// <summary>task014 C1/C3/C4: a cell's actual content does not have to match its declared C7
    /// type -- a person can type text directly into an <c>int</c>/<c>fixed(n)</c>/<c>date</c>
    /// column in Excel, bypassing whatever input validation tsheet set up. Measured (2026-09-21,
    /// spikes/task014-eval): ClosedXML's <c>XLCellValue.GetNumber()</c> and
    /// <c>IXLCell.GetDateTime()</c> both throw <see cref="InvalidCastException"/> for a cell whose
    /// underlying value is not numeric ("Specified cast is not valid.", matching the raw exception
    /// that used to reach a person running `absorb` directly, C7 R7) -- and this is the *only*
    /// exception either ever threw across every case tried (text cell, out-of-range numeric cell,
    /// and a blank cell with a <c>&lt;c&gt;</c> element but no <c>&lt;v&gt;</c>).
    /// <see cref="IXLCell.GetString()"/>, by contrast, never threw for any of them. So on a cast
    /// failure this falls back to the cell's raw displayed text (via <c>GetString()</c>) instead
    /// of letting the exception escape -- that raw text then flows into the row exactly the way a
    /// same-shaped value from the *text* side already does, and <c>TableSectionParser.Parse</c>'s
    /// existing per-cell type check (C7 §3, §3.1; already used for every plain-text C7 read) reports
    /// it as a <see cref="TsheetErrorKind.Type"/> error naming the sheet, row key, and column once
    /// the read-back text is re-parsed (<see cref="ReadBack"/>'s final <c>TsheetReadResult.ReadText</c>
    /// call) -- with every such error collected before the read fails (C7 §8.2), not just the
    /// first. This is also why <c>enum</c> needed no equivalent fix: <c>ColumnTypeKind.Enum</c>
    /// already only ever called <c>GetString()</c>, so an out-of-list value typed directly into an
    /// enum cell already reached that same re-parse check as plain text.</summary>
    private static FieldValue ReadDataFieldValue(IXLCell cell, ColumnType type)
    {
        try
        {
            return type.Kind switch
            {
                ColumnTypeKind.Str => FieldValue.Of(cell.GetString()),
                ColumnTypeKind.Int => FieldValue.Of(((long)Math.Round(cell.Value.GetNumber(), MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture)),
                ColumnTypeKind.Fixed => FieldValue.Of(FixedPointRounding.Format(cell.Value.GetNumber(), type.FixedDigits)),
                ColumnTypeKind.Date => FieldValue.Of(DateOnly.FromDateTime(cell.GetDateTime()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                ColumnTypeKind.Enum => FieldValue.Of(cell.GetString()),
                _ => throw new InvalidOperationException($"Unknown column type kind {type.Kind}."),
            };
        }
        catch (InvalidCastException)
        {
            return FieldValue.Of(cell.GetString());
        }
    }

    /// <summary>Mirrors XlsxGenerator.BuildOverrideLookup's key token exactly: '|'-joined raw
    /// entry.Key text in the target sheet's key-column order, unreformatted, since an exception
    /// entry's key values are already written in the same textual form as the table body.</summary>
    private static string EntryKeyToken(TsheetSheet sheet, TsheetExceptionEntry entry) =>
        string.Join('|', sheet.Key.Select(k => entry.Key.TryGetValue(k, out string? v) ? v : string.Empty));

    private static string FormatEntryKeyDisplay(TsheetSheet sheet, TsheetExceptionEntry entry) =>
        string.Join(",", sheet.Key.Select(k => entry.Key.TryGetValue(k, out string? v) ? v : "\\N"));

    private static string A1Cell(int columnIndex1Based, int row)
    {
        var letters = new Stack<char>();
        int n = columnIndex1Based;
        while (n > 0)
        {
            int rem = (n - 1) % 26;
            letters.Push((char)('A' + rem));
            n = (n - 1) / 26;
        }
        return new string(letters.ToArray()) + row.ToString(CultureInfo.InvariantCulture);
    }
}
