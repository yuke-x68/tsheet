using static Tsheet.Core.Tests.Fixtures;

namespace Tsheet.Core.Tests;

/// <summary>C7 section 3.1: an empty field is a type error for every type except str.</summary>
public class TypeValidationTests
{
    [Fact]
    public void EmptyFieldOnIntColumn_IsATypeError()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(TypeErrorEmptyIntField);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Type && e.Column == "n");
    }

    [Fact]
    public void EnumColumn_RejectsValueOutsideDeclaredSet()
    {
        string fixture = Fixtures.F(
            "---",
            "c7: \"1.0\"",
            "sheet: bad_enum",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  rarity: { type: \"enum(common,rare)\" }",
            "---",
            "id\trarity",
            "r1\tlegendary");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Type && e.Column == "rarity");
    }

    /// <summary>C7 §3 v1.2: an enum(...) value must not contain a double quote -- the type
    /// becomes an Excel data-validation dropdown, delivered as one comma-joined string, so a '"'
    /// inside a value could break that string (task008 item A1).</summary>
    [Fact]
    public void EnumType_WithDoubleQuoteInAValue_FailsTheRead()
    {
        string fixture = Fixtures.F(
            "---",
            "c7: \"1.2\"",
            "sheet: bad_enum_quote",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  rarity: { type: \"enum(common,\\\"rare\\\")\" }",
            "---",
            "id\trarity",
            "r1\tcommon");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Contract && e.Column == "rarity");
    }

    [Fact]
    public void DateColumn_RejectsNonIso8601Text()
    {
        string fixture = Fixtures.F(
            "---",
            "c7: \"1.0\"",
            "sheet: bad_date",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  d: { type: date }",
            "---",
            "id\td",
            "r1\t2024/01/15");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Type && e.Column == "d");
    }

    [Fact]
    public void ValidRow_ReadsEveryTypeCorrectly()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(Items);
        Assert.True(result.Ok, string.Join("; ", result.Errors));

        TsheetSheet sheet = Assert.Single(result.Sheets);
        TsheetRow sword = sheet.Rows.Single(r => r.GetString("id") == "sword" && r.GetString("variant") == "basic");

        Assert.Equal(10, sword.GetInt("qty"));
        Assert.Equal(9.99m, sword.GetFixed("price"));
        Assert.Equal("common", sword.GetEnum("rarity"));
        Assert.Equal(new DateOnly(2024, 1, 15), sword.GetDate("release"));
    }

    /// <summary>task015 A6: GetDateTime is the date accessor available on both TargetFrameworks
    /// (net10.0 and netstandard2.1 -- GetDate, DateOnly-typed, is net10.0-only since DateOnly is
    /// outside netstandard2.1's reference surface). Same column, same value, midnight time.</summary>
    [Fact]
    public void GetDateTime_ReturnsMidnightOfTheDeclaredDate()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(Items);
        Assert.True(result.Ok, string.Join("; ", result.Errors));

        TsheetSheet sheet = Assert.Single(result.Sheets);
        TsheetRow sword = sheet.Rows.Single(r => r.GetString("id") == "sword" && r.GetString("variant") == "basic");

        Assert.Equal(new DateTime(2024, 1, 15, 0, 0, 0), sword.GetDateTime("release"));
        Assert.Equal(sword.GetDate("release").ToDateTime(TimeOnly.MinValue), sword.GetDateTime("release"));
    }

    [Fact]
    public void FormulaColumnCell_MustBeEmpty()
    {
        string fixture = Fixtures.F(
            "---",
            "c7: \"1.0\"",
            "sheet: bad_formula_cell",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  total: { type: fixed(2), formula: \"[@id]\" }",
            "---",
            "id\ttotal",
            "r1\t3.00");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula && e.Column == "total");
    }
}
