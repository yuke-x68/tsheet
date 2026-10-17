using System.Text;

namespace Tsheet.Formula;

/// <summary>
/// Conversions between 1-based sheet column indexes and A1-style column letters (A, B, ..., Z, AA, ...).
/// </summary>
internal static class A1Reference
{
    public static string ColumnLetters(int columnIndex1Based)
    {
        if (columnIndex1Based < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(columnIndex1Based), "Column index must be 1-based (>= 1).");
        }

        var sb = new StringBuilder();
        int n = columnIndex1Based;
        while (n > 0)
        {
            int rem = (n - 1) % 26;
            sb.Insert(0, (char)('A' + rem));
            n = (n - 1) / 26;
        }
        return sb.ToString();
    }

    public static int ColumnIndex(string columnLetters)
    {
        if (string.IsNullOrEmpty(columnLetters))
        {
            throw new ArgumentException("Column letters must not be empty.", nameof(columnLetters));
        }

        int result = 0;
        foreach (char c in columnLetters)
        {
            char upper = char.ToUpperInvariant(c);
            if (upper is < 'A' or > 'Z')
            {
                throw new ArgumentException($"'{columnLetters}' is not a valid A1 column reference.", nameof(columnLetters));
            }
            result = result * 26 + (upper - 'A' + 1);
        }
        return result;
    }
}
