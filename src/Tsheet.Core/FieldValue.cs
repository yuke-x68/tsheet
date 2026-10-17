namespace Tsheet.Core;

/// <summary>
/// The decoded content of one TSV field, distinguishing "missing" (the field was exactly
/// <c>\N</c>) from "empty string" (the field was empty) per C7 §3.1. These are never conflated:
/// <see cref="Missing"/> instances carry no text at all.
/// </summary>
internal readonly struct FieldValue : IEquatable<FieldValue>
{
    public bool IsMissing { get; }
    public string Text { get; }

    private FieldValue(bool isMissing, string text)
    {
        IsMissing = isMissing;
        Text = text;
    }

    public static readonly FieldValue Missing = new(true, string.Empty);

    public static FieldValue Of(string text) => new(false, text);

    public bool Equals(FieldValue other) => IsMissing == other.IsMissing && (IsMissing || Text == other.Text);

    public override bool Equals(object? obj) => obj is FieldValue other && Equals(other);

    public override int GetHashCode() => IsMissing ? 0 : Text.GetHashCode(StringComparison.Ordinal);
}
