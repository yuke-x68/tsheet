using Tsheet.Core;

namespace Tsheet.Binding;

/// <summary>Strongly-typed base class for custom cell value converters.</summary>
public abstract class TsheetValueConverter<T> : ITsheetValueConverter
{
    public Type TargetType => typeof(T);

    public virtual bool HandlesMissing => false;

    public abstract bool CanReadColumnKind(ColumnTypeKind columnKind, bool allowStringParse);

    public abstract bool TryConvert(in TsheetCellValue cell, bool allowStringParse, out T value, out string errorMessage);

    bool ITsheetValueConverter.TryConvert(in TsheetCellValue cell, bool allowStringParse, out object? value, out string errorMessage)
    {
        if (TryConvert(in cell, allowStringParse, out T typedValue, out errorMessage))
        {
            value = typedValue;
            return true;
        }

        value = null;
        return false;
    }
}
