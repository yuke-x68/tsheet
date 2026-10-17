namespace Tsheet.Formula;

/// <summary>
/// Checks a structured-reference formula (C7 §5.1 text-side normal form) against the v1.3 scope
/// restrictions: no external-workbook or A1-form cross-sheet references, no table item specifiers
/// (<c>[#Headers]</c> etc., <c>[#This Row]</c> included -- folding it to <c>[@Column]</c> is an
/// import-time concern, not this validator's), no multi-column structured ranges
/// (<c>Table1[[Col1]:[Col2]]</c>). These are rejected outright rather than silently passed
/// through.
///
/// C7 v1.3 (§5.1, D12) allows a structured reference to name a *different* section in the same
/// file (<c>OtherSection[Column]</c>), provided that section and column actually exist --
/// <paramref name="knownSections"/> is what makes that decidable, since a single formula's text
/// carries no information about the rest of the file. A section is independently *parseable*
/// (C7 §2) but, once it references another section, no longer independently *evaluable* (C7
/// §5.1); that trade-off is the contract's, not this validator's to soften.
///
/// This is a distinct concern from <see cref="StructuredReferenceConverter"/> (which converts
/// between structured references and A1 for xlsx generation/read-back, and by design passes
/// unrecognized shapes through unchanged so it never corrupts text it doesn't understand) and
/// from <see cref="FormulaFunctionAllowList"/> (which checks function names and per-function
/// restrictions, not reference shapes). A formula must pass all of these to be v1.3-legal.
/// </summary>
public static class FormulaScopeValidator
{
    /// <summary>
    /// Scans <paramref name="formula"/> for out-of-v1.3-scope reference shapes. <paramref
    /// name="ownerName"/> is the name of the section (table/sheet) the formula belongs to.
    /// <paramref name="knownSections"/> maps every table section's name (in the whole file, not
    /// just <paramref name="ownerName"/>) to its column names, so a qualified reference can be
    /// checked against the section and column it actually names, whether that section is
    /// <paramref name="ownerName"/> itself or another one (C7 §5.1, v1.3).
    /// </summary>
    public static FormulaScopeCheckResult CheckV1Scope(
        string formula, string ownerName, IReadOnlyDictionary<string, IReadOnlySet<string>> knownSections)
    {
        ArgumentGuard.ThrowIfNull(formula, nameof(formula));
        ArgumentGuard.ThrowIfNull(ownerName, nameof(ownerName));
        ArgumentGuard.ThrowIfNull(knownSections, nameof(knownSections));

        int i = 0;
        bool inString = false;

        while (i < formula.Length)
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

            if (c == '!')
            {
                return FormulaScopeCheckResult.Violation(
                    "Cross-sheet reference ('!') is out of v1 scope (C7 section 5.1); a cross-section reference must be written as a structured reference ('Section[Column]'), not an A1-form sheet reference, and an external-workbook reference is never allowed.");
            }

            if (TryScanBracketRef(formula, i, ownerName, knownSections, out int matchLength, out string? violation))
            {
                if (violation is not null)
                {
                    return FormulaScopeCheckResult.Violation(violation);
                }
                i += matchLength;
                continue;
            }

            // task028 A1-A4/D30: a same-section A1 reference (`G:G`, `A3`, ...) has no leading
            // identifier and no `!`, so neither the check above nor the blanket `!` check ever
            // saw it -- it used to pass straight through (R22's real bug). It is never a saved
            // form (C7 §5.1, v1.7): it must already have been folded to `[Column]`/`[@Column]` by
            // `import`, so any survivor here is rejected the same way an unresolvable cross-sheet
            // reference already is.
            bool boundaryOk = i == 0 || !IsIdentChar(formula[i - 1]);
            if (boundaryOk && (c == '$' || IsAsciiLetter(c))
                && TryScanBareA1Reference(formula, i, out string? bareToken))
            {
                return FormulaScopeCheckResult.Violation(
                    $"Same-section A1 reference '{bareToken}' is out of v1 scope (C7 section 5.1); " +
                    "it is not a saved form and must already be folded to a structured reference " +
                    "('[Column]' or '[@Column]') -- re-run 'import' on the source workbook so it " +
                    "folds automatically, or rewrite this formula by hand using the structured form.");
            }

            i++;
        }

