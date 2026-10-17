using System.Text.Json;

namespace Tsheet.Core.Tests;

/// <summary>
/// C7 section 5.3: the machine-readable allow-list file must exist, carry the C7 version, and
/// let a consumer see by inspection alone that no volatile/random/current-time/dynamic-array
/// candidate slipped in. <c>docs/c7-allowed-functions.json</c> is committed source, not a
/// build artifact: C7 section 5.3 promises it ships with the contract version, and the consumer
/// checks against that same file. "Can be generated" and "can be shipped" are not the same thing.
/// </summary>
public class AllowedFunctionsDocumentTests
{
    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir.Length > 0)
        {
            if (File.Exists(Path.Combine(dir, "Tsheet.slnx")))
            {
                return dir;
            }
            string? parent = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar));
            if (parent is null || parent == dir) break;
            dir = parent;
        }
        throw new InvalidOperationException("Could not locate repo root (Tsheet.slnx) from " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Generate_ProducesTheDocumentedShape()
    {
        string json = AllowedFunctionsDocument.Generate();
        using JsonDocument doc = JsonDocument.Parse(json);

        Assert.Equal("1.7", doc.RootElement.GetProperty("c7").GetString());

        var allowed = doc.RootElement.GetProperty("allowed").EnumerateArray().Select(e => e.GetString()).ToHashSet();
        var excludedVolatile = doc.RootElement.GetProperty("excluded").GetProperty("volatile").EnumerateArray().Select(e => e.GetString()).ToHashSet();
        var excludedDynamic = doc.RootElement.GetProperty("excluded").GetProperty("dynamic_array").EnumerateArray().Select(e => e.GetString()).ToHashSet();
        var excludedExplicit = doc.RootElement.GetProperty("excluded").GetProperty("explicit").EnumerateArray().Select(e => e.GetString()).ToHashSet();

        // The banned candidates must not appear in "allowed" -- and by design, every one of them
        // is visible in one of the "excluded" groups instead of just being absent.
        string[] banned = { "RAND", "NOW", "TODAY", "LET", "LAMBDA", "FILTER", "SORT", "UNIQUE" };
        foreach (string name in banned)
        {
            Assert.DoesNotContain(name, allowed);
            Assert.True(
                excludedVolatile.Contains(name) || excludedDynamic.Contains(name) || excludedExplicit.Contains(name),
                $"{name} must be visible in one of the excluded groups, not just absent from 'allowed'.");
        }

        Assert.Contains("SUM", allowed);
        Assert.Contains("IF", allowed);
        Assert.Contains("VLOOKUP", allowed);

        // C7 v1.3 §5.3: XLOOKUP moved from excluded.explicit into allowed, but only with its
        // argument-count restriction visible in "restrictions" -- an allow-listed name alone
        // cannot say "only in this shape" (task011 A3/A4).
        Assert.Contains("XLOOKUP", allowed);
        Assert.DoesNotContain("XLOOKUP", excludedExplicit);

        JsonElement restrictions = doc.RootElement.GetProperty("restrictions");
        JsonElement xlookupRestriction = restrictions.GetProperty("XLOOKUP");
        var argCounts = xlookupRestriction.GetProperty("arg_count").EnumerateArray().Select(e => e.GetInt32()).ToHashSet();
        Assert.Equal(new HashSet<int> { 3, 4 }, argCounts);
        Assert.False(string.IsNullOrWhiteSpace(xlookupRestriction.GetProperty("note").GetString()));
    }

    /// <summary>
    /// The file under <c>docs/</c> is committed, not generated on demand: C7 section 5.3 ships it
    /// alongside the contract version so the consumer checks against the same file. This test
    /// therefore compares the committed file with what the allow list generates and fails on
    /// drift -- it must not overwrite the file, or drift would never be visible.
    /// Regenerate with <c>AllowedFunctionsDocument.WriteTo(path)</c> when the allow list changes.
    /// </summary>
    [Fact]
    public void TheCommittedDocumentMatchesTheAllowList()
    {
        string path = Path.Combine(RepoRoot(), "docs", "c7-allowed-functions.json");

        Assert.True(File.Exists(path), $"{path} is committed source (C7 5.3); it must exist.");
        Assert.Equal(AllowedFunctionsDocument.Generate(), File.ReadAllText(path));
    }

    [Fact]
    public void Generate_IsDeterministic()
    {
        Assert.Equal(AllowedFunctionsDocument.Generate(), AllowedFunctionsDocument.Generate());
    }
}
