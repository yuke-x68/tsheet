namespace Tsheet.Cli.Tests;

/// <summary>Resolves the on-disk path of the Tsheet.Cli.Tests.FakeEditor apphost built alongside
/// this test assembly (task007), so `open` command tests can point <c>--editor</c> at a real,
/// separately-launchable process without any GUI or external interpreter.</summary>
internal static class FakeEditorPath
{
    public static readonly string ExecutablePath = Resolve();

    private static string Resolve()
    {
        string dllPath = typeof(FakeEditor.Program).Assembly.Location;
        string? dir = Path.GetDirectoryName(dllPath);
        if (dir is null)
        {
            throw new InvalidOperationException($"could not determine directory of fake editor assembly '{dllPath}'.");
        }

        string appHostName = "Tsheet.Cli.Tests.FakeEditor" + (OperatingSystem.IsWindows() ? ".exe" : "");
        string appHostPath = Path.Combine(dir, appHostName);
        if (!File.Exists(appHostPath))
        {
            throw new InvalidOperationException(
                $"fake editor apphost not found at '{appHostPath}' (expected it built alongside '{dllPath}').");
        }

        return appHostPath;
    }
}
