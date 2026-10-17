namespace Tsheet.Core.FrontMatter;

/// <summary>
/// Parses the restricted front-matter grammar C7 §2 actually uses: top-level <c>key: value</c>
/// lines, where <c>key</c> and <c>value</c> can be flow sequences/mappings on one line, or (for
/// <c>columns</c>) a block of 2-space-indented <c>name: { ... }</c> lines. This is not general
/// YAML — it accepts exactly the shapes this library's own writer produces, plus the equivalent
/// hand-typed forms, and rejects everything else loudly rather than guessing (C7's "契約は約束").
/// </summary>
internal static class FrontMatterParser
{
    public static SectionFrontMatter Parse(IReadOnlyList<string> lines)
    {
        string? c7 = null;
        string? sheet = null;
        string? mode = null;
        bool modeExplicit = false;
        List<string>? key = null;
        List<ColumnSpec>? columns = null;
        string? namedRangesRaw = null;
        string? validationsRaw = null;

        int i = 0;
        while (i < lines.Count)
        {
            string line = lines[i];
            if (line.Length == 0)
            {
                i++;
                continue;
            }
            if (line[0] == ' ' || line[0] == '\t')
            {
                throw new FormatException($"Unexpected indentation at front matter line {i + 1}: '{line}'.");
            }

            int colon = line.IndexOf(':');
            if (colon < 0)
            {
                throw new FormatException($"Front matter line {i + 1} is not 'key: value': '{line}'.");
            }
            string topKey = line[..colon].Trim();
            string rest = line[(colon + 1)..].Trim();

            switch (topKey)
            {
                case "c7":
                    c7 = ScalarCodec.Parse(rest);
                    i++;
                    break;
                case "sheet":
                    sheet = ScalarCodec.Parse(rest);
                    i++;
                    break;
                case "mode":
                    mode = ScalarCodec.Parse(rest);
                    modeExplicit = true;
                    i++;
                    break;
                case "key":
                    key = ParseFlowSequence(rest);
                    i++;
                    break;
                case "columns":
                    if (rest.Length != 0)
                    {
                        throw new FormatException("'columns:' must be followed by an indented block, one column per line (inline form is not supported).");
                    }
                    (columns, i) = ParseColumnsBlock(lines, i + 1);
                    break;
                case "named_ranges":
                    (namedRangesRaw, i) = CaptureRawBlock(lines, i);
                    break;
                case "validations":
                    (validationsRaw, i) = CaptureRawBlock(lines, i);
                    break;
                default:
                    throw new FormatException(
                        $"Unknown front matter key '{topKey}' (C7 §2 defines c7, sheet, mode, key, columns, named_ranges, validations).");
            }
        }

        if (c7 is null)
        {
            throw new FormatException("Front matter is missing required key 'c7' (C7 §2, §9).");
        }
        if (sheet is null)
        {
            throw new FormatException("Front matter is missing required key 'sheet' (C7 §2).");
        }

        return new SectionFrontMatter(c7, sheet, mode ?? "table", modeExplicit, key, columns, namedRangesRaw, validationsRaw);
    }

    private static List<string> ParseFlowSequence(string rest)
    {
        if (rest.Length < 2 || rest[0] != '[' || rest[^1] != ']')
        {
            throw new FormatException($"Expected a flow sequence like '[a, b]': '{rest}'.");
        }
        string inner = rest[1..^1];
        if (inner.Trim().Length == 0)
        {
            return new List<string>();
        }
        return FlowSplitter.SplitTopLevel(inner).ConvertAll(ScalarCodec.Parse);
    }

    private static (List<ColumnSpec> columns, int nextIndex) ParseColumnsBlock(IReadOnlyList<string> lines, int start)
    {
        var columns = new List<ColumnSpec>();
        int i = start;
        while (i < lines.Count && lines[i].Length > 0 && lines[i][0] == ' ')
        {
            string line = lines[i];
            int indent = 0;
            while (indent < line.Length && line[indent] == ' ') indent++;
            if (indent != 2)
            {
                throw new FormatException($"Column entries must be indented exactly 2 spaces: '{line}'.");
            }
            string body = line[2..];

            int colon = body.IndexOf(':');
            if (colon < 0)
            {
                throw new FormatException($"Column entry is not 'name: {{ ... }}': '{line}'.");
            }
            string name = ScalarCodec.Parse(body[..colon].Trim());
            string mapping = body[(colon + 1)..].Trim();
            if (mapping.Length < 2 || mapping[0] != '{' || mapping[^1] != '}')
            {
                throw new FormatException($"Column '{name}' must map to a flow mapping like '{{ type: str }}': '{line}'.");
            }

            string? typeSpec = null;
            string? formula = null;
            string inner = mapping[1..^1];
            if (inner.Trim().Length != 0)
            {
                foreach (string entry in FlowSplitter.SplitTopLevel(inner))
                {
                    int entryColon = entry.IndexOf(':');
                    if (entryColon < 0)
                    {
                        throw new FormatException($"Malformed entry in column '{name}': '{entry}'.");
                    }
                    string entryKey = entry[..entryColon].Trim();
                    string entryValue = ScalarCodec.Parse(entry[(entryColon + 1)..].Trim());
                    switch (entryKey)
                    {
                        case "type": typeSpec = entryValue; break;
                        case "formula": formula = entryValue; break;
                        default: throw new FormatException($"Unknown key '{entryKey}' in column '{name}' (expected 'type' or 'formula').");
                    }
                }
            }

            if (typeSpec is null)
            {
                throw new FormatException($"Column '{name}' is missing required 'type'.");
            }

            columns.Add(new ColumnSpec(name, typeSpec, formula));
            i++;
        }

        if (columns.Count == 0)
        {
            throw new FormatException("'columns:' block declared no columns.");
        }

        return (columns, i);
    }

    private static (string raw, int nextIndex) CaptureRawBlock(IReadOnlyList<string> lines, int start)
    {
        int i = start + 1;
        while (i < lines.Count && lines[i].Length > 0 && (lines[i][0] == ' ' || lines[i][0] == '\t'))
        {
            i++;
        }
        string raw = string.Join('\n', Enumerable.Range(start, i - start).Select(idx => lines[idx]));
        return (raw, i);
    }
}
