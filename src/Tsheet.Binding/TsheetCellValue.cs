using Tsheet.Core;

namespace Tsheet.Binding;

/// <summary>Typed snapshot of a single cell read from a <see cref="TsheetRow"/>.</summary>
public readonly struct TsheetCellValue
{
    private readonly string? _stringValue;
    private readonly string? _rawText;

    public TsheetCellValue(
        ColumnTypeKind columnKind,
        bool isMissing,
        long intValue,
        decimal fixedValue,
        string stringValue,
        DateTime dateValue,
        string rawText)
    {
        ColumnKind = columnKind;
        IsMissing = isMissing;
        IntValue = intValue;
        FixedValue = fixedValue;
        _stringValue = stringValue ?? string.Empty;
        DateValue = dateValue;
        _rawText = rawText ?? string.Empty;
    }

    public ColumnTypeKind ColumnKind { get; }

    public bool IsMissing { get; }

    public long IntValue { get; }

    public decimal FixedValue { get; }

    public string StringValue => _stringValue ?? string.Empty;

    public DateTime DateValue { get; }

    public string RawText => _rawText ?? string.Empty;
}
