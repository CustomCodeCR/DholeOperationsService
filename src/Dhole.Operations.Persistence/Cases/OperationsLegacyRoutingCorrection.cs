using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

public static class OperationsLegacyRoutingCorrection
{
    public const string AuditAction = "operations.routing.legacy-data.v1";
    public const string Pending = "PERSIST_VERIFIED_ROUTING_FACTS";

    public sealed record Correction(long Version, Dictionary<string, string> Facts, bool Applied)
    {
        public Guid[] EquipmentLineIds { get; init; } = [];
        public Guid[] ServiceLineIds { get; init; } = [];
        public bool HasChanges => Facts.Count != 0 || EquipmentLineIds.Length != 0 || ServiceLineIds.Length != 0;
    }

    public static async Task<Correction?> InspectAsync(OperationsDbContext db, Guid id, long version, bool apply,
        Func<OperationsCase, CancellationToken, Task<OpeningRoutingPlan>> resolve, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(
            apply ? IsolationLevel.ReadCommitted : IsolationLevel.RepeatableRead, ct);
        if (apply)
            await OperationsChecklistSynchronizer.LockAsync(db, id, ct);
        else
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);

        var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id && c.Version == version, ct);
        if (operation is null) return null;
        // PostgreSQL protects cancelled aggregates from any update, including routing facts.
        if (operation.Status == "CANCELLED") return new(version, [], false);

        var original = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        var opening = OperationsOriginDetails.ReadShared(original);
        var routing = await resolve(operation, ct);
        var updates = new Dictionary<string, string>();
        string? Read(string key) => opening[key]?.ToString();
        bool HasPoint(string role) => OperationsCommercialRoutingScope.HasPod(
            Read(role), Read(role + "CatalogCode"), Read(role + "CatalogId"));

        void RecoverPoint(string role, RoutingScopePoint point, bool inherit = false)
        {
            var key = role + "CatalogId";
            if (Guid.TryParse(Read(key), out var existing) && existing != Guid.Empty ||
                routing.VerifiedLocations?.GetValueOrDefault(point.Id) is not { } verified) return;
            var id = verified.CanonicalId ?? verified.Id;
            if (id == Guid.Empty) return;

            updates[key] = id.ToString("D");
            if (string.IsNullOrWhiteSpace(Read(role))) updates[role] = verified.Label;
            if (string.IsNullOrWhiteSpace(Read(role + "CatalogCode")) && !string.IsNullOrWhiteSpace(point.Code))
                updates[role + "CatalogCode"] = point.Code;
            if (role == "pod" && inherit && string.IsNullOrWhiteSpace(Read("podCountryCode")))
                updates["podCountryCode"] = verified.CountryCode;
        }

        if (routing.Commercial is { } commercial)
        {
            RecoverPoint("pol", commercial.Pol);
            RecoverPoint("poe", commercial.Poe);
            if (commercial.Pod is { } pod && (!commercial.PodInherited || !HasPoint("pod") &&
                OperationsCommercialRoutingScope.CanInheritPod(operation.ModalityCode, commercial.ShipmentMode, commercial.TransportType)))
                RecoverPoint("pod", pod, commercial.PodInherited);
            if (commercial.Incoterm is { Length: 3 } incoterm &&
                new[] { "incoterm", "incotermId", "incotermCode", "incotermCatalogCode", "incotermName" }
                    .All(key => string.IsNullOrWhiteSpace(Read(key))))
                updates["incoterm"] = incoterm;

        }
        var snapshot = operation.SourceQuoteId.HasValue
            ? await OperationsRoutingExecutionStore.ReadCurrentSnapshotAsync(db, operation, ct) : null;
        var (equipment, services) = await RecoverQuoteLinesAsync(db, operation, opening, snapshot, ct);
        var correction = new Correction(version, updates, apply)
        {
            EquipmentLineIds = equipment.Select(e => e.Id).ToArray(),
            ServiceLineIds = services.Select(s => s.Id).ToArray()
        };
        if (!correction.HasChanges) return correction with { Applied = false };

        var route = await db.RoutingExecutions.SingleOrDefaultAsync(r => r.CaseId == id, ct);
        var current = route is not null && await OperationsRoutingExecutionStore.CurrentAsync(db, operation, route, ct);
        var previous = updates.Keys.ToDictionary(key => key, Read);
        if (updates.Count != 0)
        {
            foreach (var (key, value) in updates) original[key] = value;
            operation.OpeningDataJson = original.ToJsonString();
            var revised = await resolve(operation, ct);
            if (!OperationsRoutingReconciliation.SamePlan(routing.Plan, revised.Plan))
            {
                operation.OpeningDataJson = db.Entry(operation).Property(c => c.OpeningDataJson).OriginalValue;
                updates.Clear();
            }
        }
        if (!correction.HasChanges || !apply) return correction with { Applied = false };
        if (current && route is not null && updates.Count != 0)
        {
            route.Fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, route.SnapshotId);
            route.Version++;
        }
        db.CaseEquipmentLines.AddRange(equipment);
        db.CaseServiceLines.AddRange(services);

        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, id, null, null, AuditAction, previous,
            new { operation.Version, facts = updates, snapshotId = snapshot?.Id, correction.EquipmentLineIds, correction.ServiceLineIds });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = id, version = operation.Version, companyId = operation.CompanyId })));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return correction with { Version = operation.Version };
    }

    private static async Task<(OperationsCaseEquipmentLine[] Equipment, OperationsCaseServiceLine[] Services)> RecoverQuoteLinesAsync(
        OperationsDbContext db, OperationsCase operation, JsonObject opening, OperationsAcceptedQuoteSnapshot? snapshot, CancellationToken ct)
    {
        if (snapshot is null) return ([], []);
        var quote = OperationsCargoMeasurements.Parse(snapshot.SnapshotJson);
        var equipment = new List<OperationsCaseEquipmentLine>();
        var services = new List<OperationsCaseServiceLine>();
        static string Text(JsonObject data, string key) => data[key]?.ToString().Trim() ?? "";
        static Guid Id(JsonObject data, string key) => Guid.TryParse(Text(data, key), out var id) ? id : Guid.Empty;
        static int Quantity(JsonObject data) => int.TryParse(Text(data, "quantity"), out var quantity) ? quantity : 0;
        var commercialChanges = await db.CaseAuditEntries.AsNoTracking().AnyAsync(a => a.CaseId == operation.Id &&
            a.OccurredAtUtc >= snapshot.AcceptedAtUtc && (a.ActionCode == "operations.routing.modification.applied" ||
                a.ActionCode == "operations.commercial-field.changed"), ct);
        var groups = (opening["equipment"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        var units = (opening["equipmentUnits"] as JsonArray)?.Count ?? 0;
        if (quote["equipment"] is JsonArray quoted && quoted.Count > 0 &&
            (groups.Length == quoted.Count || groups.Length == 0 && units == 0 && !commercialChanges &&
                !await db.CaseAuditEntries.AnyAsync(a => a.CaseId == operation.Id &&
                    (a.ActionCode == "operations.origin.equipment-plan.updated" ||
                     a.ActionCode == "operations.origin.planning.updated"), ct)) &&
            !await db.CaseEquipmentLines.AnyAsync(e => e.CaseId == operation.Id, ct))
        {
            foreach (var item in quoted.OfType<JsonObject>())
            {
                var id = Id(item, "equipmentId");
                var code = Text(item, "equipmentCode");
                var name = Text(item, "equipmentName");
                var quantity = Quantity(item);
                if (id == Guid.Empty || code.Length is < 1 or > 50 || name.Length is < 1 or > 200 || quantity <= 0 ||
                    equipment.Any(e => e.EquipmentTypeId == id) ||
                    groups.Length != 0 && groups.Count(e => Quantity(e) == quantity &&
                        (Id(e, "equipmentId") == id || Id(e, "equipmentCatalogId") == id ||
                         Id(e, "equipmentId") == Guid.Empty && Id(e, "equipmentCatalogId") == Guid.Empty &&
                            Text(e, "equipmentType").Equals(code, StringComparison.OrdinalIgnoreCase))) != 1) break;
                equipment.Add(new() { CaseId = operation.Id, EquipmentTypeId = id, EquipmentCode = code, EquipmentName = name,
                    Quantity = quantity, UnitWeightsKgJson = item["unitWeightsKg"] is JsonArray weights ? weights.ToJsonString() : "[]" });
            }
            if (equipment.Count != quoted.Count) equipment.Clear();
        }
        if (quote["services"] is JsonArray contracted)
        {
            var codes = (opening["serviceSelections"] as JsonArray)?.OfType<JsonObject>()
                .Select(s => Text(s, "code")).Where(s => s.Length != 0).ToHashSet(StringComparer.OrdinalIgnoreCase)
                ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var existing = await db.CaseServiceLines.AsNoTracking().Where(s => s.CaseId == operation.Id).ToArrayAsync(ct);
            foreach (var item in contracted.OfType<JsonObject>())
            {
                var id = Id(item, "serviceId");
                var code = Text(item, "serviceCode");
                var name = Text(item, "serviceName");
                if (id == Guid.Empty || code.Length is < 1 or > 60 || name.Length is < 1 or > 200 ||
                    !codes.Contains(code) && (commercialChanges || codes.Count != 0) ||
                    existing.Concat(services).Any(s => s.PricingServiceId == id || s.ServiceCode.Equals(code, StringComparison.OrdinalIgnoreCase)))
                    continue;
                services.Add(new() { CaseId = operation.Id, PricingServiceId = id, ServiceCode = code, ServiceName = name,
                    CreatedBy = operation.CreatedBy });
            }
        }
        return (equipment.ToArray(), services.ToArray());
    }
}
