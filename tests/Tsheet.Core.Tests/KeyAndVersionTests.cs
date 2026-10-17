using static Tsheet.Core.Tests.Fixtures;

namespace Tsheet.Core.Tests;

public class KeyAndVersionTests
{
    [Fact]
    public void DuplicateKey_FailsTheRead()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(DuplicateKey);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Key);
    }

    [Fact]
    public void UniqueKeys_DoNotFail()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(Enemy);

        Assert.True(result.Ok, string.Join("; ", result.Errors));
        Assert.DoesNotContain(result.Errors, e => e.Kind == TsheetErrorKind.Key);
    }

    [Fact]
    public void UnknownC7Version_FailsTheRead()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(UnknownVersion);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Contract && e.Message.Contains("9.9"));
        // An unsupported-version section must not be silently interpreted as a table.
        Assert.Empty(result.Sheets);
    }

    [Fact]
    public void SupportedVersion_IsReportedAsContractVersion()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(Enemy);

        Assert.Equal("1.0", result.ContractVersion);
    }

    /// <summary>C7 §9: a v1.6 reader must still read v1.0 through v1.5 files (task008 item A3;
    /// task011 A1; task013 E1; task018 B1; task022 B1).</summary>
    [Theory]
    [InlineData("1.0")]
    [InlineData("1.1")]
    [InlineData("1.2")]
    [InlineData("1.3")]
    [InlineData("1.4")]
    [InlineData("1.5")]
    [InlineData("1.6")]
    [InlineData("1.7")]
    public void EveryDeclaredSupportedVersion_ReadsSuccessfully(string version)
    {
        string fixture = F(
            "---",
            $"c7: \"{version}\"",
            "sheet: v_check",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "---",
            "id",
            "r1");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.True(result.Ok, string.Join("; ", result.Errors));
        Assert.Equal(version, result.ContractVersion);
    }

    /// <summary>C7 §9 / task022 B1: v1.6 is accepted, and every older declared version (v1.0
    /// through v1.5) still reads -- both checked in one test since they are the same claim
    /// ("each new version was *added*, not *substituted*") from opposite ends.</summary>
    [Fact]
    public void LatestVersion_IsAccepted_AndOlderVersionsStillRead()
    {
        foreach (string version in new[] { "1.0", "1.1", "1.2", "1.3", "1.4", "1.5", "1.6", "1.7" })
        {
            string fixture = F(
                "---",
                $"c7: \"{version}\"",
                "sheet: v_check",
                "mode: table",
                "key: [id]",
                "columns:",
                "  id: { type: str }",
                "---",
                "id",
                "r1");

            TsheetReadResult result = TsheetReadResult.ReadText(fixture);

            Assert.True(result.Ok, $"c7 \"{version}\": {string.Join("; ", result.Errors)}");
            Assert.Equal(version, result.ContractVersion);
        }
    }

    /// <summary>C7 §9: an unknown version fails the read rather than being silently interpreted
    /// (task008 item A3 -- the reader must not just accept "anything <= its own version").</summary>
    [Theory]
    [InlineData("1.8")]
    [InlineData("2.0")]
    public void UnknownVersionNewerThanSupported_FailsTheRead(string version)
    {
        string fixture = F(
            "---",
            $"c7: \"{version}\"",
            "sheet: v_check",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "---",
            "id",
            "r1");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Contract && e.Message.Contains(version));
        Assert.Empty(result.Sheets);
    }
}
