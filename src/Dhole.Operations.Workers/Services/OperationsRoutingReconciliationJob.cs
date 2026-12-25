using System.Text.Json;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Infrastructure;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dhole.Operations.Workers.Services;

internal static class OperationsRoutingReconciliationJob
{
    private sealed record Candidate(Guid Id, string Idtra, long Version);

    internal static async Task RunAsync(IServiceProvider services, Guid draftCaseId, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        var candidates = await OperationsRoutingReconciliation.Active(db).AsNoTracking().OrderBy(c => c.Idtra).ThenBy(c => c.Id)
            .Select(c => new Candidate(c.Id, c.Idtra, c.Version)).ToArrayAsync(ct);
        var initial = await ProcessAsync(services, candidates, ct);
        var resolver = scope.ServiceProvider.GetRequiredService<IOperationsRouteCountryResolver>();
        var incoterms = scope.ServiceProvider.GetRequiredService<OperationsIncotermCatalog>();
        var draftPrepared = await PrepareDraftAsync(db, resolver, incoterms, draftCaseId, ct);
        db.ChangeTracker.Clear();
        var draft = await ReadDraftAsync(db, resolver, incoterms, draftCaseId, ct);
        var changed = initial.Where(row => row.Changed).ToArray();
        var evidence = new List<object>();
        foreach (var row in changed)
        {
            var values = JsonSerializer.Serialize(new { row.Version });
            var audit = await db.CaseAuditEntries.AsNoTracking().AnyAsync(a => a.CaseId == row.CaseId &&
                a.ActionCode == OperationsRoutingReconciliation.AuditAction && a.AfterJson != null &&
                EF.Functions.JsonContains(a.AfterJson, values), ct);
            var payload = JsonSerializer.Serialize(new { caseId = row.CaseId, version = row.Version });
            var message = db.OutboxMessages.AsNoTracking().Where(m => m.EventName == "operations.case.updated.v1" &&
                EF.Functions.JsonContains(m.PayloadJson, payload)).Select(m => m.ProcessedAtUtc);
            var outbox = await message.ToArrayAsync(ct);
            for (var attempt = 0; attempt < 5 && outbox.Length == 1 && !outbox[0].HasValue; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                outbox = await message.ToArrayAsync(ct);
            }
            evidence.Add(new { row.Idtra, row.Version, audit, outboxCount = outbox.Length,
                streamPublished = outbox.Length > 0 && outbox.All(at => at.HasValue) });
        }
        var verification = await ProcessAsync(services, candidates, ct);
        var pending = verification.Where(r => r.Result != "CORRECTO").Select(r => r.CaseId).ToArray();
        var caseFacts = await db.Cases.AsNoTracking().Where(c => pending.Contains(c.Id))
            .Select(c => new { c.Id, c.Idtra, c.OpeningDataJson, c.OriginCountryCode, c.DestinationCountryCode }).ToArrayAsync(ct);
        var routeFacts = await db.ItineraryLegs.AsNoTracking().Where(l => pending.Contains(l.CaseId) && l.Status != "CANCELLED")
            .OrderBy(l => l.Sequence).Select(l => new { l.CaseId, l.Id, l.FromLocationId, l.ToLocationId, l.FromLabel, l.ToLabel,
                l.TransportCode, l.DestinationKind, l.Status, l.TransitStageId, l.DestinationStageId }).ToArrayAsync(ct);
        var workspaceFacts = await db.CaseStages.AsNoTracking().Where(s => pending.Contains(s.CaseId) &&
            s.DepartmentCode != "APERTURAS" && s.DepartmentCode != "DOCUMENTACION" && s.DepartmentCode != "FINANZAS")
            .Select(s => new { s.CaseId, s.Id, s.DepartmentCode, s.Status, s.TeamId }).ToArrayAsync(ct);
        var missingEvidence = caseFacts.Select(record =>
        {
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(record.OpeningDataJson));
            return new { record.Idtra, record.OriginCountryCode, record.DestinationCountryCode,
                opening = new[] { "incoterm", "incotermName", "operationDirection", "shipmentType", "transportType",
                    "pol", "poe", "pod", "polCatalogCode", "poeCatalogCode", "podCatalogCode", "entryCountryCode" }
                    .ToDictionary(k => k, k => opening[k]?.ToString()),
                itinerary = routeFacts.Where(l => l.CaseId == record.Id), workspaces = workspaceFacts.Where(s => s.CaseId == record.Id) };
        });
        Console.WriteLine(JsonSerializer.Serialize(new { initial, verification, draft, draftPrepared, evidence, missingEvidence,
            idempotent = verification.All(row => !row.Changed) }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    private static async Task<OperationsRoutingReconciliation.Row[]> ProcessAsync(IServiceProvider services,
        Candidate[] candidates, CancellationToken ct)
    {
        var rows = new List<OperationsRoutingReconciliation.Row>();
        foreach (var candidate in candidates)
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
            var resolver = scope.ServiceProvider.GetRequiredService<IOperationsRouteCountryResolver>();
            var eligibility = scope.ServiceProvider.GetRequiredService<IOperationsAssignmentEligibility>();
            var empty = new OperationsRoutingReconciliation.Owner(null, null, null, null);
            OperationsRoutingReconciliation.Row Pending(string result, string reason) =>
                new(candidate.Id, candidate.Idtra, candidate.Version, empty, empty, empty, result, result, [reason], false);
            try
            {
                var row = await OperationsRoutingReconciliation.ReconcileAsync(db, candidate.Id, null, true,
                    (operation, token) => ResolveAsync(db, resolver, scope.ServiceProvider.GetRequiredService<OperationsIncotermCatalog>(), operation, token), eligibility, ct);
                rows.Add(row ?? Pending("REVISION_POR_PROGRESO", "CASE_NO_LONGER_ACTIVE"));
            }
            catch (Exception e) when (e is DbUpdateConcurrencyException ||
                e is PostgresException { SqlState: "40001" or "40P01" } ||
                e is DbUpdateException { InnerException: PostgresException { SqlState: "40001" or "40P01" } })
            {
                rows.Add(Pending("REVISION_POR_PROGRESO", "CONCURRENT_CASE_UPDATE"));
            }
            catch (JsonException)
            {
                rows.Add(Pending("DATOS_INSUFICIENTES", "INVALID_PERSISTED_ROUTING_DATA"));
            }
        }
        return rows.ToArray();
    }

    private static async Task<bool> PrepareDraftAsync(
        OperationsDbContext db, IOperationsRouteCountryResolver resolver, OperationsIncotermCatalog incoterms, Guid id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var key = "operations-collaboration:" + id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id && c.Status == "DRAFT", ct);
        if (operation is null || await OperationsRoutingExecutionStore.OwnsExecutionAsync(db, id, ct)) return false;
        var routing = await ResolveAsync(db, resolver, incoterms, operation, ct);
        if (routing.Plan.RequiresReview) return false;
        var previousVersion = await db.RoutingExecutions.Where(r => r.CaseId == id).Select(r => (long?)r.Version).SingleOrDefaultAsync(ct);
        if (await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, operation, routing, null, ct) is not null) return false;
        var version = await db.RoutingExecutions.Where(r => r.CaseId == id).Select(r => r.Version).SingleAsync(ct);
        if (version == previousVersion) return false;
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = id, version = operation.Version, companyId = operation.CompanyId })));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    private static async Task<object?> ReadDraftAsync(OperationsDbContext db, IOperationsRouteCountryResolver resolver, OperationsIncotermCatalog incoterms, Guid id, CancellationToken ct)
    {
        var record = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (record is null) return null;
        var manual = record.ApertureType == "MANUAL";
        var missing = OperationsOpeningDraftPolicy.MissingFields(record.ModalityCode, record.OpeningDataJson, manual).ToList();
        if (record.AccountId == Guid.Empty) missing.Add("accountId");
        if (record.ExecutiveUserId == Guid.Empty) missing.Add("executiveUserId");
        if (string.IsNullOrWhiteSpace(record.ModalityCode)) missing.Add("modality");
        var stage = await db.CaseStages.AsNoTracking().SingleOrDefaultAsync(s => s.CaseId == id && s.DepartmentCode == "APERTURAS", ct);
        var reviews = await db.ApertureValidations.AsNoTracking().Where(v => v.CaseStageId == (stage == null ? Guid.Empty : stage.Id))
            .OrderBy(v => v.Slot).Select(v => new { v.Slot, v.Status }).ToArrayAsync(ct);
        var pending = await db.CaseTasks.AsNoTracking().Where(t => t.CaseId == id &&
            t.CaseStageId == (stage == null ? Guid.Empty : stage.Id) && t.Status == "PENDING" && t.IsBlocking)
            .Select(t => t.RuleCode ?? "MANUAL_CHECKLIST_TASK").Distinct().OrderBy(t => t).ToArrayAsync(ct);
        var plan = await ResolveAsync(db, resolver, incoterms, record, ct);
        var routeState = await db.RoutingExecutions.AsNoTracking().Where(r => r.CaseId == id).Select(r => r.State).SingleOrDefaultAsync(ct);
        var persistedStages = await db.RoutingExecutionStages.AsNoTracking().Where(s => s.CaseId == id && s.Status != "SUPERSEDED")
            .OrderBy(s => s.Sequence).Select(s => new { s.Id, s.Kind, s.Status, s.TeamId, s.AssigneeId, s.ChecklistJson }).ToArrayAsync(ct);
        return new { record.Idtra, record.Status, record.Version, record.ApertureType, record.ModalityCode,
            openingStage = stage?.Status, apertureTeamAssigned = stage?.TeamId.HasValue == true, reviews, missing, pending,
            incoterm = plan.Commercial?.Incoterm, plan.Plan.ReviewReasons, routeState,
            points = new[] { plan.Commercial?.Pol, plan.Commercial?.Poe, plan.Commercial?.Pod }, plan.Commercial?.ServiceCodes,
            persistedStages = persistedStages.Select(s => new { s.Id, s.Kind, s.Status, s.TeamId, s.AssigneeId,
                checklistCount = (JsonSerializer.Deserialize<RoutingExecutionCheck[]>(s.ChecklistJson) ?? []).Length }),
            stages = plan.Plan.Stages.Select(s => new { s.Sequence, s.Kind, s.Country, s.Department, s.TeamName }) };
    }

    private static Task<OpeningRoutingPlan> ResolveAsync(OperationsDbContext db, IOperationsRouteCountryResolver resolver,
        OperationsIncotermCatalog incoterms, OperationsCase operation, CancellationToken ct) =>
        OperationsOpeningRouting.ResolveAsync(db, operation,
            (ids, anchors, token) => resolver.ResolveRoutingLocationsAsync(ids, anchors, token), ct, historical: true, resolveIncoterms: incoterms.ResolveRoutingAsync);
}
