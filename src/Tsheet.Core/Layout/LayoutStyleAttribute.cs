namespace Tsheet.Core;

/// <summary>task036 (docs/design.md D36) A3: the ten style attribute names a <c>headstyle</c>/
/// <c>colstyle</c>/<c>rowstyle</c>/<c>cellstyle</c> row can carry, their fixed write order (A4), and
/// value-shape validation (C11: a bad attribute name or malformed value is one more unreadable line,
/// reported and skipped -- same treatment <see cref="LayoutColor"/> already gets). Pure text, no
/// xlsx involved -- <c>Tsheet.Xlsx</c>'s <c>XlsxLayoutStyleAttributes</c> is the xlsx-specific half
/// (reading/applying these against an actual cell).</summary>
internal static class LayoutStyleAttribute
{
    public const string Bold = "bold";
    public const string Italic = "italic";
    public const string Underline = "underline";
    public const string Strike = "strike";
    public const string Size = "size";
    public const string FontName = "fontname";
    public const string BorderLeft = "border-left";
    public const string BorderRight = "border-right";
    public const string BorderTop = "border-top";
    public const string BorderBottom = "border-bottom";

    /// <summary>A4's fixed attribute order for rows that otherwise target the same (sheet, kind,
    /// column/rowkey): bold, italic, underline, strike, size, fontname, then the four border sides.</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        Bold, Italic, Underline, Strike, Size, FontName, BorderLeft, BorderRight, BorderTop, BorderBottom,
    };

    private static readonly HashSet<string> UnderlineValues =
        new(StringComparer.Ordinal) { "none", "single", "double", "singleaccounting", "doubleaccounting" };

    /// <summary>The 14 border line styles A3 lists, spelled exactly as the format's own lower-case
    /// vocabulary (not <c>XLBorderStyleValues</c>'s PascalCase -- that mapping lives in
    /// <c>Tsheet.Xlsx</c>).</summary>
    private static readonly HashSet<string> BorderStyles = new(StringComparer.Ordinal)
    {
        "none", "thin", "medium", "thick", "dashed", "dotted", "double", "hair",
        "mediumdashed", "dashdot", "mediumdashdot", "dashdotdot", "mediumdashdotdot", "slantdashdot",
    };

    public const string BorderNone = "none";

    public static bool IsKnownName(string attribute) => AttributeOrder(attribute) >= 0;

    public static bool IsBorder(string attribute) =>
        attribute is BorderLeft or BorderRight or BorderTop or BorderBottom;

    /// <summary>-1 for an unknown name, so a caller sorting by this never needs to special-case
    /// "not a style row" separately (every non-style <see cref="LayoutEntryKind"/> passes <see
    /// langword="null"/> here, which is also -1, layout-format.md A4/A6).</summary>
    public static int AttributeOrder(string? attribute)
    {
        if (attribute is null)
        {
            return -1;
        }
        for (int i = 0; i < All.Count; i++)
        {
            if (All[i] == attribute)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>C11: bold/italic/strike/underline/border have a small fixed vocabulary, so anything
    /// else is unambiguously a corrupt line (validated as strictly as <see cref="LayoutColor.IsValid"/>
    /// already validates a fill/font color). <c>size</c>/<c>fontname</c> are left unvalidated here,
    /// the same way an ordinary <c>width</c>/<c>height</c>/<c>zoom</c> value already is -- a
    /// malformed number silently fails to apply later (<see cref="LayoutNumber.TryParse"/>) rather
    /// than being treated as a parse error, and a font name is arbitrary text.</summary>
    public static bool IsValidValue(string attribute, string value) => attribute switch
    {
        Bold or Italic or Strike => value is "0" or "1",
        Underline => UnderlineValues.Contains(value),
        Size or FontName => true,
        BorderLeft or BorderRight or BorderTop or BorderBottom => IsValidBorderValue(value),
        _ => false,
    };

    /// <summary>A3: <c>&lt;線種&gt;</c> alone, or <c>&lt;線種&gt; #RRGGBB</c> -- the color half, when
    /// present, is validated the same way a fill/font color is (upper-case hex only, and never the
    /// literal <c>none</c>, since the line style itself already says "no border").</summary>
    private static bool IsValidBorderValue(string value)
    {
        int space = value.IndexOf(' ');
        string style = space < 0 ? value : value[..space];
        if (!BorderStyles.Contains(style))
        {
            return false;
        }
        if (space < 0)
        {
            return true;
        }
        string color = value[(space + 1)..];
        return color != LayoutColor.None && LayoutColor.IsValid(color);
    }
}
