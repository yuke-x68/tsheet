using System.Diagnostics.CodeAnalysis;

namespace Tsheet.Binding;

/// <summary>Configuration for <see cref="TsheetBinder"/>, including custom value converters.</summary>
public sealed class TsheetBindOptions
{
    private readonly bool _isReadOnly;
    private readonly Dictionary<Type, ITsheetValueConverter> _converters = new();

    /// <summary>Shared, immutable default options instance with no custom converters.</summary>
    public static TsheetBindOptions Default { get; } = new(isReadOnly: true);

    public TsheetBindOptions()
        : this(isReadOnly: false)
    {
    }

    private TsheetBindOptions(bool isReadOnly)
    {
        _isReadOnly = isReadOnly;
    }

    public TsheetBindOptions RegisterConverter<T>(TsheetValueConverter<T> converter)
    {
        return RegisterConverter((ITsheetValueConverter)converter);
    }

    public TsheetBindOptions RegisterConverter(ITsheetValueConverter converter)
    {
        if (_isReadOnly)
        {
            throw new InvalidOperationException("Cannot modify TsheetBindOptions.Default. Create a new TsheetBindOptions instance instead.");
        }

        ArgumentGuard.ThrowIfNull(converter, nameof(converter));
        if (converter.TargetType is null)
        {
            throw new ArgumentException("Converter TargetType must not be null.", nameof(converter));
        }

        if (_converters.ContainsKey(converter.TargetType))
        {
            throw new InvalidOperationException($"A converter for target type '{converter.TargetType.FullName}' is already registered.");
        }

        _converters.Add(converter.TargetType, converter);
        return this;
    }

    public bool TryGetConverter(Type targetType, [MaybeNullWhen(false)] out ITsheetValueConverter converter)
    {
        ArgumentGuard.ThrowIfNull(targetType, nameof(targetType));
        return _converters.TryGetValue(targetType, out converter);
    }
}
