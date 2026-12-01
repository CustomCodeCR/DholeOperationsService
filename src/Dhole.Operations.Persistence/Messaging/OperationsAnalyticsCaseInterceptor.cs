using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Dhole.Operations.Persistence.Messaging;

/// <summary>Opt-in transactional producer. The existing SaveChanges transaction owns both rows.</summary>
public sealed class OperationsAnalyticsCaseInterceptor : SaveChangesInterceptor
{
    private static readonly string[] ProjectedFields =
    [
        nameof(OperationsCase.CompanyId), nameof(OperationsCase.Idtra), nameof(OperationsCase.AccountId),
        nameof(OperationsCase.SourceQuoteId), nameof(OperationsCase.SourceQuoteOptionId),
        nameof(OperationsCase.ModalityCode), nameof(OperationsCase.Status), nameof(OperationsCase.ApertureType),
        nameof(OperationsCase.OriginCountryCode), nameof(OperationsCase.DestinationCountryCode),
        nameof(OperationsCase.CreatedAtUtc), nameof(OperationsCase.UpdatedAtUtc)
    ];

    private static void Enqueue(DbContext? context)
    {
        if (context is not OperationsDbContext db) return;
        db.ChangeTracker.DetectChanges();
        var entries = db.ChangeTracker.Entries<OperationsCase>()
            .Where(x => x.State is EntityState.Added or EntityState.Modified).ToArray();
        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Modified)
            {
                if (entry.Property(x => x.CompanyId).IsModified &&
                    entry.Property(x => x.CompanyId).OriginalValue != entry.Entity.CompanyId)
                    throw new InvalidOperationException("Analytics case company cannot change.");
                if (entry.Property(x => x.CreatedAtUtc).IsModified &&
                    entry.Property(x => x.CreatedAtUtc).OriginalValue != entry.Entity.CreatedAtUtc)
                    throw new InvalidOperationException("Analytics case creation time cannot change.");
                var original = entry.Property(x => x.Version).OriginalValue;
                if (entry.Entity.Version <= original)
                {
                    if (entry.Entity.Version < original || ProjectedFields.Any(p => entry.Property(p).IsModified))
                        throw new InvalidOperationException("Analytics case changes require an increasing owner version.");
                    continue;
                }
            }
            var message = OperationsAnalyticsCaseEvent.Create(entry.Entity);
            var existing = db.OutboxMessages.Local.SingleOrDefault(x => x.EventId == message.EventId);
            if (existing is null) db.OutboxMessages.Add(message);
            else if (existing.PayloadJson != message.PayloadJson)
                throw new InvalidOperationException("Conflicting Analytics snapshot for the same owner version.");
        }
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Enqueue(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Enqueue(eventData.Context);
        return ValueTask.FromResult(result);
    }
}
