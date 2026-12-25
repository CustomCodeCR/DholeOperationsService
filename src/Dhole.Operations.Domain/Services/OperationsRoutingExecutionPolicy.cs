using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

public sealed record RoutingExecutionCheck(string Code, string Title, bool Blocking, bool TransitionOnly,
    bool RequiresActual, string? Evidence = null, Guid? CompletedBy = null, DateTimeOffset? CompletedAt = null,
    DateTimeOffset? ActualAt = null);

public sealed record OpeningRoutingPlan(DynamicRoutingPlan Plan, QuotedRoutingScope? Commercial,
    OperationsChecklistPolicy.Service[] Services, Guid SnapshotId);

public static class OperationsRoutingExecutionPolicy
{
    public const string Handoff = "ROUTING_HANDOFF";
    private static readonly string[] RouteFields = ["pol","poe","pod","polCatalogId","poeCatalogId","podCatalogId",
        "incoterm","shipmentType","transportType","services","pickupAddress","inlandLocations"];
    public static bool ModificationChangesRoute(OperationsCase operation, string previousOpening, string previousModality,
        string? previousOrigin, string? previousDestination)
    {
        if (previousModality != operation.ModalityCode || previousOrigin != operation.OriginCountryCode ||
            previousDestination != operation.DestinationCountryCode) return true;
        var previous = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(previousOpening));
        var current = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        return RouteFields.Concat(["operationDirection", "operationType", "entryCountryCode", "serviceSelections", "polCatalogCode", "poeCatalogCode", "podCatalogCode", "incotermId",
                "incotermCode", "incotermCatalogCode", "equipment"]).Except(["services", "serviceSelections"]).Any(field =>
            !JsonNode.DeepEquals(previous[field], current[field])) ||
            !ServiceKeys(previous).SetEquals(ServiceKeys(current));

        static HashSet<string> ServiceKeys(JsonObject opening) =>
            new[] { opening["services"], opening["serviceSelections"] }.OfType<JsonArray>()
                .SelectMany(rows => rows.OfType<JsonObject>()).Select(row =>
                    (row["serviceId"] ?? row["catalogServiceId"] ?? row["id"] ?? row["serviceCode"] ?? row["code"])?.ToString())
                .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static RoutingExecutionCheck[] ReconcileChecklist(RoutingExecutionCheck[] previous, RoutingExecutionCheck[] current)
    {
        var completed = previous.Where(c => c.CompletedBy.HasValue).ToDictionary(c => c.Code);
        return current.Select(check => completed.TryGetValue(check.Code, out var earlier) &&
                earlier.TransitionOnly == check.TransitionOnly && (!check.RequiresActual || earlier.ActualAt.HasValue)
            ? check with { CompletedBy = earlier.CompletedBy, CompletedAt = earlier.CompletedAt,
                ActualAt = earlier.ActualAt, Evidence = earlier.Evidence }
            : check).Concat(completed.Values.Where(c => !current.Any(n => n.Code == c.Code))).ToArray();
    }

