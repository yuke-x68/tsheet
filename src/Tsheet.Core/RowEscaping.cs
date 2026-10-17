namespace Tsheet.Core;

/// <summary>
/// Row-level half of C7 §4.1: splitting/joining TSV fields, recognizing the lone <c>---</c>
/// section-delimiter line, and applying the one row-level escape rule that cannot be decided
/// per-field — <c>\-</c> is only emitted when the fully-encoded row would otherwise collide with
/// the delimiter line, never "just in case" (C7 §4.1's "不要なエスケープを出さない").
/// </summary>
internal static class RowEscaping
{
    private const string Delimiter = "---";

    public static bool IsDelimiterLine(string line) => line == Delimiter;

    public static IReadOnlyList<string> SplitRawFields(string line) => line.Split('\t');

    public static FieldValue[] DecodeRow(IReadOnlyList<string> rawFields)
    {
        var result = new FieldValue[rawFields.Count];
        for (int i = 0; i < rawFields.Count; i++)
        {
            result[i] = FieldEscaping.Decode(rawFields[i], isFirstFieldOfRow: i == 0);
        }
        return result;
    }

    /// <summary>
    /// Encodes a full row of decoded values to one TSV line. Only escapes the first field's
    /// leading character as <c>\-</c> when the naive (unescaped-for-that-purpose) line would be
    /// exactly <c>---</c> — the sole case where a data row could be confused with a section
    /// delimiter, since any row with two or more fields contains a real tab and can never equal
    /// the three-character delimiter.
    /// </summary>
    public static string EncodeRow(IReadOnlyList<FieldValue> values)
    {
        var fields = new string[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            fields[i] = FieldEscaping.Encode(values[i]);
        }

        string line = string.Join('\t', fields);
        if (line == Delimiter)
        {
            fields[0] = "\\-" + fields[0].Substring(1);
            line = string.Join('\t', fields);
        }
        return line;
    }
}
