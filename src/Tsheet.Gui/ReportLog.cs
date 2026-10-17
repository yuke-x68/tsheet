using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Tsheet.Gui;

/// <summary>★(依頼 2026-09-24「利用者が気づいて、エラー内容を私に報告するための経路が
/// 欲しい」): one plain-text file per double-click session, in a fixed per-user folder, holding
/// everything the dialogs said (in full -- a dialog is truncated, this is not) plus what is needed
/// to make sense of it later: tsheet's version, the OS, the command. The dialog names the file, so
/// "send me that file" is the whole reporting instruction. Created only when there is something to
/// write; a session where nothing went wrong leaves nothing behind.</summary>
public sealed class ReportLog
{
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string[] _args;
    private readonly DateTimeOffset _started;

    public ReportLog(string directory, string[] args, DateTimeOffset? started = null)
    {
        _directory = directory;
        _args = args;
        _started = started ?? DateTimeOffset.Now;
    }

    /// <summary>The file, once something has been written to it; null before that.</summary>
    public string? Path { get; private set; }

    /// <summary>Where reports go unless told otherwise: the per-user place each OS keeps
    /// application logs -- <c>%LOCALAPPDATA%\tsheet\reports</c> on Windows,
    /// <c>~/Library/Logs/tsheet</c> on macOS (Console.app lists it), and
    /// <c>$XDG_STATE_HOME/tsheet/reports</c> elsewhere.</summary>
    public static string DefaultDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "tsheet", "reports");
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
        {
            return System.IO.Path.Combine(home, "Library", "Logs", "tsheet");
        }
        string? state = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        return System.IO.Path.Combine(string.IsNullOrEmpty(state) ? System.IO.Path.Combine(home, ".local", "state") : state, "tsheet", "reports");
    }

    /// <summary>Appends one entry, creating the file with its header first if this is the first.
    /// Returns the file's path, or null if it could not be written (a report is a help, never a
    /// reason for the run itself to fail).</summary>
    public string? Append(string heading, string body)
    {
        lock (_gate)
        {
            try
            {
                if (Path is null)
                {
                    Directory.CreateDirectory(_directory);
                    string path = System.IO.Path.Combine(_directory, $"{_started.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{Label(_args)}.txt");
                    for (int n = 2; File.Exists(path); n++)
                    {
                        path = System.IO.Path.Combine(_directory, $"{_started.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{Label(_args)}-{n}.txt");
                    }
                    File.WriteAllText(path, Header(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    Path = path;
                }

                var entry = new StringBuilder();
                entry.Append('\n').Append("== ").Append(DateTimeOffset.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append("  ").Append(heading).Append('\n');
                entry.Append(body.TrimEnd('\n')).Append('\n');
                File.AppendAllText(Path, entry.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                return Path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    private string Header()
    {
        var version = new StringWriter();
        Tsheet.Cli.CliApp.Run(["--version"], version, TextWriter.Null);
        var sb = new StringBuilder();
        sb.Append("tsheet report -- send this whole file as it is.\n\n");
        foreach (string line in version.ToString().TrimEnd('\n').Split('\n'))
        {
            sb.Append(line).Append('\n');
        }
        sb.Append("os: ").Append(RuntimeInformation.OSDescription).Append(" (").Append(RuntimeInformation.OSArchitecture).Append(")\n");
        sb.Append("command: tsheetw ").Append(string.Join(' ', _args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))).Append('\n');
        sb.Append("started: ").Append(_started.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)).Append('\n');
        return sb.ToString();
    }

    /// <summary>The .c7 the session was about (so a folder of reports can be told apart at a
    /// glance), or "tsheet" when there is none.</summary>
    private static string Label(string[] args)
    {
        string? file = args.LastOrDefault(a => a.EndsWith(".c7", StringComparison.OrdinalIgnoreCase));
        string name = file is null ? "tsheet" : System.IO.Path.GetFileNameWithoutExtension(file);
        char[] invalid = System.IO.Path.GetInvalidFileNameChars();
        string safe = new(name.Select(c => invalid.Contains(c) || c is '/' or '\\' or ':' ? '_' : c).ToArray());
        return safe.Length == 0 ? "tsheet" : safe;
    }
}
