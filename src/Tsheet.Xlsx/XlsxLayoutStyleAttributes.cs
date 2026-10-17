using ClosedXML.Excel;
using Tsheet.Core;

namespace Tsheet.Xlsx;

/// <summary>Reads a style attribute's actual value off a real <see cref="IXLCell"/>, resolving a
/// border's color the same way a fill/font color already is (<see cref="XlsxLayoutColors.Resolve"/>)
/// -- returns <see langword="null"/> only when a border color could not be resolved (C10), the same
/// "leave it as the current declaration" signal <c>ResolveFill</c>/<c>ResolveFont</c> already use.</summary>
internal delegate string? StyleValueReader(XLWorkbook workbook, IXLCell cell, ref int unresolvedColors);

/// <summary>docs/design.md D36: the xlsx-specific half of the ten style attributes (A3) --
/// <see cref="LayoutStyleAttribute"/> in <c>Tsheet.Core</c> is the pure text/vocabulary half (names,
/// order, value validation). <see cref="Apply"/> is used by <see cref="XlsxLayoutWriter"/>
/// (generation only needs to *write* a declared value, never a default). <see cref="BuildSpecs"/> is
/// used by <see cref="XlsxLayoutReconciler"/> and <see cref="XlsxLayoutImportBuilder"/>, which both
/// need to *read* a cell's actual value and compare it against A5's default -- for every attribute
/// except <c>size</c>/<c>fontname</c> that default is a fixed constant, but those two default to the
/// book's own declared (or generation's own) default font, so it is passed in rather than
/// hard-coded.</summary>
internal static class XlsxLayoutStyleAttributes
{
    /// <summary>ClosedXML's own built-in default (measured, spikes/task036-style-eval) -- what a
    /// freshly created cell has when nothing (neither a <c>bookfont</c>/<c>booksize</c> entry nor a
    /// more specific style entry) says otherwise. A1's "無ければ今までの生成の既定のまま" is this
    /// exact value.</summary>
    internal const string DefaultBookFontName = "Calibri";
    internal const string DefaultBookFontSizeText = "11";

    /// <summary>Excel's automatic/default border color -- the same value <see
    /// cref="XlsxLayoutWriter.DefaultFontColor"/> already is for font color, measured to be
    /// identical for a border (spikes/task036-style-eval).</summary>
    private const string DefaultBorderColor = "#000000";

    internal sealed record Spec(string Attribute, StyleValueReader Read, string BodyDefault, string HeaderDefault);

    /// <summary>One spec per A3 attribute, in A4's order. <paramref name="bookFontDefault"/>/
    /// <paramref name="bookSizeDefault"/> are the already-resolved "what counts as unstyled here"
    /// baseline for <c>fontname</c>/<c>size</c> (the book's own declared default, or <see
    /// cref="DefaultBookFontName"/>/<see cref="DefaultBookFontSizeText"/> absent one) -- every other
    /// attribute's default is fixed (A5: body 0/none/none, header bold defaults to 1 instead).</summary>
    internal static IReadOnlyList<Spec> BuildSpecs(string bookFontDefault, string bookSizeDefault) => new[]
    {
        new Spec(LayoutStyleAttribute.Bold,
            ReadBold, BodyDefault: "0", HeaderDefault: "1"),
        new Spec(LayoutStyleAttribute.Italic,
            ReadItalic, BodyDefault: "0", HeaderDefault: "0"),
        new Spec(LayoutStyleAttribute.Underline,
            ReadUnderline, BodyDefault: "none", HeaderDefault: "none"),
        new Spec(LayoutStyleAttribute.Strike,
            ReadStrike, BodyDefault: "0", HeaderDefault: "0"),
        new Spec(LayoutStyleAttribute.Size,
            ReadSize, BodyDefault: bookSizeDefault, HeaderDefault: bookSizeDefault),
        new Spec(LayoutStyleAttribute.FontName,
            ReadFontName, BodyDefault: bookFontDefault, HeaderDefault: bookFontDefault),
        new Spec(LayoutStyleAttribute.BorderLeft,
            ReadBorderLeft, BodyDefault: LayoutStyleAttribute.BorderNone, HeaderDefault: LayoutStyleAttribute.BorderNone),
        new Spec(LayoutStyleAttribute.BorderRight,
            ReadBorderRight, BodyDefault: LayoutStyleAttribute.BorderNone, HeaderDefault: LayoutStyleAttribute.BorderNone),
        new Spec(LayoutStyleAttribute.BorderTop,
            ReadBorderTop, BodyDefault: LayoutStyleAttribute.BorderNone, HeaderDefault: LayoutStyleAttribute.BorderNone),
        new Spec(LayoutStyleAttribute.BorderBottom,
            ReadBorderBottom, BodyDefault: LayoutStyleAttribute.BorderNone, HeaderDefault: LayoutStyleAttribute.BorderNone),
    };

