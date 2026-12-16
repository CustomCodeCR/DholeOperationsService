using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsManualOpeningBasicsV5Tests
{
    private const string Lcl = """
        {"openingValidationVersion":5,"transportType":"MARITIME","shipmentType":"LCL",
         "operationDirection":"IMPORT","pol":"Shanghai","poe":"Moín",
         "polTerminalType":"CY","poeTerminalType":"CY","incoterm":"EXW",
         "estimatedWeightValue":"100","estimatedWeightUnit":"KG","volumeValue":"2","volumeUnit":"CBM",
         "packageCount":"4","warehouseAddress":"Shanghai warehouse","whsName":"Shanghai warehouse",
         "services":["service-id"],"serviceSelections":[{"id":"service-id"}],"equipment":[]}
        """;
    private const string Fcl = """
        {"openingValidationVersion":5,"transportType":"MARITIME","shipmentType":"FCL",
         "operationDirection":"IMPORT","pol":"Shanghai","poe":"Moín",
         "polTerminalType":"CY","poeTerminalType":"CY","incoterm":"FCA",
         "estimatedWeightValue":"100","estimatedWeightUnit":"KG","volumeValue":"2","volumeUnit":"CBM",
         "packageCount":"4","carrierReference":"Carrier",
         "services":["service-id"],"serviceSelections":[{"id":"service-id"}],
         "equipment":[{"equipmentType":"40HC","quantity":1}]}
        """;

    [TestMethod]
    public void ConsolidatedOpeningRequiresWarehouseButNotOriginPlanning()
    {
        CollectionAssert.AreEqual(Array.Empty<string>(), OperationsOpeningDraftPolicy.MissingFields("LCL", Lcl, true));
        CollectionAssert.Contains(OperationsOpeningDraftPolicy.MissingFields("LCL", Lcl.Replace("\"whsName\":\"Shanghai warehouse\"", "\"whsName\":\"\""), true), "whsName");
        CollectionAssert.Contains(OperationsOpeningDraftPolicy.MissingFields("LCL", Lcl.Replace("\"packageCount\":\"4\"", "\"packageCount\":\"1.5\""), true), "packageCount");
    }

    [TestMethod]
    public void FullContainerRequiresCarrierNotWarehouseAndAllowsMissingMeasurements()
    {
        CollectionAssert.AreEqual(Array.Empty<string>(), OperationsOpeningDraftPolicy.MissingFields("FCL", Fcl, true));
        CollectionAssert.DoesNotContain(OperationsOpeningDraftPolicy.MissingFields("FCL", Fcl.Replace("\"carrierReference\":\"Carrier\"", "\"carrierReference\":\"\""), true), "carrierReference");
        CollectionAssert.DoesNotContain(OperationsOpeningDraftPolicy.MissingFields("FCL", Fcl.Replace("\"volumeValue\":\"2\"", "\"volumeValue\":\"\""), true), "volume");
    }

    [TestMethod]
    public void BlankMeasurementsAndGeneralAccountDoNotBlockManualOpening()
    {
        var json = Fcl.Replace("\"estimatedWeightValue\":\"100\"", "\"estimatedWeightValue\":\"\"")
            .Replace("\"volumeValue\":\"2\"", "\"volumeValue\":\"\"")
            .Replace("\"packageCount\":\"4\"", "\"packageCount\":\"\"")
            .Replace("\"incoterm\":\"FCA\"", "\"incoterm\":\"FOB\"");
        CollectionAssert.AreEqual(Array.Empty<string>(), OperationsOpeningDraftPolicy.MissingFields("FCL", json, true));
        var fields = OperationsOpeningDraftPolicy.EvaluateFields("FCL", json, true);
        foreach (var key in new[] { "estimatedWeight", "volume", "packageCount" })
            Assert.AreEqual("PENDIENTE_PERMITIDO", fields.Single(x => x.FieldCode == key).CompletionStatus);
        Assert.AreEqual("NO_APLICA", fields.Single(x => x.FieldCode == "crmDivisionId").CompletionStatus);
    }

    [TestMethod]
    public void ContainerConditionsValidateEachUnitAndKeepUnknownDeferred()
    {
        var json = Fcl.Replace("\"quantity\":1", """
            "quantity":2,"unitConditions":[{"unitNumber":1,"isImo":true,"imoClass":"3","unNumber":"1203","overweight":false},{"unitNumber":2,"isImo":false,"overweight":null}]
            """).Replace("\"incoterm\":\"FCA\"", "\"incoterm\":\"FOB\",\"isImo\":true");
        CollectionAssert.AreEqual(Array.Empty<string>(), OperationsOpeningDraftPolicy.MissingFields("FCL", json, true));
        Assert.AreEqual("PENDIENTE_PERMITIDO", OperationsOpeningDraftPolicy.EvaluateFields("FCL", json, true).Single(x => x.FieldCode == "overweight").CompletionStatus);
        CollectionAssert.Contains(OperationsOpeningDraftPolicy.MissingFields("FCL", json.Replace("\"unitNumber\":2", "\"unitNumber\":1"), true), "equipmentConditions");
        CollectionAssert.DoesNotContain(OperationsOpeningDraftPolicy.MissingFields("FCL", json.Replace("\"unNumber\":\"1203\"", "\"unNumber\":\"\""), true), "unNumber");
        CollectionAssert.Contains(OperationsOpeningDraftPolicy.MissingFields("FCL", json.Replace("\"incoterm\":\"FOB\",\"isImo\":true", "\"incoterm\":\"FOB\",\"isImo\":false"), true), "equipmentConditions");
    }

    [TestMethod]
    public void V6FcaFullContainerRequiresWarehouseWithoutChangingV5()
    {
        var v6 = Fcl.Replace("\"openingValidationVersion\":5", "\"openingValidationVersion\":6");
        CollectionAssert.Contains(OperationsOpeningDraftPolicy.MissingFields("FCL", v6, true), "whsName");
        var complete = v6.Replace("\"carrierReference\":\"Carrier\"", "\"carrierReference\":\"Carrier\",\"warehouseAddress\":\"Origin warehouse\",\"whsName\":\"Origin warehouse\"");
        CollectionAssert.AreEqual(Array.Empty<string>(), OperationsOpeningDraftPolicy.MissingFields("FCL", complete, true));
        var cpt = v6.Replace("\"incoterm\":\"FCA\"", "\"incoterm\":\"CPT\"");
        CollectionAssert.AreEqual(Array.Empty<string>(), OperationsOpeningDraftPolicy.MissingFields("FCL", cpt, true));
    }

    [DataRow("LCL", "EXW", true)]
    [DataRow("LTL", "CPT", true)]
    [DataRow("FCL", "FCA", true)]
    [DataRow("FTL", "FCA", true)]
    [DataRow("FCL", "FOB", false)]
    [DataRow("FTL", "CPT", false)]
    [DataRow("AIR", "FCA", false)]
    [TestMethod]
    public void V6WarehouseMatrix(string shipment, string term, bool required)
        => Assert.AreEqual(required, OperationsOpeningDraftPolicy.RequiresManualWarehouse(shipment, term, 6));

    [TestMethod]
    public void V7RequiresWarehouseAndAgentCatalogIdsWhileV6RemainsCompatible()
    {
        var v7 = Lcl.Replace("\"openingValidationVersion\":5", "\"openingValidationVersion\":7");
        CollectionAssert.Contains(OperationsOpeningDraftPolicy.MissingFields("LCL", v7, true), "whsName");
        CollectionAssert.Contains(OperationsOpeningDraftPolicy.MissingFields("LCL", v7, true), "agentReference");
        var complete = v7.Replace("\"warehouseAddress\":\"Shanghai warehouse\"",
            "\"warehouseAddress\":\"Shanghai warehouse\",\"warehouseId\":\"11111111-1111-4111-8111-111111111111\",\"agentId\":\"22222222-2222-4222-8222-222222222222\",\"agentReference\":\"Agent A\"");
        CollectionAssert.AreEqual(Array.Empty<string>(), OperationsOpeningDraftPolicy.MissingFields("LCL", complete, true));
        var fields = OperationsOpeningDraftPolicy.EvaluateFields("LCL", complete, true);
        Assert.AreEqual(1, fields.Count(field => field.FieldCode == "agentReference"));
        CollectionAssert.AreEqual(Array.Empty<string>(), OperationsOpeningDraftPolicy.MissingFields("LCL",
            Lcl.Replace("\"openingValidationVersion\":5", "\"openingValidationVersion\":6"), true));
    }

    [DataRow("{\"agentId\":\"22222222-2222-4222-8222-222222222222\"}", true)]
    [DataRow("{\"agentId\":\"33333333-3333-4333-8333-333333333333\"}", false)]
    [DataRow("{\"agentName\":\"Same name\"}", false)]
    [DataRow("{}", false)]
    [DataRow("invalid", false)]
    [TestMethod]
    public void WarehouseOwnershipUsesExplicitConfigGuid(string metadata, bool expected)
        => Assert.AreEqual(expected, Dhole.Operations.Api.Integrations.OperationsOpeningCatalogValidator.WarehouseBelongsToAgent(
            metadata, "22222222-2222-4222-8222-222222222222"));

    [DataRow("{}", true)]
    [DataRow("", true)]
    [DataRow("{\"agentId\":null}", true)]
    [DataRow("{\"agentId\":\"\"}", true)]
    [DataRow("{\"agentId\":\"22222222-2222-4222-8222-222222222222\"}", true)]
    [DataRow("{\"agentId\":\"33333333-3333-4333-8333-333333333333\"}", false)]
    [DataRow("{\"agentId\":\"invalid\"}", false)]
    [DataRow("{\"agentId\":123}", false)]
    [DataRow("[]", false)]
    [DataRow("invalid", false)]
    [TestMethod]
    public void LegacyWarehouseCanBeUsedWithoutChangingItsOwner(string metadata, bool expected)
        => Assert.AreEqual(expected, Dhole.Operations.Api.Integrations.OperationsOpeningCatalogValidator.WarehouseAvailableToAgent(
            metadata, "22222222-2222-4222-8222-222222222222"));

    [DataRow("{\"agentCode\":\"WWL\",\"agentNames\":[\"Worldwide Logistics\"]}", true)]
    [DataRow("{\"agentCodes\":[\"RS\"],\"agentNames\":[\"RS Logistics\"]}", false)]
    [DataRow("{\"agentCodes\":[\"RS\",\"WWL\"]}", true)]
    [DataRow("{\"agentNames\":[\"Worldwide Logistics\"]}", true)]
    [DataRow("{\"agentCodes\":[\"RS\"],\"agentNames\":[\"Worldwide Logistics\"]}", false)]
    [DataRow("{\"agentCodes\":[123]}", false)]
    [DataRow("{\"agentId\":\"33333333-3333-4333-8333-333333333333\",\"agentCode\":\"WWL\"}", false)]
    [DataRow("{}", true)]
    [TestMethod]
    public void WarehouseExistingAgentCodesMatchOnlyVerifiedCatalogOwner(string metadata, bool expected)
    {
        using var agent = System.Text.Json.JsonDocument.Parse("""
            {"id":"22222222-2222-4222-8222-222222222222","code":"AGENT_WWL",
             "value":"WWL","label":"Worldwide Logistics"}
            """);
        Assert.AreEqual(expected, Dhole.Operations.Api.Integrations.OperationsOpeningCatalogValidator.WarehouseAvailableToAgent(
            metadata, "22222222-2222-4222-8222-222222222222", agent.RootElement));
    }

    [TestMethod]
    public void AgentIdentityCannotBeSubstitutedWithAnotherCatalogRow()
    {
        using var agent = System.Text.Json.JsonDocument.Parse("""
            {"id":"33333333-3333-4333-8333-333333333333","code":"WWL","label":"Worldwide Logistics"}
            """);
        Assert.IsFalse(Dhole.Operations.Api.Integrations.OperationsOpeningCatalogValidator.WarehouseAvailableToAgent(
            "{\"agentCode\":\"WWL\"}", "22222222-2222-4222-8222-222222222222", agent.RootElement));
    }
    [DataRow("AIR", "FCA", true)]
    [DataRow("AIR", "EXW", false)]
    [DataRow("AIR", "CPT", false)]
    [DataRow("LCL", "EXW", true)]
    [DataRow("FCL", "FCA", true)]
    [DataRow("FTL", "FCA", true)]
    [TestMethod]
    public void V9WarehouseMatrix(string shipment, string term, bool required)
        => Assert.AreEqual(required, OperationsOpeningDraftPolicy.RequiresManualWarehouse(shipment, term, 9));

    [TestMethod]
    public void V9ExwRequiresPickupCatalogServiceWithoutChangingV5()
    {
        var v9 = Lcl.Replace("\"openingValidationVersion\":5", "\"openingValidationVersion\":9");
        CollectionAssert.Contains(OperationsOpeningDraftPolicy.MissingFields("LCL", v9, true), "services");
        var withPickup = v9.Replace("{\"id\":\"service-id\"}", "{\"id\":\"service-id\",\"label\":\"Recolección\"}");
        CollectionAssert.DoesNotContain(OperationsOpeningDraftPolicy.MissingFields("LCL", withPickup, true), "services");
        CollectionAssert.DoesNotContain(OperationsOpeningDraftPolicy.MissingFields("LCL", Lcl, true), "services");
    }
}
