using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

/// <summary>Applicable stage activities. Only evidence-backed actions can auto-complete.
/// Unknown dimensions or cargo flags are never inferred. Custom case activities remain independent.</summary>
public static class OperationsChecklistPolicy
{
    public const string Weight = "ORIGIN_WEIGHT_CONFIRMED";
    public const string Planning = "ORIGIN_DATES_RECORDED";
    public const string Booking = "ORIGIN_BOOKING_READY";
    public const string Departure = "ORIGIN_DEPARTURE_CONFIRMED";
    public sealed record Service(string Code, string Name);
    public sealed record Rule(string Code, string Title, string? Trigger = null);
    public const string OptionalTransitArrivalNotice = "TRANSIT_2027_ARRIVAL_NOTICE";
    // Recovered activities use their original codes and remain outside the transfer gate.
    public static bool IsRecoveredOriginRule(string? code) => code is "ORIGIN_DEPARTURE" or "CONSOLIDATION" or
        "ORIGIN_2027_NOMINATION" or "ORIGIN_2027_CONTACT" or "ORIGIN_2027_INSTRUCTIONS" or
        "ORIGIN_2027_PREALERT" or "ORIGIN_2027_HANDOVER" or "ORIGIN_2027_WAREHOUSE" or
        "ORIGIN_2027_CONSOLIDATION_CLOSE" or "ORIGIN_2027_STACKABILITY" or "ORIGIN_2027_ROAD_CARRIER" or
        "ORIGIN_2027_TER_01" or "ORIGIN_2027_TER_03" or "ORIGIN_2027_TER_04" or
        "ORIGIN_2027_TER_07" or "ORIGIN_2027_TER_08";

