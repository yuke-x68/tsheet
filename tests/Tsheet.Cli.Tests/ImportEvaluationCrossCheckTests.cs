using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Tsheet.Core;

namespace Tsheet.Cli.Tests;

/// <summary>task023/D25 (R17): <c>import</c>'s own C7 §5.4 cross-check -- run at import time, not
/// just at book-back time -- plus the type-inference rescue (B1/B2/B3) task023 paired it with.
/// Every fixture here is built directly with ClosedXML (<see cref="ImportFixtures"/>), same as
/// every other <c>import</c> test in this project (never through <c>Tsheet.Xlsx.XlsxGenerator</c>,
/// and never against <c>shared/</c>'s real data -- that is the owner's job).</summary>
public sealed class ImportEvaluationCrossCheckTests
{
    // ---- A1/A2: a kept formula whose own evaluation disagrees with the source's cache --------

    [Fact]
    public void Import_FormulaWhoseOwnEvaluationDisagreesWithTheCachedValue_IsReportedWithItsLocation()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        byte[] baseline = ImportFixtures.UniformFormulaColumn();

        // 注文 sheet: id(A) / 数量(B) / 単価(C) / 小計(D); row 3 is a2 (5 * 250 = 1250). Corrupt
        // *only* the source's cached value, byte for byte -- the formula and every other cell are
        // untouched, so this is a pure "the source's cache disagrees with tsheet's own evaluator"
        // case, independent of any particular type-inference cause (D25's whole point: the net
        // catches the symptom, not one specific root cause).
        byte[] corrupted = ImportXmlCorruption.WithCachedValueReplaced(baseline, "注文", "D3", "1250", "999999");
        File.WriteAllBytes(xlsxPath, corrupted);
        string outPath = dir.FilePath("out.c7");
        string reportPath = dir.FilePath("report.json");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report", reportPath);

        // A3: import never fails for this -- reporting a fact is not a failure.
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.True(File.Exists(outPath));

        // A2: sheet, row key, column, source's value, and tsheet's own value are all nameable
        // from stdout's default (aggregated) view.
        Assert.Contains("EvaluationDisagreement", stdout, StringComparison.Ordinal);
        Assert.Contains("注文", stdout, StringComparison.Ordinal);
        Assert.Contains("a2", stdout, StringComparison.Ordinal);
        Assert.Contains("小計", stdout, StringComparison.Ordinal);
        Assert.Contains("999999", stdout, StringComparison.Ordinal);
        Assert.Contains("1250", stdout, StringComparison.Ordinal);
        Assert.Contains("1 disagreement", stdout, StringComparison.Ordinal);

