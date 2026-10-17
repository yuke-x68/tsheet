using System.Text.RegularExpressions;

namespace Tsheet.Formula;

/// <summary>
/// The v1 allowed function set: (Excel ∩ ClosedXML 0.105.1) − volatile functions − dynamic
/// arrays − external references.
///
/// The ClosedXML side of that intersection is taken from a real measurement, not a guess: see
/// docs/research/closedxml-function-inventory.md, produced by evaluating each candidate
/// formula against a live ClosedXML workbook. A function that ClosedXML fails to recognize is
/// excluded even if Excel supports it (e.g. AVERAGEIF, CHOOSE, IFS, SWITCH — all real Excel
/// functions that ClosedXML 0.105.1's formula engine does not implement).
///
/// Volatile functions (RAND, NOW, TODAY, ...) and dynamic-array functions (FILTER, LET, ...)
/// are excluded by design, *not* because the engine happens to reject them: ClosedXML does
/// evaluate RAND/RANDBETWEEN/NOW/TODAY (confirmed by measurement), so if this allow list is
/// ever bypassed and formulas are checked only by "does ClosedXML accept it," volatile values
/// would leak into what is supposed to be a deterministic, git-diffable text format. The allow
/// list is the actual safety boundary; engine support is not a substitute for it.
///
/// XLOOKUP is in the v1.3 allow list (C7 §5.3, D11) even though ClosedXML can write it but
/// cannot evaluate it (measured: no public API to register a function) -- tsheet evaluates it by
/// translating it internally to an equivalent INDEX/MATCH expression (<see
/// cref="XLookupTranslator"/>); the translation is never saved (C3). Its default-mode-only
/// restriction (3 or 4 arguments) lives in <see cref="Restrictions"/>, since an allow list keyed
/// by function name alone cannot express "allowed, but only in this shape".
/// </summary>
public static class FormulaFunctionAllowList
{
    /// <summary>
    /// Function names ClosedXML 0.105.1 evaluates AND that are neither volatile, dynamic-array,
    /// nor external-reference functions. Source: docs/research/closedxml-function-inventory.md.
    /// XLOOKUP is the one exception (C7 §5.3, D11): ClosedXML cannot evaluate it directly, but
    /// tsheet translates it internally (<see cref="XLookupTranslator"/>) rather than relying on
    /// engine support.
    /// </summary>
    public static readonly IReadOnlySet<string> Allowed = ReadOnlySetCompat.From(new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        // aggregation / conditional aggregation
        "SUM", "SUMIF", "SUMIFS",
        "COUNT", "COUNTA", "COUNTIF", "COUNTIFS",
        "AVERAGE",
        "MIN", "MAX",

        // lookup
        "VLOOKUP", "HLOOKUP", "INDEX", "MATCH", "XLOOKUP",

        // logic
        "IF", "IFERROR", "AND", "OR", "NOT",

        // math
        "ROUND", "ROUNDUP", "ROUNDDOWN", "ABS", "INT", "MOD", "POWER", "SQRT", "EXP", "LN", "LOG", "LOG10",

        // text
        "TEXT", "CONCAT", "CONCATENATE", "LEN", "LEFT", "RIGHT", "MID", "UPPER", "LOWER", "TRIM",
        "SUBSTITUTE", "FIND", "SEARCH", "TEXTJOIN", "REPT", "PROPER", "VALUE", "N", "T",

        // date / time (non-volatile: DATE/DATEVALUE/etc. compute from arguments, unlike NOW/TODAY)
        "DATE", "DATEVALUE", "TIME", "TIMEVALUE", "YEAR", "MONTH", "DAY", "HOUR", "MINUTE", "SECOND", "WEEKDAY",

        // type checks
        "ISNUMBER", "ISTEXT", "ISBLANK", "ISERROR",

        // structural (position within an already-fixed range; not volatile like OFFSET/INDIRECT)
        "ROW", "COLUMN", "ROWS", "COLUMNS",
    });

    /// <summary>
    /// Functions confirmed (by measurement) to evaluate in ClosedXML 0.105.1 but excluded from
    /// <see cref="Allowed"/> because they are volatile: their value depends on something other
    /// than their arguments (wall-clock time or pseudo-randomness), which breaks
    /// "text is truth" — re-evaluating the same text would produce a different value.
    /// </summary>
    public static readonly IReadOnlySet<string> ExcludedVolatile = ReadOnlySetCompat.From(new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "RAND", "RANDBETWEEN", "NOW", "TODAY",
        // OFFSET/INDIRECT/CELL/INFO are volatile-class functions in Excel; ClosedXML 0.105.1
        // does not currently evaluate them (measured: NameNotRecognized), but they are excluded
        // by design regardless, per the "don't rely on engine gaps" rule above.
        "OFFSET", "INDIRECT", "CELL", "INFO",
    });

    /// <summary>
    /// Dynamic-array / let-binding functions excluded from <see cref="Allowed"/>. Measured as
    /// NameNotRecognized (LAMBDA: a parse error) in ClosedXML 0.105.1; excluded by design
    /// regardless, since they are part of Excel's dynamic-array model that this tool does not
    /// support (a formula's result must be a single value, not a spill range).
    /// </summary>
    public static readonly IReadOnlySet<string> ExcludedDynamicArray = ReadOnlySetCompat.From(new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "FILTER", "SORT", "SORTBY", "UNIQUE", "SEQUENCE", "LET", "LAMBDA",
    });

    /// <summary>
    /// Functions excluded from <see cref="Allowed"/> by explicit design decision alone (not
    /// measurement): empty as of C7 v1.3 (XLOOKUP, the one function this group ever held, moved
    /// to <see cref="Allowed"/> in v1.3 -- D11). Kept as a named group, not just removed, since
    /// <c>docs/c7-allowed-functions.json</c>'s shape (C7 §5.3) is part of what a consumer reads.
    /// </summary>
    public static readonly IReadOnlySet<string> ExcludedExplicit = ReadOnlySetCompat.From(new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Per-function restrictions an allow-list-membership check cannot express (C7 §5.3): a
    /// function can be in <see cref="Allowed"/> yet still be illegal in some shape. XLOOKUP's
    /// entry mirrors its "default mode only" allowance (D11) -- <c>match_mode</c>/<c>search_mode</c>
    /// arguments (a 5th or 6th argument) are not decidable by this engine's translation.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, FunctionRestriction> Restrictions =
        new Dictionary<string, FunctionRestriction>(StringComparer.OrdinalIgnoreCase)
        {
            ["XLOOKUP"] = new FunctionRestriction(
                argCounts: new[] { 3, 4 },
                note: "Only the default-mode shape is allowed: lookup_value, lookup_array, return_array, and an optional if_not_found. A 5th or 6th argument (match_mode/search_mode) is not supported."),
        };

    /// <summary>Checks <paramref name="formula"/> against <see cref="Restrictions"/> (currently:
    /// XLOOKUP's argument-count limit). This is independent of <see cref="Check"/> (allow-list
    /// membership) -- a formula can pass one and fail the other.</summary>
    public static FormulaRestrictionCheckResult CheckRestrictions(string formula)
    {
        ArgumentGuard.ThrowIfNull(formula, nameof(formula));

        int from = 0;
        while (XLookupCalls.TryFindFirst(formula, from, out XLookupCalls.Call call))
        {
            int argCount = call.Arguments.Count;
            FunctionRestriction restriction = Restrictions["XLOOKUP"];
            if (!restriction.ArgCounts.Contains(argCount))
            {
                return FormulaRestrictionCheckResult.Violation(
                    $"XLOOKUP has {argCount} argument(s); only {string.Join(" or ", restriction.ArgCounts)} are allowed (C7 section 5.3). {restriction.Note}");
            }
            from = call.Start + 1;
        }

        return FormulaRestrictionCheckResult.Ok();
    }

    private static readonly Regex FunctionCallRegex = new(@"([A-Za-z_][A-Za-z0-9_.]*)\s*\(", RegexOptions.Compiled);

    /// <summary>
    /// Checks whether every function called in <paramref name="formula"/> is in the v1 allow
    /// list. String literals are skipped, so a function name that only appears inside a quoted
    /// string (e.g. <c>"Use SUM here"</c>) is not treated as a call.
    /// </summary>
    public static FormulaCheckResult Check(string formula)
    {
        ArgumentGuard.ThrowIfNull(formula, nameof(formula));

        string withoutStrings = FormulaTextUtil.BlankOutStringLiterals(formula);
        var rejected = new List<string>();

        foreach (Match m in FunctionCallRegex.Matches(withoutStrings))
        {
            string name = m.Groups[1].Value;
            if (!Allowed.Contains(name))
            {
                rejected.Add(name);
            }
        }

        return rejected.Count == 0
            ? FormulaCheckResult.Ok()
            : FormulaCheckResult.Rejected(rejected);
    }
}
