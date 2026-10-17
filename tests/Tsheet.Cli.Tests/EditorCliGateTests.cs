using Tsheet.Core;

namespace Tsheet.Cli.Tests;

/// <summary>task017 (<c>docs/design.md</c> D19 B1/B5): the real evidence that <see
/// cref="TsheetEditor"/>'s output can never fail <c>check</c> / <c>fmt --check</c> is running the
/// actual production commands against it -- not re-deriving their pass/fail logic in a unit test.
/// This is the only editor test that belongs here rather than in <c>Tsheet.Core.Tests</c>: it needs
/// the real CLI, which only this test project references.</summary>
public sealed class EditorCliGateTests
{
    private static readonly string EnemiesTable = Fixtures.F(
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

    [Fact]
    public void Editor_UpsertNewKey_AppendsRowAndOutputPassesCheckAndFmt()
    {
        TsheetReadResult original = TsheetReadResult.ReadText(EnemiesTable);
        Assert.True(original.Ok, string.Join("; ", original.Errors));

        TsheetEditor editor = TsheetEditor.From(original);
        editor.Upsert("enemies", new Dictionary<string, string?> { ["id"] = "orc", ["atk"] = "80", ["note"] = "new arrival" });

        TsheetEditResult result = editor.Apply();
        Assert.True(result.Ok, string.Join("; ", result.Errors));

        TsheetSheet sheet = Assert.Single(result.Document!.Sheets);
        Assert.Equal(3, sheet.Rows.Count);
        Assert.Equal("orc", sheet.Rows[2].GetString("id")); // Appended at the end (D19 B5).

        using var dir = new TempDir();
        string file = dir.FilePath("enemies.c7");
        File.WriteAllBytes(file, result.Document!.WriteBytes());

        // The real proof (D19 B1): the actual `check` and `fmt --check` commands, run against the
        // file this API produced, both pass.
        (int checkExit, _, string checkErr) = CliRunner.Run("check", file);
        Assert.Equal(0, checkExit);
        Assert.Equal(string.Empty, checkErr);

        (int fmtExit, _, string fmtErr) = CliRunner.Run("fmt", file, "--check");
        Assert.Equal(0, fmtExit);
        Assert.Equal(string.Empty, fmtErr);
    }
}
