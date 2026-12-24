using System.Reflection;

namespace Tsheet.Cli;

/// <summary>Backs <c>tsheet --version</c> (task015 R13/C1). Not counted among the 11 commands
/// (task015 C3) -- handled in <see cref="CliApp.Run"/> the same way as <c>--help</c>.</summary>
internal static class VersionInfo
{
    /// <summary>The build's commit, read from <see cref="AssemblyInformationalVersionAttribute"/>.
    /// <c>tools/build-dist.sh</c> passes <c>-p:SourceRevisionId=&lt;hash&gt;</c>, which the .NET
    /// SDK appends to the informational version as <c>{Version}+{SourceRevisionId}</c> (measured
    /// 2026-09-21: a plain build with no SourceRevisionId produces "1.0.0" with no '+'; passing
    /// <c>-p:SourceRevisionId=deadbeef1234</c> produces "1.0.0+deadbeef1234" -- no csproj wiring
    /// needed beyond the build-time property). Returns "unknown" when the commit was not embedded
    /// -- a build run without git, or without the property -- rather than guessing or leaving the
    /// field blank (task015 C2: do not print something false).</summary>
    public static string Commit() => CommitFrom(typeof(VersionInfo).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>The parsing half of <see cref="Commit"/>, pulled out so tests can exercise both
    /// branches (a real "{version}+{revision}" string, and a bare version with no '+') directly,
    /// deterministically, and without depending on how the test run itself was built (internal;
    /// see InternalsVisibleTo.cs).</summary>
    internal static string CommitFrom(string? informationalVersion)
    {
        int plus = informationalVersion?.IndexOf('+') ?? -1;
        return plus >= 0 && plus + 1 < informationalVersion!.Length ? informationalVersion[(plus + 1)..] : "unknown";
    }

    /// <summary>The release version (the part of the informational version before '+'):
    /// a release build gets it from its tag through <c>tools/build-dist.sh</c>; any other build
    /// says <c>0.1.0-dev</c> (src/Directory.Build.props), never something that looks like a release.</summary>
    public static string Version() => VersionFrom(typeof(VersionInfo).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    internal static string VersionFrom(string? informationalVersion)
    {
        string head = informationalVersion?.Split('+')[0] ?? "";
        return head.Length > 0 ? head : "unknown";
    }

    public static string Text() =>
        $"""
        tsheet
          version: {Version()}
          c7: {Core.AllowedFunctionsDocument.SupportedC7Version}
          commit: {Commit()}

        """;
}
