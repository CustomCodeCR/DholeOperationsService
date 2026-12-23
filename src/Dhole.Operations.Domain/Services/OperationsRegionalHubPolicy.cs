using Dhole.Operations.Domain.Models;
namespace Dhole.Operations.Domain.Services;

/// <summary>Explicit intermediate operations for LCL three-leg and LTL two-leg
/// regional routes. Incomplete/ambiguous routes cannot acquire hub ownership.</summary>
public static class OperationsRegionalHubPolicy
{
    public static bool IsRoute(IReadOnlyList<OperationsItineraryLeg> legs, string? shipment)
    {
        if (legs.Count is < 2 or > 3 || shipment is not ("LCL" or "LTL")) return false;
        var first=legs[0]; var last=legs[^1];
        if (!OperationsDestinationCommonPolicy.RegionalCountry(last.ToCountryCode) || last.ToCountryCode == "CR") return false;
        var expected = shipment == "LCL" && first.FromCountryCode != "PA" ?
            new[] { first.FromCountryCode, "PA", "CR", last.ToCountryCode } :
            shipment == "LTL" && first.FromCountryCode == "PA" ? new[] { "PA", "CR", last.ToCountryCode } : null;
        if (expected is null || legs.Count != expected.Length-1) return false;
        var receivers = new HashSet<Guid>();
        var services = new HashSet<Guid>();
        for (var i=0;i<legs.Count;i++)
        {
            var leg=legs[i]; var final=i==legs.Count-1;
            if (leg.Status=="CANCELLED" || leg.Sequence!=i+1 || leg.CaseId!=first.CaseId || leg.TransitStageId!=first.TransitStageId ||
                leg.TransitStageId==Guid.Empty || leg.FromLocationId==Guid.Empty || leg.ToLocationId==Guid.Empty ||
                leg.FromLocationId==leg.ToLocationId || (i>0 && legs[i-1].ToLocationId!=leg.FromLocationId) ||
                leg.FromCountryCode!=expected[i] || leg.ToCountryCode!=expected[i+1] ||
                leg.TransportCode!=(i==0 && shipment=="LCL" ? "MARITIME":"ROAD") ||
                leg.DestinationKind!=(final?"FINAL":"ENTRY_TRANSFER") ||
                leg.DestinationStageId is not Guid receiver || receiver==Guid.Empty || receiver==first.TransitStageId || !receivers.Add(receiver) ||
                (!final && (leg.DestinationServiceLineId is not Guid service || service==Guid.Empty || !services.Add(service)))) return false;
        }
        return true;
    }

    public static string? Shipment(IReadOnlyList<OperationsItineraryLeg> legs) =>
        IsRoute(legs,"LCL") ? "LCL" : IsRoute(legs,"LTL") ? "LTL" : null;
    public static Guid OwnerStageId(OperationsItineraryLeg leg, IReadOnlyList<OperationsItineraryLeg> legs, DateTimeOffset now)
    {
        var previous=legs.FirstOrDefault(l=>l.Sequence==leg.Sequence-1);
        return previous != null && leg.Sequence>1 && OperationsPanamaHandoffPolicy.Arrived(previous,now)
            ? previous.DestinationStageId!.Value : leg.TransitStageId;
    }
    public static string OwnerDepartment(OperationsItineraryLeg leg, IReadOnlyList<OperationsItineraryLeg> legs, DateTimeOffset now) =>
        OwnerStageId(leg,legs,now)==leg.TransitStageId ? "TRANSITO" : OperationsItineraryPolicy.DestinationDepartment(leg.FromCountryCode);
}
