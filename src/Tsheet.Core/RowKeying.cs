namespace Tsheet.Core;

/// <summary>Shared row-correspondence helper for diff and merge (task006b, C7 §6): rows never
/// correspond by position, only by their declared <c>key</c> column(s). Parsing has already
/// rejected duplicate keys within a single document (C7 §6), so a key token is unique within any
/// one <see cref="TsheetReadResult"/>'s sheet.</summary>
internal static class RowKeying
{
    /// <summary>Separates key parts in <see cref="Token"/>: U+0001, a control character outside
    /// C7's escape vocabulary (§4.1 only defines tab/LF/CR/backslash/\N/\uXXXX), used only to keep
    /// an accidental substring collision between adjacent key columns extremely unlikely.
    /// Internal (not private) so <see cref="TsheetEditor"/> can build tokens from raw key values
    /// it has not wrapped in a <see cref="TsheetRow"/> yet (a not-yet-appended row, a
    /// <c>Remove</c> key list) that still have to agree with <see cref="Token"/>'s tokens for
    /// existing rows.</summary>
    internal static readonly char Separator = Convert.ToChar(1);

    /// <summary>An opaque, comparable token identifying a row by its key column values. Uses the
    /// raw decoded field text (not a type-specific formatted value) so it agrees with
    /// <see cref="TsheetRow.RawField"/>-based cell comparisons.</summary>
    public static string Token(IReadOnlyList<string> keyColumns, TsheetRow row)
    {
        var parts = new string[keyColumns.Count];
        for (int i = 0; i < keyColumns.Count; i++)
        {
            FieldValue fv = row.RawField(keyColumns[i]);
            parts[i] = fv.IsMissing ? "MISSING" : fv.Text;
        }
        return string.Join(Separator, parts);
    }

    /// <summary>A human-readable rendering of a row's key, e.g. <c>id=goblin</c> or
    /// <c>id=goblin,region=jp</c> for a composite key.</summary>
    public static string Display(IReadOnlyList<string> keyColumns, TsheetRow row)
    {
        var parts = new string[keyColumns.Count];
        for (int i = 0; i < keyColumns.Count; i++)
        {
            FieldValue fv = row.RawField(keyColumns[i]);
            parts[i] = $"{keyColumns[i]}={(fv.IsMissing ? "\\N" : fv.Text)}";
        }
        return string.Join(",", parts);
    }

    /// <summary>A <see cref="Token"/>-compatible token built directly from a decoded row's raw
    /// fields (task019 C2) -- for <see cref="TableSectionParser"/>'s own row-decoding pass, which
    /// has not (and for an otherwise-invalid row, never will) wrap the row in a
    /// <see cref="TsheetRow"/>. Callers must already know every key column decoded to a present
    /// (non-missing) value; unlike <see cref="Token"/>, this has no "MISSING" fallback, since a
    /// row with a missing key column is never a row this method should be called for (there is no
    /// real key to record -- C7 §6 already fails that row on its own).</summary>
    public static string Token(IReadOnlyList<string> keyColumns, IReadOnlyDictionary<string, int> columnIndex, FieldValue[] decoded)
    {
        var parts = new string[keyColumns.Count];
        for (int i = 0; i < keyColumns.Count; i++)
        {
            parts[i] = decoded[columnIndex[keyColumns[i]]].Text;
        }
        return string.Join(Separator, parts);
    }

    /// <summary>A <see cref="Token"/>-compatible token built from raw key-column values that are
    /// not (yet) wrapped in a <see cref="TsheetRow"/> -- e.g. an exception-section entry's own key
    /// (C7 §7.1, v1.5), which must be comparable against a target table row's <see cref="Token"/>
    /// to tell whether the entry's key actually resolves to an existing row. Same column order and
    /// <see cref="Separator"/> as <see cref="Token"/> so the two are directly comparable; kept here
    /// rather than re-implemented at each call site (a second, drifting way to build the same key
    /// is exactly the failure this method exists to rule out).</summary>
    public static string TokenFromValues(IReadOnlyList<string> keyColumns, IReadOnlyDictionary<string, string> values)
    {
        var parts = new string[keyColumns.Count];
        for (int i = 0; i < keyColumns.Count; i++)
        {
            parts[i] = values[keyColumns[i]];
        }
        return string.Join(Separator, parts);
    }

    /// <summary>A <see cref="Display"/>-compatible rendering for raw key-column values not (yet)
    /// wrapped in a <see cref="TsheetRow"/> (see <see cref="TokenFromValues"/>).</summary>
    public static string DisplayFromValues(IReadOnlyList<string> keyColumns, IReadOnlyDictionary<string, string> values)
    {
        var parts = new string[keyColumns.Count];
        for (int i = 0; i < keyColumns.Count; i++)
        {
            parts[i] = $"{keyColumns[i]}={values[keyColumns[i]]}";
        }
        return string.Join(",", parts);
    }
}
