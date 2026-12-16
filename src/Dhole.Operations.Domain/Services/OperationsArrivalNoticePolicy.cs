using System.Globalization;
using Dhole.Operations.Domain.Models;
namespace Dhole.Operations.Domain.Services;

public static class OperationsArrivalNoticePolicy
{
    public sealed record Target(Guid? LegId, int? Sequence, DateOnly Eta, DateOnly Due);
    public static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(-6)).DateTime);
    private static Target Make(Guid? id, int? sequence, DateOnly eta) => new(id, sequence, eta, eta.AddDays(-15));
    public static bool IsDue(Target target, DateOnly today) => today >= target.Due && today <= target.Eta;
    public static Target[] Targets(OperationsCase operation, TransitTracking tracking, IReadOnlyCollection<OperationsItineraryLeg> legs)
    {
        var active = legs.Where(l => l.Status != "CANCELLED").ToArray();
        if (active.Length > 0)
            return active.Where(l => l.TransportCode == "MARITIME" && l.Status != "COMPLETED" &&
                l.ActualArrivalAtUtc == null && l.EstimatedArrivalAtUtc.HasValue)
                .Select(l => Make(l.Id, l.Sequence, DateOnly.FromDateTime(l.EstimatedArrivalAtUtc!.Value
                    .ToOffset(TimeSpan.FromMinutes(l.EstimatedArrivalOffsetMinutes ?? 0)).DateTime))).ToArray();
        if (OperationsTransportOwnership.Transport(operation) != "MARITIME" || tracking.LegacyArrivalAt.HasValue) return [];
        if (tracking.LegacyEta.HasValue) return [Make(null, null, Today(tracking.LegacyEta.Value))];
        var data = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        var value = data["eta"]?.ToString();
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return [Make(null, null, date)];
        if (OperationsOriginTransitDuration.Calculate(value, value).Precision == "INSTANT" &&
            DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
            return [Make(null, null, DateOnly.FromDateTime(at.DateTime))];
        return [];
    }
    public static string Key(Guid caseId, Target target, Guid recipient) =>
        $"operations:arrival-notice:{caseId:D}:{target.LegId?.ToString("D") ?? "case"}:{target.Eta:yyyy-MM-dd}:{recipient:D}";
}
