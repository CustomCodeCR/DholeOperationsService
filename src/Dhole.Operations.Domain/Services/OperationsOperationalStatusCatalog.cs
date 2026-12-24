namespace Dhole.Operations.Domain.Services;

/// <summary>
/// Official operational vocabulary from Estados de Dhole.xlsx. Eligibility is not
/// a transition authorization: conditional entries require evidence and existing
/// execution policies. Technical workflow states remain independent.
/// </summary>
public static class OperationsOperationalStatusCatalog
{
    public const string ManagementValidation = "MANAGEMENT_VALIDATION";
    public enum Eligibility { Excluded, Eligible, Conditional }

    public sealed record Modalities(Eligibility Fcl, Eligibility Lcl, Eligibility Air,
        Eligibility Ftl, Eligibility Ltl, Eligibility Multi)
    {
        public Eligibility For(string modality) => modality switch
        {
            "FCL" => Fcl, "LCL" => Lcl, "AIR" => Air, "FTL" => Ftl, "LTL" => Ltl,
            "MULTIMODAL" or "MULTI" => Multi, _ => Eligibility.Excluded
        };
    }

    public sealed record Definition(string Code, string Label, string Stage, int Order,
        Modalities Matrix, string Applicability, string Evidence, bool IsFinal, string LegacyCompatibility);

