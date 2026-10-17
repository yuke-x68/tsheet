using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tsheet.Xlsx;

/// <summary>One column whose C7 type was decided by <see cref="XlsxImporter"/> rather than being
/// declared by a human -- always reported (task009 D10/B4's "型を推論した列とその根拠"), even when
/// the type is the unsurprising default (<c>str</c>). This is informational, not a loss: inferring
/// a type is not data loss, so entries here never count toward <see cref="ImportReport.NothingWasDropped"/>.</summary>
public sealed class ImportedColumnInfo
{
    public string Sheet { get; }
    public string Column { get; }

    /// <summary>The canonical C7 §3 type spec text, e.g. <c>int</c>, <c>fixed(2)</c>, <c>date</c>,
    /// <c>str</c>, or <c>enum(a,b,c)</c>.</summary>
    public string InferredType { get; }

    public string Reason { get; }

    public ImportedColumnInfo(string sheet, string column, string inferredType, string reason)
    {
        Sheet = sheet;
        Column = column;
        InferredType = inferredType;
        Reason = reason;
    }
}

/// <summary>task010 C1: which row <see cref="XlsxImporter"/> used as a sheet's header, whenever
/// that is not simply "the first row of the used range" -- an auto-detected header (row 1 was not
/// usable) or one forced by <c>--header-row</c>. Not printed for the ordinary case (row 1 works),
/// since that carries no information a reader needs.</summary>
public sealed class ImportHeaderRowChoice
{
    public string Sheet { get; }
    public int Row { get; }
    public string Reason { get; }

    public ImportHeaderRowChoice(string sheet, int row, string reason)
    {
        Sheet = sheet;
        Row = row;
        Reason = reason;
    }
}

/// <summary>What kind of thing a <see cref="ImportLoss"/> is -- groups the stdout rendering
/// (<see cref="ImportReport.ToText"/>) and labels the JSON form's <c>kind</c> field.
/// ★ task010 A: <see cref="DroppedFormula"/> is never silently folded into a bare count -- stdout
/// always shows a few representative originals (A2) even in the default aggregated view; the other
/// per-cell kinds (<see cref="Appearance"/>, <see cref="MergedCell"/>, <see cref="Comment"/>,
/// <see cref="HiddenRowOrColumn"/>, <see cref="DroppedLiteralValue"/>) collapse to a count per
/// (kind, sheet, category) once more than one instance exists in that group, since these are the
/// kinds that scale with cell/column/row count and are what actually flooded stdout in real data
/// (task010's motivating numbers: 32,735 column-width + 8,218 fill + 372 bold entries from one
/// 14KB file). <see cref="ChartPivotOrImage"/>, <see cref="GridFallback"/>,
/// <see cref="UnreadableDataValidation"/>, and <see cref="TypeOverrideRejected"/> are already
/// low-cardinality narratives (each one already summarizes a count internally, e.g. "3 pivot
/// table(s)..."), so they always render individually.</summary>
public enum ImportLossKind
{
    DroppedFormula,
    UnreadableDataValidation,
    GridFallback,
    MergedCell,
    Appearance,
    Comment,
    HiddenRowOrColumn,
    ChartPivotOrImage,

    /// <summary>task010 B3: a literal-value cell dropped because its column turned out to be
    /// formula-majority (so the column became formula-driven, and C7 §4 gives a formula column's
    /// cells no way to also carry a stored literal for one row). Distinct from
    /// <see cref="DroppedFormula"/> because nothing here was ever a formula.</summary>
    DroppedLiteralValue,

    /// <summary>task023/D25 (R17): a formula <see cref="XlsxImporter"/> kept (it became a column
    /// formula or an exception-section override, so it is a live formula in what the importer
    /// generated) whose value -- computed by tsheet's own evaluator, the same one <c>eval</c> and
    /// <c>absorb</c> use (C7 §5.4) -- disagrees with the cached value the *source* workbook left
    /// behind for that cell. This is not a drop; the formula's text survived. It is worse: its
    /// *meaning* silently changed (R17's XLOOKUP-across-a-type-mismatch shape is one way this
    /// happens, but this check does not depend on knowing the cause).</summary>
    EvaluationDisagreement,

