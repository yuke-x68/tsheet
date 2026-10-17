namespace Tsheet.Core;

/// <summary>
/// Queues key-addressed row edits against an already-read C7 document and, on
/// <see cref="Apply"/>, renders and re-validates the result (task017 / R14, <c>docs/design.md</c>
/// D19). The design line this class exists to hold is not "rows can be added" but "nothing this
/// API writes can ever fail <c>check</c> / <c>fmt --check</c>": <see cref="Apply"/> re-parses its
/// own output through the exact same pipeline <c>check</c> uses, and returns the parsed document
/// only when that re-parse is clean. Editing never happens in place -- <see cref="Upsert"/> and
/// <see cref="Remove"/> only record intent; nothing is read from or written to the original
/// document until <see cref="Apply"/> runs, and a failed <see cref="Apply"/> leaves the
/// <see cref="TsheetReadResult"/> passed to <see cref="From"/> untouched (this class never mutates
/// it -- every row this class produces is a fresh array, C7 §8.2).
/// </summary>
public sealed class TsheetEditor
{
    private readonly TsheetReadResult _original;
    private readonly List<PendingOperation> _operations = new();

    private TsheetEditor(TsheetReadResult original)
    {
        _original = original;
    }

    /// <summary>Wraps an already-read, error-free document for editing (task017 A1). Throws if
    /// <paramref name="result"/> failed to read -- there is no sensible row to upsert/remove
    /// against a document C7 itself already rejected.</summary>
    public static TsheetEditor From(TsheetReadResult result)
    {
        ArgumentGuard.ThrowIfNull(result, nameof(result));
        if (!result.Ok)
        {
            throw new ArgumentException(
                "Cannot edit a C7 document with read errors: " + string.Join("; ", result.Errors.Select(e => e.Message)),
                nameof(result));
        }
        return new TsheetEditor(result);
    }

    /// <summary>Queues an insert-or-update by key (C7 §6) on <paramref name="sheet"/>. Every key
    /// column (C7 §6) must be present in <paramref name="values"/> with a non-null value -- this is
    /// only checked at <see cref="Apply"/>, per this class's "ここで初めて検査する" design (D19).
    /// A <c>null</c> value means missing (<c>\N</c>); an empty string means an empty string --
    /// these are never the same thing (C7 §3.1). A column not present in <paramref name="values"/>
    /// is left untouched on an existing row, or recorded missing on a newly appended row (D19 B5).</summary>
    public void Upsert(string sheet, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentGuard.ThrowIfNull(sheet, nameof(sheet));
        ArgumentGuard.ThrowIfNull(values, nameof(values));
        _operations.Add(PendingOperation.ForUpsert(sheet, values));
    }

    /// <summary>Queues a delete-by-key (C7 §6) on <paramref name="sheet"/>. <paramref name="key"/>
    /// must give exactly one value per key column, in the sheet's declared key order. Removing a
    /// key that does not currently exist is a no-op, not an error. Removing a key an exception
    /// section still references is an error at <see cref="Apply"/> (D19 B6) -- editing the
    /// exception section itself is out of this API's scope.</summary>
    public void Remove(string sheet, IReadOnlyList<string> key)
    {
        ArgumentGuard.ThrowIfNull(sheet, nameof(sheet));
        ArgumentGuard.ThrowIfNull(key, nameof(key));
        _operations.Add(PendingOperation.ForRemove(sheet, key));
    }

    /// <summary>Renders every queued operation against the original document and re-validates the
    /// result through <see cref="TsheetReadResult.ReadText"/> -- the same parse/check pipeline
    /// <c>check</c> runs (D19 B1). Every problem is collected before returning failure (C7 §8.2);
    /// on success, <see cref="TsheetEditResult.Document"/> is that re-parsed, already-canonical
    /// (C7 §4.1) document.</summary>
    public TsheetEditResult Apply()
    {
        var errors = new List<TsheetError>();
        var states = new Dictionary<string, SheetWorkingState>(StringComparer.Ordinal);

        foreach (PendingOperation op in _operations)
        {
            TsheetSheet? sheet = _original.Sheets.FirstOrDefault(s => string.Equals(s.Name, op.Sheet, StringComparison.Ordinal));
            if (sheet is null)
            {
                errors.Add(UnknownOrGridSheetError(op.Sheet));
                continue;
            }
            if (sheet.Key.Count == 0)
            {
                errors.Add(new TsheetError(op.Sheet, null, null, null, TsheetErrorKind.Key,
                    $"Sheet '{op.Sheet}' has no key (C7 §6); TsheetEditor cannot upsert or remove rows without a key to address them by."));
                continue;
            }

            SheetWorkingState state = GetOrInitState(states, sheet);

            if (op.UpsertValues is not null)
            {
                ApplyUpsert(sheet, state, op.UpsertValues, errors);
            }
            else
            {
                ApplyRemove(sheet, state, op.RemoveKey!, errors);
            }
        }

        CheckRemovedKeysStillReferencedByExceptions(states, errors);

        if (errors.Count > 0)
        {
            return TsheetEditResult.Failure(errors);
        }

        var newRowsBySheet = new Dictionary<string, IReadOnlyList<FieldValue[]>>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, SheetWorkingState> kv in states)
        {
            newRowsBySheet[kv.Key] = kv.Value.Order.Select(token => kv.Value.RowsByKey[token]).ToList();
        }

