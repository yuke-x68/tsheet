using System.Text;
using System.Xml.Linq;
using ClosedXML.Excel;
using Tsheet.Core;
using static Tsheet.Xlsx.Tests.Fixtures;
using static Tsheet.Xlsx.Tests.XlsxXmlInspector;

namespace Tsheet.Xlsx.Tests;

/// <summary>
/// task005b2 completion criteria: xlsx read-back (C7 §10's "xlsx → 編集 → テキスト" half) and the
/// C7 §5.4 evaluator cross-check. See handoff/005b2-to-design.md for the full list this file is
/// pinned against; each test below names the bullet it covers.
/// </summary>
public sealed class XlsxRoundTripTests
{
    private static byte[] OriginalTextBytes => Encoding.UTF8.GetBytes(EnemyForXlsxRoundTrip);

    private static (TsheetReadResult Original, byte[] XlsxBytes) GenerateFixture()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemyForXlsxRoundTrip);
        Assert.True(original.Ok, string.Join("; ", original.Errors.Select(e => e.Message)));
        byte[] xlsxBytes = XlsxGenerator.Generate(original);
        return (original, xlsxBytes);
    }

    /// <summary>★★ No-edit round trip is byte-for-byte identical to the original text, including
    /// a grid section (C7 §7.2's "読まないが1バイトも動かさず保つ", exercised here via 計算メモ) --
    /// the header line of the sheet round trip's own completion criteria.</summary>
    [Fact]
    public void NoEditRoundTrip_IsByteIdentical_IncludingGridSection()
    {
        (TsheetReadResult original, byte[] xlsxBytes) = GenerateFixture();

        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, xlsxBytes);

        Assert.True(roundTripped.Ok, string.Join("; ", roundTripped.Errors.Select(e => e.ToString())));
        byte[] actualBytes = roundTripped.WriteBytes();
        Assert.Equal(OriginalTextBytes, actualBytes);
    }

    /// <summary>★★ An edit made by opening the xlsx in ClosedXML (standing in for Excel) and
    /// changing one data cell's value changes only that row's text; every other line, including
    /// the grid section and the exception section, stays byte-identical to the original.</summary>
    [Fact]
    public void EditedRoundTrip_OnlyTheEditedRowChanges()
    {
        (TsheetReadResult original, byte[] xlsxBytes) = GenerateFixture();

        byte[] editedBytes;
        using (var workbook = new XLWorkbook(new MemoryStream(xlsxBytes)))
        {
            IXLWorksheet ws = workbook.Worksheet("敵");
            Assert.Equal("goblin", ws.Cell("A2").GetString());
            Assert.Equal(100.0, ws.Cell("B2").Value.GetNumber());
            ws.Cell("B2").SetValue(150); // goblin's 攻撃力: 100 -> 150

            // Measured 2026-09-09: ClosedXML does not recalculate a dependent formula cell just
            // because a precedent cell's value changed, even with EvaluateFormulasBeforeSaving --
            // that flag only covers formulas ClosedXML itself considers dirty on save. A real
            // Excel edit recalculates the whole workbook, so this simulation must force that too.
            workbook.RecalculateAllFormulas();

            using var ms = new MemoryStream();
            workbook.SaveAs(ms, new ClosedXML.Excel.SaveOptions { EvaluateFormulasBeforeSaving = true });
            editedBytes = ms.ToArray();
        }

        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, editedBytes);
        Assert.True(roundTripped.Ok, string.Join("; ", roundTripped.Errors.Select(e => e.ToString())));

        // ★★ A real byte comparison, not a line-by-line string comparison that happens to pass:
        // slice the original and actual byte streams around the one line that should have
        // changed, and assert the bytes on either side of it are identical, plus that the
        // changed line itself is exactly what the edit should have produced.
        byte[] actualBytes = roundTripped.WriteBytes();

        string[] originalLines = EnemyForXlsxRoundTrip.Split('\n');
        int goblinLineIndex = Array.FindIndex(originalLines, l => l.StartsWith("goblin\t", StringComparison.Ordinal));
        Assert.True(goblinLineIndex >= 0);
        const string expectedGoblinLine = "goblin\t150\t1.50\tnormal\t2024-01-15\t\t\t";

        byte[] expectedPrefix = Encoding.UTF8.GetBytes(string.Join('\n', originalLines[..goblinLineIndex]) + "\n");
        byte[] expectedSuffix = Encoding.UTF8.GetBytes("\n" + string.Join('\n', originalLines[(goblinLineIndex + 1)..]));
        byte[] expectedGoblinLineBytes = Encoding.UTF8.GetBytes(expectedGoblinLine);

        Assert.Equal(expectedPrefix, actualBytes[..expectedPrefix.Length]);
        Assert.Equal(expectedGoblinLineBytes, actualBytes[expectedPrefix.Length..(expectedPrefix.Length + expectedGoblinLineBytes.Length)]);
        Assert.Equal(expectedSuffix, actualBytes[(expectedPrefix.Length + expectedGoblinLineBytes.Length)..]);
    }

    /// <summary>★ A formula column's cell in the read-back text is always an empty field -- the
    /// computed value never leaks into the text (C7 §4), for every row including the exception-
    /// overridden one.</summary>
    [Fact]
    public void FormulaColumns_HaveNoComputedValueInReadBackText()
    {
        (TsheetReadResult original, byte[] xlsxBytes) = GenerateFixture();

        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, xlsxBytes);
        Assert.True(roundTripped.Ok, string.Join("; ", roundTripped.Errors.Select(e => e.ToString())));

        Dictionary<string, string[]> rowsById = ExtractTableRowsById(roundTripped.Write(), "敵");
        foreach ((string id, string[] fields) in rowsById)
        {
            Assert.Equal(string.Empty, fields[6]); // DPS
            Assert.Equal(string.Empty, fields[7]); // 表示
        }
    }

    /// <summary>★ ClosedXML writes the allowed function TEXTJOIN with an internal `_xlfn.` prefix
    /// it does not strip back out (measured 2026-09-09; D5); the regenerated exception-section
    /// formula for boss's 表示 override must have that prefix stripped and be collapsed back to
    /// the original structured reference exactly.</summary>
    [Fact]
    public void XlfnPrefixIsStrippedFromRegeneratedExceptionFormula()
    {
        (TsheetReadResult original, byte[] xlsxBytes) = GenerateFixture();

        // Confirm the prefix is actually present in the xlsx this test reads back, so a false
        // pass (nothing to strip) can't hide as a true one.
        XDocument sheetXml = WorksheetXmlBySheetName(xlsxBytes, "敵");
        string? rawFormula = CellFormulaText(FindCell(sheetXml, "H3")); // boss's 表示, row 3
        Assert.NotNull(rawFormula);
        Assert.Contains("_xlfn.TEXTJOIN", rawFormula);

        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, xlsxBytes);
        Assert.True(roundTripped.Ok, string.Join("; ", roundTripped.Errors.Select(e => e.ToString())));

        string text = roundTripped.Write();
        Assert.DoesNotContain("_xlfn", text);
        Assert.Contains("boss\t表示\tTEXTJOIN(\"-\",TRUE,[@id],[@攻撃力],[@係数])\t\\N", text);
    }

    /// <summary>★ C7 §3.1: missing (`\N`) and an empty string are different things, and this
    /// survives a trip through the xlsx -- goblin's 備考 (written as an empty string) comes back
    /// as an empty field, boss's (written as missing) comes back as `\N`, and an ordinary
    /// non-empty value round-trips unchanged. Measured 2026-09-09: this works because ClosedXML
    /// still writes a `&lt;c&gt;` element for an explicit empty string but none at all for an
    /// untouched cell -- see XlsxPackage's doc comment for the raw-XML check this relies on.</summary>
    [Fact]
    public void MissingVsEmptyString_AreDistinguishedAfterRoundTrippingThroughXlsx()
    {
        (TsheetReadResult original, byte[] xlsxBytes) = GenerateFixture();

        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, xlsxBytes);
        Assert.True(roundTripped.Ok, string.Join("; ", roundTripped.Errors.Select(e => e.ToString())));

        Dictionary<string, string[]> rowsById = ExtractTableRowsById(roundTripped.Write(), "敵");
        Assert.Equal(string.Empty, rowsById["goblin"][5]); // 備考: written as "" (empty string)
        Assert.Equal("\\N", rowsById["boss"][5]);          // 備考: written as missing
        Assert.Equal("ordinary", rowsById["slime"][5]);    // 備考: an ordinary value
    }

    /// <summary>★ A cross-check failure (C7 §5.4) against the read-back importer itself, not just
    /// against the generator's own check (005b1's negative test covered only the latter; see
    /// handoff/005b1-from-design.md). Corrupting the cached value the xlsx carries for a formula
    /// cell must fail <see cref="XlsxReader.ReadBack"/>, with an Evaluation-kind error.</summary>
    [Fact]
    public void CorruptedCachedValue_CausesReadBackItselfToFail()
    {
        (TsheetReadResult original, byte[] xlsxBytes) = GenerateFixture();

        string sheetPath = WorksheetXmlPathBySheetName(xlsxBytes, "敵");
        byte[] corrupted = WithEntryTextReplaced(xlsxBytes, sheetPath, xml =>
        {
            XDocument doc = XDocument.Parse(xml);
            XElement valueEl = FindCell(doc, "G2").Element(Main + "v")!; // goblin's DPS, true value 2.5
            Assert.Equal("2.5", valueEl.Value);
            valueEl.Value = "999";
            return "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>"
                + doc.Root!.ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
        });

        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, corrupted);

        Assert.False(roundTripped.Ok);
        Assert.Contains(roundTripped.Errors, e => e.Kind == TsheetErrorKind.Evaluation && e.Column == "DPS");
    }

    /// <summary>Splits a table section's body rows out of rendered C7 text by id (this fixture's
    /// key), for assertions that need one row's fields without re-parsing the whole document.</summary>
    private static Dictionary<string, string[]> ExtractTableRowsById(string text, string sheetName)
    {
        string[] lines = text.Split('\n');
        var delimiterIndices = new List<int>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i] == "---")
            {
                delimiterIndices.Add(i);
            }
        }

        for (int pair = 0; pair * 2 + 1 < delimiterIndices.Count; pair++)
        {
            int openIdx = delimiterIndices[pair * 2];
            int closeIdx = delimiterIndices[pair * 2 + 1];
            string[] frontMatter = lines[(openIdx + 1)..closeIdx];
            if (!frontMatter.Contains($"sheet: {sheetName}") || !frontMatter.Contains("mode: table"))
            {
                continue;
            }

            int bodyEnd = pair * 2 + 2 < delimiterIndices.Count ? delimiterIndices[pair * 2 + 2] : lines.Length;
            var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
            for (int r = closeIdx + 2; r < bodyEnd; r++)
            {
                if (lines[r].Length == 0)
                {
                    continue;
                }
                string[] fields = lines[r].Split('\t');
                result[fields[0]] = fields;
            }
            return result;
        }

        throw new InvalidOperationException($"No 'mode: table' section for sheet '{sheetName}' found.");
    }
}
