using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence;

/// <summary>Separate operational cost reference. The original accepted snapshot,
/// its identity, and its customer sales remain immutable.</summary>
public static class OperationsCostRevisionReference
{
    public sealed record SavedCost(Guid LineId, string CurrencyCode, string ChargeBasis, string CostDetailType,
        decimal Quantity, decimal UnitCost, decimal CostAmount, string? CurrencyIso = null, string? CurrencyCatalogCode = null);

    // Alias is supplied by Pricing from the active Config catalog item for the
    // persisted detail CurrencyId. Never accept a guessed ISO or convert amounts.
    private static bool SameCode(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? VerifiedIso(SavedCost saved) =>
        saved.CurrencyIso is { Length: 3 } iso && iso.All(c => c is >= 'A' and <= 'Z') &&
        (SameCode(saved.CurrencyCode, iso) || SameCode(saved.CurrencyCode, saved.CurrencyCatalogCode))
            ? iso : null;

    private static bool SameCurrency(string? historical, SavedCost saved) =>
        SameCode(historical, saved.CurrencyCode) ||
        (VerifiedIso(saved) is { } iso && (SameCode(historical, iso) ||
            SameCode(historical, saved.CurrencyCatalogCode)));

    public static async Task<OperationsAcceptedQuoteSnapshot?> LoadAsync(OperationsDbContext db, Guid caseId,
        CancellationToken ct, int? revision = null)
    {
        var accepted = await db.AcceptedQuoteSnapshots.AsNoTracking().SingleOrDefaultAsync(x => x.CaseId == caseId, ct);
        if (accepted is null || revision == accepted.CommercialRevision) return accepted;
        var query = db.QuoteDiscrepancyReviews.AsNoTracking().Where(x => x.CaseId == caseId &&
            x.QuoteId == accepted.QuoteId && x.AcceptedOptionId == accepted.AcceptedOptionId &&
            x.Status == "RESOLVED_MODIFIED" && x.ReconciledRevision > accepted.CommercialRevision &&
            x.ReconciledSnapshotJson != null);
        if (revision.HasValue) query = query.Where(x => x.ReconciledRevision == revision.Value);
        var reference = await query.OrderByDescending(x => x.ReconciledRevision).FirstOrDefaultAsync(ct);
        if (reference is null) return revision.HasValue ? null : accepted;
        // Retain the real snapshot ID: historical cost checks refer to it by FK,
        // with the commercial reference revision providing independent identity.
        accepted.CommercialRevision = reference.ReconciledRevision!.Value;
        accepted.SnapshotJson = reference.ReconciledSnapshotJson!;
        return accepted;
    }

    public static async Task<bool> HasUnambiguousAllocationAsync(OperationsDbContext db, OperationsCase operation,
        OperationsAcceptedQuoteSnapshot snapshot, CancellationToken ct) =>
        operation.SourceQuoteId == snapshot.QuoteId && operation.SourceQuoteOptionId == snapshot.AcceptedOptionId &&
        !operation.ModalityCode.Equals("MULTIMODAL", StringComparison.OrdinalIgnoreCase) &&
        OperationsCommercialSnapshotReader.HasUnambiguousHistoricalIdtra(snapshot.SnapshotJson, operation.Idtra) &&
        !await db.Cases.AsNoTracking().AnyAsync(c => c.Id != operation.Id &&
            (c.SourceQuoteId == snapshot.QuoteId || c.SourceQuoteOptionId == snapshot.AcceptedOptionId), ct) &&
        !await db.CaseQuoteLinks.AsNoTracking().AnyAsync(l => l.CaseId != operation.Id &&
            (l.QuoteId == snapshot.QuoteId || l.QuoteOptionId == snapshot.AcceptedOptionId), ct);

    public static bool TryBuild(OperationsCase operation, OperationsAcceptedQuoteSnapshot snapshot,
        OperationsQuoteDiscrepancyReview review, int savedRevision, IReadOnlyList<SavedCost> savedCosts,
        IReadOnlyList<OperationsCostCheck> checks, out string? referenceJson, out string reason)
    {
        referenceJson = null;
        reason = "La revisión fue guardada, pero no se verificó la coincidencia de todos los costos solicitados.";
        if (savedRevision <= snapshot.CommercialRevision || review.CommercialRevision != snapshot.CommercialRevision ||
            review.CaseId != snapshot.CaseId || review.QuoteId != snapshot.QuoteId ||
            review.AcceptedOptionId != snapshot.AcceptedOptionId || savedCosts.Count == 0) return false;
        var comparison = OperationsQuoteComparison.WithCostChecks(
            OperationsQuoteComparison.Compare(operation, snapshot), snapshot, checks);
        var differences = comparison.Differences.ToArray();
        if (comparison.Fingerprint != review.Fingerprint || differences.Length == 0 ||
            differences.Any(x => !x.Field.StartsWith("cost:", StringComparison.Ordinal))) return false;
        var changedIds = differences.Select(x => x.Field[5..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var originalCosts = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false);
        if (originalCosts.Count != savedCosts.Count || originalCosts.Any(x => !Guid.TryParse(x.Id, out _) ||
            x.CostAmount is null || x.UnitCost is null || x.Quantity is null) ||
            originalCosts.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != originalCosts.Count ||
            savedCosts.Any(x => x.LineId == Guid.Empty) ||
            savedCosts.Select(x => x.LineId).Distinct().Count() != savedCosts.Count) return false;
        var proposed = savedCosts.ToDictionary(x => x.LineId.ToString("D"), StringComparer.OrdinalIgnoreCase);
        var confirmed = checks.Where(x => x.SnapshotId == snapshot.Id && x.CaseId == snapshot.CaseId &&
            x.CommercialRevision == snapshot.CommercialRevision).GroupBy(x => x.LineId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.OrdinalIgnoreCase);
        foreach (var original in originalCosts)
        {
            if (!proposed.TryGetValue(original.Id, out var saved) || original.Quantity != saved.Quantity ||
                saved.UnitCost < 0m || saved.CostAmount < 0m || saved.UnitCost * saved.Quantity != saved.CostAmount ||
                !SameCurrency(original.CurrencyCode, saved) ||
                !string.Equals(original.ChargeBasis, saved.ChargeBasis, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(original.CostDetailType, saved.CostDetailType, StringComparison.OrdinalIgnoreCase)) return false;
            if (changedIds.Contains(original.Id))
            {
                if (!confirmed.TryGetValue(original.Id, out var check) || check.Status != "CHANGED" ||
                    check.QuotedAmount != original.CostAmount || check.ActualAmount != saved.CostAmount ||
                    !SameCode(check.CurrencyCode, original.CurrencyCode) || !SameCurrency(check.CurrencyCode, saved)) return false;
            }
            else if (original.CostAmount != saved.CostAmount || original.UnitCost != saved.UnitCost) return false;
        }
        var root = JsonNode.Parse(snapshot.SnapshotJson)?.AsObject();
        if (root?["costLines"] is not JsonArray lines) return false;
        foreach (var line in lines)
        {
            if (line is not JsonObject item || item["rateDetailId"] is null ||
                !proposed.TryGetValue(item["rateDetailId"]!.ToString(), out var saved)) return false;
            // Normalize the projected currency for every verified line, including
            // unchanged costs. The accepted original remains byte-for-byte intact.
            if (VerifiedIso(saved) is { } iso)
            {
                item["currencyCode"] = iso;
                item["currencyName"] = iso;
            }
            if (!changedIds.Contains(saved.LineId.ToString("D"))) continue;
            item["commercialUnitCost"] = saved.UnitCost;
            item["commercialCostSubtotal"] = saved.CostAmount;
            // Retain raw unit price and all sale values from the accepted snapshot;
            // the commercial projection above is the authoritative operations cost.
        }
        root["operationsCostRevision"] = savedRevision;
        referenceJson = root.ToJsonString();
        reason = $"Tarifa modificada (revisión {savedRevision}). Los costos solicitados coinciden con Operations.";
        return true;
    }
}
