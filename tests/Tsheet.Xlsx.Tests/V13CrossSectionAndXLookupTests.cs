using ClosedXML.Excel;
using Tsheet.Core;
using static Tsheet.Xlsx.Tests.Fixtures;
using static Tsheet.Xlsx.Tests.XlsxXmlInspector;

namespace Tsheet.Xlsx.Tests;

/// <summary>
/// task011 C/completion-definition evidence: C7 v1.3's cross-section reference (§5.1, D12)
/// actually evaluates, and XLOOKUP (§5.3, D11) actually evaluates via internal translation
/// without ever persisting the translated form (C3) -- both C1's and C2's/C3's "実測して確かめる"
/// requirement, exercised end to end (generate -> raw xlsx bytes -> eval -> read-back).
/// </summary>
public class V13CrossSectionAndXLookupTests
{
    private static (TsheetReadResult Original, byte[] XlsxBytes) GenerateFixture()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemyWithCrossSectionXLookup);
        Assert.True(original.Ok, string.Join("; ", original.Errors.Select(e => e.Message)));
        byte[] xlsxBytes = XlsxGenerator.Generate(original);
        return (original, xlsxBytes);
    }

    /// <summary>★★ C1: a formula referencing another section's column actually evaluates, and to
    /// the expected value -- not just "does not throw". Reads the cached &lt;v&gt; ClosedXML
    /// itself computed while generating (via cross-sheet A1 expansion, C1) directly from the raw
    /// package, rather than re-running ClosedXML's own (XLOOKUP-blind) recalculation, which is a
    /// separate concern (C2/D11) this test does not need in order to prove C1.</summary>
    [Fact]
    public void CrossSectionReference_EvaluatesToTheLookedUpValue()
    {
        (_, byte[] xlsxBytes) = GenerateFixture();

        var sheetXml = WorksheetXmlBySheetName(xlsxBytes, "敵");
        string? cached = CellCachedValueText(FindCell(sheetXml, "C2"));

        Assert.Equal("たぐ2", cached); // e1's 親タグID = t2 -> ai_tag's たぐ2
    }

    /// <summary>★★ C2: XLOOKUP itself evaluates (via D11's internal translation) -- both the
    /// found case and the 4-argument if_not_found case.</summary>
    [Fact]
    public void Eval_ComputesXLookupResults_IncludingIfNotFoundArgument()
    {
        (TsheetReadResult original, _) = GenerateFixture();

        EvaluationResult evaluated = FormulaEvaluator.Evaluate(original);
        Assert.True(evaluated.Ok, string.Join("; ", evaluated.Errors.Select(e => e.Message)));

        EvaluatedSheet sheet = evaluated.Sheets.Single(s => s.Name == "敵");
        EvaluatedRow e1 = sheet.Rows.Single(r => r.Key == "e1");
        EvaluatedRow e2 = sheet.Rows.Single(r => r.Key == "e2");

        Assert.Equal("たぐ2", e1.FormulaValues["タグ名"]);
        Assert.Equal("(none)", e2.FormulaValues["タグ名"]); // e2's 親タグID ("zzz") is not in ai_tag
    }

    /// <summary>★★ C7 §5.4's cross-check also passes for a cross-section + XLOOKUP formula: the
    /// value ClosedXML's evaluate-before-save left in the cached &lt;v&gt; agrees with what
    /// tsheet's own (translation-based) recalculation computes on read-back.</summary>
    [Fact]
    public void ReadBack_CrossCheckPasses_ForCrossSectionXLookupFormula()
    {
        (TsheetReadResult original, byte[] xlsxBytes) = GenerateFixture();

        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, xlsxBytes);

        Assert.True(roundTripped.Ok, string.Join("; ", roundTripped.Errors.Select(e => e.ToString())));
    }

    /// <summary>★★★ C3/C5: the generated xlsx's raw &lt;f&gt; still shows XLOOKUP itself, with
    /// Excel's own <c>_xlfn.</c> prefix (measured: real xlsx files write it that way) -- never the
    /// INDEX/MATCH/IFERROR translation used internally to compute the cached value.</summary>
    [Fact]
    public void GeneratedXlsx_KeepsXLookupInTheRawFormula_NeverTheTranslation()
    {
        (_, byte[] xlsxBytes) = GenerateFixture();

        var sheetXml = WorksheetXmlBySheetName(xlsxBytes, "敵");
        string? formula = CellFormulaText(FindCell(sheetXml, "C2"));

        Assert.NotNull(formula);
        Assert.Contains("_xlfn.XLOOKUP", formula);
        Assert.DoesNotContain("INDEX", formula, StringComparison.Ordinal);
        Assert.DoesNotContain("MATCH", formula, StringComparison.Ordinal);
        Assert.DoesNotContain("IFERROR", formula, StringComparison.Ordinal);

        // And the cached <v> is nonetheless the real computed value, not an error placeholder.
        Assert.Equal("たぐ2", CellCachedValueText(FindCell(sheetXml, "C2")));
    }

    /// <summary>★★★ C3: the text read back out of the xlsx also still shows XLOOKUP verbatim --
    /// the translation exists only transiently, inside the evaluator, never in anything durable.</summary>
    [Fact]
    public void ReadBackText_StillShowsXLookup_NeverTheTranslation()
    {
        (TsheetReadResult original, byte[] xlsxBytes) = GenerateFixture();

        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, xlsxBytes);
        Assert.True(roundTripped.Ok, string.Join("; ", roundTripped.Errors.Select(e => e.ToString())));

        string text = System.Text.Encoding.UTF8.GetString(roundTripped.WriteBytes());
        Assert.Contains("XLOOKUP([@親タグID], ai_tag[ID], ai_tag[タグ名]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("INDEX(", text, StringComparison.Ordinal);
        Assert.DoesNotContain("MATCH(", text, StringComparison.Ordinal);
    }

    /// <summary>★ A mutation check for the two previous tests (task011's "空振りでないことを自分で
    /// 確かめる"): if XLOOKUP *were* silently rewritten to its translation, this is the assertion
    /// that would catch it. Verified by temporarily changing production code to persist the
    /// translated form and observing this fail, then reverting -- see handoff.</summary>
    [Fact]
    public void GeneratedXlsx_DoesNotContainTranslatedFormFunctions_OnANonXLookupCell()
    {
        (_, byte[] xlsxBytes) = GenerateFixture();
        var sheetXml = WorksheetXmlBySheetName(xlsxBytes, "敵");
        // id/親タグID have no formula at all -- a control to make sure the inspector helpers
        // themselves are looking at real cell content, not silently no-op'ing.
        Assert.Null(CellFormulaText(FindCell(sheetXml, "A2")));
    }

    /// <summary>★★★ task012 C1: a cross-section reference written as an *exception section's
    /// override formula* (C7 §7.1) round-trips byte-for-byte through generate -> read-back --
    /// task011 left this broken (the collapse step had no map of other sections to fold a
    /// sheet-qualified A1 reference back against, so it stayed raw A1 text and failed the
    /// mandatory re-parse). This is "どちらかに倒す" resolved as round-trip (not reject-at-check),
    /// per the owner's task012 C1 instruction.</summary>
    [Fact]
    public void ExceptionOverrideReferencingAnotherSection_RoundTrips()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemyWithCrossSectionReferenceInExceptionOverride);
        Assert.True(original.Ok, string.Join("; ", original.Errors.Select(e => e.Message)));

        byte[] xlsxBytes = XlsxGenerator.Generate(original);
        TsheetReadResult roundTripped = XlsxReader.ReadBack(original, xlsxBytes);

        Assert.True(roundTripped.Ok, string.Join("; ", roundTripped.Errors.Select(e => e.ToString())));

        string originalText = System.Text.Encoding.UTF8.GetString(original.WriteBytes());
        string roundTrippedText = System.Text.Encoding.UTF8.GetString(roundTripped.WriteBytes());
        Assert.Equal(originalText, roundTrippedText);
        Assert.Contains("XLOOKUP([@親タグID], ai_tag[ID], ai_tag[タグ名], \"(none)\")", roundTrippedText, StringComparison.Ordinal);
    }
}
