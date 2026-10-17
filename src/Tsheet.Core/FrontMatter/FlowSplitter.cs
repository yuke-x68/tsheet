using System.Text;

namespace Tsheet.Core.FrontMatter;

/// <summary>Splits the inside of a flow sequence <c>[...]</c> or flow mapping <c>{...}</c> on
/// top-level commas, respecting nested brackets/braces/parens and double-quoted strings (so a
/// column type like <c>enum(a,b,c)</c> or a quoted formula containing a comma is not split).</summary>
internal static class FlowSplitter
{
    public static List<string> SplitTopLevel(string content)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        int depth = 0;
        bool inString = false;

        for (int i = 0; i < content.Length; i++)
        {
            char c = content[i];

            if (inString)
            {
                current.Append(c);
                if (c == '\\' && i + 1 < content.Length)
                {
                    current.Append(content[++i]);
                }
                else if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    current.Append(c);
                    break;
                case '{' or '[' or '(':
                    depth++;
                    current.Append(c);
                    break;
                case '}' or ']' or ')':
                    depth--;
                    current.Append(c);
                    break;
                case ',' when depth == 0:
                    parts.Add(current.ToString());
                    current.Clear();
                    break;
                default:
                    current.Append(c);
                    break;
            }
        }

        if (current.Length > 0 || parts.Count > 0)
        {
            parts.Add(current.ToString());
        }

        return parts;
    }

    /// <summary>Finds the index of the closing bracket matching the opening bracket at
    /// <paramref name="openIndex"/> (which must be <c>{</c> or <c>[</c>), respecting nesting and
    /// double-quoted strings.</summary>
    public static int FindMatchingClose(string s, int openIndex)
    {
        char open = s[openIndex];
        char close = open == '{' ? '}' : ']';
        int depth = 0;
        bool inString = false;

        for (int i = openIndex; i < s.Length; i++)
        {
            char c = s[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < s.Length)
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (c == '"') { inString = true; }
            else if (c == open) { depth++; }
            else if (c == close)
            {
                depth--;
                if (depth == 0) return i;
            }
        }

        throw new FormatException($"Unbalanced '{open}' in: '{s}'.");
    }
}
