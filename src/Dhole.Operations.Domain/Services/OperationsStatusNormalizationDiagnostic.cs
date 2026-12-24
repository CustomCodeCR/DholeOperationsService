namespace Dhole.Operations.Domain.Services;

/// <summary>Conceptual equivalences from the workbook. Suggestions are never
/// persisted without independent operational evidence and authorized review.</summary>
public static class OperationsStatusNormalizationDiagnostic
{
    public sealed record Finding(string? RawCode, string Classification, string[] CandidateCodes, bool RequiresReview);

    public static Finding Classify(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return new(value, "missing-evidence", [], true);
        if (OperationsOperationalStatusCatalog.All.Any(d=>d.Code==value))
            return new(value,"official-code-evidence-not-verified",[value],false);
        var (kind, codes) = value.Trim().ToUpperInvariant() switch
        {
            "PRE-ALERTA" or "PRE-REVISIÓN" or "PRE-REVISION" or "CONTROL DE INVENTARIOS" or "PICKING CARGA"
                => ("checklist", Array.Empty<string>()),
            "PENDIENTE FACTURA COMERCIAL" => ("document-pending", new[]{"FIN_DOCUMENTS_PENDING"}),
            "CARGA EN PTO. ENTRADA" => ("arrival-evidence", new[]{"DEST_CARGO_ARRIVED"}),
            "PENDIENTE RETIRO PTO. PTY" => ("legacy-operational", new[]{"DEST_PICKUP_PENDING"}),
            "PENDIENTE DESCARGA PTY" => ("legacy-operational", new[]{"DEST_UNLOAD_PENDING"}),
            "CARGA EN BODEGA HUB PANAMÁ" or "CARGA EN BODEGA HUB PANAMA" or "CARGA EN ALMACEN DESTINO"
                => ("legacy-operational", new[]{"DEST_WAREHOUSE"}),
            "PREPARANDO ENVIO PTY" or "PREPARANDO ENVIO" => ("legacy-operational", new[]{"DEST_DISPATCH_PREPARATION"}),
            "MOVIMIENTO PANAMÁ TO CRC" or "MOVIMIENTO PANAMA TO CRC" => ("transit-followup", new[]{"IN_TRANSIT"}),
            "CARGA EN ESTACIONAMIENTO TRANSITORIO" => ("physical-location", Array.Empty<string>()),
            "COLOCACIÓN CRC" or "COLOCACION CRC" => ("ambiguous-operational", new[]{"DEST_LOCAL_TRANSFER","DEST_DELIVERY_ROUTE"}),
            "TRAMITE ADUANAS" => ("legacy-operational", new[]{"DEST_CUSTOMS"}),
            "TRASLADO INTERNO" => ("legacy-operational", new[]{"DEST_LOCAL_TRANSFER"}),
            "RUTA ENTREGA" => ("legacy-operational", new[]{"DEST_DELIVERY_ROUTE"}),
            "PENDIENTE RETIRO VACIO CRC" => ("legacy-operational", new[]{"DEST_EQUIPMENT_RETURN_PENDING"}),
            "FINALIZADO" => ("final-stage-evidence", new[]{"DEST_OPERATION_COMPLETED"}),
            "ESPERANDO FACTURA" => ("ambiguous-financial", new[]{"FIN_DOCUMENTS_PENDING","FIN_SUPPLIER_INVOICES_PENDING"}),
            "PENDIENTE FACTURA DEL PROVEEDOR (INTERNO)" => ("legacy-financial", new[]{"FIN_SUPPLIER_INVOICES_PENDING"}),
            "PRE-LIQUIDACION" => ("legacy-financial", new[]{"FIN_PRESETTLEMENT"}),
            "FACTURACIÓN" or "FACTURACION" => ("legacy-financial", new[]{"FIN_BILLING"}),
            "PAGO PENDIENTE" => ("legacy-financial", new[]{"FIN_PAYMENT_PENDING"}),
            "DISPUTA" => ("incident", Array.Empty<string>()),
            "ARCHIVADO CAJA" or "ARCHIVADO GERENCIA" => ("administrative-control", Array.Empty<string>()),
            "ARCHIVADO" => ("legacy-financial", new[]{"FIN_ARCHIVED"}),
            "CANCELADO" => ("authorized-cancellation-evidence", new[]{"CANCELLED"}),
            "TRAMITE VINCULADO" => ("relationship", Array.Empty<string>()),
            "DRAFT" or "PENDING" or "IN_PROGRESS" or "COMPLETED" or "SKIPPED" or "WAITING_ARRIVAL" or "CHANGES_REQUIRED"
                or "ACTIVE" or "OPEN" or "APERTURA_REQUIERE_CAMBIOS" or "APERTURA_VALIDADA" or "HOLD" or "ON_HOLD"
                => ("internal-lifecycle", Array.Empty<string>()),
            _ => ("unknown", Array.Empty<string>())
        };
        return new(value,kind,codes,true);
    }
}
