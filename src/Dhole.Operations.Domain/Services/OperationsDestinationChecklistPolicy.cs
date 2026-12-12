using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>Stage-specific current facts. A POE alone never creates destination work.</summary>
public static class OperationsDestinationChecklistPolicy
{
    public const string Arrival = "DES-02";
    public static bool AutomaticOnly(string? code) => code == Arrival;

    public static OperationsChecklistPolicy.Rule[] Rules(Guid stageId, string department, IEnumerable<OperationsItineraryLeg> legs)
    {
        if (OperationsItineraryPolicy.DestinationCountry(department) is not { } country ||
            !Scoped(stageId, country, legs).Any()) return [];
        return [new(Arrival, "DES-02 · Confirmar arribo efectivo")];
    }

    private static IEnumerable<OperationsItineraryLeg> Scoped(Guid stageId, string country, IEnumerable<OperationsItineraryLeg> legs) =>
        legs.Where(l => l.DestinationStageId == stageId && l.ToCountryCode == country &&
            l.Status != "CANCELLED" && (l.DestinationKind == "FINAL" ||
                l.DestinationKind == "ENTRY_TRANSFER" && l.DestinationServiceLineId.HasValue));

    public static bool ArrivalConfirmed(Guid stageId, string department, IEnumerable<OperationsItineraryLeg> legs, DateTimeOffset now)
    {
        if (OperationsItineraryPolicy.DestinationCountry(department) is not { } country) return false;
        var scoped = Scoped(stageId, country, legs).ToArray();
        return scoped.Length > 0 && scoped.All(l => l.Status == "COMPLETED" && l.ActualArrivalAtUtc.HasValue &&
            l.ActualDepartureAtUtc.HasValue && l.ActualDepartureAtUtc.Value <= l.ActualArrivalAtUtc.Value &&
            l.ActualArrivalAtUtc.Value <= now);
    }
}
