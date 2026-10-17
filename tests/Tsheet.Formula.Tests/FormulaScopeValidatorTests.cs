using Xunit;

namespace Tsheet.Formula.Tests;

/// <summary>C7 v1.3 §5.1: references out of scope must be rejected, not silently passed
/// through (task005 item A2; task011 A/B for the v1.3 cross-section relaxation).</summary>
public class FormulaScopeValidatorTests
{
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> EnemyOnly =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["敵"] = new HashSet<string>(StringComparer.Ordinal) { "攻撃力", "係数", "Column Name" },
        };

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> EnemyAndOtherTable =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["敵"] = new HashSet<string>(StringComparer.Ordinal) { "攻撃力", "係数" },
            ["OtherTable"] = new HashSet<string>(StringComparer.Ordinal) { "攻撃力", "タグ名" },
        };

    [Theory]
    [InlineData("[@攻撃力]")]
    [InlineData("[@攻撃力] * [@係数] / 60")]
    [InlineData("敵[攻撃力]")]
    [InlineData("SUM(敵[攻撃力])")]
    [InlineData("[@[Column Name]]")]
    [InlineData("敵[[Column Name]]")]
    [InlineData("IF([@攻撃力]>10,\"Sheet2!A1\",0)")]
    public void InScopeFormulas_PassTheCheck(string formula)
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope(formula, "敵", EnemyOnly);
        Assert.True(result.IsInScope, result.Reason);
    }

    [Theory]
    [InlineData("OtherTable[攻撃力]")]
    [InlineData("SUM(OtherTable[攻撃力])")]
    [InlineData("OtherTable[タグ名]")]
    public void CrossSectionReferenceToAKnownSectionAndColumn_PassesTheCheck(string formula)
    {
        // C7 v1.3 §5.1 (D12): a reference to a *different* section is in scope as long as that
        // section and column actually exist in the file.
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope(formula, "敵", EnemyAndOtherTable);
        Assert.True(result.IsInScope, result.Reason);
    }

    [Theory]
    [InlineData("OtherTable[攻撃力]")]
    [InlineData("SUM(OtherTable[攻撃力])")]
    public void CrossSectionReferenceToAnUnknownSection_IsRejected(string formula)
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope(formula, "敵", EnemyOnly);
        Assert.False(result.IsInScope);
        Assert.Contains("unknown section", result.Reason);
    }

    [Fact]
    public void CrossSectionReferenceToAKnownSectionButUnknownColumn_IsRejected()
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope("OtherTable[NoSuchColumn]", "敵", EnemyAndOtherTable);
        Assert.False(result.IsInScope);
        Assert.Contains("unknown column", result.Reason);
    }

    [Fact]
    public void OwnSectionReferenceToAnUnknownColumn_IsRejected()
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope("[@NoSuchColumn]", "敵", EnemyOnly);
        Assert.False(result.IsInScope);
        Assert.Contains("unknown column", result.Reason);
    }

    [Fact]
    public void CrossSectionThisRowReference_IsRejected()
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope("OtherTable[@攻撃力]", "敵", EnemyAndOtherTable);
        Assert.False(result.IsInScope);
        Assert.Contains("This-row reference", result.Reason);
    }

    [Fact]
    public void CrossSheetA1Reference_IsRejected()
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope("Sheet2!A1", "敵", EnemyOnly);
        Assert.False(result.IsInScope);
        Assert.Contains("Cross-sheet", result.Reason);
    }

    [Fact]
    public void WholeColumnA1Reference_IsRejected()
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope("chip_data!A:A", "敵", EnemyOnly);
        Assert.False(result.IsInScope);
        Assert.Contains("Cross-sheet", result.Reason);
    }

    /// <summary>task028 A1/A3/D30 (R22): a same-section whole-column A1 reference has no leading
    /// identifier and no '!', so it used to pass the check entirely -- this is the "本命" the
    /// completion definition names, and must be observed failing before the fix (see handoff).</summary>
    [Theory]
    [InlineData("G:G")]
    [InlineData("$G:$G")]
    [InlineData("$G:G")]
    [InlineData("G:$G")]
    [InlineData("SUM(G:G)")]
    public void BareWholeColumnA1Reference_IsRejected(string formula)
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope(formula, "敵", EnemyOnly);
        Assert.False(result.IsInScope);
        Assert.Contains("Same-section A1 reference", result.Reason);
    }

    /// <summary>task028 A2/A3/D30: the same net also catches a bare single-cell A1 reference that
    /// never got folded to [@Column] (e.g. because it named a row other than the formula's own).</summary>
    [Theory]
    [InlineData("A3")]
    [InlineData("$A$3")]
    [InlineData("A3+1")]
    public void BareSingleCellA1Reference_IsRejected(string formula)
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope(formula, "敵", EnemyOnly);
        Assert.False(result.IsInScope);
        Assert.Contains("Same-section A1 reference", result.Reason);
    }

    /// <summary>task028 A4/D30: the failure names the fix (re-import), not just the defect.</summary>
    [Fact]
    public void BareA1Reference_FailureMessage_SaysHowToFixIt()
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope("G:G", "敵", EnemyOnly);
        Assert.False(result.IsInScope);
        Assert.Contains("import", result.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExternalWorkbookReference_IsRejected()
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope("[Book1.xlsx]Sheet1!A1", "敵", EnemyOnly);
        Assert.False(result.IsInScope);
    }

    [Theory]
    [InlineData("[#Headers]")]
    [InlineData("[#Totals]")]
    [InlineData("[#This Row]")]
    [InlineData("[#All]")]
    [InlineData("[#Data]")]
    [InlineData("敵[#Headers]")]
    public void TableItemSpecifier_IsRejected(string formula)
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope(formula, "敵", EnemyOnly);
        Assert.False(result.IsInScope);
        Assert.Contains("item specifier", result.Reason);
    }

    [Theory]
    [InlineData("敵[[攻撃力]:[係数]]")]
    [InlineData("Table1[[Col1]:[Col2]]")]
    public void MultiColumnStructuredRange_IsRejected(string formula)
    {
        FormulaScopeCheckResult result = FormulaScopeValidator.CheckV1Scope(formula, "敵", EnemyOnly);
        Assert.False(result.IsInScope);
        Assert.Contains("Multi-column", result.Reason);
    }
}
