using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsOriginProfileTests
{
    private static string[] Codes(OperationsOriginProfile.Profile profile) => profile.Fields.Select(f => f.Code).ToArray();

    [TestMethod]
    [DataRow("AIR")]
    [DataRow("Aéreo")]
    public void LegacyAirLclAcceptsAnOptionalCatalogAirport(string transport)
    {
        var profile = OperationsOriginProfile.Resolve("LCL", transport, true, false, unitedStatesRoad: false);
        Assert.AreEqual("AIR", profile.Code);
        CollectionAssert.DoesNotContain(Codes(profile), "departureVessel");
        CollectionAssert.DoesNotContain(Codes(profile), "proNumber");
        var opening = new System.Text.Json.Nodes.JsonObject();
        var airportId = Guid.NewGuid();
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["airConnectionAirport"] = System.Text.Json.JsonSerializer.SerializeToElement(airportId)
        }, out _));
        Assert.AreEqual(airportId.ToString(), opening["airConnectionAirport"]?.ToString());
        Assert.IsTrue(OperationsOriginDetails.TryApply(opening, profile, new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["airConnectionAirport"] = System.Text.Json.JsonSerializer.SerializeToElement<object?>(null)
        }, out _));
        Assert.IsNull(opening["airConnectionAirport"]);
    }

    [TestMethod]
    public void FclUsesEquipmentAndOnlyShowsGcfForCaldera()
    {
        var profile = OperationsOriginProfile.Resolve("FCL", "MARITIME", false, false);
        CollectionAssert.AreEquivalent(new[] {
            "cargoReadyDate", "etd", "eta", "estimatedTransitDays", "actualDeparture", "shippingOrder",
            "hbl", "booking", "mbl", "departureVessel", "departureVoyage", "imo", "packageCount",
            "volume", "weight", "cargoDescription", "shippers", "consignee", "notify",
            "bookingConfirmedDate", "estimatedLoadingDate", "equipmentLoadedDate", "containerNumber",
            "sealNumber", "overweight", "clientPoReference", "invoiceReference",
            "bookingRequestedDate", "cutoffSiAt", "siSentAt", "cutoffVgmAt", "vgmSentAt", "cutoffCyAt", "terminalDeliveredAt"
        }, Codes(profile));
        CollectionAssert.Contains(Codes(OperationsOriginProfile.Resolve("FCL", "MARITIME", false, true)), "gcf");
    }

    [TestMethod]
    public void LclUsesWarehouseConsolidationAndStackableNotEquipment()
    {
        var profile = OperationsOriginProfile.Resolve("LCL", null, false, false);
        CollectionAssert.AreEquivalent(new[] {
            "cargoReadyDate", "etd", "eta", "estimatedTransitDays", "actualDeparture", "shippingOrder",
            "hbl", "booking", "mbl", "departureVessel", "departureVoyage", "imo", "packageCount",
            "volume", "weight", "cargoDescription", "shippers", "consignee", "notify", "stackable",
            "warehouseEntryNumber", "warehouseEntryDate", "estimatedWarehouseEntryDate", "cargoValue",
            "consolidationType", "consolidationId", "whs", "gcf", "bookingConfirmedDate",
            "warehouseReceiptReference", "warehouseReceivedPackageCount", "warehouseReceptionNotes",
            "consolidationCutoffDate", "cargoCutoffAt", "cutoffSiAt", "actualConsolidationDate", "spaceConfirmed",
            "cargoLengthCm", "cargoWidthCm", "cargoHeightCm", "imoClass", "unNumber"
        }, Codes(profile));
    }

    [TestMethod]
    [DataRow("FCL")]
    [DataRow("LCL")]
    public void UnitedStatesExtendsBaseProfileWithoutDuplicatingFields(string modality)
    {
        var normal = Codes(OperationsOriginProfile.Resolve(modality, "MARITIME", false, false));
        var us = Codes(OperationsOriginProfile.Resolve(modality, "MARITIME", true, false));
        CollectionAssert.AreEquivalent(normal.Concat(new[] { "tracking", "carrier", "localPickupCarrier", "proNumber", "roadWaybillNumber", "pickupReference", "plannedPickupDate", "actualPickupDate", "estimatedLocalDeliveryDate", "actualLocalDeliveryDate", "localDeliveryReceiptReference", "pickupTrackingUpdatedDate" }).ToArray(), us);
        Assert.AreEqual(us.Length, us.Distinct().Count());
    }

    [TestMethod]
    [DataRow("FTL", "ROAD")]
    [DataRow("LTL", "ROAD")]
    [DataRow("AIR", "AIR")]
    public void UnitedStatesReusesModeWithoutDuplicateFields(string modality, string transport)
    {
        var codes = Codes(OperationsOriginProfile.Resolve(modality, transport, true, false));
        foreach (var field in new[] { "tracking", "proNumber", "pickupReference", "actualLocalDeliveryDate" })
            CollectionAssert.Contains(codes, field);
        CollectionAssert.DoesNotContain(codes, "carrier");
        Assert.AreEqual(codes.Length, codes.Distinct().Count());
        CollectionAssert.DoesNotContain(Codes(OperationsOriginProfile.Resolve(modality, transport, false, false)), "proNumber");
    }

    [TestMethod]
    public void LtlUsesSharedRoadAndWarehouseFieldsWithoutFtlEquipment()
    {
        var profile = OperationsOriginProfile.Resolve("LTL", "ROAD", false, false);
        Assert.AreEqual("LTL", profile.Code);
        var codes = Codes(profile);
        foreach (var field in new[] { "roadCarrier", "roadReservationReference", "warehouseEntryDate", "consolidationId", "stackable", "tracking", "roadWaybillNumber" })
            CollectionAssert.Contains(codes, field);
        foreach (var field in new[] { "containerNumber", "departureVessel", "hbl" })
            CollectionAssert.DoesNotContain(codes, field);
        Assert.AreEqual(codes.Length, codes.Distinct().Count());
        Assert.AreEqual("UNRESOLVED", OperationsOriginProfile.Resolve("LTL", "MARITIME", false, false).Code);
    }

    [TestMethod]
    public void AirIsActiveAndDoesNotInheritMaritimeFields()
    {
        var disabled = OperationsOriginProfile.Resolve("AIR", "AIR", true, false);
        Assert.IsFalse(disabled.IsProvisional);
        Assert.IsNotEmpty(disabled.Fields);
        var preview = OperationsOriginProfile.Resolve("AIR", "AIR", true, false, true);
        var codes = Codes(preview);
        foreach (var field in new[] { "hawb", "mawb", "flight", "dangerousGoods", "volumetricWeight", "stackable", "tracking", "airConnectionAirport", "airlineId", "airCargoCutoffAt" })
            CollectionAssert.Contains(codes, field);
        foreach (var field in new[] { "hbl", "mbl", "departureVessel", "containerNumber", "imo", "carrier", "cutoffCyAt", "cutoffVgmAt", "sealNumber" })
            CollectionAssert.DoesNotContain(codes, field);
        Assert.AreEqual("UNRESOLVED", OperationsOriginProfile.Resolve("MULTIMODAL", "MARITIME", false, true).Code);
        Assert.AreEqual("UNRESOLVED", OperationsOriginProfile.Resolve("FCL", "AIR", false, true).Code);
    }

    [TestMethod]
    public void CalderaRequiresKnownCatalogIdentityNotDisplayName()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "PORT-42" };
        var textOnly = OperationsCargoMeasurements.Parse("""{"pol":"Caldera, Costa Rica"}""");
        Assert.IsFalse(OperationsOriginProfile.IsCaldera(textOnly, ids));
        var catalog = OperationsCargoMeasurements.Parse("""{"poeCatalogId":"port-42"}""");
        Assert.IsTrue(OperationsOriginProfile.IsCaldera(catalog, ids));
        Assert.IsFalse(OperationsOriginProfile.IsCaldera(catalog, new HashSet<string>()));
    }
}
