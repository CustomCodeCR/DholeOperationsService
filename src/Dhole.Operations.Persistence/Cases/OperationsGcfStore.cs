using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>All issuing methods require an enclosing transaction. A single transaction lock
/// serializes manual reservations, annual counters and child allocation across workers.</summary>
public static class OperationsGcfStore
{
    private static async Task LockAsync(OperationsDbContext db, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("GCF allocation requires a transaction.");
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtextextended('operations-gcf-global', 0));", ct);
    }

    private static Task<OperationsGcfReference?> ActiveAsync(OperationsDbContext db, string owner, CancellationToken ct) =>
        db.GcfReferences.SingleOrDefaultAsync(x => x.OwnerKey == owner && x.RetiredAtUtc == null, ct);

    public static async Task<bool> SyncCaseAsync(OperationsDbContext db, OperationsCase operation,
        System.Text.Json.Nodes.JsonObject data, string? requestedMode, string? previousGcf,
        Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var mode = requestedMode?.Trim().ToUpperInvariant();
        if (mode is not (null or "AUTO" or "MANUAL")) throw new ArgumentException("Invalid GCF mode.");
        await LockAsync(db, ct);
        var current = await ActiveAsync(db, CaseOwner(operation.Id), ct);
        OperationsGcfReference? reference = null;
        var ownRoad = operation.ModalityCode == "LTL" &&
            data["consolidationType"]?.ToString() == "OWN" &&
            Guid.TryParse(data["sharedItineraryId"]?.ToString(), out var scheduleId) &&
            await db.ConsolidationSchedules.AnyAsync(s => s.Id == scheduleId && s.CompanyId == operation.CompanyId &&
                s.Active && s.Modality == "LTL" && s.Source == "OPERATIONS", ct);
        if (ownRoad)
        {
            if (string.IsNullOrWhiteSpace(operation.DestinationCountryCode) || operation.DestinationCountryCode == "ZZ")
            {
                if (current is not null) await RetireAsync(db, current, actor, now, ct);
                data["gcf"] = null;
                data["gcfMode"] = "CONSOLIDATION";
                return true;
            }
            if (mode == "MANUAL") return false;
            reference = await EnsureChildAsync(db, Guid.Parse(data["sharedItineraryId"]!.ToString()),
                operation.DestinationCountryCode, operation.Id, actor, now, ct);
        }
        else
        {
            var proposed = data["gcf"]?.ToString();
            if (mode == "AUTO" || current?.Kind == "CHILD" && mode != "MANUAL")
                reference = await EnsureIndividualAsync(db, operation.Id, actor, now, ct);
            else if (mode == "MANUAL" || !string.IsNullOrWhiteSpace(proposed) &&
                !string.Equals(proposed, previousGcf, StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(proposed)) return false;
                var code = OperationsGcfPolicy.Manual(proposed);
                if (current is not null && current.Code == code)
                    reference = current;
                else if (current is null && string.Equals(code, previousGcf?.Trim(), StringComparison.OrdinalIgnoreCase))
                    return true; // Preserve ambiguous migrated references; never assign them to another case.
                else
                    reference = await AssignManualAsync(db, operation.Id, code, actor, now, ct);
                if (reference is null) return false;
            }
            else reference = current;
        }
        if (reference is not null)
        {
            data["gcf"] = reference.Code;
            data["gcfMode"] = reference.Kind == "MANUAL" ? "MANUAL" : reference.Kind == "CHILD" ? "CONSOLIDATION" : "AUTO";
        }
        return true;
    }

    private static string CaseOwner(Guid id) => $"case:{id:D}";
    private static string MasterOwner(Guid id) => $"schedule:{id:D}";
    private static string CountryOwner(Guid id, string country) => $"{MasterOwner(id)}:{country}";

    private static async Task<OperationsGcfAnnualSequence> SequenceAsync(OperationsDbContext db, int year, CancellationToken ct)
    {
        var sequence = await db.GcfAnnualSequences.SingleOrDefaultAsync(x => x.Year == year, ct);
        if (sequence is not null) return sequence;
        sequence = new OperationsGcfAnnualSequence { Year = year };
        db.GcfAnnualSequences.Add(sequence);
        await db.SaveChangesAsync(ct);
        return sequence;
    }

    private static Task<bool> UsedAsync(OperationsDbContext db, string code, CancellationToken ct) =>
        db.GcfReferences.AnyAsync(x => x.Code == code, ct);

    private static Task<bool> RootReservedAsync(OperationsDbContext db, string code, CancellationToken ct) =>
        db.GcfReferences.AnyAsync(x => x.Code == code || x.Code.StartsWith(code + "-"), ct);

    private static async Task<long> NextFreeAsync(OperationsDbContext db, int year, long last, CancellationToken ct)
    {
        while (last < OperationsGcfPolicy.Maximum)
        {
            last++;
            if (!await RootReservedAsync(db, OperationsGcfPolicy.Root(year, last), ct)) return last;
        }
        throw new InvalidOperationException("GCF annual sequence exhausted.");
    }

    public static async Task<long> ReadNextAsync(OperationsDbContext db, int year, CancellationToken ct)
    {
        if (year is < 1 or > 9999) throw new ArgumentException("Invalid GCF year.");
        var last = await db.GcfAnnualSequences.AsNoTracking().Where(x => x.Year == year)
            .Select(x => (long?)x.LastNumber).SingleOrDefaultAsync(ct) ?? 0;
        return await NextFreeAsync(db, year, last, ct);
    }

    public static async Task<long?> ConfigureNextAsync(OperationsDbContext db, int year, long next, long expected,
        Guid actor, string reason, CancellationToken ct)
    {
        if (year is < 1 or > 9999 || next is < 1 or > OperationsGcfPolicy.Maximum || reason.Trim().Length is < 3 or > 500)
            throw new ArgumentException("Invalid GCF sequence or reason.");
        await LockAsync(db, ct);
        var current = await ReadNextAsync(db, year, ct);
        if (current != expected || next < current || await RootReservedAsync(db, OperationsGcfPolicy.Root(year, next), ct))
            return null;
        var sequence = await SequenceAsync(db, year, ct);
        sequence.LastNumber = next - 1;
        OperationsAuditWriter.Entity(db, "OperationsGcfAnnualSequence", Guid.Empty, actor,
            "operations.gcf.sequence.configured", new { year, nextNumber = current },
            new { year, nextNumber = next, reason = reason.Trim() });
        await db.SaveChangesAsync(ct);
        return next;
    }

    private static async Task<OperationsGcfReference> AddAsync(OperationsDbContext db, string owner, string code,
        string kind, string? parent, long? childNumber, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var reference = new OperationsGcfReference
        {
            OwnerKey = owner, Code = code, Kind = kind, ParentCode = parent,
            ChildNumber = childNumber, IssuedAtUtc = now.ToUniversalTime(), IssuedBy = actor
        };
        db.GcfReferences.Add(reference);
        OperationsAuditWriter.Entity(db, "OperationsGcfReference", reference.Id, actor,
            "operations.gcf.issued", null, new { reference.Code, reference.Kind, reference.OwnerKey, reference.ParentCode });
        await db.SaveChangesAsync(ct);
        return reference;
    }

    private static async Task RetireAsync(OperationsDbContext db, OperationsGcfReference reference,
        Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        reference.RetiredAtUtc = now.ToUniversalTime();
        reference.RetiredBy = actor;
        OperationsAuditWriter.Entity(db, "OperationsGcfReference", reference.Id, actor,
            "operations.gcf.retired", new { reference.Code }, new { reference.RetiredAtUtc });
        await db.SaveChangesAsync(ct);
    }

    private static async Task<OperationsGcfReference> RootAsync(OperationsDbContext db, string owner, string kind,
        Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var sequence = await SequenceAsync(db, OperationsGcfPolicy.IssueYear(now), ct);
        sequence.LastNumber = await NextFreeAsync(db, sequence.Year, sequence.LastNumber, ct);
        return await AddAsync(db, owner, OperationsGcfPolicy.Root(sequence.Year, sequence.LastNumber), kind, null, null, actor, now, ct);
    }

    public static async Task<OperationsGcfReference> EnsureIndividualAsync(OperationsDbContext db, Guid caseId,
        Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        await LockAsync(db, ct);
        var owner = CaseOwner(caseId);
        var existing = await ActiveAsync(db, owner, ct);
        if (existing?.Kind == "INDIVIDUAL") return existing;
        if (existing is not null) await RetireAsync(db, existing, actor, now, ct);
        return await RootAsync(db, owner, "INDIVIDUAL", actor, now, ct);
    }

    public static async Task<OperationsGcfReference?> AssignManualAsync(OperationsDbContext db, Guid caseId,
        string value, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var code = OperationsGcfPolicy.Manual(value);
        await LockAsync(db, ct);
        var owner = CaseOwner(caseId);
        var existing = await ActiveAsync(db, owner, ct);
        if (existing?.Kind == "MANUAL" && existing.Code == code) return existing;
        if (await UsedAsync(db, code, ct)) return null;
        // A manual reference must not occupy the reserved namespace of a master.
        if (await db.GcfReferences.AnyAsync(x => x.Kind == "MASTER" && code.StartsWith(x.Code + "-"), ct))
            return null;
        if (existing is not null) await RetireAsync(db, existing, actor, now, ct);
        return await AddAsync(db, owner, code, "MANUAL", null, null, actor, now, ct);
    }

    public static async Task<OperationsGcfReference> EnsureMasterAsync(OperationsDbContext db, Guid scheduleId,
        Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        await LockAsync(db, ct);
        var owner = MasterOwner(scheduleId);
        var existing = await ActiveAsync(db, owner, ct);
        if (existing is not null) return existing;
        var master = await RootAsync(db, owner, "MASTER", actor, now, ct);
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.consolidation-itinerary.changed.v1",
            JsonSerializer.Serialize(new { scheduleId })));
        await db.SaveChangesAsync(ct);
        return master;
    }

    public static async Task<OperationsGcfReference> EnsureChildAsync(OperationsDbContext db, Guid scheduleId,
        string country, Guid caseId, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        await LockAsync(db, ct);
        var master = await EnsureMasterAsync(db, scheduleId, actor, now, ct);
        var countryCode = country.Trim().ToUpperInvariant();
        var countryRef = OperationsGcfPolicy.Country(master.Code, countryCode);
        var countryOwner = CountryOwner(scheduleId, countryCode);
        var parent = await ActiveAsync(db, countryOwner, ct);
        if (parent is null)
        {
            if (await UsedAsync(db, countryRef, ct))
                throw new InvalidOperationException("GCF country reference requires migration reconciliation.");
            parent = await AddAsync(db, countryOwner, countryRef, "COUNTRY", master.Code, null, actor, now, ct);
        }
        var owner = CaseOwner(caseId);
        var existing = await ActiveAsync(db, owner, ct);
        if (existing?.Kind == "CHILD" && existing.ParentCode == parent.Code) return existing;
        if (existing is not null) await RetireAsync(db, existing, actor, now, ct);
        var last = await db.GcfReferences.Where(x => x.ParentCode == parent.Code)
            .Select(x => x.ChildNumber).MaxAsync(ct) ?? 0;
        string code;
        do
        {
            if (last >= OperationsGcfPolicy.Maximum) throw new InvalidOperationException("GCF child sequence exhausted.");
            code = OperationsGcfPolicy.Child(master.Code, countryCode, ++last);
        } while (await UsedAsync(db, code, ct));
        return await AddAsync(db, owner, code, "CHILD", parent.Code, last, actor, now, ct);
    }
}
