namespace Tsheet.Binding;

/// <summary>Controls how a missing cell (<c>\N</c>) is handled during row binding.</summary>
public enum TsheetMissingPolicy
{
    /// <summary>Report a binding error when the cell is missing.</summary>
    Error = 0,

    /// <summary>Assign the target C# type's default value when the cell is missing.</summary>
    UseDefault = 1,
}
