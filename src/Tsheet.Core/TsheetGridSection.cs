namespace Tsheet.Core;

/// <summary>A <c>mode: grid</c> section (C7 §7.2), decoded into cells for a consumer that needs
/// to place them on an xlsx sheet. Never part of <see cref="TsheetReadResult.Sheets"/> or the
/// pass/fail contract -- see <see cref="TsheetGridCell"/>.</summary>
public sealed class TsheetGridSection
{
    public string Name { get; }
    public IReadOnlyList<TsheetGridCell> Cells { get; }

    internal TsheetGridSection(string name, IReadOnlyList<TsheetGridCell> cells)
    {
        Name = name;
        Cells = cells;
    }
}
