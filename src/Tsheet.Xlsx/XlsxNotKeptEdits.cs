using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClosedXML.Excel;
using Tsheet.Core;
using Tsheet.Formula;

namespace Tsheet.Xlsx;

/// <summary>★(依頼 2026-09-24「c7 が対応していない書き方やレイアウトを検知した時、利用者が
/// 気づいて報告できる経路が欲しい」): an edit a person made in the spreadsheet that absorbing could
/// not keep -- the save itself was taken, so this is not a failure, but until now it was dropped
/// without a word (measured: a formula typed into a value column, a formula-column cell given a
/// different formula, merged cells, conditional formatting, alignment -- all exit 0, nothing said).
/// <see cref="Key"/> names *what* was not kept without counts, so a watching session (`open`) can
/// say each one once instead of on every later save of the same xlsx.</summary>
public sealed record NotKeptEdit(string Key, string Message);

/// <summary>Finds <see cref="NotKeptEdit"/>s for <see cref="XlsxReader.ReadBack"/>. Only things
/// tsheet itself never writes into a generated xlsx are looked for, so an unedited round trip says
/// nothing (measured against LibreOffice on the real-world books before this was turned on).</summary>
internal static class XlsxNotKeptEdits
{
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private const int SampleCount = 3;

    internal static NotKeptEdit FormulaInValueColumn(string sheet, string? rowKey, string column, string cellRef, string formula, FieldValue value) =>
        new($"value-formula|{sheet}|{rowKey ?? cellRef}|{column}",
            $"sheet '{sheet}'{RowPart(rowKey)} column '{column}' (cell {cellRef}): the formula ={formula} was not kept -- " +
            $"'{column}' is a value column, so only the value ({(value.IsMissing ? "\\N" : value.Text)}) was taken.");

    internal static NotKeptEdit FormulaChanged(string sheet, string? rowKey, string column, string cellRef, string formula, string columnFormula) =>
        new($"formula-changed|{sheet}|{rowKey ?? cellRef}|{column}",
            $"sheet '{sheet}'{RowPart(rowKey)} column '{column}' (cell {cellRef}): the formula was changed to ={formula}, " +
            $"but '{column}' has one formula for every row ({columnFormula}) -- this change was not kept, and the cell goes back " +
            "to the column's formula the next time the xlsx is generated. To change only this cell, add an exception entry " +
            "to the text (C7 §7.1); to change every row, change the column's formula in the text.");

    /// <summary>A formula-column cell's formula, as the spreadsheet saved it, is the column's own
    /// formula for that row -- compared by shape, not by text: whitespace, <c>$</c>, quotes around
    /// sheet names, letter case and the <c>_xlfn.</c> prefix are what editors rewrite on save, and a
    /// column range's end row (<c>B2:B50</c>) moves by itself when rows are added or removed.</summary>
    internal static bool SameShape(string actualA1, string expectedA1) =>
        string.Equals(Shape(actualA1), Shape(expectedA1), StringComparison.Ordinal);

    private static readonly Regex ColumnRangeFromFirstDataRow = new(@"(?<![A-Z0-9_.])([A-Z]{1,3})2:\1\d+(?![0-9])", RegexOptions.CultureInvariant);

