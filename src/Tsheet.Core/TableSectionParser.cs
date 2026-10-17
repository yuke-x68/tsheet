using System.Globalization;

namespace Tsheet.Core;

/// <summary>Result of parsing one <c>mode: table</c> section's body.</summary>
internal sealed class TableSectionParseResult
{
    public required IReadOnlyList<TsheetColumn> Columns { get; init; }
    public required IReadOnlyList<TsheetError> Errors { get; init; }

    /// <summary>Only rows with no error at all (C7 §8.2: no partial success per row).</summary>
    public required IReadOnlyList<TsheetRow> ValidRows { get; init; }

    /// <summary>Every structurally decodable row (right field count, valid escapes), regardless
    /// of type-check outcome, so the section can still be rendered faithfully by
    /// <see cref="TableSectionModel"/> even when some cell failed a type check.</summary>
    public required IReadOnlyList<FieldValue[]> AllDecodedRows { get; init; }

    /// <summary>C7 §7.1/§6 (task019 C2): the key token (<see cref="RowKeying.Token"/>-compatible)
    /// of every row whose key column(s) actually decoded to a real value, regardless of whether
    /// the row is otherwise valid -- a row invalid only because of, say, a type error in some
    /// *other* column is still "there", so an exception entry naming its key must not also be
    /// told the key "does not match any row" on top of the row's own reported defect. Only a row
    /// whose key itself is missing (already its own §6 failure) is left out, matching
    /// <see cref="ValidRows"/>'s exclusion of the truly key-less case; a row skipped entirely for
    /// having the wrong field count or a bad escape (no key even decodable) is left out too, since
    /// there is nothing to be told "is a real key" about.</summary>
    public required IReadOnlySet<string> AllRowKeyTokens { get; init; }
}

/// <summary>Parses a table section's header + TSV rows (C7 §3, §3.1, §3.2, §4, §6) against the
/// columns declared in its front matter.</summary>
internal static class TableSectionParser
{
    /// <summary>C7 §3.3: a column name must not contain any of these, since <c>[</c>/<c>]</c>
    /// would make a structured reference's boundary ambiguous, and tab/newline/backslash would
    /// collide with the body's own delimiters and escape introducer.</summary>
    private static readonly char[] ForbiddenColumnNameChars = { '[', ']', '\t', '\n', '\\' };

