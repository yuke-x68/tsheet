namespace Tsheet.Core;

/// <summary>C7 §10.3 (v1.7, R23): one (sheet, column) pair where a cell the xlsx no longer had
/// was read back as an empty string rather than missing (\N), because the original text already
/// had an empty string at that same (key, column) -- an editor (measured: LibreOffice) that
/// drops an empty-string cell on save must not be read as the person having cleared the field.
/// Never applied silently: every such read-back is counted here so the caller can report it
/// (C7 §10.3's "黙って直さない").</summary>
public sealed record RestoredEmptyStringColumn(string Sheet, string Column, int Count);
