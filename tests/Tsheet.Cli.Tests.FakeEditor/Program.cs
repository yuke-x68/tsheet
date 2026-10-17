using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Tsheet.Cli.Tests.FakeEditor;

/// <summary>
/// A stand-in for a real spreadsheet editor (Excel/LibreOffice), used only by
/// Tsheet.Cli.Tests's `open` command tests (task007). There is no GUI in this environment, so
/// tests point `tsheet open --editor <this program>` at this instead: it mutates a cell's raw
/// <c>&lt;v&gt;</c> text directly in the xlsx package's XML the same way a real save would leave
/// it, without needing ClosedXML or any interactive tool.
///
/// `open` always appends the xlsx path as this program's last argument (the same convention a
/// real $EDITOR is invoked with), so a test bakes everything else it needs into the `--editor`
/// command string ahead of that appended path.
///
/// Modes (args[0]):
///   setcell &lt;sheet&gt; &lt;cellRef&gt; &lt;newValue&gt; [&lt;cellRef&gt; &lt;newValue&gt; ...] &lt;xlsxPath&gt;
///       Replaces the cached &lt;v&gt; text of one or more cells (all on the same sheet) in a
///       single save -- exercises a plain data edit, a corrupted formula cache, or (by giving
///       both a data-cell pair and a formula-cell pair) both at once.
///   noop &lt;sleepSeconds&gt; &lt;xlsxPath&gt;
///       Sleeps without touching the file, simulating an editor that never saves.
///   editwithlock &lt;lockPath&gt; &lt;sheet&gt; &lt;cellRef&gt; &lt;newValue&gt; [&lt;cellRef&gt; &lt;newValue&gt; ...] &lt;xlsxPath&gt;
///       task020 (R16/D22): creates an empty file at &lt;lockPath&gt; (standing in for a real
///       editor's own lock file, e.g. LibreOffice's <c>.~lock.&lt;name&gt;.xlsx#</c> or Excel's
///       <c>~$&lt;name&gt;.xlsx</c>), pauses so `open`'s watch loop has a chance to observe it,
///       performs the same cell edits as `setcell`, pauses again, then deletes the lock file --
///       mirroring the order a real save actually happens in (content is written and flushed
///       before the lock is released).
///   removecell &lt;sheet&gt; &lt;cellRef&gt; [&lt;cellRef&gt; ...] &lt;xlsxPath&gt;
///       task027 (C7 §10.3, R23): deletes one or more &lt;c&gt; elements entirely (not just their
///       &lt;v&gt;, which `setcell` overwrites in place) -- what a real editor (measured:
///       LibreOffice) leaves behind for an empty-string cell on an otherwise no-edit save,
///       rather than anything `setcell` can simulate.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("fake-editor: no mode given.");
            return 1;
        }

        switch (args[0])
        {
            case "setcell" when args.Length >= 5 && (args.Length - 3) % 2 == 0:
            {
                string sheetName = args[1];
                string xlsxPath = args[^1];
                var edits = new List<(string CellRef, string NewValue)>();
                for (int i = 2; i < args.Length - 1; i += 2)
                {
                    edits.Add((args[i], args[i + 1]));
                }
                SetCells(xlsxPath, sheetName, edits);
                return 0;
            }

            // ★(依頼 2026-09-24): two saves of the same xlsx -- the first merges
            // <mergeRef> (something absorb cannot keep), the second only changes values and still
            // carries that merge -- so a test can see `open` say "not kept" once, not twice.
            // mergethenset <sheet> <mergeRef> <cellRef> <value> [<cellRef> <value>...] <xlsx>
            case "mergethenset" when args.Length >= 6 && (args.Length - 4) % 2 == 0:
            {
                string sheetName = args[1];
                string xlsxPath = args[^1];
                var edits = new List<(string CellRef, string NewValue)>();
                for (int i = 3; i < args.Length - 1; i += 2)
                {
                    edits.Add((args[i], args[i + 1]));
                }
                AddMerge(xlsxPath, sheetName, args[2]);
                Thread.Sleep(TimeSpan.FromSeconds(1.5));
                SetCells(xlsxPath, sheetName, edits);
                return 0;
            }

            // ★(依頼 2026-09-24「新規作成して編集に入るコマンド」): types into the first
            // sheet of an (empty) workbook the way a person would -- a cell typed into a row that
            // carries a row style gets that style, as in Excel and LibreOffice.
            // typecells <ref> <value> [<ref> <value>...] <xlsx>   (a value of digits is written as a number)
            case "typecells" when args.Length >= 4 && (args.Length - 2) % 2 == 0:
            {
                string xlsxPath = args[^1];
                var cells = new List<(string CellRef, string Value)>();
                for (int i = 1; i < args.Length - 1; i += 2)
                {
                    cells.Add((args[i], args[i + 1]));
                }
                TypeCells(xlsxPath, cells);
                return 0;
            }

            case "noop" when args.Length == 3:
                Thread.Sleep(TimeSpan.FromSeconds(double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture)));
                return 0;

            // task020 (R16/D22): simulates an editor session bracketed by its own lock file --
            // create lock, save, delete lock -- so `open`'s watch loop can be exercised against
            // the lock-appears-then-disappears stop condition instead of only --once/--timeout.
            case "editwithlock" when args.Length >= 6 && (args.Length - 4) % 2 == 0:
            {
                string lockPath = args[1];
                string sheetName = args[2];
                string xlsxPath = args[^1];
                var edits = new List<(string CellRef, string NewValue)>();
                for (int i = 3; i < args.Length - 1; i += 2)
                {
                    edits.Add((args[i], args[i + 1]));
                }

                File.WriteAllText(lockPath, string.Empty);
                Thread.Sleep(TimeSpan.FromMilliseconds(300));
                SetCells(xlsxPath, sheetName, edits);
                Thread.Sleep(TimeSpan.FromMilliseconds(300));
                File.Delete(lockPath);
                return 0;
            }

            // ★(報告 2026-09-25, 実測): what LibreOffice does on every save -- its lock file
            // is removed and written again, and only then does the new content land. Wraps any
            // other mode as the save: relock <lockPath> <gapMs> <mode> <args...> <xlsx>
            case "relock" when args.Length >= 5:
            {
                string lockPath = args[1];
                int gapMs = int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
                File.WriteAllText(lockPath, string.Empty);
                Thread.Sleep(TimeSpan.FromMilliseconds(300));
                File.Delete(lockPath);
                Thread.Sleep(TimeSpan.FromMilliseconds(gapMs));
                File.WriteAllText(lockPath, string.Empty);
                Thread.Sleep(TimeSpan.FromMilliseconds(30));
                int saved = Main(args[3..]);
                Thread.Sleep(TimeSpan.FromMilliseconds(300));
                File.Delete(lockPath);
                return saved;
            }

            // ★(依頼 2026-09-25): a save that fails with an error every time it is read --
            // not an xlsx at all. garbage <xlsx>
            case "garbage" when args.Length == 2:
                File.WriteAllText(args[1], "this is not an xlsx");
                return 0;

            // ★(依頼 2026-09-25): an editor that is closed (its lock file gone) while the
            // xlsx still cannot be read by anyone else. holdthenunlock <lockPath> <holdSeconds> <xlsx>
            case "holdthenunlock" when args.Length == 4:
            {
                string lockPath = args[1];
                double seconds = double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
                File.WriteAllText(lockPath, string.Empty);
                using (new FileStream(args[3], FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Thread.Sleep(TimeSpan.FromMilliseconds(300));
                    File.Delete(lockPath);
                    Thread.Sleep(TimeSpan.FromSeconds(seconds));
                }
                return 0;
            }

            case "removecell" when args.Length >= 4:
            {
                string sheetName = args[1];
                string xlsxPath = args[^1];
                string[] cellRefs = args[2..^1];
                RemoveCells(xlsxPath, sheetName, cellRefs);
                return 0;
            }

            // task014 D2: holds the xlsx open with FileShare.None (a real, OS-enforced exclusive
            // lock, measured cross-process on Linux -- spikes/task014-eval) for <sleepSeconds>,
            // then releases it without touching the content -- stands in for a program that has
            // the workbook open in a way that denies every other reader for a while.
            case "lock" when args.Length == 3:
            {
                double seconds = double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
                string xlsxPath = args[2];
                using (new FileStream(xlsxPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Thread.Sleep(TimeSpan.FromSeconds(seconds));
                }
                return 0;
            }

            default:
                Console.Error.WriteLine($"fake-editor: unrecognized invocation '{string.Join(' ', args)}'.");
                return 1;
        }
    }

    private static readonly XNamespace Main_ = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private static void TypeCells(string xlsxPath, IReadOnlyList<(string CellRef, string Value)> cells)
    {
        byte[] original = File.ReadAllBytes(xlsxPath);
        XDocument workbook = XDocument.Parse(ReadEntryText(original, "xl/workbook.xml"));
        string firstSheet = (string)workbook.Descendants(Main_ + "sheet").First().Attribute("name")!;
        string sheetPath = WorksheetXmlPathBySheetName(original, firstSheet);

        using var ms = new MemoryStream();
        ms.Write(original, 0, original.Length);
        ms.Position = 0;
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.GetEntry(sheetPath)!;
            XDocument doc;
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
            {
                doc = XDocument.Parse(reader.ReadToEnd());
            }
            XElement sheetData = doc.Root!.Element(Main_ + "sheetData")!;
            foreach (var group in cells.GroupBy(c => int.Parse(new string(c.CellRef.SkipWhile(char.IsLetter).ToArray()), System.Globalization.CultureInfo.InvariantCulture)).OrderBy(g => g.Key))
            {
                XElement? row = sheetData.Elements(Main_ + "row").FirstOrDefault(r => (int)r.Attribute("r")! == group.Key);
                if (row is null)
                {
                    row = new XElement(Main_ + "row", new XAttribute("r", group.Key));
                    XElement? after = sheetData.Elements(Main_ + "row").LastOrDefault(r => (int)r.Attribute("r")! < group.Key);
                    if (after is null)
                    {
                        sheetData.AddFirst(row);
                    }
                    else
                    {
                        after.AddAfterSelf(row);
                    }
                }
                string? rowStyle = (string?)row.Attribute("s");
                foreach ((string cellRef, string value) in group.OrderBy(c => c.CellRef.Length).ThenBy(c => c.CellRef, StringComparer.Ordinal))
                {
                    var cell = new XElement(Main_ + "c", new XAttribute("r", cellRef));
                    if (rowStyle is not null)
                    {
                        cell.Add(new XAttribute("s", rowStyle));
                    }
                    if (value.Length > 0 && value.All(char.IsAsciiDigit))
                    {
                        cell.Add(new XElement(Main_ + "v", value));
                    }
                    else
                    {
                        cell.Add(new XAttribute("t", "inlineStr"), new XElement(Main_ + "is", new XElement(Main_ + "t", value)));
                    }
                    row.Add(cell);
                }
            }
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(sheetPath).Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>" + doc.Root!.ToString(SaveOptions.DisableFormatting));
        }

        string tmp = xlsxPath + ".fakeeditor-tmp";
        File.WriteAllBytes(tmp, ms.ToArray());
        File.Move(tmp, xlsxPath, overwrite: true);
    }

    private static void AddMerge(string xlsxPath, string sheetName, string mergeRef)
    {
        byte[] original = File.ReadAllBytes(xlsxPath);
        string sheetPath = WorksheetXmlPathBySheetName(original, sheetName);

        using var ms = new MemoryStream();
        ms.Write(original, 0, original.Length);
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
            XElement anchor = doc.Root!.Element(Main_ + "autoFilter") ?? doc.Root!.Element(Main_ + "sheetData")!;
            anchor.AddAfterSelf(new XElement(Main_ + "mergeCells", new XAttribute("count", "1"),
                new XElement(Main_ + "mergeCell", new XAttribute("ref", mergeRef))));

            entry.Delete();
            ZipArchiveEntry created = zip.CreateEntry(sheetPath);
            using var writer = new StreamWriter(created.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>" + doc.Root!.ToString(SaveOptions.DisableFormatting));
        }

        string tmp = xlsxPath + ".fakeeditor-tmp";
        File.WriteAllBytes(tmp, ms.ToArray());
        File.Move(tmp, xlsxPath, overwrite: true);
    }

    private static void SetCells(string xlsxPath, string sheetName, IReadOnlyList<(string CellRef, string NewValue)> edits)
    {
        byte[] original = File.ReadAllBytes(xlsxPath);
        string sheetPath = WorksheetXmlPathBySheetName(original, sheetName);

        using var ms = new MemoryStream();
        ms.Write(original, 0, original.Length);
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
            foreach ((string cellRef, string newValue) in edits)
            {
                XElement cell = doc.Descendants(Main_ + "c").First(e => (string?)e.Attribute("r") == cellRef);
                XElement value = cell.Element(Main_ + "v")
                    ?? throw new InvalidOperationException($"cell {cellRef} has no <v> to overwrite.");
                value.Value = newValue;
            }

            entry.Delete();
            ZipArchiveEntry created = zip.CreateEntry(sheetPath);
            using var writer = new StreamWriter(created.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>" + doc.Root!.ToString(SaveOptions.DisableFormatting));
        }

        // Write to a temp file then replace: a real save is a single filesystem-visible change,
        // not a window where `open`'s watch loop could observe a half-written zip.
        string tmp = xlsxPath + ".fakeeditor-tmp";
        File.WriteAllBytes(tmp, ms.ToArray());
        File.Move(tmp, xlsxPath, overwrite: true);
    }

    /// <summary>task027 (C7 §10.3): removes one or more &lt;c&gt; elements entirely from a sheet's
    /// worksheet XML -- mirrors <see cref="SetCells"/>'s package-surgery approach, but deletes the
    /// cell rather than overwriting its cached value, since that (not a changed value) is what
    /// C7 §10.3's read-back rule has to see.</summary>
    private static void RemoveCells(string xlsxPath, string sheetName, IReadOnlyList<string> cellRefs)
    {
        byte[] original = File.ReadAllBytes(xlsxPath);
        string sheetPath = WorksheetXmlPathBySheetName(original, sheetName);

        using var ms = new MemoryStream();
        ms.Write(original, 0, original.Length);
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
                XElement cell = doc.Descendants(Main_ + "c").First(e => (string?)e.Attribute("r") == cellRef);
                cell.Remove();
            }

            entry.Delete();
            ZipArchiveEntry created = zip.CreateEntry(sheetPath);
            using var writer = new StreamWriter(created.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>" + doc.Root!.ToString(SaveOptions.DisableFormatting));
        }

        string tmp = xlsxPath + ".fakeeditor-tmp";
        File.WriteAllBytes(tmp, ms.ToArray());
        File.Move(tmp, xlsxPath, overwrite: true);
    }

    private static string WorksheetXmlPathBySheetName(byte[] xlsxBytes, string sheetName)
    {
        XDocument workbook = XDocument.Parse(ReadEntryText(xlsxBytes, "xl/workbook.xml"));
        XElement sheetEl = workbook.Descendants(Main_ + "sheet").First(e => (string?)e.Attribute("name") == sheetName);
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
