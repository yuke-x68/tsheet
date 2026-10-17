using System.Globalization;
using System.Text;

namespace Tsheet.Core;

/// <summary>One line of a <c>.c7layout</c> file this reader could not make sense of
/// (docs/layout-format.md C11): reported by line number and skipped, never fatal to the file as a
/// whole -- the surrounding data operation (xlsx/absorb/open/import) always proceeds using
/// whatever entries did parse (D31: "落ちるより、読めなかったと言って進む").</summary>
internal sealed class LayoutParseError
{
    public int Line { get; }
    public string Message { get; }

    public LayoutParseError(int line, string message)
    {
        Line = line;
        Message = message;
    }
}

internal sealed class LayoutParseResult
{
    public IReadOnlyList<LayoutEntry> Entries { get; }
    public IReadOnlyList<LayoutParseError> Errors { get; }

    /// <summary>task036 A1: the book-wide default font name/size, when the file declares one --
    /// these two carry no sheet at all (layout-format.md A1's "シート名を持たない行"), so unlike
    /// every <see cref="LayoutEntry"/> kind, they are not part of <see cref="Entries"/>.</summary>
    public string? BookFont { get; }
    public string? BookSize { get; }

    public LayoutParseResult(IReadOnlyList<LayoutEntry> entries, IReadOnlyList<LayoutParseError> errors, string? bookFont = null, string? bookSize = null)
    {
        Entries = entries;
        Errors = errors;
        BookFont = bookFont;
        BookSize = bookSize;
    }

    internal static readonly LayoutParseResult Empty = new(Array.Empty<LayoutEntry>(), Array.Empty<LayoutParseError>());
}

/// <summary>
/// Reads and writes <c>.c7layout</c> files (task035, docs/design.md D35; the format itself is
/// specified in <c>docs/layout-format.md</c>, not here). Reuses C7 §4.1's own field escaping
/// (<see cref="RowEscaping"/>/<see cref="FieldEscaping"/>) rather than inventing a second escape
/// scheme for a second tab-separated format (layout-format.md A2).
/// </summary>
internal static class LayoutFile
{
    internal const string Magic = "tsheet-layout";
    internal const string CurrentVersion = "1";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static LayoutParseResult Parse(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return LayoutParseResult.Empty;
        }

