namespace Tsheet.Formula;

/// <summary>
/// Small formula-text scanning helpers shared by <see cref="FormulaFunctionAllowList"/>,
/// <see cref="XLookupCalls"/>, and anything else that needs to scan formula text without looking
/// inside string literals.
/// </summary>
internal static class FormulaTextUtil
{
    /// <summary>
    /// Replaces the contents of every string literal with spaces (same length, so match offsets
    /// in the original formula stay valid) so a caller's scan never treats text inside a quoted
    /// literal as formula syntax.
    /// </summary>
    internal static string BlankOutStringLiterals(string formula)
    {
        var sb = new System.Text.StringBuilder(formula.Length);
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
                        sb.Append("  ");
                        i += 2;
                        continue;
                    }
                    inString = false;
                    sb.Append(' ');
                    i++;
                    continue;
                }
                sb.Append(' ');
                i++;
                continue;
            }

            if (c == '"')
            {
                inString = true;
                sb.Append(' ');
                i++;
                continue;
            }

            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }
}
