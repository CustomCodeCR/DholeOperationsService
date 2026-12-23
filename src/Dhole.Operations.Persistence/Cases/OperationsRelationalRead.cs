using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Persistence.Relational;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Authorized caller supplies already-loaded, untracked source and version.
/// Shadow read never changes the source or assumes that a matching key alone is enough.
/// </summary>
public static class OperationsRelationalRead
{
    public sealed record Result(string? Payload, bool UsedRelational, string State);

    public static bool Enabled(IConfiguration config, string area) =>
        bool.TryParse(config[$"OperationsRelational:{area}ReadEnabled"], out var value) && value;

    public static async Task<Result> CargoAsync(OperationsDbContext db, Guid caseId, long version,
        string? source, bool enabled, CancellationToken ct)
    {
        if (db.RelationalAuthorityEnabled) return new(source, source is not null, source is null ? "absent" : "relational-authority");
        if (!enabled || source is null) return new(source, false, enabled ? "absent" : "disabled");
        if (db.Database.CurrentTransaction is not null) return new(source, false, "transaction-legacy");
        try
        {
            var payload = await db.Database.SqlQuery<string>($"""
                SELECT p.payload::text AS "Value"
                FROM operations.cargo_relational_payload p
                JOIN operations.operations_cases c ON c.id=p.case_id
                JOIN operations.cargo_relational_reconciliation r ON r.case_id=c.id
                WHERE c.id={caseId} AND c.version={version} AND r.state='matched'
                  AND p.payload=c.cargo_detail_json
                  AND c.cargo_detail_json=CAST({source} AS jsonb)
                """).SingleOrDefaultAsync(ct);
            if (payload is null) return new(source, false, "not-matched");
            var header = await db.Set<RelationalCaseCargoDetails>().AsNoTracking()
                .SingleOrDefaultAsync(x => x.CaseId == caseId, ct);
            if (header is null) return new(source, false, "not-matched");
            var lines = await db.Set<RelationalCaseCargoLines>().AsNoTracking()
                .Where(x => x.CaseId == caseId).OrderBy(x => x.Ordinal).ToArrayAsync(ct);
            // Preserve wire properties including nullable measures and the exact timestamp spelling.
            // Comparing the materialized rows against the already validated snapshot also protects
            // against a write between the queries, overflow/rounding, or a mapping regression.
            var typed = JsonSerializer.Serialize(new
            {
                header.Modality, header.AirFactor, ConfirmedAtUtc = header.ConfirmedAtOriginal, header.ConfirmedBy,
                Lines = lines.Select(x => new
                {
                    x.Id, x.EquipmentId, x.CabysCode, x.CabysDescription, x.CommercialDescription,
                    x.PackageTypeId, x.PackageCode, x.PackageName, x.Quantity, x.Stackable,
                    Gross = Measure(x.GrossValue, x.GrossUnit, x.GrossIsTotal),
                    Net = Measure(x.NetValue, x.NetUnit, x.NetIsTotal),
                    Volume = Measure(x.VolumeValue, x.VolumeUnit, x.VolumeIsTotal),
                    Size = x.SizeLength is null && x.SizeWidth is null && x.SizeHeight is null && x.SizeUnit is null
                        ? null : new { Length = x.SizeLength, Width = x.SizeWidth, Height = x.SizeHeight, Unit = x.SizeUnit }
                })
            });
            return JsonNode.DeepEquals(JsonNode.Parse(payload), JsonNode.Parse(typed))
                ? new(typed, true, "matched") : new(source, false, "typed-mismatch");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is (DbException or OverflowException or InvalidCastException or JsonException))
        {
            // A missing migration, unavailable projection or query failure must not break legacy reads.
            // Do not disclose identifiers or payloads in status.
            return new(source, false, "unavailable");
        }
    }

    private static object? Measure(decimal? value, string? unit, bool? isTotal) =>
        value is null && unit is null && isTotal is null ? null : new { Value = value, Unit = unit, IsTotal = isTotal };

