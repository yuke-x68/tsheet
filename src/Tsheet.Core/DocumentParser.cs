namespace Tsheet.Core;

/// <summary>Everything <see cref="TsheetReadResult"/> needs, both the friendly typed view and
/// the section models required to reproduce the original bytes.</summary>
internal sealed class ParsedDocument
{
    public required bool Ok { get; init; }
    public required IReadOnlyList<TsheetError> Errors { get; init; }
    public required IReadOnlyList<TsheetSheet> Sheets { get; init; }
    public required IReadOnlyList<string> SkippedGridSections { get; init; }
    public required IReadOnlyList<TsheetGridSection> GridSections { get; init; }
    public required IReadOnlyList<TsheetExceptionSection> ExceptionSections { get; init; }
    public required string? ContractVersion { get; init; }
    public required IReadOnlyList<ISectionModel> Sections { get; init; }

    /// <summary>C7 §10.3 (v1.7): only ever set via <see cref="TsheetReadResult.WithRestoredEmptyStrings"/>,
    /// which the xlsx read-back path (Tsheet.Xlsx) calls after comparing an xlsx against the
    /// original text -- a plain text parse never has an xlsx to compare against, so this is
    /// always empty here.</summary>
    public IReadOnlyList<RestoredEmptyStringColumn> RestoredEmptyStrings { get; init; } = Array.Empty<RestoredEmptyStringColumn>();
}

/// <summary>
/// Drives the whole read: splits the file into sections on lone <c>---</c> lines (C7 section 2),
/// dispatches each section by its <c>mode</c>, and (for <c>mode: exceptions</c>) resolves target
/// tables in a second pass so exception sections can appear before or after the table they
/// override. Version-checking (C7 section 9) happens per section, since <c>c7</c> is a
/// front-matter key belonging to the section, not a file-wide header.
/// </summary>
internal static class DocumentParser
{
    private static readonly HashSet<string> SupportedVersions = new(StringComparer.Ordinal) { "1.0", "1.1", "1.2", "1.3", "1.4", "1.5", "1.6", "1.7" };

    /// <summary>C7 §3.3: a sheet name must not contain tab, newline, or backslash (the front
    /// matter is a one-line-per-key format, and a sheet name doubles as this reader's table
    /// identifier for formula-scope checks, so it must not collide with the escape introducer).</summary>
    private static readonly char[] ForbiddenSheetNameChars = { '\t', '\n', '\\' };

