using static Tsheet.Core.Tests.Fixtures;

namespace Tsheet.Core.Tests;

/// <summary>
/// C7 v1.1's three gaps closed by task005: §3.3 column/sheet name constraints (A1), §5.1 v1
/// scope restrictions on formulas (A2), and §7.1 cell-level exception override uniqueness (A3).
/// </summary>
public class V11ScopeTests
{
    [Fact]
    public void ColumnNameContainingCloseBracket_FailsTheRead()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(ColumnNameWithBracket);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Contract && e.Message.Contains("§3.3"));
    }

    [Fact]
    public void DuplicateColumnNameWithinASection_FailsTheRead()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(DuplicateColumnName);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Contract && e.Message.Contains("duplicated"));
    }

    [Fact]
    public void SheetNameContainingATab_FailsTheRead()
    {
        // A real tab byte inside the quoted scalar (not the two-character '\t' escape, which
        // ScalarCodec does not define -- it only recognizes '\\' and '\"'; anything else after a
        // backslash is copied through literally, per FrontMatterParser's own restricted grammar).
        string fixture = F(
            "---",
            "c7: \"1.1\"",
            "sheet: \"bad" + "\t" + "name\"",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "---",
            "id",
            "r1");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Contract && e.Message.Contains("Sheet name"));
    }

    [Fact]
    public void SheetNameContainingABackslash_FailsTheRead()
    {
        string fixture = F(
            "---",
            "c7: \"1.1\"",
            "sheet: \"bad\\\\name\"",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "---",
            "id",
            "r1");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Contract && e.Message.Contains("Sheet name"));
    }

    [Fact]
    public void CrossTableReference_FailsTheRead()
    {
        // C7 v1.3 §5.1 (D12) allows a reference to a *different* section, but only when that
        // section actually exists in the file (task011 B2) -- CrossTableReferenceFormula's
        // "OtherTable" section does not exist, so this must still fail the read.
        TsheetReadResult result = TsheetReadResult.ReadText(CrossTableReferenceFormula);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula && e.Message.Contains("unknown section"));
    }

    [Fact]
    public void TableItemSpecifier_FailsTheRead()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(ItemSpecifierFormula);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula && e.Message.Contains("item specifier"));
    }

    [Fact]
    public void MultiColumnStructuredRange_FailsTheRead()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(MultiColumnRangeFormula);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula && e.Message.Contains("Multi-column"));
    }

    [Fact]
    public void CrossSheetA1Reference_FailsTheRead()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(CrossSheetA1Formula);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula && e.Message.Contains("Cross-sheet"));
    }

    [Fact]
    public void SameCellOverriddenTwiceInOneExceptionSection_FailsTheRead()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(SameCellOverriddenTwiceInOneExceptionSection);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Key && e.Message.Contains("override is one level only"));
    }
}
