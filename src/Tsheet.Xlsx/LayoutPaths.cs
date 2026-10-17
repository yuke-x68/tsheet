namespace Tsheet.Xlsx;

/// <summary>docs/layout-format.md A1: the one place every command that touches a <c>.c7layout</c>
/// sibling (<c>xlsx</c>, <c>open</c>, <c>absorb</c>, <c>import</c>) computes its path from, so the
/// rule ("<c>X.c7</c> -&gt; <c>X.c7layout</c>"; anything else gets <c>.c7layout</c> appended whole)
/// is defined exactly once.</summary>
public static class LayoutPaths
{
    public static string SiblingPath(string c7Path) =>
        c7Path.EndsWith(".c7", StringComparison.Ordinal) ? c7Path + "layout" : c7Path + ".c7layout";
}