        string newText = _original.RenderWithReplacements(newRowsBySheet, newExceptionEntriesBySheet: null);
        TsheetReadResult reparsed = TsheetReadResult.ReadText(newText);
        if (!reparsed.Ok)
        {
            // Defensive (D19 B1): the checks above should already have caught anything that would
            // fail re-validation. Surfacing a reparse failure here rather than trusting it silently
            // is C7 §8.2's "never report success where the checked pipeline itself would fail".
            return TsheetEditResult.Failure(reparsed.Errors);
        }

        return TsheetEditResult.Success(reparsed);
    }

    private TsheetError UnknownOrGridSheetError(string sheetName)
    {
        if (_original.SkippedGridSections.Contains(sheetName, StringComparer.Ordinal))
        {
            return new TsheetError(sheetName, null, null, null, TsheetErrorKind.Contract,
                $"Sheet '{sheetName}' is a mode: grid section (C7 §7.2); TsheetEditor does not edit grid sections.");
        }
        return new TsheetError(sheetName, null, null, null, TsheetErrorKind.Contract,
            $"Unknown sheet '{sheetName}': no mode: table section with that name.");
    }

    private static SheetWorkingState GetOrInitState(Dictionary<string, SheetWorkingState> states, TsheetSheet sheet)
    {
        if (states.TryGetValue(sheet.Name, out SheetWorkingState? existing))
        {
            return existing;
        }

        var state = new SheetWorkingState(sheet.Key);
        foreach (TsheetRow row in sheet.Rows)
        {
            string token = RowKeying.Token(sheet.Key, row);
            state.RowsByKey[token] = ExtractRawRow(row, sheet.Columns);
            state.Order.Add(token);
        }
        states[sheet.Name] = state;
        return state;
    }

    private static FieldValue[] ExtractRawRow(TsheetRow row, IReadOnlyList<TsheetColumn> columns)
    {
        var fields = new FieldValue[columns.Count];
        for (int c = 0; c < columns.Count; c++)
        {
            TsheetColumn col = columns[c];
            fields[c] = col.IsFormula ? FieldValue.Of(string.Empty) : row.RawField(col.Name);
        }
        return fields;
    }

    /// <summary>D19 B2 (formula columns), B4 (key columns required), B5 (upsert semantics).
    /// Collects at most one error per queued operation, then leaves <paramref name="state"/>
    /// unchanged for that operation -- the outer loop in <see cref="Apply"/> still goes on to
    /// process every other queued operation (C7 §8.2).</summary>
    private static void ApplyUpsert(TsheetSheet sheet, SheetWorkingState state, IReadOnlyDictionary<string, string?> values, List<TsheetError> errors)
    {
        foreach (string columnName in values.Keys)
        {
            TsheetColumn? column = sheet.Columns.FirstOrDefault(c => c.Name == columnName);
            if (column is null)
            {
                errors.Add(new TsheetError(sheet.Name, null, null, columnName, TsheetErrorKind.Contract,
                    $"Upsert on sheet '{sheet.Name}' names unknown column '{columnName}'."));
                return;
            }
            if (column.IsFormula)
            {
                errors.Add(new TsheetError(sheet.Name, null, null, columnName, TsheetErrorKind.Formula,
                    $"Column '{columnName}' on sheet '{sheet.Name}' is a formula column (C7 §5.2: the formula belongs to " +
                    "the column, not the cell); TsheetEditor cannot write a formula-column value."));
                return;
            }
        }

        foreach (string keyColumn in sheet.Key)
        {
            if (!values.TryGetValue(keyColumn, out string? keyValue) || keyValue is null)
            {
                errors.Add(new TsheetError(sheet.Name, null, null, keyColumn, TsheetErrorKind.Key,
                    $"Upsert on sheet '{sheet.Name}' must give a non-missing value for key column '{keyColumn}' (C7 §6)."));
                return;
            }
        }

        string token = string.Join(RowKeying.Separator, sheet.Key.Select(k => values[k]));

        if (state.RowsByKey.TryGetValue(token, out FieldValue[]? existingRow))
        {
            foreach (KeyValuePair<string, string?> kv in values)
            {
                existingRow[IndexOfColumn(sheet.Columns, kv.Key)] = kv.Value is null ? FieldValue.Missing : FieldValue.Of(kv.Value);
            }
            // An upsert re-adding a key a prior Remove() in this same Apply() removed cancels that
            // removal -- the key is back in the final document, so it is no longer "removed" for
            // the exception-reference check below.
            state.RemovedKeyTokens.Remove(token);
            return;
        }

        var newRow = new FieldValue[sheet.Columns.Count];
        for (int c = 0; c < sheet.Columns.Count; c++)
        {
            TsheetColumn column = sheet.Columns[c];
            if (column.IsFormula)
            {
                newRow[c] = FieldValue.Of(string.Empty);
                continue;
            }
            newRow[c] = values.TryGetValue(column.Name, out string? v)
                ? (v is null ? FieldValue.Missing : FieldValue.Of(v))
                : FieldValue.Missing; // D19 B5: a column not given on a newly-appended row is missing.
        }
        state.RowsByKey[token] = newRow;
        state.Order.Add(token); // D19 B5: new keys go at the end; existing positions never move.
    }

    private static void ApplyRemove(TsheetSheet sheet, SheetWorkingState state, IReadOnlyList<string> key, List<TsheetError> errors)
    {
        if (key.Count != sheet.Key.Count)
        {
            errors.Add(new TsheetError(sheet.Name, null, string.Join(",", key), null, TsheetErrorKind.Key,
                $"Remove on sheet '{sheet.Name}' gave {key.Count} key value(s), expected {sheet.Key.Count} (C7 §6)."));
            return;
        }

        string token = string.Join(RowKeying.Separator, key);
        if (!state.RowsByKey.Remove(token))
        {
            return; // Nothing with that key -- removing an absent row is a no-op, not an error.
        }
        state.Order.Remove(token);
        state.RemovedKeyTokens.Add(token);
    }

    /// <summary>D19 B6: a key removed by this Apply() that an exception-section entry (C7 §7.1)
    /// still targets fails, naming the key -- the same rule C7 §10.1 applies to write-back.</summary>
    private void CheckRemovedKeysStillReferencedByExceptions(Dictionary<string, SheetWorkingState> states, List<TsheetError> errors)
    {
        foreach (KeyValuePair<string, SheetWorkingState> kv in states)
        {
            string sheetName = kv.Key;
            SheetWorkingState state = kv.Value;
            if (state.RemovedKeyTokens.Count == 0)
            {
                continue;
            }

            TsheetExceptionSection? exceptions = _original.ExceptionSections.FirstOrDefault(e => e.TargetSheet == sheetName);
            if (exceptions is null)
            {
                continue;
            }

            foreach (TsheetExceptionEntry entry in exceptions.Entries)
            {
                string entryToken = string.Join(RowKeying.Separator, state.KeyColumns.Select(k => entry.Key[k]));
                if (!state.RemovedKeyTokens.Contains(entryToken) || state.RowsByKey.ContainsKey(entryToken))
                {
                    continue;
                }

                string display = string.Join(",", state.KeyColumns.Select(k => $"{k}={entry.Key[k]}"));
                errors.Add(new TsheetError(sheetName, entry.Line, display, entry.Column, TsheetErrorKind.Key,
                    $"Row ({display}) was removed but an exception-section entry still overrides its '{entry.Column}' " +
                    "column (C7 §10.1); remove that exception entry first -- editing exception sections is out of scope for TsheetEditor."));
            }
        }
    }

    private static int IndexOfColumn(IReadOnlyList<TsheetColumn> columns, string name)
    {
        for (int i = 0; i < columns.Count; i++)
        {
            if (columns[i].Name == name)
            {
                return i;
            }
        }
        throw new InvalidOperationException($"Unknown column '{name}'."); // unreachable: callers validate first.
    }

    /// <summary>Per-sheet in-progress row state while <see cref="Apply"/> replays queued
    /// operations. Rows are keyed by <see cref="RowKeying.Token"/>-compatible tokens so existing
    /// rows and newly-queued upserts/removes address the same row regardless of which one saw it
    /// first; <see cref="Order"/> is the file-order sequence of those tokens, so an update never
    /// moves a row and an insert always lands at the end (D19 B5).</summary>
    private sealed class SheetWorkingState
    {
        public IReadOnlyList<string> KeyColumns { get; }
        public Dictionary<string, FieldValue[]> RowsByKey { get; } = new(StringComparer.Ordinal);
        public List<string> Order { get; } = new();

        /// <summary>Tokens removed by a queued Remove() during this Apply() (and not since
        /// re-added by a later Upsert()) -- checked against exception-section references (D19 B6).</summary>
        public HashSet<string> RemovedKeyTokens { get; } = new(StringComparer.Ordinal);

        public SheetWorkingState(IReadOnlyList<string> keyColumns)
        {
            KeyColumns = keyColumns;
        }
    }

    /// <summary>One queued <see cref="Upsert"/> or <see cref="Remove"/> call, recorded but not
    /// validated until <see cref="Apply"/> (D19: "ここで初めて検査する").</summary>
    private sealed class PendingOperation
    {
        public required string Sheet { get; init; }
        public IReadOnlyDictionary<string, string?>? UpsertValues { get; init; }
        public IReadOnlyList<string>? RemoveKey { get; init; }

        public static PendingOperation ForUpsert(string sheet, IReadOnlyDictionary<string, string?> values) =>
            new() { Sheet = sheet, UpsertValues = values };

        public static PendingOperation ForRemove(string sheet, IReadOnlyList<string> key) =>
            new() { Sheet = sheet, RemoveKey = key };
    }
}
