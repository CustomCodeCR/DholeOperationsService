using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;
[TestClass]
public sealed class OperationsPolCorrectionPostgresTests
{
    [TestMethod]
    public async Task VerifiedSameCountryCorrectionPreservesDepartedLegAndExistingCommercialData()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var actor = Guid.NewGuid();
        var oldPol = Guid.NewGuid(); var newPol = Guid.NewGuid(); var poe = Guid.NewGuid();
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            CreatedBy = actor, Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA",
            ModalityCode = "FCL", OriginCountryCode = "CN", DestinationCountryCode = "CR", Status = "ACTIVE",
            OpeningDataJson = JsonSerializer.Serialize(new { pol = "Shanghai, China", polCatalogId = oldPol, polTerminalType = "CY",
                poe = "Limón, Costa Rica", poeCatalogId = poe, mblNumber = "MBL-REAL-QA", etm = "2026-12-01",
                shipmentType = "FCL", transportType = "MARITIME", originCountryCode = "CN", destinationCountryCode = "CR" }) };
        var origin = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "COMPLETED" };
        var transit = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "TRANSITO", Status = "IN_PROGRESS" };
        var departure = DateTimeOffset.UtcNow.AddDays(-2);
        var originalLeg = new OperationsItineraryLeg { CaseId = operation.Id, PlanRequestId = Guid.NewGuid(), Sequence = 1,
            FromLocationId = oldPol, FromLabel = "Shanghai, China", FromCountryCode = "CN",
            ToLocationId = poe, ToLabel = "Limón, Costa Rica", ToCountryCode = "CR",
            TransportCode = "MARITIME", TransitStageId = transit.Id, Status = "IN_PROGRESS",
            ActualDepartureAtUtc = departure, CreatedBy = actor, CreatedAtUtc = departure };
        db.AddRange(operation, origin, transit, originalLeg); await db.SaveChangesAsync();
        var beforeVersion = operation.Version;
        var reason = "Rectificación documental del puerto de salida";
        Assert.IsNotNull(await OperationsPolCorrection.ApplyAsync(db, operation, origin, actor, newPol, "POL-QA", "Qingdao, China",
            "US", "CY", reason, default));
        Assert.AreEqual(oldPol, originalLeg.FromLocationId);
        Assert.IsNull(await OperationsPolCorrection.ApplyAsync(db, operation, origin, actor, newPol, "POL-QA", "Qingdao, China",
            "CN", "CY", reason, default));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var updated = await db.Cases.SingleAsync(c => c.Id == operation.Id);
        var leg = await db.ItineraryLegs.SingleAsync(l => l.Id == originalLeg.Id);
        var data = OperationsCargoMeasurements.Parse(updated.OpeningDataJson);
        Assert.AreEqual(newPol.ToString("D"), data["polCatalogId"]?.ToString());
        Assert.AreEqual("Qingdao, China", data["pol"]?.ToString());
        Assert.AreEqual(poe.ToString("D"), data["poeCatalogId"]?.ToString());
        Assert.AreEqual("MBL-REAL-QA", data["mblNumber"]?.ToString());
        Assert.AreEqual("2026-12-01", data["etm"]?.ToString());
        Assert.AreEqual(departure.UtcDateTime.Ticks / 10, leg.ActualDepartureAtUtc!.Value.UtcDateTime.Ticks / 10);
        Assert.AreEqual(newPol, leg.FromLocationId);
        Assert.AreEqual(poe, leg.ToLocationId);
        Assert.AreEqual("IN_PROGRESS", leg.Status);
        Assert.AreEqual(beforeVersion + 1, updated.Version);
        Assert.AreEqual("COMPLETED", (await db.CaseStages.SingleAsync(s => s.Id == origin.Id)).Status);
        Assert.IsTrue(await db.CaseAuditEntries.AnyAsync(a => a.CaseId == operation.Id && a.ActionCode == "operations.origin.pol.corrected"));
        await tx.RollbackAsync();
    }
}
