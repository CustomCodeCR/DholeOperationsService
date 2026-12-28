using System.Text.Json;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>Read-only Aperturas checklist over the canonical field policy and persisted workflow facts.
/// It never creates tasks, approves a draft, assigns an operator or treats an expected team as an assignment.</summary>
public static class OperationsApertureChecklistProjection
{
    public sealed record Facts(bool Requested, bool IdtraCreated, bool Validated, bool Assigned, bool Transferred)
    {
        public static Facts Empty { get; } = new(false, false, false, false, false);
    }
    public sealed record Item(string Code, string Title, string CompletionStatus, string[] PendingFields, int Step, string CompletionMode = "DATA", string? NextAction = null, string[]? DeferredFields = null);

    public static Item[] Build(IReadOnlyList<OperationsOpeningDraftValidator.FieldStatus> fields, string? json, Facts facts)
    {
        const string confirmed = "CONFIRMADO", blocked = "PENDIENTE_BLOQUEANTE",
            permitted = "PENDIENTE_PERMITIDO", notApplicable = "NO_APLICA";
        Item Event(string code, string title, bool done, int step, string nextAction) =>
            new(code, title, done ? confirmed : permitted, [], step, "AUTO", done ? null : nextAction);
        Item Group(string code, string title, int step, params string[] keys)
        {
            var rows = fields.Where(f => keys.Contains(f.FieldCode, StringComparer.Ordinal)).ToArray();
            var pending = rows.Where(f => f.CompletionStatus == blocked).Select(f => f.FieldCode).Distinct().ToArray();
            var deferred = rows.Where(f => f.CompletionStatus == permitted).Select(f => f.FieldCode).Distinct().ToArray();
            var status = pending.Length > 0 ? blocked :
                deferred.Length > 0 || rows.Length == 0 ? permitted :
                rows.All(f => f.CompletionStatus == notApplicable) ? notApplicable : confirmed;
            return new(code, title, status, pending, step, DeferredFields: deferred);
        }
        var participantsAndDocs = Group("APE-09", "Registrar participantes y documentos iniciales", 2, "supportDocuments");
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            var root = doc.RootElement;
            bool Has(string key) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var value) &&
                (value.ValueKind switch {
                    JsonValueKind.String => !string.IsNullOrWhiteSpace(value.GetString()),
                    JsonValueKind.Array => value.GetArrayLength() > 0,
                    JsonValueKind.Object => value.EnumerateObject().Any(),
                    _ => false
                });
            var absent = new[] { "shippers", "consignee", "notify" }.Where(key => !Has(key)).ToArray();
            if (absent.Length > 0)
                participantsAndDocs = participantsAndDocs with {
                    CompletionStatus = participantsAndDocs.CompletionStatus == blocked ? blocked : permitted,
                    DeferredFields = (participantsAndDocs.DeferredFields ?? []).Concat(absent).Distinct().ToArray() };
        }
        catch (JsonException) { participantsAndDocs = participantsAndDocs with { CompletionStatus = permitted }; }
        var missing = fields.Where(f => f.CompletionStatus == blocked).Select(f => f.FieldCode).Distinct().ToArray();
        return [
            Event("APE-01", "Registrar solicitud de apertura", facts.Requested, 1, "Al registrar la apertura"),
            Event("APE-02", "Crear IDTRA", facts.IdtraCreated, 3, "Al crear el expediente"),
            Group("APE-03", "Validar información comercial", 1, "accountId", "executiveUserId", "contactIds", "crmDivisionId"),
            Group("APE-04", "Validar clasificación de operación", 1, "modality", "transportType", "shipmentType", "operationDirection", "services"),
            Group("APE-05", "Validar ruta", 1, "pol", "poe", "pod", "polTerminalType", "poeTerminalType", "podTerminalType"),
            Group("APE-06", "Validar Incoterm y servicios", 1, "incoterm", "services", "pickupAddress", "pickupLocations", "deliveryLocations"),
            Group("APE-07", "Registrar proveedores", 1, "agentReference", "carrierReference", "airline", "roadCarrierReference", "whsName"),
            Group("APE-08", "Registrar información de carga y equipos", 2, "cargoDescription", "estimatedWeight", "volume", "packageCount", "equipment", "equipmentConditions", "consolidation", "isImo", "imoClass", "unNumber", "overweight", "overweightNotes", "stackable", "cargoNature", "packageType", "dimensions"),
            participantsAndDocs,
            new("APE-10", "Validar información inicial", facts.Validated && missing.Length == 0 ? confirmed : permitted, [], 3, "VALIDATE",
                missing.Length > 0 ? "Resuelve los datos obligatorios antes de validar" : facts.Validated ? null : "Al confirmar la revisión de Aperturas"),
            Event("APE-11", "Asignar equipo y operativo", facts.Assigned, 3, "Cuando el pool confirme la asignación"),
            Event("APE-12", "Transferir trámite al equipo responsable", facts.Transferred, 3, "Al validar y asignar el expediente")
        ];
    }
}
