using System.Globalization;
using Tsheet.Core;

namespace Tsheet.Binding;

/// <summary>Validates schemas and binds <see cref="TsheetSheet"/> rows into strongly-typed
/// C# classes or structs decorated with <see cref="TsheetColumnAttribute"/> and
/// <see cref="TsheetColumnSeriesAttribute"/>.</summary>
public static class TsheetBinder
{
    public static IReadOnlyList<TsheetBindError> ValidateSchema<TRow>(TsheetSheet sheet)
    {
        return ValidateSchema<TRow>(sheet, TsheetBindOptions.Default);
    }

    public static IReadOnlyList<TsheetBindError> ValidateSchema<TRow>(TsheetSheet sheet, TsheetBindOptions options)
    {
        ArgumentGuard.ThrowIfNull(sheet, nameof(sheet));
        ArgumentGuard.ThrowIfNull(options, nameof(options));

        RowTypeSchema schema = RowTypeSchema.For(typeof(TRow));
        Dictionary<string, TsheetColumn> columnsByName = BuildColumnMap(sheet);
        List<TsheetBindError> errors = new();
        ValidateAndPlan(sheet, schema, columnsByName, options, errors, out _);
        return errors;
    }

    public static TsheetBindResult<TRow> Bind<TRow>(TsheetSheet sheet)
        where TRow : new()
    {
        return Bind<TRow>(sheet, TsheetBindOptions.Default);
    }

    public static TsheetBindResult<TRow> Bind<TRow>(TsheetSheet sheet, TsheetBindOptions options)
        where TRow : new()
    {
        ArgumentGuard.ThrowIfNull(sheet, nameof(sheet));
        ArgumentGuard.ThrowIfNull(options, nameof(options));

        RowTypeSchema schema = RowTypeSchema.For(typeof(TRow));
        Dictionary<string, TsheetColumn> columnsByName = BuildColumnMap(sheet);
        var errors = new List<TsheetBindError>();

        ValidateAndPlan(sheet, schema, columnsByName, options, errors, out List<MemberBindPlan> plans);
        if (errors.Count > 0)
        {
            return TsheetBindResult<TRow>.Failure(errors);
        }

        TsheetColumn?[] keyColumns = ResolveKeyColumns(sheet, columnsByName);
        var boundRows = new List<TRow>(sheet.Rows.Count);

        foreach (TsheetRow row in sheet.Rows)
        {
            string? rowLocation = null;
            object instance = new TRow()!;

            foreach (MemberBindPlan plan in plans)
            {
                if (!plan.Member.IsSeries)
                {
                    TsheetColumn col = plan.Columns[0];
                    if (TryBindCell(row, col, plan, out object? value, out string errorMessage))
                    {
                        plan.Member.Setter(instance, value);
                    }
                    else
                    {
                        rowLocation ??= FormatRowLocation(sheet, keyColumns, row);
                        errors.Add(new TsheetBindError(rowLocation, col.Name, errorMessage));
                    }
                }
                else
                {
                    Array array = Array.CreateInstance(plan.Member.ElementType, plan.Columns.Length);
                    bool allOk = true;

                    for (int i = 0; i < plan.Columns.Length; i++)
                    {
                        TsheetColumn col = plan.Columns[i];
                        if (TryBindCell(row, col, plan, out object? elementValue, out string errorMessage))
                        {
                            array.SetValue(elementValue, i);
                        }
                        else
                        {
                            allOk = false;
                            rowLocation ??= FormatRowLocation(sheet, keyColumns, row);
                            errors.Add(new TsheetBindError(rowLocation, col.Name, errorMessage));
                        }
                    }

                    if (allOk)
                    {
                        plan.Member.Setter(instance, array);
                    }
                }
            }

            if (errors.Count == 0)
            {
                boundRows.Add((TRow)instance);
            }
        }

        return errors.Count == 0
            ? TsheetBindResult<TRow>.Success(boundRows)
            : TsheetBindResult<TRow>.Failure(errors);
    }

