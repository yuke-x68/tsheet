using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Tsheet.Core;
using Tsheet.Formula;
using Tsheet.Xlsx;

namespace Tsheet.Cli;

/// <summary>
/// Implementations of each of the seven task006a commands. Every method here just calls into
/// <c>Tsheet.Core</c> / <c>Tsheet.Xlsx</c> and translates the result into stdout/stderr text and
/// an exit code -- no C7 parsing, formatting, or evaluation logic lives here.
/// </summary>
internal static class Commands
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>task014 D2: how long the xlsx has to be continuously unreadable before `open`
    /// says so on stderr (once), rather than retrying in total silence indefinitely.</summary>
    private static readonly TimeSpan IoRetryReportThreshold = TimeSpan.FromSeconds(2);

    /// <summary>★(報告 2026-09-25「tsheet new ... 保存しようとしたら .c7 ファイルが生成され
    /// なかった」, 実測): how long an editor's lock file has to stay gone before `open` reads that as
    /// the editor having been closed. LibreOffice removes its lock file and writes it again on every
    /// save, *before* the new content lands (measured on Windows, LibreOffice 26.8: gone for ~2 ms,
    /// the content ~25 ms after that). A watch that happened to look inside that gap took it for the
    /// editor closing, ended, and deleted the xlsx the save was just about to land in -- the save
    /// then landed in a file nobody was watching any more. This is far longer than that gap, and
    /// still short next to a person closing the editor and turning to the result.</summary>
    private static readonly TimeSpan LockGoneGrace = TimeSpan.FromSeconds(2);

    /// <summary>★(依頼 2026-09-25「監視が何も言わずに回り続ける問題は直して欲しい」): how
    /// long taking the *same* xlsx bytes has to keep failing with an error before `open` stops
    /// treating it as a save caught mid-write and says it failed. Until then it is retried every tick
    /// as before (a half-written file, or the text briefly held by another program, clears up on its
    /// own). Before this, it was retried forever, in silence -- and since a retry skips the rest of
    /// the tick, the editor closing was never seen either, so the watch never ended. Long next to any
    /// mid-write pause; short next to a person waiting to see whether their save was taken.</summary>
    private static readonly TimeSpan FailingSaveThreshold = TimeSpan.FromSeconds(5);

    /// <summary>task024 B1/B3 (docs/design.md D26 item 4): how long `open` watches with neither a
    /// save nor an editor lock file ever appearing before it says so once. ★ A guess, the same as
    /// <see cref="IoRetryReportThreshold"/> above -- not measured against how long a real editor
    /// actually takes to start up on any real machine (there is none in this environment).
    ///
    /// ★(task024 受理時): 既定を 3 秒から 30 秒に上げた。利用者の実測では
    /// LibreOffice のロックが出るまで **1.2 秒**(ヘッドレス)だが、★ **GUI の初回起動は
    /// 容易にそれを超える** ∴ 3 秒だと **普通に使っているだけで毎回この警告が出る。**
    /// ★★ **毎回出る警告は、読まれなくなる** —— そうなると「本当に開けていない時」に
    /// 伝わらなくなり、この警告を足した意味自体が消える。★ 3 秒はテストを速くするための
    /// 数であって、人のための数ではなかった。テストは <see cref="NoActivityWarnEnvVar"/> で
    /// 短くする(★ **人の側の既定を、テストの都合で決めない**)。</summary>
    private const string NoActivityWarnEnvVar = "TSHEET_NO_ACTIVITY_WARN_SECONDS";

    private static TimeSpan NoActivityWarnThreshold =>
        double.TryParse(Environment.GetEnvironmentVariable(NoActivityWarnEnvVar),
            NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : TimeSpan.FromSeconds(30);

    public static int Fmt(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ArgParser.Parse(args, flags: ["--check"], options: []);
        string file = opts.RequireOnePositional("usage: tsheet fmt <file> [--check]");
        bool checkOnly = opts.HasFlag("--check");

        byte[] originalBytes = File.ReadAllBytes(file);
        TsheetReadResult result = TsheetReadResult.ReadBytes(originalBytes);
        if (!result.Ok)
        {
            PrintErrors(result.Errors, stderr);
            return 1;
        }

        byte[] formatted = result.WriteBytes();

        if (checkOnly)
        {
            if (originalBytes.AsSpan().SequenceEqual(formatted))
            {
                stdout.WriteLine($"'{file}' is already in canonical form.");
                return 0;
            }
            stderr.WriteLine($"'{file}' is not in canonical form (run 'tsheet fmt {file}' to fix).");
            return 1;
        }

        File.WriteAllBytes(file, formatted);
        return 0;
    }

    public static int Check(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ArgParser.Parse(args, flags: [], options: []);
        string file = opts.RequireOnePositional("usage: tsheet check <file>");

        TsheetReadResult result = TsheetReadResult.Read(file);
        if (!result.Ok)
        {
            PrintErrors(result.Errors, stderr);
            return 1;
        }

        stdout.WriteLine($"'{file}' is valid.");
        return 0;
    }

    public static int Eval(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ArgParser.Parse(args, flags: [], options: []);
        string file = opts.RequireOnePositional("usage: tsheet eval <file>");

        TsheetReadResult result = TsheetReadResult.Read(file);
        if (!result.Ok)
        {
            PrintErrors(result.Errors, stderr);
            return 1;
        }

        EvaluationResult evaluated = FormulaEvaluator.Evaluate(result);
        if (!evaluated.Ok)
        {
            PrintErrors(evaluated.Errors, stderr);
            return 1;
        }

        foreach (EvaluatedSheet sheet in evaluated.Sheets)
        {
            stdout.WriteLine($"# sheet: {sheet.Name}");
            stdout.WriteLine(string.Join('\t', new[] { "key" }.Concat(sheet.FormulaColumns)));
            foreach (EvaluatedRow row in sheet.Rows)
            {
                string keyOrOrdinal = row.Key ?? row.Ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
                IEnumerable<string> values = sheet.FormulaColumns.Select(c => row.FormulaValues.GetValueOrDefault(c, string.Empty));
                stdout.WriteLine(string.Join('\t', new[] { keyOrOrdinal }.Concat(values)));
            }
            stdout.WriteLine();
        }

        return 0;
    }

    public static int Xlsx(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ArgParser.Parse(args, flags: [], options: ["-o"]);
        string file = opts.RequireOnePositional("usage: tsheet xlsx <file> [-o <out.xlsx>]");
        string outPath = opts.GetOption("-o") ?? Path.ChangeExtension(file, ".xlsx");

        TsheetReadResult result = TsheetReadResult.Read(file);
        if (!result.Ok)
        {
            PrintErrors(result.Errors, stderr);
            return 1;
        }

        GenerateXlsxWithLayout(result, outPath, file, stderr);
        stdout.WriteLine($"wrote '{outPath}'.");
        return 0;
    }

    /// <summary>task035 (docs/design.md D35): the one place <c>.c7layout</c> is read from disk for
    /// generation -- shared by <see cref="Xlsx"/> and <see cref="Open"/>. layout-format.md C11: a
    /// missing file is silently the same as an empty one; a present-but-broken one reports its
    /// unreadable lines (never fails generation over it, D31). C7's own "当てる時は無視して報告する"
    /// (a stale entry) is reported the same way.</summary>
    private static void GenerateXlsxWithLayout(TsheetReadResult result, string outPath, string c7Path, TextWriter stderr)
    {
        string layoutPath = LayoutPaths.SiblingPath(c7Path);
        byte[]? layoutBytes = File.Exists(layoutPath) ? File.ReadAllBytes(layoutPath) : null;

        XlsxGenerator.GenerateToFile(result, outPath, layoutBytes, out LayoutApplyReport layoutReport);

        foreach (string unreadable in layoutReport.UnreadableLines)
        {
            stderr.WriteLine($"layout: {layoutPath}:{unreadable}");
        }
        if (layoutReport.StaleEntriesSkipped > 0)
        {
            stderr.WriteLine($"layout: {layoutReport.StaleEntriesSkipped} stale entry(ies) in '{layoutPath}' ignored (no longer match a column/row).");
        }
    }

    /// <summary>task009: converts an xlsx tsheet did not generate into a new C7 file (D10).
    /// Unlike <see cref="Absorb"/> (which reconciles a tsheet-generated xlsx against an existing
    /// <c>.c7</c>), this has no original C7 document to lean on -- every column's type, every
    /// formula's shape, and the row key all have to be inferred, and root's one line governs every
    /// judgment call in <see cref="XlsxImporter"/>: dropping something is fine, dropping it
    /// silently is not. The report (B1-B5) is always printed to stdout; <c>--report</c> additionally
    /// writes it as machine-readable JSON.</summary>
    public static int Import(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ArgParser.Parse(args, flags: ["--report-detail"], options: ["-o", "--report", ..ImportOptionNames]);
        string inPath = opts.RequireOnePositional("usage: tsheet import <in.xlsx> -o <out.c7> [--report <path>] [--report-detail] [--key [<sheet>=]<column>[,<column>...]] [--header-row [<sheet>=]<N>] [--type [<sheet>.]<column>=<type>]");
        string outPath = opts.GetOption("-o") ?? throw new CliUsageException("missing required option -o <out.c7>.");
        string? reportPath = opts.GetOption("--report");
        bool reportDetail = opts.HasFlag("--report-detail");
        ImportOptions importOptions = ParseImportOptions(opts);

        byte[] xlsxBytes = File.ReadAllBytes(inPath);
        return ImportCore(xlsxBytes, inPath, outPath, importOptions, reportDetail, reportPath, stdout, stderr).ExitCode;
    }

    /// <summary>The options `import` and `new` share (★ 2026-09-24: `new` is `import` of a
    /// workbook the person fills in right now, so it takes the same ways of overriding a guess).</summary>
    private static readonly string[] ImportOptionNames = ["--key", "--header-row", "--type"];

    private sealed record ImportOptions(
        string? Key,
        int? HeaderRow,
        IReadOnlyDictionary<string, IReadOnlyList<string>> PerSheetKeys,
        IReadOnlyDictionary<string, int> PerSheetHeaderRows,
        IReadOnlyList<XlsxTypeOverride> TypeOverrides)
    {
        /// <summary>Nothing overridden: every choice is `import`'s own inference.</summary>
        public static ImportOptions None { get; } = new(null, null,
            new Dictionary<string, IReadOnlyList<string>>(), new Dictionary<string, int>(), Array.Empty<XlsxTypeOverride>());
    }

    private static ImportOptions ParseImportOptions(ArgParser opts)
    {
        // task016 B: `--key` / `--header-row` can each be repeated, and each occurrence is either
        // bare (applies to every sheet, B3's back-compat form) or sheet-qualified
        // (`<sheet>=...`, which wins over the bare form for that sheet, B1/B2).
        string? key = null;
        var perSheetKeys = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (string raw in opts.GetOptions("--key"))
        {
            int eq = raw.IndexOf('=');
            if (eq < 0)
            {
                key = raw;
                continue;
            }
            string sheetName = raw[..eq];
            string columnsRaw = raw[(eq + 1)..];
            if (sheetName.Length == 0 || columnsRaw.Length == 0)
            {
                throw new CliUsageException($"--key '{raw}' must have the form <sheet>=<column>[,<column>...].");
            }
            perSheetKeys[sheetName] = columnsRaw.Split(',').Select(c => c.Trim()).ToList();
        }

        int? headerRow = null;
        var perSheetHeaderRows = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string raw in opts.GetOptions("--header-row"))
        {
            int eq = raw.IndexOf('=');
            string numberText = eq < 0 ? raw : raw[(eq + 1)..];
            if (!int.TryParse(numberText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed < 1)
            {
                throw new CliUsageException($"--header-row '{raw}' must be a positive integer row number.");
            }
            if (eq < 0)
            {
                headerRow = parsed;
                continue;
            }
            string sheetName = raw[..eq];
            if (sheetName.Length == 0)
            {
                throw new CliUsageException($"--header-row '{raw}' must have the form <sheet>=<N>.");
            }
            perSheetHeaderRows[sheetName] = parsed;
        }

        // task029 B1/B2/B3 (R17's residual "人が決める口"): `--type` is [<sheet>.]<column>=<type>
        // -- the '.' separates an optional sheet qualifier from the column name (distinct from the
        // '=' that separates the whole left side from the type spec), and the type spec itself is
        // parsed with C7 §3's own vocabulary (ColumnType.Parse), the same parser section front
        // matter uses, so `--type` never invents a type spelling of its own.
        var typeOverrides = new List<XlsxTypeOverride>();
        foreach (string raw in opts.GetOptions("--type"))
        {
            int eq = raw.IndexOf('=');
            if (eq <= 0 || eq == raw.Length - 1)
            {
                throw new CliUsageException($"--type '{raw}' must have the form [<sheet>.]<column>=<type>.");
            }
            string keyPart = raw[..eq];
            string typePart = raw[(eq + 1)..];
            int dot = keyPart.IndexOf('.');
            string? sheetName = dot < 0 ? null : keyPart[..dot];
            string columnName = dot < 0 ? keyPart : keyPart[(dot + 1)..];
            if ((sheetName is not null && sheetName.Length == 0) || columnName.Length == 0)
            {
                throw new CliUsageException($"--type '{raw}' must have the form [<sheet>.]<column>=<type>.");
            }
            ColumnType parsedType;
            try
            {
                parsedType = ColumnType.Parse(typePart);
            }
            catch (FormatException ex)
            {
                throw new CliUsageException($"--type '{raw}': {ex.Message}");
            }
            typeOverrides.Add(new XlsxTypeOverride(sheetName, columnName, parsedType));
        }

        return new ImportOptions(key, headerRow, perSheetKeys, perSheetHeaderRows, typeOverrides);
    }

    private sealed record ImportCoreResult(int ExitCode, ImportReport? Report);

    /// <summary>`import`'s own work on bytes already read: infer, print the report, write
    /// <paramref name="outPath"/> and its layout file. <paramref name="sourceLabel"/> is what the
    /// report calls the source.</summary>
    private static ImportCoreResult ImportCore(byte[] xlsxBytes, string sourceLabel, string outPath, ImportOptions o, bool reportDetail, string? reportPath, TextWriter stdout, TextWriter stderr)
    {
        string inPath = sourceLabel;
        string? key = o.Key;
        int? headerRow = o.HeaderRow;
        IReadOnlyDictionary<string, IReadOnlyList<string>> perSheetKeys = o.PerSheetKeys;
        IReadOnlyDictionary<string, int> perSheetHeaderRows = o.PerSheetHeaderRows;
        IReadOnlyList<XlsxTypeOverride> typeOverrides = o.TypeOverrides;

        XlsxImportResult imported = XlsxImporter.Import(xlsxBytes, key, headerRow, perSheetKeys, perSheetHeaderRows, typeOverrides);

        TsheetReadResult result = TsheetReadResult.ReadText(imported.C7Text);
        if (!result.Ok)
        {
            // The importer's own output failed to parse -- an XlsxImporter defect, not an
            // imperfection in the source xlsx (which root's "捨てるのはよい、黙って捨てるのは不可"
            // line is about); surfaced loudly rather than guessed at.
            stderr.WriteLine($"tsheet import: internal error -- generated C7 text did not parse:");
            PrintErrors(result.Errors, stderr);
            return new ImportCoreResult(1, imported.Report);
        }

        // B1: the report is printed unconditionally, before the write, so it is visible even if
        // something downstream fails.
        stdout.Write(imported.Report.ToText(inPath, outPath, reportDetail));

        if (reportPath is not null)
        {
            File.WriteAllText(reportPath, imported.Report.ToJson(), Utf8NoBom);
        }

        File.WriteAllBytes(outPath, result.WriteBytes());
        stdout.WriteLine($"wrote '{outPath}'.");

        // task035 D35 C9: written next to -o's own path, not the source xlsx's.
        if (imported.LayoutBytes is { } layoutBytes)
        {
            string layoutPath = LayoutPaths.SiblingPath(outPath);
            File.WriteAllBytes(layoutPath, layoutBytes);
            stdout.WriteLine($"wrote '{layoutPath}'.");
        }

        return new ImportCoreResult(0, imported.Report);
    }

    public static int Absorb(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ArgParser.Parse(args, flags: ["--force"], options: ["--from"]);
        string file = opts.RequireOnePositional("usage: tsheet absorb <file> [--from <in.xlsx>] [--force]");
        string xlsxPath = opts.GetOption("--from") ?? Path.ChangeExtension(file, ".xlsx");
        bool force = opts.HasFlag("--force");

        byte[] xlsxBytes = ReadXlsxBytesAllowingSharedAccess(xlsxPath);
        return AbsorbCore(file, xlsxBytes, stderr, force).ExitCode;
    }

    /// <summary>task021 A6: <see cref="AbsorbCore"/>'s result in structured form, not just an
    /// exit code -- <see cref="Commands.Open"/> needs <see cref="Errors"/> and <see
    /// cref="SkippedGridSections"/> themselves (not the text <see cref="PrintErrors"/> already
    /// wrote to a <see cref="TextWriter"/>) to put into the status file's own <c>errors</c> /
    /// <c>grid_sections_not_taken</c> fields, with each <see cref="TsheetError"/>'s location
    /// fields intact (R7: never re-flattened into <see cref="TsheetError.ToString"/>'s single
    /// string).</summary>
    /// <summary>task022 A1/A6: <see cref="AbsorbedFingerprint"/> is set only on success -- the
    /// fingerprint of the text this absorb just produced, which is what a caller tracking a
    /// session lineage (<see cref="Open"/>) folds in so a later save in the same session is
    /// recognized as its own, not an outsider's (C7 §10.2 v1.6, D24).</summary>
    /// <summary>★(依頼 2026-09-24): <see cref="NotKept"/> is every edit the absorbed
    /// save carried that could not be kept; <see cref="NewlyNotKept"/> is the part of it this call
    /// actually said on stderr (all of it, unless the caller passed what it had already said).</summary>
    private sealed record AbsorbCoreResult(int ExitCode, IReadOnlyList<TsheetError> Errors, IReadOnlyList<string> SkippedGridSections, string? AbsorbedFingerprint = null)
    {
        public IReadOnlyList<string> NotKept { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> NewlyNotKept { get; init; } = Array.Empty<string>();
    }

    /// <summary>The read-back-and-cross-check step shared by <see cref="Absorb"/> and
    /// <see cref="Open"/> (task007): re-reads <paramref name="file"/> fresh from disk, reconciles
    /// it against <paramref name="xlsxBytes"/> via <see cref="XlsxReader.ReadBack"/> (C7 §5.4's
    /// cached-value cross-check and C7 §10.2's fingerprint check), and only writes <paramref
    /// name="file"/> when that succeeds. `open` must route through this exact path so a corrupted
    /// cache fails the same way -- exit 1, text left untouched -- whether it arrives via `absorb`
    /// or via a watched save. <paramref name="force"/> (task013 C3, `absorb --force` only --
    /// `open` never sets it, since it always reconciles against the xlsx it just generated itself)
    /// skips the C7 §10.2 fingerprint check, letting a person explicitly overwrite the text with a
    /// stale xlsx's contents. <paramref name="sessionFingerprints"/> (task022 A1/A6) is `open`'s
    /// own in-process session lineage; a standalone `absorb` never has one (null), which C7 §10.2
    /// v1.6 defines as falling back to the pre-v1.6 exact-match check (task022 A5).</summary>
    private static AbsorbCoreResult AbsorbCore(string file, byte[] xlsxBytes, TextWriter stderr, bool force = false, IReadOnlySet<string>? sessionFingerprints = null, ISet<string>? notKeptAlreadySaid = null)
    {
        byte[] originalBytes = File.ReadAllBytes(file);
        TsheetReadResult original = TsheetReadResult.ReadBytes(originalBytes);
        if (!original.Ok)
        {
            PrintErrors(original.Errors, stderr);
            return new AbsorbCoreResult(1, original.Errors, Array.Empty<string>());
        }

        var notKept = new List<NotKeptEdit>();
        TsheetReadResult reparsed = XlsxReader.ReadBack(original, xlsxBytes, force, sessionFingerprints, notKept);
        if (!reparsed.Ok)
        {
            // C7 §5.4 / §8.2: any mismatch or evaluation error fails the whole absorb; <file> is
            // left untouched (never written on failure).
            PrintErrors(reparsed.Errors, stderr);
            return new AbsorbCoreResult(1, reparsed.Errors, Array.Empty<string>());
        }

        File.WriteAllBytes(file, reparsed.WriteBytes());

        // C7 §7.2 (task019 A3): a grid section is never taken back from the xlsx -- report every
        // one by name, unconditionally, so this stays a reported fact instead of a silent gap.
        // The absorb itself already succeeded (File.WriteAllBytes above), so this does not affect
        // the exit code.
        foreach (string gridName in reparsed.SkippedGridSections)
        {
            stderr.WriteLine($"tsheet absorb: grid section '{gridName}' was not taken back from the xlsx (C7 §7.2); its text is unchanged.");
        }

        // C7 §10.3 (v1.7, R23): a cell the xlsx dropped (measured: LibreOffice does this to an
        // empty-string cell on save) was read back as an empty string, not \N, because the
        // original text already had an empty string there -- report every one by (sheet, column)
        // and count, unconditionally, the same way §7.2's grid sections are above. Never a
        // silent fix, and never affects the exit code.
        foreach (RestoredEmptyStringColumn restored in reparsed.RestoredEmptyStrings)
        {
            stderr.WriteLine($"tsheet absorb: sheet '{restored.Sheet}' column '{restored.Column}': {restored.Count} cell(s) missing from the xlsx were empty strings in the text (C7 §10.3); read back as empty strings, not \\N.");
        }

        // task035 D35 C3: only reached once the data read-back above has already succeeded --
        // a failed absorb never touches the layout file at all.
        ReconcileAndWriteLayout(file, reparsed, xlsxBytes, stderr);

        // ★(依頼 2026-09-24): an edit this save carried that could not be kept (a
        // formula typed into a value column, merged cells, ...) used to be dropped without a word.
        // Said here, never a failure -- the save itself was taken. `open` passes what it already
        // said this session, so the same thing is not repeated on every later save of the same xlsx.
        var newlySaid = new List<string>();
        foreach (NotKeptEdit edit in notKept)
        {
            if (notKeptAlreadySaid is not null && !notKeptAlreadySaid.Add(edit.Key))
            {
                continue;
            }
            stderr.WriteLine($"tsheet absorb: not kept -- {edit.Message}");
            newlySaid.Add(edit.Message);
        }

        return new AbsorbCoreResult(0, Array.Empty<TsheetError>(), reparsed.SkippedGridSections, XlsxReader.ComputeFingerprint(reparsed))
        {
            NotKept = notKept.Select(e => e.Message).ToList(),
            NewlyNotKept = newlySaid,
        };
    }

    /// <summary>task035 D35 C3-C8: writes <c>&lt;file&gt;.c7layout</c>'s new state, but only when
    /// it actually differs from what is already on disk (C6: no write at all -- not even the same
    /// bytes -- means the mtime stays untouched too). Reports every unreadable current-layout line
    /// (C11), how many stale entries were dropped (C7), and a one-line change summary (C8) --
    /// never affects <see cref="AbsorbCore"/>'s own exit code, the same treatment grid-section and
    /// restored-empty-string reporting above already gets.</summary>
    private static void ReconcileAndWriteLayout(string file, TsheetReadResult reparsed, byte[] xlsxBytes, TextWriter stderr)
    {
        string layoutPath = LayoutPaths.SiblingPath(file);
        byte[]? currentLayoutBytes = File.Exists(layoutPath) ? File.ReadAllBytes(layoutPath) : null;

        LayoutReconcileResult result = XlsxReader.ReconcileLayout(reparsed, xlsxBytes, currentLayoutBytes);

        foreach (string unreadable in result.UnreadableLines)
        {
            stderr.WriteLine($"layout: {layoutPath}:{unreadable}");
        }
        if (result.DroppedStaleCount > 0)
        {
            stderr.WriteLine($"layout: {result.DroppedStaleCount} stale entry(ies) in '{layoutPath}' dropped (no longer match a column/row).");
        }

        if (currentLayoutBytes is not null && currentLayoutBytes.AsSpan().SequenceEqual(result.NewBytes))
        {
            return; // C6: byte-identical -- do not even touch the file's mtime.
        }
        if (currentLayoutBytes is null && result.TotalChanges == 0)
        {
            return; // Nothing to say yet; do not create a layout file with nothing in it.
        }

        File.WriteAllBytes(layoutPath, result.NewBytes);
        if (result.TotalChanges > 0)
        {
            string breakdown = string.Join(", ", result.ChangesByCategory.Select(c => $"{c.Category} {c.Count}"));
            stderr.WriteLine($"layout: {result.TotalChanges} change(s) -- {breakdown}");
        }
    }

    /// <summary>task007: generate a sibling xlsx, launch an editor pointed at it, and watch it for
    /// saves, writing each one back through <see cref="AbsorbCore"/> (the same path <see
    /// cref="Absorb"/> uses). Never invents a new write path -- a save is only ever accepted by
    /// re-running the existing generate/absorb machinery.
    ///
    /// ★ task008 item B: the launcher process returning is *not* a stop condition by default --
    /// `xdg-open` and LibreOffice's launch wrapper return almost immediately while the real editor
    /// keeps running as a separate process, so watching until "the launched process exits" would
    /// stop the watch the instant it starts and silently do nothing (success-shaped no-op).
    /// Watching until the launched process exits is opt-in via --until-editor-exits.
    /// ★ D9 is unchanged by task014 (below): none of A/B/D touch what counts as a stop condition.
    ///
    /// ★ task014 B: a save that fails to absorb no longer ends the watch (B1) -- the person is at
    /// the spreadsheet, not the terminal, so a transient mistake must not silently stop every
    /// later, correct save from being absorbed. The failure is still reported every time (on
    /// <paramref name="stderr"/> and, task035 D1/D2, in the status file's own <c>errors</c> field
    /// -- the `&lt;file&gt;.absorb-error.txt` sidecar B2 originally added is gone) and the exit
    /// code (B3) reflects whether a failure was still outstanding when the watch actually
    /// stopped, not whether one ever happened.
    ///
    /// ★ task020 (R16/D22): the default stop conditions are interrupted (SIGINT), --once (first
    /// save), --timeout, and -- new here, and on by default, since R0 item 1 asks for "0 手" to
    /// end -- the editor's own lock file appearing and then disappearing (docs/design.md D22).
    /// ★★ A lock that never appears at all keeps the watch going exactly as before (silence is
    /// never read as "done" -- some editors do not use a lock file). When the lock-based stop
    /// fires, the generated xlsx is deleted (B1) unless the most recent save is still unabsorbed
    /// (B2, checked via <c>hasOutstandingFailure</c> below) -- deleting it then would discard that
    /// edit with no way to recover it, so it is kept and the sidecar says so (B3). This cleanup is
    /// specific to the lock-based stop: --once/--timeout/--until-editor-exits keep their
    /// pre-task020 behavior (the generated xlsx is left in place) unchanged.</summary>
    public static int Open(string[] args, TextWriter stdout, TextWriter stderr, IOpenObserver? observer = null)
    {
        var opts = ArgParser.Parse(args, flags: EditSessionFlags, options: EditSessionOptionNames);
        string file = opts.RequireOnePositional(
            "usage: tsheet open <file> [--editor <cmd>] [--once] [--timeout <seconds>] [--until-editor-exits]");

        // ★(依頼 2026-09-24「Windows のコンテキストメニューから c7 ファイルを新規作成」):
        // Explorer's New menu makes an *empty* file, and the next thing a person does is double-click
        // it -- so an empty book is one still to be written: the same session `tsheet new` starts.
        if (IsBookStillToBeWritten(file))
        {
            return EditSession(file, opts, new CreateSession(XlsxBlankWorkbook.SheetNameFor(file), ImportOptions.None), "open", stdout, stderr, observer);
        }
        return EditSession(file, opts, create: null, "open", stdout, stderr, observer);
    }

    private static readonly string[] EditSessionFlags = ["--once", "--until-editor-exits"];
    private static readonly string[] EditSessionOptionNames = ["--editor", "--timeout"];

    /// <summary>★(依頼 2026-09-24「新規作成して編集に入るコマンドを作って欲しい」→ 選択
    /// 「Excel で見出しから書く」): an empty workbook opens in the editor; the person types a header in
    /// row 1 and rows below it; every save is read the way `import` reads an xlsx it did not make
    /// (same inference, same report, same <c>--key</c>/<c>--header-row</c>/<c>--type</c>) and
    /// written to <c>&lt;file&gt;</c>. After the editor closes, it is an ordinary book: `tsheet open`.</summary>
    public static int New(string[] args, TextWriter stdout, TextWriter stderr, IOpenObserver? observer = null)
    {
        var opts = ArgParser.Parse(args, flags: EditSessionFlags, options: [.. EditSessionOptionNames, "--sheet", .. ImportOptionNames]);
        string file = opts.RequireOnePositional(
            "usage: tsheet new <file.c7> [--sheet <name>] [--key [<sheet>=]<column>[,<column>...]] [--header-row [<sheet>=]<N>] " +
            "[--type [<sheet>.]<column>=<type>] [--editor <cmd>] [--once] [--timeout <seconds>] [--until-editor-exits]");

        if (File.Exists(file) && !IsBookStillToBeWritten(file))
        {
            stderr.WriteLine($"tsheet new: '{file}' already exists -- to edit it: tsheet open {file}");
            return 1;
        }
        string? folder = Path.GetDirectoryName(Path.GetFullPath(file));
        if (folder is null || !Directory.Exists(folder))
        {
            stderr.WriteLine($"tsheet new: the folder for '{file}' does not exist.");
            return 1;
        }

        string sheet = opts.GetOption("--sheet") ?? XlsxBlankWorkbook.SheetNameFor(file);
        if (sheet.Length == 0 || sheet.Length > 31 || sheet.IndexOfAny(['[', ']', ':', '*', '?', '/', '\\', '\t', '\r', '\n']) >= 0)
        {
            throw new CliUsageException($"--sheet '{sheet}' is not a sheet name a spreadsheet accepts (at most 31 characters, none of []:*?/\\).");
        }

        return EditSession(file, opts, new CreateSession(sheet, ParseImportOptions(opts)), "new", stdout, stderr, observer);
    }

    /// <summary>A book with nothing in it yet: an existing file that is empty or only whitespace.</summary>
    private static bool IsBookStillToBeWritten(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > 4096)
            {
                return false;
            }
            string text = Encoding.UTF8.GetString(File.ReadAllBytes(file)).TrimStart('\uFEFF');
            return string.IsNullOrWhiteSpace(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>What a creating session (`new`, or `open` of an empty book) carries: the empty
    /// workbook's sheet name, `import`'s options, and the last report printed (so an unchanged
    /// report is not printed again on every save).</summary>
    private sealed class CreateSession(string sheetName, ImportOptions import)
    {
        public string SheetName { get; } = sheetName;
        public ImportOptions Import { get; } = import;
        public string? LastReport { get; set; }
        public byte[]? BlankWorkbook { get; set; }
        public bool AnySaveFailed { get; set; }
    }

    /// <summary>`open`'s whole watch -- shared by `new` (<paramref name="create"/> set), which differs
    /// only in what the editor starts from (an empty workbook, not one generated from the text) and
    /// in what a save is read as (`import` of the whole workbook, not `absorb` against the text).</summary>
    private static int EditSession(string file, ArgParser opts, CreateSession? create, string command, TextWriter stdout, TextWriter stderr, IOpenObserver? observer)
    {
        string xlsxPathForCleanup = Path.ChangeExtension(file, ".xlsx");
        try
        {
            return EditSessionCore(file, opts, create, command, stdout, stderr, observer);
        }
        finally
        {
            if (create is not null)
            {
                // Nothing was ever saved: the empty workbook is not anyone's work -- remove it (and,
                // when no book came of it, the status file too) however the session ended.
                if (create.BlankWorkbook is { } blank && File.Exists(xlsxPathForCleanup))
                {
                    try
                    {
                        if (ReadXlsxBytesAllowingSharedAccess(xlsxPathForCleanup).AsSpan().SequenceEqual(blank))
                        {
                            TryDeleteFile(xlsxPathForCleanup);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
                if (!File.Exists(file))
                {
                    if (create.AnySaveFailed && File.Exists(xlsxPathForCleanup))
                    {
                        // ★(2026-09-25): something was saved, but no save could be taken -- say
                        // where it is (the status file keeps why), never "nothing was saved".
                        stdout.WriteLine($"tsheet {command}: no save could be taken, so '{file}' was not created -- what was typed is still in '{xlsxPathForCleanup}'.");
                    }
                    else
                    {
                        TryDeleteFile(file + ".tsheet-status.json");
                        stdout.WriteLine($"tsheet {command}: nothing was saved, so '{file}' was not created.");
                    }
                }
            }
        }
    }

    private static int EditSessionCore(string file, ArgParser opts, CreateSession? create, string command, TextWriter stdout, TextWriter stderr, IOpenObserver? observer)
    {
        bool once = opts.HasFlag("--once");
        bool untilEditorExits = opts.HasFlag("--until-editor-exits");

        // ★ task021 A1/A4 (R0 item 6, docs/design.md D23): the status file a host polls instead
        // of parsing stdout/exit codes -- written by default (no flag). Created and cleared of any
        // stale copy as the very first thing `open` does with a known file path, so a status file
        // left behind by an earlier, unrelated `open` session can never be mistaken for this run's
        // state even if this run fails before ever reaching the watch loop below.
        string xlsxPath = Path.ChangeExtension(file, ".xlsx");
        var statusWriter = new OpenStatusWriter(file, xlsxPath);
        statusWriter.DeleteStale();

        // ★ task021 A3/A5: the document is always a full overwrite of "the current state", not a
        // history -- these track what the *last* relevant event was so a later write (e.g. the
        // terminal ended/ended_with_failure one) still carries it forward instead of losing it.
        IReadOnlyList<TsheetError> lastErrors = Array.Empty<TsheetError>();
        IReadOnlyList<string> lastSkippedGridSections = Array.Empty<string>();
        IReadOnlyList<string> lastNotKept = Array.Empty<string>();
        DateTime? lastAbsorbedAtUtc = null;

        // ★(依頼 2026-09-24): what this session has already said was not kept, so a
        // later save of the same xlsx (which still carries it) does not say it again.
        var notKeptAlreadySaid = new HashSet<string>(StringComparer.Ordinal);

        void WriteStatus(OpenStatusState state, int? exitCode, bool xlsxKept = false) =>
            statusWriter.Write(state, lastErrors, lastSkippedGridSections, lastAbsorbedAtUtc, exitCode, xlsxKept, lastNotKept);

        TimeSpan? timeout = null;
        string? timeoutOpt = opts.GetOption("--timeout");
        if (timeoutOpt is not null)
        {
            if (!double.TryParse(timeoutOpt, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) || seconds < 0)
            {
                throw new CliUsageException($"invalid --timeout value '{timeoutOpt}' (expected a non-negative number of seconds).");
            }
            timeout = TimeSpan.FromSeconds(seconds);
        }

        // ★ task024 A1 (docs/design.md D26): --editor, then $TSHEET_EDITOR, then the config file,
        // then auto-detecting a known spreadsheet editor, then the OS's own `.xlsx` file
        // association -- in that order, each tried only when every earlier stage named nothing.
        // ★ task014 A1/A2: whatever command line wins is split the same way a simple shell would;
        // SplitEditorCommand keeps a double-quoted run of text as one token even if it contains
        // spaces, so a quoted Windows install path survives instead of being torn apart by a
        // plain whitespace split. Only the OS-default stage can end with no command at all: there
        // is no Windows equivalent of `xdg-open`, so that stage launches the xlsx through the
        // shell's own file association (UseShellExecute=true) instead of a named program; Linux's
        // `xdg-open` is itself a launchable command, so it still goes through this same path.
        // ★★ task030 A1 (docs/design.md D32, a real field report): auto-detection and the OS
        // default hand back a bare executable path, never quoted, because nothing about them is a
        // command line a person wrote -- unlike --editor/$TSHEET_EDITOR/the config file, which are
        // free to carry arguments. SplitEditorCommand alone cannot tell those two kinds of string
        // apart, so `C:\Program Files\LibreOffice\program\scalc.exe` (the most ordinary Windows
        // install location there is) got torn into `C:\Program` + `Files\...`.
        // ResolveEditorTokensForLaunch fixes this the same way D27's A1 already decides whether
        // `tsheet <file>` means `open`: if the whole resolved string is itself a real file on
        // disk, launch it exactly as given, unsplit and without appending any argument of its own.
        EditorResolution editorResolution = EditorResolver.Resolve(opts.GetOption("--editor"));
        if (editorResolution.ConfigWarning is { } configWarning)
        {
            // ★ A4: named and reported, never silent -- but never fatal either; resolution has
            // already moved on to the next stage by the time this is printed.
            stderr.WriteLine(configWarning);
        }

        bool useShellAssociation = editorResolution.Command is null;
        string editorDescription = editorResolution.Description;

        string[] editorTokens = Array.Empty<string>();
        if (!useShellAssociation)
        {
            editorTokens = ResolveEditorTokensForLaunch(editorResolution.Command!);
            if (editorTokens.Length == 0)
            {
                stderr.WriteLine($"tsheet {command}: --editor command is empty.");
                WriteStatus(OpenStatusState.EndedWithFailure, exitCode: 1);
                return 1;
            }
        }

        // ★★ A5: always said, unconditionally -- the whole point of task024 is that the previous
        // silent default (the OS's `.xlsx` association, which can be a viewer with no way to
        // save) left a person with no way to tell what had even happened.
        stdout.WriteLine($"tsheet {command}: using editor '{editorDescription}' (source: {editorResolution.SourceLabel}).");
        if (editorResolution.ConfigPinLine is { } configPinLine)
        {
            stdout.WriteLine(configPinLine);
        }

        TsheetReadResult? result = null;
        if (create is null)
        {
            result = TsheetReadResult.Read(file);
            if (!result.Ok)
            {
                PrintErrors(result.Errors, stderr);
                // ★ task021 A6: the same structured errors just printed to stderr, not re-flattened.
                lastErrors = result.Errors;
                WriteStatus(OpenStatusState.EndedWithFailure, exitCode: 1);
                return 1;
            }
        }

        // ★ task022 A1/A6 (C7 §10.2 v1.6, D24): this session's own fingerprint lineage --
        // everything this run of `open` has itself produced, starting with the text it opened
        // with -- kept purely in-process (never written to disk, A6: this is not something to
        // persist). A later save's xlsx (always this same generation, embedding this exact
        // fingerprint) is never "an outsider" as long as the text on disk is still something this
        // lineage recognizes; see XlsxReader.CheckFingerprint for what that means precisely.
        var sessionFingerprints = new HashSet<string>(StringComparer.Ordinal);
        if (result is not null)
        {
            sessionFingerprints.Add(XlsxReader.ComputeFingerprint(result));
        }

        // ★ task030 B4 (docs/design.md D32): recorded *before* GenerateToFile can overwrite
        // whatever was already at this path, so a launch failure below can tell "this run's own
        // xlsx" apart from one that predates this run -- only the former is ever removed.
        // ★(依頼 2026-09-24, 実測): a save that failed to absorb leaves the xlsx behind
        // on purpose (task020 B2) -- the edit is still only there -- but opening the same file again
        // used to generate straight over it, throwing that edit away without a word. Move it aside
        // first when it holds anything the text does not.
        // ★(2026-09-24): a creating session has no text to compare with -- whatever xlsx is
        // already there is someone's, so it is always kept aside rather than generated over.
        string? xlsxMovedAside = result is not null
            ? MoveAsideXlsxWithUnabsorbedEdits(file, result, xlsxPath, stderr, observer)
            : MoveAsideXlsx(file, xlsxPath, command,
                $"was already there (to make '{file}' from it instead: tsheet import {xlsxPath} -o {file})", stderr, observer);

        bool xlsxExistedBeforeThisRun = File.Exists(xlsxPath);

        if (result is not null)
        {
            GenerateXlsxWithLayout(result, xlsxPath, file, stderr);
        }
        else
        {
            create!.BlankWorkbook = XlsxBlankWorkbook.Create(create.SheetName);
            File.WriteAllBytes(xlsxPath, create.BlankWorkbook);
            stdout.WriteLine(
                $"tsheet {command}: '{file}' is a new book -- type the column names in row 1 of sheet '{create.SheetName}' " +
                "and the rows below them, then save; each save is read the way 'tsheet import' reads a workbook.");
        }

        WriteStatus(OpenStatusState.Watching, exitCode: null);

        // ★ task020 (R16/D22): a real editor's own lock file, sitting next to the xlsx it has
        // open -- LibreOffice and Excel each use a different name for it, so both are watched.
        // This is *not* the launched process exiting (task008 item B already established that a
        // launcher like xdg-open returns almost immediately while the real editor keeps running
        // untracked); the lock file names the open document, not a process.
        string xlsxDirectory = Path.GetDirectoryName(xlsxPath) is { Length: > 0 } dir ? dir : ".";
        string xlsxFileName = Path.GetFileName(xlsxPath);
        string libreOfficeLockPath = Path.Combine(xlsxDirectory, $".~lock.{xlsxFileName}#");
        string excelLockPath = Path.Combine(xlsxDirectory, $"~${xlsxFileName}");

        // ★ Snapshot the just-generated xlsx *before* the editor can touch it: a fast editor
        // (real or fake) could save and exit before this method gets to read a baseline, and a
        // baseline taken after that point would never see the change as a change at all.
        // ★ task014 D1: read with the widest share flags a reader can ask for, not the default
        // (Access=Read, Share=Read) -- on Windows this is what could let `open` read an xlsx a
        // real editor still has open, instead of treating every such read as "not a real save
        // yet" (R8's hypothesis; see docs/research/task014-eval.md for what was and was not
        // measurable from this Linux environment).
        byte[] baseline = ReadXlsxBytesAllowingSharedAccess(xlsxPath);

        var psi = useShellAssociation
            ? new ProcessStartInfo { FileName = xlsxPath, UseShellExecute = true }
            : new ProcessStartInfo { FileName = editorTokens[0], UseShellExecute = false };
        if (!useShellAssociation)
        {
            for (int i = 1; i < editorTokens.Length; i++)
            {
                psi.ArgumentList.Add(editorTokens[i]);
            }
            psi.ArgumentList.Add(xlsxPath);
        }

        Process editorProcess;
        try
        {
            editorProcess = Process.Start(psi)
                ?? throw new InvalidOperationException("the operating system did not start a process.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // ★ Do not silently keep watching when the editor never launched at all.
            stderr.WriteLine($"tsheet {command}: failed to launch editor '{editorDescription}': {ex.Message}");

            // ★★ task030 B1-B5 (docs/design.md D32, the admiral's own field report: a launch
            // failure here left both the generated xlsx and the "watching" status file WriteStatus
            // wrote above sitting next to the .c7 with nothing left to explain them). The watch
            // loop below never even started, so nothing this run created was ever absorbed (B3) --
            // clean it up instead of writing another status file over the one being removed (B6:
            // the exit code and the stderr line above are still how this failure is reported; nothing
            // about that changes here).
            IReadOnlyList<string> removedPaths = CleanupAfterEditorLaunchFailure(
                xlsxPath, xlsxExistedBeforeThisRun, statusWriter.Path, everAbsorbed: lastAbsorbedAtUtc is not null);
            foreach (string removedPath in removedPaths)
            {
                // B5: said, never silent.
                stderr.WriteLine($"tsheet {command}: removed '{removedPath}' -- nothing was absorbed.");
            }

            // ★(2026-09-24): nothing happened in this run, so the xlsx moved aside above goes
            // back to its own name -- the folder is left exactly as this run found it (task030 B4).
            if (xlsxMovedAside is not null && !File.Exists(xlsxPath))
            {
                try
                {
                    File.Move(xlsxMovedAside, xlsxPath);
                    stderr.WriteLine($"tsheet {command}: put '{xlsxMovedAside}' back as '{xlsxPath}'.");
                }
                catch (Exception moveBack) when (moveBack is IOException or UnauthorizedAccessException)
                {
                }
            }
            return 1;
        }

        stdout.WriteLine($"wrote '{xlsxPath}'; watching for saves (editor: {editorDescription})...");

        var stopwatch = Stopwatch.StartNew();

        // ★ SIGINT is a stop condition, not an error: exit 0 quietly, without writing a
        // half-processed file. Cancel = true suppresses the runtime's default terminate-the-process
        // behavior so the loop below gets to observe the flag and return normally instead.
        // ★ D9 is unchanged: SIGINT still exits 0 unconditionally, even with a failure outstanding
        // -- task014 did not touch what D9 already decided about interruption.
        bool interrupted = false;
        using PosixSignalRegistration sigintRegistration = PosixSignalRegistration.Create(PosixSignal.SIGINT, ctx =>
        {
            ctx.Cancel = true;
            Volatile.Write(ref interrupted, true);
        });

        // ★ task014 B3: tracks whether the *most recently attempted* absorb is unresolved, so the
        // exit code reflects "did we stop with a failure still outstanding" -- recovering via a
        // later successful save clears this back to false, so it is not "did any failure ever
        // happen during this run".
        bool hasOutstandingFailure = false;

        // ★ task020 A2/D22: only a lock file that *was* observed present and then disappeared (and,
        // since 2026-09-25, stayed gone for LockGoneGrace)
        // counts as "the editor closed" -- an editor that never uses a lock file at all must not
        // be mistaken for one that closed instantly (★★ silence is never read as "done").
        bool lockHasAppeared = false;
        // ★(2026-09-25): when the lock was last seen gone after having been there -- it
        // has to stay gone for LockGoneGrace before that means "closed" (a save rewrites it).
        TimeSpan? lockGoneSince = null;

        // ★ task014 D2: counts how long the xlsx has been continuously unreadable so a genuine
        // "still can't open it" condition gets reported instead of retrying in total silence
        // forever -- but still keeps retrying either way (an exclusive lock can and does clear).
        DateTime? ioFailureStreakStartUtc = null;
        bool reportedLongIoFailure = false;

        // ★ task024 B1/B2 (docs/design.md D26 item 4): true once *anything* has happened that
        // shows a real editor is actually attached -- a save (successful or not; even a failed
        // absorb proves something wrote to the xlsx) or the editor's own lock file appearing.
        // While this stays false past NoActivityWarnThreshold, `open` says so once on stderr and
        // then keeps watching exactly as before (never a stop condition by itself).
        bool anyActivityObserved = false;
        bool warnedNoActivity = false;

        // ★(2026-09-25): the xlsx bytes whose taking last failed with an error, and since when
        // -- see FailingSaveThreshold. Cleared by any other outcome.
        byte[]? failingSave = null;
        TimeSpan failingSince = TimeSpan.Zero;

        while (true)
        {
            Thread.Sleep(25);

            if (Volatile.Read(ref interrupted))
            {
                WriteStatus(OpenStatusState.Ended, exitCode: 0);
                return 0;
            }

            // ★(依頼 2026-09-25): null while the xlsx cannot be read. Such a tick used to
            // end right here (`continue`), so neither the editor closing nor --timeout was ever seen for
            // as long as it lasted -- now only the save handling below is skipped.
            byte[]? current;
            try
            {
                current = ReadXlsxBytesAllowingSharedAccess(xlsxPath);
                ioFailureStreakStartUtc = null;
                reportedLongIoFailure = false;
            }
            catch (IOException)
            {
                // the editor is mid-write (or holding the file open); try again next tick instead
                // of treating this as "no change yet" -- but do not do this in total silence
                // forever (task014 D2): "still mid-write" and "genuinely stuck" look identical
                // from a single retry.
                ioFailureStreakStartUtc ??= DateTime.UtcNow;
                if (!reportedLongIoFailure && DateTime.UtcNow - ioFailureStreakStartUtc.Value >= IoRetryReportThreshold)
                {
                    reportedLongIoFailure = true;
                    string unreadable =
                        $"tsheet {command}: still unable to read '{xlsxPath}' after {IoRetryReportThreshold.TotalSeconds:0}s " +
                        "(it may be held open exclusively by another program); will keep retrying.";
                    stderr.WriteLine(unreadable);
                    // ★(2026-09-25): the double-click build has no stderr to say it on.
                    observer?.StillWatching(file, unreadable);
                }
                current = null;
            }

            if (current is not null && !current.AsSpan().SequenceEqual(baseline))
            {
                // ★ task024 B1: something changed the xlsx -- an editor is attached, whether or
                // not the save below turns out to absorb cleanly.
                anyActivityObserved = true;

                // ★ task014 B1/B2: capture what AbsorbCore would have printed instead of handing
                // it `stderr` directly, so the exact same text can also be written to the sidecar
                // file below -- the person watching the spreadsheet, not the terminal, is the
                // intended audience for that file.
                var absorbOutput = new StringWriter();
                AbsorbCoreResult absorbResult;
                try
                {
                    absorbResult = create is null
                        ? AbsorbCore(file, current, absorbOutput, sessionFingerprints: sessionFingerprints, notKeptAlreadySaid: notKeptAlreadySaid)
                        : CreateFromSave(file, xlsxPath, current, create, stdout, absorbOutput, notKeptAlreadySaid);
                }
                catch (Exception ex)
                {
                    // the xlsx file was only partially written (e.g. mid zip-rewrite) when we
                    // read it; not a real save yet, so retry instead of failing the watch.
                    // ★(依頼 2026-09-25): ... but not forever, and not in silence --
                    // the same bytes still failing after FailingSaveThreshold are a finished save.
                    if (failingSave is null || !current.AsSpan().SequenceEqual(failingSave))
                    {
                        failingSave = current;
                        failingSince = stopwatch.Elapsed;
                    }
                    if (stopwatch.Elapsed - failingSince < FailingSaveThreshold)
                    {
                        continue;
                    }
                    failingSave = null;

                    string failed =
                        $"tsheet {command}: taking this save of '{xlsxPath}' kept failing with an error for " +
                        $"{FailingSaveThreshold.TotalSeconds:0}s, so it was not taken -- '{file}' may not have it (or only part of it), " +
                        "and the spreadsheet is kept. If the error below does not say what to do, it is most likely a defect in tsheet, " +
                        "not in the edit -- please report it as it is.\n" +
                        absorbOutput + ex + "\n";
                    stderr.Write(failed);
                    hasOutstandingFailure = true;
                    baseline = current;
                    lastErrors = [new TsheetError(Path.GetFileName(file), null, null, null, TsheetErrorKind.Contract,
                        $"taking the save failed with an error inside tsheet: {ex.GetType().Name}: {ex.Message}")];
                    lastSkippedGridSections = Array.Empty<string>();
                    lastNotKept = Array.Empty<string>();
                    WriteStatus(OpenStatusState.Failed, exitCode: null);
                    create?.AnySaveFailed = true;
                    observer?.SaveFailedWithAnError(file, failed);
                    continue;
                }
                failingSave = null;
                int absorbExit = absorbResult.ExitCode;

                string absorbMessage = absorbOutput.ToString();
                if (absorbMessage.Length > 0)
                {
                    stderr.Write(absorbMessage);
                }

                if (absorbExit != 0)
                {
                    // ★★ task014 B1: keep watching -- do NOT return -- so the next correct save
                    // still gets absorbed. ★ B2 (task035 D1/D2): the failure trail outside the
                    // terminal is now the status file's own `errors` field (lastErrors below),
                    // not a `.absorb-error.txt` sidecar -- TsheetError already carries every field
                    // the sidecar's plain text did (R7), so nothing here is lost, only unflattened.
                    hasOutstandingFailure = true;
                    baseline = current;
                    // ★ task021 A6: this failed attempt's own errors -- with location intact --
                    // are what a host reads instead of re-parsing `absorbMessage`'s text.
                    lastErrors = absorbResult.Errors;
                    lastSkippedGridSections = Array.Empty<string>();
                    lastNotKept = Array.Empty<string>();
                    WriteStatus(OpenStatusState.Failed, exitCode: null);
                    create?.AnySaveFailed = true;
                    // ★(依頼 2026-09-24): said now, while the person is still at the
                    // spreadsheet -- not only when the editor is finally closed.
                    observer?.SaveNotTaken(file, absorbMessage);
                    continue;
                }

                if (hasOutstandingFailure)
                {
                    // ★ task014 B2/B3: a later correct save recovers -- the exit code (below)
                    // stops reflecting the earlier, now-resolved failure.
                    hasOutstandingFailure = false;
                }

                // ★ task022 A1: this save's own absorbed text joins the lineage -- so the *next*
                // save (still against this same generation's xlsx, still embedding the original
                // fingerprint) is recognized too, however many saves this session goes on to make.
                if (absorbResult.AbsorbedFingerprint is { } absorbedFingerprint)
                {
                    sessionFingerprints.Add(absorbedFingerprint);
                }

                lastErrors = Array.Empty<TsheetError>();
                lastSkippedGridSections = absorbResult.SkippedGridSections;
                lastNotKept = absorbResult.NotKept;
                lastAbsorbedAtUtc = DateTime.UtcNow;
                WriteStatus(OpenStatusState.Absorbed, exitCode: null);
                if (absorbResult.NewlyNotKept.Count > 0)
                {
                    observer?.EditsNotKept(file, absorbResult.NewlyNotKept);
                }

                if (once)
                {
                    WriteStatus(OpenStatusState.Ended, exitCode: 0);
                    return 0;
                }

                baseline = current;
                continue;
            }

            // ★ task020 A1/A3/D22: checked every tick, unconditionally -- this is the new default
            // way `open` ends (R16/R0 item 1: "0 手"), not an opt-in like --until-editor-exits.
            // Placed after the save-handling block above so a save landing in the very same tick
            // the lock disappears is still absorbed first (a real editor writes its content, then
            // releases the lock -- never the other way around).
            bool lockPresent = File.Exists(libreOfficeLockPath) || File.Exists(excelLockPath);
            if (lockPresent)
            {
                lockHasAppeared = true;
                lockGoneSince = null;
                anyActivityObserved = true; // task024 B1: the editor's own lock file is activity.
            }
            else if (lockHasAppeared)
            {
                lockGoneSince ??= stopwatch.Elapsed;
            }

            // ★(2026-09-25): an xlsx that has been unreadable for a while (already said above)
            // may hold a save that was never taken -- no way to tell -- so an end while it is still
            // unreadable is a failure, and the xlsx is left as it is. A single unreadable tick (a save
            // swapping files in) just waits for the next one.
            bool xlsxStuckUnreadable = current is null && reportedLongIoFailure;

            if (lockGoneSince is { } goneSince && stopwatch.Elapsed - goneSince >= LockGoneGrace
                && (current is not null || xlsxStuckUnreadable))
            {
                if (xlsxStuckUnreadable)
                {
                    bool xlsxThere = File.Exists(xlsxPath);
                    stderr.WriteLine(xlsxThere
                        ? $"tsheet {command}: the editor was closed while '{xlsxPath}' still could not be read -- left it as it is " +
                          "(whether it holds a save that was not taken cannot be told)."
                        : $"tsheet {command}: the editor was closed, and '{xlsxPath}' is gone -- anything saved after it went missing was not taken.");
                    WriteStatus(OpenStatusState.EndedWithFailure, exitCode: 1, xlsxKept: xlsxThere);
                    return 1;
                }

                if (hasOutstandingFailure)
                {
                    // ★★ task020 B2, the load-bearing case: an edit that never made it into <file>
                    // is still sitting only in the xlsx -- deleting it here would throw that edit
                    // away with no way to get it back, so it is kept.
                    // ★ B3 (task035 D1/D2): said on stderr, and -- since the sidecar this used to
                    // also be appended to is gone -- recorded in the status file's own
                    // `xlsx_kept` field instead, so a host polling the file (not the terminal)
                    // still learns the fact, not just prose only a person reading stderr would see.
                    string keptNote =
                        $"tsheet {command}: kept '{xlsxPath}' -- the last save above failed to absorb, " +
                        "so deleting it would have thrown that edit away.\n";
                    stderr.Write(keptNote);
                    // ★ task021 A5: the lock disappearing is what ends `open` here (D22) -- the
                    // status file's exit_code must reflect that this is the *real* end, not just
                    // another "failed" tick like the one written above.
                    WriteStatus(OpenStatusState.EndedWithFailure, exitCode: 1, xlsxKept: true);
                    return 1;
                }

                // ★ task020 B1: every save that ever arrived was absorbed into <file>, so nothing
                // is left in the xlsx that <file> does not already have -- remove it (R0 item 4: a
                // leftover xlsx invites a stray edit into a file `open` is no longer watching).
                TryDeleteFile(xlsxPath);
                WriteStatus(OpenStatusState.Ended, exitCode: 0);
                return 0;
            }

            // ★★ task024 B1/B2 (docs/design.md D26 item 4): said once, then watching continues
            // exactly as before -- silence must never be mistaken for "done" (the same principle
            // D22 already applies to the lock file itself), and a person may simply be slow to
            // open their editor, so this must not end the watch on its own.
            if (!anyActivityObserved && !warnedNoActivity && stopwatch.Elapsed >= NoActivityWarnThreshold)
            {
                warnedNoActivity = true;
                string noActivity =
                    $"tsheet {command}: no save or editor lock file seen after {NoActivityWarnThreshold.TotalSeconds:0}s of " +
                    $"watching -- '{editorDescription}' (source: {editorResolution.SourceLabel}) may not be a program " +
                    "you can edit the sheet with. To use a different one: pass --editor <cmd>, set $TSHEET_EDITOR, or " +
                    $"add {{\"editor\": \"<path-to-your-editor>\"}} to '{EditorConfigFile.GetPath()}'.";
                stderr.WriteLine(noActivity);
                // ★(2026-09-25): the double-click build has no stderr to say it on.
                observer?.StillWatching(file, noActivity);
            }

            if (timeout is { } to && stopwatch.Elapsed >= to)
            {
                // ★ A save never arrived within --timeout; that is not an error (C7 tooling never
                // invents a write from silence). ★ task014 B3: exit 1 only if a failure is still
                // outstanding -- a timeout after a successful recovery is still success.
                int exitCode = hasOutstandingFailure || xlsxStuckUnreadable ? 1 : 0;
                WriteStatus(exitCode != 0 ? OpenStatusState.EndedWithFailure : OpenStatusState.Ended, exitCode);
                return exitCode;
            }

            if (untilEditorExits && editorProcess.HasExited)
            {
                // ★ Only checked when --until-editor-exits was given explicitly (task008 item B):
                // for a launcher like xdg-open, this process having exited says nothing about
                // whether the real editor is still open, so it is not a stop condition by default.
                int exitCode = hasOutstandingFailure || xlsxStuckUnreadable ? 1 : 0;
                WriteStatus(exitCode != 0 ? OpenStatusState.EndedWithFailure : OpenStatusState.Ended, exitCode);
                return exitCode;
            }
        }
    }

    public static int Split(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ArgParser.Parse(args, flags: [], options: ["-d"]);
        string file = opts.RequireOnePositional("usage: tsheet split <file> -d <dir>");
        string dir = opts.GetOption("-d") ?? throw new CliUsageException("missing required option -d <dir>.");

        TsheetReadResult result = TsheetReadResult.Read(file);
        if (!result.Ok)
        {
            PrintErrors(result.Errors, stderr);
            return 1;
        }

        Directory.CreateDirectory(dir);

        // C7 §5.1 (v1.3, D12): a section can still be independently *parsed* on its own, but a
        // formula that references another section makes it no longer independently *evaluable* --
        // the contract's explicit trade-off for allowing cross-section references at all. `split`
        // hands out exactly this kind of one-section-per-file form, so it must say so rather than
        // silently handing out a file nobody can evaluate alone (task012 B1). This does not fail
        // the split (B2): the fact is reported, not treated as an error.
        var tablesWithCrossSectionFormula = new HashSet<string>(StringComparer.Ordinal);
        foreach (TsheetSheet sheet in result.Sheets)
        {
            if (sheet.Columns.Any(c => c.IsFormula && FormulaScopeValidator.ReferencesOtherSection(c.Formula!, sheet.Name)))
            {
                tablesWithCrossSectionFormula.Add(sheet.Name);
            }
        }
        var exceptionsWithCrossSectionFormula = new HashSet<string>(StringComparer.Ordinal);
        foreach (TsheetExceptionSection exceptions in result.ExceptionSections)
        {
            if (exceptions.Entries.Any(e => e.Formula is not null && FormulaScopeValidator.ReferencesOtherSection(e.Formula, exceptions.TargetSheet)))
            {
                exceptionsWithCrossSectionFormula.Add(exceptions.TargetSheet);
            }
        }

        IReadOnlyList<TsheetSection> sections = result.Sections;
        int width = Math.Max(4, sections.Count.ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
        var notEvaluableAlone = new List<string>();
        for (int i = 0; i < sections.Count; i++)
        {
            string index = i.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width, '0');
            string name = $"{index}-{SanitizeForFileName(sections[i].Sheet)}.c7";
            File.WriteAllText(Path.Combine(dir, name), sections[i].Text, Utf8NoBom);

            // A table section and its own exceptions section (C7 §7.1) share the same `sheet:`
            // name but land in two different files -- only the one whose own text actually holds
            // the cross-referencing formula is flagged, distinguished the same way a reader would:
            // by which front matter the file actually carries.
            bool isExceptionsFile = sections[i].Text.Contains("\nmode: exceptions\n", StringComparison.Ordinal);
            bool flagged = isExceptionsFile
                ? exceptionsWithCrossSectionFormula.Contains(sections[i].Sheet)
                : tablesWithCrossSectionFormula.Contains(sections[i].Sheet);
            if (flagged)
            {
                notEvaluableAlone.Add(name);
            }
        }

        stdout.WriteLine($"wrote {sections.Count} section(s) to '{dir}'.");
        if (notEvaluableAlone.Count > 0)
        {
            stdout.WriteLine();
            stdout.WriteLine("cannot be evaluated alone (formula references another section, C7 section 5.1):");
            foreach (string name in notEvaluableAlone)
            {
                stdout.WriteLine($"  {name}");
            }
        }
        return 0;
    }

    public static int Join(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ArgParser.Parse(args, flags: [], options: ["-o"]);
        string dir = opts.RequireOnePositional("usage: tsheet join <dir> -o <file>");
        string outFile = opts.GetOption("-o") ?? throw new CliUsageException("missing required option -o <file>.");

        string[] files = Directory.GetFiles(dir).OrderBy(f => f, StringComparer.Ordinal).ToArray();
        if (files.Length == 0)
        {
            throw new CliUsageException($"'{dir}' has no section files to join.");
        }

        using (var output = new FileStream(outFile, FileMode.Create, FileAccess.Write))
        {
            foreach (string f in files)
            {
                byte[] bytes = File.ReadAllBytes(f);
                output.Write(bytes, 0, bytes.Length);
            }
        }

        stdout.WriteLine($"joined {files.Length} section(s) into '{outFile}'.");
        return 0;
    }

    public static int Diff(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ArgParser.Parse(args, flags: ["--exit-code"], options: []);
        IReadOnlyList<string> files = opts.RequirePositionals(2, "usage: tsheet diff <a> <b> [--exit-code]");
        bool exitCodeOnDiff = opts.HasFlag("--exit-code");

        TsheetReadResult a = TsheetReadResult.Read(files[0]);
        if (!a.Ok)
        {
            PrintErrors(a.Errors, stderr);
            return 1;
        }
        TsheetReadResult b = TsheetReadResult.Read(files[1]);
        if (!b.Ok)
        {
            PrintErrors(b.Errors, stderr);
            return 1;
        }

        DocumentDiff diff = TableDiff.Compute(a, b);
        if (!diff.HasDifferences)
        {
            stdout.WriteLine("no differences.");
            return 0;
        }

        foreach (DiffEntry entry in diff.Entries)
        {
            stdout.WriteLine($"{entry.Sheet}: {entry.Description}");
        }

        return exitCodeOnDiff ? 1 : 0;
    }

    public static int Merge(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var opts = ArgParser.Parse(args, flags: [], options: ["-o"]);
        IReadOnlyList<string> files = opts.RequirePositionals(3, "usage: tsheet merge <base> <ours> <theirs> -o <out>");
        string outPath = opts.GetOption("-o") ?? throw new CliUsageException("missing required option -o <out>.");

        // ★(利用者の報告 R24, 2026-09-26): as a git merge driver, <out> is %A -- git's copy
        // of ours -- and whatever is left there is what the person finds in their working tree. So
        // <out> is always written: the merge on success, and otherwise the merge as far as it went
        // with what could not be merged marked, under a first section that no reader accepts.
        // (Before, nothing was written on a conflict: %A stayed ours, a valid book, and theirs was gone.)
        byte[] baseBytes = File.ReadAllBytes(files[0]);
        byte[] oursBytes = File.ReadAllBytes(files[1]);
        byte[] theirsBytes = File.ReadAllBytes(files[2]);

        // git hands a merge driver an empty base when the file was added on both sides.
        TsheetReadResult? baseDoc = IsBlank(baseBytes) ? null : TsheetReadResult.ReadBytes(baseBytes);
        TsheetReadResult ours = TsheetReadResult.ReadBytes(oursBytes);
        TsheetReadResult theirs = TsheetReadResult.ReadBytes(theirsBytes);

        var unreadable = new List<MergeConflict>();
        foreach ((string side, TsheetReadResult? doc) in new[] { ("base", baseDoc), ("ours", ours), ("theirs", theirs) })
        {
            if (doc is { Ok: false })
            {
                PrintErrors(doc.Errors, stderr);
                unreadable.Add(new MergeConflict("(file)", null, null,
                    $"{side} is not a valid book ({doc.Errors.Count} error(s), the first: {doc.Errors[0].Message}), so the versions cannot be compared."));
            }
        }

        MergeResult result = unreadable.Count > 0
            ? TableMerge.Unmergeable(Encoding.UTF8.GetString(oursBytes), Encoding.UTF8.GetString(theirsBytes), unreadable)
            : TableMerge.ThreeWay(baseDoc, ours, theirs);
        if (result.Ok)
        {
            File.WriteAllBytes(outPath, result.MergedBytes!);
            stdout.WriteLine($"wrote '{outPath}'.");
            return 0;
        }

        // C7 tooling's "衝突は失敗にする、黙って片方を採らない": every conflict is printed, and exit 1.
        foreach (MergeConflict conflict in result.Conflicts)
        {
            string loc = conflict.RowKey is { } row
                ? $"{conflict.Sheet}[{row}]" + (conflict.Column is { } col ? $".{col}" : "")
                : conflict.Sheet;
            stderr.WriteLine($"conflict: {loc}: {conflict.Description}");
        }
        File.WriteAllBytes(outPath, result.MarkedBytes!);
        stderr.WriteLine(
            $"tsheet merge: wrote '{outPath}' with what could not be merged marked (<<<<<<< ours / ======= / >>>>>>> theirs). " +
            "It does not read as a book until that is resolved and its first section is deleted -- that section says how.");
        return 1;
    }

    private static bool IsBlank(byte[] bytes) => bytes.All(b => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n');

    private static void PrintErrors(IReadOnlyList<TsheetError> errors, TextWriter stderr)
    {
        foreach (TsheetError error in errors)
        {
            stderr.WriteLine(error.ToString());
        }
    }

    /// <summary>task014 D1/D8: reads an xlsx's bytes with the widest share flags a reader can
    /// request (<see cref="FileShare.ReadWrite"/> | <see cref="FileShare.Delete"/>) instead of
    /// <see cref="File.ReadAllBytes(string)"/>'s default (<c>Access=Read, Share=Read</c>) --
    /// requesting only <c>Share=Read</c> is what could produce a sharing violation against a
    /// program that has the file open for writing while still allowing others to read it (the R8
    /// hypothesis: Excel holding the workbook open denies a plain read attempt). Measured on this
    /// Linux environment (spikes/task014-eval, docs/research/task014-eval.md): .NET's Unix
    /// FileStream does not enforce Windows' fine-grained share-compatibility matrix at all --
    /// either this read already succeeds regardless of which FileShare it requests (any share
    /// other than <see cref="FileShare.None"/> on the writer's side), or the writer holds
    /// <see cref="FileShare.None"/> and every reader fails regardless of its own requested share.
    /// This method therefore cannot be shown to fix anything on Linux; it also cannot be shown to
    /// regress anything here, and the hypothesized Windows sharing violation cannot be verified at
    /// all without real Windows/Excel (neither is available in this environment).</summary>
    /// <summary>★(依頼 2026-09-24): renames an xlsx already sitting where `open` is
    /// about to generate, when reading it back against the current text would fail or would change
    /// the text -- it holds something the text does not have: a save that could not be taken (the
    /// case this is for), or an xlsx tsheet did not generate from this text at all (e.g. the one it
    /// was imported from -- which used to be generated over just the same). One that reads back to
    /// exactly the current text is generated over, as before. One that cannot be opened for reading
    /// (still held by an editor) is left alone: generation then fails or succeeds as it did before.
    /// Returns the new name, or null when nothing was moved.</summary>
    private static string? MoveAsideXlsxWithUnabsorbedEdits(string file, TsheetReadResult current, string xlsxPath, TextWriter stderr, IOpenObserver? observer)
    {
        if (!File.Exists(xlsxPath))
        {
            return null;
        }

        byte[] existing;
        try
        {
            existing = ReadXlsxBytesAllowingSharedAccess(xlsxPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        bool holdsSomethingElse;
        try
        {
            TsheetReadResult readBack = XlsxReader.ReadBack(current, existing);
            holdsSomethingElse = !readBack.Ok || !readBack.WriteBytes().AsSpan().SequenceEqual(current.WriteBytes());
        }
        catch (Exception)
        {
            holdsSomethingElse = true; // not even readable as an xlsx -- keep it rather than guess.
        }
        if (!holdsSomethingElse)
        {
            return null;
        }

        return MoveAsideXlsx(file, xlsxPath, "open",
            $"holds something that is not in '{file}' (most likely edits from an earlier save that could not be taken)", stderr, observer);
    }

    /// <summary>Renames <paramref name="xlsxPath"/> to <c>&lt;name&gt;.kept-&lt;date&gt;.xlsx</c> and
    /// says so (<paramref name="why"/> completes "'&lt;xlsx&gt;' ..."). Null when there was nothing to
    /// move or it could not be moved.</summary>
    private static string? MoveAsideXlsx(string file, string xlsxPath, string command, string why, TextWriter stderr, IOpenObserver? observer)
    {
        if (!File.Exists(xlsxPath))
        {
            return null;
        }
        string dir = Path.GetDirectoryName(xlsxPath) is { Length: > 0 } d ? d : ".";
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string movedTo = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(xlsxPath)}.kept-{stamp}.xlsx");
        for (int n = 2; File.Exists(movedTo); n++)
        {
            movedTo = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(xlsxPath)}.kept-{stamp}-{n}.xlsx");
        }
        try
        {
            File.Move(xlsxPath, movedTo);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        stderr.WriteLine($"tsheet {command}: '{xlsxPath}' {why}; kept it as '{movedTo}' instead of generating over it.");
        observer?.XlsxMovedAside(file, movedTo);
        return movedTo;
    }

    /// <summary>A creating session's save: the whole workbook read the way `import` reads one,
    /// written to <paramref name="file"/> (replacing what the previous save of this same session
    /// wrote). The report goes to <paramref name="stdout"/> when it differs from the last one
    /// printed; what could not be carried over is handed back as not kept, each said once.</summary>
    private static AbsorbCoreResult CreateFromSave(string file, string xlsxPath, byte[] xlsxBytes, CreateSession create, TextWriter stdout, TextWriter stderr, ISet<string> notKeptAlreadySaid)
    {
        var report = new StringWriter();
        var errors = new StringWriter();
        ImportCoreResult imported = ImportCore(xlsxBytes, xlsxPath, file, create.Import, reportDetail: false, reportPath: null, report, errors);
        stderr.Write(errors.ToString());
        if (imported.ExitCode != 0)
        {
            return new AbsorbCoreResult(1,
                [new TsheetError(Path.GetFileName(file), null, null, null, TsheetErrorKind.Contract, errors.ToString().Trim())],
                Array.Empty<string>());
        }

        string reportText = report.ToString();
        if (!string.Equals(reportText, create.LastReport, StringComparison.Ordinal))
        {
            stdout.Write(reportText);
            create.LastReport = reportText;
        }

        List<string> notKept = (imported.Report?.Losses ?? Array.Empty<ImportLoss>())
            .Select(l => $"sheet '{l.Sheet}'{(l.Location is null ? "" : $" ({l.Location})")}: {l.Detail}" + (l.NextStep is null ? "" : $" -- {l.NextStep}"))
            .ToList();
        return new AbsorbCoreResult(0, Array.Empty<TsheetError>(), Array.Empty<string>())
        {
            NotKept = notKept,
            NewlyNotKept = notKept.Where(notKeptAlreadySaid.Add).ToList(),
        };
    }

    private static byte[] ReadXlsxBytesAllowingSharedAccess(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>Deletes <paramref name="path"/> if it exists; used for the task014 B2 sidecar
    /// error file, which is best-effort bookkeeping (not part of the C7 contract) -- a failure to
    /// remove a stale copy of it must not itself fail the command.</summary>
    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>task030 A1/A2/A3 (docs/design.md D32): the single call site every one of the five
    /// editor-resolution stages funnels through -- a resolved string that is, as a whole, a real
    /// file on disk (the same judgment <c>CliApp</c> uses for D27's A1: "実在するファイルか") is
    /// launched exactly as given, unsplit; anything else is a command line meant to carry
    /// arguments (--editor/$TSHEET_EDITOR/the config file all allow this) and still goes through
    /// <see cref="SplitEditorCommand"/> exactly as before.</summary>
    internal static string[] ResolveEditorTokensForLaunch(string command) =>
        File.Exists(command) ? [command] : SplitEditorCommand(command);

    /// <summary>task030 B1/B2/B3/B4 (docs/design.md D32): called only once, from the catch around
    /// the one <see cref="Process.Start(ProcessStartInfo)"/> in <see cref="Open"/> -- at that
    /// point the watch loop has never run, so <paramref name="everAbsorbed"/> is always <c>false</c>
    /// there today; it is still a parameter (rather than baked in) so this guard -- "once anything
    /// has ever been absorbed, keep both, the same D22 line already draws" -- is exercised
    /// directly and is not merely assumed to hold. Returns exactly the paths it removed, in the
    /// order removed, so the caller can report them (B5) without duplicating this decision.</summary>
    internal static IReadOnlyList<string> CleanupAfterEditorLaunchFailure(
        string xlsxPath, bool xlsxExistedBeforeThisRun, string statusFilePath, bool everAbsorbed)
    {
        if (everAbsorbed)
        {
            return Array.Empty<string>();
        }

        var removed = new List<string>();
        // B4: only this run's own xlsx -- one that predates this run is left alone even though
        // GenerateToFile already overwrote its bytes earlier in this same run.
        if (!xlsxExistedBeforeThisRun && File.Exists(xlsxPath))
        {
            TryDeleteFile(xlsxPath);
            removed.Add(xlsxPath);
        }
        if (File.Exists(statusFilePath))
        {
            TryDeleteFile(statusFilePath);
            removed.Add(statusFilePath);
        }
        return removed;
    }

    /// <summary>task014 A2: splits an <c>--editor</c>/<c>TSHEET_EDITOR</c> command line into a
    /// program plus its arguments, the way a simple shell would -- tokens are whitespace-separated
    /// except that a double-quoted run of text (quotes stripped from the result) is kept as one
    /// token even if it contains spaces. This exists because a plain whitespace
    /// <c>string.Split</c> tears a quoted path like
    /// <c>"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE"</c> into multiple bogus
    /// tokens; quoting lets the path survive, and any arguments after the closing quote still
    /// become their own tokens (<c>"C:\...\EXCEL.EXE" /n</c> is two tokens).</summary>
    private static string[] SplitEditorCommand(string command)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        bool hasToken = false;

        foreach (char c in command)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }
            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }
            current.Append(c);
            hasToken = true;
        }
        if (hasToken)
        {
            tokens.Add(current.ToString());
        }
        return tokens.ToArray();
    }

    /// <summary>Split's file naming is not part of the C7 contract (only the section text is);
    /// this only has to keep names valid across common filesystems. C7 §3.3 already forbids tab,
    /// newline, and backslash in a sheet name, so only the handful of characters invalid on
    /// Windows/POSIX paths remain to strip.</summary>
    private static string SanitizeForFileName(string sheet)
    {
        var sb = new StringBuilder(sheet.Length);
        foreach (char c in sheet)
        {
            sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        }
        return sb.Length == 0 ? "_" : sb.ToString();
    }
}
