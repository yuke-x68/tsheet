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

        return ValidateSchemaCore<TRow>(sheet, options, formulaValues: null);
    }

    public static IReadOnlyList<TsheetBindError> ValidateSchemaWithFormulas<TRow>(TsheetSheet sheet, TsheetFormulaValues formulaValues)
    {
        return ValidateSchemaWithFormulas<TRow>(sheet, formulaValues, TsheetBindOptions.Default);
    }

    public static IReadOnlyList<TsheetBindError> ValidateSchemaWithFormulas<TRow>(
        TsheetSheet sheet,
        TsheetFormulaValues formulaValues,
        TsheetBindOptions options)
    {
        ArgumentGuard.ThrowIfNull(sheet, nameof(sheet));
        ArgumentGuard.ThrowIfNull(formulaValues, nameof(formulaValues));
        ArgumentGuard.ThrowIfNull(options, nameof(options));

        return ValidateSchemaCore<TRow>(sheet, options, formulaValues);
    }

    private static IReadOnlyList<TsheetBindError> ValidateSchemaCore<TRow>(
        TsheetSheet sheet,
        TsheetBindOptions options,
        TsheetFormulaValues? formulaValues)
    {
        RowTypeSchema schema = RowTypeSchema.For(typeof(TRow));
        Dictionary<string, TsheetColumn> columnsByName = BuildColumnMap(sheet);
        List<TsheetBindError> errors = new();
        ValidateAndPlan(sheet, schema, columnsByName, options, allowFormulaColumns: formulaValues is not null, errors, out _);
        if (formulaValues is not null)
        {
            ValidateFormulaValuesMetadata(sheet, formulaValues, columnsByName, errors);
        }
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

        return BindCore<TRow>(sheet, options, formulaValues: null);
    }

    public static TsheetBindResult<TRow> BindWithFormulas<TRow>(TsheetSheet sheet, TsheetFormulaValues formulaValues)
        where TRow : new()
    {
        return BindWithFormulas<TRow>(sheet, formulaValues, TsheetBindOptions.Default);
    }

    public static TsheetBindResult<TRow> BindWithFormulas<TRow>(
        TsheetSheet sheet,
        TsheetFormulaValues formulaValues,
        TsheetBindOptions options)
        where TRow : new()
    {
        ArgumentGuard.ThrowIfNull(sheet, nameof(sheet));
        ArgumentGuard.ThrowIfNull(formulaValues, nameof(formulaValues));
        ArgumentGuard.ThrowIfNull(options, nameof(options));

        return BindCore<TRow>(sheet, options, formulaValues);
    }

    private static TsheetBindResult<TRow> BindCore<TRow>(
        TsheetSheet sheet,
        TsheetBindOptions options,
        TsheetFormulaValues? formulaValues)
        where TRow : new()
    {
        RowTypeSchema schema = RowTypeSchema.For(typeof(TRow));
        Dictionary<string, TsheetColumn> columnsByName = BuildColumnMap(sheet);
        var errors = new List<TsheetBindError>();

        ValidateAndPlan(sheet, schema, columnsByName, options, allowFormulaColumns: formulaValues is not null, errors, out List<MemberBindPlan> plans);
        if (formulaValues is not null)
        {
            ValidateFormulaValuesMetadata(sheet, formulaValues, columnsByName, errors);
        }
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
                    if (TryBindCell(row, col, plan, formulaValues, out object? value, out string errorMessage))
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
                        if (TryBindCell(row, col, plan, formulaValues, out object? elementValue, out string errorMessage))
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
        bool allowFormulaColumns,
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

                if (column.IsFormula && !allowFormulaColumns)
                {
                    allColumnsValid = false;
                    errors.Add(new TsheetBindError(
                        sheet.Name,
                        colName,
                        $"Column '{colName}' is a formula column and cannot be bound directly. Pass evaluated formula values via BindWithFormulas / ValidateSchemaWithFormulas."));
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

    private static void ValidateFormulaValuesMetadata(
        TsheetSheet sheet,
        TsheetFormulaValues formulaValues,
        Dictionary<string, TsheetColumn> columnsByName,
        List<TsheetBindError> errors)
    {
        if (!string.Equals(formulaValues.SheetName, sheet.Name, StringComparison.Ordinal))
        {
            errors.Add(new TsheetBindError(
                sheet.Name,
                string.Empty,
                $"Formula values belong to sheet '{formulaValues.SheetName}', which does not match target sheet '{sheet.Name}'."));
            return;
        }

        var sheetOrdinals = new HashSet<int>();
        foreach (TsheetRow row in sheet.Rows)
        {
            sheetOrdinals.Add(row.Ordinal);
        }

        var reportedUnknownColumns = new HashSet<string>(StringComparer.Ordinal);
        var reportedNonFormulaColumns = new HashSet<string>(StringComparer.Ordinal);

        foreach (KeyValuePair<int, IReadOnlyDictionary<string, string>> entry in formulaValues.Rows)
        {
            int ordinal = entry.Key;
            if (!sheetOrdinals.Contains(ordinal))
            {
                errors.Add(new TsheetBindError(
                    $"{sheet.Name}[row={ordinal}]",
                    string.Empty,
                    $"Formula values contain row ordinal {ordinal}, which does not exist in sheet '{sheet.Name}'."));
            }

            foreach (string colName in entry.Value.Keys)
            {
                if (!columnsByName.TryGetValue(colName, out TsheetColumn? column))
                {
                    if (reportedUnknownColumns.Add(colName))
                    {
                        errors.Add(new TsheetBindError(
                            sheet.Name,
                            colName,
                            $"Formula values contain column '{colName}', which does not exist in sheet '{sheet.Name}'."));
                    }
                    continue;
                }

                if (!column.IsFormula && reportedNonFormulaColumns.Add(colName))
                {
                    errors.Add(new TsheetBindError(
                        sheet.Name,
                        colName,
                        $"Formula values contain column '{colName}', which is not a formula column in sheet '{sheet.Name}'."));
                }
            }
        }
    }

    private static bool TryBindCell(
        TsheetRow row,
        TsheetColumn column,
        MemberBindPlan plan,
        TsheetFormulaValues? formulaValues,
        out object? value,
        out string errorMessage)
    {
        if (column.IsFormula)
        {
            if (formulaValues is null || !formulaValues.TryGetValue(row.Ordinal, column.Name, out string rawFormulaValue))
            {
                value = null;
                errorMessage = $"Evaluated value for formula column '{column.Name}' is missing (check formula evaluation errors).";
                return false;
            }

            if (!TryReadFormulaCell(rawFormulaValue, column, out TsheetCellValue formulaCell, out errorMessage))
            {
                value = null;
                return false;
            }

            return ConvertCell(in formulaCell, plan, out value, out errorMessage);
        }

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
        return ConvertCell(in cell, plan, out value, out errorMessage);
    }

    private static bool ConvertCell(
        in TsheetCellValue cell,
        MemberBindPlan plan,
        out object? value,
        out string errorMessage)
    {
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

    private static bool TryReadFormulaCell(
        string rawText,
        TsheetColumn column,
        out TsheetCellValue cell,
        out string errorMessage)
    {
        ColumnTypeKind kind = column.Type.Kind;
        switch (kind)
        {
            case ColumnTypeKind.Int:
            {
                if (!long.TryParse(rawText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long v))
                {
                    cell = default;
                    errorMessage = $"Evaluated formula value '{rawText}' is not a valid int.";
                    return false;
                }
                cell = new TsheetCellValue(
                    kind,
                    isMissing: false,
                    intValue: v,
                    fixedValue: 0m,
                    stringValue: string.Empty,
                    dateValue: default,
                    rawText: v.ToString(CultureInfo.InvariantCulture));
                errorMessage = string.Empty;
                return true;
            }
            case ColumnTypeKind.Fixed:
            {
                if (!double.TryParse(rawText, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
                    || double.IsNaN(d)
                    || double.IsInfinity(d))
                {
                    cell = default;
                    errorMessage = $"Evaluated formula value '{rawText}' is not a valid {column.Type.ToSpec()}.";
                    return false;
                }
                decimal v;
                try
                {
                    v = FixedPointRounding.RoundAwayFromZero(d, column.Type.FixedDigits);
                }
                catch (OverflowException)
                {
                    cell = default;
                    errorMessage = $"Evaluated formula value '{rawText}' overflows decimal for {column.Type.ToSpec()}.";
                    return false;
                }
                string raw = v.ToString("F" + column.Type.FixedDigits, CultureInfo.InvariantCulture);
                cell = new TsheetCellValue(
                    kind,
                    isMissing: false,
                    intValue: 0,
                    fixedValue: v,
                    stringValue: string.Empty,
                    dateValue: default,
                    rawText: raw);
                errorMessage = string.Empty;
                return true;
            }
            case ColumnTypeKind.Str:
            {
                cell = new TsheetCellValue(
                    kind,
                    isMissing: false,
                    intValue: 0,
                    fixedValue: 0m,
                    stringValue: rawText,
                    dateValue: default,
                    rawText: rawText);
                errorMessage = string.Empty;
                return true;
            }
            case ColumnTypeKind.Enum:
            {
                string trimmed = rawText.Trim();
                if (!column.Type.EnumValues.Contains(trimmed, StringComparer.Ordinal))
                {
                    cell = default;
                    errorMessage = $"Evaluated formula value '{rawText}' is not a declared value of {column.Type.ToSpec()}.";
                    return false;
                }
                cell = new TsheetCellValue(
                    kind,
                    isMissing: false,
                    intValue: 0,
                    fixedValue: 0m,
                    stringValue: trimmed,
                    dateValue: default,
                    rawText: trimmed);
                errorMessage = string.Empty;
                return true;
            }
            case ColumnTypeKind.Date:
            {
                if (!DateTime.TryParseExact(rawText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime v))
                {
                    cell = default;
                    errorMessage = $"Evaluated formula value '{rawText}' is not a valid date (expected yyyy-MM-dd).";
                    return false;
                }
                cell = new TsheetCellValue(
                    kind,
                    isMissing: false,
                    intValue: 0,
                    fixedValue: 0m,
                    stringValue: string.Empty,
                    dateValue: v,
                    rawText: v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                errorMessage = string.Empty;
                return true;
            }
            default:
                throw new InvalidOperationException($"Unsupported ColumnTypeKind '{kind}'.");
        }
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
