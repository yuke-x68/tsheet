using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tsheet.Core;

namespace Tsheet.Cli;

/// <summary>R0 item 6 (docs/design.md D23): the "host can wrap `open`" hook. A host (a game
/// engine's editor extension, an IDE) does not watch a terminal and cannot rely on a process
/// exit code alone to learn "did editing start / did it finish / did it succeed / where is the
/// fault" -- this is a file instead of stdout JSON precisely because R0 item 3 already
/// established that the person at the spreadsheet does not watch the terminal either, and a file
/// can be read after the process has already exited (D23: "ホストも端末を見ていない").</summary>
internal enum OpenStatusState
{
    Watching,
    Absorbed,
    Failed,
    Ended,
    EndedWithFailure,
}

/// <summary>Writes and clears <c>&lt;file&gt;.tsheet-status.json</c> for <see
/// cref="Commands.Open"/>. Every write replaces the whole document -- there is no append path --
/// and does so atomically (temp file + <see cref="File.Move(string, string, bool)"/>) so a host
/// polling this path can never observe a half-written JSON document (D23's first "越えない
/// 線"). <see cref="TsheetError"/>'s own fields (<see cref="TsheetError.Sheet"/>, <see
/// cref="TsheetError.Line"/>, <see cref="TsheetError.RowKey"/>, <see cref="TsheetError.Column"/>,
/// <see cref="TsheetError.Kind"/>, <see cref="TsheetError.Message"/>) are carried through
/// unflattened -- never collapsed into <see cref="TsheetError.ToString"/>'s single string -- so a
/// machine reader gets the same location a person reading stderr gets (R7).</summary>
internal sealed class OpenStatusWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    // ★(task021 受理時): 既定のエンコーダは非 ASCII を \uXXXX に逃がすので、日本語の
    // シート名・列名が状態ファイルの中で `\u6575` になっていた(実測)。JSON としては正しく、
    // どの parser も復元できるが、★ この道具の芯は「テキストが真実で、人が読める」ことであり、
    // ★ エラーの中身が読めない形で出るのは、場所つきのエラーを用意した意味を半分捨てる。
    // UnsafeRelaxedJsonEscaping の "Unsafe" は HTML への直埋めを指す(状態ファイルは HTML ではない)。
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _file;
    private readonly string _xlsx;

    public string Path { get; }

    public OpenStatusWriter(string file, string xlsx)
    {
        _file = file;
        _xlsx = xlsx;
        Path = file + ".tsheet-status.json";
    }

    /// <summary>D23's third "越えない線": a status file left behind by an earlier `open` run
    /// must never be read as this run's state -- deleted unconditionally at startup.</summary>
    public void DeleteStale()
    {
        try
        {
            File.Delete(Path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Write(
        OpenStatusState state,
        IReadOnlyList<TsheetError> errors,
        IReadOnlyList<string> gridSectionsNotTaken,
        DateTime? absorbedAtUtc,
        int? exitCode,
        bool xlsxKept = false,
        IReadOnlyList<string>? notKept = null)
    {
        var doc = new JsonStatusDocument(
            VersionInfo.Commit(),
            AllowedFunctionsDocument.SupportedC7Version,
            _file,
            _xlsx,
            StateName(state),
            FormatTimestamp(DateTime.UtcNow),
            absorbedAtUtc is { } a ? FormatTimestamp(a) : null,
            errors.Select(e => new JsonStatusError(e.Sheet, e.Line, e.RowKey, e.Column, e.Kind.ToString(), e.Message)).ToList(),
            gridSectionsNotTaken,
            exitCode,
            xlsxKept,
            notKept ?? Array.Empty<string>());

        string json = JsonSerializer.Serialize(doc, JsonOptions).Replace("\r\n", "\n") + "\n";

        // A2 (docs/design.md D23 line 1): write to a temp file next to the real path, then
        // File.Move over it -- a same-directory rename is the atomic replace a host reading this
        // file concurrently needs; writing straight to `Path` would let a poll land mid-write.
        string tmp = Path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(tmp, Utf8NoBom.GetBytes(json));
        File.Move(tmp, Path, overwrite: true);
    }

    private static string FormatTimestamp(DateTime utc) =>
        utc.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    private static string StateName(OpenStatusState state) => state switch
    {
        OpenStatusState.Watching => "watching",
        OpenStatusState.Absorbed => "absorbed",
        OpenStatusState.Failed => "failed",
        OpenStatusState.Ended => "ended",
        OpenStatusState.EndedWithFailure => "ended_with_failure",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    private sealed record JsonStatusError(
        [property: JsonPropertyName("sheet")] string Sheet,
        [property: JsonPropertyName("row")] int? Row,
        [property: JsonPropertyName("key")] string? Key,
        [property: JsonPropertyName("column")] string? Column,
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("message")] string Message);

    private sealed record JsonStatusDocument(
        [property: JsonPropertyName("tsheet")] string Tsheet,
        [property: JsonPropertyName("c7")] string C7,
        [property: JsonPropertyName("file")] string TsheetFile,
        [property: JsonPropertyName("xlsx")] string Xlsx,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("updated")] string Updated,
        [property: JsonPropertyName("absorbed_at")] string? AbsorbedAt,
        [property: JsonPropertyName("errors")] IReadOnlyList<JsonStatusError> Errors,
        [property: JsonPropertyName("grid_sections_not_taken")] IReadOnlyList<string> GridSectionsNotTaken,
        [property: JsonPropertyName("exit_code")] int? ExitCode,
        // task035 D1/D2: the one fact `<file>.absorb-error.txt` used to carry that no existing
        // field already covered -- that the generated xlsx was deliberately left in place because
        // its last save never made it into <file> (task020 B2/B3). Every other thing the sidecar
        // ever wrote (the failed absorb's own error text) is already fully present, unflattened,
        // in `errors` above (TsheetError carries the same fields `TsheetError.ToString()` -- what
        // the sidecar's text actually was -- is built from).
        [property: JsonPropertyName("xlsx_kept")] bool XlsxKept,
        // ★(依頼 2026-09-24): the last absorbed save's edits that could not be kept
        // (XlsxNotKeptEdits) -- every one of them, not only the ones newly said on stderr.
        [property: JsonPropertyName("not_kept")] IReadOnlyList<string> NotKept);
}