    private sealed class MemberBindPlan
    {
        public MemberBindPlan(
            BoundMemberDescriptor member,
            TsheetColumn[] columns,
            Type conversionType,
            ITsheetValueConverter? customConverter)
        {
            Member = member;
            Columns = columns;
            ConversionType = conversionType;
            CustomConverter = customConverter;
        }

        public BoundMemberDescriptor Member { get; }
        public TsheetColumn[] Columns { get; }
        public Type ConversionType { get; }
        public ITsheetValueConverter? CustomConverter { get; }
    }

    private static void ValidateAndPlan(
        TsheetSheet sheet,
        RowTypeSchema schema,
        Dictionary<string, TsheetColumn> columnsByName,
        TsheetBindOptions options,
        List<TsheetBindError> errors,
        out List<MemberBindPlan> plans)
    {
        plans = new List<MemberBindPlan>(schema.Members.Count);

        foreach (DeclarationError declError in schema.DeclarationErrors)
        {
            errors.Add(new TsheetBindError(sheet.Name, declError.ColumnName, declError.Message));
        }

        foreach (BoundMemberDescriptor member in schema.Members)
        {
            bool memberConfigValid = true;
            if (member.MissingPolicy != TsheetMissingPolicy.Error && member.MissingPolicy != TsheetMissingPolicy.UseDefault)
            {
                memberConfigValid = false;
                string colForError = member.IsSeries ? string.Empty : member.ColumnNames[0];
                errors.Add(new TsheetBindError(
                    sheet.Name,
                    colForError,
                    $"Member '{schema.RowType.Name}.{member.MemberName}' specifies unsupported TsheetMissingPolicy value '{member.MissingPolicy}'."));
            }

            bool converterResolved = ResolveConverter(
                member.ElementType,
                options,
                out Type conversionType,
                out ITsheetValueConverter? customConverter);

            if (!converterResolved)
            {
                string colForError = member.IsSeries ? string.Empty : member.ColumnNames[0];
                errors.Add(new TsheetBindError(
                    sheet.Name,
                    colForError,
                    $"Member '{schema.RowType.Name}.{member.MemberName}' has unsupported type '{member.ElementType.Name}'. Register a custom ITsheetValueConverter in TsheetBindOptions."));
            }

            var resolvedColumns = new TsheetColumn[member.ColumnNames.Count];
            bool allColumnsValid = converterResolved && memberConfigValid;

            for (int i = 0; i < member.ColumnNames.Count; i++)
            {
                string colName = member.ColumnNames[i];
                if (!columnsByName.TryGetValue(colName, out TsheetColumn? column))
                {
                    allColumnsValid = false;
                    errors.Add(new TsheetBindError(
                        sheet.Name,
                        colName,
                        $"Column '{colName}' declared by '{schema.RowType.Name}.{member.MemberName}' does not exist in sheet '{sheet.Name}'."));
                    continue;
                }

                if (column.IsFormula)
                {
                    allColumnsValid = false;
                    errors.Add(new TsheetBindError(
                        sheet.Name,
                        colName,
                        $"Column '{colName}' is a formula column and cannot be bound directly."));
                    continue;
                }

                resolvedColumns[i] = column;

                if (!converterResolved)
                {
                    continue;
                }

                if (customConverter is not null)
                {
                    if (!customConverter.CanReadColumnKind(column.Type.Kind, member.AllowStringParse))
                    {
                        allColumnsValid = false;
                        errors.Add(new TsheetBindError(
                            sheet.Name,
                            colName,
                            $"Converter for '{conversionType.Name}' cannot read column '{colName}' of type '{column.Type.ToSpec()}' (AllowStringParse={member.AllowStringParse})."));
                    }
                }
                else
                {
                    if (!BuiltInConverters.ValidateColumnCompatibility(
                        conversionType,
                        column,
                        member.AllowStringParse,
                        member.EnumMatch,
                        out string compatError))
                    {
                        allColumnsValid = false;
                        errors.Add(new TsheetBindError(sheet.Name, colName, compatError));
                    }
                }
            }

            if (allColumnsValid)
            {
                plans.Add(new MemberBindPlan(member, resolvedColumns, conversionType, customConverter));
            }
        }
    }

