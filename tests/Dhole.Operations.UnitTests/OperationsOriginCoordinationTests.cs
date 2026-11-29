using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsOriginCoordinationTests
{
    private static OperationsOriginProfile.Profile Profile(string modality) =>
        OperationsOriginProfile.Resolve(modality, "MARITIME", false, false);

    [TestMethod]
    public void PartialChangesPreserveOtherConfirmedReferencesAndDates()
    {
        var data = OperationsCargoMeasurements.Parse("""{"originCoordination":{"hbl":"HBL-1","booking":"B-1","cargoReadyDate":"2026-11-28"},"eta":"2026-12-01"}""");
        OperationsOriginCoordination.Apply(data, Profile("FCL"), new Dictionary<string, string?> { ["booking"] = " B-2 " });
        var result = OperationsOriginCoordination.Read(data, Profile("FCL"));
        Assert.AreEqual("HBL-1", result["hbl"]);
        Assert.AreEqual("B-2", result["booking"]);
        Assert.AreEqual("2026-11-28", result["cargoReadyDate"]);
        Assert.AreEqual("2026-12-01", data["eta"]?.ToString());
        OperationsOriginCoordination.Apply(data, Profile("FCL"), new Dictionary<string, string?> { ["hbl"] = "" });
        Assert.IsFalse(OperationsOriginCoordination.Read(data, Profile("FCL")).ContainsKey("hbl"));
    }

    [TestMethod]
    public void InvalidOrInapplicableFieldsRejectEntirePatch()
    {
        var data = new JsonObject();
        Assert.ThrowsExactly<ArgumentException>(() => OperationsOriginCoordination.Apply(data, Profile("FCL"),
            new Dictionary<string, string?> { ["booking"] = "B-1", ["warehouseEntryNumber"] = "W-1" }));
        Assert.IsFalse(data.ContainsKey(OperationsOriginCoordination.StorageKey));
        Assert.ThrowsExactly<ArgumentException>(() => OperationsOriginCoordination.Apply(data, Profile("LCL"),
            new Dictionary<string, string?> { ["cargoReadyDate"] = "2026-02-30" }));
        Assert.ThrowsExactly<ArgumentException>(() => OperationsOriginCoordination.Apply(data, Profile("LCL"),
            new Dictionary<string, string?> { ["actualDeparture"] = "2026-11-28" }));
    }

    [TestMethod]
    public void WarehouseReferenceIsLimitedToLclAndPreservedWhenOpeningChanges()
    {
        var previous = new JsonObject();
        OperationsOriginCoordination.Apply(previous, Profile("LCL"), new Dictionary<string, string?> { ["warehouseEntryNumber"] = "W-1" });
        Assert.AreEqual("W-1", OperationsOriginCoordination.Read(previous, Profile("LCL"))["warehouseEntryNumber"]);
        Assert.IsFalse(OperationsOriginCoordination.Read(previous, Profile("FCL")).ContainsKey("warehouseEntryNumber"));
        var incoming = new JsonObject();
        OperationsCargoMeasurements.PreserveOriginFields(incoming, previous);
        Assert.IsTrue(JsonNode.DeepEquals(previous[OperationsOriginCoordination.StorageKey], incoming[OperationsOriginCoordination.StorageKey]));
        Assert.ThrowsExactly<ArgumentException>(() => OperationsCargoMeasurements.RejectOriginOnCreate(incoming));
        incoming[OperationsOriginCoordination.StorageKey] = new JsonObject { ["warehouseEntryNumber"] = "other" };
        Assert.ThrowsExactly<ArgumentException>(() => OperationsCargoMeasurements.PreserveOriginFields(incoming, previous));
    }
}
