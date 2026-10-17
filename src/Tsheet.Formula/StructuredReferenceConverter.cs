using System.Text;
using System.Text.RegularExpressions;

namespace Tsheet.Formula;

/// <summary>
/// Converts formulas between the text-side normal form (structured references, e.g.
/// <c>[@攻撃力] * [@係数]</c> or <c>Table1[攻撃力]</c>) and the xlsx-side form (plain A1,
/// e.g. <c>B5 * C5</c> or <c>B2:B10</c>), in both directions.
///
/// This exists because ClosedXML can write structured references but cannot evaluate them
/// (they resolve to a <c>#REF!</c>-class error); whole-column aggregate forms such as
/// <c>SUM(Table1[col])</c> evaluate fine. A1 expansion is therefore load-bearing, not
/// cosmetic: every formula must go out as A1 and come back as structured references, and the
/// round trip must reproduce the original text byte-for-byte (whitespace included), because a
/// row insertion or table sort must not be able to silently repoint a formula written in A1.
///
/// Scope, deliberately not handled (out of scope for this unit; revisit only if a real
/// formula needs it):
/// - Table item specifiers (<c>[#Headers]</c>, <c>[#Totals]</c>, <c>[#This Row]</c>, ...).
/// - Multi-column structured ranges (<c>Table1[[Col1]:[Col2]]</c>).
/// - References into a *different* table than the one supplied as context (passed through
///   unchanged rather than expanded, since we have no context to resolve them against).
/// - Excel external-workbook references (<c>[Book.xlsx]Sheet!A1</c>); these are rejected
///   structurally by <see cref="FormulaFunctionAllowList"/>'s scope, not by this converter.
/// </summary>
public static class StructuredReferenceConverter
{
    /// <summary>
    /// Expands structured references in <paramref name="formula"/> to A1, for the table row
    /// <paramref name="targetRow"/> (1-based sheet row, used to resolve <c>[@Column]</c>
    /// this-row references). Everything outside a recognized structured reference — including
    /// whitespace, operators, string literals, and any existing A1 references — is copied
    /// through unchanged.
    ///
    /// <paramref name="allTables"/> is C7 v1.3's cross-section reference (§5.1, D12): when a
    /// qualified reference names a *different* section than <paramref name="table"/>, it is
    /// resolved against that section's own <see cref="TableContext"/> in this map (looked up by
    /// <see cref="TableContext.TableName"/>) and expanded to a sheet-qualified A1 whole-column
    /// range, e.g. <c>'OtherSection'!B2:B10</c>. Passing null (or a map that does not contain the
    /// qualifier) preserves this method's original behavior: a reference into a table other than
    /// <paramref name="table"/> is left untouched, since callers with no cross-section context
    /// have no way to resolve it.
    /// </summary>
    /// <exception cref="UnknownColumnException">
    /// A structured reference names a column that does not exist in the section it resolves to.
    /// Unknown columns are a hard failure, not a pass-through: silently leaving
    /// <c>[@NoSuchColumn]</c> untouched would hand ClosedXML text that looks like a formula
    /// but is not one.
    /// </exception>
    public static string ExpandToA1(
        string formula, TableContext table, int targetRow, IReadOnlyDictionary<string, TableContext>? allTables = null)
    {
        ArgumentGuard.ThrowIfNull(formula, nameof(formula));
        ArgumentGuard.ThrowIfNull(table, nameof(table));
        if (targetRow < table.FirstDataRow || targetRow > table.LastDataRow)
        {
            throw new ArgumentOutOfRangeException(nameof(targetRow),
                $"targetRow ({targetRow}) must be within the table's data rows [{table.FirstDataRow}, {table.LastDataRow}].");
        }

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

            if (TryParseStructuredRefAt(formula, i, out int matchLength, out string? tableName, out string columnName, out bool isThisRow))
            {
                bool isOwnTable = tableName is null || string.Equals(tableName, table.TableName, StringComparison.Ordinal);
                TableContext? target = isOwnTable
                    ? table
                    : (allTables is not null && allTables.TryGetValue(tableName!, out TableContext? other) ? other : null);

                if (target is null || (isThisRow && !isOwnTable))
                {
                    // Either an unresolvable qualifier (no cross-section context to resolve it
                    // against -- passed through unchanged, same as this method always did for a
                    // foreign table), or a this-row reference into another section, which has no
                    // defined meaning (C7 §5.1) and should already have been rejected by
                    // FormulaScopeValidator before generation ever runs.
                    sb.Append(c);
                    i++;
                    continue;
                }

                int sheetCol = target.SheetColumnIndex(columnName); // throws UnknownColumnException for unknown names
                string colLetters = A1Reference.ColumnLetters(sheetCol);
                string sheetPrefix = isOwnTable ? string.Empty : QuotedSheetPrefix(target.TableName);

                if (isThisRow)
                {
                    sb.Append(colLetters).Append(targetRow);
                }
                else
                {
                    sb.Append(sheetPrefix).Append(colLetters).Append(target.FirstDataRow)
                        .Append(':').Append(colLetters).Append(target.LastDataRow);
                }

                i += matchLength;
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static string QuotedSheetPrefix(string sheetName) => "'" + sheetName.Replace("'", "''") + "'!";

    /// <summary>
    /// Folds A1 references in <paramref name="a1Formula"/> back into structured references,
    /// using the same <paramref name="table"/> and <paramref name="targetRow"/> that produced
    /// it. A single cell at (<paramref name="targetRow"/>, a table column) becomes
    /// <c>[@Column]</c>; a range spanning exactly the table's full data rows in a single
    /// table column becomes <c>TableName[Column]</c>. A <c>$</c> on a column letter never changes
    /// whether either shape folds (task028 B2/B3/D30: that is an Excel author's habit, not a
    /// different meaning); a <c>$</c> on the ROW of a single cell does -- it pins the reference to
    /// one row, which <c>[@Column]</c> cannot express, so that shape is never folded. References
    /// outside the table are left untouched, as is everything inside string literals.
    ///
    /// A sheet-qualified reference (<c>'Other'!B2:B10</c>, C7 §5.1 v1.3's cross-section A1 form)
    /// is recognized as a single shape, never partially collapsed against <paramref name="table"/>
    /// (treating just the trailing cell/range part as if it belonged to <paramref name="table"/>
    /// would silently produce the *wrong* structured reference whenever the row/column happened to
    /// coincide with one of this table's own cells -- task011 found this the hard way, see its
    /// handoff). <paramref name="allTables"/> (task012, mirrors <see cref="ExpandToA1"/>'s own
    /// parameter) is what lets this method resolve *that* qualifier's own section and fold it to
    /// <c>Section[Column]</c> when it names one of the sections in the map, and the range is
    /// exactly that section's full data-row span in one column (the only shape
    /// <see cref="ExpandToA1"/> ever generates for a cross-section reference). Passing null (or a
    /// map that does not contain the qualifier, or a shape that does not match) preserves this
    /// method's original behavior: the qualified reference is passed through whole, unresolved --
    /// a document round-tripped through this path then either regenerates correctly or fails
    /// loudly at the mandatory re-parse (an unresolved qualified form is not v1-legal on its own),
    /// but never silently.
    /// </summary>
    public static string CollapseToStructuredRef(
        string a1Formula, TableContext table, int targetRow, IReadOnlyDictionary<string, TableContext>? allTables = null)
    {
        ArgumentGuard.ThrowIfNull(a1Formula, nameof(a1Formula));
        ArgumentGuard.ThrowIfNull(table, nameof(table));
        if (targetRow < table.FirstDataRow || targetRow > table.LastDataRow)
        {
            throw new ArgumentOutOfRangeException(nameof(targetRow),
                $"targetRow ({targetRow}) must be within the table's data rows [{table.FirstDataRow}, {table.LastDataRow}].");
        }

        var sb = new StringBuilder(a1Formula.Length);
        int i = 0;
        bool inString = false;

        while (i < a1Formula.Length)
        {
            char c = a1Formula[i];

            if (inString)
            {
                sb.Append(c);
                if (c == '"')
                {
                    if (i + 1 < a1Formula.Length && a1Formula[i + 1] == '"')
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

            bool boundaryOk = i == 0 || !IsIdentContinuation(a1Formula[i - 1]);

            if (boundaryOk && (c == '\'' || IsIdentStartChar(c))
                && TryScanSheetQualifiedReference(a1Formula, i, out int sheetQualifiedLength, out string? qualifiedSheetName, out Match? qualifiedMatch, out bool qualifiedIsRange))
            {
                string? collapsedForeign = allTables is not null && qualifiedSheetName is not null && qualifiedMatch is not null
                    ? TryCollapseForeignReference(qualifiedSheetName, qualifiedMatch, qualifiedIsRange, allTables)
                    : null;
                sb.Append(collapsedForeign ?? a1Formula.Substring(i, sheetQualifiedLength));
                i += sheetQualifiedLength;
                continue;
            }

            if (boundaryOk && (char.IsLetter(c) || c == '$'))
            {
                Match rangeMatch = RangeRefRegex.Match(a1Formula, i);
                if (rangeMatch.Success && rangeMatch.Index == i)
                {
                    int afterEnd = i + rangeMatch.Length;
                    bool trailingOk = afterEnd >= a1Formula.Length
                        || !(IsIdentContinuation(a1Formula[afterEnd]) || a1Formula[afterEnd] == '(');

                    if (trailingOk)
                    {
                        string? collapsed = TryCollapseRange(rangeMatch, table);
                        sb.Append(collapsed ?? a1Formula.Substring(i, rangeMatch.Length));
                        i = afterEnd;
                        continue;
                    }
                }

                Match cellMatch = CellRefRegex.Match(a1Formula, i);
                if (cellMatch.Success && cellMatch.Index == i)
                {
                    int afterEnd = i + cellMatch.Length;
                    bool trailingOk = afterEnd >= a1Formula.Length
                        || !(IsIdentContinuation(a1Formula[afterEnd]) || a1Formula[afterEnd] == '(' || a1Formula[afterEnd] == ':');

                    if (trailingOk)
                    {
                        string? collapsed = TryCollapseCell(cellMatch, table, targetRow);
                        sb.Append(collapsed ?? a1Formula.Substring(i, cellMatch.Length));
                        i = afterEnd;
                        continue;
                    }
                }
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    /// <summary>Recognizes a sheet-qualified A1 reference -- <c>'Quoted Name'!B2:B10</c> or
    /// <c>Bare!B5</c> -- as a single shape, so <see cref="CollapseToStructuredRef"/> can pass it
    /// through whole instead of risking a partial match on just the trailing cell/range (see that
    /// method's doc comment). Returns false for anything that isn't this exact shape (including a
    /// bare identifier not followed by <c>!</c>, or a sheet qualifier not followed by a
    /// recognizable cell/range), in which case the caller's normal unqualified-reference handling
    /// runs instead. <paramref name="sheetName"/> and <paramref name="cellOrRangeMatch"/>/
    /// <paramref name="isRange"/> (task012) are the parsed qualifier and target, for
    /// <see cref="TryCollapseForeignReference"/> to attempt resolving against
    /// <c>allTables</c> -- populated whenever this returns true, regardless of whether the caller
    /// ends up able to resolve them.</summary>
    private static bool TryScanSheetQualifiedReference(
        string s, int pos, out int matchLength, out string? sheetName, out Match? cellOrRangeMatch, out bool isRange)
    {
        matchLength = 0;
        sheetName = null;
        cellOrRangeMatch = null;
        isRange = false;
        int p = pos;

        if (s[p] == '\'')
        {
            p++;
            var nameBuilder = new StringBuilder();
            bool closed = false;
            while (p < s.Length)
            {
                if (s[p] == '\'')
                {
                    if (p + 1 < s.Length && s[p + 1] == '\'')
                    {
                        nameBuilder.Append('\'');
                        p += 2;
                        continue;
                    }
                    p++;
                    closed = true;
                    break;
                }
                nameBuilder.Append(s[p]);
                p++;
            }
            if (!closed)
            {
                return false;
            }
            sheetName = nameBuilder.ToString();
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
        p++; // consume '!'

        Match rangeMatch = RangeRefRegex.Match(s, p);
        if (rangeMatch.Success && rangeMatch.Index == p)
        {
            matchLength = p + rangeMatch.Length - pos;
            cellOrRangeMatch = rangeMatch;
            isRange = true;
            return true;
        }
        Match cellMatch = CellRefRegex.Match(s, p);
        if (cellMatch.Success && cellMatch.Index == p)
        {
            matchLength = p + cellMatch.Length - pos;
            cellOrRangeMatch = cellMatch;
            isRange = false;
            return true;
        }
        sheetName = null;
        return false;
    }

    /// <summary>task012 (C1): resolves a sheet-qualified A1 reference against another section's
    /// own <see cref="TableContext"/>, when it is exactly the whole-column shape
    /// <see cref="ExpandToA1"/> generates for a cross-section reference (a single column spanning
    /// that section's full data-row range) -- the only shape a cross-section reference ever takes
    /// (C7 §5.1: no per-cell/this-row form is defined for another section). Anything else (a
    /// single cell, a bounded row range, an unknown sheet name, a column past that section's
    /// header) returns null so the caller falls back to passing the original text through
    /// unresolved.</summary>
    private static string? TryCollapseForeignReference(
        string sheetName, Match match, bool isRange, IReadOnlyDictionary<string, TableContext> allTables)
    {
        if (!isRange || !allTables.TryGetValue(sheetName, out TableContext? target))
        {
            return null;
        }

        string col1 = match.Groups["col1"].Value;
        string col2 = match.Groups["col2"].Value;
        int row1 = int.Parse(match.Groups["row1"].Value);
        int row2 = int.Parse(match.Groups["row2"].Value);

        if (!string.Equals(col1, col2, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        if (row1 != target.FirstDataRow || row2 != target.LastDataRow)
        {
            return null;
        }

        int sheetCol = A1Reference.ColumnIndex(col1);
        string? columnName = target.ColumnNameAt(sheetCol);
        if (columnName is null)
        {
            return null;
        }

        return target.TableName + FormatColumnRef(columnName, isThisRow: false);
    }

    private static string? TryCollapseRange(Match rangeMatch, TableContext table)
    {
        string col1 = rangeMatch.Groups["col1"].Value;
        string col2 = rangeMatch.Groups["col2"].Value;
        int row1 = int.Parse(rangeMatch.Groups["row1"].Value);
        int row2 = int.Parse(rangeMatch.Groups["row2"].Value);

        if (!string.Equals(col1, col2, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int sheetCol = A1Reference.ColumnIndex(col1);
        string? columnName = table.ColumnNameAt(sheetCol);
        if (columnName is null)
        {
            return null;
        }

        if (row1 != table.FirstDataRow || row2 != table.LastDataRow)
        {
            return null;
        }

        return table.TableName + FormatColumnRef(columnName, isThisRow: false);
    }

    private static string? TryCollapseCell(Match cellMatch, TableContext table, int targetRow)
    {
        // ★★ task028 B3/D30 の訂正 (2026-09-21): `$` on the COLUMN (`$A3`) is habit and
        // changes nothing -- the row is still relative, so it still means "this row", exactly what
        // `[@Column]` means. `$` on the ROW (`A$3`, `$A$3`) is NOT habit: it pins that reference to
        // one specific row, so it keeps pointing at row 3 from every other row -- folding it to
        // `[@Column]` would silently turn "always row 3" into "whatever row I am on". That is a
        // different formula, so it is left alone and the existing §5.1 check rejects it, which is
        // what happened before this task too.
        // ★ The original task028 instruction said to treat `$A$3` like `A3`; that instruction was
        // the owner's and it was wrong. This is not a defect in the delivered work.
        if (cellMatch.Groups["dollar2"].Value.Length > 0)
        {
            return null;
        }

        string col = cellMatch.Groups["col"].Value;
        int row = int.Parse(cellMatch.Groups["row"].Value);

        int sheetCol = A1Reference.ColumnIndex(col);
        string? columnName = table.ColumnNameAt(sheetCol);
        if (columnName is null || row != targetRow)
        {
            return null;
        }

        return FormatColumnRef(columnName, isThisRow: true);
    }

    private static string FormatColumnRef(string columnName, bool isThisRow)
    {
        bool needsBrackets = columnName.Length == 0 || columnName.Any(NeedsEscaping);
        string inner = needsBrackets ? "[" + columnName + "]" : columnName;
        return isThisRow ? "[@" + inner + "]" : "[" + inner + "]";
    }

    private static bool NeedsEscaping(char ch) =>
        ch is '[' or ']' or '@' or '#' or '\'' or ',' || char.IsWhiteSpace(ch);

    private static bool IsIdentContinuation(char c) => char.IsLetterOrDigit(c) || c == '_';

    // task028 B2/D30: `$` (on either endpoint, column or row) never changes what a bounded range
    // means, so it is optional and ignored -- the only thing that decides whether a range folds is
    // whether it spans exactly one table column and the table's own full data-row range
    // (TryCollapseRange / TryCollapseForeignReference).
    private static readonly Regex RangeRefRegex = new(
        @"\G\$?(?<col1>[A-Za-z]{1,3})\$?(?<row1>[0-9]+):\$?(?<col2>[A-Za-z]{1,3})\$?(?<row2>[0-9]+)",
        RegexOptions.Compiled);

    private static readonly Regex CellRefRegex = new(
        @"\G(?<dollar1>\$?)(?<col>[A-Za-z]{1,3})(?<dollar2>\$?)(?<row>[0-9]+)",
        RegexOptions.Compiled);

    /// <summary>
    /// Tries to parse a structured reference starting exactly at <paramref name="pos"/>.
    /// Recognizes <c>[@Col]</c>, <c>[@[Col Name]]</c>, <c>Table[Col]</c>, <c>Table[[Col Name]]</c>,
    /// <c>Table[@Col]</c> and <c>Table[@[Col Name]]</c>. Anything else (unsupported structured-
    /// reference shapes, or a plain identifier/bracket that isn't one) is reported as no match,
    /// so the caller copies the source text through unchanged rather than risk corrupting it.
    /// </summary>
    private static bool TryParseStructuredRefAt(
        string s, int pos, out int matchLength, out string? tableName, out string columnName, out bool isThisRow)
    {
        matchLength = 0;
        tableName = null;
        columnName = string.Empty;
        isThisRow = false;

        int p = pos;
        int identStart = -1;
        int identEnd = -1;

        if (IsIdentStartChar(s[p]))
        {
            identStart = p;
            int q = p;
            while (q < s.Length && IsIdentChar(s[q]))
            {
                q++;
            }
            identEnd = q;

            if (q < s.Length && s[q] == '[')
            {
                p = q;
            }
            else
            {
                return false;
            }
        }
        else if (s[p] != '[')
        {
            return false;
        }

        p++; // consume '['
        if (p >= s.Length)
        {
            return false;
        }

        bool thisRow = false;
        if (s[p] == '@')
        {
            thisRow = true;
            p++;
        }

        string colName;
        if (p < s.Length && s[p] == '[')
        {
            int nameStart = p + 1;
            int closeIdx = s.IndexOf(']', nameStart);
            if (closeIdx < 0)
            {
                return false;
            }
            colName = s.Substring(nameStart, closeIdx - nameStart);
            p = closeIdx + 1;
            if (p >= s.Length || s[p] != ']')
            {
                return false;
            }
            p++; // consume outer ']'
        }
        else
        {
            int nameStart = p;
            while (p < s.Length && !IsColumnTerminator(s[p]))
            {
                p++;
            }
            if (p >= s.Length || s[p] != ']')
            {
                return false;
            }
            colName = s.Substring(nameStart, p - nameStart);
            if (colName.Length == 0)
            {
                return false;
            }
            p++; // consume ']'
        }

        matchLength = p - pos;
        tableName = identStart >= 0 ? s.Substring(identStart, identEnd - identStart) : null;
        columnName = colName;
        isThisRow = thisRow;
        return true;
    }

    private static bool IsIdentStartChar(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '.';

    private static bool IsColumnTerminator(char c) =>
        c is ']' or '[' or '@' or '#' or '\'' or ',' || char.IsWhiteSpace(c);
}
