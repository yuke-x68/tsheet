namespace Tsheet.Formula;

/// <summary>Result of checking a formula against <see cref="FormulaFunctionAllowList"/>.</summary>
public sealed class FormulaCheckResult
{
    public bool IsAllowed { get; }

    /// <summary>Function names found in the formula that are not in the allow list.</summary>
    public IReadOnlyList<string> RejectedFunctionNames { get; }

    private FormulaCheckResult(bool isAllowed, IReadOnlyList<string> rejectedFunctionNames)
    {
        IsAllowed = isAllowed;
        RejectedFunctionNames = rejectedFunctionNames;
    }

    public static FormulaCheckResult Ok() => new(true, Array.Empty<string>());

    public static FormulaCheckResult Rejected(IReadOnlyList<string> rejectedFunctionNames) =>
        new(false, rejectedFunctionNames);
}
