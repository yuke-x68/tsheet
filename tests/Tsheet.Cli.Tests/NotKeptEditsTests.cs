using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Tsheet.Cli.Tests;

/// <summary>★(依頼 2026-09-24「c7 が対応していない書き方やレイアウトを検知した時、エラーや
/// 警告は出るのか / 利用者が気づいて報告できる経路が欲しい」). Before this, every edit below was absorbed
/// with exit 0 and not one word (measured): the save is still taken, but what could not be kept is
/// now said -- and an unedited round trip still says nothing at all.</summary>
public sealed class NotKeptEditsTests
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // Columns: A id, B 攻撃力, C 係数, D 種別, E 発売日, F 備考, G DPS (formula), H 表示 (formula).
    // Rows: 2 goblin, 3 boss (exception formulas on DPS and 表示), 4 slime.
    // slime's 備考 carries a line break, which ClosedXML itself writes with "wrap text" on.
    private static readonly string Book = Fixtures.EnemyForXlsxRoundTrip.Replace("\tordinary\t", "\tordi\\nnary\t", StringComparison.Ordinal);

    [Fact]
    public void Absorb_UneditedRoundTrip_SaysNothingNotKept()
    {
        (TempDir dir, string file, byte[] xlsx) = Generate();
        using (dir)
        {
            (int exitCode, _, string stderr) = Absorb(dir, file, xlsx);

            Assert.Equal(0, exitCode);
            Assert.DoesNotContain("not kept", stderr, StringComparison.Ordinal);
            Assert.Equal(Utf8NoBom.GetBytes(Book), File.ReadAllBytes(file));
        }
    }

    [Fact]
    public void Absorb_FormulaTypedIntoAValueColumn_KeepsTheValue_AndSaysTheFormulaWasNotKept()
    {
        (TempDir dir, string file, byte[] xlsx) = Generate();
        using (dir)
        {
            byte[] edited = RewriteSheet(xlsx, "敵", doc => SetFormula(doc, "B2", "50+50", "100"));

            (int exitCode, _, string stderr) = Absorb(dir, file, edited);

            Assert.Equal(0, exitCode);
            Assert.Contains("not kept -- sheet '敵' row 'goblin' column '攻撃力' (cell B2): the formula =50+50 was not kept", stderr, StringComparison.Ordinal);
            Assert.Equal(Utf8NoBom.GetBytes(Book), File.ReadAllBytes(file));
        }
    }

    [Fact]
    public void Absorb_FormulaColumnCellGivenAnotherFormula_SaysTheChangeWasNotKept()
    {
        (TempDir dir, string file, byte[] xlsx) = Generate();
        using (dir)
        {
            // Same value (2.5), so the cross-check passes -- exactly the case that used to vanish.
            byte[] edited = RewriteSheet(xlsx, "敵", doc => SetFormula(doc, "G2", "B2*C2/60+0", "2.5"));

            (int exitCode, _, string stderr) = Absorb(dir, file, edited);

            Assert.Equal(0, exitCode);
            Assert.Contains("column 'DPS' (cell G2): the formula was changed to =B2*C2/60+0", stderr, StringComparison.Ordinal);
            Assert.Equal(Utf8NoBom.GetBytes(Book), File.ReadAllBytes(file));
        }
    }

    [Fact]
    public void Absorb_ExceptionCellGivenAnotherFormula_IsKept_AndNotReported()
    {
        (TempDir dir, string file, byte[] xlsx) = Generate();
        using (dir)
        {
            // boss's DPS already has its own formula (an exception entry) -- a change there is read
            // back into that entry, so it *is* kept and must not be reported as lost.
            string cached = XlsxCorruption.ReadCachedValue(xlsx, "敵", "G3");
            byte[] edited = RewriteSheet(xlsx, "敵", doc => SetFormula(doc, "G3", "B3*C3/30+0", cached));

            (int exitCode, _, string stderr) = Absorb(dir, file, edited);

            Assert.Equal(0, exitCode);
            Assert.DoesNotContain("not kept", stderr, StringComparison.Ordinal);
            Assert.Contains("[@攻撃力]*[@係数]/30+0", File.ReadAllText(file), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Absorb_MergedCells_ConditionalFormatting_AndAlignment_AreEachReported()
    {
        (TempDir dir, string file, byte[] xlsx) = Generate();
        using (dir)
        {
            int centeredXf = -1;
            byte[] styled = RewriteEntry(xlsx, "xl/styles.xml", doc =>
            {
                XElement cellXfs = doc.Root!.Element(Main + "cellXfs")!;
                centeredXf = cellXfs.Elements(Main + "xf").Count();
                cellXfs.Add(new XElement(Main + "xf", new XAttribute("numFmtId", "0"), new XAttribute("fontId", "0"),
                    new XAttribute("fillId", "0"), new XAttribute("borderId", "0"), new XAttribute("xfId", "0"),
                    new XElement(Main + "alignment", new XAttribute("horizontal", "center"))));
                cellXfs.SetAttributeValue("count", centeredXf + 1);
            });
            byte[] edited = RewriteSheet(styled, "敵", doc =>
            {
                Cell(doc, "F2").SetAttributeValue("s", centeredXf);
                XElement anchor = doc.Root!.Element(Main + "autoFilter") ?? doc.Root!.Element(Main + "sheetData")!;
                anchor.AddAfterSelf(new XElement(Main + "mergeCells", new XAttribute("count", "1"),
                    new XElement(Main + "mergeCell", new XAttribute("ref", "D2:D3"))));
                doc.Root!.Element(Main + "mergeCells")!.AddAfterSelf(new XElement(Main + "conditionalFormatting",
                    new XAttribute("sqref", "B2:B4"),
                    new XElement(Main + "cfRule", new XAttribute("type", "cellIs"), new XAttribute("priority", "1"),
                        new XAttribute("operator", "greaterThan"), new XElement(Main + "formula", "200"))));
            });

            (int exitCode, _, string stderr) = Absorb(dir, file, edited);

            Assert.Equal(0, exitCode);
            Assert.Contains("sheet '敵': 1 merged cell range(s) (D2:D3) were not kept", stderr, StringComparison.Ordinal);
            Assert.Contains("sheet '敵': 1 conditional formatting rule set(s) were not kept", stderr, StringComparison.Ordinal);
            Assert.Contains("sheet '敵': alignment or text wrapping on 1 cell(s) (F2) was not kept", stderr, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Absorb_ASheetThatIsNotInTheText_IsReported()
    {
        (TempDir dir, string file, byte[] xlsx) = Generate();
        using (dir)
        {
            byte[] edited = WithExtraSheet(xlsx, "追加メモ");

            (int exitCode, _, string stderr) = Absorb(dir, file, edited);

            Assert.Equal(0, exitCode);
            Assert.Contains("not kept -- sheet '追加メモ' is not in the text, so nothing on it was taken.", stderr, StringComparison.Ordinal);
        }
    }

    /// <summary>`open` says a failed save while it is still watching -- not only when it ends.</summary>
    [Fact]
    public void Open_SaveThatCannotBeTaken_IsToldToTheObserverWhileStillWatching()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Book);
        var observer = new RecordingObserver();
        string editorCmd = $"{FakeEditorPath.ExecutablePath} setcell 敵 B2 150 G2 999";

        int exitCode = CliApp.Run(["open", file, "--editor", editorCmd, "--once", "--timeout", "2"], new StringWriter(), new StringWriter(), observer);

        Assert.Equal(1, exitCode);
        (string Kind, string File, string Text) failure = Assert.Single(observer.Calls);
        Assert.Equal("SaveNotTaken", failure.Kind);
        Assert.Equal(file, failure.File);
        Assert.Contains("disagrees with tsheet's own evaluator", failure.Text, StringComparison.Ordinal);
    }

    /// <summary>★ 依頼 2026-09-25「監視が何も言わずに回り続ける問題は直して欲しい」: a save that fails with
    /// an error every time it is read (here: not an xlsx at all) used to be retried forever, in
    /// silence -- and since a retry skipped the rest of the tick, the editor closing was never seen.</summary>
    [Fact]
    public void Open_SaveThatKeepsFailingWithAnError_IsSaid_AndTheWatchStillEnds()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Book);
        byte[] original = File.ReadAllBytes(file);
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        var observer = new RecordingObserver();
        var stderr = new StringWriter();
        string editorCmd = $"{FakeEditorPath.ExecutablePath} relock {dir.FilePath(".~lock.enemy.xlsx#")} 0 garbage";

        var stopwatch = Stopwatch.StartNew();
        int exitCode = CliApp.Run(["open", file, "--editor", editorCmd, "--timeout", "30"], new StringWriter(), stderr, observer);
        stopwatch.Stop();

        Assert.Equal(1, exitCode);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"expected the watch to end once the editor closed; took {stopwatch.Elapsed}.");
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.Equal("this is not an xlsx", File.ReadAllText(xlsxPath));
        (string Kind, string File, string Text) failure = Assert.Single(observer.Calls);
        Assert.Equal("SaveFailedWithAnError", failure.Kind);
        Assert.Contains("kept failing with an error", failure.Text, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(stderr.ToString(), "kept failing with an error"));

        using JsonDocument status = JsonDocument.Parse(File.ReadAllText(file + ".tsheet-status.json"));
        Assert.True(status.RootElement.GetProperty("xlsx_kept").GetBoolean());
        Assert.Contains("failed with an error inside tsheet",
            Assert.Single(status.RootElement.GetProperty("errors").EnumerateArray()).GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    /// <summary>The same xlsx is saved twice, still carrying the same merge the second time: said
    /// once, and recorded in the status file's <c>not_kept</c> both times.</summary>
    [Fact]
    public void Open_NotKeptEdit_IsSaidOncePerSession_NotOnEverySave()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Book);
        var observer = new RecordingObserver();
        var stderr = new StringWriter();
        string editorCmd = $"{FakeEditorPath.ExecutablePath} mergethenset 敵 D2:D3 B2 150 G2 3.75 H2 goblin-150";

        int exitCode = CliApp.Run(["open", file, "--editor", editorCmd, "--timeout", "5"], new StringWriter(), stderr, observer);

        Assert.Equal(0, exitCode);
        Assert.Contains("goblin\t150\t", File.ReadAllText(file), StringComparison.Ordinal);
        (string Kind, string File, string Text) notKept = Assert.Single(observer.Calls);
        Assert.Equal("EditsNotKept", notKept.Kind);
        Assert.Contains("merged cell range(s) (D2:D3)", notKept.Text, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(stderr.ToString(), "merged cell range(s)"));

        using JsonDocument status = JsonDocument.Parse(File.ReadAllText(file + ".tsheet-status.json"));
        JsonElement recorded = status.RootElement.GetProperty("not_kept");
        Assert.Contains("D2:D3", Assert.Single(recorded.EnumerateArray()).GetString(), StringComparison.Ordinal);
    }

    /// <summary>A save that could not be taken leaves its xlsx behind (the edit is only there);
    /// opening the same file again used to generate straight over it.</summary>
    [Fact]
    public void Open_LeftoverXlsxWithEditsNotTaken_IsMovedAside_NotOverwritten()
    {
        (TempDir dir, string file, byte[] xlsx) = Generate();
        using (dir)
        {
            string xlsxPath = Path.ChangeExtension(file, ".xlsx");
            byte[] leftover = XlsxCorruption.WithCachedValueReplaced(xlsx, "敵", "B2", "150");
            File.WriteAllBytes(xlsxPath, leftover);
            var observer = new RecordingObserver();
            var stderr = new StringWriter();

            int exitCode = CliApp.Run(["open", file, "--editor", $"{FakeEditorPath.ExecutablePath} noop 0", "--timeout", "1"], new StringWriter(), stderr, observer);

            Assert.Equal(0, exitCode);
            string movedTo = Assert.Single(Directory.GetFiles(dir.Path, "enemy.kept-*.xlsx"));
            Assert.Equal(leftover, File.ReadAllBytes(movedTo));
            (string Kind, string File, string Text) moved = Assert.Single(observer.Calls);
            Assert.Equal("XlsxMovedAside", moved.Kind);
            Assert.Equal(movedTo, moved.Text);
            Assert.Contains("holds something that is not in", stderr.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Open_LeftoverXlsxWithNothingNew_IsGeneratedOver_AsBefore()
    {
        (TempDir dir, string file, byte[] xlsx) = Generate();
        using (dir)
        {
            File.WriteAllBytes(Path.ChangeExtension(file, ".xlsx"), xlsx);
            var observer = new RecordingObserver();

            int exitCode = CliApp.Run(["open", file, "--editor", $"{FakeEditorPath.ExecutablePath} noop 0", "--timeout", "1"], new StringWriter(), new StringWriter(), observer);

            Assert.Equal(0, exitCode);
            Assert.Empty(Directory.GetFiles(dir.Path, "*.kept-*.xlsx"));
            Assert.Empty(observer.Calls);
        }
    }

    internal sealed class RecordingObserver : IOpenObserver
    {
        public List<(string Kind, string File, string Text)> Calls { get; } = new();

        public void SaveNotTaken(string file, string details) => Calls.Add(("SaveNotTaken", file, details));

        public void EditsNotKept(string file, IReadOnlyList<string> messages) => Calls.Add(("EditsNotKept", file, string.Join('\n', messages)));

        public void XlsxMovedAside(string file, string movedTo) => Calls.Add(("XlsxMovedAside", file, movedTo));

        public void SaveFailedWithAnError(string file, string details) => Calls.Add(("SaveFailedWithAnError", file, details));

        public void StillWatching(string file, string message) => Calls.Add(("StillWatching", file, message));
    }

    private static (TempDir Dir, string File, byte[] Xlsx) Generate()
    {
        var dir = new TempDir();
        string file = dir.WriteFile("enemy.c7", Book);
        string xlsxPath = dir.FilePath("generated.xlsx");
        (int exitCode, _, string stderr) = CliRunner.Run("xlsx", file, "-o", xlsxPath);
        Assert.True(exitCode == 0, stderr);
        return (dir, file, File.ReadAllBytes(xlsxPath));
    }

    private static (int ExitCode, string Stdout, string Stderr) Absorb(TempDir dir, string file, byte[] xlsx)
    {
        string edited = dir.FilePath("edited.xlsx");
        File.WriteAllBytes(edited, xlsx);
        return CliRunner.Run("absorb", file, "--from", edited);
    }

    private static int CountOccurrences(string text, string what)
    {
        int count = 0;
        for (int i = text.IndexOf(what, StringComparison.Ordinal); i >= 0; i = text.IndexOf(what, i + what.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    private static XElement Cell(XDocument sheet, string cellRef) =>
        sheet.Descendants(Main + "c").First(c => (string?)c.Attribute("r") == cellRef);

    private static void SetFormula(XDocument sheet, string cellRef, string formula, string cachedValue)
    {
        XElement cell = Cell(sheet, cellRef);
        cell.Attribute("t")?.Remove();
        cell.RemoveNodes();
        cell.Add(new XElement(Main + "f", formula), new XElement(Main + "v", cachedValue));
    }

    private static byte[] RewriteSheet(byte[] xlsx, string sheetName, Action<XDocument> edit) =>
        RewriteEntry(xlsx, SheetPath(xlsx, sheetName), edit);

    private static byte[] RewriteEntry(byte[] xlsx, string entryPath, Action<XDocument> edit)
    {
        using var ms = new MemoryStream();
        ms.Write(xlsx, 0, xlsx.Length);
        ms.Position = 0;
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.GetEntry(entryPath)!;
            XDocument doc;
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
            {
                doc = XDocument.Parse(reader.ReadToEnd());
            }
            edit(doc);
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(entryPath).Open(), Utf8NoBom);
            writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>" + doc.Root!.ToString(SaveOptions.DisableFormatting));
        }
        return ms.ToArray();
    }

    /// <summary>Adds a worksheet with one value on it, the way a person's "new sheet" arrives:
    /// the part itself, the workbook's relationship to it, its entry in the workbook, and its
    /// content type.</summary>
    private static byte[] WithExtraSheet(byte[] xlsx, string sheetName)
    {
        const string part = "xl/worksheets/sheet_extra.xml";
        byte[] withRel = RewriteEntry(xlsx, "xl/_rels/workbook.xml.rels", doc =>
            doc.Root!.Add(new XElement(Rel + "Relationship", new XAttribute("Id", "rIdExtra"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", "worksheets/sheet_extra.xml"))));
        byte[] withSheet = RewriteEntry(withRel, "xl/workbook.xml", doc =>
        {
            XElement sheets = doc.Root!.Element(Main + "sheets")!;
            int nextId = sheets.Elements(Main + "sheet").Max(s => (int)s.Attribute("sheetId")!) + 1;
            sheets.Add(new XElement(Main + "sheet", new XAttribute("name", sheetName), new XAttribute("sheetId", nextId), new XAttribute(R + "id", "rIdExtra")));
        });
        byte[] withType = RewriteEntry(withSheet, "[Content_Types].xml", doc =>
        {
            XNamespace ct = doc.Root!.Name.Namespace;
            doc.Root!.Add(new XElement(ct + "Override", new XAttribute("PartName", "/" + part),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
        });
        using var ms = new MemoryStream();
        ms.Write(withType, 0, withType.Length);
        ms.Position = 0;
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry(part).Open(), Utf8NoBom);
            writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>" +
                $"<worksheet xmlns=\"{Main}\"><sheetData><row r=\"1\"><c r=\"A1\"><v>42</v></c></row></sheetData></worksheet>");
        }
        return ms.ToArray();
    }

    private static string SheetPath(byte[] xlsx, string sheetName)
    {
        using var ms = new MemoryStream(xlsx);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        XDocument workbook = XDocument.Load(zip.GetEntry("xl/workbook.xml")!.Open());
        string rId = (string)workbook.Descendants(Main + "sheet").First(e => (string?)e.Attribute("name") == sheetName).Attribute(R + "id")!;
        XDocument rels = XDocument.Load(zip.GetEntry("xl/_rels/workbook.xml.rels")!.Open());
        string target = (string)rels.Descendants(Rel + "Relationship").First(e => (string?)e.Attribute("Id") == rId).Attribute("Target")!;
        return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
    }
}
