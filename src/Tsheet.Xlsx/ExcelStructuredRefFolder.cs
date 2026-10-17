using System.Text;
using Tsheet.Formula;

namespace Tsheet.Xlsx;

/// <summary>
/// task012 A1-A4: folds a *real Excel-authored* formula's references into C7's normal form,
/// before <see cref="StructuredReferenceConverter.CollapseToStructuredRef"/> ever sees the text.
///
/// This is a different transform from <see cref="StructuredReferenceConverter"/>, which converts
/// between C7's structured references and the *xlsx-side A1 form tsheet itself writes*. A workbook
/// tsheet did not generate was never round-tripped through that A1 expansion -- its formulas are
/// however the original author (or Excel's own autocomplete) happened to type them, which measured
/// 2026-09-10 (spikes/task012-eval) includes three shapes C7's structured-reference syntax cannot
/// parse as-is:
/// - <c>Table1[[#This Row],[Col]]</c> -- the compound "this row" form Excel's own UI produces
///   (equivalent to <c>[@Col]</c>, C7 §5.1's explicit "畳んで保存する" exception for [#This Row]).
/// - <c>Table1[Col]</c> where <c>Table1</c> is the xlsx's own internal table (ListObject) name,
///   not a C7 section name -- resolved via <paramref name="excelTableNameToSheet"/> (measured: a
///   table's host sheet is available directly off the object model, <c>ws.Tables</c>, no raw XML
///   needed).
/// - <c>OtherSheet!A:A</c> -- a plain A1 whole-column reference into another sheet, not a
///   structured reference at all. C7 §5.1 only ever stores this as <c>OtherSheet[Column]</c>
///   (A1 column letters are not stable under a column insert); the column *name* is resolved from
///   that sheet's own header, which the importer has already determined for every sheet before any
///   formula folding runs (see XlsxImporter's two-pass structure).
///
/// A reference this cannot resolve (unknown table/sheet name, a column letter past that sheet's
/// header, an unsupported item specifier, a multi-column range) is left exactly as found. It is
/// never invented (D10's "捏造しない"): the caller's existing allow-list/scope validation rejects
/// whatever is left over -- a bare Excel table name is not a known C7 section, so it fails as
/// "unknown section", and a lone <c>!</c> still fails C7 §5.1's cross-sheet-A1 check -- and the
/// formula is dropped and reported with its *original* text (A5), the same path every other
/// unfoldable formula already takes.
/// </summary>
internal static class ExcelStructuredRefFolder
{
    internal static string Fold(
        string formula,
        string ownerSheetName,
        IReadOnlyDictionary<string, string> excelTableNameToSheet,
        IReadOnlyDictionary<string, TableContext> allTables)
    {
        ArgumentNullException.ThrowIfNull(formula);
        ArgumentNullException.ThrowIfNull(ownerSheetName);
        ArgumentNullException.ThrowIfNull(excelTableNameToSheet);
        ArgumentNullException.ThrowIfNull(allTables);

        var sb = new StringBuilder(formula.Length);
        int i = 0;
        bool inString = false;

        while (i < formula.Length)
        {
            char c = formula[i];

            if (inString)
            {
                sb.Append(c);
                if (c == '"')
                {
                    if (i + 1 < formula.Length && formula[i + 1] == '"')
                    {
                        sb.Append('"');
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
                sb.Append(c);
                i++;
                continue;
            }

            bool boundaryOk = i == 0 || !IsIdentContinuation(formula[i - 1]);

            if (boundaryOk && TryParseStructuredRef(formula, i, out int matchLength1, out string? tableIdent, out RefShape shape, out string? columnName))
            {
                sb.Append(FormatStructuredRef(formula, i, matchLength1, ownerSheetName, excelTableNameToSheet, tableIdent, shape, columnName));
                i += matchLength1;
                continue;
            }

            if (boundaryOk && (c == '\'' || IsIdentStartChar(c))
                && TryParseSheetQualifiedWholeColumn(formula, i, out int matchLength2, out string? sheetName, out string? colLetters))
            {
                sb.Append(FormatSheetQualified(formula, i, matchLength2, allTables, sheetName!, colLetters!));
                i += matchLength2;
                continue;
            }

            // task028 A1/D30: a whole-column reference with no sheet qualifier at all
            // (`G:G`) is the *own* section's column -- the qualifier is just omitted, not a
            // different shape (C7 §5.1, v1.7: "節名が省かれているだけ"). Tried only after the
            // sheet-qualified attempt above has already failed, so `chip_data!A:A` is still
            // matched as sheet-qualified first and never reaches here.
            if (boundaryOk && (c == '$' || IsAsciiLetter(c))
                && TryParseBareWholeColumn(formula, i, out int matchLength3, out string? bareColLetters))
            {
                sb.Append(FormatOwnSectionWholeColumn(formula, i, matchLength3, ownerSheetName, allTables, bareColLetters!));
                i += matchLength3;
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private enum RefShape { WholeColumn, ThisRow }

    /// <summary>
    /// Recognizes <c>Ident?[Col]</c>, <c>Ident?[[Col Name]]</c>, <c>Ident?[@Col]</c>,
    /// <c>Ident?[@[Col Name]]</c>, and the compound this-row form
    /// <c>Ident?[[#This Row],[Col]]</c> / <c>Ident?[[#This Row],[[Col Name]]]</c>. Anything else
    /// that starts with an identifier-then-<c>[</c> or a bare <c>[</c> (a standalone item
    /// specifier, a multi-column range, an unrecognized compound) is reported as no match, so the
    /// caller copies it through unchanged one character at a time -- which, for a bracket
    /// structure, still reproduces the original text exactly, and leaves it for the caller's
    /// existing scope/allow-list validation to reject with its own specific message rather than
    /// this scanner inventing one.
    /// </summary>
    private static bool TryParseStructuredRef(
        string s, int pos, out int matchLength, out string? tableIdent, out RefShape shape, out string? columnName)
    {
        matchLength = 0;
        tableIdent = null;
        shape = RefShape.WholeColumn;
        columnName = null;

        int p = pos;
        int identStart = -1, identEnd = -1;

        if (IsIdentStartChar(s[p]))
        {
            int q = p;
            while (q < s.Length && IsIdentChar(s[q]))
            {
                q++;
            }
            if (q >= s.Length || s[q] != '[')
            {
                return false;
            }
            identStart = p;
            identEnd = q;
            p = q;
        }
        else if (s[p] != '[')
        {
            return false;
        }

        string? ident = identStart >= 0 ? s.Substring(identStart, identEnd - identStart) : null;

        p++; // consume outer '['
        if (p >= s.Length)
        {
            return false;
        }

        if (s[p] == '@')
        {
            p++;
            if (!TryReadColumnNameToken(s, ref p, out string? col))
            {
                return false;
            }
            if (p >= s.Length || s[p] != ']')
            {
                return false;
            }
            p++;
            matchLength = p - pos;
            tableIdent = ident;
            shape = RefShape.ThisRow;
            columnName = col;
            return true;
        }

        if (s[p] == '#')
        {
            // Standalone [#Something] (no column) -- never folded here; C7 §5.1 forbids every
            // item specifier except [#This Row], and that one only appears in the compound form
            // handled below. Left unmatched so the caller passes it through untouched.
            return false;
        }

        if (s[p] == '[')
        {
            int nameStart = p + 1;
            int closeIdx1 = s.IndexOf(']', nameStart);
            if (closeIdx1 < 0)
            {
                return false;
            }
            string inner1 = s.Substring(nameStart, closeIdx1 - nameStart);
            int after1 = closeIdx1 + 1;

            if (after1 < s.Length && s[after1] == ']')
            {
                // [[Col Name]] -- bracket-escaped whole-column reference. after1 already points
                // at (and the condition above already confirmed) the outer closing ']'.
                p = after1 + 1;
                matchLength = p - pos;
                tableIdent = ident;
                shape = RefShape.WholeColumn;
                columnName = inner1;
                return true;
            }

            if (after1 < s.Length && s[after1] == ',' && after1 + 1 < s.Length && s[after1 + 1] == '['
                && string.Equals(inner1.Trim(), "#This Row", StringComparison.OrdinalIgnoreCase))
            {
                // [[#This Row],[Col]] -- outer-open, [#This Row], ',', [Col], outer-close: exactly
                // one closing ']' follows Col's own closing bracket.
                int nameStart2 = after1 + 2;
                int closeIdx2 = s.IndexOf(']', nameStart2);
                if (closeIdx2 < 0)
                {
                    return false;
                }
                string inner2 = s.Substring(nameStart2, closeIdx2 - nameStart2);
                int after2 = closeIdx2 + 1;
                if (after2 >= s.Length || s[after2] != ']')
                {
                    return false;
                }
                p = after2 + 1;
                matchLength = p - pos;
                tableIdent = ident;
                shape = RefShape.ThisRow;
                columnName = inner2;
                return true;
            }

            // Anything else starting with a nested '[' (a multi-column range [[C1]:[C2]], or a
            // compound with some other item specifier) is not recognized here -- pass through.
            return false;
        }

        // Plain Ident[Col] (unescaped column name, no inner brackets at all).
        {
            int nameStart = p;
            while (p < s.Length && s[p] != ']' && s[p] != '[')
            {
                p++;
            }
            if (p >= s.Length || p == nameStart || s[p] != ']')
            {
                return false;
            }
            string col = s.Substring(nameStart, p - nameStart);
            p++;
            matchLength = p - pos;
            tableIdent = ident;
            shape = RefShape.WholeColumn;
            columnName = col;
            return true;
        }
    }

    private static bool TryReadColumnNameToken(string s, ref int p, out string? name)
    {
        name = null;
        if (p < s.Length && s[p] == '[')
        {
            int nameStart = p + 1;
            int closeIdx = s.IndexOf(']', nameStart);
            if (closeIdx < 0)
            {
                return false;
            }
            name = s.Substring(nameStart, closeIdx - nameStart);
            p = closeIdx + 1;
            return true;
        }
        int start = p;
        while (p < s.Length && s[p] != ']' && s[p] != '[')
        {
            p++;
        }
        if (p == start)
        {
            return false;
        }
        name = s.Substring(start, p - start);
        return true;
    }

    private static string FormatStructuredRef(
        string original, int pos, int matchLength, string ownerSheetName,
        IReadOnlyDictionary<string, string> excelTableNameToSheet,
        string? tableIdent, RefShape shape, string? columnName)
    {
        string sectionName;
        if (tableIdent is null)
        {
            // Already-bare [@Col]/[Col] -- own section implicitly (already C7-legal; reformatting
            // still reproduces the same text).
            sectionName = ownerSheetName;
        }
        else if (excelTableNameToSheet.TryGetValue(tableIdent, out string? hostSheet))
        {
            sectionName = hostSheet;
        }
        else
        {
            // Unknown Excel table name -- cannot resolve; leave the original text alone so the
            // caller's scope check rejects it as an unknown section rather than this folder
            // inventing a section name (D10's "捏造しない").
            return original.Substring(pos, matchLength);
        }

        string columnToken = FormatColumnToken(columnName!, isThisRow: shape == RefShape.ThisRow);
        return string.Equals(sectionName, ownerSheetName, StringComparison.Ordinal)
            ? columnToken
            : sectionName + columnToken;
    }

    /// <summary>Recognizes <c>Ident!Col:Col</c> / <c>'Quoted Sheet'!Col:Col</c> -- the one A1
    /// cross-sheet shape task012 A3 asks to fold (a whole-column reference; C7 §5.1 has no
    /// per-cell cross-section form). Anything else sheet-qualified (a single cell, a bounded row
    /// range) is not recognized, so it is left for the existing '!' scope check to reject.</summary>
    private static bool TryParseSheetQualifiedWholeColumn(
        string s, int pos, out int matchLength, out string? sheetName, out string? colLetters)
    {
        matchLength = 0;
        sheetName = null;
        colLetters = null;
        int p = pos;

        if (s[p] == '\'')
        {
            p++;
            var sb = new StringBuilder();
            bool closed = false;
            while (p < s.Length)
            {
                if (s[p] == '\'')
                {
                    if (p + 1 < s.Length && s[p + 1] == '\'')
                    {
                        sb.Append('\'');
                        p += 2;
                        continue;
                    }
                    p++;
                    closed = true;
                    break;
                }
                sb.Append(s[p]);
                p++;
            }
            if (!closed)
            {
                return false;
            }
            sheetName = sb.ToString();
        }
        else
        {
            int start = p;
            p++;
            while (p < s.Length && IsIdentChar(s[p]))
            {
                p++;
            }
            sheetName = s.Substring(start, p - start);
        }

        if (p >= s.Length || s[p] != '!')
        {
            return false;
        }
        p++;

        // task028 B1/D30: Excel authors often type `$` on a whole-column reference out of habit
        // (so a copy-paste doesn't shift); a column-only reference has no row to anchor, so `$`
        // never changes what it means here -- it is skipped, not required to match on both sides.
        if (p < s.Length && s[p] == '$')
        {
            p++;
        }
        int col1Start = p;
        while (p < s.Length && IsAsciiLetter(s[p]))
        {
            p++;
        }
        if (p == col1Start || p - col1Start > 3)
        {
            return false;
        }
        string col1 = s.Substring(col1Start, p - col1Start);
        if (p < s.Length && s[p] == '$')
        {
            p++;
        }

        if (p >= s.Length || s[p] != ':')
        {
            return false;
        }
        p++;

        if (p < s.Length && s[p] == '$')
        {
            p++;
        }
        int col2Start = p;
        while (p < s.Length && IsAsciiLetter(s[p]))
        {
            p++;
        }
        if (p == col2Start || p - col2Start > 3)
        {
            return false;
        }
        string col2 = s.Substring(col2Start, p - col2Start);
        if (p < s.Length && s[p] == '$')
        {
            p++;
        }

        // A trailing digit would mean this is actually a bounded range (e.g. A1:A10), not the
        // whole-column form -- not recognized here.
        if (p < s.Length && char.IsAsciiDigit(s[p]))
        {
            return false;
        }

        if (!string.Equals(col1, col2, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        matchLength = p - pos;
        colLetters = col1;
        return true;
    }

    /// <summary>task028 A1/D30: recognizes a whole-column A1 reference with no sheet qualifier at
    /// all -- <c>G:G</c>, or <c>$G:$G</c> (B1: `$` never changes the meaning). This is the *same*
    /// section's own column, the qualifier just omitted; the caller only tries this after the
    /// sheet-qualified form above has already failed to match, so a real sheet-qualified reference
    /// is never reinterpreted as bare.</summary>
    private static bool TryParseBareWholeColumn(string s, int pos, out int matchLength, out string? colLetters)
    {
        matchLength = 0;
        colLetters = null;
        int p = pos;

        if (p < s.Length && s[p] == '$')
        {
            p++;
        }
        int col1Start = p;
        while (p < s.Length && IsAsciiLetter(s[p]))
        {
            p++;
        }
        if (p == col1Start || p - col1Start > 3)
        {
            return false;
        }
        string col1 = s.Substring(col1Start, p - col1Start);
        if (p < s.Length && s[p] == '$')
        {
            p++;
        }

        if (p >= s.Length || s[p] != ':')
        {
            return false;
        }
        p++;

        if (p < s.Length && s[p] == '$')
        {
            p++;
        }
        int col2Start = p;
        while (p < s.Length && IsAsciiLetter(s[p]))
        {
            p++;
        }
        if (p == col2Start || p - col2Start > 3)
        {
            return false;
        }
        string col2 = s.Substring(col2Start, p - col2Start);
        if (p < s.Length && s[p] == '$')
        {
            p++;
        }

        // A trailing digit or identifier character means this is actually a bounded range or a
        // longer identifier, not the whole-column form -- not recognized here.
        if (p < s.Length && (char.IsAsciiDigit(s[p]) || IsIdentContinuation(s[p])))
        {
            return false;
        }

        if (!string.Equals(col1, col2, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        matchLength = p - pos;
        colLetters = col1;
        return true;
    }

    /// <summary>task028 A1/D30: folds a bare whole-column reference (no sheet qualifier) against
    /// the owning section's own header -- the same resolution <see cref="FormatSheetQualified"/>
    /// does for a foreign sheet, just against <paramref name="ownerSheetName"/> itself, and always
    /// rendered without a section prefix (it already is the owner's own column).</summary>
    private static string FormatOwnSectionWholeColumn(
        string original, int pos, int matchLength, string ownerSheetName,
        IReadOnlyDictionary<string, TableContext> allTables, string colLetters)
    {
        if (allTables.TryGetValue(ownerSheetName, out TableContext? target))
        {
            int sheetCol = A1Reference.ColumnIndex(colLetters);
            string? columnName = target.ColumnNameAt(sheetCol);
            if (columnName is not null)
            {
                return FormatColumnToken(columnName, isThisRow: false);
            }
        }

        // Unresolvable (column past the owner's own header) -- leave the raw A1 text alone; the
        // caller's existing scope check rejects a same-section A1 remnant left unfolded (task028
        // A3/D30).
        return original.Substring(pos, matchLength);
    }

    private static string FormatSheetQualified(
        string original, int pos, int matchLength,
        IReadOnlyDictionary<string, TableContext> allTables, string sheetName, string colLetters)
    {
        if (allTables.TryGetValue(sheetName, out TableContext? target))
        {
            int sheetCol = A1Reference.ColumnIndex(colLetters);
            string? columnName = target.ColumnNameAt(sheetCol);
            if (columnName is not null)
            {
                return sheetName + FormatColumnToken(columnName, isThisRow: false);
            }
        }

        // Unresolvable (unknown sheet, or a column past that sheet's header) -- leave the raw A1
        // text alone; the caller's existing '!' check rejects it as a cross-sheet reference.
        return original.Substring(pos, matchLength);
    }

    private static string FormatColumnToken(string columnName, bool isThisRow)
    {
        bool needsBrackets = columnName.Length == 0 || columnName.Any(NeedsEscaping);
        string inner = needsBrackets ? "[" + columnName + "]" : columnName;
        return isThisRow ? "[@" + inner + "]" : "[" + inner + "]";
    }

    private static bool NeedsEscaping(char ch) =>
        ch is '[' or ']' or '@' or '#' or '\'' or ',' || char.IsWhiteSpace(ch);

    private static bool IsAsciiLetter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static bool IsIdentContinuation(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool IsIdentStartChar(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '.';
}
