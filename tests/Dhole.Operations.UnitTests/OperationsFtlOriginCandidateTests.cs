using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Services;
using Xunit;

namespace Dhole.Operations.UnitTests;
public class OperationsFtlOriginCandidateTests
{
    [Fact]
    public void FtlProfileIsRoadOnlyAndDoesNotExposeMaritimeBooking()
    {
        var profile = OperationsOriginProfile.Resolve("FTL", "ROAD", false, false);
        Assert.Equal("FTL", profile.Code);
        Assert.Contains(profile.Fields, f => f.Code == "roadReservationReference");
        Assert.DoesNotContain(profile.Fields, f => f.Code == "hbl" || f.Code == "booking");
        Assert.Equal("UNRESOLVED", OperationsOriginProfile.Resolve("FTL", "MARITIME", false, false).Code);
    }

    [Fact]
    public void SharedFtlFieldsPersistAndWrongEquipmentCountIsRejected()
    {
        var opening = JsonNode.Parse("""{"equipment":[{"quantity":1}]}""")!.AsObject();
        var profile = OperationsOriginProfile.Resolve("FTL", "ROAD", false, false);
        var patch = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"roadReservationReference":"R-123","roadCapacityConfirmed":true,"equipment":[{"containerNumber":"F-1","vehiclePlate":"ABC123","weightValue":"200","weightUnit":"KG"}]}""")!;
        Assert.True(OperationsOriginDetails.TryApply(opening, profile, patch, out _));
        Assert.Equal("R-123", opening["roadReservationReference"]!.ToString());
        Assert.Equal("ABC123", opening["equipmentUnits"]![0]!["vehiclePlate"]!.ToString());
        var invalid = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"equipment":[]}""")!;
        Assert.False(OperationsOriginDetails.TryApply(opening, profile, invalid, out _));
        Assert.Equal("ABC123", opening["equipmentUnits"]![0]!["vehiclePlate"]!.ToString());
    }
}
