namespace Tsheet.Core.FrontMatter;

/// <summary>
/// Emits a section's front matter in the one canonical form C7 §4.1's "正規化出力は1つ" demands:
/// fixed key order (c7, sheet, mode, key, columns, named_ranges, validations), no alignment
/// padding, and a scalar is quoted only when <see cref="ScalarCodec.NeedsQuoting"/> says it must
/// be. <c>named_ranges</c>/<c>validations</c> are re-emitted from the exact raw text
/// <see cref="FrontMatterParser"/> captured, so this writer never has to understand their schema
/// to round-trip them.
/// </summary>
internal static class FrontMatterWriter
{
    public static List<string> Write(SectionFrontMatter fm)
    {
        var lines = new List<string> { $"c7: {ScalarCodec.Format(fm.C7Version)}", $"sheet: {ScalarCodec.Format(fm.Sheet)}" };

        if (fm.ModeExplicit)
        {
            lines.Add($"mode: {ScalarCodec.Format(fm.Mode)}");
        }

        if (fm.Key is not null)
        {
            lines.Add($"key: [{string.Join(", ", fm.Key.Select(ScalarCodec.Format))}]");
        }

        if (fm.Columns is not null)
        {
            lines.Add("columns:");
            foreach (ColumnSpec c in fm.Columns)
            {
                string formulaPart = c.Formula is null ? "" : $", formula: {ScalarCodec.Format(c.Formula)}";
                lines.Add($"  {ScalarCodec.Format(c.Name)}: {{ type: {ScalarCodec.Format(c.TypeSpec)}{formulaPart} }}");
            }
        }

        if (fm.NamedRangesRaw is not null)
        {
            lines.AddRange(fm.NamedRangesRaw.Split('\n'));
        }

        if (fm.ValidationsRaw is not null)
        {
            lines.AddRange(fm.ValidationsRaw.Split('\n'));
        }

        return lines;
    }
}
