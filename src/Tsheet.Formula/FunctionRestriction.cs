namespace Tsheet.Formula;

/// <summary>A per-function restriction that allow-list membership alone cannot express (C7 §5.3):
/// XLOOKUP is in the v1.3 allow list, but only in its default-mode shape (3 or 4 arguments).
/// Plain data, no JSON-serialization concerns -- <c>Tsheet.Core.AllowedFunctionsDocument</c> maps
/// this into its own serializable shape, the same separation it already keeps for <see
/// cref="FormulaFunctionAllowList.Allowed"/>.</summary>
public sealed class FunctionRestriction
{
    /// <summary>Argument counts this function is allowed to appear with.</summary>
    public IReadOnlyList<int> ArgCounts { get; }

    /// <summary>Why the restriction exists, for the machine-readable file's human readers.</summary>
    public string Note { get; }

    public FunctionRestriction(IReadOnlyList<int> argCounts, string note)
    {
        ArgCounts = argCounts;
        Note = note;
    }
}
