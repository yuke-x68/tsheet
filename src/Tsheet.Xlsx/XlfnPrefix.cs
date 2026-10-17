using System.Text;

namespace Tsheet.Xlsx;

/// <summary>
/// Strips ClosedXML's internal function-name prefixes (C7 §5.2: "内部接頭辞(<c>_xlfn.</c>等)を
/// 剥がした形で保存する"; design decision D5). Measured 2026-09-09: ClosedXML writes
/// <c>_xlfn.</c> in front of functions added to Excel after the OOXML baseline (confirmed for
/// <c>TEXTJOIN</c>, an allowed v1 function) and does not strip it back out on read -- both the
/// raw XML and <c>IXLCell.FormulaA1</c> keep the prefix, so tsheet has to do this itself.
/// Quote-aware so a prefix-looking substring inside a string literal argument is left alone.
/// </summary>
internal static class XlfnPrefix
{
    private static readonly string[] KnownPrefixes = { "_xlfn.", "_xlws." };

    internal static string Strip(string formula)
    {
        var sb = new StringBuilder(formula.Length);
        bool inString = false;
        int i = 0;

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

            string? matched = null;
            foreach (string prefix in KnownPrefixes)
            {
                if (formula.AsSpan(i).StartsWith(prefix, StringComparison.Ordinal))
                {
                    matched = prefix;
                    break;
                }
            }

            if (matched is not null)
            {
                i += matched.Length;
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }
}
