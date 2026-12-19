using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

/// <summary>One additive field matrix for Origin. Applicability is not a
/// workflow requirement. Profiles do not grant permissions or confirm data.</summary>
public static class OperationsOriginProfile
{
    public sealed record Field(string Code, string Group, string Kind, bool ExternalCandidate = false);
    public sealed record Profile(string Code, bool IsUnitedStates, bool IsProvisional, IReadOnlyList<Field> Fields);
    private static Field F(string code, string group, string kind, bool external = false) => new(code, group, kind, external);
    private static readonly Field[] CommonCargo = [
        F("packageCount", "CARGO", "INTEGER"), F("volume", "CARGO", "MEASUREMENT"),
        F("weight", "CARGO", "MEASUREMENT"), F("cargoDescription", "CARGO", "TEXT")
    ];
    private static readonly Field[] Parties = [
        F("shippers", "PARTIES", "PARTY_MULTI"), F("consignee", "PARTIES", "PARTY"),
        F("notify", "PARTIES", "PARTY")
    ];
    private static readonly Field[] Dates = [
        F("cargoReadyDate", "SHIPMENT", "DATE"), F("etd", "COORDINATION", "TEMPORAL", true),
        F("eta", "COORDINATION", "TEMPORAL", true), F("estimatedTransitDays", "COORDINATION", "CALCULATED"),
        F("actualDeparture", "COORDINATION", "TEMPORAL", true)
    ];
    private static readonly Field[] Maritime = [
        F("shippingOrder", "DOCUMENTS", "DATE_DOCUMENT"), F("hbl", "DOCUMENTS", "REFERENCE_DOCUMENT"),
        F("booking", "DOCUMENTS", "REFERENCE_DOCUMENT", true), F("mbl", "DOCUMENTS", "REFERENCE_DOCUMENT", true),
        F("bookingConfirmedDate", "COORDINATION", "TEMPORAL", true),
        F("departureVessel", "COORDINATION", "VESSEL", true), F("departureVoyage", "COORDINATION", "REFERENCE", true),
        F("imo", "CARGO", "BOOLEAN")
    ];
    private static readonly Field[] Fcl = [
        F("bookingRequestedDate", "COORDINATION", "DATE"),
        F("cutoffSiAt", "CUTOFFS", "TEMPORAL"),
        F("siSentAt", "CUTOFFS", "TEMPORAL"),
        F("cutoffVgmAt", "CUTOFFS", "TEMPORAL"),
        F("vgmSentAt", "CUTOFFS", "TEMPORAL"),
        F("cutoffCyAt", "CUTOFFS", "TEMPORAL"),
        F("terminalDeliveredAt", "CUTOFFS", "TEMPORAL"),
        F("estimatedLoadingDate", "EQUIPMENT", "TEMPORAL"),
        F("equipmentLoadedDate", "EQUIPMENT", "PER_EQUIPMENT_TEMPORAL", true),
        F("containerNumber", "EQUIPMENT", "EQUIPMENT_REFERENCE", true),
        F("sealNumber", "EQUIPMENT", "PER_EQUIPMENT_REFERENCE"),
        F("overweight", "CARGO", "BOOLEAN"), F("clientPoReference", "SHIPMENT", "REFERENCE"),
        F("invoiceReference", "DOCUMENTS", "REFERENCE_DOCUMENT")
    ];
    private static readonly Field[] Lcl = [
        F("stackable", "CARGO", "BOOLEAN"), F("warehouseEntryNumber", "WAREHOUSE", "REFERENCE"),
        F("warehouseEntryDate", "WAREHOUSE", "TEMPORAL"),
        F("estimatedWarehouseEntryDate", "WAREHOUSE", "TEMPORAL"),
        F("cargoValue", "CARGO", "MONEY"), F("consolidationType", "WAREHOUSE", "CATALOG"),
        F("consolidationId", "WAREHOUSE", "CONSOLIDATION"), F("whs", "WAREHOUSE", "CATALOG"),
        F("warehouseReceiptReference", "WAREHOUSE", "REFERENCE"),
        F("warehouseReceivedPackageCount", "WAREHOUSE", "INTEGER"),
        F("warehouseReceptionNotes", "WAREHOUSE", "TEXT"),
        F("consolidationCutoffDate", "CUTOFFS", "DATE"),
        F("cargoCutoffAt", "CUTOFFS", "TEMPORAL"), F("cutoffSiAt", "CUTOFFS", "TEMPORAL"),
        F("actualConsolidationDate", "CONSOLIDATION", "DATE"),
        F("spaceConfirmed", "CONSOLIDATION", "BOOLEAN"),
        F("cargoLengthCm", "CARGO", "MEASUREMENT"), F("cargoWidthCm", "CARGO", "MEASUREMENT"),
        F("cargoHeightCm", "CARGO", "MEASUREMENT"), F("imoClass", "CARGO", "TEXT"), F("unNumber", "CARGO", "REFERENCE")
    ];
    // ROAD FTL shares case data and equipment allocation with Aperturas.
    // Route, ETD/ETA, confirmed departure and documents use the existing operational services.
    private static readonly Field[] Ftl = [
        F("cargoCutoffAt", "CUTOFFS", "TEMPORAL"), F("cutoffSiAt", "CUTOFFS", "TEMPORAL"),
        F("roadCarrier", "COORDINATION", "CATALOG"), F("roadRouteConfirmed", "SHIPMENT", "BOOLEAN"),
        F("driver", "COORDINATION", "TEXT"),
        F("passport", "COORDINATION", "TEXT"),
        F("driverLicense", "COORDINATION", "TEXT"),
        F("driverNationality", "COORDINATION", "TEXT"),
        F("tractorPlate", "COORDINATION", "TEXT"),
        F("trailerPlate", "COORDINATION", "TEXT"),
        F("exitCustoms", "COORDINATION", "TEXT"),
        F("entryCustoms", "COORDINATION", "TEXT"),
        F("carrierCode", "COORDINATION", "TEXT"),
        F("roadBorderNotes", "COORDINATION", "TEXT"), F("roadBorderDate", "COORDINATION", "DATE"),
        F("roadDocumentsSentDate", "DOCUMENTS", "DATE"), F("roadExportConfirmedDate", "DOCUMENTS", "DATE"),
        F("roadReservationReference", "COORDINATION", "REFERENCE"),
        F("roadReservationConfirmedDate", "COORDINATION", "DATE"),
        F("roadCapacityConfirmed", "COORDINATION", "BOOLEAN"),
        F("plannedPickupDate", "COORDINATION", "DATE"),
        F("actualPickupDate", "COORDINATION", "DATE"),
        F("estimatedLoadingDate", "EQUIPMENT", "DATE"),
        F("actualLoadingDate", "EQUIPMENT", "DATE"),
        F("tracking", "COORDINATION", "REFERENCE"),
        F("roadWaybillNumber", "DOCUMENTS", "REFERENCE_DOCUMENT"), F("cartaPorteReference", "DOCUMENTS", "REFERENCE_DOCUMENT"),
        F("clientPoReference", "DOCUMENTS", "REFERENCE"), F("invoiceReference", "DOCUMENTS", "REFERENCE_DOCUMENT"),
        F("containerNumber", "EQUIPMENT", "EQUIPMENT_REFERENCE"),
        F("sealNumber", "EQUIPMENT", "PER_EQUIPMENT_REFERENCE"),
        F("equipmentLoadedDate", "EQUIPMENT", "PER_EQUIPMENT_TEMPORAL"),
        F("imo", "CARGO", "BOOLEAN"), F("overweight", "CARGO", "BOOLEAN")
    ];
    private static readonly Field[] Ltl = [
        .. Ftl.Where(f => f.Code is "cargoCutoffAt" or "cutoffSiAt" or "driver" or "passport" or "driverLicense" or "driverNationality" or "tractorPlate" or "trailerPlate" or "exitCustoms" or "entryCustoms" or "carrierCode" or "actualLoadingDate" or "roadCarrier" or "roadRouteConfirmed" or "roadBorderNotes" or "roadBorderDate" or "roadDocumentsSentDate" or "roadExportConfirmedDate" or
            "roadReservationReference" or "roadReservationConfirmedDate" or "roadCapacityConfirmed" or
            "plannedPickupDate" or "actualPickupDate" or "tracking" or "roadWaybillNumber" or "cartaPorteReference" or
            "clientPoReference" or "invoiceReference" or "imo"),
        .. Lcl.Where(f => f.Code is "stackable" or "warehouseEntryNumber" or "warehouseEntryDate" or "estimatedWarehouseEntryDate" or
            "consolidationType" or "consolidationId" or "whs" or "warehouseReceiptReference" or "warehouseReceivedPackageCount" or
            "warehouseReceptionNotes" or "consolidationCutoffDate" or "actualConsolidationDate" or
            "cargoLengthCm" or "cargoWidthCm" or "cargoHeightCm" or "imoClass" or "unNumber"),
        F("roadItinerary", "COORDINATION", "TEXT"), F("actualArrival", "COORDINATION", "TEMPORAL"),
        F("chargeableQuantity", "CARGO", "CALCULATED")
    ];
    private static readonly Field[] Air = [
        F("hawb", "DOCUMENTS", "REFERENCE_DOCUMENT"), F("mawb", "DOCUMENTS", "REFERENCE_DOCUMENT"),
        F("airline", "COORDINATION", "CATALOG"), F("flight", "COORDINATION", "REFERENCE"),
        F("booking", "DOCUMENTS", "REFERENCE_DOCUMENT"), F("bookingConfirmedDate", "COORDINATION", "DATE"), F("spaceConfirmed", "COORDINATION", "BOOLEAN"),
        F("departureAirport", "COORDINATION", "CATALOG"), F("arrivalAirport", "COORDINATION", "CATALOG"),
        F("airConnectionAirport", "COORDINATION", "CATALOG"), F("airlineId", "COORDINATION", "CATALOG"), F("tracking", "COORDINATION", "REFERENCE"),
        F("whs", "WAREHOUSE", "CATALOG"), F("warehouseEntryDate", "WAREHOUSE", "DATE"),
        F("plannedPickupDate", "WAREHOUSE", "DATE"), F("actualPickupDate", "WAREHOUSE", "DATE"),
        F("airCargoReceivedDate", "WAREHOUSE", "DATE"), F("airPickupProvider", "WAREHOUSE", "TEXT"),
        F("cutoffSiAt", "CUTOFFS", "TEMPORAL"), F("airCargoCutoffAt", "CUTOFFS", "TEMPORAL"), F("terminalDeliveredAt", "CUTOFFS", "TEMPORAL"),
        F("airTerminalAccepted", "CUTOFFS", "BOOLEAN"), F("actualArrival", "COORDINATION", "TEMPORAL", true),
        F("cargoLengthCm", "CARGO", "MEASUREMENT"), F("cargoWidthCm", "CARGO", "MEASUREMENT"), F("cargoHeightCm", "CARGO", "MEASUREMENT"),
        F("airVolumetricDivisor", "CARGO", "MEASUREMENT"), F("airChargeableWeightKg", "CARGO", "MEASUREMENT"),
        F("airWeightBasis", "CARGO", "TEXT"), F("airRestrictions", "CARGO", "TEXT"), F("airDgAccepted", "CARGO", "BOOLEAN"),
        F("volumetricWeight", "CARGO", "MEASUREMENT"), F("chargeableWeight", "CARGO", "MEASUREMENT"),
        F("cargoValue", "CARGO", "MONEY"), F("dangerousGoods", "CARGO", "BOOLEAN"), F("stackable", "CARGO", "BOOLEAN")
    ];

