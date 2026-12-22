using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Relational-first pilot for existing validated cargo commands only.
/// Callers must own the same transaction as version, audit, checklist and outbox updates.
/// No implicit transaction or automatic activation.</summary>
public static class OperationsRelationalCargoWrite
{
    public static async Task<string?> PrepareAsync(OperationsDbContext db, Guid caseId, long version,
        string? previous, string next, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) return null;
        // A non-null string constant permits parameterized SQL NULL without ambiguous provider typing.
        var prior = previous ?? "";
        var absent = previous is null;
        return await db.Database.SqlQuery<string>($"""
            SELECT p.payload::text AS "Value"
            FROM operations.prepare_cargo_relational_write({caseId},{version},
                CASE WHEN {absent} THEN NULL::jsonb ELSE CAST({prior} AS jsonb) END,CAST({next} AS jsonb)) AS p(payload)
            WHERE p.payload IS NOT NULL
            """).SingleOrDefaultAsync(ct);
    }
}
