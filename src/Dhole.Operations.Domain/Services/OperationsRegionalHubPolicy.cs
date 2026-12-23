using Dhole.Operations.Domain.Models;
namespace Dhole.Operations.Domain.Services;
public static class OperationsRegionalHubPolicy
{
    public static bool IsRoute(IReadOnlyList<OperationsItineraryLeg> legs, string? shipment) => false;
    public static Guid OwnerStageId(OperationsItineraryLeg leg, IReadOnlyList<OperationsItineraryLeg> legs, DateTimeOffset now) => leg.TransitStageId;
    public static string OwnerDepartment(OperationsItineraryLeg leg, IReadOnlyList<OperationsItineraryLeg> legs, DateTimeOffset now) => "TRANSITO";
}
