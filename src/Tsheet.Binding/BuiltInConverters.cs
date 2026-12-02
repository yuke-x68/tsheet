using System.Globalization;
using Tsheet.Core;

namespace Tsheet.Binding;

internal static class BuiltInConverters
{
    public static bool IsSupported(Type type)
    {
        return type == typeof(string)
            || type == typeof(int)
            || type == typeof(long)
            || type == typeof(bool)
            || type == typeof(float)
            || type == typeof(double)
            || type == typeof(decimal)
            || type == typeof(DateTime)
            || type.IsEnum;
    }

    public static bool ValidateColumnCompatibility(
        Type targetType,
        TsheetColumn column,
        bool allowStringParse,
        TsheetEnumMatchMode enumMatch,
        out string errorMessage)
    {
        ColumnTypeKind kind = column.Type.Kind;

        if (targetType == typeof(string))
        {
            if (kind == ColumnTypeKind.Str || kind == ColumnTypeKind.Enum)
            {
                errorMessage = string.Empty;
                return true;
            }
            errorMessage = IncompatibleMessage(column, targetType, allowStringParse);
            return false;
        }

        if (targetType == typeof(int) || targetType == typeof(long))
        {
            if (kind == ColumnTypeKind.Int || (kind == ColumnTypeKind.Str && allowStringParse))
            {
                errorMessage = string.Empty;
                return true;
            }
            errorMessage = IncompatibleMessage(column, targetType, allowStringParse);
            return false;
        }

        if (targetType == typeof(float) || targetType == typeof(double) || targetType == typeof(decimal))
        {
            if (kind == ColumnTypeKind.Int || kind == ColumnTypeKind.Fixed || (kind == ColumnTypeKind.Str && allowStringParse))
            {
                errorMessage = string.Empty;
                return true;
            }
            errorMessage = IncompatibleMessage(column, targetType, allowStringParse);
            return false;
        }

        if (targetType == typeof(DateTime))
        {
            if (kind == ColumnTypeKind.Date || (kind == ColumnTypeKind.Str && allowStringParse))
            {
                errorMessage = string.Empty;
                return true;
            }
            errorMessage = IncompatibleMessage(column, targetType, allowStringParse);
            return false;
        }

        if (targetType == typeof(bool))
        {
            if (kind == ColumnTypeKind.Int || (kind == ColumnTypeKind.Str && allowStringParse))
            {
                errorMessage = string.Empty;
                return true;
            }
            if (kind == ColumnTypeKind.Enum)
            {
                var invalidValues = new List<string>();
                foreach (string ev in column.Type.EnumValues)
                {
                    if (!TryParseBoolString(ev, out _))
                    {
                        invalidValues.Add(ev);
                    }
                }
                if (invalidValues.Count == 0)
                {
                    errorMessage = string.Empty;
                    return true;
                }
                errorMessage = $"Column '{column.Name}' ({column.Type.ToSpec()}) contains non-boolean enum value(s) [{string.Join(", ", invalidValues)}] and cannot bind to 'Boolean'.";
                return false;
            }
            errorMessage = IncompatibleMessage(column, targetType, allowStringParse);
            return false;
        }

        if (targetType.IsEnum)
        {
            return ValidateEnumCompatibility(targetType, column, allowStringParse, enumMatch, out errorMessage);
        }

        errorMessage = $"No built-in converter exists for type '{targetType.Name}'.";
        return false;
    }