    /// <summary>task023/D25 (B1/B2): a column whose values are all whole numbers, aside from some
    /// cells holding an explicit empty string rather than a number -- inferred as <c>int</c>
    /// rather than <c>str</c> (B1), which means those empty-string cells become missing (<c>\N</c>)
    /// in the body, since C7 §3.1 gives <c>int</c> no way to carry an empty field. An empty string
    /// and a missing value are different things (§3.1) ∴ this substitution changes meaning and is
    /// always reported, never silent (B2).</summary>
    EmptyStringTreatedAsMissing,

    /// <summary>task029 B6: a <c>--type</c> override that was refused because a value already
    /// present in that column would not survive it (e.g. <c>--type sheet.col=int</c> against a
    /// column that already holds real text) -- <c>--type</c> overwrites the *type*, never the
    /// data, so the column keeps whatever type it would have been inferred as instead, and this is
    /// reported rather than silently dropping or coercing the offending value.</summary>
    TypeOverrideRejected,

    /// <summary>task035 D35 C10: a cell's fill or font color could not be resolved to
    /// <c>#RRGGBB</c> (an indexed/theme color this reader could not look up) -- left out of the
    /// layout file rather than guessed at, and always reported (self-summarizing, one workbook-
    /// wide count rather than one line per cell).</summary>
    UnresolvableColor,
}

/// <summary>One thing <see cref="XlsxImporter"/> did not carry into the generated C7 text (root's
/// line, task009: "捨てるのはよい。黙って捨てるのは不可"). Every loss is reported here --
/// <see cref="ImportReport.ToText"/> and <see cref="ImportReport.ToJson"/> are the only two places
/// this information surfaces, since C7 itself has no vocabulary for "this was dropped" (D10.6: the
/// importer must not invent front-matter vocabulary for that).</summary>
public sealed class ImportLoss
{
    public ImportLossKind Kind { get; }
    public string Sheet { get; }

    /// <summary>A cell reference, column name, or range address, when one thing was affected. Null
    /// for a whole-sheet loss (e.g. a grid fallback).</summary>
    public string? Location { get; }

    public string Detail { get; }

    /// <summary>B5: the next actionable step, when there is one (e.g. "pass --key &lt;column&gt;
    /// to force a key column"). Null when there is nothing more the caller can do about it.</summary>
    public string? NextStep { get; }

    /// <summary>task010 A: a short, stable, human-readable grouping label -- e.g. "column width",
    /// "fill color", "hidden row", or (for <see cref="ImportLossKind.DroppedFormula"/>) a formula
    /// drop reason such as a rejected function name or "cross-sheet reference". Independent of
    /// <see cref="Location"/>-specific detail, so instances that differ only by cell address share
    /// a category and can be tallied together in the aggregated report (A1/A5).</summary>
    public string Category { get; }

    public ImportLoss(ImportLossKind kind, string sheet, string? location, string detail, string? nextStep, string category)
    {
        Kind = kind;
        Sheet = sheet;
        Location = location;
        Detail = detail;
        NextStep = nextStep;
        Category = category;
    }
}

/// <summary>
/// task009's "報告" (root's one line: completeness is not required, but incompleteness must be
/// visible), extended by task010 A: the same report must also stay readable when the number of
/// losses is large -- a report nobody reads is not meaningfully different from no report at all.
/// Always rendered to stdout by the <c>import</c> command (B1); optionally also written as
/// machine-readable JSON via <c>--report &lt;path&gt;</c> (B2), which carries both the aggregated
/// summary and the full per-instance detail (A4). <see cref="NothingWasDropped"/> is checked
/// explicitly by the renderer rather than left to an empty list, per this ws's own prior lesson
/// (handoff/008): a reader must not have to infer "nothing was dropped" from the *absence* of a
/// section -- B3 requires it be said outright.
/// </summary>
public sealed class ImportReport
{
    /// <summary>A±few representative <see cref="ImportLossKind.DroppedFormula"/> examples shown per
    /// (sheet, category) group in the default aggregated stdout view (task010 A2) -- the original
    /// formula text is the only record of what was lost, so a handful are always shown even when
    /// aggregated, never reduced to a bare count.</summary>
    private const int MaxFormulaExamples = 3;

