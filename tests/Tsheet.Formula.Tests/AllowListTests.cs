using Xunit;

namespace Tsheet.Formula.Tests;

public class AllowListTests
{
    [Theory]
    [InlineData("SUM")]
    [InlineData("IF")]
    [InlineData("VLOOKUP")]
    [InlineData("INDEX")]
    [InlineData("MATCH")]
    [InlineData("ROUND")]
    [InlineData("TEXT")]
    [InlineData("DATE")]
    [InlineData("IFERROR")]
    [InlineData("SUMIF")]
    [InlineData("COUNTIF")]
    [InlineData("CONCAT")]
    [InlineData("XLOOKUP")]
    public void AllowsRequiredBaselineFunctions(string functionName)
    {
        FormulaCheckResult result = FormulaFunctionAllowList.Check($"{functionName}(1)");
        Assert.True(result.IsAllowed, $"Expected {functionName} to be allowed, rejected: {string.Join(",", result.RejectedFunctionNames)}");
    }

    [Theory]
    [InlineData("RAND")]
    [InlineData("NOW")]
    [InlineData("TODAY")]
    [InlineData("LET")]
    [InlineData("LAMBDA")]
    [InlineData("FILTER")]
    [InlineData("SORT")]
    [InlineData("UNIQUE")]
    public void RejectsDisallowedFunctions(string functionName)
    {
        FormulaCheckResult result = FormulaFunctionAllowList.Check($"{functionName}(1)");
        Assert.False(result.IsAllowed);
        Assert.Contains(functionName, result.RejectedFunctionNames);
    }

    [Fact]
    public void RandIsRejectedEvenThoughClosedXmlCanEvaluateIt()
    {
        // Measured: ClosedXML 0.105.1 evaluates RAND() to a real number (see
        // docs/research/closedxml-function-inventory.md). The allow list is what stops it,
        // not the engine, so this must fail even though ClosedXML alone would accept it.
        FormulaCheckResult result = FormulaFunctionAllowList.Check("RAND()");
        Assert.False(result.IsAllowed);
    }

    [Fact]
    public void MixedFormulaReportsOnlyTheDisallowedFunction()
    {
        FormulaCheckResult result = FormulaFunctionAllowList.Check("SUM(A1:A5)+RAND()");
        Assert.False(result.IsAllowed);
        Assert.Equal(new[] { "RAND" }, result.RejectedFunctionNames);
    }

    [Fact]
    public void FunctionNameInsideStringLiteralIsNotTreatedAsACall()
    {
        FormulaCheckResult result = FormulaFunctionAllowList.Check("IF(A1>0,\"RAND() looks like a call\",0)");
        Assert.True(result.IsAllowed);
    }

    [Fact]
    public void AllowsRepresentativeCompositeFormula()
    {
        FormulaCheckResult result = FormulaFunctionAllowList.Check(
            "IFERROR(ROUND(VLOOKUP([@攻撃力],A1:B5,2,FALSE)/COUNTIF(A1:A5,\">0\"),2),0)");
        Assert.True(result.IsAllowed, string.Join(",", result.RejectedFunctionNames));
    }

    [Theory]
    [InlineData("XLOOKUP(A1,B1:B5,C1:C5)")]
    [InlineData("XLOOKUP(A1,B1:B5,C1:C5,\"(none)\")")]
    public void CheckRestrictions_AllowsXLookupInDefaultMode(string formula)
    {
        FormulaRestrictionCheckResult result = FormulaFunctionAllowList.CheckRestrictions(formula);
        Assert.True(result.IsOk, result.Reason);
    }

    [Theory]
    [InlineData("XLOOKUP(A1,B1:B5,C1:C5,\"(none)\",0)")]
    [InlineData("XLOOKUP(A1,B1:B5,C1:C5,\"(none)\",0,1)")]
    [InlineData("XLOOKUP(A1,B1:B5)")]
    [InlineData("XLOOKUP()")]
    public void CheckRestrictions_RejectsXLookupOutsideDefaultMode(string formula)
    {
        FormulaRestrictionCheckResult result = FormulaFunctionAllowList.CheckRestrictions(formula);
        Assert.False(result.IsOk);
        Assert.Contains("XLOOKUP", result.Reason);
    }

    [Fact]
    public void CheckRestrictions_FindsANestedXLookupTooManyArgumentsCall()
    {
        FormulaRestrictionCheckResult result = FormulaFunctionAllowList.CheckRestrictions(
            "IF(XLOOKUP(A1,B1:B5,C1:C5,\"x\",0)>0,1,2)");
        Assert.False(result.IsOk);
    }

    /// <summary>★ Found by running on real workbooks (2026-09-10): a structured reference can hold
    /// a comma of its own — real Excel writes <c>Table1[[#This Row],[col]]</c> — so counting
    /// arguments by top-level commas without tracking brackets turned a 4-argument XLOOKUP into a
    /// 5-argument one and rejected it with a reason that was flatly untrue. The outcome would have
    /// stayed "dropped" for other reasons, which is exactly why this could hide: the visible damage
    /// was the explanation, and the report is the whole interface for what tsheet drops.</summary>
    [Theory]
    [InlineData("XLOOKUP(Table1[[#This Row],[親タグID]], Table1[ID], Table1[タグ名], \"(なし)\")", 4)]
    [InlineData("XLOOKUP(Table1[[#This Row],[a]], t[b], t[c])", 3)]
    [InlineData("XLOOKUP([@a], t[b], t[c], \"x,y\")", 4)]
    [InlineData("XLOOKUP([@a], t[b], t[c], IF([@d], \"x\", \"y\"))", 4)]
    public void XLookupArgumentCount_CountsBracketedCommasAsPartOfOneArgument(string formula, int expected)
    {
        Assert.True(XLookupCalls.TryFindFirst(formula, 0, out XLookupCalls.Call call));
        Assert.Equal(expected, call.Arguments.Count);
    }
}
