namespace Tsheet.Formula;

/// <summary>
/// Thrown when a formula references a structured-reference column name that does not exist
/// in the supplied <see cref="TableContext"/>. Unknown columns must fail loudly rather than
/// pass through unchanged, because a silently-passed-through structured reference would
/// evaluate as a different (wrong) A1 expression once the sheet is generated.
/// </summary>
public sealed class UnknownColumnException : Exception
{
    public string TableName { get; }
    public string ColumnName { get; }

    public UnknownColumnException(string tableName, string columnName)
        : base($"Table '{tableName}' has no column named '{columnName}'.")
    {
        TableName = tableName;
        ColumnName = columnName;
    }
}
