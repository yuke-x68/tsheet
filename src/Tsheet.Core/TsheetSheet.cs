namespace Tsheet.Core;

/// <summary>A parsed <c>mode: table</c> section (C7 §8.3).</summary>
public sealed class TsheetSheet
{
    public string Name { get; }
    public IReadOnlyList<string> Key { get; }
    public IReadOnlyList<TsheetColumn> Columns { get; }

    /// <summary>Rows in file order (C7 §4, §8.1). Only rows that parsed and type-checked
    /// cleanly are included; rows with errors are omitted here and reported in
    /// <see cref="TsheetReadResult.Errors"/> instead (C7 §8.2: no partial success).</summary>
    public IReadOnlyList<TsheetRow> Rows { get; }

    internal TsheetSheet(string name, IReadOnlyList<string> key, IReadOnlyList<TsheetColumn> columns, IReadOnlyList<TsheetRow> rows)
    {
        Name = name;
        Key = key;
        Columns = columns;
        Rows = rows;
    }
}
