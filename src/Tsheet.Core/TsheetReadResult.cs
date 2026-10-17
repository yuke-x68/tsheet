using System.Text;

namespace Tsheet.Core;

/// <summary>
/// The result of reading a C7 file (C7 section 8.3). Errors are always collected in full before
/// <see cref="Ok"/> is reported false (C7 section 8.2) -- reading never stops at the first
/// problem. <see cref="Write"/> reproduces the file's bytes exactly when nothing has changed
/// (C7 section 10), including <c>mode: grid</c> sections, which are preserved untouched even
/// though they are not read into <see cref="Sheets"/> (C7 section 7.2).
/// </summary>
public sealed class TsheetReadResult
{
    /// <summary>True only when <see cref="Errors"/> is empty.</summary>
    public bool Ok => Errors.Count == 0;

    public IReadOnlyList<TsheetError> Errors { get; }
    public IReadOnlyList<TsheetSheet> Sheets { get; }

    /// <summary>Names of <c>mode: grid</c> sections this reader did not read (C7 section 7.2).
    /// Never silently dropped -- every skipped section is listed here.</summary>
    public IReadOnlyList<string> SkippedGridSections { get; }

    /// <summary>C7 §10.3 (v1.7, R23): every (sheet, column) where a cell missing from an xlsx was
    /// read back as an empty string, not \N, because the original text already had an empty
    /// string at that same (key, column) -- see <see cref="RestoredEmptyStringColumn"/>. Always
    /// empty for a plain text parse; only set via <see cref="WithRestoredEmptyStrings"/>.</summary>
    public IReadOnlyList<RestoredEmptyStringColumn> RestoredEmptyStrings { get; }

    /// <summary>The decoded cells of every <c>mode: grid</c> section, in file order. This is not
    /// part of the read/import contract (C7 section 7.2: the importer does not read grid
    /// sections; nothing here can affect <see cref="Ok"/>) -- it exists so a consumer that needs
    /// to place grid content on an xlsx sheet does not have to re-parse the raw text itself.</summary>
    public IReadOnlyList<TsheetGridSection> Grids { get; }

    public IReadOnlyList<TsheetExceptionSection> ExceptionSections { get; }

    /// <summary>The <c>c7</c> version declared by the first section, or null if the file had no
    /// parseable sections at all.</summary>
    public string? ContractVersion { get; }

    /// <summary>Every section in file order, each rendered as its own independently parseable
    /// text (C7 section 2). Concatenating every <see cref="TsheetSection.Text"/> in order
    /// reproduces <see cref="Write"/>'s output byte-for-byte, since each entry already ends in
    /// exactly one trailing newline: this is what the CLI's <c>split</c>/<c>join</c> (task006a)
    /// builds on -- splitting hands each entry to its own file, joining concatenates the files
    /// back in the same order.</summary>
    public IReadOnlyList<TsheetSection> Sections =>
        _sections.Select(s => new TsheetSection(s.Sheet, string.Join('\n', s.RenderLines()) + "\n")).ToList();

    private readonly IReadOnlyList<ISectionModel> _sections;

    /// <summary>The sections themselves, for <see cref="TableMerge"/>'s section-by-section merge.</summary>
    internal IReadOnlyList<ISectionModel> SectionModels => _sections;

    private TsheetReadResult(ParsedDocument doc)
    {
        Errors = doc.Errors;
        Sheets = doc.Sheets;
        SkippedGridSections = doc.SkippedGridSections;
        RestoredEmptyStrings = doc.RestoredEmptyStrings;
        Grids = doc.GridSections;
        ExceptionSections = doc.ExceptionSections;
        ContractVersion = doc.ContractVersion;
        _sections = doc.Sections;
    }