    public static string[] RetiredRuleCodes => [
        "ORIGIN_WEIGHT", "ORIGIN_PLANNING", "PICKUP", "ORIGIN_2027_CHARGEABLE_WEIGHT", "ORIGIN_2027_COSTS"
    ];
    public static bool IsRetiredRule(string? code) => code is not null && RetiredRuleCodes.Contains(code, StringComparer.Ordinal);
    public static bool IsBlockingRule(string? code) =>
        code != OptionalTransitArrivalNotice && !IsRetiredRule(code) && !IsRecoveredOriginRule(code);
    public static bool SupportsTrigger(string? trigger) => trigger is null or Weight or Planning or Booking or Departure;
    public static Rule[] Rules(string department, string shipment, string? destinationCountry, string openingJson, IEnumerable<Service> services, string? originCountry = null, IReadOnlyCollection<string>? itineraryTransports = null, string? assignedOriginTeam = null)
    {
        JsonObject data;
        try { data = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(openingJson)); }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return []; }
        string? Text(string key) => data[key] is JsonValue value ? value.ToString().Trim() : null;
        bool Flag(string key, bool expected) => data[key] is JsonValue value && value.TryGetValue<bool>(out var result) && result == expected;
        shipment = (Text("shipmentType") ?? shipment).Trim().ToUpperInvariant();
        var transport = OperationsOriginTransport.Normalize(Text("transportType"), shipment);
        var serviceRows = services.ToArray();
        var rules = new List<Rule>();
        // Explicit itinerary transport codes take precedence for multimodal cases.
        // Never infer a maritime or terrestrial leg from the shipment label alone.
        var legModes = itineraryTransports ?? [];
        bool HasMode(string mode) => department == "TRANSITO" && legModes.Count > 0
            ? legModes.Contains(mode, StringComparer.Ordinal) : transport == mode || legModes.Contains(mode, StringComparer.Ordinal);
        if (department == "APERTURAS")
        {
            rules.Add(new("OPENING_REVIEW", "Revisar datos y referencias de la apertura"));
            rules.Add(new("OPENING_2027_INITIAL_DOCS", "Validar documentación inicial del trámite"));
            rules.Add(new("OPENING_2027_DIGITAL_FILE", "Crear y verificar expediente digital del IDTRA"));
            foreach (var service in serviceRows.Where(s => !string.IsNullOrWhiteSpace(s.Code)).DistinctBy(s => s.Code))
                rules.Add(new("SERVICE:" + service.Code, ("Revisar servicio contratado: " + service.Name)[..Math.Min(200, ("Revisar servicio contratado: " + service.Name).Length)]));
        }
        if (department == "COORDINACION_ORIGEN")
        {
            rules.Add(new("ORIGIN_WEIGHT", "Confirmar peso real de la carga", Weight));
            rules.Add(new("ORIGIN_PLANNING", "Registrar fechas estimadas de salida y llegada", Planning));
            rules.Add(new("ORIGIN_DEPARTURE", shipment == "LTL" && transport == "ROAD" ? "TER-09 · Confirmar salida real del consolidado" : shipment == "FTL" && transport == "ROAD" ? "TER-09 · Confirmar cargue y salida real" : transport == "AIR" ? "AER-09 · Confirmar salida efectiva del vuelo" : (shipment is "FCL" or "LCL") && transport == "MARITIME" ? "Confirmar fecha real de zarpe" : "Confirmar salida real con evidencia", Departure));
            if (transport != "AIR" && (transport == "MARITIME" || shipment is "FCL" or "LCL"))
                rules.Add(new("ORIGIN_BOOKING", "Registrar estado Booking listo", Booking));
            if (transport != "AIR" && shipment is ("FCL" or "FTL")) rules.Add(new("EQUIPMENT", shipment == "FTL" && transport == "ROAD" ? "TER-06 · Verificar tipo, cantidad y referencias de furgones" : "Verificar equipo, cantidad y disponibilidad"));
            if (transport != "AIR" && shipment is ("LCL" or "LTL")) rules.Add(new("CONSOLIDATION", shipment == "LTL" && transport == "ROAD" ? "TER-05 · Confirmar ingreso WHS y consolidación" : "Verificar consolidado y recepción de carga"));
            if (transport != "AIR" && shipment is ("AIR" or "AIRCONSOL")) rules.Add(new("AIR_DOCS", "Verificar referencias y documentación aérea"));
            if (transport == "ROAD" && shipment is not ("FTL" or "LTL")) rules.Add(new("LAND_DOCS", "Verificar documentación de transporte terrestre"));
            if (transport != "AIR" && (Text("incoterm")?.ToUpperInvariant() == "EXW" || serviceRows.Any(s => OperationsOpeningDraftPolicy.IsPickupService(s.Code,s.Name))))
                rules.Add(new("PICKUP", "Coordinar y confirmar recolecta de carga"));
            void Add(string code, string title) => rules.Add(new("ORIGIN_2027_" + code, title));
            var pickup = Text("incoterm")?.ToUpperInvariant() == "EXW" ||
                serviceRows.Any(s => OperationsOpeningDraftPolicy.IsPickupService(s.Code,s.Name));
            var country = OperationsOriginRouting.Country(originCountry, null);
            var coverage = string.IsNullOrWhiteSpace(assignedOriginTeam) ? OperationsOriginRouting.TeamName2027(shipment == "AIRCONSOL" ? "AIR" : shipment, country, destinationCountry) : assignedOriginTeam.Trim();
            var sea = transport == "MARITIME";
            var air = transport == "AIR";
            var road = transport == "ROAD";
            // Common activities apply to the stage; unknown routing never invents team-specific obligations.
            Add("NOMINATION", "Recibir y revisar nominación");
            Add("CONTACT", "Contactar shipper o fábrica y agente");
            if (sea || !air && !road) Add("CRD", shipment == "LCL" ? "Confirmar carga lista (CRD) o recepción real" : "Confirmar fecha de carga lista (CRD)");
            Add("INSTRUCTIONS", "Validar instrucciones especiales y restricciones");
            Add("COSTS", "Validar costos y condiciones con Pricing");
            if (!road) Add("MEASUREMENTS", air ? "AER-03 · Validar información de carga" : sea ? "Confirmar bultos, peso y volumen reales" : "Validar información de carga");
            if (sea) Add("ORIGIN_DOCUMENTS", shipment == "LCL" ? "Registrar referencias HBL y MBL aplicables" : "Registrar referencia de conocimiento marítimo (BL)");
            else if (air) Add("ORIGIN_DOCUMENTS", "AER-07 · Verificar guías aéreas y documentos de embarque");
            Add("PREALERT", "Registrar prealerta para envío a Documentación y equipo correspondiente");
            Add("HANDOVER", OperationsTransportOwnership.DirectNonMaritime(transport, legModes)
                ? "Confirmar llegada real y coordinar transferencia a Destino"
                : "Comunicar novedades y coordinar transferencia a Tránsito");
            // The base pickup task covers the contracted pickup; road and air have their own dated workflows.

            if (sea)
            {
                Add("SPACE", "Solicitar y confirmar reserva y espacio");
                Add("CUTOFF", shipment == "LCL" ? "Registrar cierre programado o efectivo del consolidado" : "Validar fechas de cierre y cutoffs aplicables");
                if (shipment == "LCL") Add("ROUTE", "Confirmar POL, POE, POD y ruta");
            }
            if (sea && shipment == "FCL")
            {
                Add("ROUTE", "Confirmar POL, POE, POD y ruta");
                Add("FREE_DAYS", "Validar flete, gastos de origen, contrato y días libres");
                Add("SI", "Coordinar instrucciones de embarque (SI) y su cutoff");
                Add("VGM", "Coordinar VGM y su cutoff");
                Add("CY", "Controlar cutoff CY y entrega a terminal");
                Add("STUFFING", "Coordinar llenado del contenedor");
                if (serviceRows.Any(s => System.Text.RegularExpressions.Regex.IsMatch(s.Code + " " + s.Name, @"(aduana|customs|despacho).*(export|origen)|(export|origen).*(aduana|customs|despacho)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                    Add("EXPORT_CUSTOMS", "Confirmar despacho de exportación contratado");
                Add("ON_BOARD", "Confirmar carga a bordo");
            }
            if (shipment is "LCL" or "LTL")
            {
                Add("WAREHOUSE", "Confirmar recepción en bodega");
                Add("CONSOLIDATION_CLOSE", sea && shipment == "LCL" ? "Confirmar cierre real del consolidado" : "Validar volúmenes pendientes y cierre de consolidación");
                Add("STACKABILITY", "Validar estibabilidad de la carga");
            }
            if (air)
            {
                Add("AER_01", OperationsAirChecklistPolicy.PickupApplies(data, serviceRows) ? "AER-01 · Confirmar recolección y recepción" : "AER-01 · Confirmar recepción de carga");
                Add("FLIGHT", "AER-02 · Confirmar reserva aérea");
                Add("AER_05", "AER-05 · Validar mercancía peligrosa");
                Add("CUTOFF", "AER-06 · Actualizar itinerario y cutoffs");
                Add("AER_08", "AER-08 · Confirmar entrega a terminal");
                if (!string.IsNullOrWhiteSpace(Text("airRestrictions")) && Flag("isImo", true)) Add("AER_10", "AER-10 · Resolver restricciones de carga peligrosa");
                if (!string.IsNullOrWhiteSpace(Text("airConnectionAirport")) || legModes.Count > 1) Add("AER_11", "AER-11 · Coordinar conexión aérea con Tránsito");
            }
            if (road) Add("ROAD_CARRIER", shipment is "FTL" or "LTL" ? "TER-02 · Confirmar transportista SRM, reserva y capacidad" : "Confirmar transportista terrestre y programación");
            if (road && (shipment is "FTL" or "LTL"))
            {
                // Road cutoffs are optional operational facts; never introduce a new blocking obligation for existing cases.
                if (OperationsOriginDetails.HasCargoCutoff(data) || OperationsOriginDetails.ValidCutoffInstant(Text("cutoffSiAt")) || OperationsOriginDetails.ValidCutoffInstant(Text("sharedScheduleDocumentCutoffAt")))
                    Add("CUTOFF", "Registrar cutoff de recepción de carga y documental aplicable");
                Add("TER_01", "TER-01 · Confirmar ruta, direcciones y conexiones");
                if (pickup) Add("TER_03", "TER-03 · Registrar programación y lugar de recolección");
                Add("TER_04", shipment == "LTL" ? "TER-04 · Validar peso, volumen, bultos y estibabilidad" : "TER-04 · Validar peso, volumen, bultos y restricciones de cada furgón");
                Add("TER_07", "TER-07 · Confirmar envío de documentos e instrucciones");
                if (!string.IsNullOrWhiteSpace(Text("roadBorderNotes")) || !string.IsNullOrWhiteSpace(Text("warehouseReceptionNotes"))) Add("TER_11", "TER-11 · Resolver incidencias registradas");
                var destination = OperationsOriginRouting.Country(destinationCountry, null);
                if (country is not null && destination is not null && country != destination)
                {
                    Add("TER_08", "TER-08 · Confirmar coordinación de exportación y documentación fronteriza aplicable");
                    // International crossing after departure is Tránsito's responsibility.
                }
                // Delivery receipt belongs to the delivery stage, not an unexecuted Origin handoff.
            }
            if (country == "US" && (road || serviceRows.Any(s => OperationsOpeningDraftPolicy.IsPickupService(s.Code, s.Name))))
            {
                Add("USA_PRO", "USA-02 · Registrar PRO, BOL terrestre o tracking");
                Add("USA_TRACKING", "USA-03 · Revisar seguimiento diario de pickups");
                if (serviceRows.Any(s => OperationsOpeningDraftPolicy.IsDeliveryService(s.Code,s.Name))) Add("USA_POD", "USA-04 · Validar fecha real y comprobante de entrega local");
            }
            if (coverage == OperationsOriginRouting.UnitedStatesTeam)
            {
                if (shipment is "LCL" or "LTL" || (air && !string.IsNullOrWhiteSpace(Text("warehouseId"))))
                    Add("USA_RECEIPT", "USA-05 · Validar warehouse receipt y recepción efectiva");
                // Consolidation and warehouse facts are already required for LCL/LTL, including USA.
            }
            if (coverage == OperationsOriginRouting.LclAirTeam)
            {
                // LCL/FCL capacity comparison belongs to Pricing, not a mandatory Origin activity.
                if (shipment is "LCL" or "LTL") Add("LCL_CHARGEABLE_WEIGHT", sea && shipment == "LCL" ? "Confirmar peso real y equivalencias CBM/CFT" : "Validar peso cobrable y equivalencias CBM/CFT");
            }
            if (!air && Flag("isImo",true)) Add("DG_ACCEPTANCE", "Validar MSDS y aceptación DG/IMO del proveedor");
            if (!air && Flag("isImo",true)) rules.Add(new("IMO", "Verificar requisitos y documentación de carga IMO"));
            if (Flag("overweight",true)) rules.Add(new("OVERWEIGHT", "Verificar restricciones de sobrepeso"));
            if (shipment is "LCL" or "LTL" or "AIR" or "AIRCONSOL" && Flag("stackable",false))
                rules.Add(new("NON_STACKABLE", "Coordinar manejo de carga no estibable"));
        }
        if (department == "TRANSITO" && !OperationsTransportOwnership.DirectNonMaritime(transport, legModes))
        {
            void Add(string code, string title) => rules.Add(new("TRANSIT_2027_" + code, title));
            Add("HANDOVER", "Recibir confirmación de embarque de Origen");
            if (HasMode("MARITIME")) Add("ORIGIN_REVIEW", "Revisar y confirmar los datos logísticos de Origen");
            if ((shipment is "FTL" or "LTL") && HasMode("ROAD") && originCountry is not null && destinationCountry is not null &&
                !string.Equals(originCountry, destinationCountry, StringComparison.OrdinalIgnoreCase))
                Add("TER_10", "TER-10 · Registrar fechas, resultados e incidencias de cruces fronterizos");
            rules.Add(new("TRANSIT_TRACKING", "Verificar seguimiento y novedades del tránsito"));
            Add("ESTIMATES", "Validar ETD, ETA y tiempos de tránsito");
            Add("ITINERARY", "Actualizar itinerario y estados en DHOLE");
            Add("INCIDENTS", "Revisar retrasos e incidencias; comunicar novedades y escalar casos críticos cuando corresponda");
            if (HasMode("MARITIME"))
                Add("ROLLOVERS", "Controlar roleos y transbordos marítimos cuando correspondan");
            if (legModes.Count > 1)
                Add("CONNECTIONS", "Coordinar y dar seguimiento a las conexiones del itinerario");
            else if (shipment is "LTL" or "LCL" || transport == "MULTIMODAL")
                Add("CONNECTION_REVIEW", "Verificar si corresponden conexiones LTL Centroamérica o LCL Caribe y coordinarlas");
            if (shipment == "FCL" && HasMode("MARITIME") && HasMode("ROAD"))
                Add("BIMODAL_BOOKING", "Generar bookings FCL bimodales cuando correspondan");
            Add("DELAY_NOTICE", "Verificar si procede carta de retraso y confeccionarla cuando corresponda");
            Add("ARRIVAL_NOTICE", "Confeccionar aviso de arribo");
            Add("DESTINATION_HANDOVER", "Transferir operación a Costa Rica, Panamá o Regional según corresponda");
        }
        if (department == "DOCUMENTACION")
        {
            void Add(string code, string title) => rules.Add(new("DOC_2027_" + code, title));
            if (HasMode("MARITIME"))
            {
                Add("SEA_DRAFT", "Confeccionar y revisar draft de conocimiento marítimo");
                Add("SEA_ORIGINAL", "Confeccionar conocimiento marítimo original según modalidad de liberación");
                Add("SEA_RELEASE", "Validar liberación marítima y controlar originales, telex release o sea waybill según corresponda");
            }
            if (HasMode("AIR"))
            {
                Add("AIR_DRAFT", "Confeccionar y revisar draft de conocimiento aéreo");
                Add("AIR_ORIGINAL", "Confeccionar conocimiento aéreo original según corresponda");
            }
            if (HasMode("ROAD"))
            {
                Add("ROAD_DRAFT", "Confeccionar y revisar draft de conocimiento terrestre");
                Add("ROAD_ORIGINAL", "Confeccionar conocimiento terrestre original según corresponda");
            }
            Add("DRAFT_REVIEW", "Revisar drafts de origen y gestionar correcciones y aprobaciones");
            Add("RELEASE", "Controlar liberaciones documentales y originales aplicables");
            Add("TRACEABILITY", "Verificar si procede carta de trazabilidad y confeccionarla cuando corresponda");
            Add("DIGITAL_FILE", "Controlar expediente digital y documentación del trámite");
            Add("COORDINATION", "Coordinar documentación con agentes, proveedores de transporte y departamentos");
            Add("STATUS", "Actualizar estado documental en DHOLE");
        }
        if (destinationCountry is not null && department == OperationsItineraryPolicy.DestinationDepartment(destinationCountry) &&
            serviceRows.Any(s => OperationsOpeningDraftPolicy.IsDeliveryService(s.Code,s.Name)))
            rules.Add((shipment is "FTL" or "LTL") && HasMode("ROAD")
                ? new("DESTINATION_FTL_TER_12", "TER-12 · Registrar entrega real y comprobante de entrega")
                : new("DELIVERY", "Coordinar y confirmar entrega contratada"));
        return rules.Where(r => !IsRetiredRule(r.Code) &&
            (!IsRecoveredOriginRule(r.Code) || transport == "ROAD" && shipment is ("FTL" or "LTL"))).ToArray();
    }
    // Preview only: this does not create a task, assign a stage or grant a write permission.
    // A future department may not have any stage yet. Completed/skipped stages must not
    // be presented as new pending activities, and existing rules must not be duplicated.
    public static Rule[] UnregisteredRules(bool openCase, IReadOnlyCollection<string> stageStatuses,
        IEnumerable<string?> registeredCodes, IEnumerable<Rule> applicableRules)
    {
        if (!openCase || (stageStatuses.Count > 0 &&
            stageStatuses.All(s => s is "COMPLETED" or "SKIPPED"))) return [];
        var registered = registeredCodes.Where(code => code is not null).ToHashSet(StringComparer.Ordinal);
        return applicableRules.Where(rule => !IsRetiredRule(rule.Code) && !registered.Contains(rule.Code)).ToArray();
    }

    public static bool MatchesEvidence(string? trigger, string action, string? afterJson)
    {
        if (trigger == Weight) return action == "operations.origin.weight.confirmed";
        if (trigger == Planning) return action == "operations.origin.planning.updated";
        if (trigger == Departure) return action == "operations.origin.departure.confirmed";
        if (trigger != Booking || action != "operations.origin.status.changed" || afterJson is null) return false;
        try { using var doc = JsonDocument.Parse(afterJson); return doc.RootElement.TryGetProperty("status",out var status) &&
            status.ValueKind == JsonValueKind.String && status.GetString() == "BOOKING_READY"; }
        catch (JsonException) { return false; }
    }
}