    public static TableSectionParseResult Parse(string sheet, FrontMatter.SectionFrontMatter fm, IReadOnlyList<string> bodyLines, int bodyStartLine)
    {
        var errors = new List<TsheetError>();

        if (fm.Columns is null)
        {
            errors.Add(new TsheetError(sheet, bodyStartLine, null, null, TsheetErrorKind.Contract,
                "Table section has no 'columns' in front matter (C7 §2)."));
            return Empty(errors);
        }

        var columns = new List<TsheetColumn>(fm.Columns.Count);
        foreach (FrontMatter.ColumnSpec spec in fm.Columns)
        {
            try
            {
                columns.Add(new TsheetColumn(spec.Name, ColumnType.Parse(spec.TypeSpec), spec.Formula));
            }
            catch (FormatException ex)
            {
                errors.Add(new TsheetError(sheet, bodyStartLine, null, spec.Name, TsheetErrorKind.Contract, ex.Message));
            }
        }
        if (errors.Count > 0)
        {
            return Empty(errors);
        }

        var seenColumnNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (TsheetColumn col in columns)
        {
            if (col.Name.Length == 0)
            {
                errors.Add(new TsheetError(sheet, bodyStartLine, null, null, TsheetErrorKind.Contract,
                    "Column name must not be empty (C7 §3.3)."));
                continue;
            }
            if (col.Name.IndexOfAny(ForbiddenColumnNameChars) >= 0)
            {
                errors.Add(new TsheetError(sheet, bodyStartLine, null, col.Name, TsheetErrorKind.Contract,
                    $"Column name '{col.Name}' must not contain '[', ']', tab, newline, or backslash (C7 §3.3)."));
            }
            if (!seenColumnNames.Add(col.Name))
            {
                errors.Add(new TsheetError(sheet, bodyStartLine, null, col.Name, TsheetErrorKind.Contract,
                    $"Column name '{col.Name}' is duplicated within this section (C7 §3.3)."));
            }
        }

        foreach (TsheetColumn col in columns)
        {
            if (!col.IsFormula)
            {
                continue;
            }

            Formula.FormulaCheckResult allowCheck = Formula.FormulaFunctionAllowList.Check(col.Formula!);
            if (!allowCheck.IsAllowed)
            {
                errors.Add(new TsheetError(sheet, bodyStartLine, null, col.Name, TsheetErrorKind.Formula,
                    "Formula uses disallowed function(s): " + string.Join(", ", allowCheck.RejectedFunctionNames) + " (C7 §5.3)."));
            }

            Formula.FormulaRestrictionCheckResult restrictionCheck = Formula.FormulaFunctionAllowList.CheckRestrictions(col.Formula!);
            if (!restrictionCheck.IsOk)
            {
                errors.Add(new TsheetError(sheet, bodyStartLine, null, col.Name, TsheetErrorKind.Formula, restrictionCheck.Reason!));
            }

            // Formula scope (C7 §5.1) is checked later, once every table section in the file has
            // been parsed -- v1.3 allows a reference to a *different* section (D12), which this
            // single-section parse cannot decide by itself (see DocumentParser).
        }

        if (errors.Count > 0)
        {
            return Empty(errors);
        }

        if (bodyLines.Count == 0)
        {
            errors.Add(new TsheetError(sheet, bodyStartLine, null, null, TsheetErrorKind.Contract, "Table section has no header row."));
            return Empty(errors);
        }

        IReadOnlyList<string> header = RowEscaping.SplitRawFields(bodyLines[0]);
        if (!HeaderMatches(header, columns))
        {
            errors.Add(new TsheetError(sheet, bodyStartLine, null, null, TsheetErrorKind.Contract,
                $"Header row [{string.Join(", ", header)}] does not match declared columns [{string.Join(", ", columns.Select(c => c.Name))}] in name and order (C7 §4)."));
            return Empty(errors);
        }

        var typesByName = columns.ToDictionary(c => c.Name, c => c.Type);
        var columnIndex = new Dictionary<string, int>(columns.Count);
        for (int c = 0; c < columns.Count; c++)
        {
            columnIndex[columns[c].Name] = c;
        }
        var validRows = new List<TsheetRow>();
        var allDecoded = new List<FieldValue[]>();
        var seenKeys = new Dictionary<string, int>();
        var allRowKeyTokens = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 1; i < bodyLines.Count; i++)
        {
            int lineNumber = bodyStartLine + i;
            IReadOnlyList<string> rawFields = RowEscaping.SplitRawFields(bodyLines[i]);
            if (rawFields.Count != columns.Count)
            {
                errors.Add(new TsheetError(sheet, lineNumber, null, null, TsheetErrorKind.Contract,
                    $"Row has {rawFields.Count} field(s), expected {columns.Count}."));
                continue;
            }

            FieldValue[] decoded;
            try
            {
                decoded = RowEscaping.DecodeRow(rawFields);
            }
            catch (FormatException ex)
            {
                errors.Add(new TsheetError(sheet, lineNumber, null, null, TsheetErrorKind.Escape, ex.Message));
                continue;
            }

            allDecoded.Add(decoded);

            string? rowKeyDisplay = fm.Key is { Count: > 0 } ? FormatKey(fm.Key, columnIndex, decoded) : null;
            bool rowValid = true;
            var typedFields = new Dictionary<string, FieldValue>(columns.Count);

            for (int c = 0; c < columns.Count; c++)
            {
                TsheetColumn col = columns[c];
                FieldValue fv = decoded[c];

                if (col.IsFormula)
                {
                    if (fv.IsMissing || fv.Text.Length != 0)
                    {
                        errors.Add(new TsheetError(sheet, lineNumber, rowKeyDisplay, col.Name, TsheetErrorKind.Formula,
                            "A formula column's cell must always be an empty field (C7 §4)."));
                        rowValid = false;
                    }
                    // Formula cells carry no text-format value (the value only exists after xlsx
                    // evaluation, out of this reader's scope); expose them as missing.
                    typedFields[col.Name] = FieldValue.Missing;
                    continue;
                }

                typedFields[col.Name] = fv;

                if (fv.IsMissing)
                {
                    continue; // Missing bypasses type-specific parsing for every type (C7 §3.1).
                }

                if (fv.Text.Length == 0)
                {
                    if (col.Type.Kind != ColumnTypeKind.Str)
                    {
                        errors.Add(new TsheetError(sheet, lineNumber, rowKeyDisplay, col.Name, TsheetErrorKind.Type,
                            $"Empty field is not allowed for type '{col.Type.Kind}' (C7 §3.1); write \\N for missing."));
                        rowValid = false;
                    }
                    continue;
                }

                if (!IsValidForType(fv.Text, col.Type))
                {
                    errors.Add(new TsheetError(sheet, lineNumber, rowKeyDisplay, col.Name, TsheetErrorKind.Type,
                        $"Value '{fv.Text}' is not a valid '{col.Type.ToSpec()}'."));
                    rowValid = false;
                }
            }

            if (fm.Key is { Count: > 0 })
            {
                // C7 §6 (v1.4): a missing (\N) key column value is checked independently of
                // duplication -- two rows that are both missing the same key column would
                // otherwise collide on the same "MISSING" token below and get reported as
                // duplicates of each other, which is not the actual defect (each is individually
                // unreachable from the exception section, regardless of any other row).
                bool keyMissing = fm.Key.Any(k => (columnIndex.TryGetValue(k, out int ki) ? decoded[ki] : FieldValue.Missing).IsMissing);
                if (keyMissing)
                {
                    errors.Add(new TsheetError(sheet, lineNumber, rowKeyDisplay, null, TsheetErrorKind.Key,
                        $"Row's key ({rowKeyDisplay}) has a missing (\\N) key column value; a key column must not be missing (C7 §6)."));
                    rowValid = false;
                }
                else
                {
                    string keyToken = KeyToken(fm.Key, columnIndex, decoded);
                    if (seenKeys.TryGetValue(keyToken, out int firstLine))
                    {
                        errors.Add(new TsheetError(sheet, lineNumber, rowKeyDisplay, null, TsheetErrorKind.Key,
                            $"Duplicate key ({rowKeyDisplay}); first seen at line {firstLine} (C7 §6)."));
                        rowValid = false;
                    }
                    else
                    {
                        seenKeys[keyToken] = lineNumber;
                    }

                    // task019 C2: recorded regardless of rowValid so far -- the row's key is real
                    // either way (a duplicate key still names an existing row; that defect is
                    // reported above, not by pretending the key does not exist).
                    allRowKeyTokens.Add(RowKeying.Token(fm.Key, columnIndex, decoded));
                }
            }

            if (rowValid)
            {
                validRows.Add(new TsheetRow(validRows.Count, typedFields, typesByName));
            }
        }

