using System.Text;
using ClosedXML.Excel;

namespace Tsheet.Xlsx;

/// <summary>★(依頼 2026-09-24「新規作成して編集に入るコマンドを作って欲しい」): the
/// empty workbook `tsheet new` hands to the editor -- one sheet, nothing else. Whatever the person
/// types into it (a header in row 1, rows below) is read with <see cref="XlsxImporter"/>, the same
/// as any other xlsx tsheet did not generate.</summary>
public static class XlsxBlankWorkbook
{
    /// <summary>Excel's own limit on a sheet name's length.</summary>
    private const int MaxSheetNameLength = 31;

    public static byte[] Create(string sheetName)
    {
        using var workbook = new XLWorkbook();
        IXLWorksheet ws = workbook.AddWorksheet(sheetName);
        // Row 1 is bold, like a generated workbook's header: it says where the column names go, and a
        // header typed there reads back as tsheet's own default look -- nothing for the layout file
        // to record (measured: a plain row 1 left "bold 0" per column). Not frozen, though: import
        // records a freeze as it finds it, so that alone would leave a layout file behind.
        ws.Row(1).Style.Font.Bold = true;
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    /// <summary>A sheet name for a new book at <paramref name="c7Path"/>: the file's own name, made
    /// into something both Excel (no <c>[]:*?/\</c>, at most 31 characters, not wrapped in
    /// apostrophes) and C7 (§3.3: no tab, line break or backslash) accept.</summary>
    public static string SheetNameFor(string c7Path)
    {
        string name = Path.GetFileNameWithoutExtension(c7Path);
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(c is '[' or ']' or ':' or '*' or '?' or '/' or '\\' or '\t' or '\r' or '\n' ? '_' : c);
        }
        string cleaned = sb.ToString().Trim().Trim('\'').Trim();
        if (cleaned.Length > MaxSheetNameLength)
        {
            cleaned = cleaned[..MaxSheetNameLength].TrimEnd();
        }
        return cleaned.Length == 0 ? "Sheet1" : cleaned;
    }
}
