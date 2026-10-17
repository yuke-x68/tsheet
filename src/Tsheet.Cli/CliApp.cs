namespace Tsheet.Cli;

/// <summary>
/// The <c>tsheet</c> CLI's entry point (task006a). Every command here is a thin wrapper around
/// <c>Tsheet.Core</c> / <c>Tsheet.Formula</c> / <c>Tsheet.Xlsx</c> -- this file does argument
/// parsing, exit codes (0 success / 1 failure), and printing; it holds no C7 business logic of
/// its own (constraint from handoff/006a-to-design.md).
/// </summary>
public static class CliApp
{
    public const string HelpText =
"""
tsheet - a general-purpose table text format tool (C7 contract)

Usage: tsheet <command> [options]

Shortcut: tsheet <file> [options] -- if <file> exists, this is exactly the same as
    tsheet open <file> [options] (a bare unrecognized name that is not an existing
    file, e.g. a typo, still falls through to "unknown command" below instead).

Commands:
  fmt <file> [--check]
      Rewrite <file> to C7's canonical normalized form (C7 section 4.1).
      --check: do not write; fail (exit 1) if <file> is not already canonical.

  check <file>
      Validate <file>: types, duplicate keys, the formula allow list, out-of-scope
      references, the c7 version, and column/sheet name constraints (C7 sections
      3.3, 5.1, 5.3, 6, 9). Never writes. Prints every error found, not just the first.

  eval <file>
      Evaluate every formula column and print the results to stdout. Never writes
      <file> -- computed values are never stored in the text (C7 section 1).

  xlsx <file> [-o <out.xlsx>]
      Generate an xlsx workbook from <file>. Default output path is <file> with its
      extension replaced by .xlsx.
      Also reads <file>'s sibling layout file (column widths, row heights, fill/font
      colors, bold/italic/underline/strikethrough, font size and name, cell borders,
      frozen panes, zoom -- <file> with .c7 replaced by .c7layout, or .c7layout
      appended) if one exists, and applies it. See docs/layout-format.md.

  import <in.xlsx> -o <out.c7> [--report <path>] [--report-detail]
         [--key [<sheet>=]<column>[,<column>...]] [--header-row [<sheet>=]<N>]
         [--type [<sheet>.]<column>=<type>]
      Convert an xlsx tsheet did not generate into a new C7 file: infers each column's
      type (never enum from values alone -- only a real data-validation list in the
      source file becomes enum(...), unless every declared choice is a whole number,
      in which case it becomes int instead so it stays comparable with the numeric
      columns it is typically matched against; --type overrides any of this by hand),
      folds same-shaped formula columns into a
      structured-reference column formula (a lone differing cell becomes an exception,
      C7 section 7.1), and picks a header row and a row key (see --header-row and
      --key below), falling back to a grid section (C7 section 7.2) when a sheet is
      not table-shaped. A column that is mostly literal values with only a few
      formula cells stays a value column, with those formula cells moved into the
      exceptions section instead of being dropped; a column that is mostly formulas
      still becomes a formula column, same as before. Formulas C7 v1 cannot represent
      at all are dropped, keeping their cached value as a static input where possible.
      Always prints a report to stdout of everything not carried into the output --
      type/formatting, merged cells, dropped formulas, unreadable input rules, grid
      fallbacks, which row was used as the header -- explicitly saying so when nothing
      was dropped. By default the report is aggregated (counts per kind/sheet/reason,
      not one line per instance) so it stays readable on a file with many losses;
      dropped formulas are the exception -- a few original examples are always shown.
      Never fails on an imperfect input sheet; only fails if <in.xlsx> cannot be read
      at all.
      --report <path>: also write the report as machine-readable JSON, carrying both
          the aggregated counts and the full per-instance detail.
      --report-detail: print every loss individually on stdout instead of the
          aggregated default.
      --key <column>: force this column as the row key when none is auto-detected,
          on every sheet. Repeatable.
      --key <sheet>=<column>[,<column>...]: force this (possibly composite) key on
          just <sheet>, taking priority over auto-detection and over a bare --key.
          A sheet name or column that does not exist fails immediately, naming it --
          never silently falls back to auto-detection or a grid section. Repeatable
          (once per sheet).
      --header-row <N>: force row N (1-based, as Excel numbers it) as the header row
          for every sheet, instead of inferring it. Wins over inference. Repeatable.
      --header-row <sheet>=<N>: force row N as the header row for just <sheet>,
          taking priority over a bare --header-row for that sheet. A sheet name that
          does not exist fails immediately, naming it. Repeatable (once per sheet).
      --type <column>=<type>: force this column's type on every sheet that has it,
          instead of inferring it (also stronger than a type a data-validation rule
          would have produced). <type> is C7 section 3's own vocabulary: int, str,
          fixed(n), enum(a,b,c), or date. If a value already in the column would not
          survive that type, the override is refused and reported instead -- --type
          changes the declared type, never the data. Repeatable.
      --type <sheet>.<column>=<type>: force this column's type on just <sheet>,
          taking priority over a bare --type naming the same column. A sheet name or
          column that does not exist fails immediately, naming it -- never silently
          ignored. Repeatable (once per sheet.column).
      Also writes a sibling .c7layout file next to -o's own path (customWidth/
      customHeight columns/rows, fill/font colors, bold/italic/underline/
      strikethrough, font size and name, cell borders, freeze, zoom) when the source
      workbook has any -- reported like everything else this command carries over
      or drops. See docs/layout-format.md.

  absorb <file> [--from <in.xlsx>] [--force]
      Read edits back from an xlsx into <file>: reconciles the table body by row key
      (added/deleted/reordered rows, C7 section 10.1) and cross-checks every formula's
      cached value against tsheet's own evaluator (C7 section 5.4). On any mismatch or
      error, fails (exit 1) and does not write <file>. Default --from path is <file>
      with its extension replaced by .xlsx.
      --force: skip the check that the xlsx's embedded fingerprint matches <file>'s
          current contents (C7 section 10.2), and absorb anyway. Only for when a
          stale or foreign xlsx should explicitly overwrite <file>.
      Once the read-back above succeeds, also updates <file>'s sibling .c7layout file
      (never on failure) with whatever layout actually changed beyond a small
      tolerance -- an unedited round trip leaves it byte-identical. Reports a one-line
      change summary on stderr. See docs/layout-format.md.
      Also says on stderr ("not kept -- ...") every edit in the xlsx that could not be
      kept -- a formula typed into a value column, a formula-column cell given a
      different formula (use an exception entry for that), a sheet that is not in the
      text, merged cells, conditional formatting, alignment/wrapping, comments,
      pictures/charts. Never a failure: the rest of the save is still taken.

  open <file> [--editor <cmd>] [--once] [--timeout <seconds>] [--until-editor-exits]
      Generate a sibling xlsx, launch an editor on it, and watch it for saves, writing
      each one back into <file> through the same read-back-and-cross-check path as
      'absorb' (C7 section 5.4). Runs until interrupted (Ctrl-C), unless --once,
      --timeout, or --until-editor-exits is given. The launched process returning is
      NOT a stop condition by default -- xdg-open and similar launchers return almost
      immediately while the real editor keeps running as a separate process. On any
      cross-check mismatch, fails (exit 1) and does not write <file>, same as
      'absorb'. The xlsx is never committed (already in .gitignore). Also ends on its
      own once the editor's own lock file appears and then disappears.
      Which editor is launched is decided in this order, and the choice (and which of
      these decided it) is always printed: --editor, then $TSHEET_EDITOR, then the
      config file (a single JSON file: '{"editor": "<cmd>"}' at
      %APPDATA%\tsheet\config.json on Windows, or
      ${XDG_CONFIG_HOME:-~/.config}/tsheet/config.json elsewhere -- a broken or
      unreadable config file is reported by name and skipped, never silently
      ignored), then auto-detecting a known spreadsheet editor already installed
      (LibreOffice, then Excel), and finally the operating system's own '.xlsx' file
      association (which may only be able to view, not edit -- auto-detection is
      tried first specifically to avoid that). When auto-detection picks an editor, a
      line naming the config file entry that pins the same choice is also printed. If
      neither a save nor the editor's lock file has appeared after a while, this is
      said once on stderr (watching continues either way -- this never stops it).
      --editor <cmd>: the command to launch, given the xlsx path as its final
          argument. Takes priority over every other way of choosing an editor.
      --once: write back the first save and exit immediately (for scripts/tests).
      --timeout <seconds>: give up watching after this many seconds with no save;
          exits 0 (a save never arriving is not an error) without touching <file>.
      --until-editor-exits: also stop watching once the launched process exits (the
          old default). Only meaningful for an editor whose process stays open for
          the whole editing session (not a launcher like xdg-open).
      Reads and writes <file>'s sibling .c7layout file the same way 'xlsx' and
      'absorb' do (see both above). See docs/layout-format.md.
      Says each edit that could not be kept (see 'absorb') once per session, not again
      on every later save of the same xlsx. If an xlsx is already where 'open' would
      generate one and it holds something <file> does not (most likely a save that
      could not be taken), it is renamed to <name>.kept-<date>.xlsx instead of being
      generated over -- and put back if the editor then fails to launch.

  new <file.c7> [--sheet <name>] [--key ...] [--header-row ...] [--type ...]
          [--editor <cmd>] [--once] [--timeout <seconds>] [--until-editor-exits]
      Start a new book: open an empty workbook (one sheet, named --sheet or after
      <file>) in the editor, and write <file> from each save, read exactly the way
      'import' reads a workbook -- type the column names in row 1 and the rows below
      them. --key/--header-row/--type override a guess, as for 'import'; the editor
      options are 'open''s. Refuses a <file> that already holds a book. When nothing
      was saved, nothing is left behind. 'open' of an EMPTY file does the same (what
      Windows Explorer's New menu makes, once register-c7.cmd has run).

  split <file> -d <dir>
      Split <file> into one file per section (C7 section 2) under <dir>.

  join <dir> -o <file>
      Join a directory produced by 'split' back into a single file at <file>.

  diff <a> <b> [--exit-code]
      Print a human-readable, column-name- and key-matched diff between <a> and <b>
      (C7 section 6: rows correspond by key, not position; columns correspond by
      name, not order). Never writes. Exits 0 regardless of whether a difference was
      found, unless --exit-code is given, in which case a difference exits 1.

  merge <base> <ours> <theirs> -o <out>
      3-way merge, sheet by sheet and then row by row, keyed by sheet name, column
      name and row key (no positional correspondence, C7 section 6). A sheet only one
      side changed -- added, deleted, its columns, types, formulas, rows -- is taken
      from that side. A table both sides changed is merged row by row when both kept
      its columns and key; a cell is taken from whichever side changed it. Everything
      else both sides changed is a conflict: every conflict is printed (which side
      did what), exit code is 1, and <out> still gets written -- the merge as far as
      it went, with what could not be merged between <<<<<<< ours / ======= /
      >>>>>>> theirs lines, under a first section that makes 'tsheet check' fail
      until it has been resolved. On success, <out> is C7 section 4.1's canonical
      form. As a git merge driver (<out> = %A):
        git config merge.tsheet.driver "tsheet merge %O %A %B -o %A"
        .gitattributes: *.c7 text eol=lf merge=tsheet

Every command exits 0 on success and 1 on failure. Run 'tsheet --help' to see this text.
""";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr) => Run(args, stdout, stderr, observer: null);

    /// <summary>★(依頼 2026-09-24): <paramref name="observer"/> is told about `open`'s
    /// saves as they happen (see <see cref="IOpenObserver"/>) -- the double-click build passes one;
    /// the terminal build does not need one, since the same text is on stderr.</summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, IOpenObserver? observer)
    {
        if (args.Length == 0)
        {
            stderr.WriteLine("tsheet: no command given.");
            stderr.WriteLine();
            stderr.WriteLine(HelpText);
            return 1;
        }

        if (args[0] is "-h" or "--help")
        {
            stdout.WriteLine(HelpText);
            return 0;
        }

        if (args[0] is "--version")
        {
            stdout.Write(VersionInfo.Text());
            return 0;
        }

        string command = args[0];
        string[] rest = args[1..];

        try
        {
            return command switch
            {
                "fmt" => Commands.Fmt(rest, stdout, stderr),
                "check" => Commands.Check(rest, stdout, stderr),
                "eval" => Commands.Eval(rest, stdout, stderr),
                "xlsx" => Commands.Xlsx(rest, stdout, stderr),
                "import" => Commands.Import(rest, stdout, stderr),
                "absorb" => Commands.Absorb(rest, stdout, stderr),
                "open" => Commands.Open(rest, stdout, stderr, observer),
                "new" => Commands.New(rest, stdout, stderr, observer),
                "split" => Commands.Split(rest, stdout, stderr),
                "join" => Commands.Join(rest, stdout, stderr),
                "diff" => Commands.Diff(rest, stdout, stderr),
                "merge" => Commands.Merge(rest, stdout, stderr),
                // ★ D27 item A: a known command name always wins, even if a file of that exact
                // name happens to exist in the working directory (A5) -- this arm is only reached
                // once every case above has already failed to match. A bare argument that is not
                // an existing file (a typo like "chekc foo.c7") does NOT fall in here either
                // (A2) -- it falls through to Unknown below, same as before this task.
                _ when File.Exists(command) => Commands.Open(args, stdout, stderr, observer),
                _ => Unknown(command, stderr),
            };
        }
        catch (CliUsageException ex)
        {
            stderr.WriteLine($"tsheet {command}: {ex.Message}");
            return 1;
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"tsheet {command}: {ex.Message}");
            return 1;
        }
    }

    private static int Unknown(string command, TextWriter stderr)
    {
        stderr.WriteLine($"tsheet: unknown command '{command}'.");
        stderr.WriteLine();
        stderr.WriteLine(HelpText);
        return 1;
    }
}

/// <summary>A malformed command line (missing/unknown argument). Caught by <see cref="CliApp.Run"/>
/// and turned into an exit-1 message, same as any other command failure.</summary>
public sealed class CliUsageException : Exception
{
    public CliUsageException(string message) : base(message)
    {
    }
}
