namespace Tsheet.Core;

/// <summary>
/// Rounds a <c>fixed(n)</c> value the way C7 §3.2 requires: half away from zero, applied to the
/// binary double the evaluator produced, before any conversion to decimal. Converting to
/// <see cref="decimal"/> first and rounding there gives a different answer for at least one
/// measured case (ROUND(1.005,2): ClosedXML/double gives 1.00, decimal-domain gives 1.01) because
/// 1.005 is not exactly representable in binary floating point. C7 fixes the domain to double so
/// the reconciliation in C7 §5.4 is deterministic.
/// </summary>
public static class FixedPointRounding
{
    /// <summary>
    /// Rounds <paramref name="value"/> to <paramref name="digits"/> decimal places, half away
    /// from zero, in the double domain, then converts the rounded double to decimal.
    /// </summary>
    public static decimal RoundAwayFromZero(double value, int digits)
    {
        if (digits < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(digits), "digits must be >= 0.");
        }

        double rounded = Math.Round(value, digits, MidpointRounding.AwayFromZero);
        return (decimal)rounded;
    }

    /// <summary>
    /// Formats <paramref name="value"/> as canonical <c>fixed(n)</c> text: rounded per
    /// <see cref="RoundAwayFromZero"/> and printed with exactly <paramref name="digits"/> digits
    /// after the decimal point, using an invariant decimal point (never a thousands separator).
    /// </summary>
    public static string Format(double value, int digits)
    {
        decimal rounded = RoundAwayFromZero(value, digits);
        return rounded.ToString("F" + digits, System.Globalization.CultureInfo.InvariantCulture);
    }
}
