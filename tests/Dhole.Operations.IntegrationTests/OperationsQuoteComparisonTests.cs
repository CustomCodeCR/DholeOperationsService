using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsQuoteComparisonTests
{
    [TestMethod]
    public void AcceptedSnapshotIsIndependentOfOperationalChanges()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CommercialRevision = 2, SnapshotJson = """{"shipmentMode":"Lcl","incoterm":"FOB","route":{"polName":"Miami","poeName":"Moín","podName":"San José"},"cargo":{"weightKg":100,"volumeCbm":1,"packages":5}}"""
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
    public void QuotedWeightIsNotConfirmedActualWeight()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot { SnapshotJson = """{"cargo":{"weightKg":1000}}""" };
        var operation = new OperationsCase { ApertureType = "AUTOMATIC", OpeningDataJson = """{"quotedWeightKg":1000,"weightValue":1000,"weightUnit":"KG"}""" };
        Assert.AreEqual("UNCONFIRMED", OperationsQuoteComparison.Compare(operation, snapshot).Rows.Single(x => x.Field == "weightValue").Status);
        operation.OpeningDataJson = """{"estimatedWeightValue":1000,"estimatedWeightUnit":"KG","actualWeightValue":1150,"actualWeightUnit":"KG","actualWeightKg":1150}""";
        Assert.AreEqual("CHANGED", OperationsQuoteComparison.Compare(operation, snapshot).Rows.Single(x => x.Field == "weightValue").Status);
    }

    [TestMethod]
    public void MissingSnapshotDoesNotBecomeGreen()
    {
        var result = OperationsQuoteComparison.Compare(new OperationsCase(), null);
        Assert.IsFalse(result.HasSnapshot);
        Assert.AreEqual("UNKNOWN", OperationsQuoteComparison.Severity(result, null));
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

}
