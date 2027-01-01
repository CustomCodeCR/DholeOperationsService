using System.Data;
using System.Text.Json;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Infrastructure;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Row = Dhole.Operations.Persistence.Cases.OperationsRoutingReconciliation.Row;

namespace Dhole.Operations.Workers.Services;

internal static class OperationsRoutingReconciliationJob
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record Candidate(Guid Id, string Idtra, string Status, long Version, string? ApertureType = null, bool WithQuote = false, bool HasPlan = false, string? Modality = null, string? OpeningData = null);

    private static bool ShouldApply(Row row, bool destinationOnly, bool regionalOnly) => regionalOnly
        ? row.Reasons.Contains(OperationsRoutingReconciliation.RegionalDirectStageSplit)
        : row.Reasons.Contains("MISSING_DESTINATION_SUFFIX") || !destinationOnly && row.Reasons.Any(reason =>
            reason is OperationsLegacyRoutingCorrection.Pending or "DIRECT_MODE_PLAN_RECOVERY" or "RECONCILIATION_REQUIRED"
                or "PRISTINE_LEGACY_DUPLICATE" or "MISSING_PLANNED_INSTANCES" or "OPENING_PLAN_RECOVERY" or "HISTORICAL_PLAN_RECOVERY" or "TERMINAL_PHYSICAL_PLAN_RECOVERY"
                or OperationsRoutingReconciliation.RegionalDirectStageSplit);

    internal static async Task RunAsync(IServiceProvider services, bool apply, CancellationToken ct, bool production)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        var destinationOnly = Environment.GetEnvironmentVariable("DHOLE_ROUTING_DESTINATION_ONLY") == "1";
        var regionalOnly = Environment.GetEnvironmentVariable("DHOLE_ROUTING_REGIONAL_ONLY") == "1";
        var byMode = Environment.GetEnvironmentVariable("DHOLE_ROUTING_BY_MODE") == "1";
        var batched = Environment.GetEnvironmentVariable("DHOLE_ROUTING_BATCHED") == "1";
        var after = Environment.GetEnvironmentVariable("DHOLE_ROUTING_AFTER_CASE");
        Guid? cursor = string.IsNullOrEmpty(after) ? null : Guid.Parse(after);
        Dictionary<Guid, RoutingInput> itineraries = production && !apply
            ? await JsonSerializer.DeserializeAsync<Dictionary<Guid, RoutingInput>>(Console.OpenStandardInput(), Json, ct)
                ?? throw new InvalidOperationException("Expected verified itineraries or an empty object.")
            : [];
        Row[] applied = [];
        if (apply)
        {
            var baseline = await JsonSerializer.DeserializeAsync<Row[]>(Console.OpenStandardInput(), Json, ct)
                ?? throw new InvalidOperationException("A read-only diagnosis is required.");
            if ((!batched && baseline.Length == 0) || (batched && baseline.Length > 200) || baseline.Any(row => row.Changed) ||
                baseline.Select(row => row.CaseId).Distinct().Count() != baseline.Length)
                throw new InvalidOperationException("Invalid read-only diagnosis.");
            var changes = new List<Row>();
            foreach (var row in baseline.Where(row => ShouldApply(row, destinationOnly, regionalOnly)))
                changes.Add(await InspectAsync(services, new(row.CaseId, row.Idtra, row.CaseStatus ?? "ACTIVE", row.Version),
                    true, ct, destinationOnly, production ? row.VerifiedItinerary : null, production, byMode));
            applied = changes.ToArray();
        }

        var diagnosis = new List<Row>();
        while (!batched || !apply)
        {
            var page = db.Cases.AsNoTracking();
            if (cursor is Guid lastId) page = page.Where(c => c.Id.CompareTo(lastId) > 0);
            var candidates = await page.OrderBy(c => c.Id).Take(200)
                .Select(c => new Candidate(c.Id, c.Idtra, c.Status, c.Version, c.ApertureType,
                    c.SourceQuoteId.HasValue || db.CaseQuoteLinks.Any(l => l.CaseId == c.Id && l.Status == "ACCEPTED"),
                    db.RoutingExecutions.Any(r => r.CaseId == c.Id), c.ModalityCode,
                    production || byMode && c.ModalityCode == "LCL" ? c.OpeningDataJson : null)).ToArrayAsync(ct);
            if (candidates.Length == 0) break;
            var inspected = new Row[candidates.Length];
            await Parallel.ForEachAsync(Enumerable.Range(0, candidates.Length),
                new ParallelOptions { MaxDegreeOfParallelism = batched ? 4 : 1, CancellationToken = ct }, async (i, token) =>
                {
                    var candidate = candidates[i];
                    var itinerary = itineraries.GetValueOrDefault(candidate.Id);
                    var opening = candidate.OpeningData is null ? null :
                        OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(candidate.OpeningData));
                    RoutingScopePoint? OpeningPoint(string role)
                    {
                        var label = opening?[role]?.ToString();
                        var code = opening?[role + "CatalogCode"]?.ToString();
                        var id = opening?[role + "CatalogId"]?.ToString();
                        return OperationsCommercialRoutingScope.HasPod(label, code, id)
                            ? new(Guid.TryParse(id, out var value) ? value : Guid.Empty, label ?? "", code ?? "",
                                opening?[role + "CountryCode"]?.ToString()) : null;
                    }
                    var inScope = OperationsOriginRouting.RoutingModality(candidate.Modality ?? "") is "FTL" or "LTL" or "AIR" ||
                        opening is not null && OperationsOriginTransport.Normalize(opening["transportType"]?.ToString(), "LCL") == "AIR";
                    var result = byMode && !inScope
                        ? new Row(candidate.Id, candidate.Idtra, candidate.Version, new(null, null, null, null), new(null, null, null, null),
                            new(null, null, null, null), "FUERA_DE_ALCANCE", "FUERA_DE_ALCANCE", [], false)
                        : await InspectAsync(services, candidate, false, token, destinationOnly, itinerary, production, byMode);
                    inspected[i] = result with
                    {
                        ApertureType = candidate.ApertureType, CaseStatus = candidate.Status,
                        WithQuote = candidate.WithQuote, HasPlan = candidate.HasPlan, VerifiedItinerary = itinerary,
                        Modality = candidate.Modality, Incoterm = result.Incoterm ?? opening?["incoterm"]?.ToString(),
                        Pol = result.Pol ?? OpeningPoint("pol"), Poe = result.Poe ?? OpeningPoint("poe"),
                        PreviousPod = OpeningPoint("pod")
                    };
                });
            diagnosis.AddRange(inspected);
            cursor = candidates[^1].Id;
            if (batched) break;
        }

        if (!apply)
        {
            if (batched)
                Console.WriteLine(JsonSerializer.Serialize(new { rows = diagnosis, total = await db.Cases.CountAsync(ct) }, Json));
            else Console.WriteLine(JsonSerializer.Serialize(diagnosis, Json));
            return;
        }

        var evidence = new List<object>();
        foreach (var row in applied.Where(row => row.Changed))
        {
            if (row.DataCorrection is { Applied: true } correction)
            {
                var correctionAuditPayload = JsonSerializer.Serialize(new { correction.Version });
                var correctionAudit = await db.CaseAuditEntries.AsNoTracking().AnyAsync(a => a.CaseId == row.CaseId &&
                    a.ActionCode == OperationsLegacyRoutingCorrection.AuditAction && a.AfterJson != null &&
                    EF.Functions.JsonContains(a.AfterJson, correctionAuditPayload), ct);
                var correctionPayload = JsonSerializer.Serialize(new { caseId = row.CaseId, version = correction.Version });
                var messages = await db.OutboxMessages.AsNoTracking()
                    .Where(m => m.EventName == "operations.case.updated.v1" && EF.Functions.JsonContains(m.PayloadJson, correctionPayload))
                    .Select(m => m.ProcessedAtUtc).ToArrayAsync(ct);
                evidence.Add(new { row.CaseId, correction.Version, audit = correctionAudit, outboxCount = messages.Length,
                    published = messages.Length == 1 && messages[0].HasValue });
                if (row.Version == correction.Version) continue;
            }
            if (row.Finding == "RUTA_HISTORICA_INCOMPLETA")
            {
                var auditEvent = await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseId == row.CaseId &&
                    a.ActionCode == OperationsRoutingReconciliation.HistoricalAuditAction)
                    .OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.Id).Select(a => (Guid?)a.EventId).FirstOrDefaultAsync(ct);
                var historicalPayload = JsonSerializer.Serialize(new { eventId = auditEvent });
                var messages = await db.OutboxMessages.AsNoTracking()
                    .Where(m => m.EventName == "audit.event.registered" && EF.Functions.JsonContains(m.PayloadJson, historicalPayload))
                    .Select(m => m.ProcessedAtUtc).ToArrayAsync(ct);
                evidence.Add(new { row.CaseId, row.Version, audit = auditEvent.HasValue, outboxCount = messages.Length,
                    published = messages.Length == 1 && messages[0].HasValue });
                continue;
            }
            var auditPayload = JsonSerializer.Serialize(new { row.Version });
            var audit = await db.CaseAuditEntries.AsNoTracking().AnyAsync(a => a.CaseId == row.CaseId &&
                a.ActionCode == OperationsRoutingReconciliation.AuditAction && a.AfterJson != null &&
                EF.Functions.JsonContains(a.AfterJson, auditPayload), ct);
            var payload = JsonSerializer.Serialize(new { caseId = row.CaseId, version = row.Version });
            var outbox = await db.OutboxMessages.AsNoTracking()
                .Where(m => m.EventName == "operations.case.updated.v1" && EF.Functions.JsonContains(m.PayloadJson, payload))
                .Select(m => m.ProcessedAtUtc).ToArrayAsync(ct);
            evidence.Add(new { row.CaseId, row.Version, audit, outboxCount = outbox.Length,
                published = outbox.Length == 1 && outbox[0].HasValue });
        }
        Console.WriteLine(JsonSerializer.Serialize(new { applied, diagnosis, evidence }, Json));
    }

    internal static async Task RecoverRegionalCaseAsync(IServiceProvider services, Guid caseId, string idtra, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        var candidate = await db.Cases.AsNoTracking().Where(c => c.Id == caseId && c.Idtra == idtra)
            .Select(c => new Candidate(c.Id, c.Idtra, c.Status, c.Version)).SingleOrDefaultAsync(ct);
        if (candidate is null)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { caseId, idtra, result = "EXPEDIENTE_AUSENTE" }, Json));
            return;
        }
        async Task<object> StagesAsync()
        {
            var stages = await db.RoutingExecutionStages.AsNoTracking().Where(s => s.CaseId == caseId &&
                s.Status != "SUPERSEDED" && s.Status != "SKIPPED").OrderBy(s => s.Sequence).ToArrayAsync(ct);
            var state = await db.RoutingExecutions.Where(r => r.CaseId == caseId).Select(r => r.State).SingleOrDefaultAsync(ct);
            var plan = stages.Select(s =>
            {
                var definition = JsonSerializer.Deserialize<DynamicRoutingStage>(s.PlanJson);
                return new { s.Id, s.Kind, s.DepartmentCode, s.Status, s.Sequence, s.TeamId,
                    locationRole = definition?.LocationRole, location = definition?.LocationLabel, legId = definition?.LegId };
            });
            var legacy = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == caseId && s.Status != "SKIPPED")
                .Select(s => new { s.Id, s.DepartmentCode, s.Status, s.TeamId }).ToArrayAsync(ct);
            return new { state, plan, legacy };
        }

        var before = await StagesAsync();
        Console.WriteLine(JsonSerializer.Serialize(new { caseId, idtra, before }, Json));
        var diagnosis = await InspectAsync(services, candidate, false, ct, destinationOnly: false);
        Row? recovery = null;
        if (diagnosis.Reasons.Contains(OperationsRoutingReconciliation.RegionalDirectStageSplit))
            recovery = await InspectAsync(services, candidate, true, ct, destinationOnly: false);
        var after = await StagesAsync();
        var result = recovery ?? diagnosis;
        Console.WriteLine(JsonSerializer.Serialize(new { caseId, idtra, before, after, result.Result, result.Reasons,
            result.Version, result.Changed }, Json));
    }

    private static async Task<Row> InspectAsync(IServiceProvider services, Candidate candidate, bool apply, CancellationToken ct,
        bool destinationOnly, RoutingInput? itinerary = null, bool production = false, bool preserveResponsible = false)
    {
        if (!production || destinationOnly || Environment.GetEnvironmentVariable("DHOLE_ROUTING_DATA_CORRECTION") != "1")
            return await InspectRouteAsync(services, candidate, apply, ct, destinationOnly, itinerary, production, preserveResponsible);
        var row = await InspectRouteAsync(services, candidate, false, ct, destinationOnly, itinerary, production, preserveResponsible);
        if (row.Result != "ERROR" && !row.Reasons.Contains("CONCURRENT_CASE_UPDATE"))
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
            var resolver = scope.ServiceProvider.GetRequiredService<IOperationsRouteCountryResolver>();
            var incoterms = scope.ServiceProvider.GetRequiredService<OperationsIncotermCatalog>();
            Task<OpeningRoutingPlan> Resolve(OperationsCase operation, CancellationToken token) =>
                OperationsOpeningRouting.ResolveAsync(db, operation, resolver.ResolveRoutingLocationsAsync, token,
                    historical: true, resolveIncoterms: incoterms.ResolveRoutingAsync, proposed: itinerary);
            OperationsLegacyRoutingCorrection.Correction? correction;
            try { correction = await OperationsLegacyRoutingCorrection.InspectAsync(db, candidate.Id, candidate.Version, apply, Resolve, ct); }
            catch (DbUpdateConcurrencyException) { correction = null; }
            catch (Exception e) when (e is DbUpdateException or NpgsqlException or JsonException or HttpRequestException)
            {
                return row with { Result = "ERROR", Reasons = ["ROUTING_DATA_CORRECTION_" + e.GetType().Name] };
            }
            if (correction is null)
                return row with { Result = "REVISION_POR_PROGRESO", Reasons = ["CONCURRENT_CASE_UPDATE"] };
            if (correction.HasChanges)
            {
                if (!apply) return row with { DataCorrection = correction, Reasons = [.. row.Reasons, OperationsLegacyRoutingCorrection.Pending] };
                var revised = candidate with { Version = correction.Version };
                var outcome = await InspectRouteAsync(services, revised, false, ct, destinationOnly, itinerary, production, preserveResponsible);
                if (ShouldApply(outcome, destinationOnly, false))
                    outcome = await InspectRouteAsync(services, revised, true, ct, destinationOnly, itinerary, production, preserveResponsible);
                return outcome with { DataCorrection = correction, Changed = true };
            }
        }
        return apply && ShouldApply(row, destinationOnly,
            Environment.GetEnvironmentVariable("DHOLE_ROUTING_REGIONAL_ONLY") == "1")
            ? await InspectRouteAsync(services, candidate, true, ct, destinationOnly, itinerary, production, preserveResponsible) : row;
    }

    private static async Task<Row> InspectRouteAsync(IServiceProvider services, Candidate candidate, bool apply, CancellationToken ct, bool destinationOnly, RoutingInput? itinerary = null, bool production = false,
        bool preserveResponsible = false)
    {
        var empty = new OperationsRoutingReconciliation.Owner(null, null, null, null);
        Row Pending(string result, params string[] reasons) =>
            new(candidate.Id, candidate.Idtra, candidate.Version, empty, empty, empty, result, result, reasons, false);
        static List<string> MissingOpeningFields(OperationsCase record)
        {
            var missing = OperationsOpeningDraftPolicy.MissingFields(record.ModalityCode, record.OpeningDataJson,
                record.ApertureType == "MANUAL").Select(field => "MISSING_OPENING_FIELD:" + field).ToList();
            if (record.AccountId == Guid.Empty) missing.Add("MISSING_OPENING_FIELD:accountId");
            if (record.ExecutiveUserId == Guid.Empty) missing.Add("MISSING_OPENING_FIELD:executiveUserId");
            return missing;
        }

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        var resolver = scope.ServiceProvider.GetRequiredService<IOperationsRouteCountryResolver>();
        var incoterms = scope.ServiceProvider.GetRequiredService<OperationsIncotermCatalog>();
        Task<OpeningRoutingPlan> Resolve(OperationsCase operation, CancellationToken token) =>
            OperationsOpeningRouting.ResolveAsync(db, operation, resolver.ResolveRoutingLocationsAsync,
                token, historical: true, resolveIncoterms: incoterms.ResolveRoutingAsync, proposed: itinerary);

        if (itinerary is not null && (itinerary.Legs is not { Length: > 0 and <= 100 } || itinerary.Legs.Any(leg => leg is null)))
            return Pending("DATOS_INSUFICIENTES", "INVALID_VERIFIED_ITINERARY");

        try
        {
            if (candidate.Status is "ACTIVE" or "OPEN" or "APERTURA_VALIDADA")
                return await OperationsRoutingReconciliation.ReconcileAsync(db, candidate.Id, null, apply, Resolve,
                    scope.ServiceProvider.GetRequiredService<IOperationsAssignmentEligibility>(), ct, candidate.Version, destinationOnly, production: production, preserveResponsible: production || preserveResponsible)
                    ?? Pending("REVISION_POR_PROGRESO", "CONCURRENT_CASE_UPDATE");

            if (candidate.Status == "PENDING_VALIDATION" && !destinationOnly)
            {
                var draft = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c =>
                    c.Id == candidate.Id && c.Version == candidate.Version && c.Status == candidate.Status, ct);
                if (draft is null) return Pending("REVISION_POR_PROGRESO", "CONCURRENT_CASE_UPDATE");
                var prerequisites = MissingOpeningFields(draft);
                if (!production && prerequisites.Count > 0) return Pending("DATOS_INSUFICIENTES", prerequisites.ToArray());
                return await OperationsRoutingReconciliation.ReconcileAsync(db, candidate.Id, null, apply, Resolve,
                    scope.ServiceProvider.GetRequiredService<IOperationsAssignmentEligibility>(), ct, candidate.Version,
                    missingInstancesOnly: true, production: production, preserveResponsible: production) ?? Pending("REVISION_POR_PROGRESO", "CONCURRENT_CASE_UPDATE");
            }

            if (candidate.Status is "COMPLETED" or "CANCELLED" or "CLOSED")
                return await OperationsRoutingReconciliation.ReconcileHistoricalAsync(db, candidate.Id, apply, Resolve, ct, candidate.Version,
                    production && Environment.GetEnvironmentVariable("DHOLE_ROUTING_DATA_CORRECTION") == "1")
                    ?? Pending("REVISION_POR_PROGRESO", "CONCURRENT_CASE_UPDATE");

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
            var record = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == candidate.Id && c.Version == candidate.Version, ct);
            if (record is null) return Pending("REVISION_POR_PROGRESO", "CONCURRENT_CASE_UPDATE");
            var missing = MissingOpeningFields(record);
            var plan = await Resolve(record, ct);
            missing.AddRange(plan.Plan.ReviewReasons);
            return (missing.Count > 0 ? Pending("DATOS_INSUFICIENTES", missing.ToArray()) :
                Pending("APERTURA_PENDIENTE", "OPENING_VALIDATION_INCOMPLETE")) with
            {
                ProposedPlan = production ? plan.Plan : null, Incoterm = plan.Commercial?.Incoterm,
                Pol = plan.Commercial?.Pol, Poe = plan.Commercial?.Poe, Pod = plan.Commercial?.Pod
            };
        }
        catch (Exception e) when (e is DbUpdateConcurrencyException ||
            e is PostgresException { SqlState: "40001" or "40P01" } ||
            e is DbUpdateException { InnerException: PostgresException { SqlState: "40001" or "40P01" } })
        {
            return Pending("REVISION_POR_PROGRESO", "CONCURRENT_CASE_UPDATE");
        }
        catch (JsonException)
        {
            return Pending("DATOS_INSUFICIENTES", "INVALID_PERSISTED_ROUTING_DATA");
        }
        catch (Exception e) when (e is DbUpdateException or NpgsqlException or HttpRequestException ||
            e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Pending("ERROR", "ROUTING_RECONCILIATION_" + e.GetType().Name);
        }
    }
}
