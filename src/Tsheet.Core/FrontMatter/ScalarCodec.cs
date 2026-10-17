using System.Text;
using System.Text.RegularExpressions;

namespace Tsheet.Core.FrontMatter;

/// <summary>
/// Minimal quoting for the restricted YAML-like scalars used in a C7 front matter (C7 §2). This
/// is not a general YAML scalar grammar — it only needs to round-trip what this library itself
/// writes, plus what a human would plausibly type by hand for the documented keys
/// (<c>c7, sheet, mode, key, columns, named_ranges, validations</c>).
/// </summary>
internal static class ScalarCodec
{
    private static readonly Regex LooksNumeric = new(@"^-?[0-9]+(\.[0-9]+)?$", RegexOptions.Compiled);

    /// <summary>Whether <paramref name="raw"/> must be double-quoted to round-trip unambiguously:
    /// it is empty, has leading/trailing whitespace, contains a YAML-structural character, or
    /// would otherwise be misread as a number.</summary>
    public static bool NeedsQuoting(string raw)
    {
        if (raw.Length == 0) return true;
        if (char.IsWhiteSpace(raw[0]) || char.IsWhiteSpace(raw[^1])) return true;
        if (raw.IndexOfAny(new[] { ',', ':', '{', '}', '[', ']', '#', '"', '\'' }) >= 0) return true;
        if (LooksNumeric.IsMatch(raw)) return true;
        return false;
    }

    /// <summary>Renders <paramref name="raw"/> as a bare scalar if safe, otherwise as a
    /// double-quoted scalar with <c>\\</c> and <c>\"</c> escaped (the only two escapes this
    /// writer ever needs, since it controls every value it quotes).</summary>
    public static string Format(string raw) => NeedsQuoting(raw) ? Quote(raw) : raw;

    public static string Quote(string raw)
    {
        var sb = new StringBuilder(raw.Length + 2);
        sb.Append('"');
        foreach (char c in raw)
        {
            if (c is '\\' or '"')
            {
                sb.Append('\\');
            }
            sb.Append(c);
        }
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>Parses a scalar token (already trimmed of surrounding structural whitespace):
    /// unquotes and unescapes if double-quoted, otherwise returns it trimmed as-is.</summary>
    public static string Parse(string token)
    {
        string t = token.Trim();
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"')
        {
            var sb = new StringBuilder(t.Length - 2);
            int i = 1;
            while (i < t.Length - 1)
            {
                char c = t[i];
                if (c == '\\' && i + 1 < t.Length - 1)
                {
                    sb.Append(t[i + 1]);
                    i += 2;
                }
                else
                {
                    sb.Append(c);
                    i++;
                }
            }
            return sb.ToString();
        }
        return t;
    }
}
