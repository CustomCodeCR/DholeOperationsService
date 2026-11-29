using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

/// <summary>Non-blocking starter activities. Only evidence-backed actions can auto-complete.
/// Unknown dimensions or cargo flags are never inferred. Custom case activities remain independent.</summary>
public static class OperationsChecklistPolicy
{
    public const string Weight = "ORIGIN_WEIGHT_CONFIRMED";
    public const string Planning = "ORIGIN_DATES_RECORDED";
    public const string Booking = "ORIGIN_BOOKING_READY";
    public const string Departure = "ORIGIN_DEPARTURE_CONFIRMED";
    public sealed record Service(string Code, string Name);
    public sealed record Rule(string Code, string Title, string? Trigger = null);
    public static bool SupportsTrigger(string? trigger) => trigger is null or Weight or Planning or Booking or Departure;
    public static Rule[] Rules(string department, string shipment, string? destinationCountry, string openingJson, IEnumerable<Service> services)
    {
        JsonObject data;
        try { data = OperationsCargoMeasurements.Parse(openingJson); }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return []; }
        string? Text(string key) => data[key] is JsonValue value ? value.ToString().Trim() : null;
        bool Flag(string key, bool expected) => data[key] is JsonValue value && value.TryGetValue<bool>(out var result) && result == expected;
        var transport = Text("transportType")?.ToUpperInvariant();
        shipment = (Text("shipmentType") ?? shipment).ToUpperInvariant();
        var serviceRows = services.ToArray();
        var rules = new List<Rule>();
        if (department == "APERTURAS")
        {
            rules.Add(new("OPENING_REVIEW", "Revisar datos y referencias de la apertura"));
            foreach (var service in serviceRows.Where(s => !string.IsNullOrWhiteSpace(s.Code)).DistinctBy(s => s.Code))
                rules.Add(new("SERVICE:" + service.Code, ("Revisar servicio contratado: " + service.Name)[..Math.Min(200, ("Revisar servicio contratado: " + service.Name).Length)]));
        }
        if (department == "COORDINACION_ORIGEN")
        {
            rules.Add(new("ORIGIN_WEIGHT", "Confirmar peso real de la carga", Weight));
            rules.Add(new("ORIGIN_PLANNING", "Registrar fechas estimadas de salida y llegada", Planning));
            rules.Add(new("ORIGIN_DEPARTURE", "Confirmar salida real con evidencia", Departure));
            if (transport == "MARITIME" || shipment is "FCL" or "LCL")
                rules.Add(new("ORIGIN_BOOKING", "Registrar estado Booking listo", Booking));
            if (shipment is "FCL" or "FTL") rules.Add(new("EQUIPMENT", "Verificar equipo, cantidad y disponibilidad"));
            if (shipment is "LCL" or "LTL") rules.Add(new("CONSOLIDATION", "Verificar consolidado y recepción de carga"));
            if (transport == "AIR" || shipment is "AIR" or "AIRCONSOL") rules.Add(new("AIR_DOCS", "Verificar referencias y documentación aérea"));
            if (transport == "LAND" || shipment is "FTL" or "LTL") rules.Add(new("LAND_DOCS", "Verificar documentación de transporte terrestre"));
            if (Text("incoterm") == "EXW" || serviceRows.Any(s => OperationsOpeningDraftPolicy.IsPickupService(s.Code,s.Name)))
                rules.Add(new("PICKUP", "Coordinar y confirmar recolecta de carga"));
            if (Flag("isImo",true)) rules.Add(new("IMO", "Verificar requisitos y documentación de carga IMO"));
            if (Flag("overweight",true)) rules.Add(new("OVERWEIGHT", "Verificar restricciones de sobrepeso"));
            if (shipment is "LCL" or "LTL" or "AIR" or "AIRCONSOL" && Flag("stackable",false))
                rules.Add(new("NON_STACKABLE", "Coordinar manejo de carga no estibable"));
        }
        if (department == "TRANSITO")
            rules.Add(new("TRANSIT_TRACKING", "Verificar seguimiento y novedades del tránsito"));
        if (destinationCountry is not null && department == OperationsItineraryPolicy.DestinationDepartment(destinationCountry) &&
            serviceRows.Any(s => OperationsOpeningDraftPolicy.IsDeliveryService(s.Code,s.Name)))
            rules.Add(new("DELIVERY", "Coordinar y confirmar entrega contratada"));
        return rules.ToArray();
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
