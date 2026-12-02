namespace Tsheet.Binding;

/// <summary>A single schema validation or cell binding error.</summary>
public sealed class TsheetBindError
{
    public TsheetBindError(string location, string columnName, string message)
    {
        Location = location ?? string.Empty;
        ColumnName = columnName ?? string.Empty;
        Message = message ?? string.Empty;
    }

    /// <summary>Sheet name (for schema errors) or <c>sheet[key=val]</c> (for row errors).</summary>
    public string Location { get; }

    /// <summary>Column name associated with the error, or an empty string if not specific to a column.</summary>
    public string ColumnName { get; }

    public string Message { get; }

    public override string ToString()
    {
        if (Location.Length > 0 && ColumnName.Length > 0)
        {
            return $"{Location}.{ColumnName}: {Message}";
        }
        if (Location.Length > 0)
        {
            return $"{Location}: {Message}";
        }
        if (ColumnName.Length > 0)
        {
            return $"{ColumnName}: {Message}";
        }
        return Message;
    }
}