    private static bool ValidateEnumCompatibility(
        Type enumType,
        TsheetColumn column,
        bool allowStringParse,
        TsheetEnumMatchMode enumMatch,
        out string errorMessage)
    {
        ColumnTypeKind kind = column.Type.Kind;

        switch (enumMatch)
        {
            case TsheetEnumMatchMode.Auto:
                if (kind == ColumnTypeKind.Int)
                {
                    errorMessage = string.Empty;
                    return true;
                }
                if (kind == ColumnTypeKind.Enum)
                {
                    return ValidateEnumMemberList(enumType, column, out errorMessage);
                }
                if (kind == ColumnTypeKind.Str && allowStringParse)
                {
                    errorMessage = string.Empty;
                    return true;
                }
                errorMessage = IncompatibleMessage(column, enumType, allowStringParse);
                return false;

            case TsheetEnumMatchMode.ByName:
                if (kind == ColumnTypeKind.Enum)
                {
                    return ValidateEnumMemberList(enumType, column, out errorMessage);
                }
                if (kind == ColumnTypeKind.Str && allowStringParse)
                {
                    errorMessage = string.Empty;
                    return true;
                }
                errorMessage = $"Column '{column.Name}' has type '{column.Type.ToSpec()}', which is incompatible with enum '{enumType.Name}' using EnumMatch={enumMatch} (AllowStringParse={allowStringParse}).";
                return false;

            case TsheetEnumMatchMode.ByInt:
                if (kind == ColumnTypeKind.Int || (kind == ColumnTypeKind.Str && allowStringParse))
                {
                    errorMessage = string.Empty;
                    return true;
                }
                errorMessage = $"Column '{column.Name}' has type '{column.Type.ToSpec()}', which is incompatible with enum '{enumType.Name}' using EnumMatch={enumMatch} (AllowStringParse={allowStringParse}).";
                return false;

            default:
                errorMessage = $"Unsupported TsheetEnumMatchMode value '{enumMatch}'.";
                return false;
        }
    }

    private static bool ValidateEnumMemberList(Type enumType, TsheetColumn column, out string errorMessage)
    {
        EnumMetadata meta = EnumMetadata.For(enumType);
        var sheetValues = new HashSet<string>(column.Type.EnumValues, StringComparer.Ordinal);

        var extraInSheet = new List<string>();
        foreach (string v in column.Type.EnumValues)
        {
            if (!meta.ByName.ContainsKey(v))
            {
                extraInSheet.Add(v);
            }
        }

        var missingFromSheet = new List<string>();
        foreach (string name in meta.DefinedNames)
        {
            if (!sheetValues.Contains(name))
            {
                missingFromSheet.Add(name);
            }
        }

        if (extraInSheet.Count == 0 && missingFromSheet.Count == 0)
        {
            errorMessage = string.Empty;
            return true;
        }

        var parts = new List<string>(2);
        if (extraInSheet.Count > 0)
        {
            parts.Add($"sheet value(s) not defined in C# enum: [{string.Join(", ", extraInSheet)}]");
        }
        if (missingFromSheet.Count > 0)
        {
            parts.Add($"C# enum member(s) missing from sheet: [{string.Join(", ", missingFromSheet)}]");
        }

        errorMessage = $"Enum mismatch between column '{column.Name}' and C# enum '{enumType.Name}': {string.Join("; ", parts)}.";
        return false;
    }

