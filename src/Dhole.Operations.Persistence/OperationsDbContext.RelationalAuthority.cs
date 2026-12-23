using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Dhole.Operations.Persistence;

public sealed partial class OperationsDbContext
{
    // The existing domain/request strings are wire DTOs only. During authority mode,
    // existing JSONB columns are not changed; typed relational tables are written explicitly.
    private sealed record RelationalChange(PropertyEntry Property, Guid OwnerId, string Area,
        bool Added, string? Previous, string? Next);

    private List<RelationalChange> RelationalChanges()
    {
        ChangeTracker.DetectChanges();
        var result = new List<RelationalChange>();
        foreach (var entry in ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            void Add(Guid id, string property, string area)
            {
                var value = entry.Property(property);
                var added = entry.State == EntityState.Added;
                if (added || value.IsModified)
                    result.Add(new(value, id, area, added, added ? null : (string?)value.OriginalValue, (string?)value.CurrentValue));
            }
            switch (entry.Entity)
            {
                case OperationsCase row:
                    Add(row.Id, nameof(OperationsCase.CargoDetailJson), "cargo");
                    Add(row.Id, nameof(OperationsCase.OpeningDataJson), "opening");
                    break;
                case OperationsCaseStage row:
                    Add(row.Id, nameof(OperationsCaseStage.TransitTrackingJson), "transit");
                    Add(row.Id, nameof(OperationsCaseStage.DestinationCommonJson), "destination");
                    break;
                case OperationsItineraryLeg row:
                    Add(row.Id, nameof(OperationsItineraryLeg.DestinationDraftJson), "leg_destination_draft");
                    Add(row.Id, nameof(OperationsItineraryLeg.DestinationExecutionJson), "leg_destination_execution");
                    break;
                case OperationsCaseEquipmentLine row:
                    Add(row.Id, nameof(OperationsCaseEquipmentLine.UnitWeightsKgJson), "equipment_weights");
                    break;
                case OperationsHouseBillDraft row:
                    Add(row.CaseId, nameof(OperationsHouseBillDraft.PayloadJson), "house_bill");
                    break;
                case OperationsRoadDocumentDraft row:
                    Add(row.CaseId, nameof(OperationsRoadDocumentDraft.PayloadJson), "road_draft");
                    break;
                case OperationsManualOpeningDraft row:
                    Add(row.Id, nameof(OperationsManualOpeningDraft.PayloadJson), "manual_draft");
                    break;
                case OperationsQuoteDiscrepancyReview row:
                    Add(row.Id, nameof(OperationsQuoteDiscrepancyReview.DifferencesJson), "review");
                    break;
            }
        }
        return result.OrderBy(x => x.OwnerId).ThenBy(x => x.Area, StringComparer.Ordinal).ToList();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        if (!RelationalAuthorityEnabled) return base.SaveChanges(acceptAllChangesOnSuccess);
        return SaveChangesAsync(acceptAllChangesOnSuccess, CancellationToken.None).GetAwaiter().GetResult();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(true, cancellationToken);

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (!RelationalAuthorityEnabled)
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        var changes = RelationalChanges();
        if (changes.Count == 0)
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        var current = Database.CurrentTransaction;
        await using var owned = current is null ? await Database.BeginTransactionAsync(cancellationToken) : null;
        var tx = current ?? owned!;
        var savepoint = "operations_relational_" + Guid.NewGuid().ToString("N");
        if (current is not null)
            await tx.CreateSavepointAsync(savepoint, cancellationToken);
        try
        {
            await Database.ExecuteSqlRawAsync("SET LOCAL operations.relational_writer = 'on'", cancellationToken);
            foreach (var change in changes.Where(x => !x.Added))
            {
                await WriteRelationalAsync(change, cancellationToken);
                // Keep the actual historic column untouched. Base EF still writes
                // parent version, audit/outbox and all other changed scalar fields.
                change.Property.CurrentValue = change.Previous;
                change.Property.IsModified = false;
            }

            var written = await base.SaveChangesAsync(false, cancellationToken);
            foreach (var change in changes.Where(x => x.Added && x.Next is not null))
                await WriteRelationalAsync(change, cancellationToken);

            // Current values represent the new API snapshot, not the frozen historical column.
            foreach (var change in changes.Where(x => !x.Added))
                change.Property.CurrentValue = change.Next;

            if (owned is not null) await owned.CommitAsync(cancellationToken);
            else await tx.ReleaseSavepointAsync(savepoint, cancellationToken);
            if (acceptAllChangesOnSuccess) ChangeTracker.AcceptAllChanges();
            return written;
        }
        catch (Exception ex)
        {
            if (owned is not null) await owned.RollbackAsync(CancellationToken.None);
            else await tx.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            foreach (var change in changes.Where(x => !x.Added))
            {
                change.Property.CurrentValue = change.Next;
                change.Property.IsModified = true;
            }
            if (ex is PostgresException { SqlState: "40001" })
                throw new DbUpdateConcurrencyException("Relational write conflict.", ex);
            throw;
        }
    }

    private Task<int> WriteRelationalAsync(RelationalChange change, CancellationToken ct)
    {
        var previous = change.Previous ?? "";
        var next = change.Next ?? "";
        return Database.ExecuteSqlInterpolatedAsync($"""
            SELECT operations.write_relational_authority({change.Area},{change.OwnerId},
                CASE WHEN {change.Previous is null} THEN NULL::jsonb ELSE CAST({previous} AS jsonb) END,
                CASE WHEN {change.Next is null} THEN NULL::jsonb ELSE CAST({next} AS jsonb) END)
            """, ct);
    }
}
