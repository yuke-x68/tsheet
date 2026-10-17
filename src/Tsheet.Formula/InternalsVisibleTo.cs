using System.Runtime.CompilerServices;

// Tsheet.Xlsx's xlsx-generation path (C7 §5.3/D11) needs XLookupCalls to re-add the `_xlfn.`
// prefix when it restores an XLOOKUP cell's original (untranslated) formula text into the saved
// package's raw XML (C3/C5) -- see XlsxGenerator. Tsheet.Formula.Tests exercises the scanner
// directly rather than only indirectly through the public Check/Translate surface.
[assembly: InternalsVisibleTo("Tsheet.Xlsx")]
[assembly: InternalsVisibleTo("Tsheet.Formula.Tests")]

// Tsheet.Core (task015 A2) needs ReadOnlySetCompat.From to build its own IReadOnlySet<T>
// instances (DocumentParser's per-section known-columns map) against the same polyfill
// interface this assembly declares for netstandard2.1, instead of duplicating the interface
// declaration in Tsheet.Core too (which would make `IReadOnlySet<T>` an ambiguous reference
// there -- two same-named types in scope from two different assemblies).
[assembly: InternalsVisibleTo("Tsheet.Core")]
