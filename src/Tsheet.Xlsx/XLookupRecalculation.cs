using ClosedXML.Excel;
using Tsheet.Formula;

namespace Tsheet.Xlsx;

/// <summary>
/// Prepares a loaded <see cref="XLWorkbook"/> for <c>RecalculateAllFormulas()</c> when it may
/// contain XLOOKUP cells (D11): ClosedXML 0.105.1 has no public API to register a function, so
/// XLOOKUP itself always evaluates to <c>#NAME?</c> in this engine (measured). Swapping each
/// XLOOKUP-containing cell's in-memory formula to <see cref="XLookupTranslator"/>'s equivalent
/// before recalculation lets ClosedXML compute a real value instead.
///
/// This only mutates the in-memory object model of the given <see cref="XLWorkbook"/> -- it never
/// touches, and is never used to produce, anything written to disk (C3): the workbook this runs
/// against is always a fresh load used purely to compute a value (<see cref="FormulaEvaluator"/>,
/// or <see cref="XlsxReader"/>'s C7 §5.4 cross-check), never the one <see cref="XlsxGenerator"/>
/// serializes.
/// </summary>
internal static class XLookupRecalculation
{
    internal static void PrepareForRecalculation(IEnumerable<IXLWorksheet> sheets)
    {
        foreach (IXLWorksheet ws in sheets)
        {
            foreach (IXLCell cell in ws.CellsUsed().Where(c => c.HasFormula).ToList())
            {
                string raw = XlfnPrefix.Strip(cell.FormulaA1);
                if (!XLookupCalls.TryFindFirst(raw, 0, out _))
                {
                    continue;
                }

                if (!XLookupTranslator.TryTranslate(raw, out string translated, out string? error))
                {
                    throw new InvalidOperationException(
                        $"XLOOKUP formula at '{ws.Name}'!{cell.Address} failed to translate for evaluation; " +
                        $"this should already have been rejected by C7 section 5.3's restriction check before this point. " +
                        $"Formula: {raw}. {error}");
                }

                cell.FormulaA1 = "=" + translated;
            }
        }
    }
}
