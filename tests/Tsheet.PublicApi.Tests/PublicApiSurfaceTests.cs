using System.Reflection;

namespace Tsheet.PublicApi.Tests;

/// <summary>task015 B1/B2 -- the one-way line this task must not cross: everything a consumer can
/// see on the netstandard2.1 build of Tsheet.Core/Tsheet.Formula must also exist, with the same
/// shape, on the net10.0 build. A net10.0-only member (DateOnly-typed GetDate, the JSON writer)
/// is fine and expected; the reverse -- something only netstandard2.1 has -- is not, since that
/// would mean "the same name returns a different thing" is possible depending on which build a
/// consumer linked (the one line task015 calls out as the actual danger).</summary>
public sealed class PublicApiSurfaceTests
{
    /// <summary>Net10.0-only members, measured directly from a run of this test with the
    /// assertion temporarily replaced by a dump of <c>net10Only</c> (task015's instruction not to
    /// let this test pass by construction -- this list was read off real reflection output, not
    /// predicted from source). Growing this list without a corresponding task015-style reason is
    /// exactly what <see cref="PublicApi_Net10OnlyMembers_AreExactlyTheDeclaredList"/> exists to
    /// catch.</summary>
    private static readonly string[] ExpectedNet10OnlyMembers =
    {
        "  System.DateOnly Tsheet.Core.TsheetRow.GetDate(System.String)",
        "  System.String Tsheet.Core.AllowedFunctionsDocument.Generate()",
        "  System.String Tsheet.Core.AllowedFunctionsDocument.SupportedC7Version",
        "  System.Void Tsheet.Core.AllowedFunctionsDocument.WriteTo(System.String)",
        "type Tsheet.Core.AllowedFunctionsDocument",
    };

    [Fact]
    public void PublicApi_NetStandardSurface_IsSubsetOfNet10()
    {
        (Assembly net10Core, Assembly net10Formula, Assembly net10Binding, Assembly nsCore, Assembly nsFormula, Assembly nsBinding) = LoadAll();

        var net10 = new HashSet<string>(ApiSurface.Render(net10Formula, net10Core, net10Binding), StringComparer.Ordinal);
        var netStandard = new HashSet<string>(ApiSurface.Render(nsFormula, nsCore, nsBinding), StringComparer.Ordinal);

        List<string> onlyOnNetStandard = netStandard.Except(net10).OrderBy(s => s, StringComparer.Ordinal).ToList();

        Assert.True(onlyOnNetStandard.Count == 0,
            "netstandard2.1 exposes API net10.0 does not -- the one thing task015 forbids "
            + "(the same name would mean a different thing depending on which build a consumer "
            + "linked):\n" + string.Join("\n", onlyOnNetStandard));
    }

    [Fact]
    public void PublicApi_Net10OnlyMembers_AreExactlyTheDeclaredList()
    {
        (Assembly net10Core, Assembly net10Formula, Assembly net10Binding, Assembly nsCore, Assembly nsFormula, Assembly nsBinding) = LoadAll();

        var net10 = new HashSet<string>(ApiSurface.Render(net10Formula, net10Core, net10Binding), StringComparer.Ordinal);
        var netStandard = new HashSet<string>(ApiSurface.Render(nsFormula, nsCore, nsBinding), StringComparer.Ordinal);

        List<string> net10Only = net10.Except(netStandard).OrderBy(s => s, StringComparer.Ordinal).ToList();

        Assert.Equal(ExpectedNet10OnlyMembers.OrderBy(s => s, StringComparer.Ordinal), net10Only);
    }

    [Fact]
    public void PublicApi_TsheetBinding_MatchesExactlyBetweenNetStandardAndNet10()
    {
        (_, _, Assembly net10Binding, _, _, Assembly nsBinding) = LoadAll();

        IReadOnlyList<string> net10 = ApiSurface.Render(net10Binding);
        IReadOnlyList<string> netStandard = ApiSurface.Render(nsBinding);

        Assert.NotEmpty(net10);
        Assert.Equal(net10, netStandard);
    }

    private static (Assembly Net10Core, Assembly Net10Formula, Assembly Net10Binding, Assembly NsCore, Assembly NsFormula, Assembly NsBinding) LoadAll()
    {
        (Assembly net10Formula, Assembly net10Core, Assembly net10Binding) = ApiSurface.Net10Assemblies();
        (Assembly nsFormula, Assembly nsCore, Assembly nsBinding) = ApiSurface.LoadNetStandardAssemblies();
        return (net10Core, net10Formula, net10Binding, nsCore, nsFormula, nsBinding);
    }
}