    private static bool ResolveConverter(
        Type elementType,
        TsheetBindOptions options,
        out Type conversionType,
        out ITsheetValueConverter? customConverter)
    {
        if (options.TryGetConverter(elementType, out ITsheetValueConverter? direct))
        {
            conversionType = elementType;
            customConverter = direct;
            return true;
        }

        if (BuiltInConverters.IsSupported(elementType))
        {
            conversionType = elementType;
            customConverter = null;
            return true;
        }

        Type? nullableUnderlying = Nullable.GetUnderlyingType(elementType);
        if (nullableUnderlying is not null)
        {
            if (options.TryGetConverter(nullableUnderlying, out ITsheetValueConverter? underlyingCustom))
            {
                conversionType = nullableUnderlying;
                customConverter = underlyingCustom;
                return true;
            }

            if (BuiltInConverters.IsSupported(nullableUnderlying))
            {
                conversionType = nullableUnderlying;
                customConverter = null;
                return true;
            }
        }

        conversionType = elementType;
        customConverter = null;
        return false;
    }

    private static bool TryBindCell(
        TsheetRow row,
        TsheetColumn column,
        MemberBindPlan plan,
        out object? value,
        out string errorMessage)
    {
        bool isMissing = row.IsMissing(column.Name);
        if (isMissing)
        {
            if (plan.CustomConverter is not null && plan.CustomConverter.HandlesMissing)
            {
                var missingCell = new TsheetCellValue(
                    column.Type.Kind,
                    isMissing: true,
                    intValue: 0,
                    fixedValue: 0m,
                    stringValue: string.Empty,
                    dateValue: default,
                    rawText: string.Empty);

                if (plan.CustomConverter.TryConvert(in missingCell, plan.Member.AllowStringParse, out value, out errorMessage))
                {
                    return ValidateConvertedValue(plan, value, out errorMessage);
                }

                if (string.IsNullOrEmpty(errorMessage))
                {
                    errorMessage = $"Converter failed to convert missing value (\\N) to '{plan.ConversionType.Name}'.";
                }
                return false;
            }

            if (plan.Member.MissingPolicy == TsheetMissingPolicy.UseDefault)
            {
                value = plan.Member.ElementDefaultValue;
                errorMessage = string.Empty;
                return true;
            }

            value = null;
            errorMessage = "Value is missing (\\N).";
            return false;
        }

        TsheetCellValue cell = ReadCell(row, column);

        if (plan.CustomConverter is not null)
        {
            if (plan.CustomConverter.TryConvert(in cell, plan.Member.AllowStringParse, out value, out errorMessage))
            {
                return ValidateConvertedValue(plan, value, out errorMessage);
            }

            if (string.IsNullOrEmpty(errorMessage))
            {
                errorMessage = $"Converter failed to convert '{cell.RawText}' to '{plan.ConversionType.Name}'.";
            }
            return false;
        }

        return BuiltInConverters.TryConvert(
            plan.ConversionType,
            in cell,
            plan.Member.AllowStringParse,
            plan.Member.EnumMatch,
            out value,
            out errorMessage);
    }