    /// <summary>Reads and decodes a file's bytes as UTF-8, rejecting a byte-order mark (C7
    /// section 2: "UTF-8 / LF / BOM無し").</summary>
    public static TsheetReadResult ReadBytes(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            var doc = new ParsedDocument
            {
                Ok = false,
                Errors = new List<TsheetError>
                {
                    new("(file)", null, null, null, TsheetErrorKind.Contract, "File starts with a UTF-8 BOM; C7 requires no BOM (C7 section 2)."),
                },
                Sheets = Array.Empty<TsheetSheet>(),
                SkippedGridSections = Array.Empty<string>(),
                GridSections = Array.Empty<TsheetGridSection>(),
                ExceptionSections = Array.Empty<TsheetExceptionSection>(),
                ContractVersion = null,
                Sections = Array.Empty<ISectionModel>(),
            };
            return new TsheetReadResult(doc);
        }

        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            var doc = new ParsedDocument
            {
                Ok = false,
                Errors = new List<TsheetError> { new("(file)", null, null, null, TsheetErrorKind.Contract, $"File is not valid UTF-8: {ex.Message}") },
                Sheets = Array.Empty<TsheetSheet>(),
                SkippedGridSections = Array.Empty<string>(),
                GridSections = Array.Empty<TsheetGridSection>(),
                ExceptionSections = Array.Empty<TsheetExceptionSection>(),
                ContractVersion = null,
                Sections = Array.Empty<ISectionModel>(),
            };
            return new TsheetReadResult(doc);
        }

        return ReadText(text);
    }

    /// <summary>Reads a file from disk. See <see cref="ReadBytes"/> for encoding rules.</summary>
    public static TsheetReadResult Read(string path) => ReadBytes(File.ReadAllBytes(path));

    /// <summary>Reads already-decoded text directly (bypasses the BOM/UTF-8-validity checks that
    /// only make sense at the byte level).</summary>
    public static TsheetReadResult ReadText(string text) => new(DocumentParser.Parse(text));

    /// <summary>Renders the document back to C7 text: UTF-8, LF, no BOM, one trailing newline
    /// (C7 section 2). For a valid document this is byte-for-byte the original text (C7 section
    /// 10), because the writer used is the same canonical writer that decides what counts as
    /// "necessary" escaping (C7 section 4.1).</summary>
    public string Write()
    {
        var lines = new List<string>();
        foreach (ISectionModel section in _sections)
        {
            lines.AddRange(section.RenderLines());
        }
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>Same as <see cref="Write"/>, encoded as UTF-8 without a BOM.</summary>
    public byte[] WriteBytes() => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(Write());

    /// <summary>
    /// Renders this document's text with some table sections' body rows and/or some exception
    /// sections' entries replaced, leaving every other section (front matter, unreplaced
    /// sections, grid sections) byte-identical to what <see cref="Write"/> already produces.
    /// This is task005b2's xlsx read-back: everything an xlsx cannot carry (front matter text,
    /// exception notes, grid sections) has to come from the original document that produced the
    /// xlsx, since it is not recoverable from the workbook itself.
    /// </summary>
    internal string RenderWithReplacements(
        IReadOnlyDictionary<string, IReadOnlyList<FieldValue[]>>? newRowsBySheet,
        IReadOnlyDictionary<string, IReadOnlyList<TsheetExceptionEntry>>? newExceptionEntriesBySheet)
    {
        var lines = new List<string>();
        foreach (ISectionModel section in _sections)
        {
            if (section is TableSectionModel tableModel
                && newRowsBySheet is not null
                && newRowsBySheet.TryGetValue(section.Sheet, out IReadOnlyList<FieldValue[]>? newRows))
            {
                lines.AddRange(tableModel.WithRows(newRows).RenderLines());
            }
            else if (section is ExceptionSectionModel exceptionModel
                && newExceptionEntriesBySheet is not null
                && newExceptionEntriesBySheet.TryGetValue(section.Sheet, out IReadOnlyList<TsheetExceptionEntry>? newEntries))
            {
                lines.AddRange(exceptionModel.WithEntries(newEntries).RenderLines());
            }
            else
            {
                lines.AddRange(section.RenderLines());
            }
        }
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>Returns a result identical to this one but with <paramref name="extraErrors"/>
    /// appended to <see cref="Errors"/> (flipping <see cref="Ok"/> false if any are given).
    /// task005b2 uses this to attach C7 §5.4 evaluation-mismatch failures, which are only
    /// knowable from the xlsx side and have no section of their own to originate from.</summary>
    internal TsheetReadResult WithExtraErrors(IReadOnlyList<TsheetError> extraErrors)
    {
        if (extraErrors.Count == 0)
        {
            return this;
        }

        var doc = new ParsedDocument
        {
            Ok = false,
            Errors = Errors.Concat(extraErrors).ToList(),
            Sheets = Sheets,
            SkippedGridSections = SkippedGridSections,
            GridSections = Grids,
            ExceptionSections = ExceptionSections,
            ContractVersion = ContractVersion,
            Sections = _sections,
            RestoredEmptyStrings = RestoredEmptyStrings,
        };
        return new TsheetReadResult(doc);
    }

    /// <summary>C7 §10.3 (v1.7, R23): returns a result identical to this one but with <paramref
    /// name="restored"/> attached as <see cref="RestoredEmptyStrings"/> -- used by the xlsx
    /// read-back path (Tsheet.Xlsx), which is the only caller that ever has an xlsx to compare
    /// the text against in the first place (§10.3's "import には効かない").</summary>
    internal TsheetReadResult WithRestoredEmptyStrings(IReadOnlyList<RestoredEmptyStringColumn> restored)
    {
        if (restored.Count == 0)
        {
            return this;
        }

        var doc = new ParsedDocument
        {
            Ok = Ok,
            Errors = Errors,
            Sheets = Sheets,
            SkippedGridSections = SkippedGridSections,
            GridSections = Grids,
            ExceptionSections = ExceptionSections,
            ContractVersion = ContractVersion,
            Sections = _sections,
            RestoredEmptyStrings = restored,
        };
        return new TsheetReadResult(doc);
    }
}
