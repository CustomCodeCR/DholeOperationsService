using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsTransitMetricsTests
{
    [TestMethod]
    public void ArrivalDeviationUsesActualBeforeEstimateAndPreservesMissingBaseline()
    {
        var planned = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        Assert.AreEqual(0.5m, OperationsTransitMetrics.ArrivalDeviationDays(planned, null, planned.AddHours(12))!.Value);
        Assert.AreEqual(-1m, OperationsTransitMetrics.ArrivalDeviationDays(planned, planned.AddDays(-1), planned.AddHours(12))!.Value);
        Assert.IsNull(OperationsTransitMetrics.ArrivalDeviationDays(null, planned, planned));
        Assert.IsNull(OperationsTransitMetrics.ArrivalDeviationDays(planned, null, null));
    }

    [TestMethod]
    public void ActualDurationDoesNotInventMissingOrInvalidDates()
    {
        Assert.AreEqual("PENDING", OperationsOriginTransitDuration.Calculate(null, "2026-12-10T12:00:00Z").State);
        Assert.AreEqual("INVALID", OperationsOriginTransitDuration.Calculate("2026-12-11T12:00:00Z", "2026-12-10T12:00:00Z").State);
        Assert.AreEqual(1.5m, OperationsOriginTransitDuration.Calculate("2026-12-10T00:00:00Z", "2026-12-11T12:00:00Z").Days!.Value);
    }
}
