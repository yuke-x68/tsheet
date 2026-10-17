using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Tsheet.Cli.Tests;

/// <summary>
/// Reads/mutates an xlsx package's raw XML directly (bypassing ClosedXML entirely), only for the
/// `absorb`-fails-on-a-corrupted-cache negative test: it has to simulate an xlsx whose cached
/// formula value (C7 §5.4) no longer agrees with what tsheet's own evaluator would compute,
/// something no legitimate CLI operation would ever produce. Mirrors
/// tests/Tsheet.Xlsx.Tests/XlsxXmlInspector.cs's approach (that file does the same kind of raw
/// zip/XML surgery for the library-level version of this test); duplicated here rather than
/// shared, matching this repo's existing convention of small self-contained test helpers per test
/// project.
/// </summary>
internal static class XlsxCorruption
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>The cached <c>&lt;v&gt;</c> text of <paramref name="cellRef"/> on sheet
    /// <paramref name="sheetName"/>, straight from the package XML.</summary>
    public static string ReadCachedValue(byte[] xlsxBytes, string sheetName, string cellRef)
    {
        XDocument sheetXml = WorksheetXmlBySheetName(xlsxBytes, sheetName);
        XElement cell = FindCell(sheetXml, cellRef);
        XElement value = cell.Element(Main + "v")
            ?? throw new InvalidOperationException($"cell {cellRef} on sheet '{sheetName}' has no cached <v>.");
        return value.Value;
    }

    /// <summary>Returns a copy of <paramref name="xlsxBytes"/> with <paramref name="cellRef"/>'s
    /// cached value replaced, leaving every other package entry untouched.</summary>
    public static byte[] WithCachedValueReplaced(byte[] xlsxBytes, string sheetName, string cellRef, string newValue)
    {
        string sheetPath = WorksheetXmlPathBySheetName(xlsxBytes, sheetName);

        using var ms = new MemoryStream();
        ms.Write(xlsxBytes, 0, xlsxBytes.Length);
        ms.Position = 0;

        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.GetEntry(sheetPath)
                ?? throw new InvalidOperationException($"xlsx package has no entry '{sheetPath}'.");
            string xml;
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
            {
                xml = reader.ReadToEnd();
            }

            XDocument doc = XDocument.Parse(xml);
            XElement cell = FindCell(doc, cellRef);
            XElement value = cell.Element(Main + "v")
                ?? throw new InvalidOperationException($"cell {cellRef} has no cached <v>.");
            value.Value = newValue;

            entry.Delete();
            ZipArchiveEntry created = zip.CreateEntry(sheetPath);
            using var writer = new StreamWriter(created.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>" + doc.Root!.ToString(SaveOptions.DisableFormatting));
        }

        return ms.ToArray();
    }

    /// <summary>task027 (C7 §10.3, R23): returns a copy of <paramref name="xlsxBytes"/> with each
    /// of <paramref name="cellRefs"/>'s <c>&lt;c&gt;</c> element removed entirely (not just its
    /// cached value cleared) -- this is what a real editor (measured 2026-09-21: LibreOffice)
    /// leaves behind for an empty-string cell on an otherwise no-edit save, which
    /// <see cref="WithCachedValueReplaced"/> cannot simulate since it requires the cell (and its
    /// <c>&lt;v&gt;</c>) to already exist.</summary>
    public static byte[] WithCellsRemoved(byte[] xlsxBytes, string sheetName, params string[] cellRefs)
    {
        string sheetPath = WorksheetXmlPathBySheetName(xlsxBytes, sheetName);

        using var ms = new MemoryStream();
        ms.Write(xlsxBytes, 0, xlsxBytes.Length);
        ms.Position = 0;

        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.GetEntry(sheetPath)
                ?? throw new InvalidOperationException($"xlsx package has no entry '{sheetPath}'.");
            string xml;
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
            {
                xml = reader.ReadToEnd();
            }

            XDocument doc = XDocument.Parse(xml);
            foreach (string cellRef in cellRefs)
            {
                FindCell(doc, cellRef).Remove();
            }

            entry.Delete();
            ZipArchiveEntry created = zip.CreateEntry(sheetPath);
            using var writer = new StreamWriter(created.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>" + doc.Root!.ToString(SaveOptions.DisableFormatting));
        }

        return ms.ToArray();
    }

    private static XElement FindCell(XDocument sheetXml, string cellRef) =>
        sheetXml.Descendants(Main + "c").First(e => (string?)e.Attribute("r") == cellRef);

    private static XDocument WorksheetXmlBySheetName(byte[] xlsxBytes, string sheetName) =>
        XDocument.Parse(ReadEntryText(xlsxBytes, WorksheetXmlPathBySheetName(xlsxBytes, sheetName)));

    private static string WorksheetXmlPathBySheetName(byte[] xlsxBytes, string sheetName)
    {
        XDocument workbook = XDocument.Parse(ReadEntryText(xlsxBytes, "xl/workbook.xml"));
        XElement sheetEl = workbook.Descendants(Main + "sheet").First(e => (string?)e.Attribute("name") == sheetName);
        string rId = (string)sheetEl.Attribute(R + "id")!;

        XDocument rels = XDocument.Parse(ReadEntryText(xlsxBytes, "xl/_rels/workbook.xml.rels"));
        XElement relEl = rels.Descendants(Rel + "Relationship").First(e => (string?)e.Attribute("Id") == rId);
        string target = (string)relEl.Attribute("Target")!;

        return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
    }

    private static string ReadEntryText(byte[] xlsxBytes, string entryPath)
    {
        using var ms = new MemoryStream(xlsxBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        ZipArchiveEntry entry = zip.GetEntry(entryPath)
            ?? throw new InvalidOperationException($"xlsx package has no entry '{entryPath}'.");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
