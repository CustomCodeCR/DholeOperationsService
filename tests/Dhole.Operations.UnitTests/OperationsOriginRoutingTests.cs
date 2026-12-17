using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsOriginRoutingTests
{
    [TestMethod]
    [DataRow("Miami, Estados Unidos", "US")]
    [DataRow("Shanghai, China", "CN")]
    [DataRow("Hamburgo, Alemania", "DE")]
    [DataRow("Miami", null)]
    public void UsesExplicitOriginCountryNotCityGuess(string label, string? expected)
    {
        Assert.AreEqual(expected, OperationsOriginRouting.Country(null, label));
    }
    [TestMethod]
    public void AllCrossBorderCentralAmericanRoadOriginsMatchCoverageMatrix()
    {
        string[] countries = ["BZ", "GT", "SV", "HN", "NI", "CR", "PA"];
        foreach (var mode in new[] { "FTL", "LTL" })
        foreach (var from in countries)
        foreach (var to in countries.Where(to => to != from))
        {
            Assert.IsTrue(OperationsOriginRouting.IsCentralAmericanRoad(mode, from, to));
            Assert.AreEqual(from == "PA" ? OperationsOriginRouting.PanamaOriginTeam :
                OperationsOriginRouting.CentralAmericaTeam, OperationsOriginRouting.TeamName2027(mode, from, to),
                $"{mode}: {from} -> {to}");
        }
    }
}
