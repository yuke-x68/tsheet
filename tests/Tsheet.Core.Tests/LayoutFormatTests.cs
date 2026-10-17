using System.Text;
using Tsheet.Core;

namespace Tsheet.Core.Tests;

/// <summary>task035 (docs/design.md D35): the xlsx-agnostic half of the layout-file format --
/// canonical serialization (A6), C7 §4.1 escaping reuse, corrupt-line tolerance (C11), and the
/// B1-B3 color decomposition -- tested directly against <c>LayoutFile</c>/<c>LayoutColorGrid</c>,
/// with no xlsx involved at all (that half lives in Tsheet.Xlsx.Tests/LayoutTests.cs).</summary>
public class LayoutFormatTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public void WriteBytes_ThenParse_RoundTripsEveryFieldOfEveryKind()
    {
        var entries = new List<LayoutEntry>
        {
            LayoutEntry.ForZoom("敵", "85"),
            LayoutEntry.ForFreeze("敵", 1, 2),
            LayoutEntry.ForHeadHeight("敵", "18.5"),
            LayoutEntry.ForWidth("敵", "名前", "12.3"),
            LayoutEntry.ForColumnColor(LayoutEntryKind.HeadFill, "敵", "名前", "#FF0000"),
            LayoutEntry.ForColumnColor(LayoutEntryKind.HeadFont, "敵", "名前", "#FFFFFF"),
            LayoutEntry.ForColumnColor(LayoutEntryKind.ColFill, "敵", "攻撃力", "#00FF00"),
            LayoutEntry.ForColumnColor(LayoutEntryKind.ColFont, "敵", "攻撃力", "none"),
            LayoutEntry.ForRowColor(LayoutEntryKind.RowFill, "敵", "id=goblin", "#0000FF"),
            LayoutEntry.ForRowColor(LayoutEntryKind.RowFont, "敵", "id=goblin", "#123ABC"),
            LayoutEntry.ForHeight("敵", "id=goblin", "20"),
            LayoutEntry.ForCellColor(LayoutEntryKind.CellFill, "敵", "id=goblin", "攻撃力", "none"),
            LayoutEntry.ForCellColor(LayoutEntryKind.CellFont, "敵", "id=goblin,region=jp", "攻撃力", "#ABCDEF"),
        };

        byte[] bytes = LayoutFile.WriteBytes(new[] { "敵" }, entries);
        string text = Utf8NoBom.GetString(bytes);
        Assert.StartsWith("tsheet-layout\t1\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', text);

        LayoutParseResult parsed = LayoutFile.Parse(bytes);
        Assert.Empty(parsed.Errors);
        Assert.Equal(entries.Count, parsed.Entries.Count);

        foreach (LayoutEntry original in entries)
        {
            LayoutEntry found = parsed.Entries.Single(e =>
                e.Kind == original.Kind && e.Sheet == original.Sheet && e.Column == original.Column && e.RowKey == original.RowKey);
            Assert.Equal(original.Value, found.Value);
            Assert.Equal(original.FreezeRows, found.FreezeRows);
            Assert.Equal(original.FreezeCols, found.FreezeCols);
        }
    }

    [Fact]
    public void WriteBytes_IsCanonical_RegardlessOfInputOrder()
    {
        var forward = new List<LayoutEntry>
        {
            LayoutEntry.ForWidth("a", "col1", "10"),
            LayoutEntry.ForWidth("a", "col2", "20"),
            LayoutEntry.ForZoom("b", "90"),
        };
        var shuffled = new List<LayoutEntry>
        {
            LayoutEntry.ForZoom("b", "90"),
            LayoutEntry.ForWidth("a", "col2", "20"),
            LayoutEntry.ForWidth("a", "col1", "10"),
        };

        byte[] a = LayoutFile.WriteBytes(new[] { "a", "b" }, forward);
        byte[] b = LayoutFile.WriteBytes(new[] { "a", "b" }, shuffled);
        Assert.Equal(a, b);
    }

    [Fact]
    public void WriteBytes_SheetOrder_FollowsC7SectionOrderNotEntryOrder()
    {
        // task035 A6: reordering sheets in the source .c7 must move the corresponding block of
        // layout lines, even though the LayoutEntry list itself is handed in unordered.
        var entries = new List<LayoutEntry> { LayoutEntry.ForZoom("second", "50"), LayoutEntry.ForZoom("first", "70") };

        byte[] firstThenSecond = LayoutFile.WriteBytes(new[] { "first", "second" }, entries);
        byte[] secondThenFirst = LayoutFile.WriteBytes(new[] { "second", "first" }, entries);

        Assert.NotEqual(firstThenSecond, secondThenFirst);
        string a = Utf8NoBom.GetString(firstThenSecond);
        Assert.True(a.IndexOf("first", StringComparison.Ordinal) < a.IndexOf("second", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_UnknownRowKind_IsSkippedAndReported_RestParses()
    {
        string text = "tsheet-layout\t1\nbogus\tfoo\tbar\nzoom\t敵\t85\n";
        LayoutParseResult result = LayoutFile.Parse(Utf8NoBom.GetBytes(text));

        Assert.Single(result.Errors);
        Assert.Equal(2, result.Errors[0].Line);
        Assert.Single(result.Entries);
        Assert.Equal(LayoutEntryKind.Zoom, result.Entries[0].Kind);
        Assert.Equal(3, result.Entries[0].Line);
    }

    [Fact]
    public void Parse_MissingFile_LooksLikeAnEmptyOne()
    {
        LayoutParseResult result = LayoutFile.Parse(Array.Empty<byte>());
        Assert.Empty(result.Entries);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Parse_UnknownVersion_ReportsTheHeaderLine_ButStillParsesTheRest()
    {
        // C11: an unknown version is just one more unreadable line -- reported by its own line
        // number, never fatal to the rest of the file (there is only one format version to parse
        // with regardless, so "the rest" always means "this same reader's own rules").
        string text = "tsheet-layout\t99\nzoom\t敵\t85\n";
        LayoutParseResult result = LayoutFile.Parse(Utf8NoBom.GetBytes(text));
        Assert.Single(result.Errors);
        Assert.Equal(1, result.Errors[0].Line);
        Assert.Single(result.Entries);
        Assert.Equal(LayoutEntryKind.Zoom, result.Entries[0].Kind);
    }

    [Fact]
    public void Parse_InvalidColor_IsSkippedAndReported()
    {
        string text = "tsheet-layout\t1\ncolfill\t敵\t攻撃力\tred\n";
        LayoutParseResult result = LayoutFile.Parse(Utf8NoBom.GetBytes(text));
        Assert.Single(result.Errors);
        Assert.Empty(result.Entries);
    }

    [Theory]
    [InlineData("#FF0000", true)]
    [InlineData("none", true)]
    [InlineData("#ff0000", false)]
    [InlineData("#FF00", false)]
    [InlineData("red", false)]
    public void LayoutColor_IsValid(string text, bool expected) => Assert.Equal(expected, LayoutColor.IsValid(text));

    [Fact]
    public void LayoutNumber_Format_RoundsAndTrimsTrailingZeros()
    {
        Assert.Equal("12.3", LayoutNumber.Format(12.3));
        Assert.Equal("12.3", LayoutNumber.Format(12.30));
        Assert.Equal("12", LayoutNumber.Format(12.00));
        Assert.Equal("12.35", LayoutNumber.Format(12.345));
    }

    // ---- B1-B3: the color grid's 3-layer decomposition (docs/design.md D35 B) --------------

    [Fact]
    public void ColorGrid_Decompose_ThenRecompose_AlwaysReturnsToTheOriginalGrid()
    {
        var rowKeys = new[] { "r1", "r2", "r3", "r4" };
        var columns = new[] { "c1", "c2", "c3" };

        // A deliberately messy grid: c1 is uniformly red (column color); among the rest, r2's
        // remaining cells are uniformly blue (row color); r4/c2 is an explicit "none" override
        // sitting on top of what would otherwise be a row color; r1/c3 is a lone cell override.
        string ColorAt(string r, string c) => (r, c) switch
        {
            ("r1", "c1") => "#FF0000",
            ("r2", "c1") => "#FF0000",
            ("r3", "c1") => "#FF0000",
            ("r4", "c1") => "#FF0000",
            ("r2", "c2") => "#0000FF",
            ("r2", "c3") => "#0000FF",
            ("r4", "c2") => LayoutColor.None,
            ("r4", "c3") => "#0000FF",
            ("r1", "c3") => "#ABCDEF",
            _ => LayoutColor.None,
        };

        var (colColors, rowColors, cellOverrides) = LayoutColorGrid.Decompose(rowKeys, columns, ColorAt);

        Assert.Equal("#FF0000", colColors["c1"]);
        Assert.Equal("#0000FF", rowColors["r2"]);

        var overrideMap = cellOverrides.ToDictionary(o => (o.RowKey, o.Column), o => o.Color);
        foreach (string r in rowKeys)
        {
            foreach (string c in columns)
            {
                string expected = ColorAt(r, c);
                string recomposed = LayoutColorGrid.Recompose(colColors, rowColors, overrideMap, r, c);
                Assert.Equal(expected, recomposed);
            }
        }
    }

    [Fact]
    public void ColorGrid_Decompose_FullyRandomGrid_StillRoundTrips()
    {
        var random = new Random(20260923);
        string[] colors = { "#111111", "#222222", "#333333", LayoutColor.None };
        var rowKeys = Enumerable.Range(0, 12).Select(i => $"r{i}").ToArray();
        var columns = Enumerable.Range(0, 6).Select(i => $"c{i}").ToArray();
        var grid = new Dictionary<(string, string), string>();
        foreach (string r in rowKeys)
        {
            foreach (string c in columns)
            {
                grid[(r, c)] = colors[random.Next(colors.Length)];
            }
        }

        var (colColors, rowColors, cellOverrides) = LayoutColorGrid.Decompose(rowKeys, columns, (r, c) => grid[(r, c)]);
        var overrideMap = cellOverrides.ToDictionary(o => (o.RowKey, o.Column), o => o.Color);

        foreach (string r in rowKeys)
        {
            foreach (string c in columns)
            {
                Assert.Equal(grid[(r, c)], LayoutColorGrid.Recompose(colColors, rowColors, overrideMap, r, c));
            }
        }
    }

    /// <summary>task036 D36 B2: the same decomposition, generalized to a non-color attribute (here,
    /// bold's "0"/"1" text) with its own default ("0", not <see cref="LayoutColor.None"/>) -- proves
    /// the generalization did not quietly assume colors anywhere.</summary>
    [Fact]
    public void ColorGrid_Decompose_ThenRecompose_WorksForNonColorAttributeValues_TooAlwaysReturnsToOriginal()
    {
        var rowKeys = new[] { "r1", "r2", "r3" };
        var columns = new[] { "bold_col", "mixed_col", "plain_col" };

        // bold_col is uniformly "1" (a colstyle); among the rest, r2 is uniformly "1" too (a
        // rowstyle); r3/mixed_col is a lone "1" cell override on top of an otherwise "0" default.
        string ValueAt(string r, string c) => (r, c) switch
        {
            ("r1", "bold_col") => "1",
            ("r2", "bold_col") => "1",
            ("r3", "bold_col") => "1",
            ("r2", "mixed_col") => "1",
            ("r2", "plain_col") => "1",
            ("r3", "mixed_col") => "1",
            _ => "0",
        };

        var (colValues, rowValues, cellOverrides) = LayoutColorGrid.Decompose(rowKeys, columns, ValueAt, defaultValue: "0");

        Assert.Equal("1", colValues["bold_col"]);
        Assert.Equal("1", rowValues["r2"]);

        var overrideMap = cellOverrides.ToDictionary(o => (o.RowKey, o.Column), o => o.Color);
        foreach (string r in rowKeys)
        {
            foreach (string c in columns)
            {
                Assert.Equal(ValueAt(r, c), LayoutColorGrid.Recompose(colValues, rowValues, overrideMap, r, c, defaultValue: "0"));
            }
        }
    }

    // ---- task036 (docs/design.md D36): bookfont/booksize and the ten style attributes ----------

    [Fact]
    public void WriteBytes_ThenParse_RoundTripsBookFontAndBookSizeAndEveryStyleKind()
    {
        var entries = new List<LayoutEntry>
        {
            LayoutEntry.ForColumnStyle(LayoutEntryKind.HeadStyle, "敵", "名前", LayoutStyleAttribute.Bold, "0"),
            LayoutEntry.ForColumnStyle(LayoutEntryKind.ColStyle, "敵", "攻撃力", LayoutStyleAttribute.Italic, "1"),
            LayoutEntry.ForRowStyle("敵", "id=goblin", LayoutStyleAttribute.Underline, "double"),
            LayoutEntry.ForCellStyle("敵", "id=goblin", "攻撃力", LayoutStyleAttribute.BorderLeft, "thin #FF0000"),
        };

        byte[] bytes = LayoutFile.WriteBytes(new[] { "敵" }, entries, bookFont: "游ゴシック", bookSize: "10.5");
        string text = Utf8NoBom.GetString(bytes);
        Assert.Contains("bookfont\t游ゴシック\n", text, StringComparison.Ordinal);
        Assert.Contains("booksize\t10.5\n", text, StringComparison.Ordinal);

        LayoutParseResult parsed = LayoutFile.Parse(bytes);
        Assert.Empty(parsed.Errors);
        Assert.Equal("游ゴシック", parsed.BookFont);
        Assert.Equal("10.5", parsed.BookSize);
        Assert.Equal(entries.Count, parsed.Entries.Count);

        foreach (LayoutEntry original in entries)
        {
            LayoutEntry found = parsed.Entries.Single(e =>
                e.Kind == original.Kind && e.Sheet == original.Sheet && e.Column == original.Column &&
                e.RowKey == original.RowKey && e.Attribute == original.Attribute);
            Assert.Equal(original.Value, found.Value);
        }
    }

    [Fact]
    public void WriteBytes_BookFontAndBookSize_ComeRightAfterTheHeader_BeforeAnySheetLine()
    {
        byte[] bytes = LayoutFile.WriteBytes(new[] { "敵" }, new[] { LayoutEntry.ForZoom("敵", "85") }, bookFont: "Meiryo UI", bookSize: "9");
        Assert.Equal("tsheet-layout\t1\nbookfont\tMeiryo UI\nbooksize\t9\nzoom\t敵\t85\n", Utf8NoBom.GetString(bytes));
    }

    [Fact]
    public void WriteBytes_OmittingBookFontAndBookSize_WritesNeitherLine_SameBytesAsBeforeTask036()
    {
        byte[] bytes = LayoutFile.WriteBytes(new[] { "敵" }, new[] { LayoutEntry.ForZoom("敵", "85") });
        Assert.Equal("tsheet-layout\t1\nzoom\t敵\t85\n", Utf8NoBom.GetString(bytes));
    }

    [Fact]
    public void WriteBytes_StyleRows_ComeAfterExistingKinds_AndAreOrderedByA3AttributeOrder()
    {
        // Deliberately handed in reverse of both the A4 kind order and the A3 attribute order.
        var entries = new List<LayoutEntry>
        {
            LayoutEntry.ForCellStyle("s", "id=1", "c", LayoutStyleAttribute.BorderBottom, "thin"),
            LayoutEntry.ForRowStyle("s", "id=1", LayoutStyleAttribute.Bold, "1"),
            LayoutEntry.ForColumnStyle(LayoutEntryKind.ColStyle, "s", "c", LayoutStyleAttribute.FontName, "Calibri"),
            LayoutEntry.ForColumnStyle(LayoutEntryKind.HeadStyle, "s", "c", LayoutStyleAttribute.Bold, "0"),
            LayoutEntry.ForColumnStyle(LayoutEntryKind.ColStyle, "s", "c", LayoutStyleAttribute.Bold, "1"),
            LayoutEntry.ForZoom("s", "90"),
        };

        string text = Utf8NoBom.GetString(LayoutFile.WriteBytes(new[] { "s" }, entries));
        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // A4: existing kinds (zoom) first, then headstyle -> colstyle -> rowstyle -> cellstyle.
        Assert.Equal("zoom\ts\t90", lines[1]);
        Assert.StartsWith("headstyle\t", lines[2], StringComparison.Ordinal);
        // Within colstyle for the same column, A3's attribute order: bold before fontname.
        int boldLine = Array.FindIndex(lines, l => l.Contains("colstyle\ts\tc\tbold", StringComparison.Ordinal));
        int fontNameLine = Array.FindIndex(lines, l => l.Contains("colstyle\ts\tc\tfontname", StringComparison.Ordinal));
        Assert.True(boldLine >= 0 && fontNameLine >= 0 && boldLine < fontNameLine);
        Assert.Contains(lines, l => l.StartsWith("rowstyle\t", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("cellstyle\t", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(LayoutStyleAttribute.Bold, "0", true)]
    [InlineData(LayoutStyleAttribute.Bold, "1", true)]
    [InlineData(LayoutStyleAttribute.Bold, "2", false)]
    [InlineData(LayoutStyleAttribute.Bold, "true", false)]
    [InlineData(LayoutStyleAttribute.Underline, "none", true)]
    [InlineData(LayoutStyleAttribute.Underline, "doubleaccounting", true)]
    [InlineData(LayoutStyleAttribute.Underline, "wavy", false)]
    [InlineData(LayoutStyleAttribute.Size, "10.5", true)]
    [InlineData(LayoutStyleAttribute.Size, "not-a-number", true)] // laxity matches width/height/zoom (C11 tolerates this at apply time, not parse time)
    [InlineData(LayoutStyleAttribute.FontName, "", true)]
    [InlineData(LayoutStyleAttribute.BorderLeft, "none", true)]
    [InlineData(LayoutStyleAttribute.BorderLeft, "thin", true)]
    [InlineData(LayoutStyleAttribute.BorderLeft, "thin #FF0000", true)]
    [InlineData(LayoutStyleAttribute.BorderLeft, "thin #ff0000", false)] // lower-case hex not allowed (A5, same as LayoutColor)
    [InlineData(LayoutStyleAttribute.BorderLeft, "thin none", false)] // "none" is not a valid color half
    [InlineData(LayoutStyleAttribute.BorderLeft, "wavy", false)]
    public void LayoutStyleAttribute_IsValidValue(string attribute, string value, bool expected) =>
        Assert.Equal(expected, LayoutStyleAttribute.IsValidValue(attribute, value));

    [Fact]
    public void Parse_InvalidStyleAttributeOrValue_IsSkippedAndReported_RestParses()
    {
        string text = "tsheet-layout\t1\ncolstyle\t敵\t攻撃力\tunknownattr\tx\ncolstyle\t敵\t攻撃力\tbold\t7\nzoom\t敵\t85\n";
        LayoutParseResult result = LayoutFile.Parse(Utf8NoBom.GetBytes(text));

        Assert.Equal(2, result.Errors.Count);
        Assert.Single(result.Entries);
        Assert.Equal(LayoutEntryKind.Zoom, result.Entries[0].Kind);
    }
}
