namespace Tsheet.Core;

/// <summary>The result of <see cref="TsheetEditor.Apply"/> (task017): applies C7 §8.2's "collect
/// every error before reporting failure" to edits. Either every queued <c>Upsert</c>/<c>Remove</c>
/// succeeded and <see cref="Document"/> is the new, already-re-validated document, or nothing was
/// written and <see cref="Errors"/> names every problem found (not just the first).</summary>
public sealed class TsheetEditResult
{
    public bool Ok => Errors.Count == 0;

    public IReadOnlyList<TsheetError> Errors { get; }

    /// <summary>The edited document, already re-parsed and passing the same checks as <c>check</c>
    /// (C7 §8) -- null when <see cref="Ok"/> is false. Call <see cref="TsheetReadResult.WriteBytes"/>
    /// on it to get canonical (C7 §4.1) bytes to write to disk.</summary>
    public TsheetReadResult? Document { get; }

    private TsheetEditResult(IReadOnlyList<TsheetError> errors, TsheetReadResult? document)
    {
        Errors = errors;
        Document = document;
    }

    internal static TsheetEditResult Success(TsheetReadResult document) => new(Array.Empty<TsheetError>(), document);

    internal static TsheetEditResult Failure(IReadOnlyList<TsheetError> errors) => new(errors, null);
}
