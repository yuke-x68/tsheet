namespace Tsheet.Formula;

/// <summary>
/// Translates every <c>XLOOKUP(...)</c> call in a formula into an equivalent ClosedXML-evaluable
/// expression (D11, C7 §5.3):
/// <code>
/// XLOOKUP(v, lookup, ret)            -> INDEX(ret, MATCH(v, lookup, 0))
/// XLOOKUP(v, lookup, ret, notfound)  -> IFERROR(INDEX(ret, MATCH(v, lookup, 0)), notfound)
/// </code>
/// Measured 2026-09-10: ClosedXML 0.105.1 has no public API to register a function, so XLOOKUP
/// itself always evaluates to <c>#NAME?</c> in this engine; only its default-mode shape (3 or 4
/// arguments, checked by <see cref="FormulaFunctionAllowList.CheckRestrictions"/> before a
/// document ever reaches this translator) has a decidable equivalent.
///
/// ★ This translation exists purely to obtain a value for evaluation (C7 §5.4's cross-check, and
/// <c>eval</c>). Callers must never write the translated text anywhere durable -- neither the C7
/// text nor the generated xlsx's <c>&lt;f&gt;</c> may ever show INDEX/MATCH/IFERROR in place of an
/// XLOOKUP the user wrote (C3).
/// </summary>
public static class XLookupTranslator
{
    public static bool TryTranslate(string formula, out string translated, out string? error)
    {
        ArgumentGuard.ThrowIfNull(formula, nameof(formula));

        string current = formula;
        while (XLookupCalls.TryFindFirst(current, 0, out XLookupCalls.Call call))
        {
            int argCount = call.Arguments.Count;
            if (argCount != 3 && argCount != 4)
            {
                translated = formula;
                error = $"XLOOKUP must have 3 or 4 arguments to translate (found {argCount}).";
                return false;
            }

            string lookupValue = call.Arguments[0];
            string lookupArray = call.Arguments[1];
            string returnArray = call.Arguments[2];
            string replacement = argCount == 3
                ? $"INDEX({returnArray},MATCH({lookupValue},{lookupArray},0))"
                : $"IFERROR(INDEX({returnArray},MATCH({lookupValue},{lookupArray},0)),{call.Arguments[3]})";

            current = current[..call.Start] + replacement + current[(call.CloseParen + 1)..];
        }

        translated = current;
        error = null;
        return true;
    }
}
