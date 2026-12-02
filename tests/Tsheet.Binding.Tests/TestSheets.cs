using Tsheet.Core;

namespace Tsheet.Binding.Tests;

internal static class TestSheets
{
    public static TsheetSheet ParseSingle(string c7Text)
    {
        TsheetReadResult result = TsheetReadResult.ReadText(c7Text.Replace("\r\n", "\n"));
        Assert.True(result.Ok, "Fixture C7 text failed to parse:\n" + string.Join("\n", result.Errors));
        return Assert.Single(result.Sheets);
    }
}
