using System.Text;
using static Tsheet.Core.Tests.Fixtures;

namespace Tsheet.Core.Tests;

/// <summary>
/// C7 section 10: text -> read -> write must reproduce the original bytes exactly, with no
/// normalization drift. Every fixture here is already this library's own canonical form, so a
/// faithful implementation must echo it back unchanged, down to the byte.
/// </summary>
public class RoundTripTests
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static IEnumerable<object[]> RepresentativeFiles()
    {
        yield return new object[] { "Enemy (Japanese sheet/column names, formula column)", Enemy };
        yield return new object[] { "Items (compound key, enum, date, fixed)", Items };
        yield return new object[] { "Escapes (all seven C7 4.1 escapes)", Escapes };
        yield return new object[] { "GridAndTable (grid section preserved untouched)", GridAndTable };
        yield return new object[] { "TableWithException (table + exception section)", TableWithException };
    }

    [Theory]
    [MemberData(nameof(RepresentativeFiles))]
    public void ReadThenWrite_ReproducesOriginalBytesExactly(string label, string fixture)
    {
        byte[] originalBytes = Utf8NoBom.GetBytes(fixture);

        TsheetReadResult result = TsheetReadResult.ReadBytes(originalBytes);
        Assert.True(result.Ok, $"{label}: expected Ok, got errors: {string.Join("; ", result.Errors)}");

        byte[] writtenBytes = result.WriteBytes();

        Assert.Equal(originalBytes, writtenBytes);
    }

    [Fact]
    public void GridAndTable_HasFiveOrMoreCompanionFixtures()
    {
        // Sanity check on the fixture set itself: at least 5 representative files, at least one
        // of which contains a grid section (C7 section 7.2).
        var files = RepresentativeFiles().ToList();
        Assert.True(files.Count >= 5);
        Assert.Contains(files, f => ((string)f[1]).Contains("mode: grid"));
    }
}