    private static string Shape(string a1)
    {
        string s = XlfnPrefix.Strip(a1.TrimStart('='));
        var sb = new StringBuilder(s.Length);
        var outside = new StringBuilder();
        bool inString = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (inString)
            {
                sb.Append(c);
                if (c == '"')
                {
                    if (i + 1 < s.Length && s[i + 1] == '"')
                    {
                        sb.Append('"');
                        i++;
                        continue;
                    }
                    inString = false;
                }
                continue;
            }
            if (c == '"')
            {
                sb.Append(ColumnRangeFromFirstDataRow.Replace(outside.ToString(), "$1 2:$1 *"));
                outside.Clear();
                sb.Append(c);
                inString = true;
                continue;
            }
            if (char.IsWhiteSpace(c) || c == '$' || c == '\'')
            {
                continue;
            }
            outside.Append(char.ToUpperInvariant(c));
        }
        sb.Append(ColumnRangeFromFirstDataRow.Replace(outside.ToString(), "$1 2:$1 *"));
        return sb.ToString();
    }

    /// <summary>A sheet in the xlsx that is not a section of the text: nothing on it is read.</summary>
    internal static void ExtraSheets(XLWorkbook workbook, TsheetReadResult original, List<NotKeptEdit> into)
    {
        var known = new HashSet<string>(original.Sheets.Select(s => s.Name).Concat(original.Grids.Select(g => g.Name)), StringComparer.Ordinal);
        foreach (IXLWorksheet ws in workbook.Worksheets)
        {
            if (known.Contains(ws.Name) || !ws.CellsUsed(XLCellsUsedOptions.Contents).Any())
            {
                continue;
            }
            into.Add(new NotKeptEdit($"extra-sheet|{ws.Name}",
                $"sheet '{ws.Name}' is not in the text, so nothing on it was taken. A new sheet is added as a new section in the text, not in the spreadsheet."));
        }
    }

    /// <summary>Per table sheet: merged cells, conditional formatting, alignment/wrapping,
    /// comments, and pictures/charts/shapes -- none of which the text or the layout file keeps.</summary>
    internal static void Layout(byte[] xlsxBytes, IXLWorksheet ws, XDocument sheetXml, AlignedXfs alignedXfs, List<NotKeptEdit> into)
    {
        string sheetName = ws.Name;
        XElement root = sheetXml.Root!;
        XNamespace m = XlsxPackage.Main;

        List<string> merges = root.Element(m + "mergeCells")?.Elements(m + "mergeCell")
            .Select(e => (string?)e.Attribute("ref") ?? "").Where(r => r.Length > 0).ToList() ?? new List<string>();
        if (merges.Count > 0)
        {
            into.Add(new NotKeptEdit($"merge|{sheetName}",
                $"sheet '{sheetName}': {merges.Count} merged cell range(s) ({Sample(merges)}) were not kept -- merging cells is not saved."));
        }

        int conditional = root.Descendants().Count(e => e.Name.LocalName == "conditionalFormatting");
        if (conditional > 0)
        {
            into.Add(new NotKeptEdit($"conditional|{sheetName}",
                $"sheet '{sheetName}': {conditional} conditional formatting rule set(s) were not kept -- conditional formatting is not saved."));
        }

        if (alignedXfs.Aligned.Count > 0 || alignedXfs.WrapOnly.Count > 0)
        {
            // Wrapping alone on a cell whose text has a line break is what ClosedXML itself writes
            // for such a value (measured: tsheet's own unedited round trip of a book with "\n" in
            // a value) -- and what Excel does on Alt+Enter -- so only wrapping elsewhere counts.
            List<string> aligned = root.Element(m + "sheetData")?.Elements(m + "row").Elements(m + "c")
                .Where(c => int.TryParse((string?)c.Attribute("s"), out int s)
                    && (alignedXfs.Aligned.Contains(s)
                        || (alignedXfs.WrapOnly.Contains(s) && !CellTextHasLineBreak(ws, (string?)c.Attribute("r")))))
                .Select(c => (string?)c.Attribute("r") ?? "").ToList() ?? new List<string>();
            if (aligned.Count > 0)
            {
                into.Add(new NotKeptEdit($"alignment|{sheetName}",
                    $"sheet '{sheetName}': alignment or text wrapping on {aligned.Count} cell(s) ({Sample(aligned)}) was not kept -- alignment and wrapping are not saved."));
            }
        }

        List<string> comments = CommentRefs(xlsxBytes, sheetName);
        if (comments.Count > 0)
        {
            into.Add(new NotKeptEdit($"comment|{sheetName}",
                $"sheet '{sheetName}': {comments.Count} comment(s)/note(s) ({Sample(comments)}) were not kept -- comments are not saved."));
        }

        if (root.Element(m + "drawing") is { } drawing && DrawingHasContent(xlsxBytes, sheetName, (string?)drawing.Attribute(R + "id")))
        {
            into.Add(new NotKeptEdit($"drawing|{sheetName}",
                $"sheet '{sheetName}': pictures, charts or shapes were not kept -- they are not saved."));
        }
    }

    internal sealed record AlignedXfs(IReadOnlySet<int> Aligned, IReadOnlySet<int> WrapOnly)
    {
        internal static readonly AlignedXfs None = new(new HashSet<int>(), new HashSet<int>());
    }

    /// <summary>Indexes of <c>cellXfs</c> entries that carry an alignment other than the default
    /// (general / bottom / no wrap), split into "wrapping and nothing else" and everything else.
    /// tsheet never writes an alignment apart from that wrapping (see <see cref="Layout"/>).</summary>
    internal static AlignedXfs AlignedCellXfs(byte[] xlsxBytes)
    {
        var aligned = new HashSet<int>();
        var wrapOnly = new HashSet<int>();
        var result = new AlignedXfs(aligned, wrapOnly);
        XDocument styles;
        try
        {
            styles = XlsxPackage.StylesXml(xlsxBytes);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException)
        {
            return result;
        }
        XElement? cellXfs = styles.Root?.Element(XlsxPackage.Main + "cellXfs");
        if (cellXfs is null)
        {
            return result;
        }
        int i = 0;
        foreach (XElement xf in cellXfs.Elements(XlsxPackage.Main + "xf"))
        {
            if (xf.Element(XlsxPackage.Main + "alignment") is { } a)
            {
                if (!IsDefaultAlignment(a))
                {
                    aligned.Add(i);
                }
                else if (IsTrue(a.Attribute("wrapText")))
                {
                    wrapOnly.Add(i);
                }
            }
            i++;
        }
        return result;
    }

    private static bool IsDefaultAlignment(XElement a)
    {
        string? horizontal = (string?)a.Attribute("horizontal");
        string? vertical = (string?)a.Attribute("vertical");
        return horizontal is null or "general"
            && vertical is null or "bottom"
            && !IsTrue(a.Attribute("shrinkToFit"))
            && IsZero(a.Attribute("indent"))
            && IsZero(a.Attribute("textRotation"));
    }

    private static bool IsTrue(XAttribute? attr) => (string?)attr is "1" or "true";

    private static bool IsZero(XAttribute? attr) => attr is null || (string)attr is "0" or "";

    private static bool CellTextHasLineBreak(IXLWorksheet ws, string? cellRef)
    {
        if (string.IsNullOrEmpty(cellRef))
        {
            return false;
        }
        try
        {
            return ws.Cell(cellRef).GetString().Contains('\n');
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>A <c>&lt;drawing&gt;</c> part with nothing anchored in it is not a picture: LibreOffice
    /// writes an empty one for every sheet it saves (measured on all 12 real-world books).</summary>
    private static bool DrawingHasContent(byte[] xlsxBytes, string sheetName, string? relId)
    {
        if (relId is null)
        {
            return false;
        }
        try
        {
            string sheetPath = XlsxPackage.WorksheetXmlPathBySheetName(xlsxBytes, sheetName);
            string dir = sheetPath[..(sheetPath.LastIndexOf('/') + 1)];
            string relsPath = dir + "_rels/" + sheetPath[(sheetPath.LastIndexOf('/') + 1)..] + ".rels";
            XDocument rels = XDocument.Parse(XlsxPackage.ReadEntryText(xlsxBytes, relsPath));
            XElement? rel = rels.Descendants(Rel + "Relationship").FirstOrDefault(r => (string?)r.Attribute("Id") == relId);
            if (rel is null)
            {
                return false;
            }
            string target = (string)rel.Attribute("Target")!;
            string path = target.StartsWith('/') ? target.TrimStart('/') : Normalize(dir + target);
            return XDocument.Parse(XlsxPackage.ReadEntryText(xlsxBytes, path)).Root?.HasElements ?? false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException)
        {
            return false;
        }
    }

    private static List<string> CommentRefs(byte[] xlsxBytes, string sheetName)
    {
        try
        {
            string sheetPath = XlsxPackage.WorksheetXmlPathBySheetName(xlsxBytes, sheetName);
            string dir = sheetPath[..(sheetPath.LastIndexOf('/') + 1)];
            string relsPath = dir + "_rels/" + sheetPath[(sheetPath.LastIndexOf('/') + 1)..] + ".rels";
            XDocument rels = XDocument.Parse(XlsxPackage.ReadEntryText(xlsxBytes, relsPath));
            var refs = new List<string>();
            foreach (XElement rel in rels.Descendants(Rel + "Relationship")
                .Where(r => ((string?)r.Attribute("Type") ?? "").EndsWith("/comments", StringComparison.Ordinal)))
            {
                string target = (string)rel.Attribute("Target")!;
                string path = target.StartsWith('/') ? target.TrimStart('/') : Normalize(dir + target);
                XDocument part = XDocument.Parse(XlsxPackage.ReadEntryText(xlsxBytes, path));
                refs.AddRange(part.Descendants(XlsxPackage.Main + "comment").Select(c => (string?)c.Attribute("ref") ?? "").Where(r => r.Length > 0));
            }
            return refs;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException)
        {
            // No rels part at all (the common case -- a sheet with nothing attached) lands here too.
            return new List<string>();
        }
    }

    private static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (string p in path.Split('/'))
        {
            if (p == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else if (p is not ("." or ""))
            {
                parts.Add(p);
            }
        }
        return string.Join('/', parts);
    }

    private static string Sample(IReadOnlyList<string> refs) =>
        string.Join(", ", refs.Take(SampleCount)) + (refs.Count > SampleCount ? ", ..." : "");

    private static string RowPart(string? rowKey) => rowKey is null ? "" : $" row '{rowKey}'";
}
