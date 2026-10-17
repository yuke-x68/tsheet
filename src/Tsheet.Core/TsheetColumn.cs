namespace Tsheet.Core;

/// <summary>A column declared in a table section's front matter (C7 §2, §4).</summary>
public sealed class TsheetColumn
{
    public string Name { get; }
    public ColumnType Type { get; }

    /// <summary>The column's formula in structured-reference form (C7 §5.1), or null if this is
    /// a plain data column. A formula column's body cells are always empty (C7 §4).</summary>
    public string? Formula { get; }

    public bool IsFormula => Formula is not null;

    public TsheetColumn(string name, ColumnType type, string? formula)
    {
        Name = name;
        Type = type;
        Formula = formula;
    }
}
