namespace Tsheet.Core.FrontMatter;

/// <summary>One column's raw front-matter spec (C7 §2, §4): a type spec string (parsed
/// separately by <see cref="ColumnType.Parse"/>) and an optional formula in structured-reference
/// form (C7 §5.1).</summary>
internal sealed record ColumnSpec(string Name, string TypeSpec, string? Formula);

/// <summary>
/// A section's front matter (C7 §2), parsed just enough to drive reading/writing: known keys are
/// interpreted structurally; <c>named_ranges</c> and <c>validations</c> are captured as opaque
/// raw text (this task does not need their internal schema, and C7 does not define one) and
/// echoed back verbatim on write, guaranteeing they round-trip regardless of what they contain.
/// </summary>
internal sealed record SectionFrontMatter(
    string C7Version,
    string Sheet,
    string Mode,
    bool ModeExplicit,
    IReadOnlyList<string>? Key,
    IReadOnlyList<ColumnSpec>? Columns,
    string? NamedRangesRaw,
    string? ValidationsRaw);