    private static bool ValidateConvertedValue(MemberBindPlan plan, object? value, out string errorMessage)
    {
        if (value is null)
        {
            if (plan.Member.ElementType.IsValueType && Nullable.GetUnderlyingType(plan.Member.ElementType) is null)
            {
                errorMessage = $"Converter returned null for non-nullable value type '{plan.Member.ElementType.Name}'.";
                return false;
            }
            errorMessage = string.Empty;
            return true;
        }

        if (!plan.ConversionType.IsInstanceOfType(value))
        {
            errorMessage = $"Converter returned value of type '{value.GetType().Name}', which is not assignable to '{plan.ConversionType.Name}'.";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    private static TsheetCellValue ReadCell(TsheetRow row, TsheetColumn column)
    {
        ColumnTypeKind kind = column.Type.Kind;
        switch (kind)
        {
            case ColumnTypeKind.Int:
            {
                long v = row.GetInt(column.Name);
                return new TsheetCellValue(
                    kind,
                    isMissing: false,
                    intValue: v,
                    fixedValue: 0m,
                    stringValue: string.Empty,
                    dateValue: default,
                    rawText: v.ToString(CultureInfo.InvariantCulture));
            }
            case ColumnTypeKind.Fixed:
            {
                decimal v = row.GetFixed(column.Name);
                string raw = v.ToString("F" + column.Type.FixedDigits, CultureInfo.InvariantCulture);
                return new TsheetCellValue(
                    kind,
                    isMissing: false,
                    intValue: 0,
                    fixedValue: v,
                    stringValue: string.Empty,
                    dateValue: default,
                    rawText: raw);
            }
            case ColumnTypeKind.Str:
            {
                string v = row.GetString(column.Name);
                return new TsheetCellValue(
                    kind,
                    isMissing: false,
                    intValue: 0,
                    fixedValue: 0m,
                    stringValue: v,
                    dateValue: default,
                    rawText: v);
            }
            case ColumnTypeKind.Enum:
            {
                string v = row.GetEnum(column.Name);
                return new TsheetCellValue(
                    kind,
                    isMissing: false,
                    intValue: 0,
                    fixedValue: 0m,
                    stringValue: v,
                    dateValue: default,
                    rawText: v);
            }
            case ColumnTypeKind.Date:
            {
                DateTime v = row.GetDateTime(column.Name);
                string raw = v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                return new TsheetCellValue(
                    kind,
                    isMissing: false,
                    intValue: 0,
                    fixedValue: 0m,
                    stringValue: string.Empty,
                    dateValue: v,
                    rawText: raw);
            }
            default:
                throw new InvalidOperationException($"Unsupported ColumnTypeKind '{kind}'.");
        }
    }

    private static Dictionary<string, TsheetColumn> BuildColumnMap(TsheetSheet sheet)
    {
        var map = new Dictionary<string, TsheetColumn>(sheet.Columns.Count, StringComparer.Ordinal);
        foreach (TsheetColumn column in sheet.Columns)
        {
            map[column.Name] = column;
        }
        return map;
    }

    private static TsheetColumn?[] ResolveKeyColumns(TsheetSheet sheet, Dictionary<string, TsheetColumn> columnsByName)
    {
        if (sheet.Key.Count == 0)
        {
            return Array.Empty<TsheetColumn?>();
        }

        var result = new TsheetColumn?[sheet.Key.Count];
        for (int i = 0; i < sheet.Key.Count; i++)
        {
            columnsByName.TryGetValue(sheet.Key[i], out TsheetColumn? col);
            result[i] = col;
        }
        return result;
    }

    private static string FormatRowLocation(TsheetSheet sheet, TsheetColumn?[] keyColumns, TsheetRow row)
    {
        if (keyColumns.Length == 0)
        {
            return $"{sheet.Name}[row={row.Ordinal}]";
        }

        var parts = new string[keyColumns.Length];
        for (int i = 0; i < keyColumns.Length; i++)
        {
            TsheetColumn? keyCol = keyColumns[i];
            string keyName = sheet.Key[i];
            if (keyCol is null || keyCol.IsFormula)
            {
                return $"{sheet.Name}[row={row.Ordinal}]";
            }

            string text = row.IsMissing(keyCol.Name) ? "\\N" : ReadCell(row, keyCol).RawText;
            parts[i] = $"{keyName}={text}";
        }

        return $"{sheet.Name}[{string.Join(",", parts)}]";
    }
}
