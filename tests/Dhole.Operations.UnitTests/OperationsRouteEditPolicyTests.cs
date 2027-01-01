using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsRouteEditPolicyTests
{
    [TestMethod]
    public void VerifiedOriginAndFinalReplaceStaleCountriesWithoutChangingIdtra()
    {
        var operation = new OperationsCase { Idtra = "IDTRA13091", OriginCountryCode = "US", DestinationCountryCode = "CR", SourceQuoteId = Guid.NewGuid() };
        var id = operation.Id;
        var quote = operation.SourceQuoteId;
        var opening = new JsonObject { ["pod"] = "San Jose" };
        OperationsRouteEditPolicy.ApplyVerifiedCountries(operation, opening,
            new Dictionary<string, string> { ["pol"] = "MX", ["poe"] = "PA", ["pod"] = "GT" });
        Assert.AreEqual("MX", operation.OriginCountryCode);
        Assert.AreEqual("GT", operation.DestinationCountryCode);
        Assert.AreEqual("PA", opening["entryCountryCode"]?.ToString());
        Assert.AreEqual("GT", opening["destinationCountryCode"]?.ToString());
        Assert.AreEqual("IDTRA13091", operation.Idtra);
        Assert.AreEqual(id, operation.Id);
        Assert.AreEqual(quote, operation.SourceQuoteId);
    }

    [TestMethod]
    public void RoadEntryChangePreservesSeparateFinalDestination()
    {
        var operation = new OperationsCase { OriginCountryCode = "MX", DestinationCountryCode = "CR" };
        var podId = Guid.NewGuid().ToString();
        var opening = new JsonObject { ["pod"] = "San Jose", ["podCatalogId"] = podId };
        OperationsRouteEditPolicy.ApplyVerifiedCountries(operation, opening,
            new Dictionary<string, string> { ["poe"] = "PA" });
        Assert.AreEqual("CR", operation.DestinationCountryCode);
        Assert.AreEqual(podId, opening["podCatalogId"]?.ToString());
        Assert.AreEqual("PA", opening["entryCountryCode"]?.ToString());
    }

    [TestMethod]
    public void RoadWithoutPodUsesVerifiedEntryForDestination()
    {
        var operation = new OperationsCase { DestinationCountryCode = "CR" };
        OperationsRouteEditPolicy.ApplyVerifiedCountries(operation, new JsonObject(),
            new Dictionary<string, string> { ["poe"] = "GT" });
        Assert.AreEqual("GT", operation.DestinationCountryCode);
    }

    [TestMethod]
    public void AirEntryChangePreservesSeparateFinalDestination()
    {
        var operation = new OperationsCase { DestinationCountryCode = "CR" };
        var opening = new JsonObject { ["pod"] = "San Jose", ["podCatalogId"] = Guid.NewGuid().ToString() };
        OperationsRouteEditPolicy.ApplyVerifiedCountries(operation, opening,
            new Dictionary<string, string> { ["poe"] = "PA" });
        Assert.AreEqual("CR", operation.DestinationCountryCode);
        Assert.AreEqual("San Jose", opening["pod"]?.ToString());
        Assert.IsNotNull(opening["podCatalogId"]);
    }

    [TestMethod]
    public void ChangingOriginWithoutFinalLeavesDestinationIntact()
    {
        var operation = new OperationsCase { OriginCountryCode = "US", DestinationCountryCode = "CR" };
        var opening = new JsonObject();
        OperationsRouteEditPolicy.ApplyVerifiedCountries(operation, opening,
            new Dictionary<string, string> { ["pol"] = "MX" });
        Assert.AreEqual("MX", operation.OriginCountryCode);
        Assert.AreEqual("CR", operation.DestinationCountryCode);
    }
    [TestMethod]
    public void CompletedOriginNeverReturnsToPendingAssignmentAfterGeneralRouteCorrection()
    {
        var stage = new OperationsCaseStage { DepartmentCode = "COORDINACION_ORIGEN", Status = "COMPLETED" };
        Assert.IsFalse(OperationsRouteEditPolicy.CanReassignOriginStage(stage));
        stage.Status = "SKIPPED";
        Assert.IsFalse(OperationsRouteEditPolicy.CanReassignOriginStage(stage));
        stage.Status = "IN_PROGRESS";
        Assert.IsTrue(OperationsRouteEditPolicy.CanReassignOriginStage(stage));
    }
}
