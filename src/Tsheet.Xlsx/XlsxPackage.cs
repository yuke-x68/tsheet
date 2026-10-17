using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Tsheet.Xlsx;

/// <summary>
/// Reads xlsx package XML directly, bypassing ClosedXML's cell abstraction, for the one thing it
/// cannot answer precisely: whether a cell has a <c>&lt;c&gt;</c> element in the file at all.
/// Measured 2026-09-09: <c>IXLCell.IsEmpty()</c> returns true both for a cell nothing ever wrote
/// to (C7 §3.1's "missing", <c>\N</c>) and for a cell an empty string was written to (C7 §3.1's
/// "empty string") -- the raw XML is the only place these two are still distinguishable, since a
/// written empty string still gets a <c>&lt;c&gt;</c> element (pointing at an empty shared
/// string) while an untouched cell gets none at all.
/// </summary>
internal static class XlsxPackage
{
    internal static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    internal static string ReadEntryText(byte[] xlsxBytes, string entryPath)
    {
        using var ms = new MemoryStream(xlsxBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        ZipArchiveEntry entry = zip.GetEntry(entryPath)
            ?? throw new InvalidOperationException($"xlsx package has no entry '{entryPath}'.");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Resolves a sheet's worksheet XML entry path by name, via workbook.xml's r:id and
    /// xl/_rels/workbook.xml.rels's Target (mirrors tests/Tsheet.Xlsx.Tests/XlsxXmlInspector.cs,
    /// which does the same thing for test assertions -- this is the production-code twin).</summary>
    internal static string WorksheetXmlPathBySheetName(byte[] xlsxBytes, string sheetName)
    {
        XDocument workbook = XDocument.Parse(ReadEntryText(xlsxBytes, "xl/workbook.xml"));
        XElement sheetEl = workbook.Descendants(Main + "sheet").First(e => (string?)e.Attribute("name") == sheetName);
        string rId = (string)sheetEl.Attribute(R + "id")!;

        XDocument rels = XDocument.Parse(ReadEntryText(xlsxBytes, "xl/_rels/workbook.xml.rels"));
        XElement relEl = rels.Descendants(Rel + "Relationship").First(e => (string?)e.Attribute("Id") == rId);
        string target = (string)relEl.Attribute("Target")!;

        return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
    }

    internal static XDocument WorksheetXmlBySheetName(byte[] xlsxBytes, string sheetName) =>
        XDocument.Parse(ReadEntryText(xlsxBytes, WorksheetXmlPathBySheetName(xlsxBytes, sheetName)));

    /// <summary>task036 (D36): <c>xl/styles.xml</c>, read directly for the one thing ClosedXML's
    /// object model cannot answer reliably after a round trip -- the workbook's actual default cell
    /// style (<see cref="XlsxLayoutRawXml.BookDefaultFont"/>; measured, spikes/task036-style-eval:
    /// <c>XLWorkbook.Style</c> on a freshly re-opened workbook always reports ClosedXML's own
    /// built-in default, never the file's actual <c>cellStyleXfs</c> entry).</summary>
    internal static XDocument StylesXml(byte[] xlsxBytes) => XDocument.Parse(ReadEntryText(xlsxBytes, "xl/styles.xml"));

    /// <summary>Every <c>&lt;c&gt;</c> element in this worksheet, indexed by its <c>r</c>
    /// attribute (e.g. "B2"), regardless of content.</summary>
    internal static Dictionary<string, XElement> IndexCellsByRef(XDocument sheetXml)
    {
        var map = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (XElement cell in sheetXml.Descendants(Main + "c"))
        {
            string? r = (string?)cell.Attribute("r");
            if (r is not null)
            {
                map[r] = cell;
            }
        }
        return map;
    }

    /// <summary>
    /// Rewrites specific cells' <c>&lt;f&gt;</c> element text in place, leaving every other part
    /// of the package -- including those cells' own <c>&lt;v&gt;</c> cached value -- untouched.
    ///
    /// This exists for D11/C3: an XLOOKUP cell must be evaluated by translating it internally
    /// (ClosedXML cannot evaluate XLOOKUP itself -- measured, no public function-registration
    /// API), but the *saved* formula text must stay the original, untranslated XLOOKUP the user
    /// wrote. <see cref="XlsxGenerator"/> gets there by writing the translated formula so
    /// ClosedXML's own evaluate-before-save computes a correct cached value, then calling this to
    /// put the original text back into the cell's <c>&lt;f&gt;</c> without touching the <c>&lt;v&gt;</c>
    /// that evaluation already produced.
    /// </summary>
    internal static byte[] WithFormulaTextReplaced(
        byte[] xlsxBytes, IReadOnlyList<(string SheetName, string CellRef, string NewFormulaText)> replacements)
    {
        if (replacements.Count == 0)
        {
            return xlsxBytes;
        }

        using var ms = new MemoryStream();
        ms.Write(xlsxBytes, 0, xlsxBytes.Length);
        ms.Position = 0;

        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            foreach (IGrouping<string, (string SheetName, string CellRef, string NewFormulaText)> group in
                     replacements.GroupBy(r => r.SheetName))
            {
                string entryPath = WorksheetXmlPathBySheetName(xlsxBytes, group.Key);
                ZipArchiveEntry old = zip.GetEntry(entryPath)
                    ?? throw new InvalidOperationException($"xlsx package has no entry '{entryPath}'.");

                XDocument doc;
                using (var reader = new StreamReader(old.Open(), Encoding.UTF8))
                {
                    doc = XDocument.Parse(reader.ReadToEnd());
                }

                Dictionary<string, XElement> cellsByRef = IndexCellsByRef(doc);
                foreach ((_, string cellRef, string newFormulaText) in group)
                {
                    XElement cell = cellsByRef[cellRef];
                    XElement f = cell.Element(Main + "f")
                        ?? throw new InvalidOperationException($"Cell {cellRef} on sheet '{group.Key}' has no <f> element to replace.");
                    f.Value = newFormulaText;
                }

                old.Delete();
                ZipArchiveEntry created = zip.CreateEntry(entryPath);
                using var writer = new StreamWriter(created.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                doc.Save(writer);
            }
        }

        return ms.ToArray();
    }

    /// <summary>★(利用者側の AI の報告「LibreOffice で無編集のまま保存すると列幅が約 9% ずつ縮む」
    /// 2026-09-23): <c>bookfont</c>/<c>booksize</c> は <c>XLWorkbook.Style</c> に当てていたが、それは
    /// これから作るセルの書式にしか効かず、★ ブックの「標準」スタイル(<c>cellStyleXfs</c> の 0 番)は
    /// ClosedXML 既定の Calibri 11 のまま書かれていた。★ 列幅の単位は「標準」の書体の数字幅で決まる。
    /// LibreOffice は Calibri を(入っていない機械では)Noto Sans JP に差し替えて保存し、★ 同じ画面上の幅を
    /// 新しい単位で書き直す ∴ 数字幅の比(実測 0.910)だけ縮んだ値が戻り、それが保存の度に積み重なった。
    /// ★ 「標準」を宣言どおりの書体にすると LibreOffice は差し替えず、幅の比は 1.000(実測、游ゴシック体 /
    /// Meiryo / メイリオ / Yu Gothic)。★ 0 番の書体そのものは書き換えない —— 「Calibri 11」を明示したセルが
    /// 同じ 0 番を共有していることがある ∴ 宣言の書体を 1 つ足し、「標準」(<c>cellStyleXfs</c> 0 番)と
    /// 書式を持たないセル(<c>cellXfs</c> 0 番)の参照だけをそこへ付け替える。</summary>
    internal static byte[] WithBookDefaultFont(byte[] xlsxBytes, string? fontName, double? fontSize)
    {
        if (fontName is null && fontSize is null)
        {
            return xlsxBytes;
        }

        using var ms = new MemoryStream();
        ms.Write(xlsxBytes, 0, xlsxBytes.Length);
        ms.Position = 0;

        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            const string entryPath = "xl/styles.xml";
            ZipArchiveEntry old = zip.GetEntry(entryPath)
                ?? throw new InvalidOperationException($"xlsx package has no entry '{entryPath}'.");

            XDocument doc;
            using (var reader = new StreamReader(old.Open(), Encoding.UTF8))
            {
                doc = XDocument.Parse(reader.ReadToEnd());
            }

            XElement styleSheet = doc.Element(Main + "styleSheet")
                ?? throw new InvalidOperationException("styles.xml has no <styleSheet>.");
            XElement fonts = styleSheet.Element(Main + "fonts")
                ?? throw new InvalidOperationException("styles.xml has no <fonts>.");
            XElement normalXf = styleSheet.Element(Main + "cellStyleXfs")?.Elements(Main + "xf").FirstOrDefault()
                ?? throw new InvalidOperationException("styles.xml has no cellStyleXfs entry 0.");
            int baseFontId = int.Parse((string?)normalXf.Attribute("fontId") ?? "0", CultureInfo.InvariantCulture);
            List<XElement> fontList = fonts.Elements(Main + "font").ToList();

            var font = new XElement(fontList[baseFontId]);
            if (fontSize is { } size)
            {
                XElement sz = font.Element(Main + "sz") ?? AddFontChild(font, "sz");
                sz.SetAttributeValue("val", size.ToString(CultureInfo.InvariantCulture));
            }
            if (fontName is not null)
            {
                XElement name = font.Element(Main + "name") ?? AddFontChild(font, "name");
                name.SetAttributeValue("val", fontName);
            }
            fonts.Add(font);
            int newFontId = fontList.Count;
            fonts.SetAttributeValue("count", (newFontId + 1).ToString(CultureInfo.InvariantCulture));

            normalXf.SetAttributeValue("fontId", newFontId.ToString(CultureInfo.InvariantCulture));
            styleSheet.Element(Main + "cellXfs")?.Elements(Main + "xf").FirstOrDefault()
                ?.SetAttributeValue("fontId", newFontId.ToString(CultureInfo.InvariantCulture));

            old.Delete();
            ZipArchiveEntry created = zip.CreateEntry(entryPath);
            using var writer = new StreamWriter(created.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            doc.Save(writer);
        }

        return ms.ToArray();

        static XElement AddFontChild(XElement font, string localName)
        {
            var child = new XElement(Main + localName);
            font.Add(child);
            return child;
        }
    }
}