    public IReadOnlyList<ImportedColumnInfo> InferredColumns { get; }
    public IReadOnlyList<ImportHeaderRowChoice> HeaderRowChoices { get; }
    public IReadOnlyList<ImportLoss> Losses { get; }

    /// <summary>task023/D25 A1: how many kept formula cells (column formulas and exception-section
    /// overrides that became live formulas) were actually compared against the source's cached
    /// value -- excludes <see cref="UnverifiedFormulaCells"/>, which could not be compared at all
    /// (A6).</summary>
    public int FormulaCellsChecked { get; }

    /// <summary>task023/D25 A6: kept formula cells the source workbook had no cached value for, so
    /// C7 §5.4's cross-check could not run on them. "確かめられなかった" is itself a fact this
    /// report states outright, the same way <see cref="NothingWasDropped"/> is never left to be
    /// inferred from an empty list (B3's own reasoning, task009).</summary>
    public int UnverifiedFormulaCells { get; }

    /// <summary>task023/D25 A2: how many of <see cref="FormulaCellsChecked"/> disagreed -- also
    /// available as <see cref="ImportLossKind.EvaluationDisagreement"/> entries in <see
    /// cref="Losses"/> for their individual locations, but kept here too so A5 ("0 件だった" said
    /// outright) does not depend on filtering that list.</summary>
    public int EvaluationDisagreementCount => Losses.Count(l => l.Kind == ImportLossKind.EvaluationDisagreement);

    public bool NothingWasDropped => Losses.Count == 0;

    /// <summary>task035 D35 C9: how many lines <c>import</c> wrote to the sibling
    /// <c>.c7layout</c> file (0 means either every sheet fell back to a grid section, or no sheet
    /// had any customWidth/customHeight/color/freeze/zoom to carry over -- either way, no layout
    /// file is written at all in that case).</summary>
    public int LayoutEntriesCarried { get; }

    public ImportReport(
        IReadOnlyList<ImportedColumnInfo> inferredColumns,
        IReadOnlyList<ImportHeaderRowChoice> headerRowChoices,
        IReadOnlyList<ImportLoss> losses,
        int formulaCellsChecked = 0,
        int unverifiedFormulaCells = 0,
        int layoutEntriesCarried = 0)
    {
        InferredColumns = inferredColumns;
        HeaderRowChoices = headerRowChoices;
        Losses = losses;
        FormulaCellsChecked = formulaCellsChecked;
        UnverifiedFormulaCells = unverifiedFormulaCells;
        LayoutEntriesCarried = layoutEntriesCarried;
    }

