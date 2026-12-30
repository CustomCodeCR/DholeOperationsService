using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>Revalidate the existing topology against confirmed new anchors while retaining stable leg IDs
/// and historical actuals; non-equivalent topology must be edited explicitly.</summary>
internal static class OperationsItineraryRouteEdit
{
    internal static async Task<string?> ApplyAsync(OperationsDbContext db, OperationsCase operation, JsonObject previous,
        string oldTransport, string newTransport, Guid actor, OperationsItineraryCatalog catalog,
        string authorization, CancellationToken ct, bool routed = false)
    {
        var next = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        var legs = await db.ItineraryLegs.Where(l => l.CaseId == operation.Id && l.Status != "CANCELLED")
            .OrderBy(l => l.Sequence).ToArrayAsync(ct);
        if (legs.Length == 0) return null;
        async Task<string?> SupersedeUnexecutedAsync(string reason)
        {
            if (!legs.All(OperationsItineraryEditPolicy.CanSupersedeDraft)) return reason;
            var originDeparted = await (from origin in db.CaseStages.AsNoTracking()
                join progress in db.OriginProgress.AsNoTracking() on origin.Id equals progress.CaseStageId
                where origin.CaseId == operation.Id && origin.DepartmentCode == "COORDINACION_ORIGEN" &&
                    progress.ActualDepartureAtUtc != null
                select progress.Id).AnyAsync(ct);
            if (originDeparted) return reason;
            foreach (var leg in legs)
            {
                leg.Status = "CANCELLED"; leg.Version++;
                OperationsAuditWriter.Case(db, operation.Id, leg.TransitStageId, actor, "operations.itinerary.draft.superseded",
                    new { leg.Id, leg.PlanRequestId, leg.Sequence, status = "DRAFT" }, new { leg.Status, leg.Version, reason });
            }
            var stages = routed ? Array.Empty<OperationsCaseStage>() :
                await db.CaseStages.Where(s => s.CaseId == operation.Id).ToArrayAsync(ct);
            var retired = stages.Where(s => s.Status is ("WAITING_ARRIVAL" or "PENDING") &&
                (s.DepartmentCode == "TRANSITO" && newTransport is ("ROAD" or "AIR") ||
                OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode) is string country &&
                legs.Any(l => l.DestinationStageId == s.Id) && country != operation.DestinationCountryCode &&
                !OperationsDestinationCommonPolicy.LocalExport(operation, country)));
            foreach (var stage in retired)
            {
                stage.Status = "SKIPPED"; stage.Version++;
                foreach (var assignment in await db.StageAssignments.Where(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null).ToArrayAsync(ct))
                    assignment.ReleasedAtUtc = DateTimeOffset.UtcNow;
                OperationsAuditWriter.Case(db, operation.Id, stage.Id, actor, "operations.itinerary.stage.superseded",
                    null, new { stage.DepartmentCode, reason });
            }
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.itinerary.changed.v1",
                JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version + 1, replanRequired = true })));
            return null;
        }
        Guid? Anchor(JsonObject data, string role) => Guid.TryParse(data[role + "CatalogId"]?.ToString(), out var id) && id != Guid.Empty ? id : null;
        var mapping = new Dictionary<Guid, Guid>();
        foreach (var role in new[] { "pol", "poe", "pod" })
        {
            var before = Anchor(previous, role);
            var after = Anchor(next, role);
            if (!after.HasValue && role == "pod" && newTransport == "AIR") after = Anchor(next, "poe");
            if (!before.HasValue || before == after) continue;
            if (!after.HasValue || mapping.TryGetValue(before.Value, out var existing) && existing != after.Value)
                return await SupersedeUnexecutedAsync("OPERATIONS_ITINERARY_ROUTE_CONFLICT");
            mapping[before.Value] = after.Value;
        }
        if (mapping.Count == 0 && oldTransport == newTransport)
            return legs[0].FromCountryCode != operation.OriginCountryCode || legs[^1].ToCountryCode != operation.DestinationCountryCode
                ? await SupersedeUnexecutedAsync("OPERATIONS_ITINERARY_ROUTE_CONFLICT") : null;
        Guid Replace(Guid value) => mapping.GetValueOrDefault(value, value);
        var locationIds = legs.SelectMany(l => new[] { Replace(l.FromLocationId), Replace(l.ToLocationId) }).Distinct().ToArray();
        var anchors = new List<OperationsItineraryPolicy.RouteAnchor>();
        foreach (var role in new[] { "pol", "poe", "pod" })
        {
            var anchor = Anchor(next, role);
            if (!anchor.HasValue || !locationIds.Contains(anchor.Value) || anchors.Any(a => a.Id == anchor.Value) ||
                string.IsNullOrWhiteSpace(next[role]?.ToString())) continue;
            var country = role == "pol" ? operation.OriginCountryCode :
                role == "pod" ? operation.DestinationCountryCode : next["entryCountryCode"]?.ToString();
            anchors.Add(new(anchor.Value, role, next[role]!.ToString(), country));
        }
        var locations = await catalog.ResolveAsync(locationIds, authorization, ct, anchors.ToArray());
        if (locations is null) return "OPERATIONS_LOCATION_UNVERIFIED";
        Guid Canonical(Guid id) => locations[id].CanonicalId ?? id;
        var newFinal = OperationsWorkflow2027Policy.SupportedDestination(operation.DestinationCountryCode, operation)
            ? OperationsItineraryPolicy.DestinationDepartment(operation.DestinationCountryCode!) : null;
        var finalStage = routed || newFinal is null ? null :
            db.Set<OperationsCaseStage>().Local.FirstOrDefault(s => s.CaseId == operation.Id && s.DepartmentCode == newFinal) ??
            await db.CaseStages.SingleOrDefaultAsync(s => s.CaseId == operation.Id && s.DepartmentCode == newFinal, ct);
        var proposals = new List<OperationsItineraryPolicy.LegInput>(legs.Length);
        for (var i = 0; i < legs.Length; i++)
        {
            var leg = legs[i];
            var from = Replace(leg.FromLocationId);
            var to = Replace(leg.ToLocationId);
            var mode = oldTransport != newTransport && newTransport != "MULTIMODAL" ? newTransport : leg.TransportCode;
            if (leg.ConsolidationScheduleId.HasValue &&
                (leg.FromLocationId != Canonical(from) || leg.ToLocationId != Canonical(to) || leg.TransportCode != mode))
                return "OPERATIONS_HUB_CONSOLIDATION_REVIEW_REQUIRED";
            if (Canonical(from) == Canonical(to) || !OperationsItineraryEditPolicy.CanRevise(leg, Canonical(from), Canonical(to), mode))
                return await SupersedeUnexecutedAsync("OPERATIONS_ORIGIN_ROUTE_ITINERARY_REVIEW_REQUIRED");
            var destinationStage = leg.DestinationStageId;
            if (!routed && leg.DestinationKind == "FINAL" && leg.ToCountryCode != locations[to].CountryCode)
            {
                if (finalStage is null || finalStage.Status == "SKIPPED" ||
                    leg.ActualArrivalAtUtc.HasValue || leg.Status == "COMPLETED")
                    return await SupersedeUnexecutedAsync("OPERATIONS_ITINERARY_ROUTE_CONFLICT");
                destinationStage = finalStage.Id;
            }
            // Explicit entry-transfer services belong to the verified original country.
            if (leg.DestinationKind == "ENTRY_TRANSFER" && leg.ToCountryCode != locations[to].CountryCode)
                return await SupersedeUnexecutedAsync("OPERATIONS_ITINERARY_SERVICE_ALLOCATION_REVIEW");
            proposals.Add(new(from, to, mode, leg.TransitStageId, leg.DestinationKind,
                destinationStage, leg.DestinationServiceLineId));
        }
        // A routed draft may already be incomplete at POE. Preserve that prefix when editing an anchor.
        var partialAtEntry = routed && Anchor(previous, "poe") == legs[^1].ToLocationId &&
            Anchor(previous, "pod") != legs[^1].ToLocationId && Anchor(next, "poe") is Guid entry &&
            locations.ContainsKey(entry) && Canonical(entry) == Canonical(proposals[^1].ToLocationId);
        if ((Anchor(next, "pol") is Guid pol && proposals[0].FromLocationId != pol) ||
            (!partialAtEntry && Anchor(next, "pod") is Guid pod && proposals[^1].ToLocationId != pod) ||
            (Anchor(next, "poe") is Guid poe && proposals.All(l => l.ToLocationId != poe)))
            return await SupersedeUnexecutedAsync("OPERATIONS_ITINERARY_ROUTE_CONFLICT");
        var validation = OperationsItineraryPolicy.Validate(proposals, locations, operation.OriginCountryCode,
            partialAtEntry ? locations[proposals[^1].ToLocationId].CountryCode : operation.DestinationCountryCode);
        if (validation is not null) return await SupersedeUnexecutedAsync(validation);
        for (var i = 0; i < legs.Length; i++)
        {
            var leg = legs[i]; var plan = proposals[i];
            var from = Canonical(plan.FromLocationId); var to = Canonical(plan.ToLocationId);
            if (leg.FromLocationId == from && leg.ToLocationId == to && leg.TransportCode == plan.TransportCode &&
                leg.DestinationStageId == plan.DestinationStageId) continue;
            var before = new { leg.FromLocationId, leg.ToLocationId, leg.FromCountryCode, leg.ToCountryCode,
                leg.TransportCode, leg.DestinationStageId, leg.Version };
            leg.FromLocationId = from; leg.ToLocationId = to;
            leg.FromLabel = locations[plan.FromLocationId].Label; leg.ToLabel = locations[plan.ToLocationId].Label;
            leg.FromCountryCode = locations[plan.FromLocationId].CountryCode; leg.ToCountryCode = locations[plan.ToLocationId].CountryCode;
            leg.TransportCode = plan.TransportCode; leg.DestinationStageId = plan.DestinationStageId; leg.Version++;
            OperationsAuditWriter.Case(db, operation.Id, leg.TransitStageId, actor, "operations.itinerary.route.replanned",
                before, new { leg.Id, leg.FromLocationId, leg.ToLocationId, leg.FromCountryCode, leg.ToCountryCode,
                    leg.TransportCode, leg.DestinationStageId, leg.Version, leg.ActualDepartureAtUtc, leg.ActualArrivalAtUtc });
        }
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.itinerary.changed.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version + 1 })));
        return null;
    }
}
