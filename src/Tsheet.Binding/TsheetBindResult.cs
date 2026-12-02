namespace Tsheet.Binding;

/// <summary>The result of <see cref="TsheetBinder.Bind{TRow}(Tsheet.Core.TsheetSheet)"/>.
/// Either <see cref="Ok"/> is <see langword="true"/> and <see cref="Rows"/> holds all bound rows,
/// or <see cref="Ok"/> is <see langword="false"/>, <see cref="Rows"/> is empty, and
/// <see cref="Errors"/> holds every error collected across schema checks and rows.</summary>
public sealed class TsheetBindResult<TRow>
{
    public bool Ok => Errors.Count == 0;

    public IReadOnlyList<TRow> Rows { get; }

    public IReadOnlyList<TsheetBindError> Errors { get; }

    private TsheetBindResult(IReadOnlyList<TRow> rows, IReadOnlyList<TsheetBindError> errors)
    {
        Rows = rows;
        Errors = errors;
    }

    internal static TsheetBindResult<TRow> Success(IReadOnlyList<TRow> rows) =>
        new(rows, Array.Empty<TsheetBindError>());

    internal static TsheetBindResult<TRow> Failure(IReadOnlyList<TsheetBindError> errors) =>
        new(Array.Empty<TRow>(), errors);

    public IReadOnlyList<TRow> GetRowsOrThrow()
    {
        if (Ok)
        {
            return Rows;
        }

        string details = string.Join("\n", Errors.Select(e => e.ToString()));
        throw new InvalidOperationException($"Binding failed for '{typeof(TRow).Name}' with {Errors.Count} error(s):\n{details}");
    }
}
