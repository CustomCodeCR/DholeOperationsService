namespace Dhole.Operations.Domain.Services;

// A deviation is relative to the persisted plan, not an invented original ETA.
// Use actual arrival when recorded; otherwise use the current estimate.
public static class OperationsTransitMetrics
{
    public static decimal? ArrivalDeviationDays(DateTimeOffset? planned, DateTimeOffset? actual, DateTimeOffset? estimated)
    {
        var observed = actual ?? estimated;
        if (!planned.HasValue || !observed.HasValue) return null;
        return (decimal)(observed.Value - planned.Value).Ticks / TimeSpan.TicksPerDay;
    }
}
