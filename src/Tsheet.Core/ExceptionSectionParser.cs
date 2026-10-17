namespace Tsheet.Core;

/// <summary>Result of parsing one <c>mode: exceptions</c> section's body.</summary>
internal sealed class ExceptionSectionParseResult
{
    public required IReadOnlyList<TsheetExceptionEntry> Entries { get; init; }
    public required IReadOnlyList<TsheetError> Errors { get; init; }
}

/// <summary>
/// Parses a <c>mode: exceptions</c> section (C7 section 7.1) against the target table's key
/// columns and column list. The body header this reader expects is not declared in the exception
/// section's own front matter (C7 does not specify one) -- it is derived from the target: the
/// target's key column names, in the target's key order, followed by fixed <c>column</c>,
/// <c>formula</c>, <c>note</c> columns. This shape is this reader's own design choice for a C7
/// detail the contract leaves open; see the task handoff for the note flagging it for review.
/// </summary>
internal static class ExceptionSectionParser
{
    public static ExceptionSectionParseResult Parse(
        string sheet,
        IReadOnlyList<string> targetKeyColumns,
        IReadOnlyList<TsheetColumn> targetColumns,
        IReadOnlySet<string> targetRowKeyTokens,
        IReadOnlyList<string> bodyLines,
        int bodyStartLine,
        IReadOnlyDictionary<string, IReadOnlySet<string>> knownSections)
    {
        var errors = new List<TsheetError>();
        var entries = new List<TsheetExceptionEntry>();

        if (targetKeyColumns.Count == 0)
        {
            errors.Add(new TsheetError(sheet, bodyStartLine, null, null, TsheetErrorKind.Key,
                "Exception section targets a table with no 'key' declared; there is no row key to override by (C7 section 6, 7.1)."));
            return new ExceptionSectionParseResult { Entries = entries, Errors = errors };
        }

        if (bodyLines.Count == 0)
        {
            errors.Add(new TsheetError(sheet, bodyStartLine, null, null, TsheetErrorKind.Contract, "Exception section has no header row."));
            return new ExceptionSectionParseResult { Entries = entries, Errors = errors };
        }

        var expectedHeader = new List<string>(targetKeyColumns) { "column", "formula", "note" };
        IReadOnlyList<string> header = RowEscaping.SplitRawFields(bodyLines[0]);
        if (!header.SequenceEqual(expectedHeader, StringComparer.Ordinal))
        {
            errors.Add(new TsheetError(sheet, bodyStartLine, null, null, TsheetErrorKind.Contract,
                $"Exception section header [{string.Join(", ", header)}] must be [{string.Join(", ", expectedHeader)}] (target key columns, then column, formula, note)."));
            return new ExceptionSectionParseResult { Entries = entries, Errors = errors };
        }

        var targetColumnNames = new HashSet<string>(targetColumns.Select(c => c.Name), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 1; i < bodyLines.Count; i++)
        {
            int lineNumber = bodyStartLine + i;
            IReadOnlyList<string> rawFields = RowEscaping.SplitRawFields(bodyLines[i]);
            if (rawFields.Count != expectedHeader.Count)
            {
                errors.Add(new TsheetError(sheet, lineNumber, null, null, TsheetErrorKind.Contract,
                    $"Exception row has {rawFields.Count} field(s), expected {expectedHeader.Count}."));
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

            var key = new Dictionary<string, string>(targetKeyColumns.Count, StringComparer.Ordinal);
            bool keyOk = true;
            for (int k = 0; k < targetKeyColumns.Count; k++)
            {
                FieldValue fv = decoded[k];
                if (fv.IsMissing)
                {
                    errors.Add(new TsheetError(sheet, lineNumber, null, targetKeyColumns[k], TsheetErrorKind.Key,
                        "Exception entry's key column must not be missing (backslash-N)."));
                    keyOk = false;
                    continue;
                }
                key[targetKeyColumns[k]] = fv.Text;
            }

            FieldValue columnField = decoded[targetKeyColumns.Count];
            FieldValue formulaField = decoded[targetKeyColumns.Count + 1];
            FieldValue noteField = decoded[targetKeyColumns.Count + 2];

            if (columnField.IsMissing || columnField.Text.Length == 0)
            {
                errors.Add(new TsheetError(sheet, lineNumber, null, null, TsheetErrorKind.Contract, "Exception entry is missing its target column name."));
                continue;
            }
            string column = columnField.Text;
            if (!targetColumnNames.Contains(column))
            {
                errors.Add(new TsheetError(sheet, lineNumber, null, column, TsheetErrorKind.Contract, "Exception entry names unknown column '" + column + "'."));
                continue;
            }

            // C7 §7.1 (v1.5): the entry's key must name a row that actually exists in the target
            // table -- an override that never resolves takes effect nowhere and, unlike an unknown
            // column, was never checked at all before v1.5 (docs/design.md D20). Only checked once
            // every key column is present (keyOk); a missing key column is already its own, more
            // specific error above.
            if (keyOk && !targetRowKeyTokens.Contains(RowKeying.TokenFromValues(targetKeyColumns, key)))
            {
                string display = RowKeying.DisplayFromValues(targetKeyColumns, key);
                errors.Add(new TsheetError(sheet, lineNumber, display, column, TsheetErrorKind.Key,
                    $"Exception entry's key ({display}) does not match any row in table '{sheet}' (C7 §7.1, v1.5)."));
                continue;
            }

            bool hasFormula = !formulaField.IsMissing && formulaField.Text.Length != 0;
            bool hasNote = !noteField.IsMissing && noteField.Text.Length != 0;
            if (!hasFormula && !hasNote)
            {
                errors.Add(new TsheetError(sheet, lineNumber, null, column, TsheetErrorKind.Formula,
                    "Exception entry must set at least one of formula or note (C7 section 7.1, v1.2); both may be set."));
                continue;
            }

            string? formula = null;
            if (hasFormula)
            {
                formula = formulaField.Text;
                Formula.FormulaCheckResult check = Formula.FormulaFunctionAllowList.Check(formula);
                if (!check.IsAllowed)
                {
                    errors.Add(new TsheetError(sheet, lineNumber, null, column, TsheetErrorKind.Formula,
                        "Formula uses disallowed function(s): " + string.Join(", ", check.RejectedFunctionNames) + " (C7 section 5.3)."));
                    continue;
                }

                Formula.FormulaRestrictionCheckResult restrictionCheck = Formula.FormulaFunctionAllowList.CheckRestrictions(formula);
                if (!restrictionCheck.IsOk)
                {
                    errors.Add(new TsheetError(sheet, lineNumber, null, column, TsheetErrorKind.Formula, restrictionCheck.Reason!));
                    continue;
                }

                Formula.FormulaScopeCheckResult scopeCheck = Formula.FormulaScopeValidator.CheckV1Scope(formula, sheet, knownSections);
                if (!scopeCheck.IsInScope)
                {
                    errors.Add(new TsheetError(sheet, lineNumber, null, column, TsheetErrorKind.Formula, scopeCheck.Reason!));
                    continue;
                }
            }

            if (!keyOk)
            {
                continue;
            }

            string dedupeToken = string.Join('|', targetKeyColumns.Select(k => key[k])) + "||" + column;
            if (!seen.Add(dedupeToken))
            {
                errors.Add(new TsheetError(sheet, lineNumber, null, column, TsheetErrorKind.Key,
                    "This cell is already overridden by an earlier entry in this exception section (C7 section 7.1: override is one level only)."));
                continue;
            }

            entries.Add(new TsheetExceptionEntry(key, column, formula, hasNote ? noteField.Text : null, lineNumber));
        }

        return new ExceptionSectionParseResult { Entries = entries, Errors = errors };
    }
}
