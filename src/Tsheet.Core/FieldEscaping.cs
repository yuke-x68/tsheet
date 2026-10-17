using System.Globalization;
using System.Text;

namespace Tsheet.Core;

/// <summary>
/// Encodes and decodes one TSV field per C7 §4.1: exactly seven escapes
/// (<c>\t \n \r \\ \N \uXXXX \-</c>), backslash as the only introducer, no other character ever
/// escaped, and <c>\-</c> valid only at the very start of a row's first field. The encoder is the
/// canonical-output half of §4.1 ("同じ内容から常に同じバイト列"): it only escapes what must be
/// escaped, so it never emits a form the decoder would round-trip differently.
/// </summary>
internal static class FieldEscaping
{
    private const string MissingMarker = "\\N";

    /// <summary>
    /// Decodes one raw (still-escaped) TSV field. The literal two-character sequence
    /// <c>\N</c> spanning the *entire* field means "missing" (C7 §3.1); everything else is
    /// text, with escapes resolved. <paramref name="isFirstFieldOfRow"/> gates whether a
    /// leading <c>\-</c> is accepted (C7 §4.1: valid only there).
    /// </summary>
    public static FieldValue Decode(string rawField, bool isFirstFieldOfRow)
    {
        if (rawField == MissingMarker)
        {
            return FieldValue.Missing;
        }

        var sb = new StringBuilder(rawField.Length);
        int i = 0;
        while (i < rawField.Length)
        {
            char c = rawField[i];
            if (c != '\\')
            {
                sb.Append(c);
                i++;
                continue;
            }

            if (i + 1 >= rawField.Length)
            {
                throw new FormatException($"Field ends with a bare backslash: '{rawField}'.");
            }

            char next = rawField[i + 1];
            switch (next)
            {
                case 't':
                    sb.Append('\t');
                    i += 2;
                    break;
                case 'n':
                    sb.Append('\n');
                    i += 2;
                    break;
                case 'r':
                    sb.Append('\r');
                    i += 2;
                    break;
                case '\\':
                    sb.Append('\\');
                    i += 2;
                    break;
                case 'u':
                    if (i + 6 > rawField.Length ||
                        !ushort.TryParse(rawField.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code))
                    {
                        throw new FormatException($"Malformed \\uXXXX escape in field: '{rawField}'.");
                    }
                    sb.Append((char)code);
                    i += 6;
                    break;
                case '-':
                    if (!(isFirstFieldOfRow && i == 0))
                    {
                        throw new FormatException(
                            $"'\\-' is only valid at the start of a row's first field (C7 §4.1): '{rawField}'.");
                    }
                    sb.Append('-');
                    i += 2;
                    break;
                case 'N':
                    throw new FormatException(
                        $"'\\N' only means \"missing\" for a whole field (C7 §3.1); it cannot appear inside other text: '{rawField}'.");
                default:
                    throw new FormatException($"Unrecognized escape '\\{next}' (C7 §4.1 defines only \\t \\n \\r \\\\ \\N \\uXXXX \\-): '{rawField}'.");
            }
        }

        return FieldValue.Of(sb.ToString());
    }

    /// <summary>
    /// Encodes one field's decoded content back to raw TSV text, escaping only what C7 §4.1
    /// requires. The row-level leading-dash case (turning an entire line into <c>---</c>) is
    /// handled by <see cref="RowEscaping"/>, not here, since it depends on the whole row.
    /// </summary>
    public static string Encode(FieldValue value)
    {
        if (value.IsMissing)
        {
            return MissingMarker;
        }

        var sb = new StringBuilder(value.Text.Length);
        foreach (char c in value.Text)
        {
            switch (c)
            {
                case '\t': sb.Append("\\t"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\\': sb.Append("\\\\"); break;
                default:
                    if (IsOtherC0Control(c))
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        return sb.ToString();
    }

    private static bool IsOtherC0Control(char c) => c <= 0x1F && c is not ('\t' or '\n' or '\r');
}