    private static readonly Definition[] Definitions =
    [
        new("PENDING_VALIDATION", "Pendiente de validación", "Aperturas", 1, new(Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible), "Apertura enviada a revisión", "Envío a validación", false, ""),
        new("ORIGIN_COORDINATION", "Coordinación en Origen", "Origen", 1, new(Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible), "Todas las modalidades", "Recepción por Origen", false, ""),
        new("CARGO_PICKUP", "Recolecta de carga", "Origen", 2, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "requiresPickup = true", "Coordinación de recolecta", false, ""),
        new("ORIGIN_WAREHOUSE", "Carga en WHS de origen", "Origen", 3, new(Eligibility.Excluded, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Excluded, Eligibility.Eligible, Eligibility.Excluded), "LCL, AIR, LTL; almacén aplicable", "Ingreso a WHS", false, ""),
        new("BOOKING_READY", "Booking listo", "Origen", 4, new(Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Excluded, Eligibility.Excluded, Eligibility.Excluded), "FCL, LCL, AIR; según política vigente", "Booking válido; automatización marítima vigente", false, ""),
        new("PORT_OF_LOADING", "Carga en puerto de salida", "Origen", 5, new(Eligibility.Eligible, Eligibility.Eligible, Eligibility.Excluded, Eligibility.Excluded, Eligibility.Excluded, Eligibility.Excluded), "FCL, LCL", "Carga en terminal de salida", false, ""),
        new("DEPARTURE_AIRPORT", "Carga en aeropuerto de salida", "Origen", 6, new(Eligibility.Excluded, Eligibility.Excluded, Eligibility.Eligible, Eligibility.Excluded, Eligibility.Excluded, Eligibility.Excluded), "AIR", "Carga en aeropuerto de salida", false, ""),
        new("PREPARING_DISPATCH", "Preparando envío", "Origen", 7, new(Eligibility.Excluded, Eligibility.Excluded, Eligibility.Excluded, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible), "FTL, LTL, MULTIMODAL", "Preparación del envío", false, ""),
        new("ORIGIN_TRANSFER_PENDING", "Zarpe confirmado · transferencia pendiente", "Origen", 8, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Salida confirmada con Origen aún abierto", "Proyección de IN_TRANSIT en Origen", false, "IN_TRANSIT (solo Origen abierto)"),
        new("READY", "Listo para iniciar", "Tránsito", 1, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Tramo pendiente de iniciar con responsabilidad activa", "Tramo preparado", false, ""),
        new("IN_TRANSIT", "En tránsito", "Tránsito", 2, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Tramo en ejecución", "Salida efectiva; IN_PROGRESS se proyecta como IN_TRANSIT", false, "IN_PROGRESS (solo Tránsito)"),
        new("DEST_ARRIVAL_COORDINATION", "Coordinación de llegada", "Destino / HUB", 1, new(Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible), "Etapa de llegada activa; preparación previa", "Responsabilidad habilitada", false, ""),
        new("DEST_CARGO_ARRIVED", "Carga arribada", "Destino / HUB", 2, new(Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible), "Arribo efectivo del tramo entrante", "Fecha de arribo confirmada", false, "Carga en Pto. Entrada (si hay arribo efectivo)"),
        new("DEST_PICKUP_PENDING", "Pendiente retiro de carga", "Destino / HUB", 3, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Excluded, Eligibility.Excluded, Eligibility.Conditional), "Retiro en terminal contratado o requerido", "Carga disponible; retiro aún no realizado", false, "Pendiente Retiro Pto. PTY"),
        new("DEST_UNLOAD_PENDING", "Pendiente descarga", "Destino / HUB", 4, new(Eligibility.Conditional, Eligibility.Eligible, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Eligible, Eligibility.Conditional), "Descarga o desconsolidación requerida", "Carga disponible para descarga", false, "Pendiente Descarga PTY"),
        new("DEST_WAREHOUSE", "Carga en almacén", "Destino / HUB", 5, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Almacén fiscal, general o HUB requerido", "Ingreso físico registrado", false, "Carga en Bodega HUB Panamá; Carga en Almacen DESTINO"),
        new("DEST_CUSTOMS", "Trámite aduanero", "Destino / HUB", 6, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Servicio aduanal aplicable", "Gestión aduanal iniciada", false, "Tramite Aduanas"),
        new("DEST_CARGO_RELEASED", "Carga liberada", "Destino / HUB", 7, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Liberación física/documental/aduanal aplicable", "Liberaciones requeridas confirmadas", false, ""),
        new("DEST_DISPATCH_PREPARATION", "Preparando despacho", "Destino / HUB", 8, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Preparación de despacho o siguiente tramo", "Preparación iniciada", false, "Preparando Envio PTY; Preparando Envio"),
        new("DEST_LOCAL_TRANSFER", "Traslado interno", "Destino / HUB", 9, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Traslado local contratado no equivalente a un tramo inter-HUB", "Movimiento local iniciado", false, "Traslado Interno"),
        new("DEST_DELIVERY_ROUTE", "Ruta de entrega", "Destino / HUB", 10, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Distribución final contratada", "Salida a entrega registrada", false, "Ruta Entrega"),
        new("DEST_DELIVERED", "Carga entregada", "Destino / HUB", 11, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Entrega final aplicable; no mero arribo", "Entrega real y evidencia correspondiente", false, ""),
        new("DEST_EQUIPMENT_RETURN_PENDING", "Pendiente devolución de equipo", "Destino / HUB", 12, new(Eligibility.Conditional, Eligibility.Excluded, Eligibility.Excluded, Eligibility.Conditional, Eligibility.Excluded, Eligibility.Conditional), "Equipo retornable con devolución pendiente", "Entrega/retiro y devolución aún pendiente", false, "Pendiente Retiro Vacio CRC (equipo retornable)"),
        new("DEST_READY_TO_TRANSFER", "Listo para transferir", "Destino / HUB", 13, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "HUB o etapa intermedia con siguiente tramo", "Gestiones aplicables completas y transferencia habilitada", false, ""),
        new("DEST_OPERATION_COMPLETED", "Operación finalizada", "Destino / HUB", 14, new(Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible), "Solo etapa final; servicios aplicables completos", "Cierre operativo; nunca solo por arribo", true, "Finalizado (solo destino final)"),
        new("FIN_DOCUMENTS_PENDING", "Pendiente documentación financiera", "Finanzas", 1, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Documentación financiera obligatoria pendiente", "Faltan documentos aplicables", false, ""),
        new("FIN_SUPPLIER_INVOICES_PENDING", "Pendiente facturas de proveedores", "Finanzas", 2, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Costos con facturas pendientes", "Factura de costo requerida no recibida", false, "Pendiente Factura del Proveedor (interno)"),
        new("FIN_PRESETTLEMENT", "Preliquidación", "Finanzas", 3, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Revisión de costos e ingresos aplicable", "Información suficiente para revisión", false, "Pre-Liquidacion"),
        new("FIN_BILLING", "Facturación", "Finanzas", 4, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Facturación al cliente aplicable", "Proceso de facturación iniciado", false, "Facturación"),
        new("FIN_PAYMENT_PENDING", "Pago pendiente", "Finanzas", 5, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Saldo por cobrar y alcance de Finanzas", "Saldo pendiente confirmado; no bloquear operaciones", false, "Pago Pendiente"),
        new("FIN_SETTLED", "Liquidado", "Finanzas", 6, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Conciliación y aprobaciones financieras aplicables completas", "Aprobación financiera y conciliación", false, ""),
        new("FIN_ARCHIVED", "Archivado", "Finanzas", 7, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Cierre administrativo final aplicable", "Expediente cerrado y archivado", true, "Archivado"),
        new(ManagementValidation, "Validación de gerencia", "Transversal", 1, new(Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible, Eligibility.Eligible), "Todas las etapas y modalidades; solicitud autorizada", "Motivo registrado y resolución auditada; avance logístico y financiero independiente", false, ""),
        new("CANCELLED", "Cancelado", "Transversal", 2, new(Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional, Eligibility.Conditional), "Cancelación autorizada; no forma parte de un flujo ordinario", "Evento de cancelación auditado", true, "Cancelado"),
    ];

    public static IReadOnlyList<Definition> All { get; } = Array.AsReadOnly(Definitions);

    /// <summary>
    /// A MULTIMODAL case must supply its effective segment modality. Unknown segment
    /// modality is not guessed; only matrix-level eligibility can be reported.
    /// </summary>
    public static Eligibility ForModality(Definition definition, string modality, string? effectiveModality = null)
    {
        if (modality is ("MULTIMODAL" or "MULTI") && effectiveModality is ("FCL" or "LCL" or "AIR" or "FTL" or "LTL"))
            return definition.Code == "PREPARING_DISPATCH" ? definition.Matrix.Multi : definition.Matrix.For(effectiveModality);
        return definition.Matrix.For(modality);
    }

    public static string? StageForDepartment(string department) => department switch
    {
        "APERTURAS" => "Aperturas",
        "COORDINACION_ORIGEN" => "Origen",
        "TRANSITO" => "Tránsito",
        "FINANZAS" => "Finanzas",
        "DOCUMENTACION" => "Documentación",
        "PANAMA" or "COSTA_RICA" => "Destino / HUB",
        _ when OperationsItineraryPolicy.DestinationCountry(department) is not null => "Destino / HUB",
        _ => null
    };

    /// <summary>Official filter vocabulary is independent of pagination and current counts.
    /// Data access remains enforced by the authorized case query; financial vocabulary is restricted.</summary>
    public static Definition[] FilterOptions(bool global, IEnumerable<string> responsibilities, bool finance)
    {
        var stages = responsibilities.ToHashSet(StringComparer.Ordinal);
        return Definitions.Where(d => d.Stage == "Finanzas" ? finance && (global || stages.Contains(d.Stage)) :
            d.Code == ManagementValidation || global || stages.Contains(d.Stage) || d.Stage == "Transversal" && stages.Count > 0).ToArray();
    }

    /// <summary>Do not offer new or technical statuses as filters before a real,
    /// authorized case projection reports them.</summary>
    public static Definition[] Observed(IEnumerable<string> observedCodes)
    {
        var observed = observedCodes.ToHashSet(StringComparer.Ordinal);
        return Definitions.Where(x => observed.Contains(x.Code)).ToArray();
    }

    /// <summary>
    /// Existing Origin edit policy compatibility. The transfer-pending status is
    /// a projection of confirmed departure and cannot be selected manually.
    /// Warehouse and booking gates remain in the existing execution policy.
    /// </summary>
    public static string[] LegacyOriginSelectable(string modality, bool requiresPickup) =>
        Definitions.Where(x => x.Stage == "Origen" && x.Code != "ORIGIN_TRANSFER_PENDING" &&
            (x.Code == "ORIGIN_COORDINATION" ||
             (x.Code == "CARGO_PICKUP" ? requiresPickup : modality != "MULTI" && x.Matrix.For(modality) == Eligibility.Eligible)))
            .Select(x => x.Code).ToArray();
}
