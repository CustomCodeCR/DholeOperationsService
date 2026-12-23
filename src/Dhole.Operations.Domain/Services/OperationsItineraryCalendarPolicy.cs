using System.Globalization;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

// Estimates are calendar dates. UTC midnight is a compatibility encoding only;
// historical offsets are used to recover the original calendar day.
public static class OperationsItineraryCalendarPolicy
{
    public static DateOnly? Date(DateTimeOffset? value, short? offset) =>
        value.HasValue ? DateOnly.FromDateTime(value.Value.ToUniversalTime().AddMinutes(offset ?? 0).DateTime) : null;

    public static DateOnly? Date(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 10) return null;
        if (value.Length != 10 && (value[10] != 'T' || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _))) return null;
        return DateOnly.TryParseExact(value[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null;
    }

    public static string? Text(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static DateTimeOffset? Encode(DateOnly? date) => date.HasValue
        ? new DateTimeOffset(date.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;

    public static (OperationsItineraryLeg? Departure, OperationsItineraryLeg? Arrival) OriginLegs(
        JsonObject opening, IEnumerable<OperationsItineraryLeg> legs)
    {
        var ordered = legs.Where(l => l.Status != "CANCELLED").OrderBy(l => l.Sequence).ToArray();
        if (ordered.Length == 0) return (null, null);
        var first = ordered[0];
        // Origin's arrival is at POE (the first international entry), not at
        // the last inland delivery. Never copy these dates to unrelated legs.
        var arrival = Guid.TryParse(opening["poeCatalogId"]?.ToString(), out var poe)
            ? ordered.FirstOrDefault(l => l.ToLocationId == poe)
            : ordered.Length == 1 ? first : null;
        return (first, arrival);
    }

    public static bool Valid(DateOnly? etd, DateOnly? eta) => !etd.HasValue || !eta.HasValue || etd.Value <= eta.Value;

    public static bool SetDeparture(OperationsItineraryLeg leg, DateOnly? value, string source)
    {
        if (Date(leg.EstimatedDepartureAtUtc, leg.EstimatedDepartureOffsetMinutes) == value) return false;
        leg.EstimatedDepartureAtUtc = Encode(value);
        leg.EstimatedDepartureOffsetMinutes = value.HasValue ? (short)0 : null;
        leg.EstimatedDepartureSource = value.HasValue ? source : null;
        return true;
    }
    public static bool SetArrival(OperationsItineraryLeg leg, DateOnly? value, string source)
    {
        if (Date(leg.EstimatedArrivalAtUtc, leg.EstimatedArrivalOffsetMinutes) == value) return false;
        leg.EstimatedArrivalAtUtc = Encode(value);
        leg.EstimatedArrivalOffsetMinutes = value.HasValue ? (short)0 : null;
        leg.EstimatedArrivalSource = value.HasValue ? source : null;
        return true;
    }

    // Populate missing estimates on new plans or detached read projections.
    // Never replace an existing estimate or a completed movement.
    public static void SeedMissing(JsonObject opening, IEnumerable<OperationsItineraryLeg> legs)
    {
        var (departure, arrival) = OriginLegs(opening, legs);
        if (departure is not null && departure.Status != "COMPLETED" && !departure.EstimatedDepartureAtUtc.HasValue &&
            Valid(Date(opening["etm"]?.ToString()), Date(departure.EstimatedArrivalAtUtc, departure.EstimatedArrivalOffsetMinutes)))
            SetDeparture(departure, Date(opening["etm"]?.ToString()), "ORIGIN");
        if (arrival is not null && arrival.Status != "COMPLETED" && !arrival.EstimatedArrivalAtUtc.HasValue &&
            Valid(Date(arrival.EstimatedDepartureAtUtc, arrival.EstimatedDepartureOffsetMinutes), Date(opening["eta"]?.ToString())))
            SetArrival(arrival, Date(opening["eta"]?.ToString()), "ORIGIN");
    }

    public static void ProjectOrigin(JsonObject opening, IEnumerable<OperationsItineraryLeg> legs)
    {
        var (departure, arrival) = OriginLegs(opening, legs);
        if (departure?.EstimatedDepartureAtUtc is not null)
            opening["etm"] = Text(Date(departure.EstimatedDepartureAtUtc, departure.EstimatedDepartureOffsetMinutes));
        if (arrival?.EstimatedArrivalAtUtc is not null)
            opening["eta"] = Text(Date(arrival.EstimatedArrivalAtUtc, arrival.EstimatedArrivalOffsetMinutes));
    }
}
