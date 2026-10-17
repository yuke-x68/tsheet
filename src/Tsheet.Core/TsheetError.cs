namespace Tsheet.Core;

/// <summary>One failure found while reading a document (C7 §8.3). Readers collect every error
/// they can before reporting failure; they do not stop at the first one (C7 §8.2).</summary>
public sealed class TsheetError
{
    public string Sheet { get; }
    public int? Line { get; }
    public string? RowKey { get; }
    public string? Column { get; }
    public TsheetErrorKind Kind { get; }
    public string Message { get; }

    public TsheetError(string sheet, int? line, string? rowKey, string? column, TsheetErrorKind kind, string message)
    {
        Sheet = sheet;
        Line = line;
        RowKey = rowKey;
        Column = column;
        Kind = kind;
        Message = message;
    }

    /// <summary>task014 C1/C3: <see cref="RowKey"/> and <see cref="Column"/> are structured
    /// fields on this type already (C7 §8.3), but were never actually surfaced in the printed
    /// form the CLI hands to a person on stderr (<see cref="Message"/> alone, e.g. a type
    /// violation's "Value 'X' is not a valid 'int'.", never names which row or column) --
    /// appending them here, when present, is what makes "全件集めてから失敗" (C7 §8.2) actually
    /// actionable instead of forcing a person to search the whole sheet for the one bad
    /// cell.</summary>
    public override string ToString()
    {
        string loc = Line is { } l ? $"{Sheet}:{l}" : Sheet;
        loc = (RowKey, Column) switch
        {
            (not null, not null) => $"{loc}[{RowKey}].{Column}",
            (not null, null) => $"{loc}[{RowKey}]",
            (null, not null) => $"{loc}.{Column}",
            (null, null) => loc,
        };
        return $"[{Kind}] {loc}: {Message}";
    }
}
