#if NET
// This whole file is net10.0-only (task015 A5): it is a build-time tool operation (regenerating
// docs/c7-allowed-functions.json), not something a consumer reads at run time, so System.Text.Json
// here does not need a netstandard2.1 polyfill. FormulaFunctionAllowList itself -- the allow-list
// contents this file serializes -- stays available on both TargetFrameworks; only the JSON
// writer is net10.0-only.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tsheet.Core;

/// <summary>
/// Generates the machine-readable allow-list file C7 section 5.3 requires
/// (<c>docs/c7-allowed-functions.json</c>): the same set <see cref="Formula.FormulaFunctionAllowList"/>
/// checks against, plus the excluded groups, so a consumer can see by inspection alone that no
/// volatile/random/current-time/dynamic-array/external-reference candidate slipped in. This type
/// does not define the allow list -- it only serializes the one <c>Tsheet.Formula</c> already
/// owns, per this task's instruction not to re-derive it.
/// </summary>
public static class AllowedFunctionsDocument
{
    public const string SupportedC7Version = "1.7";

    private sealed record ExcludedGroups(
        [property: JsonPropertyName("volatile")] IReadOnlyList<string> Volatile,
        [property: JsonPropertyName("dynamic_array")] IReadOnlyList<string> DynamicArray,
        [property: JsonPropertyName("explicit")] IReadOnlyList<string> Explicit);

    private sealed record Restriction(
        [property: JsonPropertyName("arg_count")] IReadOnlyList<int> ArgCount,
        [property: JsonPropertyName("note")] string Note);

    private sealed record Document(
        [property: JsonPropertyName("c7")] string C7,
        [property: JsonPropertyName("allowed")] IReadOnlyList<string> Allowed,
        [property: JsonPropertyName("excluded")] ExcludedGroups Excluded,
        [property: JsonPropertyName("restrictions")] IReadOnlyDictionary<string, Restriction> Restrictions);

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Renders the canonical JSON text (UTF-8-safe, LF line endings, trailing newline).</summary>
    public static string Generate()
    {
        var doc = new Document(
            SupportedC7Version,
            Sorted(Formula.FormulaFunctionAllowList.Allowed),
            new ExcludedGroups(
                Sorted(Formula.FormulaFunctionAllowList.ExcludedVolatile),
                Sorted(Formula.FormulaFunctionAllowList.ExcludedDynamicArray),
                Sorted(Formula.FormulaFunctionAllowList.ExcludedExplicit)),
            Formula.FormulaFunctionAllowList.Restrictions
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => new Restriction(kv.Value.ArgCounts.ToList(), kv.Value.Note)));

        string json = JsonSerializer.Serialize(doc, Options);
        return json.Replace("\r\n", "\n") + "\n";
    }

    /// <summary>Generates and writes the file to <paramref name="path"/> (typically
    /// <c>docs/c7-allowed-functions.json</c>).</summary>
    public static void WriteTo(string path)
    {
        File.WriteAllText(path, Generate(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static IReadOnlyList<string> Sorted(IReadOnlySet<string> values) =>
        values.OrderBy(v => v, StringComparer.Ordinal).ToList();
}
#endif
