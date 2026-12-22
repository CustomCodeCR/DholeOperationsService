using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

public sealed record OperationsDocumentType(string Code, string Label, string Category,
    bool Versioned, bool GeneratedBySystem, string Classification, bool Legacy = false);

/// <summary>Canonical document catalog from Catalogo_documentos_Dhole(1).xlsx, Catálogo.
/// Existing non-catalog variants remain explicit legacy entries; historical IDs never change.
/// Classification for maritime/air transport documents comes from operational rules.
/// </summary>
public static class OperationsDocumentCatalog
{
    public static readonly OperationsDocumentType[] Entries =
    [
        new("COMMERCIAL_INVOICE", "Factura comercial", "Comerciales", true, false, "GENERAL", false),
        new("PACKING_LIST", "Lista de empaque", "Comerciales", false, false, "GENERAL", false),
        new("PURCHASE_ORDER", "Orden de compra", "Comerciales", false, false, "GENERAL", false),
        new("CERTIFICATE_OF_ORIGIN", "Certificado de origen(Original)", "Comerciales", true, false, "GENERAL", false),
        new("INSURANCE_CERTIFICATE", "Certificado de seguro", "Comerciales", true, false, "GENERAL", false),
        new("SPECIAL_CERTIFICATE", "Certificado especial", "Comerciales", true, false, "GENERAL", false),
        new("HBL", "HBL (Agente)", "Transporte marítimo", true, false, "CHILD", false),
        new("MBL", "MBL (Agente)", "Transporte marítimo", true, false, "MASTER", false),
        new("RECEIVED_DRAFT_HBL", "Draft HBL (Cliente)", "Transporte marítimo", true, true, "CHILD", false),
        new("RECEIVED_DRAFT_MBL", "Draft MBL (Interno)", "Transporte marítimo", true, true, "MASTER", false),
        new("BOOKING", "Booking (Interno)", "Transporte marítimo", true, false, "GENERAL", false),
        new("BOOKING_REQUEST", "Solicitud de booking (Agente)", "Transporte marítimo", true, false, "GENERAL", false),
        new("SHIPPING_ORDER", "Shipping Order (Shipper)", "Transporte marítimo", true, false, "GENERAL", false),
        new("SHIPPING_INSTRUCTIONS", "Instrucciones de embarque", "Transporte marítimo", true, false, "GENERAL", false),
        new("VGM", "VGM", "Transporte marítimo", true, false, "GENERAL", false),
        new("SEA_WAYBILL", "Sea Waybill/Original BL(Naviera)", "Transporte marítimo", true, false, "MASTER", false),
        new("TELEX_RELEASE", "Telex Release/HBL (Agente)", "Transporte marítimo", true, false, "CHILD", false),
        new("ORIGINAL_BL", "Original HBL (Cliente)", "Transporte marítimo", true, true, "CHILD", false),
        new("HAWB", "HAWB (Agente)", "Transporte aéreo", true, false, "CHILD", false),
        new("MAWB", "MAWB (Agente)", "Transporte aéreo", true, false, "MASTER", false),
        new("RECEIVED_DRAFT_HAWB", "Draft HAWB (Cliente)", "Transporte aéreo", true, true, "CHILD", false),
        new("AIR_BOOKING_CONFIRMATION", "Confirmacion de reserva aerea", "Transporte aéreo", true, false, "GENERAL", false),
        new("AIR_SHIPPING_INSTRUCTIONS", "Instrucciones de embarque aereo", "Transporte aéreo", true, false, "GENERAL", false),
        new("ROAD_BOL", "BOL terrestre (Proveedor)", "Transporte terrestre", true, false, "GENERAL", false),
        new("ROAD_WAYBILL", "Label Terrestre", "Transporte terrestre", true, false, "GENERAL", false),
        new("CARTA_PORTE", "Carta porte", "Transporte terrestre", true, true, "GENERAL", false),
        new("LOADING_ORDER", "Orden de carga", "Transporte terrestre", true, false, "GENERAL", false),
        new("TRANSPORT_INSTRUCTIONS", "Intrucciones de transporte", "Transporte terrestre", true, false, "GENERAL", false),
        new("BORDER_CROSSING_DOCUMENT", "Documento de cruce fronterizo", "Transporte terrestre", true, false, "GENERAL", false),
        new("BORDER_TRANSIT_DOCUMENT", "Documento de transito fronterizo", "Transporte terrestre", true, false, "GENERAL", false),
        new("CUSTOMS_TRANSIT_DOCUMENT", "Documento de transito aduanero", "Transporte terrestre", true, false, "GENERAL", false),
        new("MSDS", "Ficha de seguridad MSDS", "Mercancías peligrosas", true, false, "GENERAL", false),
        new("DG_ACCEPTANCE", "Aceptacion de mercancia peligrosa", "Mercancías peligrosas", true, false, "GENERAL", false),
        new("CARGO_MANIFEST", "Manifiesto de carga", "Operativa general", true, true, "GENERAL", false),
        new("CONSOLIDATION_DOCUMENT", "Loading", "Operativa general", true, false, "GENERAL", false),
        new("WAREHOUSE_RECEIPT", "Warehouse receipt (Agente)", "Operativa general", true, false, "GENERAL", false),
        new("PRE_ALERT", "Prealerta", "Operativa general", true, false, "GENERAL", false),
        new("ARRIVAL_NOTICE", "Aviso de llegada (Agente / Naviera)", "Operativa general", true, false, "GENERAL", false),
        new("DELIVERY_ORDER", "Orden de entrega (Proveedor)", "Operativa general", true, false, "GENERAL", false),
        new("PROOF_OF_DELIVERY", "POD (Proveedor)", "Operativa general", true, false, "GENERAL", false),
        new("TRACEABILITY_LETTER", "Carta de trazabilidad (Naviera)", "Operativa general", true, false, "GENERAL", false),
        new("DELAY_LETTER", "Carta de retraso (Proveedor)", "Operativa general", true, false, "GENERAL", false),
        new("EQUIPMENT_RETURN_PROOF", "Comprobante de devolucion de equipo", "Operativa general", true, false, "GENERAL", false),
        new("FREE_DAYS_CONDITION", "Condicion autorizada de dias libres", "Operativa general", true, false, "GENERAL", false),
        new("CUSTOMS_DECLARATION", "Declaracion aduanera", "Aduanera y regional", false, false, "GENERAL", false),
        new("CUSTOMS_RELEASE", "Liberacion aduanal", "Aduanera y regional", false, false, "GENERAL", false),
        new("DOCUMENTARY_RELEASE", "Liberacion documental", "Aduanera y regional", false, false, "GENERAL", false),
        new("DUCA_T", "DUCA-T", "Aduanera y regional", true, false, "GENERAL", false),
        new("DUCA_F", "DUCA-F", "Aduanera y regional", true, false, "GENERAL", false),
        new("REEXPORT_CERTIFICATE", "Certificado de reexportacion (Original)", "Aduanera y regional", true, false, "GENERAL", false),
        new("CR_DUA_ANTICIPATED", "DUA Anticipado", "Costa Rica", true, false, "GENERAL", false),
        new("CR_DUA_REDESTINATION", "DUA redestino", "Costa Rica", true, false, "GENERAL", false),
        new("PA_INTERNAL_TRANSIT", "Documento TI", "Panamá", true, false, "GENERAL", false),
        new("PA_DMC_ENTRY", "DMC Entrada", "Panamá", true, false, "GENERAL", false),
        new("PA_DMC_EXIT", "DMC Salida", "Panamá", true, false, "GENERAL", false),
        new("PA_TRANSFER_PROOF", "Comprobante de traspaso", "Panamá", true, false, "GENERAL", false),
        new("PA_SETTLEMENT_SUPPORT", "Soporte de liquidacion", "Panamá", true, false, "GENERAL", false),
        new("PA_EXTRA_COST_AUTHORIZATION", "Soporte de autorizacion de cargos extraordinarios", "Panamá", false, false, "GENERAL", false),
        new("SHIPPER_CONTACT_INFORMATION", "Información contacto Shipper", "Operativa general", true, false, "GENERAL", false),
        new("IMAGES", "Imágenes", "Otros", true, false, "GENERAL", false),
        new("OTHER", "Otro documentos", "Otros", false, false, "GENERAL", false),
        new("DRAFT_CERTIFICATE_OF_ORIGIN", "Draft Certificado de origen", "Comerciales", false, false, "GENERAL", false),
        new("CLIENT_BOOKING", "Booking (Cliente)", "Transporte marítimo", true, true, "GENERAL", false),
        new("EXTERNAL_ORIGINAL_HBL", "Original HBL (Naviera/Agente)", "Transporte marítimo", true, false, "CHILD", false),
        new("CLIENT_TRACEABILITY_LETTER", "Carta de trazabilidad (Cliente)", "Operativa general", true, true, "GENERAL", false),
        new("CLIENT_DELAY_LETTER", "Carta de retraso (Cliente)", "Operativa general", true, true, "GENERAL", false),
        new("DRAFT_REEXPORT_CERTIFICATE", "Draft certificado de reexportacion", "Aduanera y regional", false, false, "GENERAL", false),
        new("CLIENT_ORIGINAL_HAWB", "Original HAWB (Cliente)", "Transporte aéreo", true, true, "CHILD", false),
        new("EXTERNAL_ORIGINAL_HAWB", "Original HAWB (Agente)", "Transporte aéreo", true, false, "CHILD", false),
        new("EXTERNAL_ORIGINAL_MAWB", "Original MAWB (Aerolinea)", "Transporte aéreo", true, false, "MASTER", false),
        new("CLIENT_ARRIVAL_NOTICE", "Aviso de arribo (Cliente)", "Operativa general", true, true, "GENERAL", false),
        new("DRAFT_BOOKING_REQUEST", "Draft · Solicitud de booking (Agente)", "Transporte marítimo", true, false, "GENERAL", true),
        new("DRAFT_SHIPPING_ORDER", "Draft · Shipping Order (Shipper)", "Transporte marítimo", true, false, "GENERAL", true),
        new("DRAFT_SHIPPING_INSTRUCTIONS", "Draft · Instrucciones de embarque", "Transporte marítimo", true, false, "GENERAL", true),
        new("DRAFT_HBL", "Draft · HBL (Agente)", "Transporte marítimo", true, false, "CHILD", true),
        new("DRAFT_PACKING_LIST", "Draft · Lista de empaque", "Comerciales", false, false, "GENERAL", true),
        new("DRAFT_PRE_ALERT", "Draft · Prealerta", "Operativa general", true, false, "GENERAL", true),
        new("DRAFT_ARRIVAL_NOTICE", "Draft · Aviso de llegada (Agente / Naviera)", "Operativa general", true, false, "GENERAL", true),
        new("DRAFT_DELIVERY_ORDER", "Draft · Orden de entrega (Proveedor)", "Operativa general", true, false, "GENERAL", true),
        new("DRAFT_TRANSPORT_INSTRUCTIONS", "Draft · Intrucciones de transporte", "Transporte terrestre", true, false, "GENERAL", true),
        new("DRAFT_CARGO_MANIFEST", "Draft · Manifiesto de carga", "Operativa general", true, false, "GENERAL", true),
        new("GENERATED_BOOKING_REQUEST", "Generado · Solicitud de booking (Agente)", "Transporte marítimo", true, false, "GENERAL", true),
        new("GENERATED_SHIPPING_ORDER", "Generado · Shipping Order (Shipper)", "Transporte marítimo", true, false, "GENERAL", true),
        new("GENERATED_SHIPPING_INSTRUCTIONS", "Generado · Instrucciones de embarque", "Transporte marítimo", true, false, "GENERAL", true),
        new("GENERATED_HBL", "Generado · HBL (Agente)", "Transporte marítimo", true, false, "CHILD", true),
        new("GENERATED_PACKING_LIST", "Generado · Lista de empaque", "Comerciales", false, false, "GENERAL", true),
        new("GENERATED_PRE_ALERT", "Generado · Prealerta", "Operativa general", true, false, "GENERAL", true),
        new("GENERATED_ARRIVAL_NOTICE", "Generado · Aviso de llegada (Agente / Naviera)", "Operativa general", true, false, "GENERAL", true),
        new("GENERATED_DELIVERY_ORDER", "Generado · Orden de entrega (Proveedor)", "Operativa general", true, false, "GENERAL", true),
        new("GENERATED_TRANSPORT_INSTRUCTIONS", "Generado · Intrucciones de transporte", "Transporte terrestre", true, false, "GENERAL", true),
        new("GENERATED_CARGO_MANIFEST", "Generado · Manifiesto de carga", "Operativa general", true, false, "GENERAL", true),
        new("PA_ZONE_EXIT", "Zona Libre · documento de salida", "Panamá", false, false, "GENERAL", true),
        new("PA_SUPPLIER_INVOICE", "Panamá · factura de proveedor", "Panamá", false, false, "GENERAL", true),
        new("REG_TAX_PAYMENT_RECEIPT", "Comprobante de pago de impuestos", "Aduanera y regional", false, false, "GENERAL", true),
    ];
    private static readonly IReadOnlyDictionary<string, OperationsDocumentType> ByCode =
        Entries.ToDictionary(e => e.Code, StringComparer.Ordinal);

