using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Corrects an attested same-country POL reference; never rewrites actual
/// movement timestamps, accepted quote data, handoff records, or stage assignments.
/// Caller must authorize the correction and verify the new catalog identity.</summary>
public static class OperationsPolCorrection
{
    internal const string AuditAction = "operations.origin.pol.corrected";

    public static async Task<string?> ApplyAsync(OperationsDbContext db, OperationsCase operation, OperationsCaseStage origin,
        Guid actor, Guid polId, string code, string label, string country, string terminal, string reason, CancellationToken ct)
    {
        if (actor == Guid.Empty || polId == Guid.Empty || string.IsNullOrWhiteSpace(code) || code.Length > 200 ||
            string.IsNullOrWhiteSpace(label) || label.Length > 250 || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000 ||
            operation.Status is "CANCELLED" or "COMPLETED" or "CLOSED" || origin.CaseId != operation.Id ||
            origin.DepartmentCode != "COORDINACION_ORIGEN")
            return "OPERATIONS_POL_CORRECTION_INVALID";
        if (!OperationsItineraryPolicy.Country(country) || operation.OriginCountryCode != country)
            return "OPERATIONS_POL_CORRECTION_COUNTRY_MISMATCH";
        var raw = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        var shared = OperationsOriginDetails.ReadShared(raw);
        var transport = OperationsOriginTransport.Normalize(shared["transportType"]?.ToString(), operation.ModalityCode);
        if (OperationsOriginTransport.Terminal(transport) != terminal) return "OPERATIONS_POL_CORRECTION_TRANSPORT_MISMATCH";
        var oldId = Guid.TryParse(raw["polCatalogId"]?.ToString(), out var parsed) ? parsed : (Guid?)null;
        var oldLabel = raw["pol"]?.ToString();
        if (oldId == polId && oldLabel == label.Trim() && raw["polCatalogCode"]?.ToString() == code.Trim()) return null;
        foreach (var anchor in new[] { "poeCatalogId", "podCatalogId" })
            if (Guid.TryParse(raw[anchor]?.ToString(), out var other) && other == polId)
                return "OPERATIONS_POL_CORRECTION_ROUTE_CONFLICT";
        var legs = await db.ItineraryLegs.Where(l => l.CaseId == operation.Id && l.Status != "CANCELLED")
            .OrderBy(l => l.Sequence).ToArrayAsync(ct);
        var first = legs.FirstOrDefault();
        if (first != null && (first.Sequence != 1 || first.FromCountryCode != country || first.ToLocationId == polId ||
            (first.FromLocationId != oldId && !string.Equals(first.FromLabel, oldLabel, StringComparison.OrdinalIgnoreCase)) ||
            legs.Skip(1).Any(l => l.FromLocationId == first.FromLocationId || l.ToLocationId == first.FromLocationId ||
                l.FromLocationId == polId || l.ToLocationId == polId)))
            return "OPERATIONS_POL_CORRECTION_ROUTE_CONFLICT";
        // Retain actual shared or per-leg consolidation identities. A different terminal
        // cannot silently invalidate a real schedule: it must be reviewed separately.
        var scheduleIds = new HashSet<Guid>();
        foreach (var key in new[] { "consolidationId", "sharedItineraryId" })
            if (Guid.TryParse(shared[key]?.ToString(), out var id) && id != Guid.Empty) scheduleIds.Add(id);
        if (first?.ConsolidationScheduleId is Guid legSchedule) scheduleIds.Add(legSchedule);
        if (scheduleIds.Count > 0)
        {
            var rows = await db.ConsolidationSchedules.AsNoTracking().Where(s => scheduleIds.Contains(s.Id)).ToArrayAsync(ct);
            if (rows.Length != scheduleIds.Count || rows.Any(s =>
                (s.Source != "PRICING" && s.CompanyId != operation.CompanyId) ||
                !OperationsConsolidationSchedulePolicy.MatchesEndpoint(s.Origin, label, country)))
                return "OPERATIONS_HUB_CONSOLIDATION_REVIEW_REQUIRED";
        }
        var before = new { id = oldId, label = oldLabel, code = raw["polCatalogCode"]?.ToString(), country,
            legId = first?.Id, legFromId = first?.FromLocationId, legFromLabel = first?.FromLabel,
            actualDepartureAtUtc = first?.ActualDepartureAtUtc, actualArrivalAtUtc = first?.ActualArrivalAtUtc };
        raw["pol"] = label.Trim(); raw["polCatalogId"] = polId.ToString("D"); raw["polCatalogCode"] = code.Trim();
        raw["polCountryCode"] = country; raw["polTerminalType"] = terminal;
        operation.OpeningDataJson = raw.ToJsonString();
        if (first != null)
        {
            first.FromLocationId = polId; first.FromLabel = label.Trim(); first.Version++;
        }
        operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, operation.Id, origin.Id, actor, AuditAction, before,
            new { id = polId, label = label.Trim(), code = code.Trim(), country, reason = reason.Trim(), legId = first?.Id,
                actualDepartureAtUtc = first?.ActualDepartureAtUtc, actualArrivalAtUtc = first?.ActualArrivalAtUtc, operation.Version });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, stageId = origin.Id, version = operation.Version })));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.itinerary.changed.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version, legId = first?.Id })));
        return null;
    }
}
