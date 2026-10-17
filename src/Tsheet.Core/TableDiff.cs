namespace Tsheet.Core;

/// <summary>The shape of one <see cref="DiffEntry"/> (task006b).</summary>
public enum DiffKind
{
    SheetAdded,
    SheetRemoved,
    ColumnAdded,
    ColumnRemoved,
    ColumnChanged,
    RowAdded,
    RowRemoved,
    CellChanged,
}

/// <summary>One reported difference. <see cref="RowKey"/> and <see cref="Column"/> are null when
/// not applicable to <see cref="Kind"/> (e.g. a whole sheet added/removed).</summary>
public sealed record DiffEntry(string Sheet, string? RowKey, string? Column, DiffKind Kind, string Description);

/// <summary>The result of <see cref="TableDiff.Compute"/>: every difference found, in a stable,
/// human-readable order. Never partial -- like the rest of C7's tooling, this collects everything
/// rather than stopping at the first difference.</summary>
public sealed class DocumentDiff
{
    public IReadOnlyList<DiffEntry> Entries { get; }
    public bool HasDifferences => Entries.Count > 0;

    internal DocumentDiff(IReadOnlyList<DiffEntry> entries)
    {
        Entries = entries;
    }
}

/// <summary>
/// Column-name- and key-matched diff between two C7 documents (task006b). This deliberately does
/// not infer row/column correspondence the way <c>daff</c> does: C7 §6 already gives every row an
/// explicit identity (its <c>key</c>), so correspondence is looked up, not guessed --
/// <b>columns correspond by name</b> (order-independent) and <b>rows correspond by key</b>
/// (position-independent).
/// </summary>
public static class TableDiff
{
    public static DocumentDiff Compute(TsheetReadResult a, TsheetReadResult b)
    {
        ArgumentGuard.ThrowIfNull(a, nameof(a));
        ArgumentGuard.ThrowIfNull(b, nameof(b));
        RequireOk(a, nameof(a));
        RequireOk(b, nameof(b));

        var entries = new List<DiffEntry>();

        var aSheets = a.Sheets.ToDictionary(s => s.Name, StringComparer.Ordinal);
        var bSheets = b.Sheets.ToDictionary(s => s.Name, StringComparer.Ordinal);

        foreach (TsheetSheet sheet in a.Sheets.Where(s => !bSheets.ContainsKey(s.Name)))
        {
            entries.Add(new DiffEntry(sheet.Name, null, null, DiffKind.SheetRemoved, $"sheet '{sheet.Name}' is only in the first file"));
        }
        foreach (TsheetSheet sheet in b.Sheets.Where(s => !aSheets.ContainsKey(s.Name)))
        {
            entries.Add(new DiffEntry(sheet.Name, null, null, DiffKind.SheetAdded, $"sheet '{sheet.Name}' is only in the second file"));
        }

        foreach (TsheetSheet sheetA in a.Sheets.Where(s => bSheets.ContainsKey(s.Name)))
        {
            DiffSheet(sheetA, bSheets[sheetA.Name], entries);
        }

        return new DocumentDiff(entries);
    }

    private static void DiffSheet(TsheetSheet a, TsheetSheet b, List<DiffEntry> entries)
    {
        var aCols = a.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var bCols = b.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);

        foreach (TsheetColumn col in a.Columns.Where(c => !bCols.ContainsKey(c.Name)))
        {
            entries.Add(new DiffEntry(a.Name, null, col.Name, DiffKind.ColumnRemoved, $"column '{col.Name}' is only in the first file"));
        }
        foreach (TsheetColumn col in b.Columns.Where(c => !aCols.ContainsKey(c.Name)))
        {
            entries.Add(new DiffEntry(a.Name, null, col.Name, DiffKind.ColumnAdded, $"column '{col.Name}' is only in the second file"));
        }

        var dataColumns = new List<string>();
        foreach (TsheetColumn colA in a.Columns.Where(c => bCols.ContainsKey(c.Name)))
        {
            TsheetColumn colB = bCols[colA.Name];
            if (colA.Type.ToSpec() != colB.Type.ToSpec() || colA.Formula != colB.Formula)
            {
                entries.Add(new DiffEntry(a.Name, null, colA.Name, DiffKind.ColumnChanged,
                    $"column '{colA.Name}' changed (type or formula differs)"));
            }
            else if (!colA.IsFormula)
            {
                dataColumns.Add(colA.Name);
            }
        }

        if (!a.Key.SequenceEqual(b.Key, StringComparer.Ordinal))
        {
            entries.Add(new DiffEntry(a.Name, null, null, DiffKind.ColumnChanged,
                $"key differs ([{string.Join(",", a.Key)}] vs [{string.Join(",", b.Key)}]); rows cannot be matched by key for this sheet"));
            return;
        }
        if (a.Key.Count == 0)
        {
            entries.Add(new DiffEntry(a.Name, null, null, DiffKind.ColumnChanged,
                "sheet has no key (C7 §6); rows cannot be matched by position and are not diffed"));
            return;
        }

        var aByKey = a.Rows.ToDictionary(r => RowKeying.Token(a.Key, r));
        var bByKey = b.Rows.ToDictionary(r => RowKeying.Token(b.Key, r));

        foreach (TsheetRow row in a.Rows.Where(r => !bByKey.ContainsKey(RowKeying.Token(a.Key, r))))
        {
            entries.Add(new DiffEntry(a.Name, RowKeying.Display(a.Key, row), null, DiffKind.RowRemoved,
                $"row ({RowKeying.Display(a.Key, row)}) is only in the first file"));
        }
        foreach (TsheetRow row in b.Rows.Where(r => !aByKey.ContainsKey(RowKeying.Token(b.Key, r))))
        {
            entries.Add(new DiffEntry(a.Name, RowKeying.Display(b.Key, row), null, DiffKind.RowAdded,
                $"row ({RowKeying.Display(b.Key, row)}) is only in the second file"));
        }

        foreach (TsheetRow rowA in a.Rows)
        {
            string token = RowKeying.Token(a.Key, rowA);
            if (!bByKey.TryGetValue(token, out TsheetRow? rowB))
            {
                continue;
            }

            foreach (string column in dataColumns)
            {
                FieldValue fa = rowA.RawField(column);
                FieldValue fb = rowB.RawField(column);
                if (!fa.Equals(fb))
                {
                    entries.Add(new DiffEntry(a.Name, RowKeying.Display(a.Key, rowA), column, DiffKind.CellChanged,
                        $"row ({RowKeying.Display(a.Key, rowA)}) column '{column}' changed"));
                }
            }
        }
    }

    private static void RequireOk(TsheetReadResult result, string paramName)
    {
        if (!result.Ok)
        {
            throw new ArgumentException(
                "Cannot diff a C7 document with read errors: " + string.Join("; ", result.Errors.Select(e => e.Message)),
                paramName);
        }
    }
}
