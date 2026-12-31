using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

public static class OperationsChecklistSynchronizer
{
    public static Task LockAsync(OperationsDbContext db, Guid caseId, CancellationToken ct)
    {
        var key = "operations-collaboration:" + caseId.ToString("N");
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
    }

    /// <summary>Call in a transaction. Audit actor and timestamp are authoritative.
    /// The same case lock is used by manual checklist commands.</summary>
    public static async Task ReconcileAsync(OperationsDbContext db, Guid caseId, CancellationToken ct, bool documentationOnly = false, bool allowHandoff = true, bool allowAirHandoff = false, OperationsDocument? removedDocument = null)
    {
        await LockAsync(db, caseId, ct);
        var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == caseId && c.Status != "CANCELLED" && c.Status != "COMPLETED",ct);
        if (operation is null) return;
        var allStages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == caseId &&
            s.Status != "SKIPPED" && s.Status != "CANCELLED").ToArrayAsync(ct);
        var stages = allStages.Where(s => s.TeamId.HasValue || s.DepartmentCode is "DOCUMENTACION" or "APERTURAS" ||
            OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode) != null).ToArray();
        var routingStages = await db.RoutingExecutionStages.Where(s => s.CaseId == caseId).ToArrayAsync(ct);
        var routedStageIds = routingStages.Select(s => s.Id).ToHashSet();
        var routedOwners = routingStages.Where(s => OperationsStageChecklistPolicy.IsActive(s.Status));
        if (removedDocument is not null) allowHandoff = false;
        if (allowHandoff && await OperationsRoutingExecutionStore.HasPlanAsync(db, caseId, ct)) allowHandoff = false;
        var retired = OperationsChecklistPolicy.RetiredRuleCodes;
        // Exclude retired historical records from reconciliation without deleting or rewriting their evidence.
        var tasks = await db.CaseTasks.Where(t => t.CaseId == caseId && (t.CaseStageId != null || t.OwnerTeamId != null) &&
            (t.RuleCode == null || !retired.Contains(t.RuleCode))).ToListAsync(ct);
        var serviceEntities = await db.CaseServiceLines.AsNoTracking().Where(s => s.CaseId == caseId).ToArrayAsync(ct);
        var serviceRows = serviceEntities.Select(s=>new OperationsChecklistPolicy.Service(s.ServiceCode,s.ServiceName)).ToArray();
        var evidence = await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseId == caseId && a.ActorUserId != null &&
            (a.ActionCode == "operations.origin.weight.confirmed" || a.ActionCode == "operations.origin.planning.updated" ||
             a.ActionCode == "operations.origin.status.changed" || a.ActionCode == "operations.origin.departure.confirmed" ||
             OperationsGeneratedChecklistEvidence.Actions.Contains(a.ActionCode)))
            .OrderByDescending(a => a.OccurredAtUtc).ToArrayAsync(ct);
        System.Text.Json.Nodes.JsonObject opening;
        try { opening = OperationsCargoDetail.OperationalFacts(operation.Id,operation.OpeningDataJson,operation.CargoDetailJson,operation.ModalityCode); }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return; }
        var changed = false;
        var closedStageIds = allStages.Where(s => s.Status == "COMPLETED").Select(s => s.Id).ToHashSet();
        // Keep generated opening work attached to its real instance when the review pool changes.
        if (removedDocument is null && !documentationOnly && stages.Where(s => s.DepartmentCode == "APERTURAS" &&
            OperationsStageChecklistPolicy.IsActive(s.Status)).ToArray() is [var aperture])
        {
            var codes = OperationsChecklistPolicy.Rules("APERTURAS", operation.ModalityCode,
                operation.DestinationCountryCode, operation.OpeningDataJson, serviceRows).Select(r => r.Code).ToHashSet();
            foreach (var task in tasks.Where(t => t.CreatedBy == Guid.Empty && t.RuleCode is not null &&
                codes.Contains(t.RuleCode) && (t.CaseStageId == aperture.Id && t.OwnerTeamId.HasValue &&
                    t.OwnerTeamId != aperture.TeamId && t.Status == "PENDING" && t.CompletedAtUtc == null &&
                    t.AssignedUserId == null && string.IsNullOrEmpty(t.Details) ||
                 t.CaseStageId == null && aperture.TeamId.HasValue && t.OwnerTeamId == aperture.TeamId &&
                    !tasks.Any(other => other.CaseStageId == aperture.Id && other.RuleCode == t.RuleCode) &&
                    tasks.Count(other => other.CaseStageId == null && other.OwnerTeamId == aperture.TeamId && other.RuleCode == t.RuleCode) == 1)))
            {
                var before = new { task.CaseStageId, task.OwnerTeamId };
                task.CaseStageId = aperture.Id;
                task.OwnerTeamId = null;
                task.Version++;
                task.UpdatedAtUtc = DateTimeOffset.UtcNow;
                changed = true;
                OperationsAuditWriter.Case(db, caseId, aperture.Id, Guid.Empty, "operations.checklist.opening-instance.reconciled",
                    before, new { task.Id, task.CaseStageId, task.OwnerTeamId, task.Version });
            }
        }
        // Bind pending team-owned work only to an actual, unambiguous stage for that owner.
        // Reassignment must not transfer ownership to the new team.
        foreach (var task in tasks.Where(t => removedDocument is null && !documentationOnly && t.OwnerTeamId.HasValue &&
            (t.RuleCode != null || t.AutomaticTrigger != null) && t.Status is ("PENDING" or "IN_PROGRESS")))
        {
            if (task.CaseStageId is Guid currentStage &&
                (routedStageIds.Contains(currentStage) || closedStageIds.Contains(currentStage))) continue;
            var matching = stages.Where(s => OperationsStageChecklistPolicy.IsActive(s.Status))
                .Concat(routedOwners).Where(s => s.TeamId == task.OwnerTeamId).ToArray();
            if (matching.Any(s => s.Id == task.CaseStageId)) continue;
            var target = matching.Length == 1 ? matching[0].Id : (Guid?)null;
            if (task.CaseStageId == target) continue;
            task.CaseStageId = target; task.Version++; task.UpdatedAtUtc = DateTimeOffset.UtcNow; changed = true;
        }
        var itinerary = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == caseId && l.Status != "CANCELLED")
            .OrderBy(l => l.Sequence).ToArrayAsync(ct);
        var airCase = OperationsAirChecklistPolicy.Applies(operation.ModalityCode, opening);
        if (airCase) OperationsAirChecklistPolicy.FillItineraryDates(opening, itinerary);
        var panamaRoute = OperationsPanamaHandoffPolicy.Route(itinerary);
        var shipment = OperationsOriginDetails.ReadShared(opening)["shipmentType"]?.ToString()?.Trim().ToUpperInvariant() ?? operation.ModalityCode;
        var regionalRoute = OperationsRegionalHubPolicy.IsRoute(itinerary, shipment);
        var ownershipAt = DateTimeOffset.UtcNow;
        var itineraryTransports = itinerary.Where(l => l.Status != "CANCELLED").Select(l => l.TransportCode).ToArray();
        var directNonMaritime = OperationsTransportOwnership.DirectNonMaritime(operation, itineraryTransports);
        var teamNames = await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var documents = await db.Documents.AsNoTracking().Where(d => d.Status != "REMOVED" && (d.CaseId == caseId || db.DocumentCaseLinks.Any(l => l.DocumentId == d.Id && l.CaseId == caseId && l.Case.CompanyId == d.Case.CompanyId)) &&
            d.AccessClass == OperationsDocumentPolicy.Operational).ToArrayAsync(ct);
        var previousDocuments = removedDocument is null ? documents :
            documents.Where(doc => doc.Id != removedDocument.Id).Append(removedDocument).ToArray();
        if (!documentationOnly)
            foreach (var stage in routingStages.Where(s => s.Kind == "ORIGIN" &&
                s.Status is "PENDING" or "READY" or "IN_PROGRESS" or "PENDING_VALIDATION" or "CHANGES_REQUIRED"))
            {
                var plan = JsonSerializer.Deserialize<DynamicRoutingStage>(stage.PlanJson);
                var checks = JsonSerializer.Deserialize<RoutingExecutionCheck[]>(stage.ChecklistJson) ?? [];
                var next = checks;
                if (removedDocument is null && plan?.Transport == "ROAD" && plan.Shipment is ("FTL" or "LTL"))
                {
                    var roadOpening = (System.Text.Json.Nodes.JsonObject)opening.DeepClone();
                    roadOpening["shipmentType"] = plan.Shipment;
                    roadOpening["transportType"] = plan.Transport;
                    var leg = itinerary.FirstOrDefault(l => l.Id == plan.LegId);
                    var rules = OperationsChecklistPolicy.Rules(stage.DepartmentCode, plan.Shipment,
                        leg?.ToCountryCode ?? operation.DestinationCountryCode, roadOpening.ToJsonString(), serviceRows,
                        leg?.FromCountryCode ?? plan.Country, [plan.Transport], plan.TeamName);
                    var recovered = rules.Where(r => OperationsChecklistPolicy.IsRecoveredOriginRule(r.Code) &&
                        r.Code != "ORIGIN_2027_HANDOVER").ToDictionary(r => r.Code);
                    next = checks.Where(c => !OperationsChecklistPolicy.IsRecoveredOriginRule(c.Code) ||
                            c.CompletedBy.HasValue && !c.Automatic || recovered.ContainsKey(c.Code))
                        .Select(c => OperationsChecklistPolicy.IsRecoveredOriginRule(c.Code) ? c with { Blocking = false } : c)
                        .Concat(recovered.Values.Where(r => !checks.Any(c => c.Code == r.Code))
                            .Select(r => new RoutingExecutionCheck(r.Code, r.Title, false, false, r.Code == "ORIGIN_DEPARTURE")))
                        .ToArray();
                }
                if (OperationsStageChecklistPolicy.IsActive(stage.Status))
                {
                    next = await EvaluateRoutingOriginAsync(db, stage, plan, opening, next, documents, itinerary, serviceRows, ct);
                    if (removedDocument is not null)
                    {
                        var previous = await EvaluateRoutingOriginAsync(db, stage, plan, opening, checks, previousDocuments, itinerary, serviceRows, ct);
                        next = next.Select((check, index) =>
                            check.CompletedBy.HasValue == previous[index].CompletedBy.HasValue &&
                            (check.MissingFacts ?? []).SequenceEqual(previous[index].MissingFacts ?? []) ? checks[index] : check).ToArray();
                    }
                }
                if (next.SequenceEqual(checks)) continue;
                foreach (var check in next.Where(c => c.Automatic))
                {
                    var previous = checks.FirstOrDefault(c => c.Code == check.Code);
                    if (previous?.CompletedBy.HasValue == check.CompletedBy.HasValue || previous is null && !check.CompletedBy.HasValue) continue;
                    OperationsAuditWriter.Case(db, caseId, stage.Id, Guid.Empty,
                        check.CompletedBy.HasValue ? "operations.checklist.automatically-completed" : "operations.checklist.evidence.invalidated",
                        null, new { RuleCode = check.Code, check.CompletedAt, source = "ROUTING_ORIGIN_CURRENT_FACTS" });
                }
                stage.ChecklistJson = JsonSerializer.Serialize(next);
                stage.Version++;
                changed = true;
            }
        foreach (var stage in stages.Where(s => !documentationOnly || s.DepartmentCode == "DOCUMENTACION"))
        {
            var rules = OperationsChecklistPolicy.Rules(stage.DepartmentCode,operation.ModalityCode,operation.DestinationCountryCode,operation.OpeningDataJson,serviceRows,operation.OriginCountryCode,OperationsPanamaHandoffPolicy.ChecklistTransports(stage.DepartmentCode, itinerary), stage.TeamId is Guid owner && teamNames.TryGetValue(owner, out var teamName) ? teamName : null);
            var destinationChecks=OperationsDestinationCommonPolicy.StageChecks(operation,stage,itinerary,serviceEntities,allStages,documents,tasks,DateTimeOffset.UtcNow);
            rules = rules.Concat(destinationChecks.Select(c=>new OperationsChecklistPolicy.Rule(c.Code,c.Code+" · "+c.Title))).ToArray();
            if (removedDocument is null && stage.Status != "COMPLETED")
            {
                foreach (var rule in rules)
                {
                    var existing = tasks.SingleOrDefault(t => t.CaseStageId == stage.Id && t.RuleCode == rule.Code);
                    if (existing is not null)
                    {
                        if (!OperationsChecklistPolicy.IsBlockingRule(rule.Code) && existing.IsBlocking)
                        {
                            existing.IsBlocking = false; existing.Version++; existing.UpdatedAtUtc = DateTimeOffset.UtcNow; changed = true;
                            OperationsAuditWriter.Case(db, caseId, stage.Id, Guid.Empty, "operations.checklist.requirement.updated", null, new { existing.Id, existing.RuleCode, existing.IsBlocking });
                        }
                        if (existing.Status == "SKIPPED" && OperationsDestinationCommonPolicy.IsRule(existing.RuleCode) && existing.CreatedBy == Guid.Empty)
                        {
                            existing.Status="PENDING"; existing.CompletedAtUtc=null; existing.CompletedBy=null; existing.CompletionSource=null;
                            existing.Version++; existing.UpdatedAtUtc=DateTimeOffset.UtcNow; changed=true;
                        }
                        if (existing.Status == "SKIPPED" && stage.DepartmentCode == "COORDINACION_ORIGEN" && existing.CreatedBy == Guid.Empty || existing.Status is ("SKIPPED" or "CANCELLED") && existing.CompletedAtUtc is null)
                        {
                            existing.Status = existing.CompletedAtUtc.HasValue ? "COMPLETED" : "PENDING"; existing.Version++; existing.UpdatedAtUtc = DateTimeOffset.UtcNow; changed = true;
                        }
                        if (existing.Title != rule.Title && (stage.DepartmentCode == "COORDINACION_ORIGEN" && existing.CreatedBy == Guid.Empty || rule.Title.StartsWith("TER-", StringComparison.Ordinal) || rule.Title.StartsWith("AER-", StringComparison.Ordinal)))
                        { existing.Title = rule.Title; existing.Version++; existing.UpdatedAtUtc = DateTimeOffset.UtcNow; changed = true; }
                        continue;
                    }
                    var task = new OperationsCaseTask { CaseId = caseId, CaseStageId = stage.Id, Title = rule.Title, RuleCode = rule.Code,
                        AutomaticTrigger = rule.Trigger, CreatedBy = Guid.Empty, IsBlocking = OperationsChecklistPolicy.IsBlockingRule(rule.Code) };
                    tasks.Add(task); db.CaseTasks.Add(task); changed = true;
                }
                // If the underlying condition disappears, cancel only untouched generated activities.
                // Do not silently remove completed work or a user-edited activity.
                foreach (var task in tasks.Where(t => t.CaseStageId == stage.Id && t.RuleCode != null && (stage.DepartmentCode == "COORDINACION_ORIGEN" && t.CreatedBy == Guid.Empty && t.Status is ("PENDING" or "IN_PROGRESS") ||
                    (OperationsDestinationCommonPolicy.IsRule(t.RuleCode) || stage.DepartmentCode == "TRANSITO") && t.CreatedBy == Guid.Empty && t.Status is ("PENDING" or "IN_PROGRESS") || t.Status == "PENDING" && t.Version == 1) &&
                    !rules.Any(r => r.Code == t.RuleCode)).ToArray())
                {
                    task.Status = "SKIPPED"; task.Version++; task.UpdatedAtUtc = DateTimeOffset.UtcNow; changed = true;
                    OperationsAuditWriter.Case(db, caseId, stage.Id, Guid.Empty, "operations.checklist.not-applicable", null, new { task.Id, task.RuleCode });
                }
            }
            // Generated rules are separate from user-defined automatic triggers.
            // Existing tasks are upgraded without recreating them or modifying manual completion.
            var stageLegs = itinerary.Where(l => OperationsPanamaHandoffPolicy.EffectiveOwnerStageId(l, itinerary, regionalRoute, ownershipAt) == stage.Id && l.Status != "CANCELLED").ToArray();
            var stageDocuments = documents;
            if (stage.DepartmentCode == "DOCUMENTACION" && stage.Status is not ("SKIPPED" or "CANCELLED" or "COMPLETED"))
            {
                foreach (var task in tasks.Where(t => t.CaseStageId == stage.Id && rules.Any(r => r.Code == t.RuleCode)))
                {
                    if (OperationsDocumentCatalog.ChecklistFact(task.RuleCode, documents) is not bool valid ||
                        removedDocument is not null && OperationsDocumentCatalog.ChecklistFact(task.RuleCode, previousDocuments) == valid) continue;
                    if (valid && task.Status is ("PENDING" or "IN_PROGRESS"))
                    {
                        task.Status = "COMPLETED"; task.CompletedAtUtc = DateTimeOffset.UtcNow;
                        task.CompletedBy = null; task.CompletionSource = "AUTOMATIC";
                    }
                    else if (!valid && task.Status == "COMPLETED" && task.CompletionSource == "AUTOMATIC")
                    {
                        task.Status = "PENDING"; task.CompletedAtUtc = null; task.CompletedBy = null; task.CompletionSource = null;
                    }
                    else continue;
                    task.Version++; task.UpdatedAtUtc = DateTimeOffset.UtcNow; changed = true;
                    OperationsAuditWriter.Case(db, caseId, stage.Id, Guid.Empty,
                        valid ? "operations.checklist.automatically-completed" : "operations.checklist.evidence.invalidated", null,
                        new { task.Id, task.RuleCode, source = "DOCUMENT_CATALOG" });
                }
            }
            if (OperationsStageChecklistPolicy.IsActive(stage.Status) && destinationChecks.Length>0)
            {
                var now=DateTimeOffset.UtcNow;
                var previousChecks = removedDocument is null ? destinationChecks :
                    OperationsDestinationCommonPolicy.StageChecks(operation, stage, itinerary, serviceEntities, allStages, previousDocuments, tasks, now);
                foreach(var task in tasks.Where(t=>t.CaseStageId==stage.Id && (t.OwnerTeamId==null || t.OwnerTeamId==stage.TeamId)))
                {
                    var fact=destinationChecks.SingleOrDefault(c=>c.Code==task.RuleCode ||
                        c.Code=="DES-08" && task.RuleCode is "DELIVERY" or "DESTINATION_FTL_TER_12");
                    if(fact is null || removedDocument is not null && previousChecks.Any(c => c.Code == fact.Code && c.Complete == fact.Complete)) continue;
                    if(fact.Complete && task.Status is ("PENDING" or "IN_PROGRESS"))
                    {
                        task.Status="COMPLETED"; task.CompletedBy=null; task.CompletedAtUtc=now; task.CompletionSource="AUTOMATIC";
                        if(task.RuleCode=="DESTINATION_FTL_TER_12") task.Details="Fecha real y comprobante de entrega registrados en Destino.";
                    }
                    else if(!fact.Complete && task.Status=="COMPLETED" && (task.CompletionSource=="AUTOMATIC" || removedDocument is null && OperationsDestinationCommonPolicy.IsRule(task.RuleCode)))
                    {
                        task.Status="PENDING"; task.CompletedBy=null; task.CompletedAtUtc=null; task.CompletionSource=null;
                    }
                    else continue;
                    task.UpdatedAtUtc=now; task.Version++; changed=true;
                    OperationsAuditWriter.Case(db,caseId,stage.Id,Guid.Empty,
                        fact.Complete?"operations.checklist.automatically-completed":"operations.checklist.evidence.invalidated",null,
                        new {task.Id,task.RuleCode,source="DESTINATION_CURRENT_FACTS"});
                }
            }
            if (stage.DepartmentCode == "TRANSITO" && stage.Status is ("READY" or "IN_PROGRESS"))
            {
                var originStage = allStages.SingleOrDefault(s => s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status == "COMPLETED");
                var departure = originStage is null ? null : await db.OriginProgress.AsNoTracking()
                    .Where(p => p.CaseStageId == originStage.Id).Select(p => p.ActualDepartureAtUtc).SingleOrDefaultAsync(ct);
                var tracking = TransitTracking.Read(stage.TransitTrackingJson);
                var now = DateTimeOffset.UtcNow;
                foreach (var task in tasks.Where(t => t.CaseStageId == stage.Id && (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId) &&
                    OperationsTransitTrackingPolicy.FactManaged(t.RuleCode) && rules.Any(r => r.Code == t.RuleCode)))
                {
                    var valid = OperationsTransitTrackingPolicy.CurrentChecklistFact(task.RuleCode, operation, opening, tracking,
                        originStage is not null, departure, stageLegs, stageDocuments, now);
                    if (removedDocument is not null && valid == OperationsTransitTrackingPolicy.CurrentChecklistFact(task.RuleCode, operation,
                        opening, tracking, originStage is not null, departure, stageLegs, previousDocuments, now)) continue;
                    if (valid && task.Status is ("PENDING" or "IN_PROGRESS"))
                    {
                        task.Status = "COMPLETED"; task.CompletedBy = null; task.CompletedAtUtc = now; task.CompletionSource = "AUTOMATIC";
                    }
                    else if (!valid && task.Status == "COMPLETED" && task.CompletionSource == "AUTOMATIC")
                    {
                        task.Status = "PENDING"; task.CompletedBy = null; task.CompletedAtUtc = null; task.CompletionSource = null;
                    }
                    else continue;
                    task.Version++; task.UpdatedAtUtc = now; changed = true;
                    OperationsAuditWriter.Case(db, caseId, stage.Id, Guid.Empty,
                        valid ? "operations.checklist.automatically-completed" : "operations.checklist.evidence.invalidated",
                        null, new { task.Id, task.RuleCode, source = "TRANSIT_CURRENT_FACTS" });
                }
            }
            if (removedDocument is null && stage.DepartmentCode == "TRANSITO" && stage.Status is ("READY" or "IN_PROGRESS") &&
                rules.Any(r => r.Code == "TRANSIT_2027_ORIGIN_REVIEW"))
            {
                var review = TransitTracking.Read(stage.TransitTrackingJson).OriginReview;
                var current = OperationsTransitTrackingPolicy.ReviewIsCurrent(review, operation);
                foreach (var task in tasks.Where(t => t.CaseStageId == stage.Id && t.RuleCode == "TRANSIT_2027_ORIGIN_REVIEW" &&
                    (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId)))
                {
                    if (current && task.Status is ("PENDING" or "IN_PROGRESS"))
                    {
                        task.Status = "COMPLETED"; task.CompletedBy = review!.ReviewerId;
                        task.CompletedAtUtc = review.ReviewedAt; task.CompletionSource = "AUTOMATIC";
                    }
                    else if (!current && task.Status == "COMPLETED")
                    {
                        task.Status = "PENDING"; task.CompletedBy = null; task.CompletedAtUtc = null;
                        task.CompletionSource = null;
                    }
                    else continue;
                    task.Version++; task.UpdatedAtUtc = DateTimeOffset.UtcNow; changed = true;
                    OperationsAuditWriter.Case(db, caseId, stage.Id, current ? review!.ReviewerId : Guid.Empty,
                        current ? "operations.checklist.automatically-completed" : "operations.checklist.evidence.invalidated",
                        null, new { task.Id, task.RuleCode, source = "TRANSIT_ORIGIN_REVIEW" });
                }
            }
            if (stage.DepartmentCode == "COORDINACION_ORIGEN" && stage.Status is ("READY" or "IN_PROGRESS" or "PENDING_VALIDATION" or "CHANGES_REQUIRED") && OperationsAirChecklistPolicy.Applies(operation.ModalityCode, opening))
            {
                foreach (var task in tasks.Where(t => t.CaseStageId == stage.Id && (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId) && rules.Any(r => r.Code == t.RuleCode)))
                {
                    var valid = OperationsAirChecklistPolicy.CurrentFacts(task.RuleCode, opening, documents, serviceRows);
                    if (removedDocument is not null && (valid == OperationsAirChecklistPolicy.CurrentFacts(task.RuleCode, opening, previousDocuments, serviceRows) ||
                        task.Status == "COMPLETED" && task.CompletionSource != "AUTOMATIC")) continue;
                    if (!valid && task.Status == "COMPLETED")
                    {
                        task.Status = "PENDING"; task.CompletedBy = null; task.CompletedAtUtc = null; task.CompletionSource = null;
                        task.Version++; task.UpdatedAtUtc = DateTimeOffset.UtcNow; changed = true;
                        OperationsAuditWriter.Case(db, caseId, stage.Id, Guid.Empty, "operations.checklist.evidence.invalidated", null, new { task.Id, task.RuleCode });
                    }
                    else if (valid && OperationsAirChecklistPolicy.FactAutomatic(task.RuleCode) && task.Status is ("PENDING" or "IN_PROGRESS"))
                    {
                        task.Status = "COMPLETED"; task.CompletedBy = null; task.CompletedAtUtc = DateTimeOffset.UtcNow; task.CompletionSource = "AUTOMATIC";
                        task.Version++; task.UpdatedAtUtc = DateTimeOffset.UtcNow; changed = true;
                        OperationsAuditWriter.Case(db, caseId, stage.Id, Guid.Empty, "operations.checklist.automatically-completed", null, new { task.Id, task.RuleCode, source = "AIR_CURRENT_FACTS" });
                    }
                }
            }
            var maritimeOrigin = OperationsMaritimeChecklistPolicy.Applies(operation.ModalityCode, opening);
            var roadOrigin = OperationsFtlChecklistPolicy.Applies(operation.ModalityCode, opening);
            var airOrigin = OperationsAirChecklistPolicy.Applies(operation.ModalityCode, opening);
            if (stage.DepartmentCode == "COORDINACION_ORIGEN" && stage.Status is ("READY" or "IN_PROGRESS" or "PENDING_VALIDATION" or "CHANGES_REQUIRED" or "COMPLETED") && (maritimeOrigin || roadOrigin || airOrigin))
            {
                var now = DateTimeOffset.UtcNow;
                var lcl = OperationsMaritimeChecklistPolicy.LclApplies(operation.ModalityCode, opening);
                var mode = roadOrigin ? "road" : airOrigin ? "air" : lcl ? "lcl" : "fcl";
                var transferAction = directNonMaritime ? OperationsTransportOwnership.DirectHandoff : $"operations.origin.{mode}.transferred";
                var receivingDepartments = directNonMaritime ? new[] { "DOCUMENTACION" } : new[] { "DOCUMENTACION", "TRANSITO" };
                var transitQueueAction = $"operations.origin.{mode}.transit.queued";
                var factsSource = mode.ToUpperInvariant() + "_CURRENT_FACTS";
                var shippingOrder = OperationsFclChecklistPolicy.HasShippingOrder(documents, stage.Id);
                var progress = await db.OriginProgress.SingleOrDefaultAsync(p => p.CaseStageId == stage.Id, ct);
                var departed = OperationsFclChecklistPolicy.DepartureConfirmed(progress, now);
                var prealertQueued = await db.CaseAuditEntries.AnyAsync(x => x.CaseStageId == stage.Id && x.ActionCode == "operations.origin.prealert.queued", ct);
                var prealertRegistered = prealertQueued || await db.CaseAuditEntries.AnyAsync(x => x.CaseStageId == stage.Id && x.ActionCode == "operations.origin.prealert.dispatch.registered", ct);
                var transferred = await db.CaseAuditEntries.AnyAsync(x => x.CaseStageId == stage.Id && x.ActionCode == transferAction, ct);
                var departureActor = evidence.FirstOrDefault(x => x.CaseStageId == stage.Id && x.ActionCode == "operations.origin.departure.confirmed")?.ActorUserId;
                if (removedDocument is null && departed && !prealertQueued && departureActor is Guid prealertActor && prealertActor != Guid.Empty && progress?.DepartureEventId is Guid departureId)
                {
                    // A team can receive prealert before its stage is assigned. Resolve persisted company-scoped
                    // department membership, preferring the case's assignee, then supervisor, then operators.
                    var departmentMembers = await db.TeamMembers.AsNoTracking().Where(m => m.Team.IsActive && m.Team.CompanyId == operation.CompanyId && m.UserId != Guid.Empty &&
                        (m.Team.DepartmentCode == "DOCUMENTACION" || m.Team.DepartmentCode == "TRANSITO"))
                        .Select(m => new { m.UserId, m.Team.DepartmentCode, m.TeamId, m.IsSupervisor, m.IsAvailable }).ToArrayAsync(ct);
                    var assignedUsers = await db.StageAssignments.AsNoTracking().Where(a => a.CaseStage.CaseId == caseId && a.ReleasedAtUtc == null &&
                        (a.CaseStage.DepartmentCode == "DOCUMENTACION" || a.CaseStage.DepartmentCode == "TRANSITO"))
                        .Select(a => new { a.UserId, a.TeamId }).ToArrayAsync(ct);
                    var departmentStages = await db.CaseStages.AsNoTracking().Where(x => x.CaseId == caseId && x.TeamId != null &&
                        (x.DepartmentCode == "DOCUMENTACION" || x.DepartmentCode == "TRANSITO")).Select(x => new { x.DepartmentCode, x.TeamId }).ToArrayAsync(ct);
                    var matchingRules = await db.AssignmentRules.AsNoTracking().Where(x => x.IsActive && x.Team.IsActive && x.Team.CompanyId == operation.CompanyId &&
                        (x.DepartmentCode == "DOCUMENTACION" || x.DepartmentCode == "TRANSITO") && x.DepartmentCode == x.Team.DepartmentCode &&
                        (x.ModalityCode == null || x.ModalityCode == operation.ModalityCode) &&
                        (x.OriginCountryCode == null || x.OriginCountryCode == operation.OriginCountryCode) &&
                        (x.DestinationCountryCode == null || x.DestinationCountryCode == operation.DestinationCountryCode))
                        .Select(x => new { x.DepartmentCode, x.TeamId }).ToArrayAsync(ct);
                    var queuedDepartments = await db.CaseAuditEntries.AsNoTracking().Where(x => x.CaseStageId == stage.Id &&
                        (x.ActionCode == "operations.origin.prealert.documentation.queued" || x.ActionCode == "operations.origin.prealert.transit.queued"))
                        .Select(x => x.ActionCode).ToArrayAsync(ct);
                    var queued = queuedDepartments.ToHashSet(StringComparer.Ordinal);
                    foreach (var department in receivingDepartments)
                    {
                        var action = department == "DOCUMENTACION" ? "operations.origin.prealert.documentation.queued" : "operations.origin.prealert.transit.queued";
                        if (queued.Contains(action)) continue;
                        var members = departmentMembers.Where(m => m.DepartmentCode == department).ToArray();
                        var assignedTeamIds = departmentStages.Where(x => x.DepartmentCode == department).Select(x => x.TeamId!.Value).ToHashSet();
                        var ruleTeamIds = matchingRules.Where(x => x.DepartmentCode == department).Select(x => x.TeamId).ToHashSet();
                        if (assignedTeamIds.Count > 0) members = members.Where(m => assignedTeamIds.Contains(m.TeamId)).ToArray();
                        else if (ruleTeamIds.Count > 0) members = members.Where(m => ruleTeamIds.Contains(m.TeamId)).ToArray();
                        // Department-level prealert may notify eligible active members of the same company and department when no specific route/team is configured.
                        var recipients = members.Where(m => assignedUsers.Any(a => a.UserId == m.UserId && a.TeamId == m.TeamId)).ToArray();
                        if (recipients.Length == 0) recipients = members.Where(m => m.IsSupervisor).ToArray();
                        if (recipients.Length == 0) recipients = members.Where(m => m.IsAvailable).ToArray();
                        if (recipients.Length == 0) recipients = members; // availability controls assignments, not internal notifications
                        var users = recipients.Select(m => m.UserId).Distinct().ToArray();
                        if (users.Length == 0)
                        {
                            var pendingAction = action.Replace(".queued", ".routing-pending", StringComparison.Ordinal);
                            if (!await db.CaseAuditEntries.AnyAsync(x => x.CaseStageId == stage.Id && x.ActionCode == pendingAction, ct))
                            {
                                OperationsAuditWriter.Case(db, caseId, stage.Id, prealertActor, pendingAction, null,
                                    new { departureId, department, reason = "NO_CONFIGURED_RECIPIENT", channels = new[] { "System", "Email" } });
                                changed = true;
                            }
                            continue;
                        }
                        foreach (var user in users)
                        {
                            var departureDate = progress.ActualDepartureAtUtc!.Value.ToOffset(TimeSpan.FromHours(-6)).ToString("yyyy-MM-dd");
                            db.OutboxMessages.Add(OperationsOutboxFactory.CreateFclPrealert(caseId, operation.Idtra, departureId, user, department, departureDate, mode));
                            db.OutboxMessages.Add(OperationsOutboxFactory.CreateFclPrealertEmail(caseId, operation.Idtra, departureId, user, department, departureDate, mode));
                        }
                        OperationsAuditWriter.Case(db, caseId, stage.Id, prealertActor, action, null, new { departureId, department, recipientCount = users.Length });
                        queued.Add(action); changed = true;
                    }
                    if (receivingDepartments.All(d => queued.Contains(d == "DOCUMENTACION" ? "operations.origin.prealert.documentation.queued" : "operations.origin.prealert.transit.queued")))
                    {
                        OperationsAuditWriter.Case(db, caseId, stage.Id, prealertActor, "operations.origin.prealert.queued", null, new { departureId, departments = receivingDepartments });
                        prealertQueued = true; changed = true;
                    }
                    // Register the operational dispatch once at least one real department
                    // has durable notification intents. Missing department routing remains
                    // independently recoverable, even after Origin has closed.
                    if (!prealertRegistered && queued.Count > 0)
                    {
                        OperationsAuditWriter.Case(db, caseId, stage.Id, prealertActor, "operations.origin.prealert.dispatch.registered", null,
                            new { departureId, queuedDepartments = queued.ToArray(), deliveryConfirmed = false });
                        prealertRegistered = true; changed = true;
                    }
                }
                prealertRegistered |= prealertQueued;
                // Completed stages may recover missing dispatch recipients, but never
                // reopen or mutate their already finalized checklist.
                if (stage.Status == "COMPLETED") continue;
                if (removedDocument is null && maritimeOrigin && stage.Status is ("READY" or "IN_PROGRESS") && OperationsMaritimeChecklistPolicy.NextStatus(progress?.StatusCode, progress?.ActualDepartureAtUtc is not null, operation.ModalityCode, opening, now, shippingOrder) is string next)
                {
                    var trackedCase = await db.Cases.SingleAsync(c => c.Id == caseId, ct);
                    var trackedStage = await db.CaseStages.SingleAsync(x => x.Id == stage.Id, ct);
                    if (progress is null) { progress = new OperationsOriginProgress { CaseStageId = stage.Id, Version = 0 }; db.OriginProgress.Add(progress); }
                    var previous = progress.StatusCode;
                    progress.StatusCode = next; progress.Version++; progress.UpdatedAtUtc = now;
                    if (trackedStage.Status == "READY") { trackedStage.Status = "IN_PROGRESS"; trackedStage.StartedAtUtc ??= now; trackedStage.Version++; }
                    trackedCase.Version++; trackedCase.UpdatedAtUtc = now;
                    OperationsAuditWriter.Case(db, caseId, stage.Id, Guid.Empty, "operations.origin.status.changed", new { status = previous }, new { status = next, progress.Version, source = factsSource });
                    db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.origin.status-changed.v1", JsonSerializer.Serialize(new { caseId, stageId = stage.Id, statusCode = next, version = trackedCase.Version })));
                    db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1", JsonSerializer.Serialize(new { caseId, stageId = stage.Id, version = trackedCase.Version })));
                    changed = true;
                }
                foreach (var task in tasks.Where(t => t.CaseStageId == stage.Id && (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId) &&
                    rules.Any(r => r.Code == t.RuleCode) && (maritimeOrigin ? OperationsMaritimeChecklistPolicy.FactAutomatic(t.RuleCode, operation.ModalityCode, opening) :
                        t.RuleCode is "ORIGIN_DEPARTURE" or "ORIGIN_2027_PREALERT" or "ORIGIN_2027_HANDOVER" || roadOrigin && OperationsFtlChecklistPolicy.CoordinationAutomatic(t.RuleCode))))
                {
                    if (removedDocument is null && task.RuleCode == "ORIGIN_2027_PREALERT" && task.Title != "Registrar prealerta para envío a Documentación y equipo correspondiente")
                    {
                        task.Title = "Registrar prealerta para envío a Documentación y equipo correspondiente";
                        task.Version++; task.UpdatedAtUtc = now; changed = true;
                    }
                    var managedRoad = roadOrigin && (OperationsFtlChecklistPolicy.CoordinationAutomatic(task.RuleCode) ||
                        task.RuleCode == "ORIGIN_2027_PREALERT");
                    var roadDeparted = departed;
                    var missing = managedRoad ? OperationsFtlChecklistPolicy.MissingFacts(task.RuleCode, opening,
                        stageDocuments, roadDeparted, prealertRegistered) : [];
                    var valid = maritimeOrigin ? OperationsMaritimeChecklistPolicy.CurrentFacts(task.RuleCode, operation.ModalityCode, opening, now, shippingOrder, departed, prealertRegistered, transferred) :
                        managedRoad ? missing.Length == 0 : task.RuleCode switch
                        {
                            "ORIGIN_DEPARTURE" => departed,
                            "ORIGIN_2027_PREALERT" => prealertRegistered,
                            "ORIGIN_2027_HANDOVER" => transferred,
                            _ => false
                        };
                    if (removedDocument is not null)
                    {
                        if (managedRoad && missing.SequenceEqual(OperationsFtlChecklistPolicy.MissingFacts(task.RuleCode, opening,
                            previousDocuments, roadDeparted, prealertRegistered))) continue;
                        if (!managedRoad && (!maritimeOrigin || valid == OperationsMaritimeChecklistPolicy.CurrentFacts(task.RuleCode,
                            operation.ModalityCode, opening, now, OperationsFclChecklistPolicy.HasShippingOrder(previousDocuments, stage.Id),
                            departed, prealertRegistered, transferred))) continue;
                    }
                    const string diagnosticPrefix = "Por completar:\n";
                    if (managedRoad && task.CreatedBy == Guid.Empty && task.CompletionSource != "MANUAL" &&
                        (task.Details is null || task.Details.StartsWith(diagnosticPrefix, StringComparison.Ordinal)))
                    {
                        var details = valid ? null : diagnosticPrefix + string.Join("\n", missing);
                        if (details != task.Details)
                        {
                            task.Details = details;
                            task.Version++; task.UpdatedAtUtc = now; changed = true;
                        }
                    }
                    if (valid && task.Status is ("PENDING" or "IN_PROGRESS"))
                    {
                        task.Status = "COMPLETED"; task.CompletedBy = null; task.CompletedAtUtc = now; task.CompletionSource = "AUTOMATIC";
                        task.Version++; task.UpdatedAtUtc = now; changed = true;
                        OperationsAuditWriter.Case(db, caseId, stage.Id, Guid.Empty, "operations.checklist.automatically-completed", null,
                            new { task.Id, task.RuleCode, source = factsSource });
                    }
                    else if (!valid && task.Status == "COMPLETED" && task.CompletionSource == "AUTOMATIC")
                    {
                        task.Status = "PENDING"; task.CompletedBy = null; task.CompletedAtUtc = null; task.CompletionSource = null;
                        task.Version++; task.UpdatedAtUtc = now; changed = true;
                        OperationsAuditWriter.Case(db, caseId, stage.Id, Guid.Empty, "operations.checklist.evidence.invalidated", null,
                            new { task.Id, task.RuleCode, source = factsSource });
                    }
                }
                // FCL handoff is explicitly authorized by the workflow: actual departure, prealert and every other checklist item.
                var originTasks = tasks.Where(t => t.CaseStageId == stage.Id && (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId) || t.CaseStageId == null && t.OwnerTeamId == stage.TeamId).ToArray();
                if (allowHandoff && (!airOrigin || allowAirHandoff) && departed && prealertRegistered && !transferred && stage.Status is ("READY" or "IN_PROGRESS") && departureActor is Guid actor && actor != Guid.Empty &&
                    OperationsFclChecklistPolicy.HandoffReady(rules, originTasks) &&
                    (!roadOrigin || rules.Where(r => OperationsChecklistPolicy.IsBlockingRule(r.Code)).All(r => OperationsFtlChecklistPolicy.CurrentFacts(r.Code, opening, stageDocuments))) &&
                    (!airOrigin || rules.All(r => OperationsAirChecklistPolicy.CurrentFacts(r.Code, opening, documents, serviceRows))))
                {
                    if (await OperationsTransitCommercialGate.BlockerAsync(db, operation,
                        new(stage.Id, LegacyDirect: directNonMaritime), ct) is not null) continue;
                    if (directNonMaritime)
                    {
                        // Direct movements remain with their actual Origin operator until real arrival.
                        // Do not create a maritime stage or infer arrival from ETA.
                        var tracking = TransitTracking.Read(stage.TransitTrackingJson);
                        if (tracking.LegacyArrivalAt is DateTimeOffset arrival && progress!.ActualDepartureAtUtc is DateTimeOffset departure &&
                            arrival >= departure && arrival <= now && OperationsWorkflow2027Policy.SupportedDestination(operation.DestinationCountryCode, operation))
                        {
                            var department = OperationsItineraryPolicy.DestinationDepartment(operation.DestinationCountryCode!);
                            var target = await db.CaseStages.SingleOrDefaultAsync(x => x.CaseId == caseId && x.DepartmentCode == department, ct);
                            if (target is null)
                            {
                                target = new OperationsCaseStage { CaseId = caseId, DepartmentCode = department, Status = "PENDING" };
                                db.Set<OperationsCaseStage>().Add(target);
                            }
                            else if (target.Status == "WAITING_ARRIVAL") { target.Status = "PENDING"; target.Version++; }
                            if (target.Status is ("PENDING" or "READY" or "IN_PROGRESS" or "COMPLETED"))
                            {
                                var trackedCase = await db.Cases.SingleAsync(c => c.Id == caseId, ct);
                                var trackedOrigin = await db.CaseStages.SingleAsync(x => x.Id == stage.Id, ct);
                                trackedOrigin.Status = "COMPLETED"; trackedOrigin.CompletedAtUtc = now; trackedOrigin.Version++;
                                foreach (var assignment in await db.StageAssignments.Where(x => x.CaseStageId == stage.Id && x.ReleasedAtUtc == null).ToArrayAsync(ct))
                                    assignment.ReleasedAtUtc = now;
                                foreach (var task in originTasks.Where(t => t.RuleCode == "ORIGIN_2027_HANDOVER" && t.Status is ("PENDING" or "IN_PROGRESS")))
                                {
                                    task.Status = "COMPLETED"; task.CompletedBy = actor; task.CompletedAtUtc = now; task.CompletionSource = "AUTOMATIC";
                                    task.Version++; task.UpdatedAtUtc = now;
                                    OperationsAuditWriter.Case(db, caseId, stage.Id, actor, "operations.checklist.automatically-completed", null, new { task.Id, task.RuleCode, source = "DIRECT_ARRIVAL_HANDOFF" });
                                }
                                trackedCase.Status = "ACTIVE"; trackedCase.Version++; trackedCase.UpdatedAtUtc = now;
                                OperationsAuditWriter.Case(db, caseId, stage.Id, actor, transferAction, null, new { destinationStageId = target.Id, arrival });
                                if (target.Status == "PENDING")
                                    OperationsAuditWriter.Case(db, caseId, target.Id, actor, "operations.workflow.stage.queued", null, new { target.DepartmentCode, originStageId = stage.Id });
                                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1", JsonSerializer.Serialize(new { caseId, stageId = target.Id, version = trackedCase.Version })));
                                changed = true;
                            }
                        }
                        // No direct non-maritime branch may fall through to the Transit pool.
                        continue;
                    }
                    var transit = await db.CaseStages.SingleOrDefaultAsync(x => x.CaseId == caseId && x.DepartmentCode == "TRANSITO", ct);
                    var transitAssigned = transit is not null && await db.StageAssignments.AnyAsync(x => x.CaseStageId == transit.Id && x.ReleasedAtUtc == null, ct);
                    if (transit is null || transit.Status is ("PENDING" or "READY" or "IN_PROGRESS"))
                    {
                        if (transit is null) { transit = new OperationsCaseStage { CaseId = caseId, DepartmentCode = "TRANSITO", Status = "PENDING" }; db.Set<OperationsCaseStage>().Add(transit); }
                        if (!transitAssigned)
                        {
                            transit.Status = "PENDING"; transit.Version++;
                            if (!await db.CaseTasks.AnyAsync(t => t.CaseStageId == transit.Id && t.Title == "Pendiente de asignación a Tránsito" && t.Status == "PENDING", ct))
                                db.CaseTasks.Add(new OperationsCaseTask { CaseId = caseId, CaseStageId = transit.Id, Title = "Pendiente de asignación a Tránsito", Details = "Resolver mediante el pool autorizado de Tránsito.", CreatedBy = actor, Status = "PENDING", Priority = 1 });
                        }
                        var trackedCase = await db.Cases.SingleAsync(c => c.Id == caseId, ct);
                        var trackedOrigin = await db.CaseStages.SingleAsync(x => x.Id == stage.Id, ct);
                        trackedOrigin.Status = "COMPLETED"; trackedOrigin.StartedAtUtc ??= now; trackedOrigin.CompletedAtUtc = now; trackedOrigin.Version++;
                        foreach (var assignment in await db.StageAssignments.Where(x => x.CaseStageId == stage.Id && x.ReleasedAtUtc == null).ToArrayAsync(ct)) assignment.ReleasedAtUtc = now;
                        foreach (var task in originTasks.Where(t => t.RuleCode == "ORIGIN_2027_HANDOVER" && t.Status is ("PENDING" or "IN_PROGRESS")))
                        {
                            task.Status = "COMPLETED"; task.CompletedBy = actor; task.CompletedAtUtc = now; task.CompletionSource = "AUTOMATIC"; task.Version++; task.UpdatedAtUtc = now;
                            OperationsAuditWriter.Case(db, caseId, stage.Id, actor, "operations.checklist.automatically-completed", null, new { task.Id, task.RuleCode, source = mode.ToUpperInvariant() + "_HANDOFF" });
                        }
                        trackedCase.Status = "ACTIVE"; trackedCase.Version++; trackedCase.UpdatedAtUtc = now;
                        OperationsAuditWriter.Case(db, caseId, stage.Id, actor, transferAction, null, new { transitStageId = transit.Id, departureEventId = progress!.DepartureEventId });
                        if (!transitAssigned)
                            OperationsAuditWriter.Case(db, caseId, transit.Id, actor, transitQueueAction, null, new { originStageId = stage.Id });
                        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.origin.transferred.v1", JsonSerializer.Serialize(new { caseId, stageId = stage.Id, transitStageId = transit.Id, version = trackedCase.Version })));
                        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1", JsonSerializer.Serialize(new { caseId, stageId = transit.Id, version = trackedCase.Version })));
                        changed = true;
                    }
                }
            }
            if (stage.Status != "COMPLETED" && OperationsFtlChecklistPolicy.Applies(operation.ModalityCode, opening))
                foreach (var row in tasks.Where(t => t.CaseStageId == stage.Id && t.Status == "COMPLETED" &&
                    rules.Any(r => r.Code == t.RuleCode) && t.CompletionSource == "AUTOMATIC" &&
                    !(stage.DepartmentCode == "COORDINACION_ORIGEN" && OperationsFtlChecklistPolicy.CoordinationAutomatic(t.RuleCode)) &&
                    !OperationsFtlChecklistPolicy.CurrentFacts(t.RuleCode, opening, stageDocuments) &&
                    (removedDocument is null || OperationsFtlChecklistPolicy.CurrentFacts(t.RuleCode, opening, previousDocuments))))
                {
                    row.Status = "PENDING"; row.CompletedBy = null; row.CompletedAtUtc = null; row.CompletionSource = null;
                    row.Version++; row.UpdatedAtUtc = DateTimeOffset.UtcNow; changed = true;
                    OperationsAuditWriter.Case(db,caseId,stage.Id,Guid.Empty,"operations.checklist.evidence.invalidated",null,new { row.Id, row.RuleCode });
                }
            if (removedDocument is not null) continue;
            foreach (var task in tasks.Where(t => t.CaseStageId == stage.Id &&
                (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId) &&
                OperationsStageChecklistPolicy.IsActive(stage.Status) &&
                (t.Status is "PENDING" or "IN_PROGRESS") &&
                !(stage.DepartmentCode == "COORDINACION_ORIGEN" && roadOrigin && OperationsFtlChecklistPolicy.CoordinationAutomatic(t.RuleCode)) &&
                OperationsGeneratedChecklistEvidence.Supports(t.RuleCode) &&
                !(stage.DepartmentCode == "TRANSITO" && OperationsTransitTrackingPolicy.FactManaged(t.RuleCode)) &&
                !(stage.DepartmentCode == "COORDINACION_ORIGEN" && OperationsMaritimeChecklistPolicy.Applies(operation.ModalityCode, opening) && OperationsMaritimeChecklistPolicy.FactAutomatic(t.RuleCode, operation.ModalityCode, opening)) &&
                rules.Any(r => r.Code == t.RuleCode)))
            {
                var source = evidence.FirstOrDefault(a => a.CaseStageId == stage.Id &&
                    a.ActorUserId != Guid.Empty &&
                    OperationsGeneratedChecklistEvidence.Matches(task.RuleCode,a.ActionCode,a.BeforeJson,a.AfterJson,
                        opening,stage.Status,stageLegs,stageDocuments));
                if (source?.ActorUserId is not Guid actor || task.LastAutomaticEventId == source.EventId ||
                    evidence.Any(a => a.CaseStageId == stage.Id && a.OccurredAtUtc >= source.OccurredAtUtc &&
                        a.ActionCode == "operations.checklist.completion.changed" &&
                        OperationsGeneratedChecklistEvidence.IsManualReopen(task.Id,a.AfterJson))) continue;
                task.Status = "COMPLETED"; task.CompletedBy = actor; task.CompletedAtUtc = source.OccurredAtUtc;
                task.CompletionSource = "AUTOMATIC"; task.LastAutomaticEventId = source.EventId;
                task.UpdatedAtUtc = DateTimeOffset.UtcNow; task.Version++; changed = true;
                OperationsAuditWriter.Case(db,caseId,stage.Id,actor,"operations.checklist.automatically-completed",null,
                    new { task.Id, sourceEventId = source.EventId, source.ActionCode, task.CompletedAtUtc });
            }
            if (stage.DepartmentCode != "COORDINACION_ORIGEN" || !OperationsStageChecklistPolicy.IsActive(stage.Status)) continue;
            foreach (var task in tasks.Where(t => t.CaseStageId == stage.Id && (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId) && t.AutomaticTrigger != null && t.Status is "PENDING" or "IN_PROGRESS"))
            {
                if (OperationsMaritimeChecklistPolicy.Applies(operation.ModalityCode, opening) && OperationsMaritimeChecklistPolicy.FactAutomatic(task.RuleCode, operation.ModalityCode, opening)) continue;
                if (task.AutomaticTrigger == OperationsChecklistPolicy.Weight && OperationsCargoMeasurements.Positive(opening["actualWeightKg"]) is null) continue;
                if (task.AutomaticTrigger == OperationsChecklistPolicy.Planning &&
                    OperationsOriginTransitDuration.Calculate(opening["etm"]?.ToString(),opening["eta"]?.ToString()).State != "CALCULATED") continue;
                if (roadOrigin && OperationsFtlChecklistPolicy.CoordinationAutomatic(task.RuleCode)) continue;
                if (task.AutomaticTrigger == OperationsChecklistPolicy.Departure && roadOrigin && !OperationsFtlChecklistPolicy.DepartureCommandReady(operation.ModalityCode, opening)) continue;
                if (task.AutomaticTrigger == OperationsChecklistPolicy.Departure &&
                    !await db.OriginProgress.AnyAsync(p => p.CaseStageId == stage.Id && p.ActualDepartureAtUtc != null && (p.EvidenceStorageFileId != null || p.DepartureSource == "MANUAL_DATE"),ct)) continue;
                var source = evidence.FirstOrDefault(a => a.CaseStageId == stage.Id &&
                    OperationsChecklistPolicy.MatchesEvidence(task.AutomaticTrigger,a.ActionCode,a.AfterJson));
                if (source?.ActorUserId is not Guid actor || actor == Guid.Empty || task.LastAutomaticEventId == source.EventId ||
                    (task.RuleCode == null && source.OccurredAtUtc < task.CreatedAtUtc)) continue;
                task.Status = "COMPLETED"; task.CompletedBy = actor; task.CompletedAtUtc = source.OccurredAtUtc;
                task.CompletionSource = "AUTOMATIC"; task.LastAutomaticEventId = source.EventId;
                task.UpdatedAtUtc = DateTimeOffset.UtcNow; task.Version++; changed = true;
                OperationsAuditWriter.Case(db,caseId,stage.Id,actor,"operations.checklist.automatically-completed",null,
                    new { task.Id, sourceEventId = source.EventId, source.ActionCode, task.CompletedAtUtc });
            }
        }
        if (changed) db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",JsonSerializer.Serialize(new { caseId })));
    }
    public static async Task<RoutingExecutionCheck[]> EvaluateRoutingOriginAsync(OperationsDbContext db,
        OperationsRoutingExecutionStage stage, DynamicRoutingStage? plan, System.Text.Json.Nodes.JsonObject opening,
        RoutingExecutionCheck[] checks, IReadOnlyCollection<OperationsDocument> documents,
        IReadOnlyCollection<OperationsItineraryLeg> legs, OperationsChecklistPolicy.Service[] services, CancellationToken ct)
    {
        if (stage.Kind != "ORIGIN" || !OperationsStageChecklistPolicy.IsActive(stage.Status)) return checks;
        var modality = plan?.Shipment ?? opening["shipmentType"]?.ToString() ?? "";
        var road = plan?.Transport == "ROAD" && modality is ("FTL" or "LTL") ||
            plan?.Transport is null && OperationsFtlChecklistPolicy.Applies(modality, opening);
        var maritime = !road && OperationsMaritimeChecklistPolicy.Applies(modality, opening);
        var air = !road && OperationsAirChecklistPolicy.Applies(modality, opening);
        if (!road && !maritime && !air) return checks;

        opening = (System.Text.Json.Nodes.JsonObject)opening.DeepClone();
        if (road) opening["shipmentType"] = modality;
        if (air) OperationsAirChecklistPolicy.FillItineraryDates(opening, legs);
        var now = DateTimeOffset.UtcNow;
        var progress = await db.OriginProgress.AsNoTracking().SingleOrDefaultAsync(p => p.CaseStageId == stage.Id, ct);
        var departure = OperationsFclChecklistPolicy.DepartureConfirmed(progress, now) ? progress!.ActualDepartureAtUtc :
            legs.FirstOrDefault(l => l.Id == plan?.LegId && l.ActualDepartureAtUtc <= now)?.ActualDepartureAtUtc;
        var prealert = checks.Any(c => c.Code == "ORIGIN_2027_PREALERT") &&
            await db.CaseAuditEntries.AsNoTracking().AnyAsync(a => a.CaseStageId == stage.Id &&
                (a.ActionCode == "operations.origin.prealert.queued" ||
                 a.ActionCode == "operations.origin.prealert.dispatch.registered"), ct);
        var shippingOrder = OperationsFclChecklistPolicy.HasShippingOrder(documents, stage.Id);
        return checks.Select(check =>
        {
            if (check.TransitionOnly || OperationsChecklistPolicy.IsRetiredRule(check.Code) ||
                check.CompletedBy is Guid actor && actor != Guid.Empty && !check.Automatic) return check;
            string[]? missing = null;
            bool complete;
            if (road && (OperationsFtlChecklistPolicy.CoordinationAutomatic(check.Code) || check.Code == "ORIGIN_2027_PREALERT"))
            {
                missing = OperationsFtlChecklistPolicy.MissingFacts(check.Code, opening, documents, departure.HasValue, prealert);
                complete = missing.Length == 0;
            }
            else if (maritime && OperationsMaritimeChecklistPolicy.FactAutomatic(check.Code, modality, opening) &&
                check.Code != "ORIGIN_2027_HANDOVER")
                complete = OperationsMaritimeChecklistPolicy.CurrentFacts(check.Code, modality, opening, now, shippingOrder,
                    departure.HasValue, prealert);
            else if (air && OperationsAirChecklistPolicy.FactAutomatic(check.Code))
                complete = OperationsAirChecklistPolicy.CurrentFacts(check.Code, opening, documents, services);
            else return check;

            if (missing is { Length: 0 }) missing = null;
            if (missing is not null && check.MissingFacts is not null && missing.SequenceEqual(check.MissingFacts))
                missing = check.MissingFacts;
            return check with
            {
                Automatic = true, MissingFacts = missing, Evidence = null,
                CompletedBy = complete ? check.CompletedBy ?? Guid.Empty : null,
                CompletedAt = complete ? check.CompletedAt ?? now : null,
                ActualAt = complete && check.RequiresActual ? departure : null
            };
        }).ToArray();
    }

}
