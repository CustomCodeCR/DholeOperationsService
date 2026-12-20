using System.Data;
using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dhole.Operations.Api.Endpoints;

internal static class OperationsCargoDocumentEndpoints
{
    internal sealed record CaptureRequest(string Kind, string ExpectedFingerprint, int ExpectedVersion, Guid RequestId);
    private sealed record Scope(OperationsCase Anchor, string Key, OperationsDocumentCargo.Projection Cargo);
    private static IResult Conflict() => Results.Conflict(new { code = "OPERATIONS_CARGO_DOCUMENT_SNAPSHOT_CHANGED" });
    private static bool CanRead(HttpContext http, IConfiguration config) =>
        config.GetValue<bool>("OperationsDocuments:Enabled") &&
        OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.view");
    private static async Task<(Scope? Scope, IResult? Error)> Resolve(Guid id, string kind, HttpContext http,
        OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
    {
        if (!OperationsDocumentCargo.Kinds.Contains(kind)) return (null, Results.BadRequest());
        if (!await access.CanReadDocumentAsync(id, http.User, ct)) return (null, Results.Forbid());
        var anchor = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (anchor is null) return (null, Results.NotFound());
        try
        {
            var consolidation = OperationsDocumentCargo.Consolidation(anchor);
            var key = $"case:{id:D}";
            var cases = new[] { anchor };
            var country = kind == "MANIFEST_COUNTRY" ? anchor.DestinationCountryCode : null;
            if (OperationsDocumentCargo.IsMaster(kind))
            {
                if (consolidation is not Guid scheduleId || country is null && kind == "MANIFEST_COUNTRY")
                    return (null, Results.Conflict(new { code = "OPERATIONS_CARGO_DOCUMENT_CONSOLIDATION_REQUIRED" }));
                if (!OperationsCaseAccess.HasScope(http.User, "operations.consolidation-itinerary.read"))
                    return (null, Results.Forbid());
                if (!await db.ConsolidationSchedules.AnyAsync(s => s.Id == scheduleId &&
                    (s.Source == "PRICING" || s.CompanyId == anchor.CompanyId), ct))
                    return (null, Results.NotFound());
                key = $"consolidation:{scheduleId:D}" + (country is not null ? $":{country}" : "");
                var all = db.Cases.AsNoTracking().ForConsolidation(scheduleId)
                    .Where(c => c.CompanyId == anchor.CompanyId && c.Status != "CANCELLED");
                if (country is not null) all = all.Where(c => c.DestinationCountryCode == country);
                cases = await all.OrderBy(c => c.Id).Take(501).ToArrayAsync(ct);
                if (cases.Length > 500) return (null, Results.Conflict(new { code = "OPERATIONS_CARGO_DOCUMENT_TOO_LARGE" }));
                // A master must never be constructed from only the visible subset.
                foreach (var c in cases)
                    if (!await access.CanReadDocumentAsync(c.Id, http.User, ct)) return (null, Results.Forbid());
            }
            var cargo = OperationsDocumentCargo.Build(kind, consolidation, country, cases);
            if (cargo.Shipments.Sum(s => s.Lines.Length) > 10000)
                return (null, Results.Conflict(new { code = "OPERATIONS_CARGO_DOCUMENT_TOO_LARGE" }));
            return (new(anchor, key, cargo), null);
        }
        catch (Exception e) when (e is ArgumentException or JsonException or OverflowException)
        { return (null, Results.Conflict(new { code = "OPERATIONS_CARGO_DOCUMENT_DATA_INVALID" })); }
    }

    // Historical membership is checked against current case authorization, even after unlinking.
    private static async Task<OperationsDocumentCargo.Envelope?> ReadAuthorized(OperationsCargoDocumentSnapshot snapshot,
        HttpContext http, OperationsCaseAccess access, CancellationToken ct)
    {
        if (OperationsDocumentCargo.Hash(snapshot.PayloadJson) != snapshot.PayloadSha256) return null;
        var envelope = JsonSerializer.Deserialize<OperationsDocumentCargo.Envelope>(snapshot.PayloadJson, OperationsDocumentCargo.Json);
        if (envelope is null || envelope.SchemaVersion != 1 || envelope.Version != snapshot.VersionNumber ||
            envelope.UserId != snapshot.CreatedBy || OperationsDocumentCargo.Fingerprint(envelope.Cargo) != snapshot.CargoFingerprint ||
            !envelope.Cargo.Shipments.Select(s => s.CaseId).Order().SequenceEqual(snapshot.SourceCaseIds.Order()))
            return null;
        foreach (var shipment in envelope.Cargo.Shipments)
            if (!await access.CanReadDocumentAsync(shipment.CaseId, http.User, ct)) return null;
        return envelope;
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/cases/{id:guid}/documents/v2/cargo-snapshots", async (Guid id, string? kind, Guid? snapshotId,
            HttpContext http, IConfiguration config, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!CanRead(http, config) || !await access.CanReadDocumentAsync(id, http.User, ct)) return Results.Forbid();
            http.Response.Headers.CacheControl = "private, no-store";
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            if (snapshotId is Guid sid)
            {
                var row = await db.CargoDocumentSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sid, ct);
                if (row is null) return Results.NotFound();
                var envelope = await ReadAuthorized(row, http, access, ct);
                if (envelope is null || row.AnchorCaseId != id && !envelope.Cargo.Shipments.Any(s => s.CaseId == id)) return Results.NotFound();
                return Results.Ok(envelope);
            }
            if (kind is null || !OperationsDocumentCargo.Kinds.Contains(kind)) return Results.BadRequest();
            var (scope, error) = await Resolve(id, kind, http, access, db, ct);
            // Even after moving country/consolidation, accessible past revisions remain discoverable.
            var fingerprint = scope is null ? null : OperationsDocumentCargo.Fingerprint(scope.Cargo);
            var companyId = await db.Cases.AsNoTracking().Where(c => c.Id == id).Select(c => c.CompanyId).SingleOrDefaultAsync(ct);
            if (companyId == Guid.Empty) return Results.NotFound();
            var scopeKey = scope?.Key;
            var history = new List<object>();
            var snapshots = await db.CargoDocumentSnapshots.AsNoTracking()
                .Where(s => s.CompanyId == companyId && s.Kind == kind &&
                    (s.ScopeKey == scopeKey || s.AnchorCaseId == id || s.SourceCaseIds.Contains(id)))
                .OrderByDescending(s => s.CreatedAtUtc).ToArrayAsync(ct);
            foreach (var snapshot in snapshots)
            {
                var envelope = await ReadAuthorized(snapshot, http, access, ct);
                if (envelope is null) continue; // never expose inaccessible historic contents
                history.Add(new { snapshot.Id, snapshot.VersionNumber, snapshot.CreatedBy, snapshot.CreatedAtUtc,
                    envelope.TemplateVersion, envelope.TemplateSha256, snapshot.PayloadSha256, snapshot.ScopeKey,
                    potentiallyOutdated = snapshot.ScopeKey != scopeKey || snapshot.CargoFingerprint != fingerprint });
            }
            if (scope is null && history.Count == 0) return error ?? Results.NotFound();
            return Results.Ok(new { cargo = scope?.Cargo, fingerprint,
                latestVersion = snapshots.Where(s => s.ScopeKey == scopeKey).Select(s => s.VersionNumber).DefaultIfEmpty(0).Max(),
                issuanceEnabled = false, history });
        });

        api.MapPost("/cases/{id:guid}/documents/v2/cargo-snapshots", async (Guid id, CaptureRequest input,
            HttpContext http, IConfiguration config, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (!CanRead(http, config) || actor is null || !OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create") ||
                !OperationsCaseAccess.HasScope(http.User, "operations.document.upload")) return Results.Forbid();
            if (input.RequestId == Guid.Empty || input.ExpectedVersion < 0 || input.ExpectedFingerprint is not { Length: 64 } ||
                !input.ExpectedFingerprint.All(Uri.IsHexDigit)) return Results.BadRequest();
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                var (scope, error) = await Resolve(id, input.Kind, http, access, db, ct);
                if (error is not null || scope is null) return error ?? Results.NotFound();
                if (scope.Cargo.Shipments.Length == 0) return Conflict();
                var owner = await OperationsRoadDocumentAccess.EditOwnerAsync(id, http.User, access, db, ct);
                if (owner is null || !await OperationsDocumentEndpoints.CanUpload(owner.Id, http, access, db, ct)) return Results.Forbid();
                var snapshots = db.CargoDocumentSnapshots.Where(s => s.CompanyId == scope.Anchor.CompanyId &&
                    s.ScopeKey == scope.Key && s.Kind == input.Kind);
                var previous = await snapshots.AsNoTracking().SingleOrDefaultAsync(s => s.RequestId == input.RequestId, ct);
                if (previous is not null)
                {
                    if (previous.CreatedBy != actor || previous.CargoFingerprint != input.ExpectedFingerprint ||
                        previous.VersionNumber != input.ExpectedVersion + 1 ||
                        await ReadAuthorized(previous, http, access, ct) is null) return Conflict();
                    return Results.Ok(new { snapshotId = previous.Id, versionNumber = previous.VersionNumber, duplicate = true });
                }
                var latest = await snapshots.AsNoTracking().OrderByDescending(s => s.VersionNumber).FirstOrDefaultAsync(ct);
                var fingerprint = OperationsDocumentCargo.Fingerprint(scope.Cargo);
                if (fingerprint != input.ExpectedFingerprint || (latest?.VersionNumber ?? 0) != input.ExpectedVersion) return Conflict();
                if (latest is not null && latest.CargoFingerprint == fingerprint &&
                    await ReadAuthorized(latest, http, access, ct) is not null)
                    return Results.Ok(new { snapshotId = latest.Id, versionNumber = latest.VersionNumber, duplicate = true });
                // Preparation may be incomplete. Definitive issuance is intentionally disabled until
                // an approved template and its mandatory field validator are provided server-side.
                var now = DateTimeOffset.UtcNow;
                var envelope = OperationsDocumentCargo.Capture(scope.Cargo, actor.Value, now, checked(input.ExpectedVersion + 1));
                var json = JsonSerializer.Serialize(envelope, OperationsDocumentCargo.Json);
                if (System.Text.Encoding.UTF8.GetByteCount(json) > 16 * 1024 * 1024) return Results.Conflict(new { code = "OPERATIONS_CARGO_DOCUMENT_TOO_LARGE" });
                var snapshot = new OperationsCargoDocumentSnapshot { CompanyId = scope.Anchor.CompanyId, AnchorCaseId = id,
                    SourceCaseIds = scope.Cargo.Shipments.Select(s => s.CaseId).Order().ToArray(),
                    ScopeKey = scope.Key, Kind = input.Kind, VersionNumber = envelope.Version, RequestId = input.RequestId,
                    CreatedBy = actor.Value, CreatedAtUtc = now, CargoFingerprint = fingerprint,
                    PayloadSha256 = OperationsDocumentCargo.Hash(json), PayloadJson = json };
                db.CargoDocumentSnapshots.Add(snapshot);
                OperationsAuditWriter.Case(db, id, owner.Id, actor.Value, "operations.document.cargo-snapshot.prepared", null,
                    new { snapshotId = snapshot.Id, snapshot.Kind, snapshot.VersionNumber, snapshot.PayloadSha256 });
                foreach (var shipment in scope.Cargo.Shipments)
                    db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.document.cargo-snapshot.prepared.v1",
                        JsonSerializer.Serialize(new { caseId = shipment.CaseId, snapshotId = snapshot.Id })));
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { snapshotId = snapshot.Id, versionNumber = snapshot.VersionNumber, duplicate = false });
            }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01" or "23505") { return Conflict(); }
            catch (DbUpdateException e) when (e.InnerException is PostgresException p && p.SqlState is "40001" or "40P01" or "23505") { return Conflict(); }
        });
    }
}
