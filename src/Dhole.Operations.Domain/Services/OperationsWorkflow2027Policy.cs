using Dhole.Operations.Domain.Models;
using System.Globalization;

namespace Dhole.Operations.Domain.Services;

public static class OperationsWorkflow2027Policy
{
    public static bool SupportedDestination(string? country) =>
        country is "CR" or "PA" or "GT" or "SV" or "HN" or "NI" or "CO" or "CW";

    public static bool SupportedDestination(string? country, OperationsCase operation) =>
        SupportedDestination(country) || country == "BZ" &&
        OperationsOriginRouting.IsRegionalRoad(operation.ModalityCode, operation.OriginCountryCode, operation.DestinationCountryCode);

    public static bool CanDepart(string status, DateTimeOffset? existingDeparture,
        DateTimeOffset? previousArrival, bool first, bool previousDestinationComplete, DateTimeOffset actual, DateTimeOffset now) =>
        status == "DRAFT" && existingDeparture is null && actual <= now &&
        (first || (previousArrival.HasValue && previousArrival.Value <= actual && previousDestinationComplete));

    public static bool CanArrive(string status, DateTimeOffset? departure, DateTimeOffset? existingArrival,
        DateTimeOffset actual, DateTimeOffset now) =>
        status == "IN_PROGRESS" && existingArrival is null && departure.HasValue && departure.Value <= actual && actual <= now;

    // Shared by the read projection and the write command so the UI cannot
    // offer a departure that the authoritative workflow would reject.
    public static string? DepartureBlockCode(string status, DateTimeOffset? existingDeparture,
        DateTimeOffset? previousArrival, bool first, bool previousDestinationComplete,
        bool originCompleted, DateTimeOffset actual, DateTimeOffset now)
    {
        if (!originCompleted) return "OPERATIONS_ORIGIN_NOT_COMPLETED";
        if (actual > now) return "OPERATIONS_ACTUAL_IN_FUTURE";
        if (status != "DRAFT" || existingDeparture.HasValue) return "OPERATIONS_DEPARTURE_BLOCKED";
        if (!first && !previousArrival.HasValue) return "OPERATIONS_PREVIOUS_ARRIVAL_REQUIRED";
        if (!first && previousArrival!.Value > actual) return "OPERATIONS_ACTUAL_BEFORE_PREVIOUS_ARRIVAL";
        if (!first && !previousDestinationComplete) return "OPERATIONS_PREVIOUS_DESTINATION_REQUIRED";
        return null;
    }

    private static readonly HashSet<string> DateFields = new(StringComparer.Ordinal)
    {
        "DISCHARGE_DATE", "PLANNED_WAREHOUSE_ENTRY", "ACTUAL_WAREHOUSE_ENTRY", "ESTIMATED_DECONSOLIDATION",
        "ACTUAL_DECONSOLIDATION", "FREE_DAYS_START", "PLANNED_EQUIPMENT_RETURN", "ACTUAL_EQUIPMENT_RETURN",
        "CUSTOMS_SUBMISSION_DATE", "CUSTOMS_RELEASE_DATE", "PLANNED_PICKUP", "ACTUAL_PICKUP",
        "PLANNED_DELIVERY", "ACTUAL_DELIVERY"
    };

    private static bool ValidValue(string code, string? value)
    {
        if (value is null || value.Length > 2000) return false;
        if (string.IsNullOrWhiteSpace(value) || !DateFields.Contains(code)) return true;
        return DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

    public static bool ValidDraftFields(string[] required, IReadOnlyDictionary<string, string>? fields) =>
        required.Length is > 0 and <= 50 && required.Distinct(StringComparer.Ordinal).Count() == required.Length &&
        fields is not null && fields.Count <= required.Length &&
        fields.Keys.All(k => required.Contains(k, StringComparer.Ordinal)) &&
        fields.All(x => ValidValue(x.Key, x.Value));

    public static bool ValidProfileFields(string[] required, IReadOnlyDictionary<string, string>? fields) =>
        required.Length is > 0 and <= 50 && required.Distinct(StringComparer.Ordinal).Count() == required.Length &&
        fields is not null && required.ToHashSet(StringComparer.Ordinal).SetEquals(fields.Keys) &&
        fields.All(x => !string.IsNullOrWhiteSpace(x.Value) && ValidValue(x.Key, x.Value));
}
