namespace Tsheet.Core;

/// <summary>
/// One cell of a <c>mode: grid</c> section's body (C7 §7.2: "セル番地・値・数式を1セル1行で疎に
/// 並べる"). This reader does not import grid sections (C7 §7.2's "取り込み器は格子節を読まない"
/// governs <see cref="TsheetReadResult.Sheets"/>/<see cref="TsheetReadResult.Ok"/>: grid content
/// is never type-checked, never evaluated, and never fails a read), but a consumer generating
/// xlsx still needs to know what is in the grid to place it on a sheet -- so this decode exists
/// purely as a courtesy for that purpose, entirely separate from the pass/fail contract of §8.
/// </summary>
public sealed class TsheetGridCell
{
    /// <summary>The cell's address, e.g. <c>A1</c>, exactly as decoded from the first field.</summary>
    public string Address { get; }

    /// <summary>The literal value text, or null if the field was empty (no literal value).</summary>
    public string? Value { get; }

    /// <summary>The formula text including its leading <c>=</c>, or null if the field was empty.</summary>
    public string? Formula { get; }

    public TsheetGridCell(string address, string? value, string? formula)
    {
        Address = address;
        Value = value;
        Formula = formula;
    }
}
