namespace Tsheet.Formula;

/// <summary>Result of checking a formula against the C7 §5.1 v1 scope restrictions (cross-table/
/// cross-sheet references, table item specifiers, multi-column structured ranges).</summary>
public sealed class FormulaScopeCheckResult
{
    public bool IsInScope { get; }

    /// <summary>Human-readable reason the formula is out of v1 scope, or null when in scope.</summary>
    public string? Reason { get; }

    private FormulaScopeCheckResult(bool isInScope, string? reason)
    {
        IsInScope = isInScope;
        Reason = reason;
    }

    public static FormulaScopeCheckResult Ok() => new(true, null);

    public static FormulaScopeCheckResult Violation(string reason) => new(false, reason);
}
