using static Tsheet.Core.Tests.Fixtures;

namespace Tsheet.Core.Tests;

/// <summary>task017 (C7 §8.2/§6/§5.2/§3.1/§7.2/§10.1, <c>docs/design.md</c> D19): <see
/// cref="TsheetEditor"/>'s value is not "rows can be added" but "nothing it writes can fail
/// <c>check</c> / <c>fmt --check</c>" -- every test here either proves one of D19's B1-B8 lines is
/// actually enforced, or (the CLI-gated <c>Editor_UpsertNewKey_AppendsRowAndOutputPassesCheckAndFmt</c>
/// test, in <c>Tsheet.Cli.Tests</c>) runs the real <c>check</c>/<c>fmt --check</c> commands against
/// the editor's output.</summary>
public class EditorTests
{
    /// <summary>A key column (id, str), a plain data column (atk, int), a nullable-content data
    /// column (note, str, so both missing and empty-string are legal per C7 §3.1), and a formula
    /// column (dps) whose cell is always empty per C7 §4.</summary>
    private static readonly string EnemiesTable = F(
        "---",
        "c7: \"1.4\"",
        "sheet: enemies",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  atk: { type: int }",
        "  note: { type: str }",
        "  dps: { type: fixed(2), formula: \"[@atk] / 60\" }",
        "---",
        "id\tatk\tnote\tdps",
        "goblin\t100\thello\t",
        "boss\t500\t\\N\t");

    /// <summary>Same table, plus an exception section (C7 §7.1) overriding boss's dps.</summary>
    private static readonly string EnemiesTableWithException = F(
        "---",
        "c7: \"1.4\"",
        "sheet: enemies",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  atk: { type: int }",
        "  note: { type: str }",
        "  dps: { type: fixed(2), formula: \"[@atk] / 60\" }",
        "---",
        "id\tatk\tnote\tdps",
        "goblin\t100\thello\t",
        "boss\t500\t\\N\t",
        "---",
        "c7: \"1.4\"",
        "sheet: enemies",
        "mode: exceptions",
        "---",
        "id\tcolumn\tformula\tnote",
        "boss\tdps\t[@atk] / 30\t\\N");

    /// <summary>A grid section (C7 §7.2, not addressable by key) alongside an ordinary table.</summary>
    private static readonly string EnemiesTableWithGrid = F(
        "---",
        "c7: \"1.4\"",
        "sheet: calc_scratch",
        "mode: grid",
        "---",
        "A1\t100\t",
        "---",
        "c7: \"1.4\"",
        "sheet: enemies",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  atk: { type: int }",
        "---",
        "id\tatk",
        "goblin\t100");

