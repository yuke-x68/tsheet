using System.Text.Json;

namespace Tsheet.Cli;

/// <summary>Which stage of the task024 A1 priority chain actually decided the editor -- carried
/// through so <see cref="Commands.Open"/> can print it (A5: "どの段で決まったかも出す").</summary>
internal enum EditorSource
{
    Flag,
    EnvironmentVariable,
    ConfigFile,
    AutoDetected,
    OsDefault,
}

/// <summary><see cref="Command"/> is the launchable command line (null only for
/// <see cref="EditorSource.OsDefault"/> on Windows, where there is no program name at all -- the
/// shell's own file association is invoked directly via <c>UseShellExecute</c> instead).
/// <see cref="ConfigWarning"/> (task024 A4) and <see cref="ConfigPinLine"/> (A6) are printed by
/// the caller when present; both are independent of which <see cref="Source"/> ultimately won --
/// a broken config file is still worth reporting even though, say, --editor overrode everything
/// downstream of it.</summary>
internal sealed record EditorResolution(
    EditorSource Source,
    string SourceLabel,
    string? Command,
    string Description,
    string? ConfigWarning,
    string? ConfigPinLine);

/// <summary>task024 A1 (docs/design.md D26): implements the fixed priority chain --
/// <c>--editor</c> &gt; <c>$TSHEET_EDITOR</c> &gt; the config file (<see cref="EditorConfigFile"/>)
/// &gt; auto-detection (<see cref="EditorAutoDetector"/>) &gt; the OS's own <c>.xlsx</c> file
/// association. Each stage is tried only when every earlier one declined to name an editor at
/// all -- a stage naming one, even implicitly via a config file, always wins outright over every
/// later stage (docs/design.md D26: "自動検出を OS 既定より先に置く").</summary>
internal static class EditorResolver
{
    public static EditorResolution Resolve(string? flagEditor)
    {
        if (flagEditor is not null)
        {
            return new EditorResolution(EditorSource.Flag, "flag --editor", flagEditor, flagEditor, null, null);
        }

        string? envEditor = Environment.GetEnvironmentVariable("TSHEET_EDITOR");
        if (envEditor is not null)
        {
            return new EditorResolution(
                EditorSource.EnvironmentVariable, "environment variable TSHEET_EDITOR", envEditor, envEditor, null, null);
        }

        string configPath = EditorConfigFile.GetPath();
        EditorConfigReadResult configResult = EditorConfigFile.TryRead(configPath);
        if (configResult.Editor is { } configEditor)
        {
            return new EditorResolution(
                EditorSource.ConfigFile, $"config file '{configPath}'", configEditor, configEditor, null, null);
        }

        // A4: named and reported, but never fatal -- resolution keeps going regardless.
        string? configWarning = configResult.BrokenReason is { } reason
            ? $"tsheet open: config file '{configPath}' {reason}; falling through to auto-detection."
            : null;

        string? detected = EditorAutoDetector.Detect();
        if (detected is not null)
        {
            // A6: printed alongside the "auto-detected" announcement so a person can pin this
            // choice down instead of relying on auto-detection picking the same thing every time.
            string pinLine =
                $"tsheet open: to make this the fixed choice, add {{\"editor\": {JsonSerializer.Serialize(detected)}}} to '{configPath}'.";
            return new EditorResolution(EditorSource.AutoDetected, "auto-detected", detected, detected, configWarning, pinLine);
        }

        (string? osDefaultCommand, string osDefaultDescription) = OsDefault(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS());
        return new EditorResolution(
            EditorSource.OsDefault, "OS default for .xlsx", osDefaultCommand, osDefaultDescription, configWarning, null);
    }

    /// <summary>The OS's own `.xlsx` file association. ★(Mac 用のビルド 2026-09-24): macOS には
    /// `xdg-open` が無い —— 同じ役の launcher は `open`(こちらもすぐ戻る launcher なので、xdg-open と同じ
    /// ロックファイルの見張りに乗る)。</summary>
    internal static (string? Command, string Description) OsDefault(bool isWindows, bool isMac) =>
        isWindows ? (null, "(system default application)")
        : isMac ? ("open", "open")
        : ("xdg-open", "xdg-open");
}
