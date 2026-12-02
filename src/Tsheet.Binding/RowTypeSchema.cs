using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;

namespace Tsheet.Binding;

internal sealed class EnumMetadata
{
    private static readonly ConcurrentDictionary<Type, EnumMetadata> Cache = new();

    public Type EnumType { get; }
    public bool IsUnsignedLong { get; }
    public IReadOnlyDictionary<string, object> ByName { get; }
    public IReadOnlyDictionary<long, object> ByInt64 { get; }
    public IReadOnlyDictionary<ulong, object> ByUInt64 { get; }
    public IReadOnlyList<string> DefinedNames { get; }

    private EnumMetadata(
        Type enumType,
        bool isUnsignedLong,
        IReadOnlyDictionary<string, object> byName,
        IReadOnlyDictionary<long, object> byInt64,
        IReadOnlyDictionary<ulong, object> byUInt64,
        IReadOnlyList<string> definedNames)
    {
        EnumType = enumType;
        IsUnsignedLong = isUnsignedLong;
        ByName = byName;
        ByInt64 = byInt64;
        ByUInt64 = byUInt64;
        DefinedNames = definedNames;
    }

    public static EnumMetadata For(Type enumType) => Cache.GetOrAdd(enumType, Build);

    public bool TryGetByInt64(long rawValue, out object? enumValue)
    {
        if (IsUnsignedLong)
        {
            if (rawValue < 0)
            {
                enumValue = null;
                return false;
            }
            return ByUInt64.TryGetValue((ulong)rawValue, out enumValue);
        }

        return ByInt64.TryGetValue(rawValue, out enumValue);
    }

    private static EnumMetadata Build(Type enumType)
    {
        Type underlying = Enum.GetUnderlyingType(enumType);
        bool isUlong = underlying == typeof(ulong);

        string[] names = Enum.GetNames(enumType);
        var byName = new Dictionary<string, object>(names.Length, StringComparer.Ordinal);
        var byInt64 = new Dictionary<long, object>(names.Length);
        var byUInt64 = new Dictionary<ulong, object>(names.Length);

        foreach (string name in names)
        {
            object parsed = Enum.Parse(enumType, name, ignoreCase: false);
            byName[name] = parsed;

            if (isUlong)
            {
                ulong u = Convert.ToUInt64(parsed, CultureInfo.InvariantCulture);
                if (!byUInt64.ContainsKey(u))
                {
                    byUInt64.Add(u, parsed);
                }
            }
            else
            {
                long l = Convert.ToInt64(parsed, CultureInfo.InvariantCulture);
                if (!byInt64.ContainsKey(l))
                {
                    byInt64.Add(l, parsed);
                }
            }
        }

        return new EnumMetadata(enumType, isUlong, byName, byInt64, byUInt64, names);
    }
}

internal sealed class BoundMemberDescriptor
{
    public BoundMemberDescriptor(
        string memberName,
        bool isSeries,
        IReadOnlyList<string> columnNames,
        Type memberType,
        Type elementType,
        object? elementDefaultValue,
        Action<object, object?> setter,
        TsheetMissingPolicy missingPolicy,
        bool allowStringParse,
        TsheetEnumMatchMode enumMatch)
    {
        MemberName = memberName;
        IsSeries = isSeries;
        ColumnNames = columnNames;
        MemberType = memberType;
        ElementType = elementType;
        ElementDefaultValue = elementDefaultValue;
        Setter = setter;
        MissingPolicy = missingPolicy;
        AllowStringParse = allowStringParse;
        EnumMatch = enumMatch;
    }

    public string MemberName { get; }
    public bool IsSeries { get; }
    public IReadOnlyList<string> ColumnNames { get; }
    public Type MemberType { get; }
    public Type ElementType { get; }
    public object? ElementDefaultValue { get; }
    public Action<object, object?> Setter { get; }
    public TsheetMissingPolicy MissingPolicy { get; }
    public bool AllowStringParse { get; }
    public TsheetEnumMatchMode EnumMatch { get; }
}

internal sealed class DeclarationError
{
    public DeclarationError(string columnName, string message)
    {
        ColumnName = columnName;
        Message = message;
    }

    public string ColumnName { get; }
    public string Message { get; }
}

internal sealed class RowTypeSchema
{
    private static readonly ConcurrentDictionary<Type, RowTypeSchema> Cache = new();

