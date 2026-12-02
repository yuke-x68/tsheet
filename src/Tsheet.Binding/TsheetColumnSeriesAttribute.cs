namespace Tsheet.Binding;

/// <summary>Binds an array field or writable property (<c>T[]</c>) to a contiguous numbered series
/// of columns (for example <c>arg1</c> through <c>arg3</c>).</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class TsheetColumnSeriesAttribute : Attribute
{
    public TsheetColumnSeriesAttribute(string prefix, int startIndex, int count)
    {
        if (string.IsNullOrWhiteSpace(prefix))
        {
            throw new ArgumentException("Column series prefix must not be null or whitespace.", nameof(prefix));
        }
        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "Column series count must be at least 1.");
        }
        if ((long)startIndex + count - 1 > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "Column series end index exceeds int.MaxValue.");
        }

        Prefix = prefix;
        StartIndex = startIndex;
        Count = count;
    }

    public string Prefix { get; }

    public int StartIndex { get; }

    public int Count { get; }

    public TsheetMissingPolicy Missing { get; set; } = TsheetMissingPolicy.Error;

    public bool AllowStringParse { get; set; }

    public TsheetEnumMatchMode EnumMatch { get; set; } = TsheetEnumMatchMode.Auto;
}
