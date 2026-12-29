using System.Text.Json;

namespace Dhole.Operations.Application.TerrestrialDocuments;

// The operational record is the source of truth. These values are projected,
// not copied into the editable print-only draft. A missing source remains
// pending at its owner; document-specific data is not guessed from route labels.
public sealed record RoadInheritedField(string Value, string Source);
public static class RoadDocumentSharedFields
{
    public static Dictionary<string, RoadInheritedField> Read(string? openingJson, string? originCountry, string? destinationCountry, string? modality = null)
    {
        var result = new Dictionary<string, RoadInheritedField>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(openingJson) ? "{}" : openingJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return result;
        var legacy = root.TryGetProperty("originDetails", out var nested) && nested.ValueKind == JsonValueKind.Object ? nested : default;
        JsonElement Read(string key, string? legacyKey = null) =>
            root.TryGetProperty(key, out var value) ? value :
            legacy.ValueKind == JsonValueKind.Object && legacy.TryGetProperty(legacyKey ?? key, out var old) ? old : default;
        string Scalar(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? "" :
            value.ValueKind == JsonValueKind.Number ? value.GetRawText() : "";
        string Display(JsonElement value) => Scalar(value) is var text && Guid.TryParse(text, out _) ? "" : text;
        void Add(string key, string value, string source, bool always = true)
        {
            if (always || value.Length > 0) result[key] = new(value, source);
        }
        string Pick(params string[] keys) => keys.Select(k => Display(Read(k))).FirstOrDefault(v => v.Length > 0) ?? "";
        bool Linked(JsonElement value) => value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Any(v => !string.IsNullOrWhiteSpace(Scalar(v)))
            : !string.IsNullOrWhiteSpace(Scalar(value));
        Add("invoiceNumber", Pick("invoiceReference"), "Coordinación de Origen");
        Add("shipper", Pick("shipperName"), "CRM / Coordinación de Origen");
        Add("consignee", Pick("consigneeName"), "CRM / Coordinación de Origen");
        Add("notifyParty", Pick("notifyName"), "CRM / Coordinación de Origen");
        if (Linked(Read("shippers"))) { Add("shipperTaxId", "", "CRM"); Add("shipperAddress", "", "CRM"); }
        if (Linked(Read("consignee"))) { Add("consigneeTaxId", "", "CRM"); Add("consigneeAddress", "", "CRM"); }
        if (Linked(Read("notify"))) { Add("notifyTaxId", "", "CRM"); Add("notifyAddress", "", "CRM"); }
        Add("carrier", Pick("roadCarrierReference", "roadCarrierName"), "SRM / Coordinación de Origen");
        var equipment = Read("equipmentUnits", "equipment");
        string UnitField(JsonElement unit, string key) =>
            unit.ValueKind == JsonValueKind.Object && unit.TryGetProperty(key, out var value) ? Display(value) : "";
        var roadUnits = modality == "FTL" && equipment.ValueKind == JsonValueKind.Array
            ? equipment.EnumerateArray().ToArray() : [];
        var loadingDates = roadUnits.Select(unit => UnitField(unit, "equipmentLoadedDate")).ToArray();
        var loadingDate = loadingDates.Any(date => date.Length > 0)
            ? loadingDates.All(date => date.Length > 0) ? loadingDates.Max(StringComparer.Ordinal) ?? "" : ""
            : Pick("actualLoadingDate");
        Add("loadingDate", loadingDate, "Coordinación de Origen");
        Add("cargoOrigin", RoadCountryNames.Display(originCountry), "Ruta del trámite");
        Add("destination", RoadCountryNames.Display(destinationCountry), "Ruta del trámite");
        // Physical loading, unloading and final delivery locations are editable
        // document values, not inferred from pickup/delivery or country codes.
        // A generic historical vehicle plate cannot identify a tractor or trailer.
        foreach (var key in new[] { "driver", "passport", "driverLicense", "driverNationality", "tractorPlate", "trailerPlate", "exitCustoms", "entryCustoms", "carrierCode" })
            Add(key, Pick(key), "Coordinación de Origen", modality is null or "FTL" or "LTL");
        if (roadUnits.Length > 0)
        {
            string Reference(JsonElement unit, bool single)
            {
                var registration = UnitField(unit, "trailerRegistration");
                if (registration.Length > 0) return registration;
                var number = UnitField(unit, "containerNumber");
                return single && Pick("trailerPlate") is { Length: > 0 } legacyPlate &&
                    (unit.ValueKind != JsonValueKind.Object || !unit.TryGetProperty("trailerRegistration", out _))
                    ? legacyPlate : number;
            }
            var references = roadUnits.Select(unit => Reference(unit, roadUnits.Length == 1)).ToArray();
            Add("trailerPlate", roadUnits.Length == 1 ? references[0] :
                string.Join(" · ", references.Select((value, index) => $"Equipo {index + 1}: {(value.Length > 0 ? value : "pendiente")}")),
                "Equipos de Origen");
        }
        foreach (var key in new[] { "shipperAddress", "consigneeAddress" })
            if (!result.ContainsKey(key)) Add(key, Pick(key), "Datos registrados del trámite", false);
        if (equipment.ValueKind == JsonValueKind.Array && equipment.GetArrayLength() > 0)
        {
            var seals = equipment.EnumerateArray().Select((unit, index) =>
                unit.ValueKind == JsonValueKind.Object && unit.TryGetProperty("sealNumber", out var seal) && Display(seal).Length > 0
                    ? $"Equipo {index + 1}: {Display(seal)}" : $"Equipo {index + 1}: pendiente");
            Add("sealNumber", string.Join(" · ", seals), "Equipos y marchamos de Origen");
        }
        else Add("sealNumber", Pick("sealNumber"), "Coordinación de Origen", false);
        return result;
    }
}
