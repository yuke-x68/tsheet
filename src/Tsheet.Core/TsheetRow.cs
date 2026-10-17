using System.Globalization;

namespace Tsheet.Core;

/// <summary>A single data row of a table section (C7 §8.3). Typed accessors throw on missing
/// values — call <see cref="IsMissing"/> first, per C7 §8.3's "no default value for missing"
/// rule (returning a default would be reporting success where §3.1 requires the caller to know
/// the field was <c>\N</c>).</summary>
public sealed class TsheetRow
{
    public int Ordinal { get; }

    private readonly IReadOnlyDictionary<string, FieldValue> _fields;
    private readonly IReadOnlyDictionary<string, ColumnType> _types;

    internal TsheetRow(int ordinal, IReadOnlyDictionary<string, FieldValue> fields, IReadOnlyDictionary<string, ColumnType> types)
    {
        Ordinal = ordinal;
        _fields = fields;
        _types = types;
    }

    private FieldValue Field(string column)
    {
        if (!_fields.TryGetValue(column, out FieldValue value))
        {
            throw new ArgumentException($"Unknown column '{column}'.", nameof(column));
        }
        return value;
    }

    public bool IsMissing(string column) => Field(column).IsMissing;

    /// <summary>The cell's raw decoded field value (text plus missing-ness), bypassing
    /// type-specific parsing. Used internally by diff/merge (task006b), which compares and
    /// reconstructs cells generically without needing a column's declared type: C7 §4.1 already
    /// guarantees the decoded text is the canonical value regardless of which type a column
    /// declares.</summary>
    internal FieldValue RawField(string column) => Field(column);

    public string GetString(string column)
    {
        RequireType(column, ColumnTypeKind.Str);
        FieldValue f = Field(column);
        if (f.IsMissing)
        {
            throw new InvalidOperationException($"Column '{column}' is missing (\\N) in row {Ordinal}; check IsMissing first.");
        }
        return f.Text;
    }

    public long GetInt(string column)
    {
        RequireType(column, ColumnTypeKind.Int);
        return long.Parse(NonMissingText(column), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    public decimal GetFixed(string column)
    {
        ColumnType type = RequireType(column, ColumnTypeKind.Fixed);
        double value = double.Parse(NonMissingText(column), NumberStyles.Float, CultureInfo.InvariantCulture);
        return FixedPointRounding.RoundAwayFromZero(value, type.FixedDigits);
    }

#if NET
    /// <summary>net10.0-only (task015 A6): <see cref="DateOnly"/> is not in netstandard2.1's
    /// reference surface. <see cref="GetDateTime"/> is the equivalent available on both
    /// TargetFrameworks -- this method is not replaced with a "similar" netstandard2.1 substitute
    /// under the same name; it simply does not exist there.</summary>
    public DateOnly GetDate(string column)
    {
        RequireType(column, ColumnTypeKind.Date);
        return DateOnly.ParseExact(NonMissingText(column), "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
#endif

    /// <summary>The date column's value as a <see cref="DateTime"/> at midnight (00:00). Available
    /// on both TargetFrameworks (task015 A6); <see cref="GetDate"/> (net10.0-only, <see
    /// cref="DateOnly"/>) is the richer accessor where <see cref="DateOnly"/> is available.</summary>
    public DateTime GetDateTime(string column)
    {
        RequireType(column, ColumnTypeKind.Date);
        return DateTime.ParseExact(NonMissingText(column), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None);
    }

    public string GetEnum(string column)
    {
        RequireType(column, ColumnTypeKind.Enum);
        return NonMissingText(column).Trim();
    }

    private string NonMissingText(string column)
    {
        FieldValue f = Field(column);
        if (f.IsMissing)
        {
            throw new InvalidOperationException($"Column '{column}' is missing (\\N) in row {Ordinal}; check IsMissing first.");
        }
        return f.Text;
    }

    private ColumnType RequireType(string column, ColumnTypeKind expected)
    {
        if (!_types.TryGetValue(column, out ColumnType? type))
        {
            throw new ArgumentException($"Unknown column '{column}'.", nameof(column));
        }
        if (type.Kind != expected)
        {
            throw new InvalidOperationException($"Column '{column}' has type {type.Kind}, not {expected}.");
        }
        return type;
    }
}
