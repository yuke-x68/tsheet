namespace Tsheet.Core;

/// <summary>A parsed <c>mode: exceptions</c> section (C7 §7.1), overriding cells of the table
/// section named by <see cref="TargetSheet"/>.</summary>
public sealed class TsheetExceptionSection
{
    public string TargetSheet { get; }
    public IReadOnlyList<TsheetExceptionEntry> Entries { get; }

    internal TsheetExceptionSection(string targetSheet, IReadOnlyList<TsheetExceptionEntry> entries)
    {
        TargetSheet = targetSheet;
        Entries = entries;
    }
}