    private static string? ReadBold(XLWorkbook workbook, IXLCell cell, ref int unresolvedColors) => cell.Style.Font.Bold ? "1" : "0";
    private static string? ReadItalic(XLWorkbook workbook, IXLCell cell, ref int unresolvedColors) => cell.Style.Font.Italic ? "1" : "0";
    private static string? ReadStrike(XLWorkbook workbook, IXLCell cell, ref int unresolvedColors) => cell.Style.Font.Strikethrough ? "1" : "0";
    private static string? ReadUnderline(XLWorkbook workbook, IXLCell cell, ref int unresolvedColors) => UnderlineToText(cell.Style.Font.Underline);
    private static string? ReadSize(XLWorkbook workbook, IXLCell cell, ref int unresolvedColors) => LayoutNumber.Format(cell.Style.Font.FontSize);
    private static string? ReadFontName(XLWorkbook workbook, IXLCell cell, ref int unresolvedColors) => cell.Style.Font.FontName;
    private static string? ReadBorderLeft(XLWorkbook workbook, IXLCell cell, ref int unresolvedColors) =>
        ReadBorder(workbook, cell.Style.Border.LeftBorder, cell.Style.Border.LeftBorderColor, ref unresolvedColors);
    private static string? ReadBorderRight(XLWorkbook workbook, IXLCell cell, ref int unresolvedColors) =>
        ReadBorder(workbook, cell.Style.Border.RightBorder, cell.Style.Border.RightBorderColor, ref unresolvedColors);
    private static string? ReadBorderTop(XLWorkbook workbook, IXLCell cell, ref int unresolvedColors) =>
        ReadBorder(workbook, cell.Style.Border.TopBorder, cell.Style.Border.TopBorderColor, ref unresolvedColors);
    private static string? ReadBorderBottom(XLWorkbook workbook, IXLCell cell, ref int unresolvedColors) =>
        ReadBorder(workbook, cell.Style.Border.BottomBorder, cell.Style.Border.BottomBorderColor, ref unresolvedColors);

    /// <summary>Writes one attribute's declared value onto <paramref name="cell"/> -- generation
    /// only ever applies entries that are actually present (<see cref="XlsxLayoutWriter"/>, same as
    /// <c>ApplyFill</c>/<c>ApplyFont</c>), so it never needs to know any attribute's default.</summary>
    internal static void Apply(IXLCell cell, string attribute, string value)
    {
        switch (attribute)
        {
            case LayoutStyleAttribute.Bold: cell.Style.Font.Bold = value == "1"; break;
            case LayoutStyleAttribute.Italic: cell.Style.Font.Italic = value == "1"; break;
            case LayoutStyleAttribute.Strike: cell.Style.Font.Strikethrough = value == "1"; break;
            case LayoutStyleAttribute.Underline: cell.Style.Font.Underline = TextToUnderline(value); break;
            case LayoutStyleAttribute.Size:
                if (LayoutNumber.TryParse(value, out double size)) cell.Style.Font.FontSize = size;
                break;
            case LayoutStyleAttribute.FontName: cell.Style.Font.FontName = value; break;
            case LayoutStyleAttribute.BorderLeft: ApplyBorder(value, out XLBorderStyleValues bl, out XLColor? blc); cell.Style.Border.LeftBorder = bl; if (blc is not null) cell.Style.Border.LeftBorderColor = blc; break;
            case LayoutStyleAttribute.BorderRight: ApplyBorder(value, out XLBorderStyleValues br, out XLColor? brc); cell.Style.Border.RightBorder = br; if (brc is not null) cell.Style.Border.RightBorderColor = brc; break;
            case LayoutStyleAttribute.BorderTop: ApplyBorder(value, out XLBorderStyleValues bt, out XLColor? btc); cell.Style.Border.TopBorder = bt; if (btc is not null) cell.Style.Border.TopBorderColor = btc; break;
            case LayoutStyleAttribute.BorderBottom: ApplyBorder(value, out XLBorderStyleValues bb, out XLColor? bbc); cell.Style.Border.BottomBorder = bb; if (bbc is not null) cell.Style.Border.BottomBorderColor = bbc; break;
            default: throw new ArgumentOutOfRangeException(nameof(attribute), attribute, "unknown style attribute.");
        }
    }

