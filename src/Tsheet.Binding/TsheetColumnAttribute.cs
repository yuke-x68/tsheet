namespace Tsheet.Binding;

/// <summary>Binds a field or writable property to a single column in a <see cref="Tsheet.Core.TsheetSheet"/>.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class TsheetColumnAttribute : Attribute
{
    public TsheetColumnAttribute(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Column name must not be null or whitespace.", nameof(name));
        }
        Name = name;
    }

    public string Name { get; }

    public TsheetMissingPolicy Missing { get; set; } = TsheetMissingPolicy.Error;

    public bool AllowStringParse { get; set; }

    public TsheetEnumMatchMode EnumMatch { get; set; } = TsheetEnumMatchMode.Auto;
}
