using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Tsheet.Xlsx.Tests;

/// <summary>
/// Reads generated xlsx bytes as a raw zip/XML package, deliberately bypassing ClosedXML's own
/// read path. This exists because the completion criteria require checking things like
/// "no calcPr element" and "a formula cell's cached &lt;v&gt;" by actually looking at the bytes
/// that were written, not by trusting that ClosedXML's in-memory model (which can recompute a
/// formula's value on access) reflects what is on disk.
/// </summary>
internal static class XlsxXmlInspector
{
    public static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static string ReadEntryText(byte[] xlsxBytes, string entryPath)
    {
        using var ms = new MemoryStream(xlsxBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        ZipArchiveEntry entry = zip.GetEntry(entryPath)
            ?? throw new InvalidOperationException($"xlsx package has no entry '{entryPath}'.");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static bool EntryExists(byte[] xlsxBytes, string entryPath)
    {
        using var ms = new MemoryStream(xlsxBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        return zip.GetEntry(entryPath) is not null;
    }

    public static string WorkbookXml(byte[] xlsxBytes) => ReadEntryText(xlsxBytes, "xl/workbook.xml");

    /// <summary>Resolves a sheet's worksheet XML by name via workbook.xml + its rels, rather than
    /// assuming file-name ordinals, since that mapping is what the OOXML package format actually
    /// guarantees.</summary>
    public static XDocument WorksheetXmlBySheetName(byte[] xlsxBytes, string sheetName) =>
        XDocument.Parse(ReadEntryText(xlsxBytes, WorksheetXmlPathBySheetName(xlsxBytes, sheetName)));

    /// <summary>Resolves the package-relative entry path (e.g. <c>xl/worksheets/sheet1.xml</c>)
    /// for a sheet by name, via workbook.xml's r:id and xl/_rels/workbook.xml.rels's Target --
    /// the Target is either package-root-relative (leading <c>/</c>) or relative to the
    /// referencing part's own folder (<c>xl/</c> for workbook.xml.rels), per OPC.</summary>
    public static string WorksheetXmlPathBySheetName(byte[] xlsxBytes, string sheetName)
    {
        XDocument workbook = XDocument.Parse(WorkbookXml(xlsxBytes));
        XElement sheetEl = workbook.Descendants(Main + "sheet")
            .First(e => (string?)e.Attribute("name") == sheetName);
        string rId = (string)sheetEl.Attribute(R + "id")!;

        XDocument rels = XDocument.Parse(ReadEntryText(xlsxBytes, "xl/_rels/workbook.xml.rels"));
        XElement relEl = rels.Descendants(Rel + "Relationship").First(e => (string?)e.Attribute("Id") == rId);
        string target = (string)relEl.Attribute("Target")!;

        return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
    }

    public static XElement FindCell(XDocument sheetXml, string cellRef) =>
        sheetXml.Descendants(Main + "c").First(e => (string?)e.Attribute("r") == cellRef);

    public static string? CellFormulaText(XElement cell) => cell.Element(Main + "f")?.Value;

    public static string? CellCachedValueText(XElement cell) => cell.Element(Main + "v")?.Value;

    /// <summary>Rewrites one zip entry's text content in place, leaving every other entry's bytes
    /// untouched. Used only to deliberately corrupt a cached value for the negative test -- this
    /// is byte-level surgery on the package, not anything tsheet itself would ever do.</summary>
    public static byte[] WithEntryTextReplaced(byte[] xlsxBytes, string entryPath, Func<string, string> transform)
    {
        using var ms = new MemoryStream();
        ms.Write(xlsxBytes, 0, xlsxBytes.Length);
        ms.Position = 0;

        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry old = zip.GetEntry(entryPath)
                ?? throw new InvalidOperationException($"xlsx package has no entry '{entryPath}'.");
            string original;
            using (var reader = new StreamReader(old.Open(), Encoding.UTF8))
            {
                original = reader.ReadToEnd();
            }
            string replaced = transform(original);

            string fullName = old.FullName;
            old.Delete();
            ZipArchiveEntry created = zip.CreateEntry(fullName);
            using var writer = new StreamWriter(created.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(replaced);
        }

        return ms.ToArray();
    }

    /// <summary>Rewrites one cell's <c>&lt;f&gt;</c> element text in place, leaving its cached
    /// <c>&lt;v&gt;</c> and every other cell/entry untouched. Used to simulate what a second
    /// editor (LibreOffice, a hand-corrupted xlsx) can leave behind in a formula cell -- something
    /// no legitimate tsheet-generated xlsx would ever contain on its own (task019 A1/B1). Mirrors
    /// the production <c>XlsxPackage.WithFormulaTextReplaced</c> (Tsheet.Xlsx), duplicated here
    /// rather than shared, matching this file's own existing convention.</summary>
    public static byte[] WithFormulaTextReplaced(byte[] xlsxBytes, string sheetName, string cellRef, string newFormulaText)
    {
        string entryPath = WorksheetXmlPathBySheetName(xlsxBytes, sheetName);

        using var ms = new MemoryStream();
        ms.Write(xlsxBytes, 0, xlsxBytes.Length);
        ms.Position = 0;

        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry old = zip.GetEntry(entryPath)
                ?? throw new InvalidOperationException($"xlsx package has no entry '{entryPath}'.");
            XDocument doc;
            using (var reader = new StreamReader(old.Open(), Encoding.UTF8))
            {
                doc = XDocument.Parse(reader.ReadToEnd());
            }

            XElement cell = FindCell(doc, cellRef);
            XElement f = cell.Element(Main + "f")
                ?? throw new InvalidOperationException($"Cell {cellRef} on sheet '{sheetName}' has no <f> element to replace.");
            f.Value = newFormulaText;

            old.Delete();
            ZipArchiveEntry created = zip.CreateEntry(entryPath);
            using var writer = new StreamWriter(created.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            doc.Save(writer);
        }

        return ms.ToArray();
    }
}
