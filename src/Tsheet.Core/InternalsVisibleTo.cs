using System.Runtime.CompilerServices;

// Tsheet.Xlsx's read-back (task005b2) needs to rebuild a document's text with only its table
// sections' body rows replaced (everything else -- front matter, exception-section notes, grid
// sections -- carried through byte-for-byte from the original document, since none of that is
// recoverable from an xlsx). That requires FieldValue and the ISectionModel family, which stay
// internal here rather than becoming public API just for one sibling assembly.
[assembly: InternalsVisibleTo("Tsheet.Xlsx")]

// task035 (docs/design.md D35): the layout-file format (LayoutEntry/LayoutFile/LayoutColorGrid)
// is xlsx-agnostic on purpose, the same way DocumentParser is -- so its own round-trip/canonical-
// order/color-decomposition tests exercise it directly here, rather than only indirectly through
// a generated xlsx.
[assembly: InternalsVisibleTo("Tsheet.Core.Tests")]
