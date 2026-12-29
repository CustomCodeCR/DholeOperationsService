using System.Text.Json;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Cases;

namespace Dhole.Operations.Persistence;

/// <summary>Read-only projections of the immutable accepted commercial snapshot.
/// No raw snapshot is returned: financial data remains restricted to the cost endpoint.</summary>
public static class OperationsCommercialSnapshotReader
{
    private static JsonElement Get(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
    private static string? Text(JsonElement e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    private static string? CategoryCode(JsonElement e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.Number } code ? code.GetRawText() : Text(e, name);
    private static decimal? Number(JsonElement e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetDecimal(out var n) ? n : null;
    private static decimal? Multiply(decimal? a, decimal? b)
    {
        try { return a * b; } catch (OverflowException) { return null; }
    }
    private static JsonElement Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return default;
        try { using var doc = JsonDocument.Parse(json); return doc.RootElement.Clone(); }
        catch (JsonException) { return default; }
    }
    public static string Transport(string? json) => Transport(Read(json));
    private static string Transport(JsonElement quote) =>
        OperationsOriginTransport.Normalize(OperationsOriginTransport.QuotedTransport(quote), Text(quote, "shipmentMode"));

    private static string? LineText(JsonElement e, string camel, string pascal) => Text(e, camel) ?? Text(e, pascal);
    private static decimal? LineNumber(JsonElement e, string camel, string pascal) => Number(e, camel) ?? Number(e, pascal);
    private static bool? LineBool(JsonElement e, string camel, string pascal)
    {
        var value = Get(e, camel);
        if (value.ValueKind == JsonValueKind.Undefined) value = Get(e, pascal);
        return value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => (bool?)null };
    }
    private static string[] Addresses(JsonElement values)
    {
        if (values.ValueKind == JsonValueKind.Object) values = JsonSerializer.SerializeToElement(new[] { values });
        if (values.ValueKind != JsonValueKind.Array) return [];
        return values.EnumerateArray().Select(x => LineText(x, "address", "Address"))
            .OfType<string>().Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
    }
    private static string[] InlandAddresses(JsonElement inland, string plural, string singular)
    {
        var points = Get(inland, plural);
        return Addresses(points.ValueKind == JsonValueKind.Array ? points : Get(inland, singular));
    }
    private static object[] CargoLines(JsonElement cargo)
    {
        var lines = Read(Text(cargo, "cargoLinesJson"));
        if (lines.ValueKind != JsonValueKind.Array) return [];
        return lines.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => (object)new {
            description = LineText(x, "description", "Description"),
            packages = LineNumber(x, "packages", "Packages"), pallets = LineNumber(x, "pallets", "Pallets"),
            weightKg = LineNumber(x, "weightKg", "WeightKg"), volumeCbm = LineNumber(x, "volumeCbm", "VolumeCbm"),
            lengthCm = LineNumber(x, "lengthCm", "LengthCm"), widthCm = LineNumber(x, "widthCm", "WidthCm"), heightCm = LineNumber(x, "heightCm", "HeightCm"),
            billableVolumeCbm = LineNumber(x, "billableVolumeCbm", "BillableVolumeCbm"),
            deadSpaceCbm = LineNumber(x, "deadSpaceCbm", "DeadSpaceCbm"),
            isStackable = LineBool(x, "isStackable", "IsStackable"), unitType = LineText(x, "unitType", "UnitType")
        }).ToArray();
    }
    public static string? ClientName(string? json) => Text(Read(json), "clientName");
    public static object? Summary(string? json)
    {
        var e = Read(json);
        if (e.ValueKind != JsonValueKind.Object) return null;
        var route = Get(e, "route");
        var providers = Get(e, "providers");
        var cargo = Get(e, "cargo");
        var inland = Read(Text(e, "inlandServiceLocationsJson"));
        var pickup = InlandAddresses(inland, "pickups", "pickup").Concat(Addresses(Read(Text(e, "pickupLocationsJson")))).Distinct().ToArray();
        var delivery = InlandAddresses(inland, "deliveries", "delivery");
        return new {
            incoterm = Text(e, "incoterm"), incotermName = Text(e, "incotermName"),
            provenance = Text(e, "operationType"),
            shipmentType = Transport(e) == "AIR" ? "AIR" : Text(e, "shipmentMode"),
            transportType = Transport(e),
            pol = Text(route, "polName"), poe = Text(route, "poeName"), pod = Text(route, "podName"),
            polId = Text(route, "polId"), poeId = Text(route, "poeId"), podId = Text(route, "podId"),
            carrierId = Text(providers, "carrierId"), agentId = Text(providers, "agentId"),
            carrierCode = Text(providers, "carrierCode"), agentCode = Text(providers, "agentCode"),
            polCode = Text(route, "polCode"), poeCode = Text(route, "poeCode"), podCode = Text(route, "podCode"),
            pickupAddress = pickup.Length > 0 ? string.Join(" · ", pickup) : Text(e, "pickupAddress"),
            destinationAddress = delivery.Length > 0 ? string.Join(" · ", delivery) : null,
            cargoLines = CargoLines(cargo), transitTime = Text(e, "transitTime"),
            consolidationNumber = Number(e, "consolidationNumber"), carrierComments = Text(e, "carrierComments"),
            overweight = Get(cargo, "overweight").ValueKind switch { JsonValueKind.True => (bool?)true, JsonValueKind.False => false, _ => null },
            quoteReferences = Text(e, "otherReferences"),
            executiveName = Text(e, "commercialExecutiveName"), clientName = Text(e, "clientName"),
            carrierReference = Text(providers, "carrierName"), agentReference = Text(providers, "agentName"),
            lclGroupAgentReference = Text(providers, "lclGroupAgentName"),
            merchantReference = Text(providers, "merchantName"),
            warehouseId = Text(e, "warehouseId"), carrierRoute = Text(e, "carrierRoute"),
            cargoDescription = OperationsQuoteComparison.CargoDescription(cargo),
            weightValue = Number(cargo, "weightKg"), volumeValue = Number(cargo, "volumeCbm"),
            packageCount = Number(cargo, "packages"), palletCount = Number(cargo, "pallets"),
            chargeableQuantity = Number(cargo, "chargeableQuantity"), validFrom = Text(e, "validFrom"), validTo = Text(e, "validTo"),
            freeDays = Number(e, "freeDays"),
            weightUnit = "KG", volumeUnit = "CBM",
            supportDocuments = DocumentReferences(e),
            services = Get(e, "services").ValueKind == JsonValueKind.Array ? Get(e, "services").EnumerateArray()
                .Select(x => Text(x, "serviceName")).Where(x => !string.IsNullOrWhiteSpace(x)).ToArray() : [],
            equipment = Get(e, "equipment").ValueKind == JsonValueKind.Array ? Get(e, "equipment").EnumerateArray()
                .Select(x => new { equipmentId = Text(x, "equipmentId"), equipmentType = Text(x, "equipmentCode"), equipmentName = Text(x, "equipmentName"), quantity = Number(x, "quantity") }).ToArray() : []
        };
    }
    private static IReadOnlyList<object> DocumentReferences(JsonElement e)
    {
        var ids = Get(e, "documentStorageIds");
        if (ids.ValueKind != JsonValueKind.Array) return [];
        return ids.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => Guid.TryParse(x.GetString(), out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty).Distinct()
            .Select(id => (object)new { id, categoryLabel = "Adjunto de Pricing", fileName = "Adjunto de Pricing", storageId = id })
            .ToArray();
    }
    public static object? Conditions(string? json)
    {
        var e = Read(json);
        if (e.ValueKind != JsonValueKind.Object) return null;
        return new { includes = Text(e, "includes"), excludes = Text(e, "excludes"), subjectTo = Text(e, "subjectTo") };
    }
    public static IReadOnlyList<SnapshotCost> Costs(string? json, bool canSeeSale)
    {
        var e = Read(json);
        var lines = Get(e, "costLines");
        if (lines.ValueKind != JsonValueKind.Array) return [];
        return lines.EnumerateArray().Select((line, index) => {
            var quantity = Number(line, "commercialQuantity") ?? Number(line, "quantity");
            var cost = Number(line, "commercialUnitCost") ?? Number(line, "unitCost");
            var sale = canSeeSale ? Number(line, "commercialUnitSale") ?? Number(line, "unitSale") : null;
            return new SnapshotCost(Text(line, "rateDetailId") ?? index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Text(line, "description"), Text(line, "costType"), Text(line, "supplierName"),
                Text(line, "currencyCode"), Text(line, "currencyName"), quantity, cost,
                Number(line, "commercialCostSubtotal") ?? Multiply(quantity, cost),
                canSeeSale ? Number(line, "commercialSaleSubtotal") ?? Multiply(quantity, sale) : null,
                CategoryCode(line, "costDetailType"), Text(line, "chargeBasis"),
                Text(line, "sourceCostId"), Text(line, "supplierId"),
                canSeeSale ? Number(line, "commercialTaxAmount") : null,
                canSeeSale ? Number(line, "commercialSaleTotal") : null,
                Guid.TryParse(Text(line, "serviceId"), out var service) ? service : null,
                Text(line, "serviceName"), Text(line, "portRole"),
                Guid.TryParse(Text(line, "locationId"), out var location) ? location : null,
                Guid.TryParse(Text(line, "fromLocationId"), out var from) ? from : null,
                Guid.TryParse(Text(line, "toLocationId"), out var to) ? to : null, Text(line, "notes"), CategoryCode(line, "commercialCategory"));
        }).ToArray();
    }
    // The HBL displays the commercial sale subtotal of international freight,
    // not operational cost or the total quote. Do not combine currencies.
    public static (string Currency, decimal Amount)? InternationalFreight(string? json)
    {
        var rows = Costs(json, true).Where(row => row.CostDetailType == "Freight").ToArray();
        if (rows.Length == 0 || rows.Select(row => row.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length)
            return null;
        var iso = FreightCurrency(rows[0].CurrencyCode, rows[0].CurrencyName);
        if (iso is null || rows.Any(row => FreightCurrency(row.CurrencyCode, row.CurrencyName) != iso ||
                row.SaleAmount is not decimal amount || amount < 0 || amount > 1000000000m)) return null;
        var total = decimal.Round(rows.Sum(row => row.SaleAmount!.Value), 2, MidpointRounding.AwayFromZero);
        return total <= 1000000000m ? (iso, total) : null;
    }

    private static string? FreightCurrency(string? code, string? name)
    {
        var c = code?.Trim().ToUpperInvariant();
        var n = name?.Trim().ToUpperInvariant();
        static bool Iso(string? value) => value is { Length: 3 } && value.All(ch => ch is >= 'A' and <= 'Z') && value != "CUR";
        // Config administrative ID versus persisted business ISO value.
        if (Iso(c)) return Iso(n) && c != n ? null : c;
        return Iso(n) && (string.IsNullOrEmpty(c) || c.StartsWith("CUR-") || c.StartsWith("CUR_")) ? n : null;
    }

    /// <summary>Provisional, fail-closed Origin projection. Ownership is supplied
    /// by trusted server configuration for this case snapshot, never by a request.
    /// Only stable unique Pricing row IDs and verified Origin categories qualify.
    /// No sale, tax, margin, utility or commercial total exists in this DTO.</summary>
    public static IReadOnlyList<OperationalCost> OriginCosts(string? json, IReadOnlySet<Guid> authorizedLineIds)
    {
        if (authorizedLineIds.Count == 0) return [];
        var rows = Costs(json, false)
            .Select(row => (Row: row, Id: Guid.TryParse(row.Id, out var id) ? id : Guid.Empty))
            .Where(x => x.Id != Guid.Empty)
            .GroupBy(x => x.Id)
            .Where(g => g.Count() == 1 && authorizedLineIds.Contains(g.Key))
            .Select(g => g.Single());
        return rows.Where(x => x.Row.CostDetailType is "OriginCharge" or "Freight" or "AgentCharge" or "InlandTransport" &&
                x.Row.CostAmount is >= 0m && x.Row.Quantity is > 0m &&
                !string.IsNullOrWhiteSpace(x.Row.CurrencyCode) && !string.IsNullOrWhiteSpace(x.Row.ChargeBasis))
            .Select(x => new OperationalCost(x.Id, x.Row.Description, x.Row.SupplierName,
                x.Row.CurrencyCode!, x.Row.ChargeBasis!, x.Row.Quantity!.Value,
                x.Row.CostAmount!.Value, x.Row.CostDetailType!, "PENDING"))
            .ToArray();
    }

    // Historical acceptance can enumerate multiple IDTRAs before all have been
    // materialized locally. Invalid JSON / invalid cardinality also fail closed.
    public static bool HasUnambiguousHistoricalIdtra(string? json, string idtra)
    {
        var root = Read(json);
        if (root.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(idtra)) return false;
        bool Matches(JsonElement value) => value.ValueKind == JsonValueKind.String &&
            (string.Equals(value.GetString(), idtra, StringComparison.Ordinal) ||
                OperationsCaseStore.TryHistoricalNumber(idtra, out var localNumber) &&
                OperationsCaseStore.TryHistoricalNumber(value.GetString()!, out var historicalNumber) &&
                localNumber == historicalNumber);

        var multiple = Get(root, "historicalIdtras");
        if (multiple.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            if (multiple.ValueKind != JsonValueKind.Array) return false;
            var ids = multiple.EnumerateArray().ToArray();
            if (ids.Length != 1 || !Matches(ids[0])) return false;
        }
        var single = Get(root, "historicalIdtra");
        return single.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null || Matches(single);
    }

    public sealed record OperationalCost(Guid Id, string? Description, string? SupplierName,
        string CurrencyCode, string ChargeBasis, decimal Quantity, decimal QuotedAmount,
        string CostDetailType, string Status);

    public sealed record SnapshotCost(string Id, string? Description, string? CostCode, string? SupplierName,
        string? CurrencyCode, string? CurrencyName, decimal? Quantity, decimal? UnitCost,
        decimal? CostAmount, decimal? SaleAmount, string? CostDetailType, string? ChargeBasis,
        string? SourceCostId, string? SupplierId, decimal? TaxAmount, decimal? SaleTotal,
        Guid? ServiceId = null, string? ServiceName = null, string? PortRole = null,
        Guid? LocationId = null, Guid? FromLocationId = null, Guid? ToLocationId = null,
        [property: System.Text.Json.Serialization.JsonIgnore] string? Notes = null, string? CommercialCategory = null)
    {
        public decimal? Utility => SaleAmount - CostAmount;
        public decimal? Margin => SaleAmount > 0 ? Utility / SaleAmount * 100 : null;
    }
}
