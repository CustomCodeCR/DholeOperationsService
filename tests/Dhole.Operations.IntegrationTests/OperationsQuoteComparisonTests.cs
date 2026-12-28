using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsQuoteComparisonTests
{
    [TestMethod]
    public void DraftKeepsTheCommercialReferenceAndOnlyUnsubmittedChanges()
    {
        var submitted = new OperationsQuoteComparison.Row("incoterm", "Incoterm", "FOB", "EXW", "CHANGED");
        var confirmed = new OperationsQuoteComparison.Row("cost:test", "Flete", "USD 10", "USD 10", "MATCH");
        var unchanged = new OperationsQuoteComparison.Result(true, "", [submitted, confirmed]);
        Assert.IsEmpty(OperationsQuoteComparison.PendingDraft(unchanged, [submitted]));
        var reversion = submitted with { Current = "FOB", Status = "MATCH" };
        Assert.IsEmpty(OperationsQuoteComparison.PendingDraft(unchanged with { Rows = [reversion, confirmed] }, []));
        Assert.IsEmpty(OperationsQuoteComparison.PendingDraft(unchanged with { Rows = [reversion, confirmed] }, [submitted]));
        Assert.AreEqual(reversion, OperationsQuoteComparison.PendingDraft(unchanged with { Rows = [reversion, confirmed] },
            [submitted], respondingToCorrection: true).Single());
        var newChange = submitted with { Current = "FCA" };
        Assert.AreEqual(newChange, OperationsQuoteComparison.PendingDraft(unchanged with { Rows = [newChange, confirmed] }, [submitted]).Single());
    }

    [TestMethod]
    public void ReconciledFreightIsNotAnAmendmentOfTheOpenRequest()
    {
        var field = "cost:" + Guid.NewGuid();
        var request = new OperationsQuoteComparison.Row(field, "Flete 40HC", "USD 5550", "USD 6000", "CHANGED",
            CostValue: new("USD", 5550m, 6000m));
        var real = new OperationsQuoteComparison.Result(true, "", [request]);
        Assert.AreEqual(request, OperationsQuoteComparison.PendingDraft(real, []).Single());

        var reconciled = request with { Quoted = "USD 6000", Status = "MATCH", CostValue = new("USD", 6000m, 6000.00m) };
        Assert.IsEmpty(OperationsQuoteComparison.PendingDraft(real with { Rows = [reconciled] }, [request]));
        Assert.IsEmpty(OperationsQuoteComparison.PendingDraft(real with { Rows = [reconciled] }, []));
    }

    [TestMethod]
    public void HistoricalFreightCheckRequiresSameOperationalAmountAndCommercialLine()
    {
        var lineId = Guid.NewGuid();
        var historical = $$"""
            {"equipment":[{"equipmentCode":"40NOR","quantity":1}],
             "costLines":[{"rateDetailId":"{{lineId:D}}","currencyCode":"CURUSD","costDetailType":"Freight",
              "chargeBasis":"PerContainer","quantity":1,"unitCost":9100}]}
            """;
        var accepted = historical.Replace("9100", "9250").Replace("CURUSD", "USD");
        var row = OperationsCommercialSnapshotReader.Costs(accepted, false).Single();
        var check = new OperationsCostCheck { LineId = lineId.ToString("D"), CurrencyCode = "CURUSD", Status = "CHANGED",
            QuotedAmount = 9100m, ActualAmount = 9250m };
        var expected = new OperationsQuoteComparison.CostValue("USD", 9100m, 9250m);
        var published = new OperationsCostRevisionReference.SavedCost(lineId, "USD", "PerContainer", "Freight", 1, 9250, 9250,
            CurrencyIso: "USD", CurrencyCatalogCode: "CURUSD");
        Assert.IsTrue(OperationsCostRevisionReference.MatchesHistoricalCostCheck(check, historical,
            accepted, row with { ServiceId = Guid.NewGuid() }, published, expected));
        Assert.IsFalse(OperationsCostRevisionReference.MatchesHistoricalCostCheck(check, historical,
            accepted, row, published with { CurrencyIso = null }, expected));
        Assert.IsFalse(OperationsCostRevisionReference.MatchesHistoricalCostCheck(check, historical,
            accepted.Replace("40NOR", "40HC"), row, published, expected));
        Assert.IsFalse(OperationsCostRevisionReference.MatchesHistoricalCostCheck(check, historical,
            accepted, row, published, expected with { Actual = 9300m }));
    }

    [TestMethod]
    public void PricingAuthorizationMatchesExactCostDespiteDisplayAndAuditChanges()
    {
        var row = new OperationsQuoteComparison.Row("cost:example", "Flete", "USD 10", "USD 12 (diferencia +2; motivo: original)",
            "CHANGED", CostValue: new("USD", 10m, 12m));
        var unchanged = row with { Label = "Flete marítimo", Quoted = "Dólar estadounidense 10",
            Current = "Dólar estadounidense 12 (diferencia +2; motivo: editado)" };
        Assert.IsTrue(OperationsDiscrepancyDecisions.SameValue(unchanged, row));
        var different = unchanged with { CostValue = new("USD", 10m, 12.00001m) };
        Assert.IsFalse(OperationsDiscrepancyDecisions.SameValue(different, row));
    }

    [TestMethod]
    [DataRow("packageCount", "155 bultos", "155.00 BULTO", "156 BULTOS")]
    [DataRow("volumeValue", "119.408 CBM", "119,4080 m³", "119.409 CBM")]
    public void CommercialDecisionComparesNormalizedCargo(string field, string value, string formatted, string changed)
    {
        var row = new OperationsQuoteComparison.Row(field, field, value, value, "CHANGED");
        Assert.IsTrue(OperationsDiscrepancyDecisions.SameValue(row, row with { Quoted = formatted, Current = formatted }));
        Assert.IsFalse(OperationsDiscrepancyDecisions.SameValue(row, row with { Current = changed }));
    }

    [TestMethod]
    public void AcceptedRevisionComparesAgainstNewerOperationalValuesAndKeepsOriginalSnapshot()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CaseId = Guid.NewGuid(), QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            CommercialRevision = 1, SnapshotJson = """{"shipmentMode":"Lcl","cargo":{"weightKg":18000},"costLines":[]}"""
        };
        var operation = new OperationsCase { Id = snapshot.CaseId, ModalityCode = "LCL",
            OpeningDataJson = """{"actualWeightValue":27000,"actualWeightUnit":"KG"}""" };
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot);
        var review = new OperationsQuoteDiscrepancyReview { CaseId = snapshot.CaseId, QuoteId = snapshot.QuoteId,
            AcceptedOptionId = snapshot.AcceptedOptionId, CommercialRevision = 1,
            DifferencesJson = System.Text.Json.JsonSerializer.Serialize(comparison.Differences) };
        var accepted = System.Text.Json.JsonSerializer.Serialize(new {
            quoteId = snapshot.QuoteId, acceptedOptionId = snapshot.AcceptedOptionId, commercialRevision = 2,
            shipmentMode = "Lcl", cargo = new { weightKg = 23000m }, costLines = Array.Empty<object>()
        });
        Assert.IsTrue(OperationsCostRevisionReference.TryBuildSavedSnapshot(operation, snapshot, review, 2, [], [],
            accepted, out var reference, out var reason, commerciallyAccepted: true,
            reconciledCosts: new Dictionary<string, string>()), reason);
        var revised = new OperationsAcceptedQuoteSnapshot { SnapshotJson = reference!, CommercialRevision = 2 };
        var remaining = OperationsQuoteComparison.Compare(operation, revised).Differences.Single(x => x.Field == "weightValue");
        Assert.AreNotEqual(comparison.Differences.Single(x => x.Field == "weightValue").Quoted, remaining.Quoted);
        Assert.AreEqual(comparison.Differences.Single(x => x.Field == "weightValue").Current, remaining.Current);
        using var document = System.Text.Json.JsonDocument.Parse(reference!);
        Assert.AreEqual(23000m, document.RootElement.GetProperty("cargo").GetProperty("weightKg").GetDecimal());
        Assert.IsTrue(snapshot.SnapshotJson.Contains("18000", StringComparison.Ordinal));
    }

    [TestMethod]
    public void LegacyAirLclQuoteDoesNotMatchMaritimeOpening()
    {
        var operation = new Dhole.Operations.Domain.Models.OperationsCase {
            ModalityCode = "LCL", OpeningDataJson = """{"transportType":"MARITIME","shipmentType":"LCL"}"""
        };
        var snapshot = new Dhole.Operations.Domain.Models.OperationsAcceptedQuoteSnapshot {
            SnapshotJson = """{"shipmentMode":"Lcl","route":{"polName":"Miami (MIA)","poeName":"Tocumen (PTY)"},"costLines":[{"costDetailType":"Freight","chargeBasis":"PerKg","quantity":300}]}"""
        };
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot);
        Assert.AreEqual("CHANGED", comparison.Rows.Single(r => r.Field == "transportType").Status);
        Assert.AreEqual("CHANGED", comparison.Rows.Single(r => r.Field == "shipmentType").Status);
        var summary = System.Text.Json.JsonSerializer.SerializeToElement(OperationsCommercialSnapshotReader.Summary(snapshot.SnapshotJson));
        Assert.AreEqual("AIR", summary.GetProperty("transportType").GetString());
    }

    [TestMethod]
    public void AcceptedSnapshotIsIndependentOfOperationalChanges()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CommercialRevision = 2, SnapshotJson = """{"shipmentMode":"Lcl","incoterm":"FOB","route":{"polName":"Miami","poeName":"Moín","podName":"San José"},"cargo":{"weightKg":100,"volumeCbm":1,"packages":5},"costLines":[{"chargeBasis":"PerPackage"}]}"""
        };
        var operation = new OperationsCase {
            ModalityCode = "LCL", OpeningDataJson = """{"incoterm":"FOB","pol":"Miami","poe":"Moín","pod":"San José","weightValue":220.46226218,"weightUnit":"LB","volumeValue":1,"volumeUnit":"CBM","packageCount":7}"""
        };
        var compare = OperationsQuoteComparison.Compare(operation, snapshot);
        Assert.IsTrue(compare.HasSnapshot);
        Assert.AreEqual("MATCH", compare.Rows.Single(x => x.Field == "weightValue").Status);
        Assert.AreEqual("CHANGED", compare.Rows.Single(x => x.Field == "packageCount").Status);
        Assert.AreEqual("RED", OperationsQuoteComparison.Severity(compare, null));
        Assert.AreEqual("YELLOW", OperationsQuoteComparison.Severity(compare, "PENDING_PRICING"));
        Assert.AreEqual("GREEN", OperationsQuoteComparison.Severity(compare, "RESOLVED_NO_PRICE_CHANGE"));
        operation.OpeningDataJson = operation.OpeningDataJson.Replace("packageCount\":7", "packageCount\":8");
        Assert.AreNotEqual(compare.Fingerprint, OperationsQuoteComparison.Compare(operation, snapshot).Fingerprint);
    }

    [TestMethod]
    public void ExplicitChangedIncotermOverridesInheritedCatalogLabel()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            SnapshotJson = """{"shipmentMode":"Fcl","incoterm":"INC-2026-004","incotermName":"FOB"}"""
        };
        var operation = new OperationsCase {
            ModalityCode = "FCL", OpeningDataJson = """{"incoterm":"CIF","incotermName":"FOB"}"""
        };
        var row = OperationsQuoteComparison.Compare(operation, snapshot).Rows.Single(x => x.Field == "incoterm");
        Assert.AreEqual("FOB", row.Quoted);
        Assert.AreEqual("CIF", row.Current);
        Assert.AreEqual("CHANGED", row.Status);
    }

    [TestMethod]
    public void LongOperationalCargoDescriptionDoesNotDropStructuredExwEvidence()
    {
        var id = Guid.NewGuid(); var quote = Guid.NewGuid(); var rate = Guid.NewGuid();
        var operation = new OperationsCase { Id = id, SourceQuoteId = quote, SourceQuoteOptionId = rate };
        var snapshot = new OperationsAcceptedQuoteSnapshot { CaseId = id, QuoteId = quote, AcceptedOptionId = rate, CommercialRevision = 1 };
        var description = new string('A', 3000);
        var comparison = new OperationsQuoteComparison.Result(true, new string('A', 64), [
            new("incoterm", "Incoterm", "FOB", "EXW", "CHANGED"),
            new("pickupAddress", "Recolecta", null, "Ningbo", "CHANGED"),
            new("cargoDescription", "Mercancía", "Original", description, "CHANGED")
        ]);
        var review = OperationsQuoteComparison.CreateExwPickupReview(operation, snapshot, comparison, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, 6);
        Assert.IsNotNull(review);
        Assert.IsLessThanOrEqualTo(2000, review.Reason.Length);
        StringAssert.Contains(review.DifferencesJson, description);
    }

    [TestMethod]
    public void HistoricalCatalogIncotermsProduceCanonicalExwReviewWithPickupAndCargoChanges()
    {
        var caseId = Guid.NewGuid(); var quoteId = Guid.NewGuid(); var rateId = Guid.NewGuid();
        var operation = new OperationsCase { Id = caseId, SourceQuoteId = quoteId, SourceQuoteOptionId = rateId,
            ModalityCode = "FCL", OpeningDataJson = """{"incoterm":"INC-2026-009","incotermName":"FOB","pickupAddress":"Ningbo","actualWeightKg":33234,"packageCount":155,"volumeValue":119.408,"volumeUnit":"CBM"}""" };
        var snapshot = new OperationsAcceptedQuoteSnapshot { CaseId = caseId, QuoteId = quoteId, AcceptedOptionId = rateId,
            CommercialRevision = 1, SnapshotJson = """{"shipmentMode":"Fcl","incoterm":"INC-2026-004","cargo":{"weightKg":36000,"packages":0,"volumeCbm":0}}""" };
        var catalog = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["INC-2026-004"] = "FOB", ["INC-2026-009"] = "EXW" };
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot, incoterms: catalog);
        var term = comparison.Differences.Single(x => x.Field == "incoterm");
        Assert.AreEqual("FOB", term.Quoted);
        Assert.AreEqual("EXW", term.Current);
        Assert.IsTrue(comparison.Differences.Any(x => x.Field == "pickupAddress" && x.Current == "Ningbo"));
        Assert.IsFalse(comparison.Differences.Any(x => x.Field == "packageCount"));
        Assert.IsFalse(comparison.Differences.Any(x => x.Field == "volumeValue"));
        Assert.IsNotNull(OperationsQuoteComparison.CreateExwPickupReview(operation, snapshot, comparison, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, 6));
    }

    [TestMethod]
    public void QuotedWeightIsNotConfirmedActualWeight()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot { SnapshotJson = """{"cargo":{"weightKg":1000}}""" };
        var operation = new OperationsCase { ApertureType = "AUTOMATIC", OpeningDataJson = """{"quotedWeightKg":1000,"weightValue":1000,"weightUnit":"KG"}""" };
        Assert.AreEqual("UNCONFIRMED", OperationsQuoteComparison.Compare(operation, snapshot).Rows.Single(x => x.Field == "weightValue").Status);
        operation.OpeningDataJson = """{"estimatedWeightValue":1000,"estimatedWeightUnit":"KG","actualWeightValue":1150,"actualWeightUnit":"KG","actualWeightKg":1150}""";
        Assert.AreEqual("CHANGED", OperationsQuoteComparison.Compare(operation, snapshot).Rows.Single(x => x.Field == "weightValue").Status);
    }

    [TestMethod]
    public void ConfirmedCatalogChangesAreDetectedEvenWithIdenticalNames()
    {
        var before = Guid.NewGuid();
        var after = Guid.NewGuid();
        var warehouse = Guid.NewGuid();
        var nextWarehouse = Guid.NewGuid();
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            SnapshotJson = System.Text.Json.JsonSerializer.Serialize(new {
                providers = new { carrierId = before, carrierName = "Naviera", agentId = before, agentName = "Agente anterior" },
                warehouseId = warehouse,
                route = new { polId = before, polName = "Puerto" },
                cargo = new { overweight = true }
            })
        };
        var operation = new OperationsCase {
            OpeningDataJson = System.Text.Json.JsonSerializer.Serialize(new {
                carrierId = after, carrierReference = "Naviera",
                agentId = before, agentReference = "Agente renombrado",
                warehouseId = nextWarehouse, whsName = "Bodega nueva",
                polId = after, pol = "Puerto", overweight = false
            })
        };
        var result = OperationsQuoteComparison.Compare(operation, snapshot);
        CollectionAssert.AreEquivalent(new[] { "carrierReference", "warehouseId", "pol", "overweight" },
            result.Differences.Select(x => x.Field).ToArray());
        Assert.AreEqual("MATCH", result.Rows.Single(x => x.Field == "agentReference").Status);
        var routeChange = result.Differences.Single(x => x.Field == "pol").CatalogChange;
        Assert.IsNotNull(routeChange);
        Assert.AreEqual(before, routeChange.OriginalId);
        Assert.AreEqual(after, routeChange.RequestedId);
        Assert.IsTrue(OperationsQuoteComparison.RequiresFullRequotation(result));
        operation.OpeningDataJson = operation.OpeningDataJson.Replace(after.ToString(), Guid.NewGuid().ToString());
        Assert.AreNotEqual(result.Fingerprint, OperationsQuoteComparison.Compare(operation, snapshot).Fingerprint);
    }

    [TestMethod]
    public void VerifiedOperationalRouteCatalogIdentityOverridesInheritedQuoteIdentity()
    {
        var caseId = Guid.NewGuid(); var quoteId = Guid.NewGuid(); var rateId = Guid.NewGuid();
        var oldId = Guid.NewGuid(); var newId = Guid.NewGuid(); var actor = Guid.NewGuid();
        var snapshot = new OperationsAcceptedQuoteSnapshot { CaseId = caseId, QuoteId = quoteId,
            AcceptedOptionId = rateId, CommercialRevision = 1,
            SnapshotJson = System.Text.Json.JsonSerializer.Serialize(new {
                shipmentMode = "FCL", route = new { polId = oldId, polName = "Puerto" } }) };
        var operation = new OperationsCase { Id = caseId, SourceQuoteId = quoteId, SourceQuoteOptionId = rateId,
            ModalityCode = "FCL", OpeningDataJson = System.Text.Json.JsonSerializer.Serialize(new {
                polId = oldId, polCatalogId = oldId, pol = "Puerto renombrado" }) };
        var previous = OperationsQuoteComparison.Compare(operation, snapshot);
        Assert.AreEqual("MATCH", previous.Rows.Single(x => x.Field == "pol").Status);
        operation.OpeningDataJson = System.Text.Json.JsonSerializer.Serialize(new {
            polId = oldId, polCatalogId = newId, pol = "Puerto" });
        var current = OperationsQuoteComparison.Compare(operation, snapshot);
        var change = current.Differences.Single(x => x.Field == "pol");
        Assert.IsNotNull(change.CatalogChange);
        Assert.AreEqual(oldId, change.CatalogChange.OriginalId);
        Assert.AreEqual(newId, change.CatalogChange.RequestedId);
        var review = OperationsQuoteComparison.CreateRouteEditReview(operation, snapshot, previous, current, actor, 6);
        Assert.IsNotNull(review);
        Assert.AreEqual(rateId, review.AcceptedOptionId);
        Assert.AreEqual(current.Fingerprint, review.Fingerprint);
        Assert.AreEqual(actor, review.RequestedBy);
        Assert.IsTrue(review.Reason.StartsWith("Recotización integral requerida:", StringComparison.Ordinal));
        using var payload = System.Text.Json.JsonDocument.Parse(
            Dhole.Operations.Persistence.Messaging.OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, review, snapshot).PayloadJson);
        Assert.AreEqual(5, payload.RootElement.GetProperty("preferredPricingStep").GetInt32());
        Assert.IsNull(OperationsQuoteComparison.CreateRouteEditReview(operation, snapshot, current, current, actor, 6));
        // Label-only changes on an already-discrepant identity must not enqueue again.
        operation.OpeningDataJson = System.Text.Json.JsonSerializer.Serialize(new {
            polId = oldId, polCatalogId = newId, pol = "Puerto actualizado" });
        Assert.IsNull(OperationsQuoteComparison.CreateRouteEditReview(operation, snapshot, current,
            OperationsQuoteComparison.Compare(operation, snapshot), actor, 6));
    }

    [TestMethod]
    public void NoRouteReviewForUnconfirmedOrUnchangedCommercialEvidence()
    {
        var operation = new OperationsCase { SourceQuoteId = Guid.NewGuid(), SourceQuoteOptionId = Guid.NewGuid(),
            ModalityCode = "FCL", OpeningDataJson = """{"pol":"Miami","packageCount":10}""" };
        var snapshot = new OperationsAcceptedQuoteSnapshot { CaseId = operation.Id, QuoteId = operation.SourceQuoteId.Value,
            AcceptedOptionId = operation.SourceQuoteOptionId.Value, CommercialRevision = 1,
            SnapshotJson = """{"shipmentMode":"FCL","cargo":{"packages":5}}""" };
        var previous = OperationsQuoteComparison.Compare(operation, snapshot);
        operation.OpeningDataJson = """{"pol":"Ningbo","packageCount":12}""";
        var current = OperationsQuoteComparison.Compare(operation, snapshot);
        Assert.AreEqual("UNCONFIRMED", current.Rows.Single(x => x.Field == "pol").Status);
        Assert.IsNull(OperationsQuoteComparison.CreateRouteEditReview(operation, snapshot, previous, current, Guid.NewGuid(), 6));
    }

    [TestMethod]
    public void MissingLegacyCatalogAndOverweightEvidenceDoesNotInventAChange()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            SnapshotJson = """{"providers":{"carrierName":"MAERSK"},"cargo":{"overweight":null}}"""
        };
        var operation = new OperationsCase {
            OpeningDataJson = """{"carrierReference":"MAERSK","overweight":false}"""
        };
        var result = OperationsQuoteComparison.Compare(operation, snapshot);
        Assert.AreEqual("MATCH", result.Rows.Single(x => x.Field == "carrierReference").Status);
        Assert.AreEqual("UNCONFIRMED", result.Rows.Single(x => x.Field == "overweight").Status);
        Assert.IsFalse(result.Differences.Any());
    }

    [TestMethod]
    public void OriginComparisonSuppressesOnlyInapplicableFields()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            SnapshotJson = """{"providers":{"carrierName":"MAERSK"},"route":{"podName":"San José"}}"""
        };
        var operation = new OperationsCase { ModalityCode = "AIR",
            OpeningDataJson = """{"transportType":"AIR","shipmentType":"AIR","carrierReference":"MAERSK","pod":"San José","airline":"DHL"}""" };
        var rows = OperationsQuoteComparison.Compare(operation, snapshot).Rows;
        Assert.IsFalse(rows.Any(x => x.Field == "carrierReference" || x.Field == "pod"));
        Assert.IsTrue(rows.Any(x => x.Field == "airline"));
        operation.ModalityCode = "LCL";
        operation.OpeningDataJson = """{"transportType":"MARITIME","shipmentType":"LCL","consolidationType":"EXTERNAL","carrierReference":"MAERSK"}""";
        Assert.IsFalse(OperationsQuoteComparison.Compare(operation, snapshot).Rows.Any(x => x.Field == "carrierReference"));
        operation.OpeningDataJson = """{"transportType":"MARITIME","shipmentType":"LCL","consolidationType":"OWN","carrierReference":"MAERSK"}""";
        Assert.AreEqual("MATCH", OperationsQuoteComparison.Compare(operation, snapshot).Rows.Single(x => x.Field == "carrierReference").Status);
    }

    [TestMethod]
    public void MissingSnapshotDoesNotBecomeGreen()
    {
        var result = OperationsQuoteComparison.Compare(new OperationsCase(), null);
        Assert.IsFalse(result.HasSnapshot);
        Assert.AreEqual("UNKNOWN", OperationsQuoteComparison.Severity(result, null));
    }
    [TestMethod]
    public void HistoricalReplayRequiresPersistedDifferencesAndExactAcceptedRevision()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot { CaseId = Guid.NewGuid(),
            QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(), CommercialRevision = 2 };
        var operation = new OperationsCase { Id = snapshot.CaseId, SourceQuoteId = snapshot.QuoteId,
            SourceQuoteOptionId = snapshot.AcceptedOptionId };
        var review = new OperationsQuoteDiscrepancyReview { CaseId = operation.Id,
            QuoteId = snapshot.QuoteId, AcceptedOptionId = snapshot.AcceptedOptionId, CommercialRevision = 2,
            DifferencesJson = """[{"Field":"incoterm","Label":"Incoterm","Quoted":"FOB","Current":"EXW","Status":"CHANGED"}]""" };
        Assert.IsTrue(OperationsQuoteComparison.CanReplayHistoricalEvidence(operation, review, snapshot));
        snapshot.CommercialRevision = 3;
        Assert.IsFalse(OperationsQuoteComparison.CanReplayHistoricalEvidence(operation, review, snapshot));
        snapshot.CommercialRevision = 2;
        review.DifferencesJson = "[]";
        Assert.IsFalse(OperationsQuoteComparison.CanReplayHistoricalEvidence(operation, review, snapshot));
        review.DifferencesJson = """[{"Field":"incoterm","Label":"Incoterm","Status":"UNCONFIRMED"}]""";
        Assert.IsFalse(OperationsQuoteComparison.CanReplayHistoricalEvidence(operation, review, snapshot));
    }

    [TestMethod]
    public void AutomaticExwPickupUsesCanonicalReviewWithExactAcceptedEvidence()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CaseId = Guid.NewGuid(), QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            CommercialRevision = 3,
            SnapshotJson = """{"shipmentMode":"Fcl","incoterm":"FOB","route":{"polName":"Shanghai","poeName":"Caldera","podName":"Caldera"}}"""
        };
        var operation = new OperationsCase { Id = snapshot.CaseId, SourceQuoteId = snapshot.QuoteId,
            SourceQuoteOptionId = snapshot.AcceptedOptionId, ModalityCode = "FCL",
            OpeningDataJson = """{"incoterm":"EXW","requiresPickup":true,"pickupAddress":"Fábrica A","pol":"Shanghai","poe":"Caldera","pod":"Caldera"}""" };
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot);
        var id = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var review = OperationsQuoteComparison.CreateExwPickupReview(operation, snapshot, comparison, id, actor, now, 6);
        Assert.IsNotNull(review);
        Assert.AreEqual(id, review.Id);
        Assert.AreEqual(3, review.CommercialRevision);
        Assert.AreEqual(comparison.Fingerprint, review.Fingerprint);
        Assert.AreEqual(actor, review.RequestedBy);
        using var evidence = System.Text.Json.JsonDocument.Parse(review.DifferencesJson);
        Assert.IsTrue(evidence.RootElement.EnumerateArray().Any(x => x.GetProperty("Field").GetString() == "incoterm" &&
            x.GetProperty("Quoted").GetString() == "FOB" && x.GetProperty("Current").GetString() == "EXW"));
        Assert.IsTrue(evidence.RootElement.EnumerateArray().Any(x => x.GetProperty("Field").GetString() == "pickupAddress"));
        operation.SourceQuoteOptionId = Guid.NewGuid();
        Assert.IsNull(OperationsQuoteComparison.CreateExwPickupReview(operation, snapshot, comparison, id, actor, now, 6));
    }

    [TestMethod]
    public void FobMaritimeToExwAirAndNewPickupRequiresFullRequotationEvenWhilePending()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CommercialRevision = 1,
            SnapshotJson = """{"shipmentMode":"Fcl","incoterm":"FOB","route":{"polName":"Shanghai","poeName":"Caldera","podName":"Caldera"}}"""
        };
        var operation = new OperationsCase {
            ModalityCode = "AIR",
            OpeningDataJson = """{"incoterm":"EXW","pol":"Shanghai","poe":"San José","pod":"San José","requiresPickup":true,"pickupAddress":"Factory in Shanghai"}"""
        };
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot);
        Assert.AreEqual("CHANGED", comparison.Rows.Single(x => x.Field == "pickupAddress").Status);
        Assert.AreEqual("CHANGED", comparison.Rows.Single(x => x.Field == "shipmentType").Status);
        Assert.AreEqual("CHANGED", comparison.Rows.Single(x => x.Field == "incoterm").Status);
        Assert.IsTrue(OperationsQuoteComparison.RequiresFullRequotation(comparison));
        Assert.AreEqual("RED", OperationsQuoteComparison.Severity(comparison, "PENDING_PRICING"));
        Assert.AreEqual("RED", OperationsQuoteComparison.Severity(comparison, "RESOLVED_NO_PRICE_CHANGE"));
    }

    [TestMethod]
    public void CostChecksAreGroupedByAcceptedRevisionAndThresholdIsConfigurable()
    {
        var lineIds = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CaseId = Guid.NewGuid(), CommercialRevision = 2,
            SnapshotJson = System.Text.Json.JsonSerializer.Serialize(new {
                shipmentMode = "Fcl", costLines = lineIds.Select(id => new {
                    rateDetailId = id.ToString(), description = "Flete", currencyCode = "USD",
                    quantity = 1, unitCost = 100, chargeBasis = "PerShipment"
                })
            })
        };
        var operation = new OperationsCase { Id = snapshot.CaseId, ModalityCode = "FCL" };
        var checks = lineIds.Select(id => new OperationsCostCheck {
            CaseId = snapshot.CaseId, SnapshotId = snapshot.Id, CommercialRevision = 2,
            LineId = id.ToString(), CurrencyCode = "USD", Status = "CHANGED",
            QuotedAmount = 100m, ActualAmount = 110m, Difference = 10m, Reason = "Confirmed new cost"
        }).ToArray();
        var baseline = OperationsQuoteComparison.Compare(operation, snapshot);
        var six = OperationsQuoteComparison.WithCostChecks(baseline, snapshot, checks);
        Assert.AreEqual(6, six.Differences.Count());
        Assert.AreNotEqual(baseline.Fingerprint, six.Fingerprint);
        Assert.IsTrue(OperationsQuoteComparison.RequiresFullRequotation(six));
        Assert.IsFalse(OperationsQuoteComparison.RequiresFullRequotation(six, 7));
        Assert.AreEqual("RED", OperationsQuoteComparison.Severity(six, "PENDING_PRICING"));
        var five = OperationsQuoteComparison.WithCostChecks(baseline, snapshot, checks.Take(5));
        Assert.IsFalse(OperationsQuoteComparison.RequiresFullRequotation(five));
        Assert.AreEqual("YELLOW", OperationsQuoteComparison.Severity(five, null));
        checks[5].CommercialRevision = 1;
        var stale = OperationsQuoteComparison.WithCostChecks(baseline, snapshot, checks);
        Assert.AreEqual(five.Fingerprint, stale.Fingerprint);
    }

    [TestMethod]
    public void SavedOperationalRevisionReconcilesExactRequestedCostsWithoutChangingAcceptedSales()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CaseId = Guid.NewGuid(), QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            CommercialRevision = 1,
            SnapshotJson = System.Text.Json.JsonSerializer.Serialize(new {
                shipmentMode = "Fcl",
                costLines = new[] {
                    new { rateDetailId = first.ToString(), description = "Carrusel", currencyCode = "USD",
                        quantity = 1m, unitCost = 250m, unitSale = 300m, chargeBasis = "PerShipment", costDetailType = "OriginCharge" },
                    new { rateDetailId = second.ToString(), description = "Flete", currencyCode = "USD",
                        quantity = 1m, unitCost = 5803m, unitSale = 6500m, chargeBasis = "PerShipment", costDetailType = "Freight" }
                }
            })
        };
        var operation = new OperationsCase { Id = snapshot.CaseId, ModalityCode = "FCL" };
        var checks = new[] {
            new OperationsCostCheck { CaseId = snapshot.CaseId, SnapshotId = snapshot.Id, CommercialRevision = 1,
                LineId = first.ToString(), CurrencyCode = "USD", Status = "CHANGED", QuotedAmount = 250m,
                ActualAmount = 150m, Difference = -100m, Reason = "Carrusel más barato" },
            new OperationsCostCheck { CaseId = snapshot.CaseId, SnapshotId = snapshot.Id, CommercialRevision = 1,
                LineId = second.ToString(), CurrencyCode = "USD", Status = "CHANGED", QuotedAmount = 5803m,
                ActualAmount = 5850m, Difference = 47m, Reason = "Ajuste por booking" }
        };
        var comparison = OperationsQuoteComparison.WithCostChecks(OperationsQuoteComparison.Compare(operation, snapshot), snapshot, checks);
        var review = new OperationsQuoteDiscrepancyReview { CaseId = snapshot.CaseId, QuoteId = snapshot.QuoteId,
            AcceptedOptionId = snapshot.AcceptedOptionId, CommercialRevision = 1, Fingerprint = comparison.Fingerprint };
        OperationsCostRevisionReference.SavedCost[] costs = [
            new(first, "USD", "PerShipment", "OriginCharge", 1m, 150m, 150m),
            new(second, "USD", "PerShipment", "Freight", 1m, 5850m, 5850m)
        ];
        var original = snapshot.SnapshotJson;
        Assert.IsTrue(OperationsCostRevisionReference.TryBuild(operation, snapshot, review, 2, costs, checks,
            out var revised, out var reason));
        Assert.IsNotNull(revised);
        Assert.AreEqual(original, snapshot.SnapshotJson);
        var projected = OperationsCommercialSnapshotReader.Costs(revised, true);
        Assert.AreEqual(150m, projected[0].CostAmount);
        Assert.AreEqual(5850m, projected[1].CostAmount);
        Assert.AreEqual(300m, projected[0].SaleAmount);
        Assert.AreEqual(6500m, projected[1].SaleAmount);
        Assert.IsTrue(reason.Contains("coinciden", StringComparison.Ordinal));
        costs[1] = costs[1] with { CostAmount = 5849m, UnitCost = 5849m };
        Assert.IsFalse(OperationsCostRevisionReference.TryBuild(operation, snapshot, review, 2, costs, checks, out _, out _));
        costs[1] = costs[1] with { CostAmount = 5850m, UnitCost = 5850m, CurrencyCode = "CRC" };
        Assert.IsFalse(OperationsCostRevisionReference.TryBuild(operation, snapshot, review, 2, costs, checks, out _, out _));
        costs[1] = costs[1] with { CurrencyCode = "USD" };
        Assert.IsFalse(OperationsCostRevisionReference.TryBuild(operation, snapshot, review, 1, costs, checks, out _, out _));
        checks[1].ActualAmount = 5900m; checks[1].Difference = 97m;
        Assert.IsFalse(OperationsCostRevisionReference.TryBuild(operation, snapshot, review, 2, costs, checks, out _, out _));
    }

    [TestMethod]
    public void SavedRevisionRecognizesVerifiedCatalogAliasButNeverConvertsCurrency()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CaseId = Guid.NewGuid(), QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            CommercialRevision = 1,
            SnapshotJson = System.Text.Json.JsonSerializer.Serialize(new {
                shipmentMode = "Fcl",
                costLines = new[] {
                    new { rateDetailId = first.ToString(), description = "Carrusel", currencyCode = "CUR-2026-001",
                        quantity = 1m, unitCost = 250m, unitSale = 300m, chargeBasis = "PerShipment", costDetailType = "OriginCharge" },
                    new { rateDetailId = second.ToString(), description = "Flete", currencyCode = "CUR-2026-001",
                        quantity = 1m, unitCost = 5803m, unitSale = 6500m, chargeBasis = "PerShipment", costDetailType = "Freight" }
                }
            })
        };
        var operation = new OperationsCase { Id = snapshot.CaseId, ModalityCode = "FCL" };
        var checks = new[] {
            new OperationsCostCheck { CaseId = snapshot.CaseId, SnapshotId = snapshot.Id, CommercialRevision = 1,
                LineId = first.ToString(), CurrencyCode = "CUR-2026-001", Status = "CHANGED", QuotedAmount = 250m,
                ActualAmount = 150m, Difference = -100m, Reason = "Carrusel más barato" },
            new OperationsCostCheck { CaseId = snapshot.CaseId, SnapshotId = snapshot.Id, CommercialRevision = 1,
                LineId = second.ToString(), CurrencyCode = "CUR-2026-001", Status = "CHANGED", QuotedAmount = 5803m,
                ActualAmount = 5850m, Difference = 47m, Reason = "Ajuste por booking" }
        };
        var comparison = OperationsQuoteComparison.WithCostChecks(OperationsQuoteComparison.Compare(operation, snapshot), snapshot, checks);
        var review = new OperationsQuoteDiscrepancyReview { CaseId = snapshot.CaseId, QuoteId = snapshot.QuoteId,
            AcceptedOptionId = snapshot.AcceptedOptionId, CommercialRevision = 1, Fingerprint = comparison.Fingerprint };
        OperationsCostRevisionReference.SavedCost[] costs = [
            new(first, "USD", "PerShipment", "OriginCharge", 1m, 150m, 150m, "USD", "CUR-2026-001"),
            new(second, "USD", "PerShipment", "Freight", 1m, 5850m, 5850m, "USD", "CUR-2026-001")
        ];
        var original = snapshot.SnapshotJson;
        Assert.IsTrue(OperationsCostRevisionReference.TryBuild(operation, snapshot, review, 2, costs, checks,
            out var revised, out var reason));
        Assert.IsNotNull(revised);
        Assert.AreEqual(original, snapshot.SnapshotJson);
        var projected = OperationsCommercialSnapshotReader.Costs(revised, true);
        Assert.AreEqual("USD", projected[0].CurrencyCode);
        Assert.AreEqual("USD", projected[1].CurrencyCode);
        Assert.AreEqual(150m, projected[0].CostAmount);
        Assert.AreEqual(5850m, projected[1].CostAmount);
        Assert.AreEqual(300m, projected[0].SaleAmount);
        Assert.AreEqual(6500m, projected[1].SaleAmount);
        Assert.IsTrue(reason.Contains("coinciden", StringComparison.Ordinal));
        costs[0] = costs[0] with { CurrencyIso = null, CurrencyCatalogCode = null };
        Assert.IsFalse(OperationsCostRevisionReference.TryBuild(operation, snapshot, review, 2, costs, checks, out _, out _));
        costs[0] = costs[0] with { CurrencyIso = "USD", CurrencyCatalogCode = "CUR-2026-001" };
        costs[1] = costs[1] with { CostAmount = 5849m, UnitCost = 5849m };
        Assert.IsFalse(OperationsCostRevisionReference.TryBuild(operation, snapshot, review, 2, costs, checks, out _, out _));
        costs[1] = costs[1] with { CostAmount = 5850m, UnitCost = 5850m, CurrencyCode = "CRC" };
        Assert.IsFalse(OperationsCostRevisionReference.TryBuild(operation, snapshot, review, 2, costs, checks, out _, out _));
        costs[1] = costs[1] with { CurrencyCode = "USD" };
        Assert.IsFalse(OperationsCostRevisionReference.TryBuild(operation, snapshot, review, 1, costs, checks, out _, out _));
        checks[1].ActualAmount = 5900m; checks[1].Difference = 97m;
        Assert.IsFalse(OperationsCostRevisionReference.TryBuild(operation, snapshot, review, 2, costs, checks, out _, out _));
    }


    [TestMethod]
    public void SavedExwRevisionReconcilesPickupAndPreservesOriginalAcceptance()
    {
        var pickupId = Guid.NewGuid();
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CaseId = Guid.NewGuid(), QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(), CommercialRevision = 1,
            SnapshotJson = """{"shipmentMode":"Fcl","incoterm":"FOB","costLines":[]}"""
        };
        var operation = new OperationsCase { Id = snapshot.CaseId, ModalityCode = "FCL",
            OpeningDataJson = """{"incoterm":"EXW","requiresPickup":true,"pickupAddress":"Fábrica A"}""" };
        var check = new OperationsCostCheck { CaseId = snapshot.CaseId, SnapshotId = snapshot.Id, CommercialRevision = 1,
            LineId = OperationsCostRevisionReference.UnquotedPickupLine, Status = "ADDITIONAL", CurrencyCode = "USD",
            QuotedAmount = 0m, ActualAmount = 150m, Difference = 150m, Reason = "Recolecta no cotizada" };
        var comparison = OperationsQuoteComparison.WithCostChecks(OperationsQuoteComparison.Compare(operation, snapshot), snapshot, new[] { check });
        Assert.IsTrue(OperationsCostRevisionReference.RequiresPickup(operation));
        Assert.IsTrue(comparison.Differences.Any(x => x.Field == "cost:pickup:unquoted" && x.Quoted is null));
        var review = new OperationsQuoteDiscrepancyReview { CaseId = snapshot.CaseId, QuoteId = snapshot.QuoteId,
            AcceptedOptionId = snapshot.AcceptedOptionId, CommercialRevision = 1, Fingerprint = comparison.Fingerprint };
        var saved = System.Text.Json.JsonSerializer.Serialize(new {
            quoteId = snapshot.QuoteId, acceptedOptionId = snapshot.AcceptedOptionId, commercialRevision = 2,
            shipmentMode = "Fcl", incoterm = "EXW", pickupAddress = "Fábrica A",
            costLines = new[] { new { rateDetailId = pickupId, description = "Recolecta", currencyCode = "USD",
                quantity = 1m, unitCost = 150m, unitSale = 190m, chargeBasis = "PerShipment", costDetailType = "InlandTransport" } }
        });
        OperationsCostRevisionReference.SavedCost[] costs = [
            new(pickupId, "USD", "PerShipment", "InlandTransport", 1m, 150m, 150m)
        ];
        var original = snapshot.SnapshotJson;
        Assert.IsTrue(OperationsCostRevisionReference.TryBuildSavedSnapshot(operation, snapshot, review, 2, costs, new[] { check }, saved,
            out var revised, out var reason), reason);
        Assert.AreEqual(original, snapshot.SnapshotJson);
        var rows = OperationsCommercialSnapshotReader.Costs(revised, true);
        Assert.AreEqual(150m, rows.Single().CostAmount);
        Assert.IsNull(rows.Single().SaleAmount);
        Assert.IsFalse(OperationsCostRevisionReference.TryBuildSavedSnapshot(operation, snapshot, review, 2,
            costs.Select(x => x with { CostAmount = 151m, UnitCost = 151m }).ToArray(), new[] { check }, saved, out _, out _));
        var wrongAddress = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
        wrongAddress["pickupAddress"] = "Otra dirección";
        Assert.IsFalse(OperationsCostRevisionReference.TryBuildSavedSnapshot(operation, snapshot, review, 2,
            costs, new[] { check }, wrongAddress.ToJsonString(), out _, out _));
    }

    [TestMethod]
    public void AcceptedWeightRevisionCarriesNewOverweightCostWithoutChangingOriginal()
    {
        var surchargeId = Guid.NewGuid();
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CaseId = Guid.NewGuid(), QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            CommercialRevision = 1, SnapshotJson = """{"shipmentMode":"Fcl","cargo":{"weightKg":18000,"overweight":false},"costLines":[]}"""
        };
        var operation = new OperationsCase { Id = snapshot.CaseId, ModalityCode = "FCL",
            OpeningDataJson = """{"actualWeightValue":23000,"actualWeightUnit":"KG","overweight":true}""" };
        var checks = Array.Empty<OperationsCostCheck>();
        var comparison = OperationsQuoteComparison.WithCostChecks(OperationsQuoteComparison.Compare(operation, snapshot), snapshot, checks);
        Assert.IsTrue(comparison.Differences.Any(), "The confirmed overweight condition must be detected");
        var review = new OperationsQuoteDiscrepancyReview { CaseId = snapshot.CaseId, QuoteId = snapshot.QuoteId,
            AcceptedOptionId = snapshot.AcceptedOptionId, CommercialRevision = 1, Fingerprint = comparison.Fingerprint };
        var approved = System.Text.Json.JsonSerializer.Serialize(new {
            quoteId = snapshot.QuoteId, acceptedOptionId = snapshot.AcceptedOptionId, commercialRevision = 2,
            shipmentMode = "Fcl", cargo = new { weightKg = 23000m, overweight = true },
            costLines = new[] { new { rateDetailId = surchargeId, description = "Sobrepeso", currencyCode = "USD",
                quantity = 1m, unitCost = 100m, unitSale = 120m, chargeBasis = "PerContainer", costDetailType = "DestinationCharge" } }
        });
        OperationsCostRevisionReference.SavedCost[] costs = [
            new(surchargeId, "USD", "PerContainer", "DestinationCharge", 1m, 100m, 100m)
        ];
        var original = snapshot.SnapshotJson;
        Assert.IsTrue(OperationsCostRevisionReference.TryBuildSavedSnapshot(operation, snapshot, review, 2, costs, checks,
            approved, out var revised, out var reason, commerciallyAccepted: true), reason);
        Assert.AreEqual(original, snapshot.SnapshotJson);
        var line = OperationsCommercialSnapshotReader.Costs(revised, true).Single();
        Assert.AreEqual(100m, line.CostAmount);
        Assert.IsNull(line.SaleAmount);
    }

    [TestMethod]
    public void AcceptedRevisionFourReconcilesLegacyPickupAndOriginChargeByCostAndProvider()
    {
        var operation = new OperationsCase { ModalityCode = "FCL" };
        var snapshot = new OperationsAcceptedQuoteSnapshot { Id = Guid.NewGuid(), CaseId = operation.Id,
            QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(), CommercialRevision = 3,
            SnapshotJson = """{"shipmentMode":"Fcl","costLines":[]}""" };
        OperationsCostCheck Extra(string name, string basis, string category, decimal quantity, decimal unit) => new() {
            CaseId = operation.Id, SnapshotId = snapshot.Id, CommercialRevision = 3,
            LineId = Guid.NewGuid().ToString("D"), Status = "ADDITIONAL", CurrencyCode = "USD",
            ExtraDescription = name, ExtraSupplierName = "WWL", ExtraArea = "ORIGIN",
            ExtraChargeBasis = basis, ExtraQuantity = quantity, ExtraUnitCost = unit, ExtraCostDetailType = category,
            ActualAmount = quantity * unit, Difference = quantity * unit, Reason = "Costo informado"
        };
        var pickup = Extra("Recolecta", "PerContainer", "InlandTransport", 2, 1250);
        var origin = Extra("Cargos en Origen", "PerShipment", "OriginCharge", 1, 250);
        var checks = new[] { pickup, origin };
        var comparison = OperationsQuoteComparison.WithCostChecks(OperationsQuoteComparison.Compare(operation, snapshot), snapshot, checks);
        var review = new OperationsQuoteDiscrepancyReview { CaseId = snapshot.CaseId, QuoteId = snapshot.QuoteId,
            AcceptedOptionId = snapshot.AcceptedOptionId, CommercialRevision = 3, Fingerprint = comparison.Fingerprint,
            DifferencesJson = System.Text.Json.JsonSerializer.Serialize(comparison.Differences) };
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var saved = System.Text.Json.JsonSerializer.Serialize(new { quoteId = snapshot.QuoteId,
            acceptedOptionId = snapshot.AcceptedOptionId, commercialRevision = 4, shipmentMode = "Fcl",
            costLines = checks.Select((check, index) => new { rateDetailId = ids[index],
                description = check.ExtraDescription, currencyCode = "CUR-2026-001", chargeBasis = check.ExtraChargeBasis,
                costDetailType = check.ExtraCostDetailType, quantity = check.ExtraQuantity, unitCost = check.ExtraUnitCost,
                unitSale = index == 0 ? 1350 : 350, notes = "Operations · WWL · Costo informado" }) });
        var costs = checks.Select((check, index) => new OperationsCostRevisionReference.SavedCost(ids[index],
            "CUR-2026-001", check.ExtraChargeBasis!, check.ExtraCostDetailType!, check.ExtraQuantity!.Value,
            check.ExtraUnitCost!.Value, check.ActualAmount, "USD", "CUR-2026-001")).ToArray();
        var matched = new Dictionary<string, string>();
        Assert.IsTrue(OperationsCostRevisionReference.TryBuildSavedSnapshot(operation, snapshot, review, 4, costs,
            checks, saved, out var reconciled, out var reason, commerciallyAccepted: true, reconciledCosts: matched), reason);
        Assert.AreEqual(ids[0].ToString("D"), matched[pickup.LineId]);
        Assert.AreEqual(ids[1].ToString("D"), matched[origin.LineId]);
        var accepted = OperationsCommercialSnapshotReader.Costs(reconciled, true);
        CollectionAssert.AreEqual(new decimal?[] { 2500, 250 }, accepted.Select(cost => cost.CostAmount).ToArray());
        Assert.IsTrue(accepted.All(cost => cost.SaleAmount is null));
    }

    [TestMethod]
    [DataRow(2, 4625)]
    [DataRow(1, 9250)]
    public void AcceptedCostUsesCommercialSubtotalAndCatalogCurrency(int acceptedQuantity, int acceptedUnitCost)
    {
        var operation = new OperationsCase { ModalityCode = "FCL" };
        var line = Guid.NewGuid();
        var currency = Guid.NewGuid();
        var equipment = new[] { new { equipmentId = Guid.NewGuid(), quantity = 2 } };
        var service = Guid.NewGuid();
        var snapshot = new OperationsAcceptedQuoteSnapshot { Id = Guid.NewGuid(), CaseId = operation.Id,
            QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(), CommercialRevision = 3,
            SnapshotJson = System.Text.Json.JsonSerializer.Serialize(new { shipmentMode = "Fcl", equipment,
                costLines = new[] { new { rateDetailId = line, serviceId = service, currencyCode = currency.ToString("D"),
                    chargeBasis = "PerContainer", costDetailType = "Freight", quantity = 2, unitCost = 4550 } } }) };
        var check = new OperationsCostCheck { CaseId = operation.Id, SnapshotId = snapshot.Id, CommercialRevision = 3,
            LineId = line.ToString("D"), Status = "CHANGED", CurrencyCode = currency.ToString("D"),
            QuotedAmount = 9100, ActualAmount = 9250, Difference = 150, Reason = "Flete confirmado" };
        var review = new OperationsQuoteDiscrepancyReview { CaseId = operation.Id, QuoteId = snapshot.QuoteId,
            AcceptedOptionId = snapshot.AcceptedOptionId, CommercialRevision = 3 };
        var saved = System.Text.Json.JsonSerializer.Serialize(new { quoteId = snapshot.QuoteId,
            acceptedOptionId = snapshot.AcceptedOptionId, commercialRevision = 4, shipmentMode = "Fcl", equipment,
            costLines = new[] { new { rateDetailId = line, serviceId = service, currencyCode = "USD",
                chargeBasis = "PerContainer", costDetailType = "Freight", quantity = acceptedQuantity, unitCost = acceptedUnitCost } } });
        var matches = new Dictionary<string, string>();
        Assert.IsTrue(OperationsCostRevisionReference.TryBuildSavedSnapshot(operation, snapshot, review, 4,
            [new(line, "USD", "PerContainer", "Freight", acceptedQuantity, acceptedUnitCost, 9250, "USD", CurrencyCatalogId: currency)],
            [check], saved, out var reference, out var reason, commerciallyAccepted: true, reconciledCosts: matches), reason);
        Assert.AreEqual(line.ToString("D"), matches[check.LineId]);
        Assert.AreEqual(9250m, OperationsCommercialSnapshotReader.Costs(reference, false).Single().CostAmount);
        Assert.AreEqual(9100m, OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false).Single().CostAmount);
    }

    [TestMethod]
    public void AdditionalCostsAreDistinctVersionedEvidenceAndNeverChangeAcceptedSnapshot()
    {
        var operation = new OperationsCase { ModalityCode = "FCL" };
        var snapshot = new OperationsAcceptedQuoteSnapshot { Id = Guid.NewGuid(), CaseId = operation.Id,
            CommercialRevision = 2, SnapshotJson = """{"costLines":[]}""" };
        OperationsCostCheck Make(string name) => new() { CaseId = operation.Id, SnapshotId = snapshot.Id,
            CommercialRevision = 2, LineId = Guid.NewGuid().ToString("D"), Status = "ADDITIONAL", CurrencyCode = "USD",
            ExtraDescription = name, ExtraSupplierName = "Proveedor A", ExtraArea = "DESTINATION",
            ExtraChargeBasis = "PerDay", ExtraQuantity = 2, ExtraUnitCost = 50, ActualAmount = 100,
            Difference = 100, QuotedAmount = 0, Reason = "Cargo documentado" };
        var a = Make("Demoras"); var b = Make("Almacenaje"); var wrong = Make("Otra revisión"); wrong.CommercialRevision++;
        a.ExtraSourceCostId = Guid.NewGuid();
        var original = OperationsQuoteComparison.Compare(operation, snapshot);
        var result = OperationsQuoteComparison.WithCostChecks(original, snapshot, new[] { a, b, wrong });
        Assert.AreEqual(2, result.Differences.Count(x => x.AdditionalCost != null));
        var row = result.Differences.Single(x => x.Field == "cost:" + a.LineId);
        Assert.IsNull(row.Quoted);
        Assert.AreEqual("USD", row.AdditionalCost!.CurrencyCode);
        Assert.AreEqual(2m, row.AdditionalCost.Quantity);
        Assert.AreEqual("Proveedor A", row.AdditionalCost.SupplierName);
        Assert.AreEqual(a.ExtraSourceCostId, row.SourceCostId);
        // Optional payload fields must not invalidate the pre-existing v1 comparison fingerprint.
        var sourceId = a.ExtraSourceCostId;
        a.ExtraSourceCostId = null;
        Assert.AreEqual(result.Fingerprint, OperationsQuoteComparison.WithCostChecks(original, snapshot, new[] { a, b, wrong }).Fingerprint);
        a.ExtraSourceCostId = sourceId;
        Assert.AreNotEqual(original.Fingerprint, result.Fingerprint);
        a.ExtraSupplierName = "Proveedor B";
        Assert.AreNotEqual(result.Fingerprint, OperationsQuoteComparison.WithCostChecks(original, snapshot, new[] { a, b }).Fingerprint);
        Assert.AreEqual("""{"costLines":[]}""", snapshot.SnapshotJson);
    }

    [TestMethod]
    public void TransitExtraCostUsesFreightEvidenceAndPreservesOriginalQuote()
    {
        var operation = new OperationsCase { ModalityCode = "FCL" };
        var snapshot = new OperationsAcceptedQuoteSnapshot { Id = Guid.NewGuid(), CaseId = operation.Id,
            CommercialRevision = 2, SnapshotJson = """{"costLines":[]}""" };
        var check = new OperationsCostCheck { CaseId = operation.Id, SnapshotId = snapshot.Id,
            CommercialRevision = 2, LineId = Guid.NewGuid().ToString("D"), Status = "ADDITIONAL", CurrencyCode = "USD",
            ExtraDescription = "Recargo en transito", ExtraSupplierName = "Naviera", ExtraArea = "TRANSIT",
            ExtraChargeBasis = "PerShipment", ExtraQuantity = 1, ExtraUnitCost = 150, ActualAmount = 150,
            Difference = 150, QuotedAmount = 0, Reason = "Recargo informado" };
        var result = OperationsQuoteComparison.WithCostChecks(OperationsQuoteComparison.Compare(operation, snapshot), snapshot, new[] { check });
        var row = result.Differences.Single(x => x.Field == "cost:" + check.LineId);
        Assert.AreEqual("TRANSIT", row.AdditionalCost!.Area);
        Assert.AreEqual("Freight", row.AdditionalCost.CostDetailType);
        Assert.AreEqual("""{"costLines":[]}""", snapshot.SnapshotJson);
    }

    [TestMethod]
    public void SingleCargoDimensionsAndDeliveryAreIndependentOperationalDifferences()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            SnapshotJson = System.Text.Json.JsonSerializer.Serialize(new {
                shipmentMode = "Lcl",
                cargo = new { cargoLinesJson = """[{"lengthCm":100,"widthCm":80,"heightCm":90}]""" },
                inlandServiceLocationsJson = """{"deliveries":[{"address":"Bodega original"}]}"""
            })
        };
        var operation = new OperationsCase { ModalityCode = "LCL",
            OpeningDataJson = """{"shipmentType":"LCL","cargoLengthCm":120,"cargoWidthCm":80,"cargoHeightCm":90,"destinationAddress":"Bodega nueva"}""" };
        var result = OperationsQuoteComparison.Compare(operation, snapshot);
        Assert.AreEqual("CHANGED", result.Rows.Single(x => x.Field == "cargoLengthCm").Status);
        Assert.AreEqual("120 cm", result.Rows.Single(x => x.Field == "cargoLengthCm").Current);
        Assert.AreEqual("MATCH", result.Rows.Single(x => x.Field == "cargoWidthCm").Status);
        Assert.AreEqual("CHANGED", result.Rows.Single(x => x.Field == "destinationAddress").Status);
    }

    [TestMethod]
    public void LegacyInlandPickupIsNotMisrepresentedAsNewAddressInExwReview()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CaseId = Guid.NewGuid(), QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            CommercialRevision = 2,
            SnapshotJson = System.Text.Json.JsonSerializer.Serialize(new {
                shipmentMode = "Fcl", incoterm = "FOB",
                inlandServiceLocationsJson = """{"pickups":[{"address":"Fábrica A"}]}"""
            })
        };
        var operation = new OperationsCase { Id = snapshot.CaseId, SourceQuoteId = snapshot.QuoteId,
            SourceQuoteOptionId = snapshot.AcceptedOptionId, ModalityCode = "FCL",
            OpeningDataJson = """{"incoterm":"EXW","requiresPickup":true,"pickupAddress":"Fábrica A"}""" };
        var result = OperationsQuoteComparison.Compare(operation, snapshot);
        var address = result.Rows.Single(x => x.Field == "pickupAddress");
        Assert.AreEqual("MATCH", address.Status);
        Assert.AreEqual("Fábrica A", address.Quoted);
        var change = result.Differences.Single(x => x.Field == "incoterm");
        Assert.AreEqual("Fábrica A", change.ConfirmedPickupAddress);
        Assert.IsNotNull(OperationsQuoteComparison.CreateExwPickupReview(operation, snapshot, result,
            Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, 6));
    }

}