        string text;
        try
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                throw new DecoderFallbackException("file starts with a UTF-8 BOM; the layout format requires no BOM.");
            }
            text = Utf8NoBom.GetString(bytes);
            if (text.IndexOf('\r') >= 0)
            {
                throw new DecoderFallbackException("file contains a raw CR byte; the layout format requires LF-only line endings.");
            }
        }
        catch (DecoderFallbackException ex)
        {
            // C11: the whole file is unreadable -- reported once, as if line 1 failed, and
            // treated as if the file were simply absent (zero entries) rather than aborting
            // whatever xlsx/absorb/open/import call is asking for these entries.
            return new LayoutParseResult(Array.Empty<LayoutEntry>(), new[] { new LayoutParseError(1, ex.Message) });
        }

        string[] rawLines = text.Split('\n');
        if (rawLines.Length > 0 && rawLines[^1].Length == 0)
        {
            rawLines = rawLines[..^1];
        }

        if (rawLines.Length == 0)
        {
            return LayoutParseResult.Empty;
        }

        var entries = new List<LayoutEntry>();
        var errors = new List<LayoutParseError>();
        string? bookFont = null, bookSize = null;

        for (int i = 0; i < rawLines.Length; i++)
        {
            int lineNumber = i + 1;
            try
            {
                FieldValue[] fields = RowEscaping.DecodeRow(RowEscaping.SplitRawFields(rawLines[i]));
                if (lineNumber == 1)
                {
                    ParseHeader(fields);
                    continue;
                }

                // task036 A1: bookfont/booksize carry no sheet, so they never become a LayoutEntry
                // at all -- the last occurrence of either wins (no other kind detects a duplicate
                // either, e.g. two "zoom" rows for the same sheet).
                string kind = fields.Length == 0 || fields[0].IsMissing ? string.Empty : fields[0].Text;
                if (kind == "bookfont")
                {
                    bookFont = Text(fields, 1, kind);
                    continue;
                }
                if (kind == "booksize")
                {
                    bookSize = Text(fields, 1, kind);
                    continue;
                }

                entries.Add(ParseDataLine(fields).WithLine(lineNumber));
            }
            catch (FormatException ex)
            {
                errors.Add(new LayoutParseError(lineNumber, ex.Message));
            }
        }

        return new LayoutParseResult(entries, errors, bookFont, bookSize);
    }

    private static void ParseHeader(FieldValue[] fields)
    {
        if (fields.Length != 2 || fields[0].IsMissing || fields[1].IsMissing)
        {
            throw new FormatException($"expected header '{Magic}\\t{CurrentVersion}'.");
        }
        if (fields[0].Text != Magic)
        {
            throw new FormatException($"not a {Magic} file (first field was '{fields[0].Text}').");
        }
        if (fields[1].Text != CurrentVersion)
        {
            throw new FormatException($"unknown {Magic} version '{fields[1].Text}' (this reader knows version {CurrentVersion}).");
        }
    }

    private static LayoutEntry ParseDataLine(FieldValue[] fields)
    {
        if (fields.Length == 0 || fields[0].IsMissing)
        {
            throw new FormatException("empty row kind.");
        }
        string kind = fields[0].Text;
        return kind switch
        {
            "zoom" => LayoutEntry.ForZoom(Text(fields, 1, kind), Text(fields, 2, kind)),
            "freeze" => LayoutEntry.ForFreeze(Text(fields, 1, kind), Int(fields, 2, kind), Int(fields, 3, kind)),
            "headheight" => LayoutEntry.ForHeadHeight(Text(fields, 1, kind), Text(fields, 2, kind)),
            "width" => LayoutEntry.ForWidth(Text(fields, 1, kind), Text(fields, 2, kind), Text(fields, 3, kind)),
            "headfill" => LayoutEntry.ForColumnColor(LayoutEntryKind.HeadFill, Text(fields, 1, kind), Text(fields, 2, kind), Color(fields, 3, kind)),
            "headfont" => LayoutEntry.ForColumnColor(LayoutEntryKind.HeadFont, Text(fields, 1, kind), Text(fields, 2, kind), Color(fields, 3, kind)),
            "colfill" => LayoutEntry.ForColumnColor(LayoutEntryKind.ColFill, Text(fields, 1, kind), Text(fields, 2, kind), Color(fields, 3, kind)),
            "colfont" => LayoutEntry.ForColumnColor(LayoutEntryKind.ColFont, Text(fields, 1, kind), Text(fields, 2, kind), Color(fields, 3, kind)),
            "rowfill" => LayoutEntry.ForRowColor(LayoutEntryKind.RowFill, Text(fields, 1, kind), Text(fields, 2, kind), Color(fields, 3, kind)),
            "rowfont" => LayoutEntry.ForRowColor(LayoutEntryKind.RowFont, Text(fields, 1, kind), Text(fields, 2, kind), Color(fields, 3, kind)),
            "height" => LayoutEntry.ForHeight(Text(fields, 1, kind), Text(fields, 2, kind), Text(fields, 3, kind)),
            "cellfill" => LayoutEntry.ForCellColor(LayoutEntryKind.CellFill, Text(fields, 1, kind), Text(fields, 2, kind), Text(fields, 3, kind), Color(fields, 4, kind)),
            "cellfont" => LayoutEntry.ForCellColor(LayoutEntryKind.CellFont, Text(fields, 1, kind), Text(fields, 2, kind), Text(fields, 3, kind), Color(fields, 4, kind)),
            "headstyle" => LayoutEntry.ForColumnStyle(LayoutEntryKind.HeadStyle, Text(fields, 1, kind), Text(fields, 2, kind), Attribute(fields, 3, kind), StyleValue(fields, 3, 4, kind)),
            "colstyle" => LayoutEntry.ForColumnStyle(LayoutEntryKind.ColStyle, Text(fields, 1, kind), Text(fields, 2, kind), Attribute(fields, 3, kind), StyleValue(fields, 3, 4, kind)),
            "rowstyle" => LayoutEntry.ForRowStyle(Text(fields, 1, kind), Text(fields, 2, kind), Attribute(fields, 3, kind), StyleValue(fields, 3, 4, kind)),
            "cellstyle" => LayoutEntry.ForCellStyle(Text(fields, 1, kind), Text(fields, 2, kind), Text(fields, 3, kind), Attribute(fields, 4, kind), StyleValue(fields, 4, 5, kind)),
            _ => throw new FormatException($"unknown layout row kind '{kind}'."),
        };
    }

    private static string Text(FieldValue[] fields, int index, string kind)
    {
        if (index >= fields.Length || fields[index].IsMissing)
        {
            throw new FormatException($"'{kind}' row is missing field {index + 1}.");
        }
        return fields[index].Text;
    }

    private static int Int(FieldValue[] fields, int index, string kind)
    {
        string text = Text(fields, index, kind);
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < 0)
        {
            throw new FormatException($"'{kind}' row's field {index + 1} ('{text}') is not a non-negative integer.");
        }
        return value;
    }

    private static string Color(FieldValue[] fields, int index, string kind)
    {
        string text = Text(fields, index, kind);
        if (!LayoutColor.IsValid(text))
        {
            throw new FormatException($"'{kind}' row's color '{text}' is not '#RRGGBB' or 'none' (layout-format.md A5).");
        }
        return text;
    }

    private static string Attribute(FieldValue[] fields, int index, string kind)
    {
        string text = Text(fields, index, kind);
        if (!LayoutStyleAttribute.IsKnownName(text))
        {
            throw new FormatException($"'{kind}' row's attribute '{text}' is not one of the ten task036 A3 style attributes.");
        }
        return text;
    }

    /// <summary>task036 C5: the attribute name (already validated by <see cref="Attribute"/>, read
    /// from <paramref name="attributeIndex"/>) decides how strictly the value at <paramref
    /// name="valueIndex"/> is checked (<see cref="LayoutStyleAttribute.IsValidValue"/>).</summary>
    private static string StyleValue(FieldValue[] fields, int attributeIndex, int valueIndex, string kind)
    {
        string attribute = fields[attributeIndex].Text;
        string value = Text(fields, valueIndex, kind);
        if (!LayoutStyleAttribute.IsValidValue(attribute, value))
        {
            throw new FormatException($"'{kind}' row's '{attribute}' value '{value}' is not valid (layout-format.md A3).");
        }
        return value;
    }

    /// <summary>layout-format.md A6: exactly one canonical serialization, so that generation-
    /// versus-reconciliation runs producing the same logical entries always emit the same bytes
    /// (C6's "無編集で読み戻し→バイト同一" and the C7-row-reorder invariance test both depend on
    /// this). <paramref name="sheetOrder"/> is the source <c>.c7</c>'s own section order (A6:
    /// "シートは .c7 の節の順") -- entries for a sheet not present there sort last, stably, by name
    /// (defensive; every caller is expected to only ever pass entries for sheets that exist).</summary>
    /// <summary>task036 A1: <paramref name="bookFont"/>/<paramref name="bookSize"/> default to
    /// <see langword="null"/> (nothing written) so every pre-036 caller keeps producing exactly the
    /// bytes it always did.</summary>
    public static byte[] WriteBytes(IReadOnlyList<string> sheetOrder, IReadOnlyList<LayoutEntry> entries, string? bookFont = null, string? bookSize = null)
    {
        var sheetIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < sheetOrder.Count; i++)
        {
            sheetIndex[sheetOrder[i]] = i;
        }

        List<LayoutEntry> ordered = entries
            .OrderBy(e => sheetIndex.TryGetValue(e.Sheet, out int idx) ? idx : int.MaxValue)
            .ThenBy(e => e.Sheet, StringComparer.Ordinal)
            .ThenBy(e => (int)e.Kind)
            .ThenBy(e => e.Column ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(e => e.RowKey ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(e => LayoutStyleAttribute.AttributeOrder(e.Attribute))
            .ToList();

        var sb = new StringBuilder();
        sb.Append(RowEscaping.EncodeRow(new[] { FieldValue.Of(Magic), FieldValue.Of(CurrentVersion) })).Append('\n');

        // A1: no sheet, so these come right after the header, before any sheet's own lines --
        // bookfont then booksize, always in that order.
        if (bookFont is not null)
        {
            sb.Append(RowEscaping.EncodeRow(new[] { FieldValue.Of("bookfont"), FieldValue.Of(bookFont) })).Append('\n');
        }
        if (bookSize is not null)
        {
            sb.Append(RowEscaping.EncodeRow(new[] { FieldValue.Of("booksize"), FieldValue.Of(bookSize) })).Append('\n');
        }

        foreach (LayoutEntry e in ordered)
        {
            sb.Append(RowEscaping.EncodeRow(EncodeFields(e))).Append('\n');
        }

        return Utf8NoBom.GetBytes(sb.ToString());
    }

    private static FieldValue[] EncodeFields(LayoutEntry e) => e.Kind switch
    {
        LayoutEntryKind.Zoom => Fields("zoom", e.Sheet, e.Value!),
        LayoutEntryKind.Freeze => Fields("freeze", e.Sheet, e.FreezeRows!.Value.ToString(CultureInfo.InvariantCulture), e.FreezeCols!.Value.ToString(CultureInfo.InvariantCulture)),
        LayoutEntryKind.HeadHeight => Fields("headheight", e.Sheet, e.Value!),
        LayoutEntryKind.Width => Fields("width", e.Sheet, e.Column!, e.Value!),
        LayoutEntryKind.HeadFill => Fields("headfill", e.Sheet, e.Column!, e.Value!),
        LayoutEntryKind.HeadFont => Fields("headfont", e.Sheet, e.Column!, e.Value!),
        LayoutEntryKind.ColFill => Fields("colfill", e.Sheet, e.Column!, e.Value!),
        LayoutEntryKind.ColFont => Fields("colfont", e.Sheet, e.Column!, e.Value!),
        LayoutEntryKind.RowFill => Fields("rowfill", e.Sheet, e.RowKey!, e.Value!),
        LayoutEntryKind.RowFont => Fields("rowfont", e.Sheet, e.RowKey!, e.Value!),
        LayoutEntryKind.Height => Fields("height", e.Sheet, e.RowKey!, e.Value!),
        LayoutEntryKind.CellFill => Fields("cellfill", e.Sheet, e.RowKey!, e.Column!, e.Value!),
        LayoutEntryKind.CellFont => Fields("cellfont", e.Sheet, e.RowKey!, e.Column!, e.Value!),
        LayoutEntryKind.HeadStyle => Fields("headstyle", e.Sheet, e.Column!, e.Attribute!, e.Value!),
        LayoutEntryKind.ColStyle => Fields("colstyle", e.Sheet, e.Column!, e.Attribute!, e.Value!),
        LayoutEntryKind.RowStyle => Fields("rowstyle", e.Sheet, e.RowKey!, e.Attribute!, e.Value!),
        LayoutEntryKind.CellStyle => Fields("cellstyle", e.Sheet, e.RowKey!, e.Column!, e.Attribute!, e.Value!),
        _ => throw new InvalidOperationException($"Unknown layout entry kind {e.Kind}."),
    };

    private static FieldValue[] Fields(params string[] values) => values.Select(FieldValue.Of).ToArray();
}

/// <summary>layout-format.md A5: a layout color is either <c>#RRGGBB</c> (upper-case hex) or the
/// literal <c>none</c> (an explicit "no fill" override, needed since a lower-priority col/row
/// fill must be overridable back to "nothing painted here" at the cell level).</summary>
internal static class LayoutColor
{
    public const string None = "none";

    public static bool IsValid(string text) => text == None || IsRrggbb(text);

    private static bool IsRrggbb(string text)
    {
        if (text.Length != 7 || text[0] != '#')
        {
            return false;
        }
        for (int i = 1; i < 7; i++)
        {
            char c = text[i];
            bool isUpperHex = c is (>= '0' and <= '9') or (>= 'A' and <= 'F');
            if (!isUpperHex)
            {
                return false;
            }
        }
        return true;
    }

    public static string FromRgb(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";
}
