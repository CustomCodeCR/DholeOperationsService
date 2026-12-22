using System.Data.Common;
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
            return payload is null ? new(source, false, "not-matched") : new(payload, true, "matched");
        }
        catch (DbException) when (!ct.IsCancellationRequested)
        {
            // A missing migration, unavailable projection or query failure must not break legacy reads.
            // Do not disclose identifiers or payloads in status.
            return new(source, false, "unavailable");
        }
    }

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
