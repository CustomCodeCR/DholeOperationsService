using System.Globalization;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

public static class OperationsConsolidationSchedulePolicy
{
    public static bool ValidDates(DateOnly? cutoff, DateOnly? etd) =>
        etd.HasValue && (!cutoff.HasValue || cutoff.Value <= etd.Value);

    // The itinerary is authoritative; never use a user-entered number or name as identity.
    public static bool CanLink(OperationsConsolidationSchedule schedule, string modality, Guid companyId) =>
        schedule.Active && schedule.Modality == modality && modality is "LCL" or "LTL" &&
        (schedule.Source == "PRICING" && modality == "LCL" ||
         schedule.Source == "OPERATIONS" && schedule.CompanyId == companyId);

    // A road leg of a shared LCL itinerary requires its own LTL schedule.
    public static string? LegScheduleModality(string? shipment, OperationsItineraryLeg leg) =>
        shipment is "LCL" or "LTL" ? leg.TransportCode switch
        {
            "MARITIME" when shipment == "LCL" => "LCL",
            "ROAD" => "LTL",
            _ => null
        } : null;

    public static bool CanLinkLeg(OperationsConsolidationSchedule schedule, OperationsCase operation,
        string? shipment, OperationsItineraryLeg leg)
    {
        var mode = LegScheduleModality(shipment, leg);
        return mode is not null && CanLink(schedule, mode, operation.CompanyId) &&
            operation.Id == leg.CaseId && leg.Status == "DRAFT" &&
            !leg.ActualDepartureAtUtc.HasValue && !leg.ActualArrivalAtUtc.HasValue &&
            !string.IsNullOrWhiteSpace(schedule.Name) && schedule.Name.Length <= 200 &&
            MatchesEndpoint(schedule.Origin, leg.FromLabel, leg.FromCountryCode) &&
            MatchesEndpoint(schedule.Destination, leg.ToLabel, leg.ToCountryCode);
    }

    public static bool MatchesEndpoint(string? endpoint, string label, string country)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return false;
        var value = endpoint.Trim();
        if (string.Equals(value, label.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        // A country-level schedule may serve the verified country. Do not equate
        // two different terminal labels just because their countries match.
        return !value.Contains(',') &&
            (OperationsOriginRouting.Country(value, null) ?? OperationsOriginRouting.Country(null, "country, " + value)) == country;
    }

    public static void ClearLink(JsonObject data)
    {
        foreach (var key in new[] { "consolidationId", "consolidationNumber", "consolidationReference",
                     "sharedItineraryId", "sharedScheduleAppliedId", "sharedScheduleAppliedVersion", "consolidationCutoffDate", "sharedScheduleCargoCutoffAt", "sharedScheduleDocumentCutoffAt" })
            data[key] = null;
    }

    public static void Link(JsonObject data, OperationsConsolidationSchedule schedule)
    {
        var samePricing = schedule.Source == "PRICING" &&
            Guid.TryParse(data["consolidationId"]?.ToString(), out var oldId) && oldId == schedule.Id;
        var previousNumber = samePricing ? data["consolidationNumber"]?.DeepClone() : null;
        ClearLink(data);
        data["consolidationType"] = "OWN";
        data["externalConsolidationReference"] = null;
        if (schedule.Source == "PRICING")
        {
            data["consolidationId"] = schedule.Id.ToString("D");
            data["consolidationNumber"] = previousNumber;
        }
        else data["sharedItineraryId"] = schedule.Id.ToString("D");
        WriteScheduleFields(data, schedule);
    }

    private static void WriteScheduleFields(JsonObject data, OperationsConsolidationSchedule schedule)
    {
        data["sharedScheduleAppliedId"] = schedule.Id.ToString("D");
        data["sharedScheduleAppliedVersion"] = schedule.Version;
        data["consolidationReference"] = schedule.Name;
        data["consolidationCutoffDate"] = schedule.Cutoff?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        data["sharedScheduleCargoCutoffAt"] = schedule.CargoCutoffAt;
        data["sharedScheduleDocumentCutoffAt"] = schedule.DocumentCutoffAt;
        if (schedule.Etd.HasValue) data["etm"] = schedule.Etd.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    // Shared dates are calendar dates, not UTC instants. Never overwrite actual departure,
    // arrival, or the immutable accepted commercial snapshot.
    public static bool Apply(OperationsCase operation, OperationsConsolidationSchedule schedule)
    {
        if (operation.Status is "COMPLETED" or "CANCELLED" || !schedule.Active ||
            operation.ModalityCode != schedule.Modality ||
            (schedule.CompanyId.HasValue && schedule.CompanyId != operation.CompanyId)) return false;
        var data = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        var identity = data[schedule.Source == "PRICING" ? "consolidationId" : "sharedItineraryId"]?.ToString();
        if (!Guid.TryParse(identity, out var id) || id != schedule.Id) return false;
        var cutoff = schedule.Cutoff?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var etd = schedule.Etd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (Guid.TryParse(data["sharedScheduleAppliedId"]?.ToString(), out var appliedId) && appliedId == id &&
            long.TryParse(data["sharedScheduleAppliedVersion"]?.ToString(), out var applied))
        {
            if (applied > schedule.Version) return false;
            if (applied == schedule.Version && data["consolidationReference"]?.ToString() == schedule.Name &&
                data["consolidationCutoffDate"]?.ToString() == cutoff &&
                data["sharedScheduleCargoCutoffAt"]?.ToString() == schedule.CargoCutoffAt &&
                data["sharedScheduleDocumentCutoffAt"]?.ToString() == schedule.DocumentCutoffAt &&
                (etd is null || data["etm"]?.ToString() == etd)) return false;
        }
        WriteScheduleFields(data, schedule);
        operation.OpeningDataJson = data.ToJsonString();
        return true;
    }
}
