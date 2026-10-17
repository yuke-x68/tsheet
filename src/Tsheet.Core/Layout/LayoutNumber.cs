using System.Globalization;

namespace Tsheet.Core;

/// <summary>layout-format.md A8: every numeric value (percent, pt, character width) is
/// InvariantCulture, rounded to 2 decimal digits, with trailing zeros (and a now-bare decimal
/// point) dropped -- reuses <see cref="FixedPointRounding"/>'s existing half-away-from-zero
/// rounding rather than a second rounding rule.</summary>
internal static class LayoutNumber
{
    public static string Format(double value)
    {
        decimal rounded = FixedPointRounding.RoundAwayFromZero(value, 2);
        return rounded.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public static bool TryParse(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>True when two already-canonical values differ by more than <paramref
    /// name="tolerance"/> -- layout-format.md C4's width (0.5 char) / height (0.75 pt)
    /// tolerances.</summary>
    public static bool DiffersBeyond(double a, double b, double tolerance) => Math.Abs(a - b) > tolerance;
}