    public static bool TryConvert(
        Type targetType,
        in TsheetCellValue cell,
        bool allowStringParse,
        TsheetEnumMatchMode enumMatch,
        out object? value,
        out string errorMessage)
    {
        if (targetType == typeof(string))
        {
            if (cell.ColumnKind == ColumnTypeKind.Str || cell.ColumnKind == ColumnTypeKind.Enum)
            {
                value = cell.StringValue;
                errorMessage = string.Empty;
                return true;
            }
            value = null;
            errorMessage = $"Cannot convert column kind '{cell.ColumnKind}' to String.";
            return false;
        }

        if (targetType == typeof(int))
        {
            if (cell.ColumnKind == ColumnTypeKind.Int)
            {
                if (cell.IntValue < int.MinValue || cell.IntValue > int.MaxValue)
                {
                    value = null;
                    errorMessage = $"Integer value '{cell.IntValue}' is out of range for Int32.";
                    return false;
                }
                value = (int)cell.IntValue;
                errorMessage = string.Empty;
                return true;
            }
            if (cell.ColumnKind == ColumnTypeKind.Str && allowStringParse)
            {
                if (int.TryParse(cell.StringValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                {
                    value = parsed;
                    errorMessage = string.Empty;
                    return true;
                }
                value = null;
                errorMessage = $"String value '{cell.StringValue}' cannot be parsed as Int32.";
                return false;
            }
            value = null;
            errorMessage = $"Cannot convert column kind '{cell.ColumnKind}' to Int32.";
            return false;
        }

        if (targetType == typeof(long))
        {
            if (cell.ColumnKind == ColumnTypeKind.Int)
            {
                value = cell.IntValue;
                errorMessage = string.Empty;
                return true;
            }
            if (cell.ColumnKind == ColumnTypeKind.Str && allowStringParse)
            {
                if (long.TryParse(cell.StringValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
                {
                    value = parsed;
                    errorMessage = string.Empty;
                    return true;
                }
                value = null;
                errorMessage = $"String value '{cell.StringValue}' cannot be parsed as Int64.";
                return false;
            }
            value = null;
            errorMessage = $"Cannot convert column kind '{cell.ColumnKind}' to Int64.";
            return false;
        }

        if (targetType == typeof(bool))
        {
            if (cell.ColumnKind == ColumnTypeKind.Int)
            {
                if (cell.IntValue == 0)
                {
                    value = false;
                    errorMessage = string.Empty;
                    return true;
                }
                if (cell.IntValue == 1)
                {
                    value = true;
                    errorMessage = string.Empty;
                    return true;
                }
                value = null;
                errorMessage = $"Integer value '{cell.IntValue}' cannot be converted to Boolean; expected 0 or 1.";
                return false;
            }
            if (cell.ColumnKind == ColumnTypeKind.Enum || (cell.ColumnKind == ColumnTypeKind.Str && allowStringParse))
            {
                if (TryParseBoolString(cell.StringValue, out bool parsed))
                {
                    value = parsed;
                    errorMessage = string.Empty;
                    return true;
                }
                value = null;
                errorMessage = $"Value '{cell.StringValue}' cannot be parsed as Boolean.";
                return false;
            }
            value = null;
            errorMessage = $"Cannot convert column kind '{cell.ColumnKind}' to Boolean.";
            return false;
        }

        if (targetType == typeof(float))
        {
            if (cell.ColumnKind == ColumnTypeKind.Int)
            {
                value = (float)cell.IntValue;
                errorMessage = string.Empty;
                return true;
            }
            if (cell.ColumnKind == ColumnTypeKind.Fixed)
            {
                value = (float)cell.FixedValue;
                errorMessage = string.Empty;
                return true;
            }
            if (cell.ColumnKind == ColumnTypeKind.Str && allowStringParse)
            {
                if (float.TryParse(cell.StringValue, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
                    && !float.IsNaN(parsed)
                    && !float.IsInfinity(parsed))
                {
                    value = parsed;
                    errorMessage = string.Empty;
                    return true;
                }
                value = null;
                errorMessage = $"String value '{cell.StringValue}' cannot be parsed as Single.";
                return false;
            }
            value = null;
            errorMessage = $"Cannot convert column kind '{cell.ColumnKind}' to Single.";
            return false;
        }

        if (targetType == typeof(double))
        {
            if (cell.ColumnKind == ColumnTypeKind.Int)
            {
                value = (double)cell.IntValue;
                errorMessage = string.Empty;
                return true;
            }
            if (cell.ColumnKind == ColumnTypeKind.Fixed)
            {
                value = (double)cell.FixedValue;
                errorMessage = string.Empty;
                return true;
            }
            if (cell.ColumnKind == ColumnTypeKind.Str && allowStringParse)
            {
                if (double.TryParse(cell.StringValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                    && !double.IsNaN(parsed)
                    && !double.IsInfinity(parsed))
                {
                    value = parsed;
                    errorMessage = string.Empty;
                    return true;
                }
                value = null;
                errorMessage = $"String value '{cell.StringValue}' cannot be parsed as Double.";
                return false;
            }
            value = null;
            errorMessage = $"Cannot convert column kind '{cell.ColumnKind}' to Double.";
            return false;
        }

        if (targetType == typeof(decimal))
        {
            if (cell.ColumnKind == ColumnTypeKind.Int)
            {
                value = (decimal)cell.IntValue;
                errorMessage = string.Empty;
                return true;
            }
            if (cell.ColumnKind == ColumnTypeKind.Fixed)
            {
                value = cell.FixedValue;
                errorMessage = string.Empty;
                return true;
            }
            if (cell.ColumnKind == ColumnTypeKind.Str && allowStringParse)
            {
                if (decimal.TryParse(cell.StringValue, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal parsed))
                {
                    value = parsed;
                    errorMessage = string.Empty;
                    return true;
                }
                value = null;
                errorMessage = $"String value '{cell.StringValue}' cannot be parsed as Decimal.";
                return false;
            }
            value = null;
            errorMessage = $"Cannot convert column kind '{cell.ColumnKind}' to Decimal.";
            return false;
        }

        if (targetType == typeof(DateTime))
        {
            if (cell.ColumnKind == ColumnTypeKind.Date)
            {
                value = cell.DateValue;
                errorMessage = string.Empty;
                return true;
            }
            if (cell.ColumnKind == ColumnTypeKind.Str && allowStringParse)
            {
                if (DateTime.TryParseExact(cell.StringValue.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
                {
                    value = parsed;
                    errorMessage = string.Empty;
                    return true;
                }
                value = null;
                errorMessage = $"String value '{cell.StringValue}' cannot be parsed as DateTime (expected yyyy-MM-dd).";
                return false;
            }
            value = null;
            errorMessage = $"Cannot convert column kind '{cell.ColumnKind}' to DateTime.";
            return false;
        }

        if (targetType.IsEnum)
        {
            return TryConvertEnum(targetType, in cell, allowStringParse, enumMatch, out value, out errorMessage);
        }

        value = null;
        errorMessage = $"No built-in converter exists for type '{targetType.Name}'.";
        return false;
    }

    private static bool TryConvertEnum(
        Type enumType,
        in TsheetCellValue cell,
        bool allowStringParse,
        TsheetEnumMatchMode enumMatch,
        out object? value,
        out string errorMessage)
    {
        EnumMetadata meta = EnumMetadata.For(enumType);

        if (cell.ColumnKind == ColumnTypeKind.Int)
        {
            if (enumMatch == TsheetEnumMatchMode.ByName)
            {
                value = null;
                errorMessage = $"Cannot match int column against enum '{enumType.Name}' in ByName mode.";
                return false;
            }
            if (meta.TryGetByInt64(cell.IntValue, out value))
            {
                errorMessage = string.Empty;
                return true;
            }
            value = null;
            errorMessage = $"Integer value '{cell.IntValue}' is not a defined value of enum '{enumType.Name}'.";
            return false;
        }

        if (cell.ColumnKind == ColumnTypeKind.Enum)
        {
            if (enumMatch == TsheetEnumMatchMode.ByInt)
            {
                value = null;
                errorMessage = $"Cannot match enum column against enum '{enumType.Name}' in ByInt mode.";
                return false;
            }
            if (meta.ByName.TryGetValue(cell.StringValue, out value))
            {
                errorMessage = string.Empty;
                return true;
            }
            value = null;
            errorMessage = $"Value '{cell.StringValue}' is not a defined member name of enum '{enumType.Name}'.";
            return false;
        }

        if (cell.ColumnKind == ColumnTypeKind.Str && allowStringParse)
        {
            if (enumMatch == TsheetEnumMatchMode.ByInt)
            {
                if (meta.IsUnsignedLong)
                {
                    if (ulong.TryParse(cell.StringValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong parsedUlong)
                        && meta.ByUInt64.TryGetValue(parsedUlong, out value))
                    {
                        errorMessage = string.Empty;
                        return true;
                    }
                }
                else
                {
                    if (long.TryParse(cell.StringValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedLong)
                        && meta.ByInt64.TryGetValue(parsedLong, out value))
                    {
                        errorMessage = string.Empty;
                        return true;
                    }
                }

                value = null;
                errorMessage = $"String value '{cell.StringValue}' is not a defined integer value of enum '{enumType.Name}'.";
                return false;
            }

            if (meta.ByName.TryGetValue(cell.StringValue, out value))
            {
                errorMessage = string.Empty;
                return true;
            }

            value = null;
            errorMessage = $"String value '{cell.StringValue}' is not a defined member name of enum '{enumType.Name}'.";
            return false;
        }

        value = null;
        errorMessage = $"Cannot convert column kind '{cell.ColumnKind}' to enum '{enumType.Name}'.";
        return false;
    }

    private static bool TryParseBoolString(string text, out bool result)
    {
        string trimmed = text.Trim();
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, "1", StringComparison.Ordinal))
        {
            result = true;
            return true;
        }
        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, "0", StringComparison.Ordinal))
        {
            result = false;
            return true;
        }
        result = false;
        return false;
    }

    private static string IncompatibleMessage(TsheetColumn column, Type targetType, bool allowStringParse)
    {
        if (column.Type.Kind == ColumnTypeKind.Str && !allowStringParse)
        {
            return $"Column '{column.Name}' has type 'str' and cannot bind to '{targetType.Name}' without AllowStringParse = true.";
        }
        return $"Column '{column.Name}' has type '{column.Type.ToSpec()}', which is incompatible with '{targetType.Name}'.";
    }
}
