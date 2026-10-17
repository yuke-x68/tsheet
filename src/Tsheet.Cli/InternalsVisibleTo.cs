using System.Runtime.CompilerServices;

// Tsheet.Cli.Tests needs VersionInfo.CommitFrom directly (task015 C2) to test the "no commit
// embedded" fallback deterministically, without depending on how the test run itself happened to
// be built.
[assembly: InternalsVisibleTo("Tsheet.Cli.Tests")]