        return new TableSectionParseResult
        {
            Columns = columns,
            Errors = errors,
            ValidRows = validRows,
            AllDecodedRows = allDecoded,
            AllRowKeyTokens = Formula.ReadOnlySetCompat.From(allRowKeyTokens),
        };
    }

    private static TableSectionParseResult Empty(List<TsheetError> errors) => new()
    {
        Columns = Array.Empty<TsheetColumn>(),
        Errors = errors,
        ValidRows = Array.Empty<TsheetRow>(),
        AllDecodedRows = Array.Empty<FieldValue[]>(),
        AllRowKeyTokens = Formula.ReadOnlySetCompat.From(new HashSet<string>(StringComparer.Ordinal)),
    };

    private static bool HeaderMatches(IReadOnlyList<string> header, IReadOnlyList<TsheetColumn> columns)
    {
        if (header.Count != columns.Count) return false;
        for (int i = 0; i < header.Count; i++)
        {
            if (!string.Equals(header[i], columns[i].Name, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static bool IsValidForType(string text, ColumnType type) => type.Kind switch
    {
        ColumnTypeKind.Int => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
        ColumnTypeKind.Str => true,
        ColumnTypeKind.Fixed => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _),
        ColumnTypeKind.Enum => type.EnumValues.Contains(text.Trim(), StringComparer.Ordinal),
        // DateTime.TryParseExact (not DateOnly) so this compiles on netstandard2.1 too (task015
        // A6) -- validity for a bare "yyyy-MM-dd" pattern is identical either way; this is an
        // internal well-formedness check, not the public GetDate accessor.
        ColumnTypeKind.Date => DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        _ => throw new InvalidOperationException($"Unknown kind {type.Kind}"),
    };

    private static string KeyToken(IReadOnlyList<string> keyColumns, IReadOnlyDictionary<string, int> columnIndex, FieldValue[] decoded)
    {
        var parts = new List<string>(keyColumns.Count);
        foreach (string keyCol in keyColumns)
        {
            FieldValue fv = columnIndex.TryGetValue(keyCol, out int idx) ? decoded[idx] : FieldValue.Missing;
            parts.Add(fv.IsMissing ? "MISSING" : fv.Text);
        }
        return string.Join(' ', parts);
    }

    private static string FormatKey(IReadOnlyList<string> keyColumns, IReadOnlyDictionary<string, int> columnIndex, FieldValue[] decoded)
    {
        var parts = new List<string>(keyColumns.Count);
        foreach (string keyCol in keyColumns)
        {
            FieldValue fv = columnIndex.TryGetValue(keyCol, out int idx) ? decoded[idx] : FieldValue.Missing;
            parts.Add(fv.IsMissing ? "\\N" : fv.Text);
        }
        return string.Join(",", parts);
    }
}
