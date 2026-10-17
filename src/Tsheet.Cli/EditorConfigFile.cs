using System.Text.Json;

namespace Tsheet.Cli;

/// <summary>task024 A2 (docs/design.md D26): the one place a person can pin an editor without
/// typing --editor/TSHEET_EDITOR every time. Deliberately a single location -- <c>docs/design.md</c>
/// D26 rejected a "next to the .c7" form because a second place to look is a second thing nobody
/// can explain later ("why did it open with that?").
///
/// The path itself is not hardcoded to a fixed absolute location: on Windows it is
/// <c>%APPDATA%\tsheet\config.json</c>, and everywhere else it is
/// <c>${XDG_CONFIG_HOME:-~/.config}/tsheet/config.json</c> -- both already environment-variable
/// driven by design, which is also what lets tests point this at a throwaway directory (by
/// setting XDG_CONFIG_HOME / APPDATA for the duration of one test) instead of ever touching a
/// real person's actual config file.</summary>
internal static class EditorConfigFile
{
    public static string GetPath()
    {
        if (OperatingSystem.IsWindows())
        {
            string appData = Environment.GetEnvironmentVariable("APPDATA")
                ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "tsheet", "config.json");
        }

        string? xdgConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        string baseDir = string.IsNullOrEmpty(xdgConfigHome)
            ? Path.Combine(
                Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".config")
            : xdgConfigHome;
        return Path.Combine(baseDir, "tsheet", "config.json");
    }

    /// <summary>Reads and parses <paramref name="path"/>. Three outcomes, all handled distinctly
    /// (task024 A4): the file does not exist at all (nothing to say -- silently move on to the
    /// next stage of resolution, same as "TSHEET_EDITOR is unset"); it exists but names no editor
    /// (valid JSON, e.g. <c>{}</c> -- also silent, since nothing was declared, let alone broken);
    /// or it exists and could not be used (unreadable, not valid JSON, or its "editor" value is
    /// not a string) -- named and reported via <see cref="EditorConfigReadResult.BrokenReason"/>,
    /// never silently ignored (docs/design.md D26 item 3's "黙って無視しない"), and this must not
    /// throw or stop `open` either way (D26's "止めもしない") -- the caller falls through to
    /// auto-detection regardless.</summary>
    public static EditorConfigReadResult TryRead(string path)
    {
        if (!File.Exists(path))
        {
            return new EditorConfigReadResult(null, null);
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new EditorConfigReadResult(null, $"could not be read ({ex.Message})");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            return new EditorConfigReadResult(null, $"is not valid JSON ({ex.Message})");
        }

        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("editor", out JsonElement editorElement))
            {
                // Valid JSON, no "editor" key at all: nothing was declared, so this is not
                // "broken" -- just an unconfigured file (or one reserved for future keys).
                return new EditorConfigReadResult(null, null);
            }

            if (editorElement.ValueKind != JsonValueKind.String)
            {
                return new EditorConfigReadResult(null, "\"editor\" must be a JSON string");
            }

            string? editor = editorElement.GetString();
            return string.IsNullOrEmpty(editor)
                ? new EditorConfigReadResult(null, null)
                : new EditorConfigReadResult(editor, null);
        }
    }
}

/// <summary><paramref name="Editor"/> is the resolved editor command when the config file named
/// one usably; <paramref name="BrokenReason"/> is non-null only when the file existed but could
/// not be used at all (task024 A4) -- the two are never both non-null.</summary>
internal sealed record EditorConfigReadResult(string? Editor, string? BrokenReason);
