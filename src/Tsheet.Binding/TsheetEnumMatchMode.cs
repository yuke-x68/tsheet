namespace Tsheet.Binding;

/// <summary>Controls how a C7 cell value is matched to a C# <see langword="enum"/> member.</summary>
public enum TsheetEnumMatchMode
{
    /// <summary>Match <c>int</c> columns by defined integer value, and <c>enum</c>/<c>str</c>
    /// columns by defined member name (case-sensitive).</summary>
    Auto = 0,

    /// <summary>Match by defined C# enum member name (case-sensitive).</summary>
    ByName = 1,

    /// <summary>Match by defined integer value only (rejecting undefined numeric values).</summary>
    ByInt = 2,
}