    // USA is additive coverage, never a separate shipment modality.
    private static readonly Field[] UnitedStates = [
        F("tracking", "COORDINATION", "REFERENCE"),
        F("proNumber", "DOCUMENTS", "REFERENCE"),
        F("roadWaybillNumber", "DOCUMENTS", "REFERENCE_DOCUMENT"),
        F("pickupReference", "COORDINATION", "REFERENCE"),
        F("plannedPickupDate", "COORDINATION", "DATE"),
        F("actualPickupDate", "COORDINATION", "DATE"),
        F("estimatedLocalDeliveryDate", "COORDINATION", "DATE"),
        F("actualLocalDeliveryDate", "COORDINATION", "DATE"),
        F("localDeliveryReceiptReference", "DOCUMENTS", "REFERENCE"),
        F("pickupTrackingUpdatedDate", "COORDINATION", "DATE")
    ];
    private static Profile WithUnitedStates(string mode, bool usTeam, IReadOnlyList<Field> fields)
    {
        if (!usTeam) return new(mode, false, false, fields);
        var all = fields.Concat(UnitedStates);
        if (mode is "FCL" or "LCL")
            all = all.Append(F("localPickupCarrier", "COORDINATION", "TEXT"));
        if (mode == "AIR")
            all = all.Concat(Lcl.Where(f => f.Code is "warehouseReceiptReference" or "warehouseReceivedPackageCount" or
                "warehouseReceptionNotes" or "estimatedWarehouseEntryDate" or "warehouseEntryNumber"));
        return new(mode, true, false, all.DistinctBy(f => f.Code).ToArray());
    }

