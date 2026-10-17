namespace Tsheet.Core;

/// <summary>One section's own rendered text (both <c>---</c> delimiters, front matter, and body),
/// exactly as it appears within <see cref="TsheetReadResult.Write"/>'s output. See
/// <see cref="TsheetReadResult.Sections"/>.</summary>
public sealed record TsheetSection(string Sheet, string Text);
