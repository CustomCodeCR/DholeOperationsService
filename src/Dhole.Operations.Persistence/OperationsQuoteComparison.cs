using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.Persistence;

/// <summary>Compare the persisted accepted snapshot with independent operational data.
/// Never fill missing operational fields from the quote before comparing.</summary>
public static class OperationsQuoteComparison
{
    public sealed record Row(string Field, string Label, string? Quoted, string? Current, string Status,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? ReferenceFingerprint = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        AdditionalCharge? Additional = null);
    public sealed record AdditionalCharge(string Name, string Section, string ChargeBasis, bool PendingCost, string? CurrencyCode, decimal? TotalCost, string? Reason, Guid? CatalogItemId = null, string? DetailType = null);
    public sealed record Result(bool HasSnapshot, string Fingerprint, IReadOnlyList<Row> Rows)
    {
        public IEnumerable<Row> Differences => Rows.Where(x => x.Status == "CHANGED");
    }
    private static JsonElement Parse(string? json)
    {
        try { using var doc = JsonDocument.Parse(json ?? "{}"); return doc.RootElement.Clone(); }
        catch (JsonException) { return default; }
    }
    private static JsonElement Get(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
    private static string? Text(JsonElement e, string name)
    {
        var value = Get(e, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() :
            value.ValueKind == JsonValueKind.Number ? value.GetRawText() : null;
    }
    private static string? Label(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || Guid.TryParse(value, out _) ||
            System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Z][A-Z0-9]+-\d{4}-\d+$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return null;
        return value.Trim();
    }
    private static Guid? CatalogId(JsonElement e, string name) =>
        Guid.TryParse(Text(e, name), out var id) && id != Guid.Empty ? id : null;

    private static string? Flag(JsonElement e, string name) => Get(e, name).ValueKind switch
    {
        JsonValueKind.True => "Sí",
        JsonValueKind.False => "No",
        _ => null
    };

    private static decimal? Number(JsonElement e, string name) =>
        decimal.TryParse(Text(e, name), NumberStyles.Number, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : null;
    private static string? Quantity(decimal? value, string unit) =>
        value.HasValue ? value.Value.ToString("0.####", CultureInfo.InvariantCulture) + " " + unit : null;
    private static decimal? CurrentQuantity(JsonElement e, string valueKey, string unitKey, string normalKey,
        string canonical, string alternate, decimal factor)
    {
        var amount = Number(e, valueKey);
        var unit = Text(e, unitKey)?.ToUpperInvariant();
        return amount.HasValue && unit == canonical ? amount :
            amount.HasValue && unit == alternate ? amount * factor : Number(e, normalKey);
    }
    private static string? Equipment(JsonElement data, string nameKey, string codeKey)
    {
        if (data.ValueKind != JsonValueKind.Array) return null;
        var values = new List<(string Name, decimal Count)>();
        foreach (var item in data.EnumerateArray())
        {
            var name = Label(Text(item, codeKey)) ?? Label(Text(item, nameKey));
            var count = Number(item, "quantity");
            if (name is null || !count.HasValue) return null;
            values.Add((name.ToUpperInvariant(), count.Value));
        }
        return values.Count == 0 ? "Sin equipos" : string.Join(", ", values.GroupBy(x => x.Name)
            .OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Sum(v => v.Count)
                .ToString("0.####", CultureInfo.InvariantCulture) + " × " + x.Key));
    }
    private static string? IncotermCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(raw.ToUpperInvariant(),
            @"\b(EXW|FCA|FAS|FOB|CFR|CIF|CPT|CIP|DAP|DPU|DDP)\b");
        return match.Success ? match.Value : null;
    }
    private static string? Term(JsonElement e) =>
        IncotermCode(Text(e, "incoterm")) ?? IncotermCode(Text(e, "incotermName")) ??
        Label(Text(e, "incotermName")) ?? Label(Text(e, "incoterm"));