    public Type RowType { get; }
    public IReadOnlyList<BoundMemberDescriptor> Members { get; }
    public IReadOnlyList<DeclarationError> DeclarationErrors { get; }

    private RowTypeSchema(
        Type rowType,
        IReadOnlyList<BoundMemberDescriptor> members,
        IReadOnlyList<DeclarationError> declarationErrors)
    {
        RowType = rowType;
        Members = members;
        DeclarationErrors = declarationErrors;
    }

    public static RowTypeSchema For(Type rowType) => Cache.GetOrAdd(rowType, Build);

    private static RowTypeSchema Build(Type rowType)
    {
        var members = new List<BoundMemberDescriptor>();
        var declarationErrors = new List<DeclarationError>();

        // Collect types from derived down to base so overridden properties are resolved once
        // on the most-derived declaration, then emit in base-to-derived order for determinism.
        var hierarchy = new List<Type>();
        for (Type? current = rowType; current is not null && current != typeof(object) && current != typeof(ValueType); current = current.BaseType)
        {
            hierarchy.Add(current);
        }

        const BindingFlags DeclaredAll = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        var seenPropertyBases = new HashSet<MethodInfo>();
        var collectedMembers = new List<(int TypeDepth, MemberInfo Member)>();

        for (int depth = 0; depth < hierarchy.Count; depth++)
        {
            Type t = hierarchy[depth];

            foreach (FieldInfo field in t.GetFields(DeclaredAll))
            {
                if (field.GetCustomAttribute<TsheetColumnAttribute>(inherit: false) is not null
                    || field.GetCustomAttribute<TsheetColumnSeriesAttribute>(inherit: false) is not null)
                {
                    collectedMembers.Add((depth, field));
                }
            }

            foreach (PropertyInfo prop in t.GetProperties(DeclaredAll))
            {
                MethodInfo? baseAccessor = prop.GetGetMethod(nonPublic: true)?.GetBaseDefinition()
                    ?? prop.GetSetMethod(nonPublic: true)?.GetBaseDefinition();
                if (baseAccessor is not null && !seenPropertyBases.Add(baseAccessor))
                {
                    continue;
                }

                if (prop.GetCustomAttribute<TsheetColumnAttribute>(inherit: true) is not null
                    || prop.GetCustomAttribute<TsheetColumnSeriesAttribute>(inherit: true) is not null)
                {
                    collectedMembers.Add((depth, prop));
                }
            }
        }

        // Order base-class members before derived-class members while preserving declaration order within each type.
        collectedMembers.Sort((a, b) => b.TypeDepth.CompareTo(a.TypeDepth));

        foreach ((_, MemberInfo member) in collectedMembers)
        {
            if (member is FieldInfo field)
            {
                ProcessField(rowType, field, members, declarationErrors);
            }
            else if (member is PropertyInfo prop)
            {
                ProcessProperty(rowType, prop, members, declarationErrors);
            }
        }

        if (members.Count == 0 && declarationErrors.Count == 0)
        {
            declarationErrors.Add(new DeclarationError(
                string.Empty,
                $"Type '{rowType.Name}' has no members decorated with [TsheetColumn] or [TsheetColumnSeries]."));
        }

        return new RowTypeSchema(rowType, members, declarationErrors);
    }

    private static void ProcessField(
        Type rowType,
        FieldInfo field,
        List<BoundMemberDescriptor> members,
        List<DeclarationError> declarationErrors)
    {
        TsheetColumnAttribute? colAttr = field.GetCustomAttribute<TsheetColumnAttribute>(inherit: false);
        TsheetColumnSeriesAttribute? seriesAttr = field.GetCustomAttribute<TsheetColumnSeriesAttribute>(inherit: false);

        if (colAttr is not null && seriesAttr is not null)
        {
            declarationErrors.Add(new DeclarationError(
                string.Empty,
                $"Field '{rowType.Name}.{field.Name}' cannot have both [TsheetColumn] and [TsheetColumnSeries]."));
            return;
        }

        if (field.IsStatic)
        {
            declarationErrors.Add(new DeclarationError(
                colAttr?.Name ?? string.Empty,
                $"Static field '{rowType.Name}.{field.Name}' cannot be bound."));
            return;
        }

        if (field.IsInitOnly || field.IsLiteral)
        {
            declarationErrors.Add(new DeclarationError(
                colAttr?.Name ?? string.Empty,
                $"Read-only field '{rowType.Name}.{field.Name}' cannot be bound."));
            return;
        }

        AddBoundMember(
            rowType,
            field.Name,
            field.FieldType,
            (target, value) => field.SetValue(target, value),
            colAttr,
            seriesAttr,
            members,
            declarationErrors);
    }