    /// <summary>Human-readable form for stdout (B1: printed by default, unconditionally).
    /// <paramref name="detail"/> (task010 A3, <c>--report-detail</c>): when true, every loss is
    /// printed individually (the pre-task010 form) instead of the aggregated default.</summary>
    public string ToText(string inPath, string outPath, bool detail = false)
    {
        var sb = new StringBuilder();
        sb.Append("tsheet import: '").Append(inPath).Append("' -> '").Append(outPath).Append("'\n\n");

        sb.Append("Inferred column types:\n");
        if (InferredColumns.Count == 0)
        {
            sb.Append("  (no table columns were imported)\n");
        }
        else
        {
            foreach (ImportedColumnInfo c in InferredColumns)
            {
                sb.Append("  ").Append(c.Sheet).Append('.').Append(c.Column).Append(": ")
                  .Append(c.InferredType).Append(" -- ").Append(c.Reason).Append('\n');
            }
        }

        if (HeaderRowChoices.Count > 0)
        {
            // task010 C1/C2: only printed when something other than "row 1 of the used range" was
            // used, since that is the only case a reader needs told about.
            sb.Append('\n').Append("Header rows:\n");
            foreach (ImportHeaderRowChoice h in HeaderRowChoices)
            {
                sb.Append("  ").Append(h.Sheet).Append(": row ").Append(h.Row).Append(" -- ").Append(h.Reason).Append('\n');
            }
        }

        // task023/D25 A5/A6: always said outright -- before the NothingWasDropped early return,
        // since "0 disagreements" and the unverified count are facts regardless of whether
        // anything else was dropped (silence here would read as "not checked", C7 §5.4's whole
        // point).
        sb.Append('\n').Append("Evaluation check (own evaluator vs. source's cached values, C7 section 5.4):\n");
        sb.Append("  ").Append(FormulaCellsChecked.ToString("N0", System.Globalization.CultureInfo.InvariantCulture))
          .Append(" formula cell(s) checked; ").Append(EvaluationDisagreementCount.ToString("N0", System.Globalization.CultureInfo.InvariantCulture))
          .Append(" disagreement(s) found; ").Append(UnverifiedFormulaCells.ToString("N0", System.Globalization.CultureInfo.InvariantCulture))
          .Append(" cell(s) unverified (no cached value in the source to compare).\n");

        // task035 D35 C9 / task036 D36: said outright, the same way the evaluation check above
        // always is -- 0 is itself a fact (every table sheet fell back to a grid, or had nothing
        // to carry).
        sb.Append('\n').Append("Layout (column widths, row heights, fill/font colors, font style, borders, freeze, zoom):\n");
        sb.Append("  ").Append(LayoutEntriesCarried.ToString("N0", System.Globalization.CultureInfo.InvariantCulture))
          .Append(LayoutEntriesCarried == 0
              ? " item(s) -- no .c7layout file written.\n"
              : " item(s) written to the sibling .c7layout file.\n");

        sb.Append('\n');
        if (NothingWasDropped)
        {
            // B3: said outright, not left to an empty section (see the type's own doc comment).
            sb.Append("Nothing was dropped: every sheet, cell, formula, and declared input rule made it into the output.\n");
            return sb.ToString();
        }

        sb.Append("Dropped or not carried over:\n");
        if (detail)
        {
            foreach (ImportLoss loss in Losses)
            {
                AppendLossLine(sb, loss);
            }
            return sb.ToString();
        }

        AppendAggregated(sb);
        return sb.ToString();
    }