    public static ParsedDocument Parse(string text)
    {
        var errors = new List<TsheetError>();

        if (text.IndexOf('\r') >= 0)
        {
            errors.Add(new TsheetError("(file)", null, null, null, TsheetErrorKind.Contract,
                "File contains a raw CR byte; C7 requires LF-only line endings (C7 section 2). To store a literal carriage return within a field, use \\r."));
            return Failed(errors);
        }

        string[] rawLines = text.Length == 0 ? Array.Empty<string>() : text.Split('\n');
        var lines = new List<string>(rawLines);
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        if (lines.Count == 0)
        {
            errors.Add(new TsheetError("(file)", null, null, null, TsheetErrorKind.Contract, "File is empty; expected at least one section (C7 section 2)."));
            return Failed(errors);
        }

        var ranges = new List<(int OpenIdx, int CloseIdx, int BodyEndExclusive)>();
        int i = 0;
        while (i < lines.Count)
        {
            if (lines[i] != "---")
            {
                errors.Add(new TsheetError("(file)", i + 1, null, null, TsheetErrorKind.Contract, "Expected a lone '---' line to start a section here."));
                return Failed(errors);
            }
            int openIdx = i;
            int closeIdx = -1;
            for (int j = openIdx + 1; j < lines.Count; j++)
            {
                if (lines[j] == "---") { closeIdx = j; break; }
            }
            if (closeIdx < 0)
            {
                errors.Add(new TsheetError("(file)", openIdx + 1, null, null, TsheetErrorKind.Contract, "Front matter opened here never closes with a second '---'."));
                return Failed(errors);
            }
            int nextOpen = -1;
            for (int k = closeIdx + 1; k < lines.Count; k++)
            {
                if (lines[k] == "---") { nextOpen = k; break; }
            }
            int bodyEndExclusive = nextOpen < 0 ? lines.Count : nextOpen;
            ranges.Add((openIdx, closeIdx, bodyEndExclusive));
            i = bodyEndExclusive;
        }

        var slots = new ISectionModel?[ranges.Count];
        var sheets = new List<TsheetSheet>();
        var skippedGrid = new List<string>();
        var gridSections = new List<TsheetGridSection>();
        var tableInfo = new Dictionary<string, (IReadOnlyList<string> Key, IReadOnlyList<TsheetColumn> Columns, IReadOnlySet<string> RowKeyTokens)>(StringComparer.Ordinal);
        var pendingExceptions = new List<(int Idx, string Sheet, FrontMatter.SectionFrontMatter Fm, List<string> BodyLines, int BodyStartLine, List<string> RawLines)>();
        string? contractVersion = null;

        for (int idx = 0; idx < ranges.Count; idx++)
        {
            (int openIdx, int closeIdx, int bodyEndExclusive) = ranges[idx];
            var frontMatterLines = lines.GetRange(openIdx + 1, closeIdx - openIdx - 1);
            var bodyLines = lines.GetRange(closeIdx + 1, bodyEndExclusive - closeIdx - 1);
            var sectionRawLines = lines.GetRange(openIdx, bodyEndExclusive - openIdx);

            FrontMatter.SectionFrontMatter fm;
            try
            {
                fm = FrontMatter.FrontMatterParser.Parse(frontMatterLines);
            }
            catch (FormatException ex)
            {
                errors.Add(new TsheetError("(unknown)", openIdx + 2, null, null, TsheetErrorKind.Contract, ex.Message));
                slots[idx] = new RawSectionModel("(unknown)", sectionRawLines);
                continue;
            }

            string sheet = fm.Sheet;
            contractVersion ??= fm.C7Version;

            if (sheet.IndexOfAny(ForbiddenSheetNameChars) >= 0)
            {
                errors.Add(new TsheetError(sheet, openIdx + 2, null, null, TsheetErrorKind.Contract,
                    "Sheet name must not contain tab, newline, or backslash (C7 §3.3)."));
                slots[idx] = new RawSectionModel(sheet, sectionRawLines);
                continue;
            }

            if (!SupportedVersions.Contains(fm.C7Version))
            {
                errors.Add(new TsheetError(sheet, openIdx + 2, null, null, TsheetErrorKind.Contract,
                    $"Unsupported c7 version '{fm.C7Version}'; this reader only supports {string.Join(", ", SupportedVersions.OrderBy(v => v, StringComparer.Ordinal))} (C7 section 9)."));
                slots[idx] = new RawSectionModel(sheet, sectionRawLines);
                continue;
            }

            switch (fm.Mode)
            {
                case "table":
                {
                    TableSectionParseResult result = TableSectionParser.Parse(sheet, fm, bodyLines, closeIdx + 2);
                    errors.AddRange(result.Errors);
                    tableInfo[sheet] = (fm.Key ?? Array.Empty<string>(), result.Columns, result.AllRowKeyTokens);
                    sheets.Add(new TsheetSheet(sheet, fm.Key ?? Array.Empty<string>(), result.Columns, result.ValidRows));
                    slots[idx] = new TableSectionModel(sheet, fm, result.Columns, result.AllDecodedRows);
                    break;
                }
                case "grid":
                    skippedGrid.Add(sheet);
                    gridSections.Add(new TsheetGridSection(sheet, GridSectionParser.Parse(bodyLines)));
                    slots[idx] = new RawSectionModel(sheet, sectionRawLines);
                    break;
                case "exceptions":
                    pendingExceptions.Add((idx, sheet, fm, bodyLines, closeIdx + 2, sectionRawLines));
                    break;
                default:
                    errors.Add(new TsheetError(sheet, openIdx + 2, null, null, TsheetErrorKind.Contract,
                        $"Unknown mode '{fm.Mode}' (expected table, grid, or exceptions)."));
                    slots[idx] = new RawSectionModel(sheet, sectionRawLines);
                    break;
            }
        }

        // C7 §5.1 (v1.3, D12): a structured reference may name a *different* table section, so
        // whether one is in scope can only be decided once every table section in the file is
        // known -- not while each section is still being parsed on its own (TableSectionParser
        // and ExceptionSectionParser both defer to this map instead of judging scope themselves).
        var knownSections = tableInfo.ToDictionary(
            kv => kv.Key,
            kv => Formula.ReadOnlySetCompat.From(new HashSet<string>(kv.Value.Columns.Select(c => c.Name), StringComparer.Ordinal)),
            StringComparer.Ordinal);

        foreach ((string tableSheet, var info) in tableInfo)
        {
            foreach (TsheetColumn col in info.Columns)
            {
                if (!col.IsFormula)
                {
                    continue;
                }

                Formula.FormulaScopeCheckResult scopeCheck = Formula.FormulaScopeValidator.CheckV1Scope(col.Formula!, tableSheet, knownSections);
                if (!scopeCheck.IsInScope)
                {
                    errors.Add(new TsheetError(tableSheet, null, null, col.Name, TsheetErrorKind.Formula, scopeCheck.Reason!));
                }
            }
        }

        var exceptionSections = new List<TsheetExceptionSection>();
        var exceptionTargetsSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pending in pendingExceptions)
        {
            if (!tableInfo.TryGetValue(pending.Sheet, out var target))
            {
                errors.Add(new TsheetError(pending.Sheet, null, null, null, TsheetErrorKind.Key,
                    $"Exception section targets unknown sheet '{pending.Sheet}' (no table section with that name)."));
                slots[pending.Idx] = new RawSectionModel(pending.Sheet, pending.RawLines);
                continue;
            }

            if (!exceptionTargetsSeen.Add(pending.Sheet))
            {
                errors.Add(new TsheetError(pending.Sheet, null, null, null, TsheetErrorKind.Formula,
                    $"Sheet '{pending.Sheet}' already has an exception section; a second one would override an exception section, which C7 section 7.1 disallows."));
                slots[pending.Idx] = new RawSectionModel(pending.Sheet, pending.RawLines);
                continue;
            }

            // C7 §7.1 (v1.5, D20): an exception entry's key must resolve to a row that actually
            // exists in the target table -- built with the same RowKeying.Token shape this reader
            // uses everywhere else a row is addressed by key, so the entry's own token (built by
            // RowKeying.TokenFromValues) is directly comparable against it (one token-shape, not
            // two that could drift apart).
            // ★ task019 C2: this is target.RowKeyTokens (every row whose key decoded, valid row
            // or not), not target.Rows (ValidRows only) -- using ValidRows here meant a row that
            // was "there but invalid" for some unrelated reason (e.g. a type error in a different
            // column) silently looked, to this check, identical to a row that was never in the
            // file at all: its own defect got reported, and then this check piled a second,
            // false "does not match any row" on top of it.
            IReadOnlySet<string> targetRowKeyTokens = target.RowKeyTokens;

            ExceptionSectionParseResult result = ExceptionSectionParser.Parse(pending.Sheet, target.Key, target.Columns, targetRowKeyTokens, pending.BodyLines, pending.BodyStartLine, knownSections);
            errors.AddRange(result.Errors);
            exceptionSections.Add(new TsheetExceptionSection(pending.Sheet, result.Entries));
            slots[pending.Idx] = new ExceptionSectionModel(pending.Sheet, pending.Fm, target.Key, result.Entries);
        }

        var sections = new List<ISectionModel>(slots.Length);
        foreach (ISectionModel? s in slots)
        {
            sections.Add(s ?? throw new InvalidOperationException("Every section must be assigned a model."));
        }

        return new ParsedDocument
        {
            Ok = errors.Count == 0,
            Errors = errors,
            Sheets = sheets,
            SkippedGridSections = skippedGrid,
            GridSections = gridSections,
            ExceptionSections = exceptionSections,
            ContractVersion = contractVersion,
            Sections = sections,
        };
    }

    private static ParsedDocument Failed(List<TsheetError> errors) => new()
    {
        Ok = false,
        Errors = errors,
        Sheets = Array.Empty<TsheetSheet>(),
        SkippedGridSections = Array.Empty<string>(),
        GridSections = Array.Empty<TsheetGridSection>(),
        ExceptionSections = Array.Empty<TsheetExceptionSection>(),
        ContractVersion = null,
        Sections = Array.Empty<ISectionModel>(),
    };
}
