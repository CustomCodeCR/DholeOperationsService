using System.Globalization;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

public static class OperationsConsolidationSchedulePolicy
{
    public static bool ValidDates(DateOnly? cutoff, DateOnly? etd) =>
        etd.HasValue && (!cutoff.HasValue || cutoff.Value <= etd.Value);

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
        if (Guid.TryParse(data["sharedScheduleAppliedId"]?.ToString(), out var appliedId) && appliedId == id &&
            long.TryParse(data["sharedScheduleAppliedVersion"]?.ToString(), out var applied) && applied >= schedule.Version) return false;
        data["sharedScheduleAppliedId"] = id.ToString("D");
        data["sharedScheduleAppliedVersion"] = schedule.Version;
        data["consolidationReference"] = schedule.Name;
        if (schedule.Cutoff.HasValue) data["consolidationCutoffDate"] = schedule.Cutoff.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        else data["consolidationCutoffDate"] = null;
        if (schedule.Etd.HasValue) data["etm"] = schedule.Etd.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        operation.OpeningDataJson = data.ToJsonString();
        return true;
    }
}
