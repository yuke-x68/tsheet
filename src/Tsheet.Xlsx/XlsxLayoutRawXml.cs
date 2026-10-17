using System.Globalization;
using System.Xml.Linq;

namespace Tsheet.Xlsx;

/// <summary>
/// docs/design.md D35 C9: <c>import</c> must only carry over a column width/row height that was
/// actually <c>customWidth</c>/<c>customHeight</c> in the source file -- never a sheet-wide
/// default. The ClosedXML object model has no such flag (a column's/row's own
/// <c>Width</c>/<c>Height</c> reads the same whether or not it was ever explicitly set,
/// docs/layout-format.md's own spike, spikes/task035-layout-eval), so this reads the raw
/// <c>&lt;cols&gt;</c>/<c>&lt;row&gt;</c> XML directly, the same way <see cref="XlsxPackage"/>
/// already does for the one other thing the object model cannot answer precisely.
/// </summary>
internal static class XlsxLayoutRawXml
{
    internal static IReadOnlyDictionary<int, double> CustomColumnWidths(XDocument sheetXml)
    {
        var result = new Dictionary<int, double>();
        foreach (XElement col in sheetXml.Descendants(XlsxPackage.Main + "col"))
        {
            if (!IsTrue(col.Attribute("customWidth")))
            {
                continue;
            }
            if (!double.TryParse((string?)col.Attribute("width"), NumberStyles.Float, CultureInfo.InvariantCulture, out double width))
            {
                continue;
            }
            int min = (int)col.Attribute("min")!;
            int max = (int)col.Attribute("max")!;
            for (int i = min; i <= max; i++)
            {
                result[i] = width;
            }
        }
        return result;
    }

    /// <summary>★(利用者側の報告を追って 2026-09-23): xsd:boolean は "1" と "true" の両方を
    /// 許す。"1" だけを見ていたので、`customWidth="true"` と書く xlsx(実データでは IngameStageData)の
    /// 列幅が 1 本も持ち越されていなかった。</summary>
    private static bool IsTrue(XAttribute? attr) => (string?)attr is "1" or "true";

    internal static IReadOnlyDictionary<int, double> CustomRowHeights(XDocument sheetXml)
    {
        var result = new Dictionary<int, double>();
        foreach (XElement row in sheetXml.Descendants(XlsxPackage.Main + "row"))
        {
            if (!IsTrue(row.Attribute("customHeight")))
            {
                continue;
            }
            if (!double.TryParse((string?)row.Attribute("ht"), NumberStyles.Float, CultureInfo.InvariantCulture, out double height))
            {
                continue;
            }
            int r = (int)row.Attribute("r")!;
            result[r] = height;
        }
        return result;
    }

    /// <summary>task036 A1/C4: <paramref name="stylesXml"/>'s <c>cellStyleXfs</c> entry 0 -- the
    /// workbook's "標準"/Normal named cell style, i.e. what a cell with no style override at all
    /// actually renders as. Read directly from the raw XML rather than via
    /// <c>XLWorkbook.Style</c>, which was measured (spikes/task036-style-eval) to not reflect this
    /// reliably on a re-opened workbook. Returns <see langword="null"/> for either half when
    /// <c>styles.xml</c> is missing the element entirely (should not happen for a well-formed xlsx,
    /// but this reader never throws for it -- C11's spirit of "report, don't crash" extends to
    /// reading a foreign file at <c>import</c> time too).</summary>
    internal static (string? FontName, double? Size) BookDefaultFont(XDocument stylesXml)
    {
        XElement? cellStyleXfs = stylesXml.Element(XlsxPackage.Main + "styleSheet")?.Element(XlsxPackage.Main + "cellStyleXfs");
        XElement? xf0 = cellStyleXfs?.Elements(XlsxPackage.Main + "xf").FirstOrDefault();
        if (xf0 is null || !int.TryParse((string?)xf0.Attribute("fontId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int fontId))
        {
            return (null, null);
        }

        XElement? fonts = stylesXml.Element(XlsxPackage.Main + "styleSheet")?.Element(XlsxPackage.Main + "fonts");
        XElement? font = fonts?.Elements(XlsxPackage.Main + "font").ElementAtOrDefault(fontId);
        if (font is null)
        {
            return (null, null);
        }

        string? name = (string?)font.Element(XlsxPackage.Main + "name")?.Attribute("val");
        double? size = double.TryParse((string?)font.Element(XlsxPackage.Main + "sz")?.Attribute("val"), NumberStyles.Float, CultureInfo.InvariantCulture, out double sz)
            ? sz
            : null;
        return (name, size);
    }
}
