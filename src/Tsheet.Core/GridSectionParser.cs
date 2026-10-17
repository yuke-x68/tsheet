namespace Tsheet.Core;

/// <summary>
/// Best-effort decode of a <c>mode: grid</c> section's body into <see cref="TsheetGridCell"/>
/// (address, value, formula -- one cell per line, per C7 §7.2). This is deliberately lenient:
/// C7 §7.2 says the importer does not read grid sections, so nothing found here may ever turn
/// into a <see cref="TsheetError"/> or flip <see cref="TsheetReadResult.Ok"/> to false. A line
/// that does not fit the shape, or a field whose escapes don't decode, is skipped (or passed
/// through as raw text) rather than failing the read.
/// </summary>
internal static class GridSectionParser
{
    public static IReadOnlyList<TsheetGridCell> Parse(IReadOnlyList<string> bodyLines)
    {
        var cells = new List<TsheetGridCell>(bodyLines.Count);
        foreach (string line in bodyLines)
        {
            IReadOnlyList<string> raw = RowEscaping.SplitRawFields(line);
            if (raw.Count != 3)
            {
                continue;
            }

            string address = DecodeLenient(raw[0], isFirstFieldOfRow: true);
            if (address.Length == 0)
            {
                continue;
            }

            string valueText = DecodeLenient(raw[1], isFirstFieldOfRow: false);
            string formulaText = DecodeLenient(raw[2], isFirstFieldOfRow: false);

            cells.Add(new TsheetGridCell(
                address,
                valueText.Length == 0 ? null : valueText,
                formulaText.Length == 0 ? null : formulaText));
        }
        return cells;
    }

    private static string DecodeLenient(string rawField, bool isFirstFieldOfRow)
    {
        try
        {
            FieldValue fv = FieldEscaping.Decode(rawField, isFirstFieldOfRow);
            return fv.IsMissing ? string.Empty : fv.Text;
        }
        catch (FormatException)
        {
            // Grid content is never validated (C7 §7.2); fall back to the raw text rather than
            // failing a read that C7 says must not depend on grid content at all.
            return rawField;
        }
    }
}