    public static string? CargoDescription(JsonElement cargo)
    {
        var lines = Parse(Text(cargo, "cargoLinesJson"));
        if (lines.ValueKind != JsonValueKind.Array) return null;
        return lines.EnumerateArray().Select(line => Label(Text(line, "description")) ??
            Label(Text(line, "Description"))).FirstOrDefault(name => name is not null);
    }
    private static string? ServiceSet(JsonElement list)
    {
        if (list.ValueKind != JsonValueKind.Array) return null;
        var ids = new List<string>();
        foreach (var item in list.EnumerateArray())
        {
            var id = item.ValueKind == JsonValueKind.String ? item.GetString() :
                Text(item, "serviceId") ?? Text(item, "id");
            if (!Guid.TryParse(id, out var parsed) || parsed == Guid.Empty) return null;
            ids.Add(parsed.ToString("D"));
        }
        return string.Join(",", ids.Distinct().OrderBy(x => x, StringComparer.Ordinal));
    }
    private static string ServiceLabels(JsonElement list)
    {
        var names = list.EnumerateArray().Select(item =>
            Label(Text(item, "serviceName")) ?? Label(Text(item, "name")) ?? Label(Text(item, "label")) ?? Label(Text(item, "serviceCode")) ?? "Servicio registrado");
        return list.GetArrayLength() == 0 ? "Sin servicios" : string.Join(", ", names.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
    }
    private static string? CargoFlag(JsonElement cargo, string key)
    {
        var explicitFlag = Flag(cargo, key);
        if (explicitFlag is not null) return explicitFlag;
        var lines = Parse(Text(cargo, "cargoLinesJson"));
        if (lines.ValueKind != JsonValueKind.Array || lines.GetArrayLength() == 0) return null;
        var flags = lines.EnumerateArray().Select(line => Flag(line, key) ?? Flag(line, char.ToUpperInvariant(key[0]) + key[1..])).ToArray();
        if (key == "isStackable")
        {
            if (flags.Contains("No")) return "No";
            return flags.All(x => x == "Sí") ? "Sí" : null;
        }
        if (flags.Contains("Sí")) return "Sí";
        return flags.All(x => x == "No") ? "No" : null;
    }
    public static Result Compare(OperationsCase operation, OperationsAcceptedQuoteSnapshot? snapshot)
    {
        if (snapshot is null) return new(false, "", []);
        var quote = Parse(snapshot.SnapshotJson);
        var current = Parse(operation.OpeningDataJson);
        if (current.ValueKind == JsonValueKind.Object)
            current = JsonSerializer.SerializeToElement(OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(current.GetRawText())));
        if (quote.ValueKind != JsonValueKind.Object) return new(false, "", []);
        var route = Get(quote, "route");
        var cargo = Get(quote, "cargo");
        var providers = Get(quote, "providers");
        var rows = new List<Row>();
        void Add(string key, string label, string? quoted, string? actual, bool knownEqual = false, bool confirmedAddition = false)
        {
            quoted = Label(quoted); actual = Label(actual);
            var status = knownEqual ? "MATCH" : confirmedAddition && quoted is null && actual is not null ? "CHANGED" : quoted is null || actual is null ? "UNCONFIRMED" :
                string.Equals(quoted, actual, StringComparison.OrdinalIgnoreCase) ? "MATCH" : "CHANGED";
            rows.Add(new(key, label, quoted, actual, status));
        }
        void AddCatalog(string key, string label, JsonElement quotedData, JsonElement actualData,
            string idKey, string? quotedName, string? actualName)
        {
            var quotedId = CatalogId(quotedData, idKey);
            var actualId = CatalogId(actualData, idKey) ?? (key is "pol" or "poe" or "pod" ? CatalogId(actualData, key + "CatalogId") : null);
            if (!quotedId.HasValue || !actualId.HasValue)
            {
                Add(key, label, quotedName, actualName);
                return;
            }
            var quotedLabel = Label(quotedName) ?? "Referencia cotizada";
            var actualLabel = Label(actualName) ?? "Referencia operativa";
            if (quotedId == actualId)
            {
                // Renamed catalog labels do not constitute a commercial change.
                rows.Add(new(key, label, quotedLabel, Label(actualName) ?? quotedLabel, "MATCH"));
                return;
            }
            if (string.Equals(quotedLabel, actualLabel, StringComparison.OrdinalIgnoreCase))
                actualLabel += " (referencia diferente)";
            var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                quotedId.Value.ToString("D") + ":" + actualId.Value.ToString("D"))));
            rows.Add(new(key, label, quotedLabel, actualLabel, "CHANGED", identity));
        }
        var quotedAccount = CatalogId(quote, "crmAccountId");
        if (quotedAccount.HasValue && operation.AccountId != Guid.Empty)
        {
            var before = Label(Text(quote, "clientName")) ?? "Cuenta cotizada";
            var after = Label(Text(current, "clientName")) ?? "Cuenta del expediente";
            var match = quotedAccount.Value == operation.AccountId;
            if (!match && string.Equals(before, after, StringComparison.OrdinalIgnoreCase)) after += " (cuenta diferente)";
            var identity = match ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(quotedAccount.Value.ToString("D") + ":" + operation.AccountId.ToString("D"))));
            rows.Add(new("accountId", "Cuenta", before, after, match ? "MATCH" : "CHANGED", identity));
        }
        var quotedServices = Get(quote, "services");
        var actualServices = Get(current, "serviceSelections");
        if (actualServices.ValueKind != JsonValueKind.Array || actualServices.GetArrayLength() == 0) actualServices = Get(current, "services");
        var beforeServices = ServiceSet(quotedServices);
        var afterServices = ServiceSet(actualServices);
        if (beforeServices is not null && afterServices is not null)
        {
            var equal = beforeServices == afterServices;
            rows.Add(new("services", "Servicios", ServiceLabels(quotedServices), ServiceLabels(actualServices), equal ? "MATCH" : "CHANGED",
                equal ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(beforeServices + ":" + afterServices)))));
        }
        else if (quotedServices.ValueKind == JsonValueKind.Array || actualServices.ValueKind == JsonValueKind.Array)
            rows.Add(new("services", "Servicios", quotedServices.ValueKind == JsonValueKind.Array ? ServiceLabels(quotedServices) : null,
                actualServices.ValueKind == JsonValueKind.Array ? ServiceLabels(actualServices) : null, "UNCONFIRMED"));
        Add("shipmentType", "Tipo de embarque", Text(quote, "shipmentMode")?.ToUpperInvariant(), Text(current, "shipmentType")?.ToUpperInvariant() ?? operation.ModalityCode.ToUpperInvariant());
        Add("transportType", "Transporte", OperationsOriginTransport.Normalize(Text(quote, "transportType"), Text(quote, "shipmentMode")), OperationsOriginTransport.Normalize(Text(current, "transportType"), operation.ModalityCode));
        var quoteIncoterm = Text(quote, "incoterm");
        var actualIncoterm = Text(current, "incoterm");
        Add("incoterm", "Incoterm", Term(quote), Term(current),
            !string.IsNullOrWhiteSpace(quoteIncoterm) && string.Equals(quoteIncoterm, actualIncoterm, StringComparison.OrdinalIgnoreCase));
        AddCatalog("pol", "POL · Origen", route, current, "polId", Text(route, "polName"), Text(current, "pol"));
        AddCatalog("poe", "POE · Entrada", route, current, "poeId", Text(route, "poeName"), Text(current, "poe"));
        AddCatalog("pod", "POD · Destino", route, current, "podId", Text(route, "podName"), Text(current, "pod"));
        Add("cargoDescription", "Descripción de mercancía", CargoDescription(cargo), Text(current, "cargoDescription"));
        Add("packageCount", "Bultos", Quantity(Number(cargo, "packages"), "bultos"),
            Quantity(Get(current, "packageCount").ValueKind != JsonValueKind.Undefined ? Number(current, "packageCount") : Number(current, "packages"), "bultos"));
        Add("weightValue", "Peso (kg)", Quantity(Number(cargo, "weightKg"), "kg"),
            Quantity(CurrentQuantity(current, "actualWeightValue", "actualWeightUnit", "actualWeightKg", "KG", "LB", 0.45359237m)
                ?? (Number(current, "quotedWeightKg").HasValue || operation.ApertureType == "AUTOMATIC"
                    ? null : CurrentQuantity(current, "weightValue", "weightUnit", "weightKg", "KG", "LB", 0.45359237m)), "kg"));
        Add("volumeValue", "Volumen (CBM)", Quantity(Number(cargo, "volumeCbm"), "CBM"),
            Quantity(CurrentQuantity(current, "volumeValue", "volumeUnit", "volumeCbm", "CBM", "CFT", 0.028316846592m), "CBM"));
        Add("equipment", "Equipos y cantidades", Equipment(Get(quote, "equipment"), "equipmentName", "equipmentCode"),
            Equipment(Get(current, "equipment"), "equipmentName", "equipmentType"));
        AddCatalog("carrierReference", "Naviera", providers, current, "carrierId",
            Text(providers, "carrierName"), Text(current, "carrierReference") ?? Text(current, "carrierName"));
        AddCatalog("agentReference", "Agente / co-loader", providers, current, "agentId",
            Text(providers, "agentName"), Text(current, "agentReference") ?? Text(current, "agentName"));
        if (CatalogId(quote, "warehouseId").HasValue || CatalogId(current, "warehouseId").HasValue)
            AddCatalog("warehouseId", "Bodega / WHS", quote, current, "warehouseId",
                Text(quote, "warehouseName"), Text(current, "whsName"));
        var shipment = Text(current, "shipmentType")?.ToUpperInvariant() ?? operation.ModalityCode.ToUpperInvariant();
        var imoQuoted = CargoFlag(cargo, "isImo") ?? Flag(quote, "isImo");
        if (imoQuoted is not null || Flag(current, "isImo") is not null)
            Add("isImo", "Carga IMO", imoQuoted, Flag(current, "isImo"));
        var stackableQuoted = CargoFlag(cargo, "isStackable") ?? Flag(cargo, "stackable");
        if ((shipment is "LCL" or "LTL" or "AIR" or "AIRCONSOL") && (stackableQuoted is not null || Flag(current, "stackable") is not null))
            Add("stackable", "Estibable", stackableQuoted, Flag(current, "stackable"));
        if (shipment is "LCL" or "LTL")
        {
            var quotedConsolidation = Text(quote, "consolidationNumber") ?? Text(quote, "consolidationReference");
            var actualConsolidation = Text(current, "consolidationNumber") ?? Text(current, "consolidationReference");
            if (quotedConsolidation is not null || actualConsolidation is not null)
                Add("consolidation", "Consolidado", quotedConsolidation, actualConsolidation);
        }
        if (Text(quote, "portHandlingMode") is not null || Text(current, "portHandlingMode") is not null)
            Add("portHandlingMode", "Redestino / Anticipado", Text(quote, "portHandlingMode"), Text(current, "portHandlingMode"));
        // Legacy snapshots use null for unknown overweight; only compare explicit flags.
        if (Flag(cargo, "overweight") is not null || Flag(current, "overweight") is not null)
            Add("overweight", "Sobrepeso", Flag(cargo, "overweight"), Flag(current, "overweight"));
        // A new pickup is confirmed only when explicitly required or when the confirmed
        // operational Incoterm becomes EXW. Absent legacy information is not a change.
        Add("pickupAddress", "Dirección de recolecta", Text(quote, "pickupAddress"), Text(current, "pickupAddress"),
            confirmedAddition: Term(quote) is not null and not "EXW" &&
                (Term(current) == "EXW" || Get(current, "requiresPickup").ValueKind == JsonValueKind.True));
        // Optional fields absent in both records are not a discrepancy.
        rows.RemoveAll(x => x.Quoted is null && x.Current is null && x.Status != "MATCH" &&
            x.Field is "pickupAddress" or "carrierReference" or "agentReference" or "equipment" or "cargoDescription");
        return BuildResult(snapshot, rows);
    }

    private static Result BuildResult(OperationsAcceptedQuoteSnapshot snapshot, IReadOnlyList<Row> rows)
    {
        var changes = rows.Where(x => x.Status == "CHANGED").ToArray();
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { snapshot.QuoteId, snapshot.AcceptedOptionId,
                snapshot.CommercialRevision, changes }))));
        return new(true, fingerprint, rows);
    }

    // Costs are deliberately attached only by an authorized caller. Each check is
    // bound to this exact immutable accepted snapshot and line, not to another IDTRA.
    public static Result WithCostChecks(Result comparison, OperationsAcceptedQuoteSnapshot? snapshot,
        IEnumerable<OperationsCostCheck> checks)
    {
        if (!comparison.HasSnapshot || snapshot is null) return comparison;
        var byId = checks.Where(x => x.SnapshotId == snapshot.Id && x.CaseId == snapshot.CaseId &&
            x.CommercialRevision == snapshot.CommercialRevision)
            .GroupBy(x => x.LineId).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
        var rows = comparison.Rows.ToList();
        foreach (var line in OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false)
            .GroupBy(x => x.Id).Where(g => g.Count() == 1).Select(g => g.Single()))
        {
            if (!Guid.TryParse(line.Id, out var id) || id == Guid.Empty || line.CostAmount is null ||
                !byId.TryGetValue(line.Id, out var check) || check.Status is not ("MATCH" or "CHANGED") ||
                check.QuotedAmount != line.CostAmount.Value ||
                !string.Equals(check.CurrencyCode, line.CurrencyCode, StringComparison.OrdinalIgnoreCase) ||
                check.Difference != check.ActualAmount - check.QuotedAmount ||
                (check.Status == "MATCH" && check.Difference != 0) ||
                (check.Status == "CHANGED" && check.Difference == 0)) continue;
            var currency = Label(line.CurrencyName) ?? Label(line.CurrencyCode) ?? "Moneda registrada";
            string Amount(decimal n) => currency + " " + n.ToString("0.####", CultureInfo.InvariantCulture);
            var actual = Amount(check.ActualAmount);
            if (check.Status == "CHANGED")
                actual += " (diferencia " + check.Difference.ToString("+0.####;-0.####;0", CultureInfo.InvariantCulture) +
                    "; motivo: " + check.Reason + ")";
            rows.Add(new("cost:" + line.Id, "Costo · " + (Label(line.Description) ?? "Rubro"), Amount(check.QuotedAmount),
                actual, check.Status));
        }
        foreach (var check in byId.Values.Where(OperationsCostRevisionReference.IsGenericAdditional).OrderBy(x => x.LineId, StringComparer.Ordinal))
        {
            if (check.QuotedAmount != 0 || check.Status is not ("ADDITIONAL" or "ADDITIONAL_PENDING") ||
                check.Difference != check.ActualAmount) continue;
            var pending = check.Status == "ADDITIONAL_PENDING";
            if (pending ? (check.ActualAmount != 0 || check.CurrencyCode != "PENDING") :
                (check.ActualAmount <= 0 || check.CurrencyCode.Length != 3)) continue;
            var amount = check.ActualAmount.ToString("0.####", CultureInfo.InvariantCulture);
            var actual = pending ? "Pendiente de costo en Pricing" :
                check.CurrencyCode + " " + amount + " (diferencia +" + amount + "; motivo: " + check.Reason + ")";
            rows.Add(new("cost:" + check.LineId, "Costo · " + check.AdditionalName, null, actual, "CHANGED",
                Additional: new(check.AdditionalName!, check.AdditionalSection!, check.AdditionalChargeBasis!, pending,
                    pending ? null : check.CurrencyCode, pending ? null : check.ActualAmount, check.Reason, check.AdditionalCatalogItemId, check.AdditionalDetailType)));
        }
        foreach (var kind in OperationsCostRevisionReference.AdditionalKinds)
        {
            var id = OperationsCostRevisionReference.AdditionalId(kind);
            if (OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false).Any(row => OperationsCostRevisionReference.MatchesAdditional(kind, row)) ||
                !byId.TryGetValue(id, out var check) || check.QuotedAmount != 0) continue;
            if (check.Status == "ADDITIONAL_PENDING" && check.ActualAmount == 0 && check.Difference == 0 && check.CurrencyCode == "PENDING")
            {
                rows.Add(new("cost:" + id, "Costo · " + OperationsCostRevisionReference.AdditionalLabel(kind), null,
                    "Pendiente de costo en Pricing", "CHANGED", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(check.Reason ?? "")))));
                continue;
            }
            if (check.Status != "ADDITIONAL" || check.ActualAmount <= 0 || check.Difference != check.ActualAmount || string.IsNullOrWhiteSpace(check.CurrencyCode)) continue;
            var amount = check.ActualAmount.ToString("0.####", CultureInfo.InvariantCulture);
            rows.Add(new("cost:" + id, "Costo · " + OperationsCostRevisionReference.AdditionalLabel(kind), null,
                check.CurrencyCode + " " + amount + " (diferencia +" + amount + "; motivo: " + check.Reason + ")", "CHANGED"));
        }
        return BuildResult(snapshot, rows);
    }

    public static bool RequiresFullRequotation(Result comparison, int changedCostThreshold = 6) =>
        comparison.Differences.Any(x => x.Field is "shipmentType" or "transportType" or "incoterm" or "pol" or "poe" or "pod" or "pickupAddress" or "equipment" or "warehouseId" or "accountId" or "services" or "consolidation" or "portHandlingMode") ||
        comparison.Differences.Count(x => x.Field.StartsWith("cost:", StringComparison.Ordinal)) >= Math.Max(1, changedCostThreshold);

    public static string Severity(Result comparison, string? reviewStatus, int changedCostThreshold = 6) =>
        !comparison.HasSnapshot ? "UNKNOWN" :
        RequiresFullRequotation(comparison, changedCostThreshold) ? "RED" :
        reviewStatus is null && comparison.Differences.Any() &&
            comparison.Differences.All(x => x.Field.StartsWith("cost:", StringComparison.Ordinal)) ? "YELLOW" :
        comparison.Differences.Any() ? reviewStatus switch {
            "RESOLVED_NO_PRICE_CHANGE" => comparison.Rows.Any(x => x.Status == "UNCONFIRMED") ? "YELLOW" : "GREEN",
            "PENDING_PRICING" => "YELLOW",
            _ => "RED"
        } : comparison.Rows.Any(x => x.Status == "UNCONFIRMED") ? "YELLOW" : "GREEN";
}
