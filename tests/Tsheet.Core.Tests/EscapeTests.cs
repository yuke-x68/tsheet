using static Tsheet.Core.Tests.Fixtures;

namespace Tsheet.Core.Tests;

/// <summary>
/// C7 section 4.1: exactly seven escapes (\t \n \r \\ \N \uXXXX \-), and canonical output never
/// emits one that isn't needed.
/// </summary>
public class EscapeTests
{
    [Fact]
    public void AllSevenEscapes_DecodeToTheirLiteralMeaning()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(Escapes);
        Assert.True(result.Ok, string.Join("; ", result.Errors));

        TsheetSheet sheet = Assert.Single(result.Sheets);
        List<string> values = sheet.Rows.Select(r => r.GetString("v")).ToList();

        string bellValue = "bell" + (char)7 + "end";

        Assert.Contains("---", values);                    // \- at the start of the first field
        Assert.Contains("a\tb", values);                    // \t
        Assert.Contains("line1\nline2", values);            // \n
        Assert.Contains("cr\rhere", values);                // \r
        Assert.Contains("back\\slash", values);             // \\
        Assert.Contains(bellValue, values);                 // \uXXXX
        Assert.Contains("plain", values);                   // no escaping needed
    }

    [Fact]
    public void PlainValue_RoundTripsWithNoEscapesAtAllInTheFile()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(Escapes);
        string written = result.Write();

        // The "plain" row must appear on its own line with zero backslashes: canonical output
        // never escapes a character that doesn't need it (C7 section 4.1).
        Assert.Contains("\nplain\n", written);
    }

    [Fact]
    public void MissingMarker_IsNotConfusedWithLiteralBackslashN()
    {
        // A literal two-character text value "\N" (backslash then N) must round-trip as text,
        // not be swallowed as "missing" -- the encoder always escapes the backslash first, so
        // the raw field becomes "\\N" (three chars), never the bare two-char missing marker.
        string fixture = F(
            "---",
            "c7: \"1.0\"",
            "sheet: literal_backslash_n",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  v: { type: str }",
            "---",
            "id\tv",
            "r1\t\\\\N");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);
        Assert.True(result.Ok, string.Join("; ", result.Errors));

        TsheetRow row = Assert.Single(Assert.Single(result.Sheets).Rows);
        Assert.False(row.IsMissing("v"));
        Assert.Equal("\\N", row.GetString("v"));

        Assert.Equal(fixture, result.Write());
    }

    [Fact]
    public void BareBackslashN_MidField_IsRejectedAsAnEscapeError()
    {
        // \N only ever means "missing" for a whole field (C7 section 3.1). It is not a general
        // "literal N" escape usable inside other text.
        string fixture = F(
            "---",
            "c7: \"1.0\"",
            "sheet: bad_escape",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  v: { type: str }",
            "---",
            "id\tv",
            "r1\tfoo\\Nbar");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Escape);
    }
}
