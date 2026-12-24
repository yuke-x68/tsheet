# tsheet

**Text is the truth. Excel is the front end. Formulas are re-evaluated by tsheet itself.**

`tsheet` keeps tabular design data — enemy stats, stage tables, drop tables — in a plain-text form
that git can diff and merge, while leaving the editing experience to Excel or LibreOffice.

You edit in Excel. The thing that gets committed is text.

---

## Install

Download the archive for your platform from [Releases](https://github.com/yuke-x68/tsheet/releases)
and unpack it. The program is one file: no runtime to install, nothing to copy alongside it.

| You are on | Download | Then put this file |
|---|---|---|
| Windows | `tsheet-<version>-win-x64.zip` | `tsheet-win-x64.exe` — anywhere on `PATH`, or next to your data |
| Linux | `tsheet-<version>-linux-x64.tar.gz` | `tsheet-linux-x64` — anywhere on `PATH` |
| macOS (Apple Silicon) | `tsheet-<version>-osx-arm64.tar.gz` | `tsheet-osx-arm64` — anywhere on `PATH`. If it was downloaded with a browser, macOS blocks it once as "unidentified developer": right-click → Open, or `xattr -d com.apple.quarantine tsheet-osx-arm64` |

`SHA256SUMS.txt` on the same release lists each archive's checksum.

Then run it by that name. Every example below writes `tsheet`; substitute the file name you copied.

### Double-click `.c7` files (optional)

The GUI build (`tsheetw-…`) is the same program with no console window: a double-clicked `.c7`
opens in your spreadsheet editor, and a dialog appears only when something fails.

| You are on | Copy these next to each other | Then run once |
|---|---|---|
| Windows | `tsheetw-win-x64.exe`, `register-c7.cmd`, `unregister-c7.cmd` | `register-c7.cmd` (current user only; `unregister-c7.cmd` undoes it) |
| macOS (Apple Silicon) | `tsheetw-osx-arm64`, `tsheet-osx-arm64`, `register-c7-mac.sh`, `unregister-c7-mac.sh` | `bash register-c7-mac.sh` — builds `~/Applications/tsheetw.app` with tools every Mac already has and makes it the default for `.c7` (`unregister-c7-mac.sh` undoes it). If it cannot set the default itself, it tells you the Finder steps. |

Moving the folder breaks the association on both — run the register script again from the new place.

On Windows, `register-c7.cmd` also adds **tsheet C7 table** to Explorer's right-click **New** menu. It
makes an empty `.c7`; name it, double-click it, and a new book starts exactly as with `tsheet new`
(below) — an empty workbook opens, you type the column names in row 1 and the rows under them, and
each save is written into that `.c7`.

While the spreadsheet is open, a save that cannot be taken into the `.c7` — and an edit that could not be
kept (see below) — is said **right away**, in a dialog, not only when you close the editor. So is a watch
that is not getting anywhere: the workbook cannot be read, or no save and no editor ever showed up. Everything a
dialog says also goes into a report file, and the dialog names it: `%LOCALAPPDATA%\tsheet\reports\`
on Windows, `~/Library/Logs/tsheet/` on macOS. One file per double-click, only when something happened,
with tsheet's version at the top — **that file is what to send** to whoever looks after your setup.

```
tsheet --help
```

To build it yourself instead, see [Building](#building) — you need the .NET 10 SDK for that,
but *only* to build; the produced file does not need .NET on the machine that runs it.

### For AI agents (optional)

The `tsheet-c7` plugin teaches an agent the `.c7` rules that are easy to break by eye, and the
commands. In Claude Code:

```
/plugin marketplace add yuke-x68/tsheet
/plugin install tsheet-c7@tsheet
```

For Antigravity, unzip `tsheet-c7-plugin-<version>.zip` from the release into your project's
`.agents/plugins/`.

### For Unity (optional)

`tsheet-<version>-unity.zip` holds `Tsheet.Core.dll`, `Tsheet.Formula.dll`, and `Tsheet.Binding.dll`
(netstandard2.1) for reading `.c7` from editor-side tooling. Its `README.txt` says what is and is
not in them.

### For .NET projects (optional)

Each release attaches four NuGet packages (also listed in `SHA256SUMS.txt`):
`Tsheet.Formula.<version>.nupkg`, `Tsheet.Core.<version>.nupkg`,
`Tsheet.Binding.<version>.nupkg`, and `Tsheet.Xlsx.<version>.nupkg`.
`Formula`, `Core`, and `Binding` target `net10.0` and `netstandard2.1` and have no spreadsheet
dependency. `Xlsx` targets `net10.0` and declares its `ClosedXML` dependency so `dotnet restore`
resolves it transitively.

Download the `.nupkg` files into a folder (for example `packages/`) and point a `nuget.config` at
that folder:

```sh
gh release download v<version> -R yuke-x68/tsheet -p '*.nupkg' -D packages
```

```xml
<!-- nuget.config -->
<configuration>
  <packageSources>
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="tsheet-local" value="packages" />
  </packageSources>
</configuration>
```

The `nuget.org` entry lets `Tsheet.Xlsx` restore its `ClosedXML` dependency even when passing
`--configfile nuget.config`. Then add the package reference you need (for example `Tsheet.Binding`
or `Tsheet.Xlsx`) at `<version>`, and run `dotnet restore`. Keep `packages/` separate from the
repository's own `dist/nuget` build output if you build from source.

---

## Start a new table

```
tsheet new Items.c7
```

An empty workbook opens in your editor. Type the column names in row 1 (it is already bold) and the
rows below them, and save: `Items.c7` is written from what you saved, read exactly the way `import`
reads a workbook (next section) — same type and key inference, same report, same `--key`,
`--header-row` and `--type` to override a guess, plus `--sheet <name>` (default: the file's name).
Every save rewrites it until you close the editor; after that it is an ordinary book — `tsheet open
Items.c7`. Close without saving and nothing is left behind.

Opening an **empty** `.c7` (what Explorer's New menu makes, see above) does the same thing.

## Start here: bring an existing Excel file in

You have a `.xlsx` that was not made by tsheet. Convert it:

```
tsheet import GameData.xlsx -o GameData.c7
```

That writes `GameData.c7` — the text file that becomes the truth from now on — and prints a report
of **everything it could not carry over**.

### What `import` keeps

- Every sheet becomes a section. Every row and cell comes across.
- Each column gets a **type** inferred from its values: `int`, `fixed(n)` (a decimal with n digits),
  `date`, or `str`.
- A column where every cell holds the same shape of formula becomes a **column formula**, rewritten
  in terms of column names (`[@atk] * [@rate]`) so it survives row insertion and merging.
  Excel's own spellings are folded into that form: `Table1[[#This Row],[atk]]` becomes `[@atk]`, and a
  reference to another sheet — whether written `Table2[id]` or `chip_data!A:A` — becomes
  `chip_data[id]`, named by section and column. A reference that cannot be resolved to a real column
  is **dropped and reported**, never guessed at.
- A cell whose formula differs from its column's goes to an **exception section**, keyed by row.
- A **data-validation dropdown** in the source becomes an `enum(...)` type.

### What `import` drops — and why it tells you

Colours, fonts, column widths, conditional formatting, merged cells, charts, pivot tables, images
and comments are **not stored**. That is the design, not a limitation: the moment appearance lives in
the truth, a diff stops being about the data.

Formulas that tsheet's deterministic subset cannot represent are dropped too — the **value stays**
as a plain input, and the original formula text is printed so nothing is lost silently.

> **The report is the point.** Completeness is impossible — an ordinary Excel sheet has no type
> declarations and no stated key — so `import` never pretends. It prints what it dropped, and when
> it dropped nothing it says so outright rather than leaving you to infer it from silence.

```
tsheet import GameData.xlsx -o GameData.c7 --report drops.json   # same report, machine-readable
tsheet import GameData.xlsx -o GameData.c7 --report-detail       # every single item, not summarised
```

### When a sheet becomes a "grid" instead of a table

Some sheets are not tables. `import` says which and why, and what you can do about it:

| The report says | What it means | What to do |
|---|---|---|
| `column(s) F, G, H hold data but have no header name` | Real columns with no name. tsheet will not invent one. | Name them in the source `.xlsx`, then re-import. |
| `header '種別2' is duplicated` | Two columns share a name; rows could not be addressed unambiguously. | Rename one in the source. |
| `could not choose a row key` | No column is unique in every row, so rows have no stable identity. | `--key <column>`, or add an id column. |
| `header cell A1 is empty` | The header is not where tsheet looked (a title or banner row above it). | `--header-row <N>`. |
| `sheet has no cells at all` | The sheet is empty. | Nothing — it is preserved as an empty section. |

A grid section is not a failure: every cell, value and formula is preserved verbatim, addressed by
cell reference. It just cannot be diffed by row key.

---

## The round trip

```
tsheet xlsx   GameData.c7                 # generate GameData.xlsx to edit
tsheet open   GameData.c7                 # generate it, open your editor, and watch for saves
tsheet absorb GameData.c7                 # read edits back from the .xlsx
```

`open` keeps watching until you interrupt it (Ctrl-C) or `--timeout` elapses. It does **not** stop
when the launcher process returns — `xdg-open` and Excel's launcher return immediately while the
real editor is still open, so stopping there would mean succeeding without doing anything.

**Write-back is checked, not trusted.** When edits come back, tsheet re-evaluates every formula with
its own engine and compares against the values Excel cached. A mismatch **fails the import and
leaves the text untouched** — that is the net that catches a disagreement between Excel and tsheet
before it reaches your data.

**Rows are matched by key, not by position.** A row appended, inserted, deleted, or reordered in the
xlsx is reflected the same way in the text; a row whose key is missing or duplicated fails the
absorb instead of silently corrupting the table. `xlsx` also embeds a fingerprint of the text it was
generated from — absorbing a stale xlsx (generated from an older version of the text) fails instead
of quietly overwriting whatever changed the text since then. `--force` on `absorb` skips that check
when overwriting with a stale or foreign xlsx is what you actually want.

**What cannot be kept is said, not dropped.** A save is taken even if it carries something the text
cannot hold, but each such thing is named on stderr as `not kept -- …`: a formula typed into a value
column (only its value is taken), a formula-column cell given a different formula (add an exception
entry for that instead), a sheet that is not in the text, merged cells, conditional formatting,
alignment and wrapping, comments, pictures and charts. `open` says each once per session. An unedited
round trip says nothing.

Generated `.xlsx` files are scratch. Add `*.xlsx` to `.gitignore`; commit the `.c7`. If `open` finds an
`.xlsx` already in its place that holds something the `.c7` does not (a save that could not be taken),
it keeps it as `<name>.kept-<date>.xlsx` instead of generating over it.

**Layout — column widths, row heights, fill/font colors, bold/italic/underline/strikethrough, font
size and name, cell borders, frozen panes, zoom — lives in a sibling `GameData.c7layout` file**,
never in the `.c7` itself (opening and saving an xlsx unedited would
otherwise put noise straight into your diffs). `xlsx`/`open` apply it when generating the workbook;
`absorb`/`open` update it, but only for what actually changed beyond a small tolerance, so an
unedited round trip leaves it byte-identical. Commit `.c7layout` alongside `.c7`; if the two of you
edited layout differently, resolving the conflict by picking one side loses only the look, never any
data. Add `*.c7 text eol=lf` and `*.c7layout text eol=lf` to `.gitattributes` (see the included one)
so a Windows checkout can't turn either into CRLF. Full format: `docs/layout-format.md`.

### Merging in git

Let git merge `.c7` files with `tsheet merge` instead of line by line:

```
git config merge.tsheet.driver "tsheet merge %O %A %B -o %A"
# .gitattributes
*.c7 text eol=lf merge=tsheet
```

It merges sheet by sheet, then row by row: a sheet only one side changed — added, deleted, its
columns, types, formulas or rows — is taken from that side; a sheet both sides changed is merged row
by row (matched by key) when both kept its columns and key, a cell taken from whichever side changed
it. What is left — the same cell changed two ways, a row changed on one side and deleted on the other,
the same sheet's columns changed on one side and its rows on the other — is a conflict. Each conflict
names which side did what. The file in your working tree is then the merge as far as it went, with
each unresolved part written twice between `<<<<<<< ours`, `=======` and `>>>>>>> theirs` lines, under a
first section that makes `tsheet check` (and everything else) refuse the file until it is resolved:
keep what should stay, delete the other version and the marker lines, delete that first section,
`tsheet check`, then `git add`. The three versions are also at `git show :1:<path>` (base), `:2:<path>`
(ours) and `:3:<path>` (theirs) — for instance to run `tsheet merge` by hand after a merge that did not
use the driver.

---

## Commands

| Command | What it does |
|---|---|
| `new <file.c7>` | Start a new book: an empty workbook opens; each save is read the way `import` reads one. `--sheet` `--key` `--header-row` `--type`, plus `open`'s options |
| `import <in.xlsx> -o <out.c7>` | Convert an xlsx tsheet did not make. `--report <p>` `--report-detail` `--key <col>` `--header-row <n>` |
| `xlsx <file> [-o <out>]` | Generate an xlsx to edit |
| `absorb <file> [--from <in.xlsx>] [--force]` | Read edits back by row key, cross-checking every formula. `--force` skips the stale-xlsx fingerprint check |
| `open <file>` | Generate, launch an editor, watch for saves. `--editor` `--once` `--timeout` `--until-editor-exits` |
| `check <file>` | Validate types, keys, formulas, names. Prints **every** error, not the first |
| `eval <file>` | Evaluate every formula and print the results (never writes) |
| `fmt <file> [--check]` | Rewrite to canonical form / verify it already is |
| `diff <a> <b> [--exit-code]` | Diff matched by column name and row key, not by position |
| `merge <base> <ours> <theirs> -o <out>` | 3-way merge, sheet by sheet then by row key (see "Merging in git"); on a conflict, `<out>` is written with the conflicts marked and exit 1 |
| `split <file> -d <dir>` / `join <dir> -o <file>` | One file per sheet, and back. `split` names the sections that cannot be evaluated on their own |

Exit code is `0` on success and `1` on failure, always.

---

## What the text looks like

One file is one workbook. Sections are sheets. Each section is YAML front matter plus a TSV body.

```
---
c7: "1.3"
sheet: enemies
mode: table
key: [id]
columns:
  id: { type: str }
  atk: { type: int }
  rate: { type: fixed(2) }
  dps: { type: fixed(2), formula: "[@atk] * [@rate] / 60" }
---
id	atk	rate	dps
goblin	100	1.25	
orc	250	0.80	
```

`dps` is empty in every row **on purpose**: it is a formula column, and computed values are never
stored. The formula is written with column names, not cell addresses, so inserting a row above
`orc` changes nothing else in the file.

- UTF-8, LF, no BOM, canonical output. A no-edit round trip does not move a single byte.
- Missing (`\N`) and empty string are different things and stay different.
- Tabs, newlines and backslashes in values are escaped; nothing is quoted away.

---

## The contract (C7)

`docs/c7-table-text-format.md` is the normative specification of the format and of what a program
consuming it may rely on — written in Japanese. It is versioned: the `c7:` key in every section says
which version wrote it, and a reader accepts the versions it knows and **rejects the ones it does
not**, rather than guessing.

`docs/c7-allowed-functions.json` ships alongside it and lists exactly which spreadsheet functions
are allowed, and which are excluded and why. The allowed set is an explicit list, not "whatever the
engine happens to support": the engine evaluates `RAND`, `NOW` and `TODAY` perfectly well, and those
are precisely the ones a deterministic subset must exclude.

Three lines the format will not cross:

1. **Computed values are never stored.** The truth is inputs and formulas.
2. **Appearance is never stored.** Colour, width, conditional formatting are not data.
3. **The consuming program never needs to know spreadsheets exist.** It reads typed rows.

---

## Using it from .NET

```csharp
TsheetReadResult result = TsheetReadResult.Read("GameData.c7");
if (!result.Ok) { foreach (TsheetError e in result.Errors) Console.Error.WriteLine(e); return 1; }

TsheetSheet enemies = result.Sheets.Single(s => s.Name == "enemies");
foreach (TsheetRow row in enemies.Rows)
{
    string id  = row.GetString("id");
    long   atk = row.GetInt("atk");
}
```

`TsheetReadResult.Read` (`Tsheet.Core`) does not evaluate formulas — it never returns a formula
column's computed value, only fails loudly if asked to (D16: a reader that cannot evaluate must
not silently hand back a value or a default). The evaluator lives in `Tsheet.Xlsx`, exercised by
`xlsx`/`absorb`/`eval`: formulas are evaluated in full there, and errors never arrive mixed into
values. Every error in the file is collected before the read fails, so one run tells you
everything that is wrong.

To bind formula columns alongside data columns with `TsheetBinder` (`Tsheet.Binding`), evaluate
the document with `FormulaEvaluator.Evaluate` (`Tsheet.Xlsx`) and pass the evaluated text values
through `TsheetFormulaValues`:

```csharp
EvaluationResult eval = FormulaEvaluator.Evaluate(result);
if (!eval.Ok) { foreach (TsheetError e in eval.Errors) Console.Error.WriteLine(e); return 1; }

EvaluatedSheet evaluated = eval.Sheets.Single(s => s.Name == "enemies");
var formulaValues = new TsheetFormulaValues(
    evaluated.Name,
    evaluated.Rows.Select(r => (r.Ordinal, r.FormulaValues)));
TsheetBindResult<EnemyRow> bound = TsheetBinder.BindWithFormulas<EnemyRow>(enemies, formulaValues);
```

This keeps `Tsheet.Binding` free of any spreadsheet dependency while reusing the same
`[TsheetColumn]` / `[TsheetColumnSeries]` attributes, schema validation, and converters.

---

## Building

Requires the .NET 10 SDK.

```
dotnet test Tsheet.slnx
./tools/build-dist.sh          # writes CLI/GUI binaries in dist/, dist/unity, and dist/nuget
./tools/build-dist.sh win-x64  # just one
./tools/build-dist.sh nuget    # just the NuGet packages (and verifies them)
```

A build made this way reports `version: 0.1.0-dev`. Releases are built by
`.github/workflows/release.yml` from a `v<version>` tag, and report that version.

---

## Reporting a problem

Open an [issue](https://github.com/yuke-x68/tsheet/issues). Paste the full output of
`tsheet --version`, and reproduce the problem with made-up data rather than your real tables.

---

## Not this

Not a spreadsheet application. No pivots, charts, conditional formatting, colours or column widths —
editing stays in Excel and LibreOffice.

## Licence

Apache-2.0. See `LICENSE` and `NOTICE`.