    public static OperationsDocumentType? Find(string? code) =>
        code is not null && ByCode.TryGetValue(code, out var type) ? type : null;

    public static bool RequiresExplicitVersion(string? code) => code is "IMAGES" or "COMMERCIAL_INVOICE" or "SHIPPER_CONTACT_INFORMATION";
    public static bool IsVersioned(string? code) => Find(code)?.Versioned == true;
    public static bool IsMaster(string? code) => Find(code)?.Classification == "MASTER";
    public static bool IsChild(string? code) => Find(code)?.Classification == "CHILD";

    // Only definitive external transportation documents carry operational identifiers.
    public static string? NumberField(string? code) => code switch
    {
        "MBL" or "SEA_WAYBILL" => "mblNumber",
        "HBL" or "TELEX_RELEASE" or "EXTERNAL_ORIGINAL_HBL" => "hblNumber",
        "MAWB" or "EXTERNAL_ORIGINAL_MAWB" => "mawb",
        "HAWB" or "EXTERNAL_ORIGINAL_HAWB" => "hawb",
        _ => null
    };

    // Documentary requirements rely on received external documents, not origin department.
    public static bool? ChecklistFact(string? code, IEnumerable<OperationsDocument> documents)
    {
        bool Received(params string[] types) => documents.Any(d => d.AccessClass == OperationsDocumentPolicy.Operational &&
            (d.Status is not ("REMOVED" or "ANNULLED")) && types.Contains(d.DocumentTypeCode, StringComparer.Ordinal));
        return code switch
        {
            "DOC_2027_SEA_DRAFT" => Received("RECEIVED_DRAFT_HBL", "DRAFT_HBL"),
            "DOC_2027_SEA_ORIGINAL" => Received("ORIGINAL_BL", "GENERATED_HBL"),
            "DOC_2027_SEA_RELEASE" => Received("SEA_WAYBILL") && Received("TELEX_RELEASE", "EXTERNAL_ORIGINAL_HBL"),
            "DOC_2027_AIR_DRAFT" => Received("RECEIVED_DRAFT_HAWB"),
            "DOC_2027_AIR_ORIGINAL" => Received("EXTERNAL_ORIGINAL_MAWB") && Received("EXTERNAL_ORIGINAL_HAWB"),
            "DOC_2027_ROAD_ORIGINAL" => Received("CARTA_PORTE", "ROAD_WAYBILL", "ROAD_BOL"),
            _ => null // no false completion for manual reviews, releases or ambiguous leg requirements
        };
    }

