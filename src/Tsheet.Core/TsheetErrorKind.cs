namespace Tsheet.Core;

/// <summary>Error categories from C7 §8.3.</summary>
public enum TsheetErrorKind
{
    /// <summary>A cell's text does not parse as its declared column type (C7 §3, §3.1).</summary>
    Type,

    /// <summary>A formula fails the allow-list check, or a formula-column cell is not empty (C7 §4, §5.3).</summary>
    Formula,

    /// <summary>A row key is duplicated, or an exception entry cannot resolve its target (C7 §6, §7.1).</summary>
    Key,

    /// <summary>An escape sequence is malformed or used where C7 §4.1 does not allow it.</summary>
    Escape,

    /// <summary>A structural violation of the format itself: header/columns mismatch, unknown
    /// front-matter key, unsupported <c>c7</c> version, malformed section, etc. (C7 §2, §9).</summary>
    Contract,

    /// <summary>A formula evaluation failed or disagreed with the value C7 §5.4 expects. Not
    /// produced by this library yet (no xlsx evaluation path); reserved for that future work.</summary>
    Evaluation,
}
