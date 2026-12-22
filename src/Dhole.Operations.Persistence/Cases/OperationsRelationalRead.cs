using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Persistence.Relational;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Authorized caller supplies already-loaded, untracked source and version.
/// Shadow read never changes the source or assumes that a matching key alone is enough.
/// </summary>
public static class OperationsRelationalRead
{
    public sealed record Result(string? Payload, bool UsedRelational, string State);

    public static async Task<Result> CargoAsync(OperationsDbContext db, Guid caseId, long version,
        string? source, bool enabled, CancellationToken ct)
    {
        if (!enabled || source is null) return new(source, false, enabled ? "absent" : "disabled");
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
        if (!enabled || source is null) return new(source, false, enabled ? "absent" : "disabled");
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
}
