using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

public static class OperationsItineraryAirlines
{
    public const string StorageKey = "airlinesByLeg";

    public static bool UsesOrigin(OperationsItineraryLeg leg, JsonObject opening, IReadOnlyCollection<OperationsItineraryLeg> legs)
    {
        if (leg.TransportCode != "AIR" ||
            OperationsOriginTransport.Normalize(opening["transportType"]?.ToString(), opening["shipmentType"]?.ToString()) != "AIR")
            return false;
        var (departure, arrival) = OperationsItineraryCalendarPolicy.OriginLegs(opening, legs);
        return departure?.Id == leg.Id && arrival?.Id == leg.Id;
    }

    public static JsonObject? Read(OperationsItineraryLeg leg, JsonObject opening, IReadOnlyCollection<OperationsItineraryLeg> legs)
    {
        if (leg.TransportCode != "AIR") return null;
        return UsesOrigin(leg, opening, legs)
            ? new JsonObject { ["airlineId"] = opening["airlineId"]?.DeepClone(), ["airline"] = opening["airline"]?.DeepClone() }
            : (opening[StorageKey] as JsonObject)?[leg.Id.ToString("D")] as JsonObject;
    }

    public static void Apply(OperationsItineraryLeg leg, JsonObject opening, IReadOnlyCollection<OperationsItineraryLeg> legs, JsonObject selection)
    {
        if (UsesOrigin(leg, opening, legs))
        {
            opening["airlineId"] = selection["airlineId"]?.DeepClone();
            opening["airline"] = selection["airline"]?.DeepClone();
            return;
        }
        var selections = opening[StorageKey] as JsonObject ?? new JsonObject();
        if (selection["airlineId"] is null) selections.Remove(leg.Id.ToString("D"));
        else selections[leg.Id.ToString("D")] = selection;
        if (selections.Count == 0) opening.Remove(StorageKey);
        else if (selections.Parent is null) opening[StorageKey] = selections;
    }
}
