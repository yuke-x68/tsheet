namespace Tsheet.Formula;

/// <summary>
/// Describes where a table lives on a sheet, so structured references (which name columns,
/// not positions) can be expanded to A1 and folded back.
/// </summary>
public sealed class TableContext
{
    public string TableName { get; }

    /// <summary>Column names in left-to-right sheet order.</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>1-based sheet column index of the table's first (leftmost) column.</summary>
    public int FirstColumnIndex { get; }

    /// <summary>1-based sheet row index of the first data row (i.e. the row below the header).</summary>
    public int FirstDataRow { get; }

    /// <summary>1-based sheet row index of the last data row.</summary>
    public int LastDataRow { get; }

    public TableContext(string tableName, IReadOnlyList<string> columns, int firstColumnIndex, int firstDataRow, int lastDataRow)
    {
        if (string.IsNullOrEmpty(tableName))
        {
            throw new ArgumentException("Table name must not be empty.", nameof(tableName));
        }
        if (columns is null || columns.Count == 0)
        {
            throw new ArgumentException("Table must have at least one column.", nameof(columns));
        }
        if (firstColumnIndex < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(firstColumnIndex), "Column index must be 1-based (>= 1).");
        }
        if (firstDataRow < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(firstDataRow), "Row index must be 1-based (>= 1).");
        }
        if (lastDataRow < firstDataRow)
        {
            throw new ArgumentException("lastDataRow must be >= firstDataRow.", nameof(lastDataRow));
        }

        TableName = tableName;
        Columns = columns;
        FirstColumnIndex = firstColumnIndex;
        FirstDataRow = firstDataRow;
        LastDataRow = lastDataRow;
    }

    /// <summary>0-based position of <paramref name="columnName"/> within <see cref="Columns"/>.</summary>
    /// <exception cref="UnknownColumnException">The table has no column with this exact name.</exception>
    public int ColumnPosition(string columnName)
    {
        for (int i = 0; i < Columns.Count; i++)
        {
            if (string.Equals(Columns[i], columnName, StringComparison.Ordinal))
            {
                return i;
            }
        }
        throw new UnknownColumnException(TableName, columnName);
    }

    /// <summary>1-based sheet column index for <paramref name="columnName"/>.</summary>
    /// <exception cref="UnknownColumnException">The table has no column with this exact name.</exception>
    public int SheetColumnIndex(string columnName) => FirstColumnIndex + ColumnPosition(columnName);

    /// <summary>The column name at 1-based sheet column <paramref name="sheetColumnIndex"/>, or null if outside the table.</summary>
    public string? ColumnNameAt(int sheetColumnIndex)
    {
        int pos = sheetColumnIndex - FirstColumnIndex;
        if (pos < 0 || pos >= Columns.Count)
        {
            return null;
        }
        return Columns[pos];
    }
}