    public static async Task<Result> OpeningAsync(OperationsDbContext db, Guid caseId, long version,
        string? source, bool enabled, CancellationToken ct)
    {
        if (db.RelationalAuthorityEnabled) return new(source, source is not null, source is null ? "absent" : "relational-authority");
        if (!enabled || source is null) return new(source, false, enabled ? "absent" : "disabled");
        if (db.Database.CurrentTransaction is not null) return new(source, false, "transaction-legacy");
        try
        {
            var payload = await db.Database.SqlQuery<string>($"""
                SELECT p.payload::text AS "Value"
                FROM operations.opening_relational_payload p
                JOIN operations.operations_cases c ON c.id=p.case_id
                JOIN operations.opening_relational_reconciliation r ON r.case_id=c.id
                WHERE c.id={caseId} AND c.version={version} AND r.state='matched'
                  AND p.payload=c.opening_data_json
                  AND c.opening_data_json=CAST({source} AS jsonb)
                """).SingleOrDefaultAsync(ct);
            return payload is null ? new(source, false, "not-matched") : new(payload, true, "matched");
        }
        catch (DbException) when (!ct.IsCancellationRequested)
        {
            return new(source, false, "unavailable");
        }
    }
    public static Task<Result> TransitAsync(OperationsDbContext db, Guid caseId, Guid stageId, long version,
        string? source, bool enabled, CancellationToken ct) =>
        ReadMatchedAsync(db, source, enabled, $"""
            SELECT p.payload::text AS "Value"
            FROM operations.transit_relational_payload p
            JOIN operations.operations_case_stages s ON s.id=p.stage_id
            JOIN operations.transit_relational_reconciliation r ON r.stage_id=p.stage_id
            WHERE s.id={stageId} AND s.case_id={caseId} AND s.version={version} AND r.state='matched'
              AND p.payload=s.transit_tracking_json AND s.transit_tracking_json=CAST({source} AS jsonb)
            """, ct);

    public static Task<Result> DestinationAsync(OperationsDbContext db, Guid caseId, Guid stageId, long version,
        string? source, bool enabled, CancellationToken ct) =>
        ReadMatchedAsync(db, source, enabled, $"""
            SELECT p.payload::text AS "Value"
            FROM operations.destination_relational_payload p
            JOIN operations.operations_case_stages s ON s.id=p.stage_id
            JOIN operations.destination_relational_reconciliation r ON r.stage_id=p.stage_id
            WHERE s.id={stageId} AND s.case_id={caseId} AND s.version={version} AND r.state='matched'
              AND p.payload=s.destination_common_json AND s.destination_common_json=CAST({source} AS jsonb)
            """, ct);

    public static Task<Result> HouseBillAsync(OperationsDbContext db, Guid caseId, long version,
        string? source, bool enabled, CancellationToken ct) =>
        ReadMatchedAsync(db, source, enabled, $"""
            SELECT p.payload::text AS "Value"
            FROM operations.house_bill_relational_payload p
            JOIN operations.operations_house_bill_drafts s ON s.case_id=p.case_id
            JOIN operations.house_bill_relational_reconciliation r ON r.case_id=p.case_id
            WHERE s.case_id={caseId} AND s.version={version} AND r.state='matched'
              AND p.payload=s.payload_json AND s.payload_json=CAST({source} AS jsonb)
            """, ct, allowExistingReadTransaction: true);

    public static Task<Result> RoadDraftAsync(OperationsDbContext db, Guid caseId, long version,
        string? source, bool enabled, CancellationToken ct) =>
        ReadMatchedAsync(db, source, enabled, $"""
            SELECT p.payload::text AS "Value"
            FROM operations.road_draft_relational_payload p
            JOIN operations.operations_road_document_drafts s ON s.case_id=p.case_id
            JOIN operations.road_draft_relational_reconciliation r ON r.case_id=p.case_id
            WHERE s.case_id={caseId} AND s.version={version} AND r.state='matched'
              AND p.payload=s.payload_json AND s.payload_json=CAST({source} AS jsonb)
            """, ct);

    public static Task<Result> ManualDraftAsync(OperationsDbContext db, Guid companyId, Guid userId, Guid draftId, long version,
        string? source, bool enabled, CancellationToken ct) =>
        ReadMatchedAsync(db, source, enabled, $"""
            SELECT p.payload::text AS "Value"
            FROM operations.manual_draft_relational_payload p
            JOIN operations.operations_manual_opening_drafts s ON s.id=p.draft_id
            JOIN operations.manual_draft_relational_reconciliation r ON r.draft_id=p.draft_id
            WHERE s.id={draftId} AND s.company_id={companyId} AND s.created_by={userId} AND s.version={version} AND r.state='matched'
              AND p.payload=s.payload_json AND s.payload_json=CAST({source} AS jsonb)
            """, ct);

