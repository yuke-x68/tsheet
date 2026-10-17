namespace Tsheet.Xlsx;

/// <summary>One evaluated row's formula-column values (C7 §8.3 <c>Ordinal</c>), keyed by column
/// name. Only formula columns appear here -- a data column's value is already in the source text
/// (C7 §1: results are not stored, so this is the CLI's <c>eval</c> read-out, not anything written
/// back). <paramref name="Key"/> is the row's key formatted for display (C7 §6), or null when the
/// sheet declares no key.</summary>
public sealed record EvaluatedRow(int Ordinal, string? Key, IReadOnlyDictionary<string, string> FormulaValues);

/// <summary>One sheet's evaluated formula columns, in declaration order.</summary>
public sealed record EvaluatedSheet(string Name, IReadOnlyList<string> FormulaColumns, IReadOnlyList<EvaluatedRow> Rows);

/// <summary>The result of <see cref="FormulaEvaluator.Evaluate"/>. Mirrors
/// <c>Tsheet.Core.TsheetReadResult</c>'s error-collection shape (C7 §8.2: every error is
/// collected, evaluation never stops at the first one).</summary>
public sealed class EvaluationResult
{
    public bool Ok => Errors.Count == 0;
    public IReadOnlyList<Tsheet.Core.TsheetError> Errors { get; }
    public IReadOnlyList<EvaluatedSheet> Sheets { get; }

    internal EvaluationResult(IReadOnlyList<Tsheet.Core.TsheetError> errors, IReadOnlyList<EvaluatedSheet> sheets)
    {
        Errors = errors;
        Sheets = sheets;
    }
}
