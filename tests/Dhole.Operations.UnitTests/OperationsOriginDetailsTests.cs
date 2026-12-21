using System.Text.Json;
using Dhole.Operations.Domain.Services;
namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsOriginDetailsTests
{
    private static Dictionary<string, JsonElement> Patch(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [TestMethod]
    public void FclBookingAndCutoffsUseSharedFieldsWithExplicitOffsets()
    {
        var opening = OperationsCargoMeasurements.Parse("{}");
        var fcl = OperationsOriginProfile.Resolve("FCL", "SEA", false, false);
        var lcl = OperationsOriginProfile.Resolve("LCL", "SEA", false, false);
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, fcl,
            Patch("""{"bookingRequestedDate":"2026-12-08","cutoffSiAt":"2026-12-10T14:00:00+08:00","siSentAt":"2026-12-10T12:00:00+08:00"}"""), out _));
        Assert.AreEqual("2026-12-10T14:00:00+08:00", opening["cutoffSiAt"]!.ToString());
        Assert.IsNotNull(OperationsOriginDetails.ProjectDetails(opening)["bookingRequestedDate"]);
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"cutoffSiAt":"2026-12-10T14:00"}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, lcl, Patch("""{"bookingRequestedDate":"2026-12-08"}"""), out _));
        Assert.AreEqual("2026-12-10T14:00:00+08:00", opening["cutoffSiAt"]!.ToString());
    }

    [TestMethod]
    public void PersistsOperationalFactsInSharedCaseWithoutDuplicatingFields()
    {
        var opening = OperationsCargoMeasurements.Parse("""{"packageCount":10,"cargoDescription":"quoted"}""");
        var profile = OperationsOriginProfile.Resolve("FCL", "SEA", false, false);
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile,
            Patch("""{"packageCount":12,"imo":false,"volumeValue":20.5,"volumeUnit":"CBM","departureVessel":"Vessel"}"""), out _));
        Assert.AreEqual("12", opening["packageCount"]!.ToString());
        Assert.IsNull(opening["originDetails"]);
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, Patch("""{"departureVessel":null}"""), out _));
        Assert.IsNull(opening["departureVessel"]);
        Assert.IsNotNull(opening["packageCount"]);
    }

    [TestMethod]
    public void RejectsCrossModalityAndInvalidValuesAtomically()
    {
        var opening = OperationsCargoMeasurements.Parse("{}");
        var fcl = OperationsOriginProfile.Resolve("FCL", "SEA", false, false);
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"cargoReadyDate":"2026-12-01","warehouseEntryNumber":"X"}"""), out _));
        Assert.IsNull(opening["originDetails"]);
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"cargoReadyDate":"2026-02-30"}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"imo":"false"}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"volumeValue":1}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"gcf":"X"}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"shippers":["fake"]}"""), out _));
    }

    [TestMethod]
    public void EquipmentAndUnitedStatesApplicability()
    {
        var opening = OperationsCargoMeasurements.Parse("""{"equipment":[{"equipmentType":"40HC","quantity":2}]}""");
        var fcl = OperationsOriginProfile.Resolve("FCL", "SEA", true, false);
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"equipment":[{"containerNumber":"ABCD1234567","sealNumber":"S1","equipmentLoadedDate":"2026-12-01"},{"containerNumber":"ABCD1234568"}],"tracking":"T1"}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"equipment":[{"containerNumber":"A"},{"containerNumber":"a"}]}"""), out _));
        var lcl = OperationsOriginProfile.Resolve("LCL", "SEA", false, false);
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, lcl, Patch("""{"equipment":[]}"""), out _));
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, lcl, Patch("""{"warehouseEntryNumber":"W1","cargoValue":100,"cargoValueCurrency":"USD","overweight":false}"""), out _));
    }
    [TestMethod]
    public void PartiesRequireCrmIdentitiesAndUniqueShippers()
    {
        var opening = OperationsCargoMeasurements.Parse("{}");
        var profile = OperationsOriginProfile.Resolve("FCL", "SEA", false, false);
        var id = Guid.NewGuid();
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, Patch(JsonSerializer.Serialize(new { shippers = new[] { id }, consignee = id })), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, profile, Patch(JsonSerializer.Serialize(new { shippers = new[] { id, id } })), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, profile, Patch("""{"notify":"Free text"}"""), out _));
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, Patch("""{"shippers":[],"consignee":null}"""), out _));
        Assert.IsNull(opening["shippers"]);
    }
    [TestMethod]
    public void WarehouseAndConsolidationFieldsRespectProfile()
    {
        var opening = OperationsCargoMeasurements.Parse("{}");
        var lcl = OperationsOriginProfile.Resolve("LCL", "SEA", false, false);
        var fcl = OperationsOriginProfile.Resolve("FCL", "SEA", false, false);
        var id = Guid.NewGuid();
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, lcl, Patch(JsonSerializer.Serialize(new { whs = id, consolidationType = "EXTERNAL", externalConsolidationReference = "EXT-1" })), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, lcl, Patch("""{"consolidationType":"UNKNOWN"}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch(JsonSerializer.Serialize(new { whs = id })), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, lcl, Patch(JsonSerializer.Serialize(new { carrier = id })), out _));
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, OperationsOriginProfile.Resolve("LCL", "SEA", true, false), Patch(JsonSerializer.Serialize(new { carrier = id })), out _));
    }
    [TestMethod]
    public void LclWarehouseAndConsolidationFactsPersistOnlyInSharedCase()
    {
        var opening = OperationsCargoMeasurements.Parse("""{"consolidationNumber":42,"packageCount":8}""");
        var lcl = OperationsOriginProfile.Resolve("LCL", "SEA", false, false);
        var fcl = OperationsOriginProfile.Resolve("FCL", "SEA", false, false);
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, lcl,
            Patch("""{"warehouseReceiptReference":"WR-01","warehouseReceivedPackageCount":7,"warehouseReceptionNotes":"Falta un bulto","consolidationCutoffDate":"2026-12-10","actualConsolidationDate":"2026-12-11","spaceConfirmed":true,"cargoLengthCm":120,"cargoWidthCm":80,"cargoHeightCm":100,"imoClass":"3","unNumber":"1203"}"""), out _));
        Assert.AreEqual("42", opening["consolidationNumber"]!.ToString());
        Assert.AreEqual("8", opening["packageCount"]!.ToString());
        Assert.AreEqual("7", OperationsOriginDetails.ProjectDetails(opening)["warehouseReceivedPackageCount"]!.ToString());
        Assert.IsNull(opening["originDetails"]);
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, lcl, Patch("""{"warehouseReceivedPackageCount":2.5}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, lcl, Patch("""{"cargoLengthCm":0}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, lcl, Patch("""{"unNumber":"abc"}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"spaceConfirmed":true}"""), out _));
    }

    [TestMethod]
    public void EquipmentCountIsInheritedAndAllowsPendingIdentifiers()
    {
        var opening = OperationsCargoMeasurements.Parse("""{"equipment":[{"equipmentType":"40HC","quantity":2},{"equipmentType":"20GP","quantity":1}]}""");
        var fcl = OperationsOriginProfile.Resolve("FCL", "SEA", false, false);
        Assert.AreEqual(3, OperationsOriginDetails.ExpectedEquipmentCount(opening));
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"equipment":[{"containerNumber":"A"},{"containerNumber":""},{"containerNumber":""}]}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"equipment":[{"containerNumber":"A"}]}"""), out _));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, fcl, Patch("""{"equipment":null}"""), out _));
        Assert.IsNull(OperationsOriginDetails.ExpectedEquipmentCount(OperationsCargoMeasurements.Parse("{}")));
    }
    [TestMethod]
    public void LegacyOriginValuesBecomeSharedWithoutLosingOpeningEquipment()
    {
        var opening = OperationsCargoMeasurements.Parse("""{"packageCount":4,"isImo":false,"equipment":[{"equipmentType":"40HC","quantity":1}],"originDetails":{"packageCount":7,"imo":true,"volumeValue":35,"volumeUnit":"CFT","equipment":[{"containerNumber":"A","sealNumber":"B"}],"hblNumber":"H1"}}""");
        var shared = OperationsOriginDetails.ReadShared(opening);
        Assert.AreEqual("7", shared["packageCount"]!.ToString());
        Assert.IsTrue(shared["isImo"]!.GetValue<bool>());
        Assert.AreEqual(35m * 0.028316846592m, shared["volumeCbm"]!.GetValue<decimal>());
        Assert.AreEqual("A", shared["equipmentUnits"]![0]!["containerNumber"]!.ToString());
        Assert.AreEqual(1, OperationsOriginDetails.ExpectedEquipmentCount(shared));
        Assert.IsNull(shared["originDetails"]);
        Assert.AreEqual("H1", OperationsOriginDetails.ProjectDetails(shared)["hblNumber"]!.ToString());
        Assert.IsNotNull(opening["originDetails"]);
    }
    [TestMethod]
    public void RoadDriverVehicleAndCustomsAreCanonicalOriginFields()
    {
        foreach (var mode in new[] { "FTL", "LTL" })
        {
            var opening = OperationsCargoMeasurements.Parse("{}");
            var profile = OperationsOriginProfile.Resolve(mode, "ROAD", false, false);
            Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile,
                Patch("""{"driver":"Conductor de prueba","tractorPlate":"ABC123","entryCustoms":"Puesto A","actualLoadingDate":"2026-12-10"}"""), out _));
            Assert.AreEqual("ABC123", opening["tractorPlate"]!.ToString());
            Assert.AreEqual("Puesto A", OperationsOriginDetails.ProjectDetails(opening)["entryCustoms"]!.ToString());
            Assert.IsNull(opening["originDetails"]);
        }
        var maritime = OperationsOriginProfile.Resolve("FCL", "SEA", false, false);
        Assert.IsFalse(OperationsOriginDetails.TryApply(OperationsCargoMeasurements.Parse("{}"), maritime,
            Patch("""{"driver":"No aplica"}"""), out _));
    }

    [TestMethod]
    public void FullEquipmentMeasurementsAreNormalizedAndLegacyClientsRetainThem()
    {
        foreach (var (mode, transport) in new[] { ("FCL","SEA"), ("FTL","ROAD") })
        {
            var opening = OperationsCargoMeasurements.Parse("""{"equipment":[{"equipmentType":"40HC","quantity":2}]}""");
            var profile = OperationsOriginProfile.Resolve(mode, transport, false, false);
            Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile,
                Patch("""{"equipment":[{"containerNumber":"A","weightValue":"1000","weightUnit":"KG","volumeValue":"10","volumeUnit":"CBM"},{"containerNumber":"B","weightValue":"1000","weightUnit":"LB","volumeValue":"100","volumeUnit":"CFT"}]}"""), out _));
            Assert.AreEqual(1453.592370m, opening["actualWeightKg"]!.GetValue<decimal>());
            Assert.AreEqual(12.831685m, opening["volumeCbm"]!.GetValue<decimal>());
            Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile,
                Patch("""{"equipment":[{"containerNumber":"A","sealNumber":"S1"},{"containerNumber":"B","sealNumber":"S2"}]}"""), out _));
            Assert.AreEqual(1453.592370m, opening["actualWeightKg"]!.GetValue<decimal>());
            Assert.IsFalse(OperationsOriginDetails.TryApply(opening, profile,
                Patch("""{"equipment":[{"containerNumber":"A","weightValue":"20","weightUnit":"TON"},{"containerNumber":"B"}]}"""), out _));
            Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile,
                Patch("""{"equipment":[{"containerNumber":"A","weightValue":"","weightUnit":"KG"},{"containerNumber":"B"}]}"""), out _));
            Assert.IsNull(opening["actualWeightKg"]);
            Assert.AreEqual(12.831685m, opening["volumeCbm"]!.GetValue<decimal>());
        }
    }

    [TestMethod]
    public void ExwCollectionRequiresAddressConditionAndValidCoordinatePair()
    {
        static bool Valid(string json) => Dhole.Operations.Api.Endpoints.OperationsCaseWorkspaceEndpoints.TryExwPickupLocations(
            JsonDocument.Parse(json).RootElement, out _);
        Assert.IsTrue(Valid("""[{"address":"Fabrica A","cargoCondition":"FiscalCargo","latitude":9.9,"longitude":-84.1}]"""));
        Assert.IsTrue(Valid("""[{"address":"Fabrica A","cargoCondition":"NationalizedCargo"}]"""));
        Assert.IsFalse(Valid("[]"));
        Assert.IsFalse(Valid("""[{"address":"Fabrica A"}]"""));
        Assert.IsFalse(Valid("""[{"address":"Fabrica A","cargoCondition":"FiscalCargo","latitude":9.9}]"""));
        Assert.IsFalse(Valid("""[{"address":"Fabrica A","cargoCondition":"FiscalCargo","latitude":91,"longitude":-84}]"""));
    }
    [TestMethod]
    public void FclStoresActualPackagesAndDescriptionPerContainer()
    {
        var opening = OperationsCargoMeasurements.Parse("""{"equipment":[{"equipmentType":"40NOR","quantity":2}],"packageCount":155,"cargoDescription":"Legacy"}""");
        var profile = OperationsOriginProfile.Resolve("FCL", "SEA", false, false);
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, Patch("""{"equipment":[{"containerNumber":"A","packageCount":"66","cargoDescription":"PARTS A"},{"containerNumber":"B","packageCount":"89","cargoDescription":"PARTS B"}]}"""), out _));
        Assert.AreEqual("155", opening["packageCount"]!.ToString());
        Assert.AreEqual("66", opening["equipmentUnits"]![0]!["packageCount"]!.ToString());
        Assert.AreEqual("PARTS B", opening["equipmentUnits"]![1]!["cargoDescription"]!.ToString());
        Assert.AreEqual("PARTS A · PARTS B", opening["cargoDescription"]!.ToString());
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, profile, Patch("""{"equipment":[{"containerNumber":"A","packageCount":"1.5"},{"containerNumber":"B"}]}"""), out _));
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, Patch("""{"equipment":[{"containerNumber":"A","sealNumber":"S1"},{"containerNumber":"B","sealNumber":"S2"}]}"""), out _));
        Assert.AreEqual("89", opening["equipmentUnits"]![1]!["packageCount"]!.ToString());
    }
    [TestMethod]
    public void FclPackageTypeIsStoredPerContainerAndPreservedForLegacyEdits()
    {
        var opening = OperationsCargoMeasurements.Parse("""{"equipment":[{"equipmentType":"40NOR","quantity":2}],"packageType":"Bultos"}""");
        var profile = OperationsOriginProfile.Resolve("FCL", "SEA", false, false);
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, Patch("""{"equipment":[{"containerNumber":"A","packageCount":"66","packageType":"Cajas"},{"containerNumber":"B","packageCount":"89","packageType":"Pallets"}]}"""), out _));
        Assert.AreEqual("Cajas", opening["equipmentUnits"]![0]!["packageType"]!.ToString());
        Assert.AreEqual("Pallets", opening["equipmentUnits"]![1]!["packageType"]!.ToString());
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, Patch("""{"equipment":[{"containerNumber":"A","sealNumber":"S1"},{"containerNumber":"B","sealNumber":"S2"}]}"""), out _));
        Assert.AreEqual("Pallets", opening["equipmentUnits"]![1]!["packageType"]!.ToString());
        Assert.AreEqual("155", opening["packageCount"]!.ToString());
    }

    [TestMethod]
    [DataRow("LCL", "MARITIME")]
    [DataRow("LTL", "ROAD")]
    [DataRow("FTL", "ROAD")]
    public void ManualCutoffsUseExplicitOffsets(string mode, string transport)
    {
        var opening = OperationsCargoMeasurements.Parse("{}");
        var profile = OperationsOriginProfile.Resolve(mode, transport, false, false);
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile,
            Patch("""{"cargoCutoffAt":"2026-12-20T15:30-06:00","cutoffSiAt":"2026-12-20T12:30-06:00"}"""), out _));
        Assert.IsTrue(OperationsOriginDetails.HasCargoCutoff(opening));
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, profile, Patch("""{"cargoCutoffAt":"2026-12-20"}"""), out _));
    }
    [TestMethod]
    public void ProgressivePartyPatchPreservesIncompleteHistoricalMeasurementsAndEquipment()
    {
        const string first = "11111111-1111-4111-8111-111111111111";
        const string second = "22222222-2222-4222-8222-222222222222";
        var opening = OperationsCargoMeasurements.Parse("""{"incoterm":"EXW","volumeValue":12,"cargoValue":100,"actualWeightValue":99,"equipmentUnits":[{"weightValue":"5","weightUnit":"KG"}]}""");
        var profile = OperationsOriginProfile.Resolve("FCL", "SEA", false, false);
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, Patch($$"""{"shippers":["{{first}}","{{second}}"]}"""), out _));
        Assert.AreEqual("12", opening["volumeValue"]!.ToString());
        Assert.IsNull(opening["volumeUnit"]);
        Assert.AreEqual("99", opening["actualWeightValue"]!.ToString());
        Assert.AreEqual(2, opening["shippers"]!.AsArray().Count);
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, Patch($$"""{"shippers":["{{second}}"]}"""), out _));
        Assert.AreEqual(second, opening["shippers"]![0]!.ToString());
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, Patch("""{"shippers":[]}"""), out _));
        Assert.IsNull(opening["shippers"]);
        Assert.IsFalse(OperationsOriginDetails.TryApply(opening, profile, Patch("""{"volumeValue":13}"""), out var invalid));
        Assert.AreEqual("volumeUnit", invalid);
        Assert.AreEqual("12", opening["volumeValue"]!.ToString());
    }
}