    public static string Fingerprint(OperationsCase operation, Guid snapshotId)
    {
        var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        var facts = new JsonObject();
        foreach (var field in RouteFields) facts[field] = opening[field]?.DeepClone();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {
            operation.SourceQuoteId,operation.SourceQuoteOptionId,operation.CompanyId,operation.ModalityCode,
            operation.OriginCountryCode,operation.DestinationCountryCode,snapshotId,facts
        }))));
    }
    public static bool MatchesAcceptedRoute(OperationsCase operation, QuotedRoutingScope commercial,
        IReadOnlyDictionary<Guid,OperationsItineraryPolicy.Location> locations)
    {
        var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        var shipment = OperationsOriginRouting.RoutingModality(operation.ModalityCode,opening["shipmentType"]?.ToString());
        var quoted = commercial.TransportType == "AIR" ? "AIR" : OperationsOriginRouting.RoutingModality(commercial.ShipmentMode);
        if (shipment != quoted) return false;
        var transport = opening["transportType"]?.ToString()?.Trim().ToUpperInvariant();
        if (transport is ("MARITIME" or "AIR" or "ROAD") && transport != commercial.TransportType) return false;
        var term = opening["incoterm"]?.ToString()?.Trim().ToUpperInvariant();
        if (term is {Length:3} && commercial.Incoterm is not null && term != commercial.Incoterm.ToUpperInvariant()) return false;
        var roles = new[] { ("pol",commercial.Pol),("poe",commercial.Poe),("pod",commercial.Pod ?? commercial.Poe) };
        foreach (var (role,point) in roles)
        {
            if (!locations.TryGetValue(point.Id,out var verified)) return false;
            if (Guid.TryParse(opening[role+"CatalogId"]?.ToString(),out var actual) &&
                actual != point.Id && actual != (verified.CanonicalId ?? verified.Id)) return false;
            var country = role == "pol" ? operation.OriginCountryCode : role == "pod" ? operation.DestinationCountryCode : null;
            if (country is not null && country != verified.CountryCode) return false;
        }
        return true;
    }
    public static RoutingExecutionCheck[] Checklist(DynamicRoutingStage stage, QuotedRoutingScope commercial,
        IEnumerable<OperationsChecklistPolicy.Service> services)
    {
        var data = new JsonObject { ["shipmentType"] = stage.Shipment, ["transportType"] = stage.Transport,
            ["incoterm"] = commercial.Pickup ? commercial.Incoterm : null };
        var selected = services.Where(s => commercial.Pickup || !OperationsOpeningDraftPolicy.IsPickupService(s.Code,s.Name)).ToArray();
        var department = stage.Kind == "ORIGIN" ? "COORDINACION_ORIGEN" :
            stage.Kind is "TRANSIT" or "REGIONAL" ? "TRANSITO" : OperationsItineraryPolicy.DestinationDepartment(stage.Country);
        var rules = OperationsChecklistPolicy.Rules(department,stage.Shipment ?? commercial.ShipmentMode,
            stage.Country,data.ToJsonString(),selected,commercial.Pol.Country,[stage.Transport],stage.TeamName)
            .Where(r => r.Code != "TRANSIT_2027_DESTINATION_HANDOVER" && !OperationsChecklistPolicy.IsRetiredRule(r.Code))
            .Select(r => new RoutingExecutionCheck(r.Code,r.Title,OperationsChecklistPolicy.IsBlockingRule(r.Code),
                false,r.Code == "ORIGIN_DEPARTURE")).ToList();
        if (stage.Kind is "TRANSIT" or "REGIONAL")
        {
            if (!rules.Any(r => r.Code == "TRANSIT_TRACKING"))
                rules.Add(new("TRANSIT_TRACKING","Verificar seguimiento y novedades del tránsito",true,false,false));
            rules.Add(new("ROUTE_ARRIVAL","Confirmar arribo efectivo del tramo",true,false,true));
        }
        if (stage.Kind is "HUB" or "DESTINATION")
            rules.Add(new("ROUTE_LOCAL_EXECUTION",stage.Kind == "HUB" ? "Confirmar operación contratada y condiciones de conexión" :
                "Confirmar atención operativa contratada en destino",true,false,false));
        rules.Add(new(Handoff,"Completar etapa y avanzar al siguiente responsable",false,true,false));
        return rules.DistinctBy(r => r.Code).ToArray();
    }
    public static string[] Pending(IEnumerable<RoutingExecutionCheck> checks) =>
        checks.Where(c => c.Blocking && !c.TransitionOnly && c.CompletedBy is null).Select(c => c.Code).ToArray();
    public static bool PrefixPreserved(IEnumerable<OperationsRoutingExecutionStage> current, DynamicRoutingPlan proposal)
    {
        // Never discard a completed or activated instance, its owner, or its checklist evidence.
        var prefix = current.Where(s => s.State is "COMPLETED" or "READY").OrderBy(s => s.Sequence).ToArray();
        return prefix.All(s => {
            var old = JsonSerializer.Deserialize<DynamicRoutingStage>(s.PlanJson);
            return old is not null && proposal.Stages.Any(p => p.Sequence == s.Sequence && p.Id == s.PlanStageId &&
                p.TeamId == s.TeamId && p.Kind == s.Kind && p.Department == s.Department && p.Transport == old.Transport &&
                p.Shipment == old.Shipment && p.LocationId == old.LocationId && p.HubServiceLineId == old.HubServiceLineId);
        });
    }
}