    [Fact]
    public void Editor_UpsertExistingKey_UpdatesOnlyGivenColumnsAndKeepsPosition()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemiesTable);
        Assert.True(original.Ok, string.Join("; ", original.Errors));

        TsheetEditor editor = TsheetEditor.From(original);
        editor.Upsert("enemies", new Dictionary<string, string?> { ["id"] = "goblin", ["atk"] = "999" });

        TsheetEditResult result = editor.Apply();

        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Document!.Sheets);
        Assert.Equal(2, sheet.Rows.Count);
        // Position unchanged: goblin is still first, boss still second.
        Assert.Equal("goblin", sheet.Rows[0].GetString("id"));
        Assert.Equal("boss", sheet.Rows[1].GetString("id"));
        // Only atk changed; note (not given) is untouched.
        Assert.Equal(999, sheet.Rows[0].GetInt("atk"));
        Assert.Equal("hello", sheet.Rows[0].GetString("note"));
        // The other row was not touched at all.
        Assert.Equal(500, sheet.Rows[1].GetInt("atk"));
        Assert.True(sheet.Rows[1].IsMissing("note"));
    }

    [Fact]
    public void Editor_WriteToFormulaColumn_FailsNamingTheColumn()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemiesTable);
        Assert.True(original.Ok, string.Join("; ", original.Errors));

        TsheetEditor editor = TsheetEditor.From(original);
        editor.Upsert("enemies", new Dictionary<string, string?> { ["id"] = "goblin", ["dps"] = "10.00" });

        TsheetEditResult result = editor.Apply();

        Assert.False(result.Ok);
        Assert.Null(result.Document);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula && e.Column == "dps");
    }

    [Fact]
    public void Editor_NullIsMissingAndEmptyStringIsEmpty()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemiesTable);
        Assert.True(original.Ok, string.Join("; ", original.Errors));

        TsheetEditor editor = TsheetEditor.From(original);
        editor.Upsert("enemies", new Dictionary<string, string?> { ["id"] = "orc", ["atk"] = "80", ["note"] = null });
        editor.Upsert("enemies", new Dictionary<string, string?> { ["id"] = "slime", ["atk"] = "10", ["note"] = "" });

        TsheetEditResult result = editor.Apply();

        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Document!.Sheets);

        TsheetRow orc = sheet.Rows.Single(r => r.GetString("id") == "orc");
        Assert.True(orc.IsMissing("note"));

        TsheetRow slime = sheet.Rows.Single(r => r.GetString("id") == "slime");
        Assert.False(slime.IsMissing("note"));
        Assert.Equal(string.Empty, slime.GetString("note"));
    }

    [Fact]
    public void Editor_MissingKeyColumn_Fails()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemiesTable);
        Assert.True(original.Ok, string.Join("; ", original.Errors));

        TsheetEditor editor = TsheetEditor.From(original);
        editor.Upsert("enemies", new Dictionary<string, string?> { ["atk"] = "80" }); // no "id".

        TsheetEditResult result = editor.Apply();

        Assert.False(result.Ok);
        Assert.Null(result.Document);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Key && e.Column == "id");
    }

    [Fact]
    public void Editor_Remove_DeletesRow()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemiesTable);
        Assert.True(original.Ok, string.Join("; ", original.Errors));

        TsheetEditor editor = TsheetEditor.From(original);
        editor.Remove("enemies", new[] { "boss" });

        TsheetEditResult result = editor.Apply();

        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetSheet sheet = Assert.Single(result.Document!.Sheets);
        TsheetRow row = Assert.Single(sheet.Rows);
        Assert.Equal("goblin", row.GetString("id"));
    }

    [Fact]
    public void Editor_RemoveKeyReferencedByExceptionEntry_FailsNamingTheKey()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemiesTableWithException);
        Assert.True(original.Ok, string.Join("; ", original.Errors));

        TsheetEditor editor = TsheetEditor.From(original);
        editor.Remove("enemies", new[] { "boss" });

        TsheetEditResult result = editor.Apply();

        Assert.False(result.Ok);
        Assert.Null(result.Document);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Key
            && e.RowKey is not null && e.RowKey.Contains("boss")
            && e.Column == "dps");
    }

    [Fact]
    public void Editor_GridSection_FailsNamingTheSection()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemiesTableWithGrid);
        Assert.True(original.Ok, string.Join("; ", original.Errors));
        Assert.Contains("calc_scratch", original.SkippedGridSections);

        TsheetEditor editor = TsheetEditor.From(original);
        editor.Upsert("calc_scratch", new Dictionary<string, string?> { ["id"] = "x" });

        TsheetEditResult result = editor.Apply();

        Assert.False(result.Ok);
        Assert.Null(result.Document);
        Assert.Contains(result.Errors, e => e.Sheet == "calc_scratch");
    }

    /// <summary>D19 B1's re-parse is the backstop for defects TsheetEditor's own per-operation
    /// checks do not look for at all -- an out-of-range/malformed value for a column's declared
    /// type (C7 §3) is never checked by <see cref="TsheetEditor"/> itself, only by re-running the
    /// same pipeline <c>check</c> uses.</summary>
    [Fact]
    public void Editor_UpsertInvalidTypeValue_FailsViaTheSameCheckAsCheckCommand()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemiesTable);
        Assert.True(original.Ok, string.Join("; ", original.Errors));

        TsheetEditor editor = TsheetEditor.From(original);
        editor.Upsert("enemies", new Dictionary<string, string?> { ["id"] = "orc", ["atk"] = "not-a-number" });

        TsheetEditResult result = editor.Apply();

        Assert.False(result.Ok);
        Assert.Null(result.Document);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Type && e.Column == "atk");
    }

    [Fact]
    public void Editor_FailedApply_LeavesOriginalDocumentUnchanged_AndCollectsAllErrors()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemiesTable);
        Assert.True(original.Ok, string.Join("; ", original.Errors));
        byte[] beforeBytes = original.WriteBytes();

        TsheetEditor editor = TsheetEditor.From(original);
        editor.Upsert("enemies", new Dictionary<string, string?> { ["atk"] = "1" }); // break #1: no key column.
        editor.Upsert("enemies", new Dictionary<string, string?> { ["id"] = "goblin", ["dps"] = "1.00" }); // break #2: formula column.

        TsheetEditResult result = editor.Apply();

        Assert.False(result.Ok);
        Assert.Null(result.Document);
        Assert.Equal(2, result.Errors.Count);

        // The original TsheetReadResult was never mutated by the failed Apply().
        Assert.Equal(beforeBytes, original.WriteBytes());
        TsheetSheet originalSheet = Assert.Single(original.Sheets);
        Assert.Equal(2, originalSheet.Rows.Count);
        Assert.Equal(100, originalSheet.Rows[0].GetInt("atk"));
    }
}