        string json = File.ReadAllText(reportPath);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("evaluation").GetProperty("disagreements").GetInt32());
        Assert.Contains(doc.RootElement.GetProperty("losses").EnumerateArray(), e =>
            e.GetProperty("kind").GetString() == "EvaluationDisagreement" &&
            e.GetProperty("sheet").GetString() == "注文" &&
            e.GetProperty("location").GetString() == "a2" &&
            e.GetProperty("detail").GetString()!.Contains("小計", StringComparison.Ordinal));
    }

    // ---- A5: zero disagreements is said outright, not left silent ---------------------------

    [Fact]
    public void Import_NoDisagreement_SaysZeroExplicitly()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.UniformFormulaColumn()); // uncorrupted
        string outPath = dir.FilePath("out.c7");
        string reportPath = dir.FilePath("report.json");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report", reportPath);
        Assert.Equal(0, exitCode);

        // A5: said outright even though this fixture also has "nothing was dropped" -- the
        // evaluation line must not depend on, or be replaced by, that unrelated sentence.
        Assert.Contains("0 disagreement", stdout, StringComparison.Ordinal);
        Assert.Contains("Nothing was dropped", stdout, StringComparison.Ordinal);

        string json = File.ReadAllText(reportPath);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement evaluation = doc.RootElement.GetProperty("evaluation");
        Assert.Equal(0, evaluation.GetProperty("disagreements").GetInt32());
        Assert.True(evaluation.GetProperty("formula_cells_checked").GetInt32() >= 3); // 3 rows, all kept.
        Assert.Equal(0, evaluation.GetProperty("unverified").GetInt32());
    }

    // ---- A6: a formula cell with no cached value at all is "unverified", not silently skipped -

    [Fact]
    public void Import_FormulaCellsWithNoCachedValue_AreCountedAsUnverified()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.UniformFormulaColumnWithNoCachedValues());
        string outPath = dir.FilePath("out.c7");
        string reportPath = dir.FilePath("report.json");

        (int exitCode, string stdout, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report", reportPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        Assert.Contains("3 cell(s) unverified", stdout, StringComparison.Ordinal);
        Assert.Contains("0 disagreement", stdout, StringComparison.Ordinal);

        string json = File.ReadAllText(reportPath);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement evaluation = doc.RootElement.GetProperty("evaluation");
        Assert.Equal(3, evaluation.GetProperty("unverified").GetInt32());
        Assert.Equal(0, evaluation.GetProperty("disagreements").GetInt32());
        Assert.Equal(0, evaluation.GetProperty("formula_cells_checked").GetInt32());
    }

    // ---- B1: all-whole-numbers-plus-empty-string becomes int, with missing ------------------

    [Fact]
    public void Import_ColumnOfWholeNumbersAndEmptyStrings_BecomesIntWithMissing()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.ColumnOfWholeNumbersAndEmptyStrings());
        string outPath = dir.FilePath("out.c7");

        (int exitCode, _, string stderr) = CliRunner.Run("import", xlsxPath, "-o", outPath);
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);
        TsheetColumn hp = sheet.Columns.Single(c => c.Name == "hp");
        Assert.Equal("int", hp.Type.ToSpec());

        TsheetRow goblin = sheet.Rows.Single(r => r.GetString("id") == "goblin");
        TsheetRow orc = sheet.Rows.Single(r => r.GetString("id") == "orc");
        TsheetRow dragon = sheet.Rows.Single(r => r.GetString("id") == "dragon");
        TsheetRow slime = sheet.Rows.Single(r => r.GetString("id") == "slime");

        Assert.Equal(10L, goblin.GetInt("hp"));
        Assert.Equal(20L, dragon.GetInt("hp"));
        Assert.True(orc.IsMissing("hp"));   // was an explicit empty string
        Assert.True(slime.IsMissing("hp")); // was already genuinely blank
    }

    // ---- B2: that type choice (and the empty-string -> missing substitution) is reported -----

    [Fact]
    public void Import_ThatTypeChoice_IsReported_NotSilent()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.ColumnOfWholeNumbersAndEmptyStrings());
        string outPath = dir.FilePath("out.c7");
        string reportPath = dir.FilePath("report.json");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report", reportPath);
        Assert.Equal(0, exitCode);

        // Not left to the "Inferred column types" line alone -- a discrete, locatable loss entry
        // exists too (B2: "報告に出す。黙ってやらない"), distinct from an ordinary dropped value.
        Assert.Contains("EmptyStringTreatedAsMissing", stdout, StringComparison.Ordinal);
        Assert.Contains("hp", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing was dropped", stdout, StringComparison.Ordinal);

        string json = File.ReadAllText(reportPath);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.False(doc.RootElement.GetProperty("nothing_dropped").GetBoolean());
        Assert.Contains(doc.RootElement.GetProperty("losses").EnumerateArray(), e =>
            e.GetProperty("kind").GetString() == "EmptyStringTreatedAsMissing" &&
            e.GetProperty("sheet").GetString() == "敵" &&
            // Exactly 1: only orc's explicit empty string was coerced -- slime's cell was already
            // missing before any coercion happened, so it must not be double-counted here.
            e.GetProperty("detail").GetString()!.Contains("1 empty-string cell(s)", StringComparison.Ordinal));
    }

    // ---- B3: a column with real text among numbers is never shot at int (撃ちすぎない) --------

    [Fact]
    public void Import_ColumnWithRealTextAmongNumbers_StaysStr()
    {
        using var dir = new TempDir();
        string xlsxPath = dir.FilePath("in.xlsx");
        File.WriteAllBytes(xlsxPath, ImportFixtures.ColumnWithRealTextAmongNumbers());
        string outPath = dir.FilePath("out.c7");
        string reportPath = dir.FilePath("report.json");

        (int exitCode, string stdout, _) = CliRunner.Run("import", xlsxPath, "-o", outPath, "--report", reportPath);
        Assert.Equal(0, exitCode);

        TsheetReadResult result = TsheetReadResult.Read(outPath);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Sheets);
        Assert.Equal("str", sheet.Columns.Single(c => c.Name == "hp").Type.ToSpec());

        TsheetRow orc = sheet.Rows.Single(r => r.GetString("id") == "orc");
        Assert.Equal("N/A", orc.GetString("hp"));

        // B3's own evidence: the rescue must never fire here.
        Assert.DoesNotContain("EmptyStringTreatedAsMissing", stdout, StringComparison.Ordinal);

        string json = File.ReadAllText(reportPath);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.DoesNotContain(doc.RootElement.GetProperty("losses").EnumerateArray(), e =>
            e.GetProperty("kind").GetString() == "EmptyStringTreatedAsMissing");
    }
}

