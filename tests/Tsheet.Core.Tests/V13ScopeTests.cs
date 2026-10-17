using static Tsheet.Core.Tests.Fixtures;

namespace Tsheet.Core.Tests;

/// <summary>
/// C7 v1.3 §5.1/§5.3 (D12/D11, task011): a reference to a *different* table section is now in
/// scope as long as that section and column actually exist in the file, and XLOOKUP is now in
/// the allow list (but only in its default-mode shape). See V11ScopeTests for the restrictions
/// v1.3 did not change (external-workbook references, A1-form cross-sheet references, table item
/// specifiers, multi-column structured ranges).
/// </summary>
public class V13ScopeTests
{
    private static readonly string TwoSectionFile = F(
        "---",
        "c7: \"1.3\"",
        "sheet: ai_tag",
        "mode: table",
        "key: [ID]",
        "columns:",
        "  ID: { type: str }",
        "  タグ名: { type: str }",
        "---",
        "ID\tタグ名",
        "t1\tたぐ1",
        "t2\tたぐ2",
        "---",
        "c7: \"1.3\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  親タグID: { type: str }",
        "  タグ名: { type: str, formula: \"XLOOKUP([@親タグID], ai_tag[ID], ai_tag[タグ名])\" }",
        "---",
        "id\t親タグID\tタグ名",
        "e1\tt1\t");

    [Fact]
    public void CrossSectionReferenceToAKnownSectionAndColumn_ReadsSuccessfully()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(TwoSectionFile);
        Assert.True(result.Ok, string.Join("; ", result.Errors.Select(e => e.Message)));
    }

    [Fact]
    public void CrossSectionReferenceToAnUnknownColumnInAKnownSection_FailsTheRead()
    {
        string fixture = TwoSectionFile.Replace("ai_tag[タグ名]", "ai_tag[NoSuchColumn]");
        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula && e.Message.Contains("unknown column"));
    }

    [Fact]
    public void ExternalWorkbookReference_FailsTheRead()
    {
        string fixture = F(
            "---",
            "c7: \"1.3\"",
            "sheet: 敵",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  攻撃力: { type: int }",
            "  出力: { type: int, formula: \"[Book1.xlsx]Sheet1!A1\" }",
            "---",
            "id\t攻撃力\t出力",
            "e1\t1\t");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula);
    }

    [Fact]
    public void ThisRowItemSpecifier_StillFailsTheRead()
    {
        // C7 v1.3 §5.1: [#This Row] means the same thing as [@Column], but folding it is an
        // import-time (task012) concern -- the scope check still fails an unfolded [#This Row].
        string fixture = F(
            "---",
            "c7: \"1.3\"",
            "sheet: 敵",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  攻撃力: { type: int }",
            "  出力: { type: int, formula: \"SUM([#This Row])\" }",
            "---",
            "id\t攻撃力\t出力",
            "e1\t1\t");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula && e.Message.Contains("item specifier"));
    }

    [Fact]
    public void FiveArgumentXLookup_FailsTheReadWithARestrictionError()
    {
        string fixture = F(
            "---",
            "c7: \"1.3\"",
            "sheet: 敵",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  攻撃力: { type: int }",
            "  出力: { type: int, formula: \"XLOOKUP([@攻撃力], 敵[攻撃力], 敵[攻撃力], 0, 0)\" }",
            "---",
            "id\t攻撃力\t出力",
            "e1\t1\t");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula && e.Message.Contains("XLOOKUP"));
    }
}
