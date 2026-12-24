namespace Tsheet.Binding;

/// <summary>Evaluated text values for a single sheet's formula columns, keyed by row
/// <c>Ordinal</c> (C7 §8.3) and column name. Pass to <see cref="TsheetBinder"/> overloads so
/// formula columns can be validated and bound with the same attributes, schema checks, and
/// converters as data columns without coupling <c>Tsheet.Binding</c> to an evaluator.</summary>
public sealed class TsheetFormulaValues
{
    private readonly Dictionary<int, IReadOnlyDictionary<string, string>> _rows;

    public TsheetFormulaValues(
        string sheetName,
        IEnumerable<(int Ordinal, IReadOnlyDictionary<string, string> Values)> rows)
    {
        ArgumentGuard.ThrowIfNull(sheetName, nameof(sheetName));
        ArgumentGuard.ThrowIfNull(rows, nameof(rows));

        if (string.IsNullOrWhiteSpace(sheetName))
        {
            throw new ArgumentException("Sheet name cannot be empty or whitespace.", nameof(sheetName));
        }

        SheetName = sheetName;
        _rows = new Dictionary<int, IReadOnlyDictionary<string, string>>();

        foreach ((int ordinal, IReadOnlyDictionary<string, string> values) in rows)
        {
            if (values is null)
            {
                throw new ArgumentException($"Formula value dictionary for row ordinal {ordinal} is null.", nameof(rows));
            }

            if (_rows.ContainsKey(ordinal))
            {
                throw new ArgumentException($"Duplicate row ordinal {ordinal} in formula values for sheet '{sheetName}'.", nameof(rows));
            }

            var copy = new Dictionary<string, string>(values.Count, StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> kv in values)
            {
                if (kv.Key is null)
                {
                    throw new ArgumentException($"Formula value column name is null for row ordinal {ordinal} in sheet '{sheetName}'.", nameof(rows));
                }

                if (kv.Value is null)
                {
                    throw new ArgumentException($"Formula value for column '{kv.Key}' in row ordinal {ordinal} of sheet '{sheetName}' is null.", nameof(rows));
                }

                copy[kv.Key] = kv.Value;
            }

            _rows.Add(ordinal, copy);
        }
    }

    public string SheetName { get; }

    internal IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>> Rows => _rows;

    public bool TryGetValue(int ordinal, string column, out string value)
    {
        ArgumentGuard.ThrowIfNull(column, nameof(column));

        if (_rows.TryGetValue(ordinal, out IReadOnlyDictionary<string, string>? rowValues)
            && rowValues.TryGetValue(column, out string? found))
        {
            value = found;
            return true;
        }

        value = string.Empty;
        return false;
    }
}
