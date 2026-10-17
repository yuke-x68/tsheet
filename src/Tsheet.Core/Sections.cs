namespace Tsheet.Core;

/// <summary>A section that knows how to render its own lines (including both <c>---</c>
/// delimiters) for <see cref="TsheetReadResult.Write"/>.</summary>
internal interface ISectionModel
{
    string Sheet { get; }
    IReadOnlyList<string> RenderLines();
}

/// <summary>
/// A section this library does not interpret, preserved by echoing its original lines verbatim.
/// Used for <c>mode: grid</c> (C7 §7.2: "読まないが1バイトも動かさず保つ") and for any section
/// this reader chooses not to parse (unsupported <c>c7</c> version, unrecognized <c>mode</c>) so
/// that one bad section does not corrupt the round trip of the rest of the file.
/// </summary>
internal sealed class RawSectionModel : ISectionModel
{
    public string Sheet { get; }
    private readonly IReadOnlyList<string> _rawLines;

    public RawSectionModel(string sheet, IReadOnlyList<string> rawLines)
    {
        Sheet = sheet;
        _rawLines = rawLines;
    }

    public IReadOnlyList<string> RenderLines() => _rawLines;
}

/// <summary>A parsed <c>mode: table</c> section, retaining every structurally decodable row
/// (correct field count, valid escapes) regardless of whether its values passed type-checking,
/// so <see cref="RenderLines"/> stays faithful even when <see cref="TsheetReadResult.Ok"/> is
/// false because of a type error elsewhere in the same section.</summary>
internal sealed class TableSectionModel : ISectionModel
{
    public string Sheet { get; }
    private readonly FrontMatter.SectionFrontMatter _frontMatter;
    private readonly IReadOnlyList<TsheetColumn> _columns;
    private readonly IReadOnlyList<FieldValue[]> _rows;

    public TableSectionModel(string sheet, FrontMatter.SectionFrontMatter frontMatter, IReadOnlyList<TsheetColumn> columns, IReadOnlyList<FieldValue[]> rows)
    {
        Sheet = sheet;
        _frontMatter = frontMatter;
        _columns = columns;
        _rows = rows;
    }

    /// <summary>Same section (front matter, columns, header) with its body rows replaced --
    /// task005b2's xlsx read-back re-derives row values from an edited xlsx but has no way to
    /// recover front-matter text from it.</summary>
    internal TableSectionModel WithRows(IReadOnlyList<FieldValue[]> rows) => new(Sheet, _frontMatter, _columns, rows);

    internal IReadOnlyList<TsheetColumn> Columns => _columns;

    /// <summary>The front matter as written, without its <c>---</c> delimiters.</summary>
    internal IReadOnlyList<string> FrontMatterLines => FrontMatter.FrontMatterWriter.Write(_frontMatter);

    public IReadOnlyList<string> RenderLines()
    {
        var lines = new List<string> { "---" };
        lines.AddRange(FrontMatter.FrontMatterWriter.Write(_frontMatter));
        lines.Add("---");
        lines.Add(string.Join('\t', _columns.Select(c => c.Name)));
        foreach (FieldValue[] row in _rows)
        {
            lines.Add(RowEscaping.EncodeRow(row));
        }
        return lines;
    }
}

/// <summary>A parsed <c>mode: exceptions</c> section (C7 §7.1). The body header is derived from
/// the target table's key columns, not declared in this section's own front matter.</summary>
internal sealed class ExceptionSectionModel : ISectionModel
{
    public string Sheet { get; }
    private readonly FrontMatter.SectionFrontMatter _frontMatter;
    private readonly IReadOnlyList<string> _targetKeyColumns;
    private readonly IReadOnlyList<TsheetExceptionEntry> _entries;

    public ExceptionSectionModel(string sheet, FrontMatter.SectionFrontMatter frontMatter, IReadOnlyList<string> targetKeyColumns, IReadOnlyList<TsheetExceptionEntry> entries)
    {
        Sheet = sheet;
        _frontMatter = frontMatter;
        _targetKeyColumns = targetKeyColumns;
        _entries = entries;
    }

    /// <summary>Same section with its entries replaced -- task005b2 uses this to re-derive an
    /// entry's <c>formula</c> field from what is actually in the xlsx (collapsed back to a
    /// structured reference, C7 §5.1), since a formula could have been edited; <c>note</c> has
    /// no representation in the xlsx at all and is never touched here.</summary>
    internal ExceptionSectionModel WithEntries(IReadOnlyList<TsheetExceptionEntry> entries) =>
        new(Sheet, _frontMatter, _targetKeyColumns, entries);

    public IReadOnlyList<string> RenderLines()
    {
        var lines = new List<string> { "---" };
        lines.AddRange(FrontMatter.FrontMatterWriter.Write(_frontMatter));
        lines.Add("---");

        var header = new List<string>(_targetKeyColumns) { "column", "formula", "note" };
        lines.Add(string.Join('\t', header));

        foreach (TsheetExceptionEntry entry in _entries)
        {
            var fields = new List<FieldValue>(_targetKeyColumns.Count + 3);
            foreach (string keyCol in _targetKeyColumns)
            {
                fields.Add(FieldValue.Of(entry.Key[keyCol]));
            }
            fields.Add(FieldValue.Of(entry.Column));
            fields.Add(entry.Formula is null ? FieldValue.Missing : FieldValue.Of(entry.Formula));
            fields.Add(entry.Note is null ? FieldValue.Missing : FieldValue.Of(entry.Note));

            lines.Add(RowEscaping.EncodeRow(fields));
        }

        return lines;
    }
}