    private static void ProcessProperty(
        Type rowType,
        PropertyInfo prop,
        List<BoundMemberDescriptor> members,
        List<DeclarationError> declarationErrors)
    {
        TsheetColumnAttribute? colAttr = prop.GetCustomAttribute<TsheetColumnAttribute>(inherit: true);
        TsheetColumnSeriesAttribute? seriesAttr = prop.GetCustomAttribute<TsheetColumnSeriesAttribute>(inherit: true);

        if (colAttr is not null && seriesAttr is not null)
        {
            declarationErrors.Add(new DeclarationError(
                string.Empty,
                $"Property '{rowType.Name}.{prop.Name}' cannot have both [TsheetColumn] and [TsheetColumnSeries]."));
            return;
        }

        MethodInfo? getter = prop.GetGetMethod(nonPublic: true);
        MethodInfo? setter = prop.GetSetMethod(nonPublic: true);
        if ((getter?.IsStatic ?? false) || (setter?.IsStatic ?? false))
        {
            declarationErrors.Add(new DeclarationError(
                colAttr?.Name ?? string.Empty,
                $"Static property '{rowType.Name}.{prop.Name}' cannot be bound."));
            return;
        }

        if (prop.GetIndexParameters().Length > 0)
        {
            declarationErrors.Add(new DeclarationError(
                colAttr?.Name ?? string.Empty,
                $"Indexer property '{rowType.Name}.{prop.Name}' cannot be bound."));
            return;
        }

        if (!prop.CanWrite || setter is null)
        {
            declarationErrors.Add(new DeclarationError(
                colAttr?.Name ?? string.Empty,
                $"Read-only property '{rowType.Name}.{prop.Name}' cannot be bound."));
            return;
        }

        AddBoundMember(
            rowType,
            prop.Name,
            prop.PropertyType,
            (target, value) => prop.SetValue(target, value),
            colAttr,
            seriesAttr,
            members,
            declarationErrors);
    }

    private static void AddBoundMember(
        Type rowType,
        string memberName,
        Type memberType,
        Action<object, object?> setter,
        TsheetColumnAttribute? colAttr,
        TsheetColumnSeriesAttribute? seriesAttr,
        List<BoundMemberDescriptor> members,
        List<DeclarationError> declarationErrors)
    {
        if (colAttr is not null)
        {
            members.Add(new BoundMemberDescriptor(
                memberName,
                isSeries: false,
                columnNames: new[] { colAttr.Name },
                memberType: memberType,
                elementType: memberType,
                elementDefaultValue: GetDefaultValue(memberType),
                setter: setter,
                missingPolicy: colAttr.Missing,
                allowStringParse: colAttr.AllowStringParse,
                enumMatch: colAttr.EnumMatch));
            return;
        }

        if (seriesAttr is not null)
        {
            if (!memberType.IsArray || memberType.GetArrayRank() != 1)
            {
                declarationErrors.Add(new DeclarationError(
                    string.Empty,
                    $"Member '{rowType.Name}.{memberName}' decorated with [TsheetColumnSeries] must be a single-dimensional array type T[], but is '{memberType.Name}'."));
                return;
            }

            Type elementType = memberType.GetElementType()!;
            var columnNames = new string[seriesAttr.Count];
            for (int i = 0; i < seriesAttr.Count; i++)
            {
                int index = seriesAttr.StartIndex + i;
                columnNames[i] = seriesAttr.Prefix + index.ToString(CultureInfo.InvariantCulture);
            }

            members.Add(new BoundMemberDescriptor(
                memberName,
                isSeries: true,
                columnNames: columnNames,
                memberType: memberType,
                elementType: elementType,
                elementDefaultValue: GetDefaultValue(elementType),
                setter: setter,
                missingPolicy: seriesAttr.Missing,
                allowStringParse: seriesAttr.AllowStringParse,
                enumMatch: seriesAttr.EnumMatch));
        }
    }

    internal static object? GetDefaultValue(Type type) =>
        type.IsValueType ? Activator.CreateInstance(type) : null;
}