    private void AppendAggregated(StringBuilder sb)
    {
        foreach (ImportLossKind kind in Enum.GetValues<ImportLossKind>())
        {
            List<ImportLoss> ofKind = Losses.Where(l => l.Kind == kind).ToList();
            if (ofKind.Count == 0)
            {
                continue;
            }

            if (kind == ImportLossKind.DroppedFormula)
            {
                AppendDroppedFormulaGroups(sb, ofKind);
                continue;
            }

            if (kind is ImportLossKind.ChartPivotOrImage or ImportLossKind.GridFallback or ImportLossKind.UnreadableDataValidation or ImportLossKind.TypeOverrideRejected or ImportLossKind.UnresolvableColor)
            {
                // task010 A: already low-cardinality, self-summarizing narratives -- printed
                // individually, same as --report-detail, rather than collapsed further.
                foreach (ImportLoss loss in ofKind)
                {
                    AppendLossLine(sb, loss);
                }
                continue;
            }

            // Collapsible per-cell kinds (Appearance, MergedCell, Comment, HiddenRowOrColumn,
            // DroppedLiteralValue): one line per sheet once more than one instance exists there
            // (task010 A1), a plain per-instance line otherwise.
            foreach (IGrouping<string, ImportLoss> bySheet in ofKind.GroupBy(l => l.Sheet).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                List<ImportLoss> items = bySheet.ToList();
                if (items.Count == 1)
                {
                    AppendLossLine(sb, items[0]);
                    continue;
                }

                var byCategory = items
                    .GroupBy(l => l.Category)
                    .OrderBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => $"{g.Key} {g.Count():N0}");
                sb.Append("  [").Append(kind).Append("] ").Append(bySheet.Key).Append(": ")
                  .Append(string.Join(" / ", byCategory)).Append(" -- ").Append(BlanketReason(kind)).Append('\n');

                string? nextStep = items.Select(l => l.NextStep).FirstOrDefault(n => n is not null);
                if (nextStep is not null)
                {
                    sb.Append("    next step: ").Append(nextStep).Append('\n');
                }
            }
        }
    }

    private static void AppendDroppedFormulaGroups(StringBuilder sb, List<ImportLoss> droppedFormulas)
    {
        var groups = droppedFormulas
            .GroupBy(l => (l.Sheet, l.Category))
            .OrderBy(g => g.Key.Sheet, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Category, StringComparer.Ordinal);

        foreach (var group in groups)
        {
            List<ImportLoss> items = group.ToList();
            sb.Append("  [DroppedFormula] ").Append(group.Key.Sheet).Append(": ").Append(group.Key.Category)
              .Append(" -- ").Append(items.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)).Append(" formula(s) dropped.\n");

            // A2: a few representative examples, original formula text included, even though the
            // group itself is a count -- the formula text is the only remaining record of what a
            // dropped cell used to compute.
            foreach (ImportLoss example in items.Take(MaxFormulaExamples))
            {
                sb.Append("    e.g. ").Append(example.Sheet);
                if (example.Location is not null)
                {
                    sb.Append('!').Append(example.Location);
                }
                sb.Append(": ").Append(example.Detail).Append('\n');
            }
            if (items.Count > MaxFormulaExamples)
            {
                sb.Append("    ... and ").Append(items.Count - MaxFormulaExamples)
                  .Append(" more; see --report-detail or --report <path> for the full list.\n");
            }
        }
    }

    private static void AppendLossLine(StringBuilder sb, ImportLoss loss)
    {
        sb.Append("  [").Append(loss.Kind).Append("] ").Append(loss.Sheet);
        if (loss.Location is not null)
        {
            sb.Append('!').Append(loss.Location);
        }
        sb.Append(": ").Append(loss.Detail).Append('\n');
        if (loss.NextStep is not null)
        {
            sb.Append("    next step: ").Append(loss.NextStep).Append('\n');
        }
    }

    /// <summary>A shared, category-independent reason for a collapsed group's trailer (task010 A5:
    /// even collapsed, a reader must be able to tell what kind of thing was dropped and why).</summary>
    private static string BlanketReason(ImportLossKind kind) => kind switch
    {
        ImportLossKind.Appearance => "not carried over (C7 does not store color, font weight, or layout).",
        ImportLossKind.MergedCell => "not carried over (C7 does not store layout).",
        ImportLossKind.Comment => "not carried over (comments have no C7 representation).",
        ImportLossKind.HiddenRowOrColumn => "not carried over (hidden state is not carried over).",
        ImportLossKind.DroppedLiteralValue => "dropped (a formula column's cells are always computed, never a stored literal; C7 section 4).",
        ImportLossKind.EvaluationDisagreement => "tsheet's own evaluator disagrees with the source's cached value (C7 section 5.4); the formula's meaning was changed, not preserved.",
        ImportLossKind.EmptyStringTreatedAsMissing => "empty-string cell(s) treated as missing (\\N) instead of str, since int cannot carry an empty field (C7 section 3.1).",
        _ => "not carried over.",
    };

    /// <summary>Machine-readable form for <c>--report &lt;path&gt;</c> (B2). <c>nothing_dropped</c>
    /// is an explicit boolean field, not just an empty <c>losses</c> array, for the same reason
    /// <see cref="ToText"/> prints a sentence instead of an empty section (B3). task010 A4:
    /// <c>losses</c> always carries every instance in full (never aggregated -- this is the "全件"
    /// JSON must never lose), and <c>losses_summary</c> additionally carries the aggregated
    /// (kind, sheet, category) counts stdout's default view shows, since a machine reader wants the
    /// tallies without re-deriving them.</summary>
    public string ToJson()
    {
        var summary = Losses
            .GroupBy(l => (l.Kind, l.Sheet, l.Category))
            .OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Sheet, StringComparer.Ordinal).ThenBy(g => g.Key.Category, StringComparer.Ordinal)
            .Select(g => new JsonLossSummary(g.Key.Kind.ToString(), g.Key.Sheet, g.Key.Category, g.Count()))
            .ToList();

        var doc = new JsonDocumentModel(
            InferredColumns.Select(c => new JsonColumn(c.Sheet, c.Column, c.InferredType, c.Reason)).ToList(),
            HeaderRowChoices.Select(h => new JsonHeaderRowChoice(h.Sheet, h.Row, h.Reason)).ToList(),
            NothingWasDropped,
            summary,
            Losses.Select(l => new JsonLoss(l.Kind.ToString(), l.Sheet, l.Location, l.Detail, l.NextStep, l.Category)).ToList(),
            new JsonEvaluationCheck(FormulaCellsChecked, EvaluationDisagreementCount, UnverifiedFormulaCells),
            LayoutEntriesCarried);

        string json = JsonSerializer.Serialize(doc, JsonOptions);
        return json.Replace("\r\n", "\n") + "\n";
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed record JsonColumn(
        [property: JsonPropertyName("sheet")] string Sheet,
        [property: JsonPropertyName("column")] string Column,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("reason")] string Reason);

    private sealed record JsonHeaderRowChoice(
        [property: JsonPropertyName("sheet")] string Sheet,
        [property: JsonPropertyName("row")] int Row,
        [property: JsonPropertyName("reason")] string Reason);

    private sealed record JsonLossSummary(
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("sheet")] string Sheet,
        [property: JsonPropertyName("category")] string Category,
        [property: JsonPropertyName("count")] int Count);

    private sealed record JsonLoss(
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("sheet")] string Sheet,
        [property: JsonPropertyName("location")] string? Location,
        [property: JsonPropertyName("detail")] string Detail,
        [property: JsonPropertyName("next_step")] string? NextStep,
        [property: JsonPropertyName("category")] string Category);

    /// <summary>task023/D25 A5/A6: mirrors <see cref="ToText"/>'s always-present "Evaluation
    /// check" line -- a machine reader gets the same explicit 0-or-N counts, not just whatever
    /// <c>EvaluationDisagreement</c> entries happen to be in <c>losses</c>.</summary>
    private sealed record JsonEvaluationCheck(
        [property: JsonPropertyName("formula_cells_checked")] int FormulaCellsChecked,
        [property: JsonPropertyName("disagreements")] int Disagreements,
        [property: JsonPropertyName("unverified")] int Unverified);

    private sealed record JsonDocumentModel(
        [property: JsonPropertyName("inferred_columns")] IReadOnlyList<JsonColumn> InferredColumns,
        [property: JsonPropertyName("header_rows")] IReadOnlyList<JsonHeaderRowChoice> HeaderRows,
        [property: JsonPropertyName("nothing_dropped")] bool NothingDropped,
        [property: JsonPropertyName("losses_summary")] IReadOnlyList<JsonLossSummary> LossesSummary,
        [property: JsonPropertyName("losses")] IReadOnlyList<JsonLoss> Losses,
        [property: JsonPropertyName("evaluation")] JsonEvaluationCheck Evaluation,
        [property: JsonPropertyName("layout_entries_carried")] int LayoutEntriesCarried);
}
