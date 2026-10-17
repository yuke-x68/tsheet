using System.Text;
using System.Text.RegularExpressions;

namespace Tsheet.Formula;

/// <summary>
/// Locates <c>XLOOKUP(...)</c> calls in formula text (outside string literals) and splits their
/// top-level arguments. Shared by <see cref="FormulaFunctionAllowList.CheckRestrictions"/> (C7
/// §5.3's argument-count restriction) and <see cref="XLookupTranslator"/> (D11's internal-only
/// INDEX/MATCH translation) so both agree on exactly what counts as "an XLOOKUP call" and how its
/// arguments are split.
///
/// Operates on prefix-free formula text (no <c>_xlfn.</c>), the same normal form the rest of this
/// library uses -- callers strip that prefix first (<c>Tsheet.Xlsx.XlfnPrefix</c>).
/// </summary>
internal static class XLookupCalls
{
    private static readonly Regex NameRegex = new(@"\bXLOOKUP\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal readonly record struct Call(int Start, int OpenParen, int CloseParen, IReadOnlyList<string> Arguments);

    /// <summary>
    /// Finds the first <c>XLOOKUP(</c> call starting at or after <paramref name="from"/>. Returns
    /// false if none remain (including when a call's parentheses never balance, which should not
    /// happen for a formula that already passed the rest of this library's checks -- treated as
    /// "no call found" rather than throwing, since this is a scan, not a validator).
    /// </summary>
    internal static bool TryFindFirst(string formula, int from, out Call call)
    {
        string blanked = FormulaTextUtil.BlankOutStringLiterals(formula);
        Match m = NameRegex.Match(blanked, from);
        if (!m.Success)
        {
            call = default;
            return false;
        }

        int openParen = m.Index + m.Length - 1;
        int depth = 1;
        int i = openParen + 1;
        bool inString = false;
        while (i < formula.Length && depth > 0)
        {
            char c = formula[i];
            if (inString)
            {
                if (c == '"')
                {
                    if (i + 1 < formula.Length && formula[i + 1] == '"')
                    {
                        i += 2;
                        continue;
                    }
                    inString = false;
                }
                i++;
                continue;
            }
            if (c == '"')
            {
                inString = true;
                i++;
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')') depth--;
            i++;
        }

        if (depth != 0)
        {
            call = default;
            return false;
        }

        int closeParen = i - 1;
        IReadOnlyList<string> args = SplitTopLevelArguments(formula, openParen, closeParen);
        call = new Call(m.Index, openParen, closeParen, args);
        return true;
    }

    /// <summary>Splits the text strictly between <paramref name="openParen"/> and
    /// <paramref name="closeParen"/> at top-level commas (paren <em>and bracket</em> depth 0,
    /// outside string literals).
    ///
    /// ★ Brackets matter: a structured reference can carry a comma of its own —
    /// <c>Table1[[#This Row],[親タグID]]</c> is <em>one</em> argument, and real Excel writes exactly
    /// that shape. Counting only parentheses made a 4-argument XLOOKUP look like 5 and the
    /// restriction check rejected it with a reason that was simply wrong (measured on real data
    /// 2026-09-10). A wrong reason is worse than a wrong outcome here: the report is the interface.</summary>
    internal static List<string> SplitTopLevelArguments(string formula, int openParen, int closeParen)
    {
        var args = new List<string>();
        if (closeParen == openParen + 1)
        {
            return args; // XLOOKUP() -- zero arguments
        }

        int depth = 0;
        bool inString = false;
        int start = openParen + 1;
        for (int i = start; i < closeParen; i++)
        {
            char c = formula[i];
            if (inString)
            {
                if (c == '"')
                {
                    if (i + 1 < closeParen && formula[i + 1] == '"')
                    {
                        i++;
                        continue;
                    }
                    inString = false;
                }
                continue;
            }
            if (c == '"') { inString = true; continue; }
            else if (c == '(' || c == '[') depth++;
            else if (c == ')' || c == ']') depth--;
            else if (c == ',' && depth == 0)
            {
                args.Add(formula.Substring(start, i - start));
                start = i + 1;
            }
        }
        args.Add(formula.Substring(start, closeParen - start));
        return args;
    }

    /// <summary>Inserts <c>_xlfn.</c> immediately before every XLOOKUP call in <paramref
    /// name="formula"/> -- ClosedXML does this automatically when a formula is set via
    /// <c>IXLCell.FormulaA1</c> (measured), but the xlsx-generation path for XLOOKUP cells writes
    /// the original (untranslated) formula text directly into the saved package's raw XML,
    /// bypassing that mechanism (C3/C5), so it has to reproduce the prefix itself.</summary>
    internal static string AddXlfnPrefix(string formula)
    {
        var sb = new StringBuilder();
        int last = 0;
        int from = 0;
        while (TryFindFirst(formula, from, out Call call))
        {
            sb.Append(formula, last, call.Start - last);
            sb.Append("_xlfn.");
            last = call.Start;
            from = call.Start + 1;
        }
        sb.Append(formula, last, formula.Length - last);
        return sb.ToString();
    }
}