    private static void ApplyBorder(string value, out XLBorderStyleValues style, out XLColor? color)
    {
        int space = value.IndexOf(' ');
        string styleText = space < 0 ? value : value[..space];
        style = TextToBorderStyle(styleText);
        color = space < 0 ? null : XLColor.FromHtml(value[(space + 1)..]);
    }

    private static string? ReadBorder(XLWorkbook workbook, XLBorderStyleValues style, XLColor color, ref int unresolvedColors)
    {
        string styleText = BorderStyleToText(style);
        if (styleText == LayoutStyleAttribute.BorderNone)
        {
            // A3: a "none" border carries no color at all -- whatever color is stored alongside it
            // is meaningless (Excel always stores *some* color even for a style-less border edge).
            return LayoutStyleAttribute.BorderNone;
        }
        string? resolved = XlsxLayoutColors.Resolve(workbook, color);
        if (resolved is null)
        {
            unresolvedColors++;
            return null;
        }
        return resolved == DefaultBorderColor ? styleText : $"{styleText} {resolved}";
    }

    private static string UnderlineToText(XLFontUnderlineValues value) => value switch
    {
        XLFontUnderlineValues.None => "none",
        XLFontUnderlineValues.Single => "single",
        XLFontUnderlineValues.Double => "double",
        XLFontUnderlineValues.SingleAccounting => "singleaccounting",
        XLFontUnderlineValues.DoubleAccounting => "doubleaccounting",
        _ => throw new InvalidOperationException($"Unknown XLFontUnderlineValues {value}."),
    };

    private static XLFontUnderlineValues TextToUnderline(string text) => text switch
    {
        "none" => XLFontUnderlineValues.None,
        "single" => XLFontUnderlineValues.Single,
        "double" => XLFontUnderlineValues.Double,
        "singleaccounting" => XLFontUnderlineValues.SingleAccounting,
        "doubleaccounting" => XLFontUnderlineValues.DoubleAccounting,
        _ => throw new ArgumentOutOfRangeException(nameof(text), text, "unknown underline value (should already be validated by LayoutStyleAttribute.IsValidValue)."),
    };

    private static string BorderStyleToText(XLBorderStyleValues value) => value switch
    {
        XLBorderStyleValues.None => "none",
        XLBorderStyleValues.Thin => "thin",
        XLBorderStyleValues.Medium => "medium",
        XLBorderStyleValues.Thick => "thick",
        XLBorderStyleValues.Dashed => "dashed",
        XLBorderStyleValues.Dotted => "dotted",
        XLBorderStyleValues.Double => "double",
        XLBorderStyleValues.Hair => "hair",
        XLBorderStyleValues.MediumDashed => "mediumdashed",
        XLBorderStyleValues.DashDot => "dashdot",
        XLBorderStyleValues.MediumDashDot => "mediumdashdot",
        XLBorderStyleValues.DashDotDot => "dashdotdot",
        XLBorderStyleValues.MediumDashDotDot => "mediumdashdotdot",
        XLBorderStyleValues.SlantDashDot => "slantdashdot",
        _ => throw new InvalidOperationException($"Unknown XLBorderStyleValues {value}."),
    };

    private static XLBorderStyleValues TextToBorderStyle(string text) => text switch
    {
        "none" => XLBorderStyleValues.None,
        "thin" => XLBorderStyleValues.Thin,
        "medium" => XLBorderStyleValues.Medium,
        "thick" => XLBorderStyleValues.Thick,
        "dashed" => XLBorderStyleValues.Dashed,
        "dotted" => XLBorderStyleValues.Dotted,
        "double" => XLBorderStyleValues.Double,
        "hair" => XLBorderStyleValues.Hair,
        "mediumdashed" => XLBorderStyleValues.MediumDashed,
        "dashdot" => XLBorderStyleValues.DashDot,
        "mediumdashdot" => XLBorderStyleValues.MediumDashDot,
        "dashdotdot" => XLBorderStyleValues.DashDotDot,
        "mediumdashdotdot" => XLBorderStyleValues.MediumDashDotDot,
        "slantdashdot" => XLBorderStyleValues.SlantDashDot,
        _ => throw new ArgumentOutOfRangeException(nameof(text), text, "unknown border style (should already be validated by LayoutStyleAttribute.IsValidValue)."),
    };
}
