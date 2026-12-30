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
    public sealed record AdditionalCostEvidence(string Description, string SupplierName, string Area, string CurrencyCode,
        string CostDetailType, string ChargeBasis, decimal Quantity, decimal UnitCost);
    public sealed record CatalogChangeEvidence(Guid OriginalId, Guid RequestedId);
    public sealed record CargoVolumeEvidence(decimal PhysicalCbm, decimal ChargeableCbm,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        decimal? ReservedExtraCbm = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        decimal? PhysicalWeightKg = null);
    public sealed record CostValue(string CurrencyCode, decimal Quoted, decimal Actual, string? QuotedCurrencyCode = null);
    public sealed record ChangeSource(Guid ActorId, Guid? TeamId, string? Team, string? Stage,
        DateTimeOffset AtUtc, string? Previous, Guid? StageId = null, string? ActorName = null,
        string? Country = null, string? Segment = null, string? Service = null, string? Reason = null);
    public sealed record Row(string Field, string Label, string? Quoted, string? Current, string Status,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? ReferenceFingerprint = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        AdditionalCostEvidence? AdditionalCost = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        CatalogChangeEvidence? CatalogChange = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        Guid? SourceCostId = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string[]? ConfirmedCostIds = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? ConfirmedPickupAddress = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        OperationsCargoCommercialEvidence.DraftLine[]? CargoDraft = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        OperationsCargoCommercialEvidence.EquipmentWeightGroup[]? EquipmentWeightDraft = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        ChangeSource? Change = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        CostValue? CostValue = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        bool? MeasurementManual = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        decimal? MeasurementValue = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        OperationsCargoCommercialEvidence.DraftEquipment? EquipmentBefore = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        OperationsCargoCommercialEvidence.DraftEquipment? EquipmentAfter = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        CargoVolumeEvidence? CargoVolumes = null);
    public sealed record Result(bool HasSnapshot, string Fingerprint, IReadOnlyList<Row> Rows)
    {
        public IEnumerable<Row> Differences => Rows.Where(x => x.Status == "CHANGED");
    }
    public static Row[] PendingDraft(Result current, IReadOnlyCollection<Row> submitted, bool respondingToCorrection = false) =>
        current.Rows.Where(row =>
            (row.Status == "CHANGED" && !submitted.Any(previous => SameSubmittedValue(row, previous))) ||
            (respondingToCorrection && row.Status is ("MATCH" or "AUTHORIZED") && submitted.Any(previous =>
                previous.Field == row.Field && !SameSubmittedValue(row, previous))))
            .ToArray();

    private static bool SameSubmittedValue(Row row, Row previous) =>
        OperationsDiscrepancyDecisions.SameValue(row, previous) &&
        JsonSerializer.Serialize(row.CargoDraft) == JsonSerializer.Serialize(previous.CargoDraft) &&
        (row.Field is "equipment" or "weightValue" || IsIndividualEquipment(row.Field) ||
            JsonSerializer.Serialize(row.EquipmentWeightDraft) == JsonSerializer.Serialize(previous.EquipmentWeightDraft));

    public static OperationsQuoteDiscrepancyReview? CreateExwPickupReview(
        OperationsCase operation, OperationsAcceptedQuoteSnapshot snapshot, Result comparison,
        Guid reviewId, Guid actor, DateTimeOffset requestedAtUtc, int costThreshold)
    {
        if (reviewId == Guid.Empty || actor == Guid.Empty || !comparison.HasSnapshot ||
            snapshot.CaseId != operation.Id || snapshot.QuoteId != operation.SourceQuoteId ||
            snapshot.AcceptedOptionId != operation.SourceQuoteOptionId ||
            snapshot.CommercialRevision < 1 || comparison.Fingerprint.Length != 64) return null;
        var changes = comparison.Differences.ToArray();
        var terms = changes.Where(x => x.Field == "incoterm" && x.Current == "EXW").ToArray();
        if (terms.Length != 1 || (!changes.Any(x => x.Field == "pickupAddress" && !string.IsNullOrWhiteSpace(x.Current)) &&
            string.IsNullOrWhiteSpace(terms[0].ConfirmedPickupAddress))) return null;
        var full = RequiresFullRequotation(comparison, costThreshold);
        var reason = (full ? "Recotización integral requerida: " : "Diferencias entre QUO aceptada y trámite: ") +
            string.Join("; ", changes.Select(x => x.Label + ": " + x.Quoted + " → " + x.Current));
        // The reason is a display summary; the complete immutable rows are
        // independently serialized. A long cargo description must not prevent
        // recovery of every change or silently truncate its evidence.
        if (reason.Length > 2000)
            reason = (full ? "Recotización integral requerida: " : "Diferencias entre QUO aceptada y trámite: ") +
                changes.Length + " diferencias verificadas. Consulte el detalle completo de la solicitud.";
        return new OperationsQuoteDiscrepancyReview
        {
            Id = reviewId, CaseId = operation.Id, QuoteId = snapshot.QuoteId, AcceptedOptionId = snapshot.AcceptedOptionId,
            CommercialRevision = snapshot.CommercialRevision, Fingerprint = comparison.Fingerprint,
            DifferencesJson = JsonSerializer.Serialize(changes), Reason = reason, RequestedBy = actor, RequestedAtUtc = requestedAtUtc
        };
    }

    // A structural edit must introduce a confirmed commercial discrepancy, not
    // merely re-submit an unrelated historical difference or a catalog label rename.
    private static bool IsRouteEditField(string field) => field is "shipmentType" or "transportType" or
        "incoterm" or "pol" or "poe" or "pod" or "equipment" or "carrierReference" or "agentReference" or "airline";

    public static OperationsQuoteDiscrepancyReview? CreateRouteEditReview(OperationsCase operation,
        OperationsAcceptedQuoteSnapshot snapshot, Result previous, Result current, Guid actor, int costThreshold)
    {
        if (actor == Guid.Empty || !previous.HasSnapshot || !current.HasSnapshot ||
            snapshot.CaseId != operation.Id || snapshot.QuoteId != operation.SourceQuoteId ||
            snapshot.AcceptedOptionId != operation.SourceQuoteOptionId || snapshot.CommercialRevision < 1 ||
            current.Fingerprint.Length != 64) return null;
        var changes = current.Differences.ToArray();
        if (!changes.Any(row => IsRouteEditField(row.Field) && !previous.Differences.Any(old =>
            old.Field == row.Field && (row.ReferenceFingerprint is not null
                ? old.ReferenceFingerprint == row.ReferenceFingerprint
                : old.ReferenceFingerprint is null && string.Equals(old.Current, row.Current, StringComparison.OrdinalIgnoreCase))))) return null;
        var full = RequiresFullRequotation(current, costThreshold);
        var reason = (full ? "Recotización integral requerida: " : "Diferencias entre QUO aceptada y trámite: ") +
            string.Join("; ", changes.Select(x => x.Label + ": " + x.Quoted + " → " + x.Current));
        // Preserve all evidence separately; long operational descriptions must
        // not block a valid edit or truncate the immutable evidence rows.
        if (reason.Length > 2000)
            reason = (full ? "Recotización integral requerida: " : "Diferencias entre QUO aceptada y trámite: ") +
                changes.Length + " diferencias verificadas. Consulte el detalle completo de la solicitud.";
        return new OperationsQuoteDiscrepancyReview
        {
            CaseId = operation.Id, QuoteId = snapshot.QuoteId, AcceptedOptionId = snapshot.AcceptedOptionId,
            CommercialRevision = snapshot.CommercialRevision, Fingerprint = current.Fingerprint,
            DifferencesJson = JsonSerializer.Serialize(changes), Reason = reason, RequestedBy = actor
        };
    }

    // A historical replay is safe only with the exact accepted snapshot and
    // nonempty, persisted change rows. Unknown evidence stays unconfirmed.
    public static bool CanReplayHistoricalEvidence(OperationsCase operation,
        OperationsQuoteDiscrepancyReview review, OperationsAcceptedQuoteSnapshot? snapshot)
    {
        if (snapshot is null || review.CaseId != operation.Id || snapshot.CaseId != operation.Id ||
            review.QuoteId != operation.SourceQuoteId || review.AcceptedOptionId != operation.SourceQuoteOptionId ||
            snapshot.QuoteId != review.QuoteId || snapshot.AcceptedOptionId != review.AcceptedOptionId ||
            review.CommercialRevision < 1 || snapshot.CommercialRevision != review.CommercialRevision)
            return false;
        try
        {
            using var doc = JsonDocument.Parse(review.DifferencesJson ?? "[]");
            return doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0 &&
                doc.RootElement.EnumerateArray().All(row => row.ValueKind == JsonValueKind.Object &&
                    !string.IsNullOrWhiteSpace(Text(row, "Field")) &&
                    !string.IsNullOrWhiteSpace(Text(row, "Label")) && Text(row, "Status") == "CHANGED");
        }
        catch (JsonException) { return false; }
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
    // Compare physical dimensions only when the accepted quote has one cargo
    // line and the operator supplied explicit measurements. Do not distribute
    // aggregate measurements among several heterogeneous packages.
    private static decimal? CargoDimension(JsonElement cargo, string camel, string pascal)
    {
        var lines = Parse(Text(cargo, "cargoLinesJson"));
        if (lines.ValueKind != JsonValueKind.Array || lines.GetArrayLength() != 1) return null;
        var line = lines[0];
        return Number(line, camel) ?? Number(line, pascal);
    }

    private static string? SingleInlandAddress(JsonElement quote, string plural, string singular)
    {
        var inland = Parse(Text(quote, "inlandServiceLocationsJson"));
        var points = Get(inland, plural);
        if (points.ValueKind == JsonValueKind.Array)
            return points.GetArrayLength() == 1 ? Text(points[0], "address") ?? Text(points[0], "Address") : null;
        var point = Get(inland, singular);
        return Text(point, "address") ?? Text(point, "Address");
    }

    private static string? IncotermCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(raw.ToUpperInvariant(),
            @"\b(EXW|FCA|FAS|FOB|CFR|CIF|CPT|CIP|DAP|DPU|DDP)\b");
        return match.Success ? match.Value : null;
    }
    public static string? Term(JsonElement e, IReadOnlyDictionary<string, string>? incoterms)
    {
        // A verified persisted identity takes precedence over a stale display name.
        foreach (var key in new[] { "incoterm", "incotermId", "incotermCode", "incotermCatalogCode" })
        {
            var raw = Text(e, key);
            if (IncotermCode(raw) is { } literal) return literal;
            if (raw is not null && incoterms is not null && incoterms.TryGetValue(raw, out var resolved) &&
                IncotermCode(resolved) is { } code) return code;
        }
        return IncotermCode(Text(e, "incotermName"));
    }

    public static string? CargoDescription(JsonElement cargo)
    {
        var lines = Parse(Text(cargo, "cargoLinesJson"));
        if (lines.ValueKind != JsonValueKind.Array) return null;
        return lines.EnumerateArray().Select(line => Label(Text(line, "description")) ??
            Label(Text(line, "Description"))).FirstOrDefault(name => name is not null);
    }
    public const string QuoteProposalSource = "QUOTE_PROPOSAL";
    public const string QuoteRemovalPending = "PENDING_REMOVAL";
    public const string QuoteRemovalResolved = "RESOLVED_REMOVAL";

    public static bool IsServiceRemoval(OperationsCaseServiceLine line) =>
        line.ReviewStatus is QuoteRemovalPending or QuoteRemovalResolved;

    public static bool TryReadQuotedServiceIds(string snapshotJson, out HashSet<Guid> ids)
    {
        ids = [];
        var services = Get(Parse(snapshotJson), "services");
        if (services.ValueKind != JsonValueKind.Array) return false;
        foreach (var item in services.EnumerateArray())
        {
            var id = CatalogId(item, "serviceId");
            if (!id.HasValue || !ids.Add(id.Value)) return false;
        }
        return true;
    }

    public static Result Compare(OperationsCase operation, OperationsAcceptedQuoteSnapshot? snapshot,
        IEnumerable<OperationsCaseServiceLine>? serviceProposals = null,
        IReadOnlyDictionary<string, string>? incoterms = null)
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
            // Bound large dimension profiles for the existing immutable messaging contract.
            if ((quoted?.Length ?? 0) > 5000 || (actual?.Length ?? 0) > 5000)
            {
                string? Compact(string? value) => value is null || value.Length <= 5000 ? value :
                    value[..450] + " … SHA256 " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
                rows.Add(new(key,label,Compact(quoted),Compact(actual),status,
                    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { quoted,actual }))))));
            }
            else rows.Add(new(key, label, quoted, actual, status));
        }
        void AddCatalog(string key, string label, JsonElement quotedData, JsonElement actualData,
            string idKey, string? quotedName, string? actualName, string? currentIdKey = null)
        {
            var quotedId = CatalogId(quotedData, idKey);
            // Operations stores verified route edits under the CatalogId key; old
            // polId/poeId/podId may still reflect the accepted quote.
            var actualId = currentIdKey is null ? CatalogId(actualData, idKey)
                : CatalogId(actualData, currentIdKey) ?? CatalogId(actualData, idKey);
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
            rows.Add(new(key, label, quotedLabel, actualLabel, "CHANGED", identity,
                CatalogChange: new(quotedId.Value, actualId.Value)));
        }
        // Compare canonical CRM IDs after an administrative reassignment.
        // Older accepted quotes do not carry a CRM division: keep the original
        // operational identity as an explicitly labelled comparison baseline.
        var baseline = Get(current, "customerChangeBaseline");
        if (baseline.ValueKind == JsonValueKind.Object)
        {
            void AddCustomer(string field, string label, Guid? previousId, Guid? currentId, string? previousName, string? currentName)
            {
                if (previousId == currentId) return;
                var oldLabel = previousName ?? previousId?.ToString("D") ?? "Sin división";
                var newLabel = currentName ?? currentId?.ToString("D") ?? "Sin división";
                if (oldLabel == newLabel) newLabel += " (identificador diferente)";
                var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{previousId:D}:{currentId:D}")));
                rows.Add(new(field, label, oldLabel, newLabel, "CHANGED", fingerprint));
            }
            AddCustomer("crmAccountId", "Cuenta CRM", CatalogId(quote, "crmAccountId") ?? CatalogId(baseline, "accountId"),
                operation.AccountId, Text(quote, "clientName") ?? Text(baseline, "accountName"), Text(current, "clientName"));
            var quoteDivision = CatalogId(quote, "crmDivisionId");
            AddCustomer("crmDivisionId", quoteDivision.HasValue ? "División CRM" : "División CRM (referencia operativa anterior)",
                quoteDivision ?? CatalogId(baseline, "divisionId"), CatalogId(current, "crmDivisionId"),
                Text(quote, "crmDivisionName") ?? Text(baseline, "divisionName"), Text(current, "crmDivisionName"));
        }
        Add("shipmentType", "Tipo de embarque",
            OperationsOriginTransport.ComparableShipment(Text(quote, "shipmentMode"), OperationsOriginTransport.QuotedTransport(quote)),
            OperationsOriginTransport.ComparableShipment(Text(current, "shipmentType") ?? operation.ModalityCode, Text(current, "transportType")));
        Add("transportType", "Transporte", OperationsOriginTransport.Normalize(OperationsOriginTransport.QuotedTransport(quote), Text(quote, "shipmentMode")), OperationsOriginTransport.Normalize(Text(current, "transportType"), operation.ModalityCode));
        var quoteIncoterm = Text(quote, "incoterm");
        var actualIncoterm = Text(current, "incoterm");
        var quotedTerm = Term(quote, incoterms);
        var operationalTerm = Term(current, incoterms);
        Add("incoterm", "Incoterm", quotedTerm, operationalTerm,
            quotedTerm is null && operationalTerm is null && !string.IsNullOrWhiteSpace(quoteIncoterm) &&
            string.Equals(quoteIncoterm, actualIncoterm, StringComparison.OrdinalIgnoreCase));
        AddCatalog("pol", "POL · Origen", route, current, "polId", Text(route, "polName"), Text(current, "pol"), "polCatalogId");
        AddCatalog("poe", "POE · Entrada", route, current, "poeId", Text(route, "poeName"), Text(current, "poe"), "poeCatalogId");
        var currentShipment = Text(current, "shipmentType")?.ToUpperInvariant() ?? operation.ModalityCode.ToUpperInvariant();
        var currentTransport = OperationsOriginTransport.Normalize(Text(current, "transportType"), currentShipment);
        if (OperationsOriginTransport.UsesPod(currentTransport))
            AddCatalog("pod", "POD · Destino", route, current, "podId", Text(route, "podName"), Text(current, "pod"), "podCatalogId");
        // Description, CABYS and line identities are documentary data, not commercial changes.
        // Full-load cargo is only compared where a quoted charge basis depends on it.
        var mode = OperationsCargoDetail.Modality(operation.ModalityCode,
            OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson)));
        var fullLoad = OperationsCargoDetail.IsFull(mode);
        var bases = Get(quote, "costLines").ValueKind == JsonValueKind.Array
            ? Get(quote, "costLines").EnumerateArray().Select(x => Text(x,"chargeBasis")).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string?>(StringComparer.OrdinalIgnoreCase);
        var compareWeight = !fullLoad || bases.Overlaps(["PerKg","Per100Kg","PerTon","PerLb"]);
        var compareVolume = !fullLoad || bases.Overlaps(["PerCbm","PerCft","PerChargeableCbm","PerChargeableCft"]);
        var comparePackages = !fullLoad && bases.Contains("PerPackage");
        var quoted = OperationsCargoCommercialEvidence.Quoted(cargo);
        // Historical air snapshots already have immutable freight quantities. Use
        // those only when every freight row has the same known weight basis.
        if (mode == "AIR" && quoted.ChargeableKg is null && Get(quote,"costLines").ValueKind == JsonValueKind.Array)
        {
            var weights = Get(quote,"costLines").EnumerateArray()
                .Where(x => Text(x,"costDetailType") == "Freight")
                .Select(x => (Number(x,"quantity"),Text(x,"chargeBasis")) switch {
                    (decimal n,"PerKg") when n > 0 => (decimal?)n,
                    (decimal n,"PerLb") when n > 0 => n * .45359237m,
                    (decimal n,"Per100Kg") when n > 0 => n * 100m,
                    (decimal n,"PerTon") when n > 0 => n * 1000m,
                    _ => null
                }).ToArray();
            if (weights.Length > 0 && weights.All(x=>x.HasValue) &&
                weights.Select(x=>Math.Round(x!.Value,4,MidpointRounding.AwayFromZero)).Distinct().Count() == 1)
                quoted = quoted with { ChargeableKg = Math.Round(weights[0]!.Value,4,MidpointRounding.AwayFromZero) };
        }
        var detail = OperationsCargoDetail.Read(operation.CargoDetailJson);
        var overrides = OperationsCargoOverrides.Read(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        if (detail is { Lines.Length: > 0 })
            overrides = overrides with { PhysicalVolumeCbm = null, PhysicalWeightKg = null };
        var quotedOverrides = Get(cargo, "measurementOverrides");
        var quotedBillableVolume = quoted.ChargeableVolumeCbm ?? (mode == "AIR" ? quoted.VolumeCbm : Number(cargo, "chargeableQuantity"));
        void DiscardInheritedLclOverrides(decimal? physical)
        {
            if (mode != "LCL" || physical is not > 0 || quoted.VolumeCbm is not > 0 ||
                Math.Round(physical.Value, 6) == Math.Round(quoted.VolumeCbm.Value, 6)) return;
            overrides = overrides with
            {
                ChargeableVolumeCbm = overrides.ChargeableVolumeCbm == (Number(quotedOverrides, "chargeableVolumeCbm") ?? Number(quotedOverrides, "ChargeableVolumeCbm") ?? quotedBillableVolume)
                    ? null : overrides.ChargeableVolumeCbm,
                ChargeableWeightKg = overrides.ChargeableWeightKg == (Number(quotedOverrides, "chargeableWeightKg") ?? Number(quotedOverrides, "ChargeableWeightKg") ?? quoted.ChargeableKg)
                    ? null : overrides.ChargeableWeightKg
            };
        }
        void AddMeasurement(string field, string label, decimal? before, decimal? after, string unit, decimal? manual)
        {
            bool applicable = OperationsCargoOverrides.Applies(mode);
            string? Display(decimal? value) => applicable
                ? (value.HasValue ? value.Value.ToString("0.######", CultureInfo.InvariantCulture) + " " + unit : null)
                : Quantity(value, unit);
            Add(field, label, Display(before), Display(after));
            if (applicable)
                rows[^1] = rows[^1] with { MeasurementManual = manual.HasValue, MeasurementValue = after };
        }
        void MarkInformational(string field, bool commercial)
        {
            if (!commercial && rows[^1].Field == field && rows[^1].Status != "MATCH")
                rows[^1] = rows[^1] with { Status = "INFORMATIONAL" };
        }
        void AddChargeable(decimal? physicalVolume, decimal? volume, decimal? weight,
            decimal? physicalWeight, decimal? reservedExtra)
        {
            if (!OperationsCargoOverrides.Applies(mode)) return;
            var quotedWeight = quoted.ChargeableKg ?? (overrides.ChargeableWeightKg.HasValue && mode != "AIR" ? quoted.GrossKg : null);
            if (quotedBillableVolume.HasValue)
            {
                AddMeasurement("cargoChargeableCbm", "Volumen cobrable (CBM)", quotedBillableVolume, volume, "CBM", overrides.ChargeableVolumeCbm);
                if (mode == "LCL" && overrides.ChargeableVolumeCbm is null &&
                    rows.Any(row => row.Field == "volumeValue" && row.Status == "CHANGED"))
                    MarkInformational("cargoChargeableCbm", false);
            }
            if (quotedWeight.HasValue || mode == "AIR")
                AddMeasurement("cargoChargeableKg", "Peso cobrable (kg)", quotedWeight, weight, "kg", overrides.ChargeableWeightKg);
            if (physicalVolume is decimal physical && volume is decimal chargeable)
            {
                var index = mode == "LCL" ? rows.FindIndex(row => row.Field == "volumeValue" && row.Status == "CHANGED") : -1;
                if (index < 0) index = rows.FindLastIndex(row => row.Status == "CHANGED" &&
                    row.Field is "volumeValue" or "cargoChargeableCbm" or "weightValue" or "cargoChargeableKg" or
                        "cargoDimensions" or "cargoStackability" or "packageCount");
                if (index >= 0) rows[index] = rows[index] with { CargoVolumes = new(physical, chargeable,
                    mode == "LCL" ? reservedExtra : null, mode == "LCL" ? physicalWeight : null) };
            }
        }
        var overweightStart = rows.Count;
        var overweightThreshold = Number(cargo, "overweightThresholdKg");
        var fullEquipment = fullLoad ? OperationsCargoDetail.EquipmentFor(operation.Id,
            OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson))) : [];
        OperationsCargoCommercialEvidence.DraftEquipment[] units = [];
        if (fullLoad)
        {
            try { units = OperationsCargoCommercialEvidence.FullEquipmentUnits(detail?.Modality == mode ? detail : null, fullEquipment, operation.Id); }
            catch (ArgumentException) { units = OperationsCargoCommercialEvidence.FullEquipmentUnits(null, fullEquipment, operation.Id); }
        }
        var actualUnits = units.ToDictionary(unit => unit.Id);
        var quotedLines = Parse(Text(cargo, "cargoLinesJson"));
        var quotedUnits = fullLoad && quotedLines.ValueKind == JsonValueKind.Array
            ? quotedLines.EnumerateArray().Select(line => Get(line, "operationsCargo").ValueKind == JsonValueKind.Object
                ? Get(line, "operationsCargo") : Get(line, "OperationsCargo"))
                .Where(unit => (CatalogId(unit, "id") ?? CatalogId(unit, "Id")) is not null)
                .Select(unit => JsonSerializer.Deserialize<OperationsCargoCommercialEvidence.DraftEquipment>(
                    unit, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
                .OfType<OperationsCargoCommercialEvidence.DraftEquipment>()
                .Where(unit => unit.OperationsCaseId == operation.Id || unit.OperationsCaseId is null && actualUnits.ContainsKey(unit.Id))
                .DistinctBy(unit => unit.Id).ToDictionary(unit => unit.Id) : [];
        var weightDraft = OperationsCargoCommercialEvidence.GroupEquipmentWeights(units);
        foreach (var id in actualUnits.Keys.Concat(quotedUnits.Keys).Distinct().Order())
        {
            if (!fullLoad) break;
            var before = quotedUnits.GetValueOrDefault(id);
            var after = actualUnits.GetValueOrDefault(id);
            var identifier = after?.Number ?? before?.Number;
            if (string.IsNullOrWhiteSpace(identifier))
                identifier = fullEquipment.FirstOrDefault(unit => unit.Id == id) is { } equipment
                    ? $"Equipo {equipment.Position + 1}" : $"Equipo {id.ToString("N")[..8]}";
            string? Describe(OperationsCargoCommercialEvidence.DraftEquipment? unit) => unit is null ? null :
                string.Join(" · ", new[] { unit.Type, unit.Size, Quantity(unit.GrossKg, "kg") ?? "Peso sin registrar" }
                    .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct());
            var field = "equipment-unit:" + id.ToString("D");
            var oldValue = Describe(before);
            var newValue = Describe(after);
            var status = before is not null && after is not null && before.EquipmentTypeId == after.EquipmentTypeId &&
                before.GrossKg == after.GrossKg && (before.Size == after.Size || before.Size is null || after.Size is null) ? "MATCH" : "CHANGED";
            if (status == "MATCH" && before?.EquipmentTypeId is null && oldValue != newValue) status = "CHANGED";
            // A legacy plan may list slots without any recorded weight or quote-side identity.
            if (before is null && after?.GrossKg is null && quotedUnits.Count == 0) status = "UNCONFIRMED";
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
                before = before is null ? null : new { before.EquipmentTypeId, before.GrossKg, before.Size },
                after = after is null ? null : new { after.EquipmentTypeId, after.GrossKg, after.Size }
            }))));
            rows.Add(new(field, $"Peso individual · {identifier}", oldValue, newValue, status, fingerprint,
                EquipmentBefore: before is null ? null : before with { Goods = [] },
                EquipmentAfter: after is null ? null : after with { Goods = [] }));
        }
        void AddEquipmentOverweight()
        {
            var quotedEquipment = Get(quote, "equipment");
            var quotedGroups = quotedEquipment.ValueKind == JsonValueKind.Array
                ? quotedEquipment.EnumerateArray().ToArray() : [];
            string? AtLimit(decimal? weight) => overweightThreshold is > 0 && weight is > 0
                ? weight > overweightThreshold ? "Sí" : "No" : null;
            foreach (var group in fullEquipment.GroupBy(unit => (unit.CatalogId, Type: unit.CatalogId.HasValue ? null : unit.Type)))
            {
                var units = group.ToArray();
                var matching = quotedGroups.Where(item => group.Key.CatalogId.HasValue && CatalogId(item, "equipmentId") == group.Key.CatalogId ||
                    !group.Key.CatalogId.HasValue && (string.Equals(Text(item, "equipmentCode"), units[0].Type, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(Text(item, "equipmentName"), units[0].Type, StringComparison.OrdinalIgnoreCase))).ToArray();
                var quoteWeights = matching is [var quoteGroup] && Number(quoteGroup, "quantity") == units.Length
                    ? Get(quoteGroup, "unitWeightsKg") : default;
                var weights = quoteWeights.ValueKind == JsonValueKind.Array && quoteWeights.GetArrayLength() == units.Length
                    ? quoteWeights.EnumerateArray().ToArray() : [];
                var groupFlags = weights.Select(weight => weight.ValueKind == JsonValueKind.Number &&
                    weight.TryGetDecimal(out var kg) ? AtLimit(kg) : null).Distinct().ToArray();
                foreach (var unit in units)
                {
                    var evidence = actualUnits.GetValueOrDefault(unit.Id);
                    var afterWeight = evidence?.GrossKg;
                    quotedUnits.TryGetValue(unit.Id, out var quotedUnit);
                    var before = quotedUnit?.Overweight is bool declared ? declared ? "Sí" : "No" :
                        AtLimit(quotedUnit?.GrossKg) ?? (groupFlags is [var common] ? common : null) ??
                        (quoted.OverweightUnits == 0 || Flag(cargo, "overweight") == "No" ? "No" :
                            quoted.OverweightUnits == fullEquipment.Length ? "Sí" : null);
                    var after = unit.Overweight.HasValue ? unit.Overweight.Value ? "Sí" : "No" : AtLimit(afterWeight);
                    if (after is null) continue;
                    var identity = string.IsNullOrWhiteSpace(unit.Number) ? $"Equipo {unit.Position + 1}" : unit.Number;
                    var label = string.Join(" · ", new[] { "Sobrepeso", identity, unit.Type, Quantity(afterWeight, "kg") }
                        .Where(value => !string.IsNullOrWhiteSpace(value)));
                    Add("overweight:" + unit.Id.ToString("D"), label, before, after, confirmedAddition: after == "Sí");
                }
            }
        }
        if (detail is { Lines.Length: > 0 } && detail.Modality == mode)
        {
            // Partial line evidence is never filled by legacy aggregate or quote estimates.
            OperationsCargoCommercialEvidence.Profile? actual = null;
            OperationsCargoCommercialEvidence.DraftLine[]? draft = null;
            var cargoStart = rows.Count;
            try {
                var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
                var equipment = OperationsCargoDetail.EquipmentFor(operation.Id,opening);
                var ids = equipment.Select(x=>x.Id).ToHashSet();
                var threshold = Number(cargo, "overweightThresholdKg");
                var factor = Number(cargo, "kgPerCbm");
                actual = OperationsCargoCommercialEvidence.Actual(detail, ids, threshold, overrides, factor);
                var originalOverrides = overrides;
                DiscardInheritedLclOverrides(actual.VolumeCbm);
                if (overrides != originalOverrides)
                    actual = OperationsCargoCommercialEvidence.Actual(detail, ids, threshold, overrides, factor);
                draft = OperationsCargoCommercialEvidence.ConsolidatedDraft(detail,ids);
            }
            catch (ArgumentException) { /* incompatible legacy equipment: show unconfirmed, never fabricate */ }
            Add("packageCount", "Bultos", Quantity(quoted.Packages,"bultos"),Quantity(actual?.Packages,"bultos"));
            MarkInformational("packageCount", comparePackages);
            AddMeasurement("weightValue", "Peso bruto (kg)", quoted.GrossKg, actual?.GrossKg, "kg", overrides.PhysicalWeightKg);
            MarkInformational("weightValue", compareWeight);
            AddMeasurement("volumeValue", "Volumen (CBM)", quoted.VolumeCbm, actual?.VolumeCbm, "CBM", overrides.PhysicalVolumeCbm);
            MarkInformational("volumeValue", compareVolume);
            if (!fullLoad)
            {
                Add("cargoDimensions", "Dimensiones unitarias y cantidades",quoted.Dimensions,actual?.Dimensions);
                MarkInformational("cargoDimensions", quoted.Dimensions is not null && actual?.Dimensions is not null);
                Add("cargoStackability", "Estibabilidad por tamaño",quoted.Stackability,actual?.Stackability);
                MarkInformational("cargoStackability", quoted.Stackability is not null && actual?.Stackability is not null);
                AddChargeable(actual?.VolumeCbm, actual?.ChargeableVolumeCbm, actual?.ChargeableKg,
                    actual?.GrossKg, actual?.ReservedExtraCbm);
            }
            var individualStart = rows.Count;
            AddEquipmentOverweight();
            if (fullLoad && overweightThreshold is > 0 && rows.Count == individualStart)
                Add("cargoOverweightUnits", "Equipos sobre límite cotizado",Quantity(quoted.OverweightUnits,"equipos"),
                    Quantity(actual?.OverweightUnits,"equipos"));
            // Attach one canonical projection to the first changed cargo row.
            // Restrict size to fit the existing stream envelope; incomplete or
            // excessive drafts still show discrepancies, never auto-distribute.
            var firstCargoChange = rows.FindIndex(cargoStart,r=>r.Status=="CHANGED");
            if (firstCargoChange >= 0 && draft is { Length: > 0 and <= 500 })
                rows[firstCargoChange] = rows[firstCargoChange] with { CargoDraft=draft };

        }
        else if (detail is not { Lines.Length: > 0 })
        {
            AddEquipmentOverweight();
            // Backward compatible legacy evidence for cases without detailed lines.
            Add("packageCount", "Bultos", Quantity(Number(cargo, "packages"), "bultos"),
                Quantity(Get(current, "packageCount").ValueKind != JsonValueKind.Undefined ? Number(current, "packageCount") : Number(current, "packages"), "bultos"));
            MarkInformational("packageCount", comparePackages);
            // Never infer actual weight from a quote estimate.
            var legacyActualWeight = CurrentQuantity(current, "actualWeightValue", "actualWeightUnit", "actualWeightKg", "KG", "LB", 0.45359237m);
            var legacyWeight = legacyActualWeight
                ?? (Number(current, "quotedWeightKg").HasValue || operation.ApertureType == "AUTOMATIC"
                    ? null : CurrentQuantity(current, "weightValue", "weightUnit", "weightKg", "KG", "LB", 0.45359237m));
            var legacyVolume = CurrentQuantity(current, "volumeValue", "volumeUnit", "volumeCbm", "CBM", "CFT", 0.028316846592m);
            DiscardInheritedLclOverrides(overrides.PhysicalVolumeCbm ?? legacyVolume);
            var legacy = overrides.Apply(OperationsCargoDetail.Sum([], mode, OperationsCargoDetail.DefaultAirFactor)
                with { GrossKg = legacyWeight, VolumeCbm = legacyVolume }, mode, detail?.AirFactor ?? OperationsCargoDetail.DefaultAirFactor,
                Number(cargo,"kgPerCbm"));
            AddMeasurement("weightValue", "Peso (kg)", quoted.GrossKg, legacy.GrossKg, "kg", overrides.PhysicalWeightKg);
            MarkInformational("weightValue", compareWeight);
            AddMeasurement("volumeValue", "Volumen (CBM)", quoted.VolumeCbm, legacy.VolumeCbm, "CBM", overrides.PhysicalVolumeCbm);
            MarkInformational("volumeValue", compareVolume);
            AddChargeable(legacy.VolumeCbm, legacy.ChargeableVolumeCbm, legacy.ChargeableKg, legacy.GrossKg, 0m);
            if (mode is "LCL" or "LTL" or "AIR")
            {
                foreach (var (key, persisted, label) in new[] {
                    ("cargoLengthCm", "LengthCm", "Largo (cm)"),
                    ("cargoWidthCm", "WidthCm", "Ancho (cm)"),
                    ("cargoHeightCm", "HeightCm", "Alto (cm)") })
                {
                    var before = CargoDimension(cargo, char.ToLowerInvariant(persisted[0]) + persisted[1..], persisted);
                    var after = Number(current, key);
                    if (after is > 0 && before is > 0)
                        Add(key, label, Quantity(before, "cm"), Quantity(after, "cm"));
                }
            }
        }
        var deliveryBefore = SingleInlandAddress(quote, "deliveries", "delivery");
        var deliveryAfter = Text(current, "destinationAddress") ?? SingleInlandAddress(current, "deliveries", "delivery");
        if (deliveryAfter is not null)
            Add("destinationAddress", "Dirección de entrega", deliveryBefore, deliveryAfter,
                confirmedAddition: Get(current, "requiresDelivery").ValueKind == JsonValueKind.True);
        Add("equipment", "Equipos y cantidades", Equipment(Get(quote, "equipment"), "equipmentName", "equipmentCode"),
            Equipment(Get(current, "equipment"), "equipmentName", "equipmentType"));
        MarkInformational("equipment", fullLoad);
        var equipmentProjectionRow = rows.FindIndex(row => row.Status == "CHANGED" && row.Field == "equipment");
        if (equipmentProjectionRow < 0)
            equipmentProjectionRow = rows.FindIndex(row => row.Status == "CHANGED" && IsEquipmentOverweight(row.Field));
        if (equipmentProjectionRow < 0)
            equipmentProjectionRow = rows.FindIndex(row => row.Status == "CHANGED" && IsIndividualEquipment(row.Field));
        if (equipmentProjectionRow < 0)
            equipmentProjectionRow = rows.FindIndex(row => row.Status == "CHANGED" && row.Field is "weightValue" or "cargoOverweightUnits");
        if (equipmentProjectionRow >= 0 && weightDraft.Length > 0)
            rows[equipmentProjectionRow] = rows[equipmentProjectionRow] with { EquipmentWeightDraft = weightDraft };
        var currentConsolidationType = Text(current, "consolidationType");
        if (string.IsNullOrWhiteSpace(currentConsolidationType) &&
            (!string.IsNullOrWhiteSpace(Text(current, "consolidationId")) || Number(current, "consolidationNumber") > 0))
            currentConsolidationType = "OWN";
        // Preserve historical comparisons when the case lacks a reliable transport classification.
        // Known AIR and external LCL must not present a maritime carrier.
        if (OperationsOriginTransport.UsesMaritimeCarrier(currentTransport, currentShipment, currentConsolidationType) || string.IsNullOrEmpty(currentTransport))
            AddCatalog("carrierReference", "Naviera", providers, current, "carrierId",
                Text(providers, "carrierName"), Text(current, "carrierReference") ?? Text(current, "carrierName"));
        if (currentTransport == "AIR" && (!string.IsNullOrWhiteSpace(Text(providers, "airline")) || !string.IsNullOrWhiteSpace(Text(current, "airline"))))
            Add("airline", "Aerolínea", Text(providers, "airline"), Text(current, "airline"));
        AddCatalog("agentReference", "Agente / co-loader", providers, current, "agentId",
            Text(providers, "agentName"), Text(current, "agentReference") ?? Text(current, "agentName"));
        if (CatalogId(quote, "warehouseId").HasValue || CatalogId(current, "warehouseId").HasValue)
            AddCatalog("warehouseId", "Bodega / WHS", quote, current, "warehouseId",
                Text(quote, "warehouseName"), Text(current, "whsName"));
        // Legacy snapshots use null for unknown overweight; only compare explicit flags.
        if (!rows.Skip(overweightStart).Any(row => IsEquipmentOverweight(row.Field) || row.Field == "cargoOverweightUnits") &&
            (Flag(cargo, "overweight") is not null || Flag(current, "overweight") is not null))
            Add("overweight", "Sobrepeso", Flag(cargo, "overweight"), Flag(current, "overweight"));
        // A new pickup is confirmed only when explicitly required or when the confirmed
        // operational Incoterm becomes EXW. Absent legacy information is not a change.
        // Older accepted quotes can persist the address only in the inland service
        // location. Use the exact accepted reference, never the current quote.
        var quotedPickup = Label(Text(quote, "pickupAddress")) ?? SingleInlandAddress(quote, "pickups", "pickup");
        var operationalPickup = Label(Text(current, "pickupAddress")) ?? SingleInlandAddress(current, "pickups", "pickup");
        Add("pickupAddress", "Dirección de recolecta", quotedPickup, operationalPickup,
            confirmedAddition: quotedTerm is not null and not "EXW" &&
                (operationalTerm == "EXW" || Get(current, "requiresPickup").ValueKind == JsonValueKind.True));
        // An unchanged, explicitly persisted pickup address is valid EXW evidence,
        // not an invented address difference.
        var pickup = rows.FirstOrDefault(row => row.Field == "pickupAddress" && row.Status == "MATCH");
        var exwIndex = rows.FindIndex(row => row.Field == "incoterm" && row.Status == "CHANGED" && row.Current == "EXW");
        if (exwIndex >= 0 && pickup is not null && !string.IsNullOrWhiteSpace(pickup.Current))
            rows[exwIndex] = rows[exwIndex] with { ConfirmedPickupAddress = pickup.Current };
        // The independently persisted proposal is identified by catalog UUID,
        // not a mutable translated label or a fictitious zero-cost charge.
        if (serviceProposals is not null && TryReadQuotedServiceIds(snapshot.SnapshotJson, out var quotedServiceIds))
            foreach (var proposal in serviceProposals.Where(x => x.CaseId == operation.Id &&
                x.Source == QuoteProposalSource && x.PricingServiceId.HasValue)
                .GroupBy(x => x.PricingServiceId).Select(x => x.OrderByDescending(y => y.CreatedAtUtc).ThenByDescending(y => y.Id).First())
                .OrderBy(x => x.PricingServiceId))
            {
                var id = proposal.PricingServiceId!.Value;
                var included = quotedServiceIds.Contains(id);
                var remove = IsServiceRemoval(proposal);
                var matches = included != remove;
                rows.Add(new("service:" + id.ToString("D"), "Servicio · " + proposal.ServiceName,
                    included ? proposal.ServiceName : null, remove ? null : proposal.ServiceName, matches ? "MATCH" : "CHANGED",
                    Change: matches ? null : new(proposal.CreatedBy, null, null, null, proposal.CreatedAtUtc,
                        remove ? proposal.ServiceName : null)));
            }
        // Optional fields absent in both records are not a discrepancy.
        rows.RemoveAll(x => x.Quoted is null && x.Current is null && x.Status != "MATCH" &&
            x.Field is "pickupAddress" or "carrierReference" or "agentReference" or "equipment" or "cargoDescription");
        return BuildResult(snapshot, rows);
    }

    // A deliberate cost-only request must not include unrelated operational
    // discrepancies. Recompute the fingerprint from exactly the submitted rows.
    public static Result CostsOnly(Result comparison, OperationsAcceptedQuoteSnapshot? snapshot)
    {
        if (!comparison.HasSnapshot || snapshot is null) return new(false, "", []);
        var rows = comparison.Rows.Where(row => row.Field.StartsWith("cost:", StringComparison.Ordinal)).ToArray();
        var first = Array.FindIndex(rows, row => row.Status == "CHANGED");
        var confirmed = comparison.Rows.SelectMany(row => row.ConfirmedCostIds ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (first >= 0 && confirmed.Length > 0)
            rows[first] = rows[first] with { ConfirmedCostIds = confirmed };
        return BuildResult(snapshot, rows);
    }

    public static bool IsCostOnlyDifferences(string? differencesJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(differencesJson ?? "[]");
            var rows = doc.RootElement;
            return rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() > 0 &&
                rows.EnumerateArray().All(row => row.ValueKind == JsonValueKind.Object &&
                    row.TryGetProperty("Field", out var field) && field.ValueKind == JsonValueKind.String &&
                    field.GetString()!.StartsWith("cost:", StringComparison.Ordinal) &&
                    row.TryGetProperty("Status", out var status) && status.ValueKind == JsonValueKind.String &&
                    status.GetString() == "CHANGED");
        }
        catch (JsonException) { return false; }
    }

    public static Result BuildResult(OperationsAcceptedQuoteSnapshot snapshot, IReadOnlyList<Row> rows)
    {
        var changes = rows.Where(x => x.Status == "CHANGED").ToArray();
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { snapshot.QuoteId, snapshot.AcceptedOptionId,
                snapshot.CommercialRevision, changes = changes.Select(x => x with {
                    // Enrich immutable handoff data without invalidating existing v1
                    // review fingerprints. Catalog identity is already bound by
                    // ReferenceFingerprint; the extra charge's cost and payee by
                    // AdditionalCost. Reconciliation checks SourceCostId separately.
                    CargoVolumes = x.CargoVolumes is { } volume ? new(volume.PhysicalCbm, volume.ChargeableCbm) : null,
                    CatalogChange = null, SourceCostId = null, ConfirmedCostIds = null, Change = null, CostValue = null, MeasurementManual = null, MeasurementValue = null
                }).ToArray() }))));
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
                check.QuotedAmount != line.CostAmount.Value) continue;
            var sameCurrency = string.Equals(check.CurrencyCode, line.CurrencyCode, StringComparison.OrdinalIgnoreCase);
            if (sameCurrency && (check.Difference != check.ActualAmount - check.QuotedAmount ||
                (check.Status == "MATCH" && check.Difference != 0) ||
                (check.Status == "CHANGED" && check.Difference == 0))) continue;
            if (!sameCurrency && (check.Status != "CHANGED" || check.Difference != 0 ||
                check.CurrencyCode is not { Length: 3 } code || !code.All(c => c is >= 'A' and <= 'Z') ||
                string.IsNullOrWhiteSpace(check.Reason))) continue;
            var currency = Label(line.CurrencyName) ?? Label(line.CurrencyCode) ?? "Moneda no identificada";
            string Amount(string unit, decimal n) => unit + " " + n.ToString("0.####", CultureInfo.InvariantCulture);
            var actual = Amount(sameCurrency ? currency : check.CurrencyCode, check.ActualAmount);
            if (check.Status == "CHANGED")
                actual += sameCurrency
                    ? " (diferencia " + check.Difference.ToString("+0.####;-0.####;0", CultureInfo.InvariantCulture) + "; motivo: " + check.Reason + ")"
                    : " (cambio de moneda; motivo: " + check.Reason + ")";
            rows.Add(new("cost:" + line.Id, "Costo · " + (Label(line.Description) ?? "Rubro"), Amount(currency, check.QuotedAmount),
                actual, check.Status, Change: new(check.CheckedBy, null, null, null, check.CheckedAtUtc, null, check.StageId),
                CostValue: new(check.CurrencyCode, check.QuotedAmount, check.ActualAmount, sameCurrency ? null : line.CurrencyCode)));
        }
        if (!OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false).Any(OperationsCostRevisionReference.IsPickup) &&
            byId.TryGetValue(OperationsCostRevisionReference.UnquotedPickupLine, out var pickup) &&
            pickup.Status == "ADDITIONAL" && pickup.QuotedAmount == 0 && pickup.ActualAmount > 0 &&
            pickup.Difference == pickup.ActualAmount && !string.IsNullOrWhiteSpace(pickup.CurrencyCode))
        {
            var amount = pickup.ActualAmount.ToString("0.####", CultureInfo.InvariantCulture);
            rows.Add(new("cost:" + OperationsCostRevisionReference.UnquotedPickupLine, "Costo · Recolecta",
                null, pickup.CurrencyCode + " " + amount + " (diferencia +" + amount + "; motivo: " + pickup.Reason + ")", "CHANGED",
                Change: new(pickup.CheckedBy, null, null, null, pickup.CheckedAtUtc, null, pickup.StageId), CostValue: new(pickup.CurrencyCode, pickup.QuotedAmount, pickup.ActualAmount)));
        }
        var acceptedIds = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var extra in byId.Values.OrderBy(x => x.LineId, StringComparer.Ordinal))
        {
            if (extra.Status != "ADDITIONAL" || !Guid.TryParse(extra.LineId, out var extraId) || extraId == Guid.Empty ||
                acceptedIds.Contains(extra.LineId) || string.IsNullOrWhiteSpace(extra.ExtraDescription) ||
                string.IsNullOrWhiteSpace(extra.ExtraSupplierName) || extra.ExtraArea is not ("ORIGIN" or "TRANSIT" or "DESTINATION") ||
                string.IsNullOrWhiteSpace(extra.ExtraChargeBasis) || extra.ExtraQuantity is not > 0 ||
                extra.ExtraUnitCost is not > 0 || extra.QuotedAmount != 0 || extra.ActualAmount <= 0 ||
                extra.Difference != extra.ActualAmount || extra.ExtraQuantity * extra.ExtraUnitCost != extra.ActualAmount ||
                string.IsNullOrWhiteSpace(extra.CurrencyCode) || string.IsNullOrWhiteSpace(extra.Reason)) continue;
            var amount = extra.ActualAmount.ToString("0.####", CultureInfo.InvariantCulture);
            rows.Add(new("cost:" + extra.LineId, "Cargo adicional · " + extra.ExtraDescription, null,
                extra.CurrencyCode + " " + amount + " (diferencia +" + amount + "; motivo: " + extra.Reason + ")", "CHANGED",
                AdditionalCost: new(extra.ExtraDescription, extra.ExtraSupplierName, extra.ExtraArea, extra.CurrencyCode,
                    extra.ExtraCostDetailType ?? (extra.ExtraArea == "ORIGIN" ? "OriginCharge" : extra.ExtraArea == "TRANSIT" ? "Freight" : "DestinationCharge"), extra.ExtraChargeBasis,
                    extra.ExtraQuantity.Value, extra.ExtraUnitCost.Value),
                SourceCostId: extra.ExtraSourceCostId,
                Change: new(extra.CheckedBy, null, null, null, extra.CheckedAtUtc, null, extra.StageId), CostValue: new(extra.CurrencyCode, extra.QuotedAmount, extra.ActualAmount)));
        }
        var confirmedCostIds = rows.Where(x => x.Status == "MATCH" && x.Field.StartsWith("cost:", StringComparison.Ordinal))
            .Select(x => x.Field[5..]).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var firstChanged = rows.FindIndex(x => x.Status == "CHANGED");
        if (firstChanged >= 0 && confirmedCostIds.Length > 0)
            rows[firstChanged] = rows[firstChanged] with { ConfirmedCostIds = confirmedCostIds };
        return BuildResult(snapshot, rows);
    }

    public static bool IsEquipmentOverweight(string field) => field.StartsWith("overweight:", StringComparison.Ordinal);

    public static bool IsIndividualEquipment(string field) => IsEquipmentOverweight(field) ||
        field.StartsWith("equipment-unit:", StringComparison.Ordinal);

    public static bool RequiresFullRequotation(Result comparison, int changedCostThreshold = 6) =>
        comparison.Differences.Any(x => IsEquipmentOverweight(x.Field) || x.Field is "crmAccountId" or "crmDivisionId" or "shipmentType" or "transportType" or "incoterm" or "pol" or "poe" or "pod" or "pickupAddress" or "destinationAddress" or "equipment" or "warehouseId" or "cargoLengthCm" or "cargoWidthCm" or "cargoHeightCm" or "cargoDimensions" or "cargoStackability" or "cargoChargeableKg" or "cargoChargeableCbm" or "cargoOverweightUnits" or "volumeValue") ||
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
