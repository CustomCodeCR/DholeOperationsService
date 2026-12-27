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
        decimal Quantity, decimal UnitCost, decimal CostAmount, string? CurrencyIso = null, string? CurrencyCatalogCode = null, Guid? CurrencyCatalogId = null);

    public const string ReferenceHistoryAction = "operations.pricing-review.reference-archived";
    public sealed record ReferenceHistory(Guid QuoteId, Guid AcceptedOptionId, int Revision, string SnapshotJson);

    public const string UpdatedLineAction = "operations.cost.updated-by-pricing";
    public sealed record UpdatedLine(string LineId, int CommercialRevision, decimal Amount, Guid? StageId);

    public const string UnquotedPickupLine = "pickup:unquoted";

    public static bool IsPickup(OperationsCommercialSnapshotReader.SnapshotCost row) =>
        (row.CostDetailType is "InlandTransport" or "OriginCharge" or "Pickup" or "PickupCharge") &&
        row.Description is { } description && System.Text.RegularExpressions.Regex.IsMatch(
            description.Trim(), @"^(recolecta|recolecci[oó]n|pickup|pick[ -]up|transporte de recolecta)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static bool RequiresPickup(OperationsCase operation)
    {
        try
        {
            using var document = JsonDocument.Parse(operation.OpeningDataJson ?? "{}");
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (root.TryGetProperty("requiresPickup", out var requires) && requires.ValueKind == JsonValueKind.True) return true;
            return new[] { "incoterm", "incotermName" }.Any(key => root.TryGetProperty(key, out var term) &&
                term.ValueKind == JsonValueKind.String && System.Text.RegularExpressions.Regex.IsMatch(
                    term.GetString() ?? "", @"\bEXW\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        }
        catch (JsonException) { return false; }
    }

    // Alias is supplied by Pricing from the active Config catalog item for the
    // persisted detail CurrencyId. Never accept a guessed ISO or convert amounts.
    private static bool SameCode(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? VerifiedIso(SavedCost saved) =>
        saved.CurrencyIso is { Length: 3 } iso && iso.All(c => c is >= 'A' and <= 'Z') &&
        (SameCode(saved.CurrencyCode, iso) || SameCode(saved.CurrencyCode, saved.CurrencyCatalogCode) ||
            SameCode(saved.CurrencyCode, saved.CurrencyCatalogId?.ToString("D")))
            ? iso : null;

    public static bool SameCurrency(string? historical, SavedCost saved) =>
        SameCode(historical, saved.CurrencyCode) ||
        (VerifiedIso(saved) is { } iso && (SameCode(historical, iso) ||
            SameCode(historical, saved.CurrencyCatalogCode) ||
            SameCode(historical, saved.CurrencyCatalogId?.ToString("D"))));

    /// <summary>Restore only missing, independently identified agent lines from the same accepted revision.</summary>
    public static string? RecoverAgentCosts(string snapshot, string replay)
    {
        if (JsonNode.Parse(snapshot) is not JsonObject current || JsonNode.Parse(replay) is not JsonObject incoming ||
            current["costLines"] is not JsonArray lines || incoming["costLines"] is not JsonArray source)
            return null;
        foreach (var key in new[] { "quoteId", "acceptedOptionId", "commercialRevision" })
            if (current[key] is null || !JsonNode.DeepEquals(current[key], incoming[key])) return null;
        var ids = OperationsCommercialSnapshotReader.Costs(snapshot, false)
            .Select(row => row.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = false;
        var candidates = OperationsCommercialSnapshotReader.Costs(replay, false)
            .GroupBy(row => row.Id, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.Single())
            .Where(row => SameCode(row.CostDetailType, "AgentCharge") && OperationsCostResponsibility.ValidLine(row));
        foreach (var row in candidates)
        {
            if (!ids.Add(row.Id)) continue;
            var item = source.OfType<JsonObject>().Single(line => SameCode(line["rateDetailId"]?.ToString(), row.Id));
            lines.Add(item.DeepClone());
            added = true;
        }
        return added ? current.ToJsonString() : null;
    }

    public static async Task<OperationsAcceptedQuoteSnapshot?> LoadAsync(OperationsDbContext db, Guid caseId,
        CancellationToken ct, int? revision = null)
    {
        var accepted = await db.AcceptedQuoteSnapshots.AsNoTracking().SingleOrDefaultAsync(x => x.CaseId == caseId && x.Case.SourceQuoteId == x.QuoteId && x.Case.SourceQuoteOptionId == x.AcceptedOptionId, ct);
        if (accepted is null) return null;
        var query = db.QuoteDiscrepancyReviews.AsNoTracking().Where(x => x.CaseId == caseId &&
            x.QuoteId == accepted.QuoteId && x.AcceptedOptionId == accepted.AcceptedOptionId &&
            x.ReconciledSnapshotJson != null);
        query = revision.HasValue ? query.Where(x => x.ReconciledRevision == revision.Value)
            : query.Where(x => x.ReconciledRevision >= accepted.CommercialRevision);
        var reference = await query.OrderByDescending(x => x.ReconciledRevision).ThenByDescending(x => x.RequestedAtUtc).FirstOrDefaultAsync(ct);
        if (reference is null)
        {
            if (!revision.HasValue || revision == accepted.CommercialRevision) return accepted;
            var history = await db.CaseAuditEntries.AsNoTracking()
                .Where(x => x.CaseId == caseId && x.ActionCode == ReferenceHistoryAction && x.AfterJson != null)
                .Select(x => x.AfterJson!).ToArrayAsync(ct);
            var archived = history.Select(x => JsonSerializer.Deserialize<ReferenceHistory>(x)!)
                .FirstOrDefault(x => x.Revision == revision && x.QuoteId == accepted.QuoteId && x.AcceptedOptionId == accepted.AcceptedOptionId);
            if (archived is null) return null;
            accepted.CommercialRevision = archived.Revision;
            accepted.SnapshotJson = archived.SnapshotJson;
            return accepted;
        }
        // Retain the real snapshot ID: historical cost checks refer to it by FK,
        // with the commercial reference revision providing independent identity.
        var referenceJson = reference.ReconciledSnapshotJson!;
        if (reference.ReconciledRevision == accepted.CommercialRevision)
            referenceJson = RecoverAgentCosts(referenceJson, accepted.SnapshotJson) ?? referenceJson;
        accepted.CommercialRevision = reference.ReconciledRevision!.Value;
        accepted.SnapshotJson = referenceJson;
        return accepted;
    }

    public static async Task<bool> HasUnambiguousAllocationAsync(OperationsDbContext db, OperationsCase operation,
        OperationsAcceptedQuoteSnapshot snapshot, CancellationToken ct) =>
        operation.SourceQuoteId == snapshot.QuoteId && operation.SourceQuoteOptionId == snapshot.AcceptedOptionId &&
        OperationsCommercialSnapshotReader.HasUnambiguousHistoricalIdtra(snapshot.SnapshotJson, operation.Idtra) &&
        !await db.Cases.AsNoTracking().AnyAsync(c => c.Id != operation.Id &&
            (c.SourceQuoteOptionId == snapshot.AcceptedOptionId ||
                (c.SourceQuoteOptionId == null && c.SourceQuoteId == snapshot.QuoteId)), ct) &&
        !await db.CaseQuoteLinks.AsNoTracking().AnyAsync(l => l.CaseId != operation.Id &&
            (l.Status == "ACCEPTED" || l.Status == "LINKED" || l.Status == "PENDING_LINK" ||
                l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_REPLACEMENT" ||
                l.Status == "PENDING_OPERATIONAL_UNLINK") &&
            (l.QuoteOptionId == snapshot.AcceptedOptionId ||
                (l.QuoteOptionId == null && l.QuoteId == snapshot.QuoteId)), ct);

    public const string AllocationAction = "operations.cost.idtra-assigned";
    public sealed record AssignedLine(Guid QuoteId, Guid QuoteOptionId, Guid LineId, string Reason);

    public sealed record Allocation(bool WholeQuote, string[] LineIds, bool HasMissingAssignments = false,
        string[]? UnassignedLineIds = null)
    {
        public bool CanAssign(string id) => UnassignedLineIds?.Contains(id, StringComparer.OrdinalIgnoreCase) == true;

        public bool Includes(string id) => WholeQuote || LineIds.Contains(id, StringComparer.OrdinalIgnoreCase);

        public IQueryable<OperationsCostCheck> Checks(OperationsDbContext db, OperationsAcceptedQuoteSnapshot snapshot, int? revision = null)
        {
            var referenceRevision = revision ?? snapshot.CommercialRevision;
            var checks = db.Set<OperationsCostCheck>().Where(x => x.CaseId == snapshot.CaseId &&
                x.SnapshotId == snapshot.Id && x.CommercialRevision == referenceRevision);
            return WholeQuote ? checks : checks.Where(x => LineIds.Contains(x.LineId.ToLower()));
        }
    }

    public static async Task<Allocation> ResolveAllocationAsync(OperationsDbContext db, OperationsCase operation,
        OperationsAcceptedQuoteSnapshot snapshot, CancellationToken ct)
    {
        if (snapshot.CaseId != operation.Id || operation.SourceQuoteId != snapshot.QuoteId ||
            operation.SourceQuoteOptionId != snapshot.AcceptedOptionId) return new(false, [], true);

        if (await HasUnambiguousAllocationAsync(db, operation, snapshot, ct)) return new(true, []);

        var configured = db.ReadCostIdtraAssignments(snapshot.AcceptedOptionId);
        var related = db.Cases.AsNoTracking().Where(c =>
            c.SourceQuoteOptionId == snapshot.AcceptedOptionId && c.SourceQuoteId == snapshot.QuoteId &&
            c.CompanyId == operation.CompanyId && c.AccountId == operation.AccountId &&
            db.CaseQuoteLinks.Any(link => link.CaseId == c.Id && link.QuoteId == snapshot.QuoteId &&
                link.QuoteOptionId == snapshot.AcceptedOptionId && link.IsPrimary && link.Status == "ACCEPTED"));
        var claims = await (from entry in db.CaseAuditEntries.AsNoTracking()
            join owner in related on entry.CaseId equals owner.Id
            where entry.ActionCode == AllocationAction && entry.AfterJson != null
            select new { entry.AfterJson, owner.SequenceNumber }).ToArrayAsync(ct);
        var linkedSequences = await related.Select(c => c.SequenceNumber).ToArrayAsync(ct);
        if (!linkedSequences.Contains(operation.SequenceNumber)) return new(false, [], true);
        var persisted = claims.Select(claim => (Claim: JsonSerializer.Deserialize<AssignedLine>(claim.AfterJson!), claim.SequenceNumber))
            .Where(x => x.Claim is not null && x.Claim.QuoteId == snapshot.QuoteId && x.Claim.QuoteOptionId == snapshot.AcceptedOptionId)
            .ToLookup(x => x.Claim!.LineId, x => x.SequenceNumber);

        // An existing revision check is bound to the original snapshot, IDTRA and line ID.
        // Use it as ownership evidence alongside the explicit commercial allocation.
        var checkedLines = await (from check in db.Set<OperationsCostCheck>().AsNoTracking()
            join owner in related on check.CaseId equals owner.Id
            join reference in db.AcceptedQuoteSnapshots.AsNoTracking() on check.SnapshotId equals reference.Id
            where reference.CaseId == owner.Id && reference.AcceptedOptionId == snapshot.AcceptedOptionId &&
                reference.QuoteId == snapshot.QuoteId && check.CommercialRevision <= snapshot.CommercialRevision
            select new { check.LineId, owner.SequenceNumber }).Distinct().ToArrayAsync(ct);
        var verified = checkedLines.Where(x => Guid.TryParse(x.LineId, out _))
            .ToLookup(x => Guid.Parse(x.LineId), x => x.SequenceNumber);
        var lines = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false)
            .GroupBy(row => row.Id, StringComparer.OrdinalIgnoreCase);
        var assigned = new List<string>();
        var available = new List<string>();
        var missing = false;
        foreach (var line in lines)
        {
            if (line.Count() != 1 || !Guid.TryParse(line.Key, out var id) || id == Guid.Empty)
            {
                missing = true;
                continue;
            }
            var configuredOwner = configured.GetValueOrDefault(id);
            var owners = persisted[id].Concat(verified[id]).Append(configuredOwner).Where(owner => owner > 0).Distinct().ToArray();
            if (owners is not [var owner] || !linkedSequences.Contains(owner))
            {
                if (owners.Length == 0) available.Add(line.Key);
                missing = true;
                continue;
            }
            if (owner == operation.SequenceNumber) assigned.Add(line.Key.ToLowerInvariant());
        }
        return new(false, assigned.ToArray(), missing, available.ToArray());
    }

    public static bool TryBuild(OperationsCase operation, OperationsAcceptedQuoteSnapshot snapshot,
        OperationsQuoteDiscrepancyReview review, int savedRevision, IReadOnlyList<SavedCost> savedCosts,
        IReadOnlyList<OperationsCostCheck> checks, out string? referenceJson, out string reason)
    {
        referenceJson = null;
        reason = "La revisión fue guardada, pero no se verificó la coincidencia de todos los costos solicitados.";
        if (savedRevision <= snapshot.CommercialRevision || (review.CommercialRevision != snapshot.CommercialRevision) ||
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

    // Commercial acceptance replaces the working reference and keeps the original
    // snapshot immutable. Legacy requests still require an exact operational match.
    internal static string? OperationsChargeId(string? notes) =>
        notes?.Split('·', StringSplitOptions.TrimEntries)
            .FirstOrDefault(part => part.StartsWith("Rubro Operations: ", StringComparison.Ordinal))?["Rubro Operations: ".Length..];

    internal static bool MatchesAdditionalCharge(OperationsCommercialSnapshotReader.SnapshotCost line,
        string operationLineId, OperationsQuoteComparison.AdditionalCostEvidence extra, Guid? sourceCostId)
    {
        var linked = OperationsChargeId(line.Notes);
        if (linked is not null && !SameCode(linked, operationLineId)) return false;
        if (sourceCostId.HasValue && !SameCode(line.SourceCostId, sourceCostId.Value.ToString("D"))) return false;
        var notes = line.Notes?.Split('·', StringSplitOptions.TrimEntries) ?? [];
        var supplier = line.SupplierName ?? notes.FirstOrDefault(part =>
            part.StartsWith("Proveedor Operations: ", StringComparison.Ordinal))?["Proveedor Operations: ".Length..];
        var legacySupplier = supplier is null && notes.SkipWhile(part => part != "Operations").Skip(1).FirstOrDefault() is { } legacy &&
            SameCode(legacy, extra.SupplierName);
        return SameCode(line.Description, extra.Description) &&
            (SameCode(supplier, extra.SupplierName) || legacySupplier ||
                supplier is null && sourceCostId.HasValue && !notes.Contains("Operations")) &&
            SameCode(line.CostDetailType, extra.CostDetailType) && SameCode(line.ChargeBasis, extra.ChargeBasis) &&
            line.Quantity == extra.Quantity && line.UnitCost == extra.UnitCost;
    }

    public static bool SameCostEquipment(string oldSnapshot, string newSnapshot)
    {
        static string[] Groups(string json) => JsonNode.Parse(json)?["equipment"] is JsonArray equipment
            ? equipment.OfType<JsonObject>().Select(group =>
                $"{group["equipmentId"] ?? group["equipmentCode"]}:{group["quantity"]}").Order(StringComparer.OrdinalIgnoreCase).ToArray()
            : [];
        return Groups(oldSnapshot).SequenceEqual(Groups(newSnapshot), StringComparer.OrdinalIgnoreCase);
    }

    public static bool SameCostIdentity(OperationsCommercialSnapshotReader.SnapshotCost original,
        OperationsCommercialSnapshotReader.SnapshotCost accepted) =>
        original.ServiceId == accepted.ServiceId && SameCode(original.ChargeBasis, accepted.ChargeBasis) &&
        SameCode(original.CostDetailType, accepted.CostDetailType) &&
        string.Equals(original.SourceCostId, accepted.SourceCostId, StringComparison.OrdinalIgnoreCase);

    public static bool MatchesHistoricalCostCheck(OperationsCostCheck check, string historicalSnapshot,
        string acceptedSnapshot, OperationsCommercialSnapshotReader.SnapshotCost accepted, SavedCost published,
        OperationsQuoteComparison.CostValue requested)
    {
        if (!SameCode(published.LineId.ToString("D"), check.LineId) ||
            check.Status is not ("CHANGED" or "MATCH") || check.ActualAmount != requested.Actual ||
            accepted.CostAmount != check.ActualAmount || !SameCurrency(check.CurrencyCode, published) ||
            !SameCurrency(requested.CurrencyCode, published) || !SameCurrency(accepted.CurrencyCode, published)) return false;
        var previous = OperationsCommercialSnapshotReader.Costs(historicalSnapshot, false)
            .Where(line => SameCode(line.Id, check.LineId)).ToArray();
        return previous is [var original] && original.CostAmount == check.QuotedAmount &&
            SameCode(original.CurrencyCode, requested.QuotedCurrencyCode ?? check.CurrencyCode) && original.Quantity == accepted.Quantity &&
            SameCostIdentity(original with { ServiceId = original.ServiceId ?? accepted.ServiceId }, accepted) &&
            (!SameCode(original.ChargeBasis, "PerContainer") || SameCostEquipment(historicalSnapshot, acceptedSnapshot));
    }

    public static bool TryBuildSavedSnapshot(OperationsCase operation, OperationsAcceptedQuoteSnapshot snapshot,
        OperationsQuoteDiscrepancyReview review, int savedRevision, IReadOnlyList<SavedCost> savedCosts,
        IReadOnlyList<OperationsCostCheck> checks, string savedSnapshotJson, out string? referenceJson, out string reason,
        bool commerciallyAccepted = false, IEnumerable<OperationsCaseServiceLine>? serviceProposals = null,
        IReadOnlyDictionary<string, string>? incoterms = null, Dictionary<string, string>? reconciledCosts = null, bool replayAcceptedReference = false)
    {
        referenceJson = null;
        reason = "La revisión guardada no coincide con la identidad de la solicitud.";
        if (savedRevision < snapshot.CommercialRevision ||
            (savedRevision == snapshot.CommercialRevision && !replayAcceptedReference) || (reconciledCosts is null && review.CommercialRevision != snapshot.CommercialRevision) ||
            review.CaseId != snapshot.CaseId || review.QuoteId != snapshot.QuoteId ||
            review.AcceptedOptionId != snapshot.AcceptedOptionId) return false;
        try
        {
            var source = JsonNode.Parse(savedSnapshotJson)?.AsObject();
            var root = JsonNode.Parse(snapshot.SnapshotJson)?.AsObject();
            if (source is null || root is null ||
                !Guid.TryParse(source["quoteId"]?.ToString(), out var quoteId) || quoteId != snapshot.QuoteId ||
                !Guid.TryParse(source["acceptedOptionId"]?.ToString(), out var optionId) || optionId != snapshot.AcceptedOptionId ||
                source["commercialRevision"]?.GetValue<int>() != savedRevision ||
                root["costLines"] is not JsonArray lines || source["costLines"] is not JsonArray proposedLines) return false;
            var comparison = OperationsQuoteComparison.WithCostChecks(
                OperationsQuoteComparison.Compare(operation, snapshot, serviceProposals, incoterms), snapshot, checks);
            var differences = comparison.Differences.ToArray();
            if (reconciledCosts is null && (comparison.Fingerprint != review.Fingerprint || differences.Length == 0))
            {
                reason = "La revisión fue guardada, pero el trámite cambió desde la solicitud. Revise las diferencias actuales.";
                return false;
            }
            var savedReference = new OperationsAcceptedQuoteSnapshot { Id = snapshot.Id, CaseId = snapshot.CaseId,
                QuoteId = snapshot.QuoteId, AcceptedOptionId = snapshot.AcceptedOptionId, CommercialRevision = savedRevision,
                SnapshotJson = savedSnapshotJson };
            var savedComparison = OperationsQuoteComparison.Compare(operation, savedReference, serviceProposals, incoterms);
            void Copy(string key) => root[key] = source[key]?.DeepClone();
            void CopyNested(string section, params string[] keys)
            {
                if (root[section] is not JsonObject target) { target = new JsonObject(); root[section] = target; }
                foreach (var key in keys) target[key] = source[section]?[key]?.DeepClone();
            }
            var requested = reconciledCosts is null ? differences :
                (JsonSerializer.Deserialize<OperationsQuoteComparison.Row[]>(review.DifferencesJson) ?? [])
                    .Concat(differences).DistinctBy(x => x.Field).ToArray();
            var useAcceptedReference = commerciallyAccepted && reconciledCosts is not null;
            if (useAcceptedReference)
                foreach (var key in new[] { "shipmentMode", "transportType", "operationType", "incoterm", "incotermName",
                    "route", "cargo", "providers", "equipment", "services", "pickupAddress", "pickupLocationsJson",
                    "inlandServiceLocationsJson", "warehouseId", "warehouseName", "deliveries", "delivery",
                    "crmAccountId", "clientName", "crmDivisionId", "crmDivisionName", "commercialRoutingScope" })
                    if (source.ContainsKey(key)) Copy(key);
            foreach (var field in requested.Where(x => !useAcceptedReference && !x.Field.StartsWith("cost:", StringComparison.Ordinal)))
            {
                var matches = savedComparison.Rows.Any(x => x.Field == field.Field && x.Status == "MATCH");
                if (!matches && reconciledCosts is null)
                {
                    reason = "La revisión fue guardada, pero no coincide: " + field.Label + ".";
                    return false;
                }
                if (field.Field.StartsWith("service:", StringComparison.Ordinal))
                {
                    if (!matches) continue;
                    if (!Guid.TryParse(field.Field[8..], out var serviceId) ||
                        root["services"] is not JsonArray originalServices || source["services"] is not JsonArray savedServices)
                        return false;
                    var acceptedService = savedServices.OfType<JsonObject>().SingleOrDefault(x =>
                        Guid.TryParse(x["serviceId"]?.ToString(), out var id) && id == serviceId);
                    var originalService = originalServices.OfType<JsonObject>().SingleOrDefault(x =>
                        Guid.TryParse(x["serviceId"]?.ToString(), out var id) && id == serviceId);
                    if (field.Current is null)
                    {
                        if (acceptedService is not null || originalService is null) return false;
                        originalServices.Remove(originalService);
                    }
                    else
                    {
                        if (acceptedService is null || originalService is not null) return false;
                        originalServices.Add(acceptedService.DeepClone());
                    }
                    continue;
                }
                if (OperationsQuoteComparison.IsIndividualEquipment(field.Field))
                {
                    CopyNested("cargo", "overweightUnits", "overweightThresholdKg", "overweight", "cargoLinesJson");
                    Copy("equipment");
                    continue;
                }
                switch (field.Field)
                {
                    case "shipmentType": Copy("shipmentMode"); break;
                    case "transportType": Copy("transportType"); break;
                    case "overweight": CopyNested("cargo", "overweight"); break;
                    case "warehouseId": Copy("warehouseId"); Copy("warehouseName"); break;
                    case "incoterm": Copy("incoterm"); Copy("incotermName"); break;
                    case "pol": CopyNested("route", "polId", "polName", "polCode"); break;
                    case "poe": CopyNested("route", "poeId", "poeName", "poeCode"); break;
                    case "pod": CopyNested("route", "podId", "podName", "podCode"); break;
                    case "pickupAddress": Copy("pickupAddress"); Copy("pickupLocationsJson"); break;
                    case "equipment": Copy("equipment"); break;
                    case "cargoDescription": CopyNested("cargo", "cargoLinesJson"); break;
                    case "packageCount": CopyNested("cargo", "packages"); break;
                    case "weightValue":
                        CopyNested("cargo", "weightKg");
                        if (commerciallyAccepted) { CopyNested("cargo", "overweight", "cargoLinesJson"); Copy("equipment"); }
                        break;
                    case "volumeValue": CopyNested("cargo", "volumeCbm"); break;
                    case "cargoDimensions":
                    case "cargoStackability":
                    case "cargoLengthCm":
                    case "cargoWidthCm":
                    case "cargoHeightCm":
                        CopyNested("cargo", "cargoLinesJson");
                        break;
                    case "cargoChargeableKg":
                        CopyNested("cargo", "airChargeableWeightKg", "chargeableWeightKg", "kgPerCbm");
                        break;
                    case "cargoChargeableCbm":
                        CopyNested("cargo", "chargeableVolumeCbm", "kgPerCbm");
                        break;
                    case "cargoOverweightUnits":
                        CopyNested("cargo", "overweightUnits", "overweightThresholdKg", "overweight");
                        Copy("equipment");
                        break;
                    case "carrierReference": CopyNested("providers", "carrierId", "carrierName", "carrierCode"); break;
                    case "agentReference": CopyNested("providers", "agentId", "agentName", "agentCode"); break;
                    case "airline" when reconciledCosts is not null: CopyNested("providers", "airline", "airlineId"); break;
                    case "destinationAddress" when reconciledCosts is not null: Copy("deliveries"); Copy("delivery"); break;
                    case "crmAccountId" when reconciledCosts is not null: Copy("crmAccountId"); Copy("clientName"); break;
                    case "crmDivisionId" when reconciledCosts is not null: Copy("crmDivisionId"); Copy("crmDivisionName"); break;
                    default:
                        if (reconciledCosts is not null) continue;
                        reason = "Campo operativo no conciliable: " + field.Label;
                        return false;
                }
            }
            var originalCosts = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false);
            var savedRows = OperationsCommercialSnapshotReader.Costs(savedSnapshotJson, false);
            if (savedCosts.Select(x => x.LineId).Distinct().Count() != savedCosts.Count ||
                savedRows.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != savedRows.Count ||
                originalCosts.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != originalCosts.Count)
                return false;
            var proposed = savedCosts.ToDictionary(x => x.LineId.ToString("D"), StringComparer.OrdinalIgnoreCase);
            var validChecks = checks.Where(x => x.CaseId == snapshot.CaseId && x.SnapshotId == snapshot.Id &&
                x.CommercialRevision == snapshot.CommercialRevision).GroupBy(x => x.LineId, StringComparer.OrdinalIgnoreCase)
                .Where(x => x.Count() == 1).ToDictionary(x => x.Key, x => x.Single(), StringComparer.OrdinalIgnoreCase);
            bool ValidSaved(SavedCost cost) => cost.LineId != Guid.Empty &&
                (useAcceptedReference ? cost.Quantity >= 0 : cost.Quantity > 0) &&
                cost.UnitCost >= 0 && cost.CostAmount >= 0 && cost.UnitCost * cost.Quantity == cost.CostAmount;
            var matchedAdditions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sameEquipment = SameCostEquipment(snapshot.SnapshotJson, savedSnapshotJson);
            bool ApplyCost(OperationsQuoteComparison.Row change)
            {
                var id = change.Field[5..];
                validChecks.TryGetValue(id, out var check);
                if (change.CostValue is { } expected)
                {
                    if (useAcceptedReference)
                        check = new OperationsCostCheck {
                            Status = change.AdditionalCost is not null || id == UnquotedPickupLine ? "ADDITIONAL" : "CHANGED",
                            ActualAmount = expected.Actual, QuotedAmount = expected.Quoted, CurrencyCode = expected.CurrencyCode };
                    else if (check is null || expected.Actual != check.ActualAmount || !SameCode(expected.CurrencyCode, check.CurrencyCode))
                        return false;
                }
                if (check is null) return false;
                if (id == UnquotedPickupLine)
                {
                    if (check.Status != "ADDITIONAL" || check.ActualAmount <= 0 || (!replayAcceptedReference && originalCosts.Any(IsPickup))) return false;
                    var candidates = savedRows.Where(IsPickup).Where(x =>
                        (replayAcceptedReference || !originalCosts.Any(o => SameCode(o.Id, x.Id))) &&
                        (OperationsChargeId(x.Notes) is not { } linked || SameCode(linked, id))).ToArray();
                    if (candidates.Length != 1 || !proposed.TryGetValue(candidates[0].Id, out var pickup) ||
                        !ValidSaved(pickup) || !SameCurrency(check.CurrencyCode, pickup) ||
                        pickup.CostAmount != check.ActualAmount) return false;
                    var newLine = proposedLines.OfType<JsonObject>().SingleOrDefault(x => SameCode(x["rateDetailId"]?.ToString(), candidates[0].Id));
                    if (newLine is null) return false;
                    var added = newLine.DeepClone().AsObject();
                    foreach (var key in new[] { "unitSale", "commercialUnitSale", "commercialSaleSubtotal", "commercialSaleTotal", "commercialTaxAmount", "destinationTaxRate", "applyDestinationTax" })
                        added.Remove(key);
                    if (VerifiedIso(pickup) is { } pickupIso) { added["currencyCode"] = pickupIso; added["currencyName"] = pickupIso; }
                    if (!matchedAdditions.Add(candidates[0].Id)) return false;
                    lines.Add(added);
                    reconciledCosts?.Add(id, candidates[0].Id);
                    return true;
                }
                if (change.AdditionalCost is { } extra)
                {
                    if (check.Status != "ADDITIONAL" || check.QuotedAmount != 0 || check.ActualAmount <= 0) return false;
                    var candidates = savedRows.Where(x => (replayAcceptedReference || !originalCosts.Any(o => SameCode(o.Id, x.Id))) &&
                        MatchesAdditionalCharge(x, id, extra, change.SourceCostId) && x.CostAmount == check.ActualAmount &&
                        proposed.TryGetValue(x.Id, out var candidate) && ValidSaved(candidate) &&
                        SameCurrency(extra.CurrencyCode, candidate) && candidate.CostAmount == check.ActualAmount &&
                        candidate.Quantity == extra.Quantity && candidate.UnitCost == extra.UnitCost &&
                        SameCode(candidate.ChargeBasis, extra.ChargeBasis) && SameCode(candidate.CostDetailType, extra.CostDetailType)).ToArray();
                    var linked = candidates.Where(row => SameCode(OperationsChargeId(row.Notes), id)).ToArray();
                    if (linked.Length > 0) candidates = linked;
                    if (candidates.Length != 1 || !matchedAdditions.Add(candidates[0].Id)) return false;
                    var newLine = proposedLines.OfType<JsonObject>().SingleOrDefault(x => SameCode(x["rateDetailId"]?.ToString(), candidates[0].Id));
                    if (newLine is null) return false;
                    var added = newLine.DeepClone().AsObject();
                    foreach (var key in new[] { "unitSale", "commercialUnitSale", "commercialSaleSubtotal", "commercialSaleTotal", "commercialTaxAmount", "destinationTaxRate", "applyDestinationTax" })
                        added.Remove(key);
                    if (VerifiedIso(proposed[candidates[0].Id]) is { } extraIso) { added["currencyCode"] = extraIso; added["currencyName"] = extraIso; }
                    lines.Add(added);
                    reconciledCosts?.Add(id, candidates[0].Id);
                    return true;
                }
                var original = originalCosts.SingleOrDefault(x => SameCode(x.Id, id));
                var acceptedLine = savedRows.SingleOrDefault(row => SameCode(row.Id, id));
                if (original is null || acceptedLine is null || !proposed.TryGetValue(id, out var saved) || !ValidSaved(saved) ||
                    check.Status != "CHANGED" || (check.QuotedAmount != original.CostAmount &&
                        !(replayAcceptedReference && original.CostAmount == saved.CostAmount)) ||
                    check.ActualAmount != saved.CostAmount || !SameCurrency(check.CurrencyCode, saved) ||
                    (!SameCurrency(original.CurrencyCode, saved) &&
                        (!useAcceptedReference || !SameCode(original.CurrencyCode, change.CostValue?.QuotedCurrencyCode))) ||
                    (!useAcceptedReference && original.Quantity != saved.Quantity) ||
                    !SameCostIdentity(original, acceptedLine) ||
                    (!sameEquipment && SameCode(original.ChargeBasis, "PerContainer"))) return false;
                var item = lines.OfType<JsonObject>().SingleOrDefault(x => SameCode(x["rateDetailId"]?.ToString(), id));
                if (item is null) return false;
                item["commercialUnitCost"] = saved.UnitCost;
                item["commercialCostSubtotal"] = saved.CostAmount;
                if (VerifiedIso(saved) is { } iso) { item["currencyCode"] = iso; item["currencyName"] = iso; }
                reconciledCosts?.Add(id, id);
                return true;
            }
            foreach (var change in requested.Where(x => x.Field.StartsWith("cost:", StringComparison.Ordinal)))
            {
                if (!ApplyCost(change) && reconciledCosts is null)
                {
                    reason = "La revisión fue guardada, pero no coincide el costo solicitado: " + change.Label + ".";
                    return false;
                }
            }
            if (commerciallyAccepted)
            {
                // Only a commercially accepted revision can replace the operational
                // cost reference in full. New recalculated rows (e.g. overweight)
                // become available for independent validation, not pre-marked MATCH.
                if (savedRows.Count != proposed.Count) return false;
                var approvedLines = new JsonArray();
                foreach (var row in savedRows)
                {
                    if (!proposed.TryGetValue(row.Id, out var approved) || !ValidSaved(approved) ||
                        row.Quantity != approved.Quantity || row.UnitCost != approved.UnitCost ||
                        row.CostAmount != approved.CostAmount || !SameCurrency(row.CurrencyCode, approved) ||
                        !SameCode(row.ChargeBasis, approved.ChargeBasis) || !SameCode(row.CostDetailType, approved.CostDetailType))
                        return false;
                    var line = proposedLines.OfType<JsonObject>().SingleOrDefault(x => SameCode(x["rateDetailId"]?.ToString(), row.Id));
                    if (line is null) return false;
                    var clean = line.DeepClone().AsObject();
                    foreach (var key in new[] { "unitSale", "commercialUnitSale", "commercialSaleSubtotal", "commercialSaleTotal", "commercialTaxAmount", "destinationTaxRate", "applyDestinationTax" })
                        clean.Remove(key);
                    if (VerifiedIso(approved) is { } iso) { clean["currencyCode"] = iso; clean["currencyName"] = iso; }
                    approvedLines.Add(clean);
                }
                root["costLines"] = approvedLines;
            }
            if (useAcceptedReference) Copy("commercialRevision");
            root["operationsCostRevision"] = savedRevision;
            referenceJson = root.ToJsonString();
            reason = $"Tarifa modificada (revisión {savedRevision}). Los cambios solicitados coinciden con Operations.";
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            reason = "La revisión guardada contiene una referencia operativa inválida o ambigua.";
            return false;
        }
    }
}
