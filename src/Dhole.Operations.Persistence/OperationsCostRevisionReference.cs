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

    public const string UnquotedPickupLine = "pickup:unquoted";

    public static bool IsPickup(OperationsCommercialSnapshotReader.SnapshotCost row) =>
        (row.CostDetailType is "InlandTransport" or "OriginCharge" or "Pickup" or "PickupCharge") &&
        row.Description is { } description && System.Text.RegularExpressions.Regex.IsMatch(
            description.Trim(), @"^(recolecta|recolecci[oó]n|pickup|pick[ -]up|transporte de recolecta)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // The same manual sections and charge bases offered by the Pricing wizard.
    public static readonly string[] ManualSections = ["pickup_origin", "origin_charges", "international_freight", "destination_charges", "delivery_destination"];
    public static readonly string[] ManualChargeBases = ["PerShipment", "PerService", "PerContainer", "PerTruck", "PerTeu", "PerPickup", "PerCbm", "PerChargeableCbm", "PerCft", "PerChargeableCft", "PerKg", "PerLb", "Per100Kg", "PerTon", "PerPallet", "PerPackage", "PerDocument"];
    public static string ManualArea(string section) => section is "destination_charges" or "delivery_destination" ? "DESTINATION" : "ORIGIN";
    public static string ManualDetailType(string section) => section switch {
        "pickup_origin" or "delivery_destination" => "InlandTransport",
        "origin_charges" => "OriginCharge", "international_freight" => "Freight",
        "destination_charges" => "DestinationCharge", _ => throw new ArgumentException("Invalid section")
    };
    public static readonly string[] CatalogDetailTypes = ["Freight", "OriginCharge", "DestinationCharge", "PortCharge", "CustomsCharge", "InlandTransport", "AgentCharge", "Documentation", "Insurance", "Other"];
    public static bool CatalogSectionAllowed(string type, string section) => type switch
    {
        "Freight" => section == "international_freight",
        "OriginCharge" => section == "origin_charges",
        "DestinationCharge" => section == "destination_charges",
        "InlandTransport" => section is "pickup_origin" or "delivery_destination",
        "Documentation" => section is "origin_charges" or "international_freight" or "destination_charges",
        "Insurance" => section is "international_freight" or "destination_charges",
        _ => CatalogDetailTypes.Contains(type) && section is ("origin_charges" or "destination_charges")
    };
    public static bool IsGenericAdditional(OperationsCostCheck check) =>
        Guid.TryParse(check.LineId, out var id) && id != Guid.Empty && !string.IsNullOrWhiteSpace(check.AdditionalName) &&
        check.AdditionalName.Length <= 200 && ManualSections.Contains(check.AdditionalSection ?? "") &&
        ManualChargeBases.Contains(check.AdditionalChargeBasis ?? "") &&
        (check.AdditionalCatalogItemId is null || (check.AdditionalCatalogItemId != Guid.Empty &&
            CatalogSectionAllowed(check.AdditionalDetailType ?? "", check.AdditionalSection!)));
    public static bool MatchesGenericAdditional(OperationsCostCheck check, OperationsCommercialSnapshotReader.SnapshotCost row) =>
        IsGenericAdditional(check) && SameCode(check.AdditionalName, row.Description) &&
        SameCode(check.AdditionalDetailType ?? ManualDetailType(check.AdditionalSection!), row.CostDetailType) &&
        SameCode(check.AdditionalChargeBasis, row.ChargeBasis) &&
        row.Notes?.Contains("OperationsAdditional:" + check.LineId + ":" + check.AdditionalSection, StringComparison.OrdinalIgnoreCase) == true;

    public static readonly string[] AdditionalKinds = ["pickup", "redestino", "anticipado", "overweight"];
    public static string AdditionalId(string kind) => kind + ":unquoted";
    public static string AdditionalLabel(string kind) => kind switch {
        "pickup" => "Recolecta", "redestino" => "Redestino", "anticipado" => "Anticipado", "overweight" => "Sobrepeso", _ => throw new ArgumentException("Unknown additional charge")
    };
    public static string AdditionalArea(string kind) => kind == "pickup" ? "ORIGIN" : "DESTINATION";
    public static bool MatchesAdditional(string kind, OperationsCommercialSnapshotReader.SnapshotCost row) =>
        kind == "pickup" ? IsPickup(row) :
        row.CostDetailType == "DestinationCharge" && row.Description is { } label &&
        System.Text.RegularExpressions.Regex.IsMatch(label.Trim(), "^" + AdditionalLabel(kind) + @"\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    public static bool RequiresAdditional(OperationsCase operation, string kind)
    {
        if (kind == "pickup") return RequiresPickup(operation);
        if (!AdditionalKinds.Contains(kind)) return false;
        try
        {
            var data = Dhole.Operations.Domain.Services.OperationsOriginDetails.ReadShared(
                Dhole.Operations.Domain.Services.OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            if (kind == "overweight") return data["overweight"]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true;
            return string.Equals(data["portHandlingMode"]?.ToString(), AdditionalLabel(kind), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { return false; }
    }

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

    // Only requested fields and verified costs are projected. Original acceptance
    // and its sales remain immutable; extra unrelated changes are not approved.
    public static bool TryBuildSavedSnapshot(OperationsCase operation, OperationsAcceptedQuoteSnapshot snapshot,
        OperationsQuoteDiscrepancyReview review, int savedRevision, IReadOnlyList<SavedCost> savedCosts,
        IReadOnlyList<OperationsCostCheck> checks, string savedSnapshotJson, out string? referenceJson, out string reason,
        bool commerciallyAccepted = false)
    {
        referenceJson = null;
        reason = "La revisión guardada no coincide con la identidad de la solicitud.";
        if (savedRevision <= snapshot.CommercialRevision || review.CommercialRevision != snapshot.CommercialRevision ||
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
                OperationsQuoteComparison.Compare(operation, snapshot), snapshot, checks);
            var differences = comparison.Differences.ToArray();
            if (comparison.Fingerprint != review.Fingerprint || differences.Length == 0)
            {
                reason = "La revisión fue guardada, pero el trámite cambió desde la solicitud. Revise las diferencias actuales.";
                return false;
            }
            var savedReference = new OperationsAcceptedQuoteSnapshot { Id = snapshot.Id, CaseId = snapshot.CaseId,
                QuoteId = snapshot.QuoteId, AcceptedOptionId = snapshot.AcceptedOptionId, CommercialRevision = savedRevision,
                SnapshotJson = savedSnapshotJson };
            var savedComparison = OperationsQuoteComparison.Compare(operation, savedReference);
            void Copy(string key) => root[key] = source[key]?.DeepClone();
            void CopyNested(string section, params string[] keys)
            {
                if (root[section] is not JsonObject target) { target = new JsonObject(); root[section] = target; }
                foreach (var key in keys) target[key] = source[section]?[key]?.DeepClone();
            }
            foreach (var field in differences.Where(x => !x.Field.StartsWith("cost:", StringComparison.Ordinal)))
            {
                if (!savedComparison.Rows.Any(x => x.Field == field.Field && x.Status == "MATCH"))
                {
                    reason = "La revisión fue guardada, pero no coincide: " + field.Label + ".";
                    return false;
                }
                switch (field.Field)
                {
                    case "accountId": Copy("crmAccountId"); Copy("clientName"); break;
                    case "services": Copy("services"); break;
                    case "consolidation": Copy("consolidationId"); Copy("consolidationNumber"); Copy("consolidationReference"); break;
                    case "portHandlingMode": Copy("portHandlingMode"); break;
                    case "isImo": CopyNested("cargo", "isImo", "cargoLinesJson"); break;
                    case "stackable": CopyNested("cargo", "stackable", "cargoLinesJson"); break;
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
                    case "carrierReference": CopyNested("providers", "carrierId", "carrierName", "carrierCode"); break;
                    case "agentReference": CopyNested("providers", "agentId", "agentName", "agentCode"); break;
                    default: reason = "Campo operativo no conciliable: " + field.Label; return false;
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
            bool ValidSaved(SavedCost cost) => cost.LineId != Guid.Empty && cost.Quantity > 0 &&
                cost.UnitCost >= 0 && cost.CostAmount >= 0 && cost.UnitCost * cost.Quantity == cost.CostAmount;
            foreach (var change in differences.Where(x => x.Field.StartsWith("cost:", StringComparison.Ordinal)))
            {
                var id = change.Field[5..];
                reason = "La revisión fue guardada, pero no coincide el costo solicitado: " + change.Label + ".";
                if (!validChecks.TryGetValue(id, out var check)) return false;
                var additionalKind = AdditionalKinds.SingleOrDefault(kind => AdditionalId(kind) == id);
                var generic = IsGenericAdditional(check);
                if (generic || additionalKind is not null)
                {
                    bool Match(OperationsCommercialSnapshotReader.SnapshotCost row) => generic ?
                        MatchesGenericAdditional(check, row) : MatchesAdditional(additionalKind!, row);
                    if (check.Status is not ("ADDITIONAL" or "ADDITIONAL_PENDING") || originalCosts.Any(Match)) return false;
                    var candidates = savedRows.Where(Match).Where(x => !originalCosts.Any(o => SameCode(o.Id, x.Id))).ToArray();
                    if (candidates.Length != 1 || !proposed.TryGetValue(candidates[0].Id, out var pickup) ||
                        !ValidSaved(pickup) || (check.Status == "ADDITIONAL" &&
                        (!SameCurrency(check.CurrencyCode, pickup) || pickup.CostAmount != check.ActualAmount)) ||
                        (check.Status == "ADDITIONAL_PENDING" && (pickup.CostAmount <= 0 || string.IsNullOrWhiteSpace(pickup.CurrencyCode)))) return false;
                    var newLine = proposedLines.OfType<JsonObject>().SingleOrDefault(x => SameCode(x["rateDetailId"]?.ToString(), candidates[0].Id));
                    if (newLine is null) return false;
                    var added = newLine.DeepClone().AsObject();
                    foreach (var key in new[] { "unitSale", "commercialUnitSale", "commercialSaleSubtotal", "commercialSaleTotal", "commercialTaxAmount", "destinationTaxRate", "applyDestinationTax" })
                        added.Remove(key);
                    if (VerifiedIso(pickup) is { } pickupIso) { added["currencyCode"] = pickupIso; added["currencyName"] = pickupIso; }
                    lines.Add(added);
                    continue;
                }
                var original = originalCosts.SingleOrDefault(x => SameCode(x.Id, id));
                if (original is null || !proposed.TryGetValue(id, out var saved) || !ValidSaved(saved) ||
                    check.Status != "CHANGED" || check.QuotedAmount != original.CostAmount ||
                    check.ActualAmount != saved.CostAmount || !SameCode(check.CurrencyCode, original.CurrencyCode) ||
                    !SameCurrency(original.CurrencyCode, saved) || original.Quantity != saved.Quantity ||
                    !SameCode(original.ChargeBasis, saved.ChargeBasis) || !SameCode(original.CostDetailType, saved.CostDetailType)) return false;
                var item = lines.OfType<JsonObject>().SingleOrDefault(x => SameCode(x["rateDetailId"]?.ToString(), id));
                if (item is null) return false;
                item["commercialUnitCost"] = saved.UnitCost;
                item["commercialCostSubtotal"] = saved.CostAmount;
                if (VerifiedIso(saved) is { } iso) { item["currencyCode"] = iso; item["currencyName"] = iso; }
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