    // The persisted modality code is the existing Operations taxonomy. Explicit
    // incompatible transport codes and multimodal cases never imply a maritime profile.
    public static Profile Resolve(string? modality, string? transport, bool usTeam, bool caldera,
        bool airPreviewEnabled = false)
    {
        var mode = modality?.Trim().ToUpperInvariant();
        var transportCode = transport?.Trim().ToUpperInvariant();
        var maritime = string.IsNullOrEmpty(transportCode) || transportCode is "MARITIME" or "SEA" or "OCEAN";
        var air = string.IsNullOrEmpty(transportCode) || transportCode is "AIR";
        if (mode is "FCL" or "LCL" && maritime)
        {
            List<Field> fields = [.. Dates, .. Maritime, .. CommonCargo, .. Parties];
            fields.AddRange(mode == "FCL" ? Fcl : Lcl);
            if (mode == "LCL" || caldera) fields.Add(F("gcf", "SHIPMENT", "UNDEFINED"));
            if (usTeam)
            {
                // Maritime carrier remains separate from local pickup carrier.
                fields.Add(F("carrier", "COORDINATION", "PROVIDER"));
            }
            return WithUnitedStates(mode, usTeam, fields);
        }
        if (mode == "FTL" && (string.IsNullOrEmpty(transportCode) || transportCode is "ROAD" or "LAND" or "TERRESTRE"))
            return WithUnitedStates("FTL", usTeam, [.. Dates, .. CommonCargo, .. Parties, .. Ftl]);
        if (mode == "LTL" && (string.IsNullOrEmpty(transportCode) || transportCode is "ROAD" or "LAND" or "TERRESTRE"))
            return WithUnitedStates("LTL", usTeam, [.. Dates, .. CommonCargo, .. Parties, .. Ltl]);
        if (mode is "AIR" or "AIRCONSOL" && air)
            return WithUnitedStates("AIR", usTeam, [.. Dates, .. CommonCargo, .. Parties, .. Air]);
        return new("UNRESOLVED", usTeam, true, []);
    }

    public static bool IsCaldera(JsonObject opening, IReadOnlySet<string> catalogIds) =>
        new[] { "polCatalogId", "poeCatalogId", "podCatalogId" }.Any(key =>
            opening[key] is JsonValue value && value.TryGetValue<string>(out var id) &&
            !string.IsNullOrWhiteSpace(id) && catalogIds.Contains(id.Trim()));
}
