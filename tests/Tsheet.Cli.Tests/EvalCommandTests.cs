namespace Tsheet.Cli.Tests;

/// <summary>task006a2 completion criteria: `eval` never writes the text file (computed values are
/// a derived, never-stored view -- C7 §1), and its exit code is 0/1.</summary>
public sealed class EvalCommandTests
{
    [Fact]
    public void Succeeds_PrintsComputedValues_AndDoesNotWriteTheTextFile()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("orders.c7", Fixtures.GoodWithFormula);
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, string stdout, string stderr) = CliRunner.Run("eval", file);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr);
        Assert.Contains("小計", stdout); // the formula column's name, in the printed header
        Assert.Contains("300.00", stdout); // a1: 数量3 * 単価100.00
        Assert.Contains("1252.50", stdout); // a2: 数量5 * 単価250.50

        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void Fails_OnInvalidFile_AndDoesNotWrite()
    {
        using var dir = new TempDir();
        string file = dir.WriteFile("bad.c7", Fixtures.UnknownVersion);
        byte[] before = File.ReadAllBytes(file);

        (int exitCode, _, string stderr) = CliRunner.Run("eval", file);

        Assert.Equal(1, exitCode);
        Assert.NotEmpty(stderr);
        Assert.Equal(before, File.ReadAllBytes(file));
    }
}