/// <summary>Rewrites one xlsx cell's cached <c>&lt;v&gt;</c> text in place, byte for byte, leaving
/// its <c>&lt;f&gt;</c> and every other cell untouched -- simulates what a real Excel/LibreOffice
/// cache can disagree with tsheet's own evaluator about, independent of any specific
/// type-inference cause (task023/D25's "症状を全部捕らえる網"). Mirrors
/// <c>tests/Tsheet.Xlsx.Tests/XlsxXmlInspector.WithEntryTextReplaced</c>, duplicated here rather
/// than shared -- that type is internal to a different test assembly, and this repo's own
/// convention is to duplicate this kind of small raw-XML test helper per project rather than
/// share it (see that file's own doc comment on <c>WithFormulaTextReplaced</c>).</summary>
internal static class ImportXmlCorruption
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static byte[] WithCachedValueReplaced(byte[] xlsxBytes, string sheetName, string cellRef, string expectedCurrentValue, string newValue)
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

            XElement cell = doc.Descendants(Main + "c").First(e => (string?)e.Attribute("r") == cellRef);
            XElement valueEl = cell.Element(Main + "v")
                ?? throw new InvalidOperationException($"Cell {cellRef} on sheet '{sheetName}' has no <v> element to replace.");
            // Fails loudly (not a silent no-op) if the fixture's own cached value ever drifts from
            // what this test expects, so a future ImportFixtures edit cannot quietly break the
            // premise of the test using it.
            if (valueEl.Value != expectedCurrentValue)
            {
                throw new InvalidOperationException($"Cell {cellRef} on sheet '{sheetName}' has cached value '{valueEl.Value}', expected '{expectedCurrentValue}'.");
            }
            valueEl.Value = newValue;

            old.Delete();
            ZipArchiveEntry created = zip.CreateEntry(entryPath);
            using var writer = new StreamWriter(created.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            doc.Save(writer);
        }

        return ms.ToArray();
    }

    private static string WorksheetXmlPathBySheetName(byte[] xlsxBytes, string sheetName)
    {
        using var ms = new MemoryStream(xlsxBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        XDocument workbook = XDocument.Parse(ReadEntryText(zip, "xl/workbook.xml"));
        XElement sheetEl = workbook.Descendants(Main + "sheet").First(e => (string?)e.Attribute("name") == sheetName);
        string rId = (string)sheetEl.Attribute(R + "id")!;

        XDocument rels = XDocument.Parse(ReadEntryText(zip, "xl/_rels/workbook.xml.rels"));
        XElement relEl = rels.Descendants(Rel + "Relationship").First(e => (string?)e.Attribute("Id") == rId);
        string target = (string)relEl.Attribute("Target")!;

        return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
    }

    private static string ReadEntryText(ZipArchive zip, string entryPath)
    {
        ZipArchiveEntry entry = zip.GetEntry(entryPath)
            ?? throw new InvalidOperationException($"xlsx package has no entry '{entryPath}'.");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
