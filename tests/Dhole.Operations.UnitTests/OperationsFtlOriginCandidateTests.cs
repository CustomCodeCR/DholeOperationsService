using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OperationsFtlOriginCandidateTests
{
    [TestMethod]
    public void FtlProfileIsRoadOnlyAndDoesNotExposeMaritimeBooking()
    {
        var profile = OperationsOriginProfile.Resolve("FTL", "ROAD", false, false);
        Assert.AreEqual("FTL", profile.Code);
        Assert.IsTrue(profile.Fields.Any(f => f.Code == "roadReservationReference"));
        Assert.IsFalse(profile.Fields.Any(f => f.Code == "hbl" || f.Code == "booking"));
        Assert.AreEqual("UNRESOLVED", OperationsOriginProfile.Resolve("FTL", "MARITIME", false, false).Code);
    }

    [TestMethod]
    public void SharedFtlFieldsPersistAndWrongEquipmentCountIsRejected()
    {
        var opening = JsonNode.Parse("""{"equipment":[{"quantity":1}]}""")!.AsObject();
        var profile = OperationsOriginProfile.Resolve("FTL", "ROAD", false, false);
        var patch = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"roadReservationReference":"R-123","roadCapacityConfirmed":true,"equipment":[{"containerNumber":"F-1","vehiclePlate":"ABC123","weightValue":"200","weightUnit":"KG"}]}""")!;
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, patch, out _));
        Assert.AreEqual("R-123", opening["roadReservationReference"]!.ToString());
        Assert.AreEqual("ABC123", opening["equipmentUnits"]![0]!["vehiclePlate"]!.ToString());
        var invalid = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"equipment":[]}""")!;
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, profile, invalid, out _));
        Assert.AreEqual("ABC123", opening["equipmentUnits"]![0]!["vehiclePlate"]!.ToString());
    }
}