    public static Task<Result> EquipmentWeightsAsync(OperationsDbContext db, Guid caseId, Guid lineId, long version,
        string? source, bool enabled, CancellationToken ct) =>
        ReadMatchedAsync(db, source, enabled, $"""
            SELECT p.payload::text AS "Value"
            FROM operations.equipment_weights_relational_payload p
            JOIN operations.operations_case_equipment_lines s ON s.id=p.equipment_line_id
            JOIN operations.equipment_weights_relational_reconciliation r ON r.equipment_line_id=p.equipment_line_id
            WHERE s.id={lineId} AND s.case_id={caseId} AND EXISTS (SELECT 1 FROM operations.operations_cases c WHERE c.id=s.case_id AND c.version={version}) AND r.state='matched'
              AND p.payload=s.unit_weights_kg_json AND s.unit_weights_kg_json=CAST({source} AS jsonb)
            """, ct);

    public static Task<Result> ReviewAsync(OperationsDbContext db, Guid caseId, Guid reviewId, long version,
        string? source, bool enabled, CancellationToken ct) =>
        ReadMatchedAsync(db, source, enabled, $"""
            SELECT p.payload::text AS "Value"
            FROM operations.review_relational_payload p
            JOIN operations.operations_quote_discrepancy_reviews s ON s.id=p.review_id
            JOIN operations.review_relational_reconciliation r ON r.review_id=p.review_id
            WHERE s.id={reviewId} AND s.case_id={caseId} AND s.latest_pricing_version={version} AND r.state='matched'
              AND p.payload=s.differences_json AND s.differences_json=CAST({source} AS jsonb)
            """, ct);

    public static Task<Result> LegDestinationAsync(OperationsDbContext db, Guid caseId, Guid legId, long version,
        bool execution, string? source, bool enabled, CancellationToken ct)
    {
        var kind = execution ? "execution" : "draft";
        return ReadMatchedAsync(db, source, enabled, $"""
            SELECT p.payload::text AS "Value"
            FROM operations.leg_destination_relational_payload p
            JOIN operations.operations_itinerary_legs s ON s.id=p.leg_id
            JOIN operations.leg_destination_relational_reconciliation r ON r.leg_id=p.leg_id AND r.kind=p.kind
            WHERE s.id={legId} AND s.case_id={caseId} AND s.version={version} AND p.kind={kind} AND r.state='matched'
              AND p.payload=CASE WHEN {execution} THEN s.destination_execution_json ELSE s.destination_draft_json END
              AND p.payload=CAST({source} AS jsonb)
            """, ct);
    }

    // Read-only rollout: do not issue optional SQL inside a caller's transaction.
    // PostgreSQL marks a transaction aborted after a missing view/privilege error.
    // The original loaded snapshot is always the fail-safe response.
    private static async Task<Result> ReadMatchedAsync(OperationsDbContext db, string? source, bool enabled,
        FormattableString query, CancellationToken ct, bool allowExistingReadTransaction = false)
    {
        if (db.RelationalAuthorityEnabled) return new(source, source is not null, source is null ? "absent" : "relational-authority");
        if (!enabled || source is null) return new(source, false, enabled ? "absent" : "disabled");
        var tx = db.Database.CurrentTransaction;
        if (tx is not null && (!allowExistingReadTransaction || !tx.SupportsSavepoints))
            return new(source, false, "transaction-legacy");
        // HBL already uses a repeatable-read transaction. A savepoint contains optional
        // projection failures without losing its established document/freight snapshot.
        var savepoint = "relational_read_" + Guid.NewGuid().ToString("N");
        if (tx is not null) await tx.CreateSavepointAsync(savepoint, ct);
        try
        {
            var payload = await db.Database.SqlQuery<string>(query).SingleOrDefaultAsync(ct);
            if (tx is not null) await tx.ReleaseSavepointAsync(savepoint, ct);
            return payload is null ? new(source, false, "not-matched") : new(payload, true, "matched");
        }
        catch (DbException) when (!ct.IsCancellationRequested)
        {
            if (tx is not null)
            {
                await tx.RollbackToSavepointAsync(savepoint, ct);
                await tx.ReleaseSavepointAsync(savepoint, ct);
            }
            return new(source, false, "unavailable");
        }
    }

}
