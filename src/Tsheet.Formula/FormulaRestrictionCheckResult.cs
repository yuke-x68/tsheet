namespace Tsheet.Formula;

/// <summary>Result of checking a formula against <see cref="FormulaFunctionAllowList.Restrictions"/>
/// (C7 §5.3: per-function restrictions an allow-list-membership check alone cannot express, e.g.
/// XLOOKUP's argument-count limit).</summary>
public sealed class FormulaRestrictionCheckResult
{
    public bool IsOk { get; }

    /// <summary>Human-readable reason the formula violates a restriction, or null when it does not.</summary>
    public string? Reason { get; }

    private FormulaRestrictionCheckResult(bool isOk, string? reason)
    {
        IsOk = isOk;
        Reason = reason;
    }

    public static FormulaRestrictionCheckResult Ok() => new(true, null);

    public static FormulaRestrictionCheckResult Violation(string reason) => new(false, reason);
}
