using ClosedXML.Excel;
using Tsheet.Core;

namespace Tsheet.Xlsx;

/// <summary>
/// docs/design.md D35 C2: the one layout value that is *not* deterministic from `.c7` + the
/// layout file alone -- a column with no <c>width</c> entry gets auto-fit (<see
/// cref="XlsxGenerator"/>'s existing <c>AdjustToContents</c>), and that result depends on the
/// machine's font environment. So it is embedded in the generated xlsx itself, the same channel
/// (a workbook custom property, <see cref="XlsxFingerprint"/>) the source-text fingerprint already
/// uses -- <see cref="XlsxLayoutReconciler"/> reads it back to tell "this environment would have
/// auto-fit differently" apart from "a person actually changed this column's width" (C4's 0.5-char
/// tolerance is compared against *this* value, never a freshly recomputed auto-fit).
///
/// Every other layout value (an explicit width/height entry, a color, freeze, zoom) is either a
/// fixed constant this code always applies the same way, or literally the layout file's own
/// declared value -- neither depends on the environment, so neither needs a stored baseline.
/// </summary>
internal static class XlsxLayoutAutoWidths
{
    private const string PropertyPrefix = "tsheet:layout-auto-width";

    /// <summary>OOXML/Excel's own custom-property convention caps a value at 255 characters
    /// (docs/design.md D35 C2); ClosedXML 0.105.1 itself did not enforce this (measured,
    /// spikes/task035-layout-eval), but a value is still chunked across as many properties as it
    /// takes, since some consumer might.</summary>
    private const int MaxPropertyLength = 255;

    internal static void Embed(XLWorkbook workbook, IReadOnlyList<(string Sheet, string Column, string Width)> autoWidths)
    {
        if (autoWidths.Count == 0)
        {
            return;
        }

        string blob = string.Join("\n", autoWidths.Select(w =>
            RowEscaping.EncodeRow(new[] { FieldValue.Of(w.Sheet), FieldValue.Of(w.Column), FieldValue.Of(w.Width) })));

        int propertyIndex = 0;
        for (int offset = 0; offset < blob.Length; offset += MaxPropertyLength, propertyIndex++)
        {
            int length = Math.Min(MaxPropertyLength, blob.Length - offset);
            workbook.CustomProperties.Add($"{PropertyPrefix}-{propertyIndex}", blob.Substring(offset, length));
        }
    }

    internal static IReadOnlyDictionary<(string Sheet, string Column), string> TryRead(XLWorkbook workbook)
    {
        var chunks = new List<string>();
        for (int i = 0; ; i++)
        {
            IXLCustomProperty? prop = workbook.CustomProperties.FirstOrDefault(p => p.Name == $"{PropertyPrefix}-{i}");
            if (prop is null)
            {
                break;
            }
            chunks.Add(prop.GetValue<string>());
        }

        var result = new Dictionary<(string, string), string>();
        if (chunks.Count == 0)
        {
            return result;
        }

        string blob = string.Concat(chunks);
        foreach (string line in blob.Split('\n'))
        {
            FieldValue[] fields = RowEscaping.DecodeRow(RowEscaping.SplitRawFields(line));
            result[(fields[0].Text, fields[1].Text)] = fields[2].Text;
        }
        return result;
    }
}