    public static int NextVersionNumber(OperationsDocument document) =>
        checked(document.Versions.Select(v => v.VersionNumber).DefaultIfEmpty(0).Max() + 1);

    public static void RemoveVersion(OperationsDocument document, OperationsDocumentVersion target, Guid actor, DateTimeOffset now)
    {
        var current = CurrentVersion(document);
        target.RemovedAtUtc = now;
        target.RemovedBy = actor;
        if (current?.Id != target.Id) return;
        var fallback = LatestValidVersion(document);
        document.CurrentVersionId = fallback?.Id;
        document.Status = fallback is null ? "REMOVED" : "PENDING_REVIEW";
    }

    public static OperationsDocumentVersion? CurrentVersion(OperationsDocument document) =>
        document.Status == "REMOVED" ? null : document.CurrentVersionId.HasValue
            ? document.Versions.FirstOrDefault(v => v.Id == document.CurrentVersionId && v.RemovedAtUtc == null)
            : document.Versions.Where(v => v.RemovedAtUtc == null).OrderByDescending(v => v.VersionNumber).FirstOrDefault();

    public static OperationsDocumentVersion? LatestValidVersion(OperationsDocument document) => document.Versions
        .Where(v => v.RemovedAtUtc == null && v.ReviewStatus != "ANNULLED")
        .OrderByDescending(v => v.VersionNumber).FirstOrDefault();
}