        return FormulaScopeCheckResult.Ok();
    }

    /// <summary>
    /// Recognizes a bare (no sheet/section qualifier) A1-shaped reference starting exactly at
    /// <paramref name="pos"/> -- a whole column (<c>G:G</c>, <c>$G:$G</c>) or a single cell
    /// (<c>A3</c>, <c>$A$3</c>). Both shapes are always out of v1.3 scope on their own (C7 §5.1,
    /// v1.7): a legal same-section reference is always bracket-shaped (<c>[Column]</c>/
    /// <c>[@Column]</c>), so anything matching this shape at all is a fold that never happened.
    /// Returns false for anything that isn't this shape (including a token that turns out to be a
    /// function name, caught by the trailing-<c>(</c> check), in which case the caller just
    /// advances one character, exactly like <see cref="TryScanBracketRef"/>.
    /// </summary>
    private static bool TryScanBareA1Reference(string s, int pos, out string? token)
    {
        token = null;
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
        if (p < s.Length && s[p] == '$')
        {
            p++;
        }

        if (p < s.Length && s[p] == ':')
        {
            int afterColon = p + 1;
            int q = afterColon;
            if (q < s.Length && s[q] == '$')
            {
                q++;
            }
            int col2Start = q;
            while (q < s.Length && IsAsciiLetter(s[q]))
            {
                q++;
            }
            if (q == col2Start || q - col2Start > 3)
            {
                return false;
            }
            if (q < s.Length && s[q] == '$')
            {
                q++;
            }
            if (q < s.Length && (IsIdentChar(s[q]) || s[q] == '('))
            {
                return false;
            }
            token = s.Substring(pos, q - pos);
            return true;
        }

        int rowStart = p;
        while (p < s.Length && IsAsciiDigit(s[p]))
        {
            p++;
        }
        if (p == rowStart)
        {
            return false;
        }
        if (p < s.Length && (IsIdentChar(s[p]) || s[p] == '('))
        {
            return false;
        }
        token = s.Substring(pos, p - pos);
        return true;
    }

    private static bool IsAsciiLetter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    /// <summary>
    /// Tries to recognize a structured-reference-shaped token starting exactly at
    /// <paramref name="pos"/> (optionally section-qualified, this-row or whole-column, plain or
    /// bracket-escaped column name). Returns true whenever such a shape was recognized --
    /// <paramref name="violation"/> is non-null when the shape is out of v1.3 scope, null when it
    /// is a legal in-scope reference. Anything that isn't one of these recognized shapes at all
    /// (including a plain identifier, or a bracket that doesn't close) yields false, and the
    /// caller just advances one character -- this validator only judges shapes it recognizes,
    /// exactly like <see cref="StructuredReferenceConverter"/>'s own scanner.
    /// </summary>
    private static bool TryScanBracketRef(
        string s, int pos, string ownerName, IReadOnlyDictionary<string, IReadOnlySet<string>> knownSections,
        out int matchLength, out string? violation)
    {
        matchLength = 0;
        violation = null;

        int p = pos;
        int identStart = -1;
        int identEnd = -1;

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

        string? identifier = identStart >= 0 ? s.Substring(identStart, identEnd - identStart) : null;

        p++; // consume '['
        if (p >= s.Length)
        {
            return false;
        }

        if (s[p] == '#')
        {
            int closeIdx = s.IndexOf(']', p);
            if (closeIdx < 0)
            {
                return false;
            }
            matchLength = closeIdx + 1 - pos;
            violation = $"Table item specifier '{s.Substring(pos, matchLength)}' is out of v1 scope (C7 section 5.1).";
            return true;
        }

        bool isThisRow = false;
        if (s[p] == '@')
        {
            isThisRow = true;
            p++;
        }

        string colName;
        if (p < s.Length && s[p] == '[')
        {
            int nameStart = p + 1;
            int closeIdx1 = s.IndexOf(']', nameStart);
            if (closeIdx1 < 0)
            {
                return false;
            }
            int afterName1 = closeIdx1 + 1;

            // Multi-column structured range: [[Name1]:[Name2]]
            if (afterName1 + 1 < s.Length && s[afterName1] == ':' && s[afterName1 + 1] == '[')
            {
                int nameStart2 = afterName1 + 2;
                int closeIdx2 = s.IndexOf(']', nameStart2);
                if (closeIdx2 >= 0 && closeIdx2 + 1 < s.Length && s[closeIdx2 + 1] == ']')
                {
                    matchLength = closeIdx2 + 2 - pos;
                    violation = "Multi-column structured range ('[[Col1]:[Col2]]') is out of v1 scope (C7 section 5.1).";
                    return true;
                }
            }

            if (afterName1 >= s.Length || s[afterName1] != ']')
            {
                return false;
            }
            colName = s.Substring(nameStart, closeIdx1 - nameStart);
            p = afterName1 + 1;
        }
        else
        {
            int nameStart = p;
            while (p < s.Length && s[p] != ']' && s[p] != '[')
            {
                p++;
            }
            if (p >= s.Length || s[p] != ']' || p == nameStart)
            {
                return false;
            }
            colName = s.Substring(nameStart, p - nameStart);
            p++;
        }

        matchLength = p - pos;

        bool isOwnSection = identifier is null || string.Equals(identifier, ownerName, StringComparison.Ordinal);
        if (isOwnSection)
        {
            if (!knownSections.TryGetValue(ownerName, out IReadOnlySet<string>? ownColumns) || !ownColumns.Contains(colName))
            {
                violation = $"Reference to unknown column '{colName}' in section '{ownerName}' (C7 section 5.1).";
            }
        }
        else if (isThisRow)
        {
            violation = $"This-row reference ('{identifier}[@...]') to another section is out of v1.3 scope (C7 section 5.1); a cross-section reference must use the whole-column form '{identifier}[{colName}]'.";
        }
        else if (!knownSections.TryGetValue(identifier!, out IReadOnlySet<string>? otherColumns))
        {
            violation = $"Reference to unknown section '{identifier}' (C7 section 5.1); only sections within the same file may be referenced.";
        }
        else if (!otherColumns.Contains(colName))
        {
            violation = $"Reference to unknown column '{colName}' in section '{identifier}' (C7 section 5.1).";
        }

        return true;
    }

    /// <summary>
    /// task012 B1: true when <paramref name="formula"/> contains a structured reference qualified
    /// with a section name other than <paramref name="ownerName"/> -- C7 §5.1's explicit trade-off
    /// for allowing cross-section references at all (v1.3, D12): the section that formula lives in
    /// is still independently *parseable*, but no longer independently *evaluable*, and `split`
    /// (C7 §2's one-section-per-file form) has to say so when it hands that section out on its
    /// own.
    ///
    /// Assumes <paramref name="formula"/> already passed <see cref="CheckV1Scope"/> -- it does not
    /// re-validate the reference's shape or resolve whether the named section and column actually
    /// exist, only whether an identifier-then-<c>[</c> token names something other than the
    /// owner. A validated formula's every such token is either the owner's own section (bare
    /// <c>[@Col]</c>/<c>[Col]</c> counts as the owner implicitly, and never matches this scan since
    /// it has no leading identifier) or a legitimately known other one.
    /// </summary>
    public static bool ReferencesOtherSection(string formula, string ownerName)
    {
        ArgumentGuard.ThrowIfNull(formula, nameof(formula));
        ArgumentGuard.ThrowIfNull(ownerName, nameof(ownerName));

        int i = 0;
        bool inString = false;

        while (i < formula.Length)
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

            bool boundaryOk = i == 0 || !IsIdentChar(formula[i - 1]);
            if (boundaryOk && IsIdentStartChar(c))
            {
                int start = i;
                int q = i;
                while (q < formula.Length && IsIdentChar(formula[q]))
                {
                    q++;
                }
                if (q < formula.Length && formula[q] == '[')
                {
                    string identifier = formula.Substring(start, q - start);
                    if (!string.Equals(identifier, ownerName, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
                i = q;
                continue;
            }

            i++;
        }

        return false;
    }

    private static bool IsIdentStartChar(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '.';
}
