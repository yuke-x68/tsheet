namespace Tsheet.Core;

/// <summary>The C7 §3 type vocabulary. There is deliberately no <c>Bool</c> member: C7 has no
/// bool type (<c>enum(true,false)</c> covers it).</summary>
public enum ColumnTypeKind
{
    Int,
    Str,
    Fixed,
    Enum,
    Date,
}

/// <summary>A parsed column type spec (C7 §3): <c>int</c>, <c>str</c>, <c>fixed(n)</c>,
/// <c>enum(a,b,c)</c>, or <c>date</c>.</summary>
public sealed class ColumnType
{
    public ColumnTypeKind Kind { get; }

    /// <summary>Digits after the decimal point. Only meaningful for <see cref="ColumnTypeKind.Fixed"/>.</summary>
    public int FixedDigits { get; }

    /// <summary>Allowed values, trimmed. Only meaningful for <see cref="ColumnTypeKind.Enum"/>.</summary>
    public IReadOnlyList<string> EnumValues { get; }

    private ColumnType(ColumnTypeKind kind, int fixedDigits, IReadOnlyList<string> enumValues)
    {
        Kind = kind;
        FixedDigits = fixedDigits;
        EnumValues = enumValues;
    }

    public static ColumnType Int() => new(ColumnTypeKind.Int, 0, Array.Empty<string>());
    public static ColumnType Str() => new(ColumnTypeKind.Str, 0, Array.Empty<string>());
    public static ColumnType Date() => new(ColumnTypeKind.Date, 0, Array.Empty<string>());
    public static ColumnType Fixed(int digits) => new(ColumnTypeKind.Fixed, digits, Array.Empty<string>());
    public static ColumnType Enum(IReadOnlyList<string> values) => new(ColumnTypeKind.Enum, 0, values);

    /// <summary>Renders the canonical C7 §3 spelling, e.g. <c>fixed(2)</c> or <c>enum(a,b,c)</c>.
    /// This is the exact text written into a section's front matter.</summary>
    public string ToSpec() => Kind switch
    {
        ColumnTypeKind.Int => "int",
        ColumnTypeKind.Str => "str",
        ColumnTypeKind.Date => "date",
        ColumnTypeKind.Fixed => $"fixed({FixedDigits})",
        ColumnTypeKind.Enum => $"enum({string.Join(",", EnumValues)})",
        _ => throw new InvalidOperationException($"Unknown kind {Kind}"),
    };

    /// <summary>Parses a C7 §3 type spec. Throws <see cref="FormatException"/> on anything that
    /// is not exactly one of the five vocabulary shapes — the caller (section parsing) turns
    /// that into a <see cref="TsheetErrorKind.Contract"/> error rather than guessing intent.</summary>
    public static ColumnType Parse(string spec)
    {
        ArgumentGuard.ThrowIfNull(spec, nameof(spec));
        string s = spec.Trim();

        if (s == "int") return Int();
        if (s == "str") return Str();
        if (s == "date") return Date();

        if (s.StartsWith("fixed(", StringComparison.Ordinal) && s.EndsWith(")", StringComparison.Ordinal))
        {
            string inner = s.Substring("fixed(".Length, s.Length - "fixed(".Length - 1);
            if (int.TryParse(inner, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int digits) && digits >= 0)
            {
                return Fixed(digits);
            }
            throw new FormatException($"Invalid fixed(n) digit count: '{spec}'.");
        }

        if (s.StartsWith("enum(", StringComparison.Ordinal) && s.EndsWith(")", StringComparison.Ordinal))
        {
            string inner = s.Substring("enum(".Length, s.Length - "enum(".Length - 1);
            string[] rawValues = inner.Length == 0 ? Array.Empty<string>() : inner.Split(',');
            var values = new List<string>(rawValues.Length);
            foreach (string raw in rawValues)
            {
                string v = raw.Trim();
                if (v.Length == 0)
                {
                    throw new FormatException($"enum(...) value must not be empty: '{spec}'.");
                }
                if (v.IndexOfAny(new[] { '\t', '\n', '\r', '"' }) >= 0)
                {
                    throw new FormatException($"enum(...) value must not contain tab, newline, or '\"' (C7 §3, v1.2): '{spec}'.");
                }
                values.Add(v);
            }
            if (values.Count == 0)
            {
                throw new FormatException($"enum(...) must declare at least one value: '{spec}'.");
            }
            return Enum(values);
        }

        throw new FormatException($"Unrecognized column type: '{spec}'.");
    }
}
