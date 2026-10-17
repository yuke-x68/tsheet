namespace Tsheet.Core;

/// <summary>
/// One row of a <c>mode: exceptions</c> section (C7 §7.1): a single cell override, keyed by the
/// target table's key column(s), naming the column it overrides, and carrying exactly one of a
/// replacement formula or a note. Notes are documentation only — C7 §7.1 excludes them from
/// evaluation.
/// </summary>
public sealed class TsheetExceptionEntry
{
    /// <summary>The target row's key, as (key column name -> value), in the target table's key order.</summary>
    public IReadOnlyDictionary<string, string> Key { get; }

    public string Column { get; }

    /// <summary>Replacement formula (structured-reference form), or null if this entry is a note.</summary>
    public string? Formula { get; }

    /// <summary>Free-text note, or null if this entry carries a formula. Never evaluated (C7 §7.1).</summary>
    public string? Note { get; }

    public int Line { get; }

    public TsheetExceptionEntry(IReadOnlyDictionary<string, string> key, string column, string? formula, string? note, int line)
    {
        Key = key;
        Column = column;
        Formula = formula;
        Note = note;
        Line = line;
    }
}
