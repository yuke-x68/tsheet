using Tsheet.Core;

namespace Tsheet.Binding;

/// <summary>Converts a <see cref="TsheetCellValue"/> into a target C# type.</summary>
public interface ITsheetValueConverter
{
    Type TargetType { get; }

    /// <summary>When <see langword="true"/>, missing cells (<c>\N</c>) are passed to
    /// <see cref="TryConvert"/> even if the bound member specifies
    /// <see cref="TsheetMissingPolicy.Error"/> or <see cref="TsheetMissingPolicy.UseDefault"/>.</summary>
    bool HandlesMissing { get; }

    bool CanReadColumnKind(ColumnTypeKind columnKind, bool allowStringParse);

    bool TryConvert(in TsheetCellValue cell, bool allowStringParse, out object? value, out string errorMessage);
}
