namespace Tsheet.Cli.Tests;

/// <summary>Runs the real <see cref="CliApp.Run"/> entry point in-process (the same code
/// <c>Program.Main</c> calls), capturing stdout/stderr as strings instead of spawning a
/// subprocess. This exercises the exact production argument-parsing/dispatch/exit-code path
/// without paying for a process launch per test.</summary>
internal static class CliRunner
{
    public static (int ExitCode, string Stdout, string Stderr) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int exitCode = CliApp.Run(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }
}

/// <summary>A scratch directory for one test, deleted on disposal. Every CLI command under test
/// reads/writes real files, so tests need real paths, not in-memory streams.</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; }

    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tsheet-cli-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    /// <summary>Writes <paramref name="content"/> as UTF-8 without a BOM (C7 §2) under this
    /// directory and returns the full path.</summary>
    public string WriteFile(string name, string content)
    {
        string full = FilePath(name);
        File.WriteAllBytes(full, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));
        return full;
    }

    public string FilePath(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // best-effort cleanup; leaving a stray temp dir behind is not worth failing a test.
        }
    }
}
