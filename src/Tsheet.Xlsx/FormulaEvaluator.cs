using System.Globalization;
using ClosedXML.Excel;
using Tsheet.Core;

namespace Tsheet.Xlsx;

/// <summary>
/// Evaluates a C7 document's formula columns and returns their values -- the library half of the
/// CLI's <c>eval</c> command (task006a). C7 §1's "計算結果を保存しない" line means these values
/// have nowhere to live in the text; this exists purely so a consumer (the CLI, or anything else)
/// can read them without hand-rolling xlsx generation and evaluation itself.
///
/// Reuses <see cref="XlsxGenerator"/> rather than duplicating its column/formula/table-context
/// wiring: the generated workbook already carries every formula, correctly expanded to A1 (D3)
/// and evaluated (D4), so this only has to read cell values back out and format them per the
/// column's C7 §3 type -- the same formatting <see cref="XlsxReader"/> already uses for data
/// cells.
/// </summary>
public static class FormulaEvaluator
{
    public static EvaluationResult Evaluate(TsheetReadResult document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!document.Ok)
        {
            throw new ArgumentException(
                "Cannot evaluate a C7 document with read errors: " + string.Join("; ", document.Errors.Select(e => e.Message)),
                nameof(document));
        }

        byte[] xlsxBytes = XlsxGenerator.Generate(document);
        using var workbook = new XLWorkbook(new MemoryStream(xlsxBytes));
        // D11: ClosedXML cannot evaluate XLOOKUP natively, so any XLOOKUP cell's formula is
        // swapped (in memory only) to its translated equivalent before recalculation.
        XLookupRecalculation.PrepareForRecalculation(workbook.Worksheets);
        // Fresh evaluation via tsheet's own evaluator (D1), not whatever cached <v> the workbook
        // happened to serialize with -- eval's job is "what does the formula compute", the same
        // question C7 §5.4 asks on the absorb side.
        workbook.RecalculateAllFormulas();

        var errors = new List<TsheetError>();
        var sheets = new List<EvaluatedSheet>();

        foreach (TsheetSheet sheet in document.Sheets)
        {
            if (!sheet.Columns.Any(c => c.IsFormula))
            {
                continue;
            }

            IXLWorksheet ws = workbook.Worksheet(sheet.Name);
            var rows = new List<EvaluatedRow>(sheet.Rows.Count);

            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                TsheetRow row = sheet.Rows[r];
                int sheetRow = 2 + r;
                string? rowKeyDisplay = sheet.Key.Count > 0 ? FormatRowKeyDisplay(sheet, row) : null;

                var values = new Dictionary<string, string>();
                for (int c = 0; c < sheet.Columns.Count; c++)
                {
                    TsheetColumn col = sheet.Columns[c];
                    if (!col.IsFormula)
                    {
                        continue;
                    }

                    IXLCell cell = ws.Cell(sheetRow, c + 1);
                    if (cell.Value.IsError)
                    {
                        errors.Add(new TsheetError(sheet.Name, null, rowKeyDisplay, col.Name, TsheetErrorKind.Evaluation,
                            $"Formula cell evaluates to an error ({cell.Value.GetError()})."));
                        continue;
                    }

                    if (!TryFormatValue(cell, col.Type, out string formatted, out string? formatError))
                    {
                        errors.Add(new TsheetError(sheet.Name, null, rowKeyDisplay, col.Name, TsheetErrorKind.Evaluation,
                            formatError ?? $"Formula cell does not evaluate to a valid {col.Type.ToSpec()} ({cell.Value.Type}: {cell.Value})."));
                        continue;
                    }

                    values[col.Name] = formatted;
                }

                rows.Add(new EvaluatedRow(row.Ordinal, rowKeyDisplay, values));
            }

            IReadOnlyList<string> formulaColumns = sheet.Columns.Where(c => c.IsFormula).Select(c => c.Name).ToList();
            sheets.Add(new EvaluatedSheet(sheet.Name, formulaColumns, rows));
        }

        return new EvaluationResult(errors, sheets);
    }

    private static bool TryFormatValue(IXLCell cell, ColumnType type, out string formatted, out string? errorMessage)
    {
        XLCellValue value = cell.Value;
        switch (type.Kind)
        {
            case ColumnTypeKind.Str:
            case ColumnTypeKind.Enum:
                formatted = value.IsText ? value.GetText() : cell.GetString();
                errorMessage = null;
                return true;

            case ColumnTypeKind.Int:
                if (value.IsNumber)
                {
                    double num = value.GetNumber();
                    if (!double.IsNaN(num) && !double.IsInfinity(num))
                    {
                        try
                        {
                            formatted = checked((long)Math.Round(num, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
                            errorMessage = null;
                            return true;
                        }
                        catch (OverflowException)
                        {
                            // Fall through to report as an evaluation error.
                        }
                    }
                }
                formatted = string.Empty;
                errorMessage = $"Formula cell does not evaluate to a valid int ({value.Type}: {value}).";
                return false;

            case ColumnTypeKind.Fixed:
                if (value.IsNumber)
                {
                    double num = value.GetNumber();
                    if (!double.IsNaN(num) && !double.IsInfinity(num))
                    {
                        try
                        {
                            formatted = FixedPointRounding.Format(num, type.FixedDigits);
                            errorMessage = null;
                            return true;
                        }
                        catch (OverflowException)
                        {
                            // Fall through to report as an evaluation error.
                        }
                    }
                }
                formatted = string.Empty;
                errorMessage = $"Formula cell does not evaluate to a valid {type.ToSpec()} ({value.Type}: {value}).";
                return false;

            case ColumnTypeKind.Date:
                if (value.IsDateTime)
                {
                    formatted = DateOnly.FromDateTime(value.GetDateTime()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    errorMessage = null;
                    return true;
                }

                // ClosedXML's RecalculateAllFormulas returns Excel serial numbers (XLDataType.Number)
                // for date formulas such as DATE(...) and DATEVALUE(...), even when the cell carries a
                // date display format.
                if (value.IsNumber)
                {
                    double serial = value.GetNumber();
                    if (!double.IsNaN(serial) && !double.IsInfinity(serial))
                    {
                        try
                        {
                            formatted = DateOnly.FromDateTime(DateTime.FromOADate(serial)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                            errorMessage = null;
                            return true;
                        }
                        catch (ArgumentException)
                        {
                            // Out of DateTime.FromOADate range; report as an evaluation error.
                        }
                    }
                }

                formatted = string.Empty;
                errorMessage = $"Formula cell does not evaluate to a valid date ({value.Type}: {value}).";
                return false;

            default:
                throw new InvalidOperationException($"Unknown column type kind {type.Kind}.");
        }
    }

    private static string FormatRowKeyDisplay(TsheetSheet sheet, TsheetRow row) =>
        string.Join(",", sheet.Key.Select(k => row.IsMissing(k) ? "\\N" : KeyValueText(row, sheet.Columns.First(c => c.Name == k))));

    private static string KeyValueText(TsheetRow row, TsheetColumn col) => col.Type.Kind switch
    {
        ColumnTypeKind.Str => row.GetString(col.Name),
        ColumnTypeKind.Int => row.GetInt(col.Name).ToString(CultureInfo.InvariantCulture),
        ColumnTypeKind.Fixed => row.GetFixed(col.Name).ToString(CultureInfo.InvariantCulture),
        ColumnTypeKind.Date => row.GetDate(col.Name).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ColumnTypeKind.Enum => row.GetEnum(col.Name),
        _ => throw new InvalidOperationException($"Unknown column type kind {col.Type.Kind}."),
    };
}
