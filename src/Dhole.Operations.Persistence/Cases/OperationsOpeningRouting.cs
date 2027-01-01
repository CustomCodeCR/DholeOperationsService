using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

public static class OperationsOpeningRouting
{
    public static async Task<OpeningRoutingPlan> ResolveAsync(OperationsDbContext db, OperationsCase operation,
        Func<Guid[], OperationsItineraryPolicy.RouteAnchor[], CancellationToken,
            Task<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?>> resolveLocations,
        CancellationToken ct, bool draft = false, bool historical = false,
        Func<CancellationToken, string?[], Task<IReadOnlyDictionary<string, string>>>? resolveIncoterms = null,
        RoutingInput? proposed = null, OperationsItineraryLeg[]? visibleItinerary = null,
        string? previousOpening = null, string? previousTransport = null, bool modifiedServices = false, bool preserveAcceptedScope = false)
    {
        OpeningRoutingPlan Pending(string reason) => new(new(operation.Id, operation.Version, [], [], [reason]), null, [], Guid.Empty);
        string? locationError = null;
        async Task<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?> ResolveLocations(
            Guid[] ids, OperationsItineraryPolicy.RouteAnchor[] anchors)
        {
            try { return await resolveLocations(ids, anchors, ct); }
            catch (OperationsRouteLocationException ex) { locationError = ex.Message; return null; }
        }

        static string? Terminal(string? transport, string role) => role.Equals("POD", StringComparison.OrdinalIgnoreCase)
            ? "SD" : transport switch { "AIR" => "APT", "MARITIME" => "CY", "ROAD" => "SD", _ => null };

        var snapshot = await OperationsRoutingExecutionStore.ReadCurrentSnapshotAsync(db, operation, ct);
        var commercialSnapshot = modifiedServices && snapshot is not null
            ? await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct) : snapshot;
        var accepted = OperationsCommercialRoutingScope.ReadAcceptedSnapshot(commercialSnapshot?.SnapshotJson).Commercial;
        var useHistorical = historical && accepted is null && operation.ApertureType != "MANUAL";
        if (operation.ApertureType != "MANUAL" && accepted is null && !useHistorical) return Pending("ACCEPTED_SCOPE_UNRESOLVED");
        var rows = draft
            ? ReadSelections(operation.OpeningDataJson)
            : await db.CaseServiceLines.AsNoTracking().Where(s => s.CaseId == operation.Id &&
                s.ReviewStatus != OperationsQuoteComparison.QuoteRemovalResolved && (!s.RequiresPricingReview ||
                s.ReviewStatus == "RESOLVED_NO_PRICE_CHANGE" || s.ReviewStatus == "RESOLVED_MODIFIED")).ToArrayAsync(ct);
        var services = rows.Select(s => new OperationsChecklistPolicy.Service(s.ServiceCode, s.ServiceName)).ToArray();
        var facts = operation;
        var manualOpening = operation.ApertureType == "MANUAL" && commercialSnapshot is not null && accepted is null
            ? OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson)) : null;
        var directManualQuote = manualOpening is not null && OperationsCommercialRoutingScope.CanInheritPod(operation.ModalityCode,
            manualOpening["shipmentType"]?.ToString(), manualOpening["transportType"]?.ToString());
        var historicalCosts = useHistorical || directManualQuote
            ? OperationsCommercialSnapshotReader.Costs(commercialSnapshot?.SnapshotJson ?? "{}", false)
                .Select(c => c.CostDetailType).OfType<string>().Distinct().ToArray()
            : null;
        if (useHistorical)
        {
            if (snapshot is null && !await db.CaseStages.AnyAsync(s => s.CaseId == operation.Id &&
                s.DepartmentCode == "APERTURAS" && s.Status == "COMPLETED", ct))
                return Pending("ACCEPTED_QUOTE_OR_COMPLETED_OPENING_MISSING");
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            var quote = OperationsCargoMeasurements.Parse(snapshot?.SnapshotJson ?? "{}");
            void Fill(string name, JsonNode? node)
            {
                if (string.IsNullOrWhiteSpace(opening[name]?.ToString()) && !string.IsNullOrWhiteSpace(node?.ToString()))
                    opening[name] = node!.DeepClone();
            }
            Fill("incoterm", quote["incoterm"]);
            if (string.Equals(opening["incoterm"]?.ToString().Trim(), quote["incoterm"]?.ToString().Trim(), StringComparison.OrdinalIgnoreCase))
                Fill("incotermName", quote["incotermName"]);
            Fill("operationDirection", quote["operationType"]);
            if (snapshot is not null)
            {
                var quotedShipment = quote["shipmentMode"]?.ToString();
                Fill("shipmentType", quote["shipmentMode"]);
                if (!string.IsNullOrWhiteSpace(quotedShipment))
                    Fill("transportType", JsonValue.Create(OperationsOriginTransport.Normalize(
                        OperationsOriginTransport.QuotedTransport(System.Text.Json.JsonSerializer.SerializeToElement(quote)), quotedShipment)));
            }
            if (quote["route"] is JsonObject quotedRoute)
            {
                Fill("entryCountryCode", quotedRoute["entryCountryCode"]);
                foreach (var role in new[] { "pol", "poe", "pod" })
                {
                    // A registered name may correspond to an edited terminal. Resolve it in Config.
                    if (string.IsNullOrWhiteSpace(opening[role]?.ToString()) || string.Equals(opening[role]?.ToString(),
                        quotedRoute[role + "Name"]?.ToString(), StringComparison.OrdinalIgnoreCase))
                    {
                        Fill(role + "CatalogId", quotedRoute[role + "Id"]);
                        Fill(role + "CatalogCode", quotedRoute[role + "Code"]);
                    }
                    Fill(role, quotedRoute[role + "Name"]);
                }
            }
            if (previousOpening is null && !modifiedServices &&
                await db.CaseServiceLines.AnyAsync(s => s.CaseId == operation.Id && s.RequiresPricingReview, ct))
                return Pending("CONTRACTED_SERVICE_PENDING_PRICING_REVIEW");
            if ((quote["services"] ?? opening["services"]) is JsonArray quoted)
            {
                var fromQuote = quoted.OfType<JsonObject>().Select(s => new OperationsChecklistPolicy.Service(
                    s["serviceCode"]?.ToString() ?? "", (s["serviceName"] ?? s["name"])?.ToString() ?? "")).ToArray();
                if (fromQuote.Length != quoted.Count || fromQuote.Any(s => string.IsNullOrWhiteSpace(s.Code) || string.IsNullOrWhiteSpace(s.Name)))
                    return Pending("ACCEPTED_SERVICE_CODE_OR_NAME_MISSING");
                services = services.Concat(fromQuote.Where(s => !services.Any(r => string.Equals(r.Code, s.Code,
                    StringComparison.OrdinalIgnoreCase)))).ToArray();
            }
            else if (rows.Length == 0) return Pending("ACCEPTED_SERVICE_LIST_AND_APPROVED_SERVICE_LINES_MISSING");
            facts = new OperationsCase { Id = operation.Id, ModalityCode = operation.ModalityCode,
                OriginCountryCode = operation.OriginCountryCode, DestinationCountryCode = operation.DestinationCountryCode,
                OpeningDataJson = opening.ToJsonString() };
        }
        var registeredLegs = visibleItinerary ?? await db.ItineraryLegs.AsNoTracking()
            .Where(l => l.CaseId == operation.Id && l.Status != "CANCELLED").OrderBy(l => l.Sequence).ToArrayAsync(ct);
        DynamicRoutingPlan? prior = null;
        if (!draft)
        {
            var saved = await db.RoutingExecutions.AsNoTracking().Where(r => r.CaseId == operation.Id)
                .Select(r => r.PlanJson).SingleOrDefaultAsync(ct);
            if (saved is not null) prior = JsonSerializer.Deserialize<DynamicRoutingPlan>(saved);
        }
        var input = proposed ?? prior?.Input;
        if (previousOpening is not null && input is not null)
        {
            var before = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(previousOpening));
            var after = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            Guid? Point(JsonObject data, string role) => Guid.TryParse(data[role + "CatalogId"]?.ToString(), out var id) ? id : null;
            var replacements = new Dictionary<Guid, Guid>();
            foreach (var role in new[] { "pol", "poe", "pod" })
            {
                var old = Point(before, role);
                var next = Point(after, role);
                if (role == "pod" && next is null && OperationsCommercialRoutingScope.CanInheritPod(operation.ModalityCode,
                    after["shipmentType"]?.ToString(), after["transportType"]?.ToString()) &&
                    !OperationsCommercialRoutingScope.HasPod(after["pod"]?.ToString(), after["podCatalogCode"]?.ToString(), null))
                    next = Point(after, "poe");
                if (old is not Guid from || next is not Guid to || from == to) continue;
                if (replacements.TryGetValue(from, out var alternative) && alternative != to)
                    return Pending("ROUTING_ITINERARY_ANCHOR_CONFLICT");
                replacements[from] = to;
            }
            var transport = OperationsOriginTransport.Normalize(after["transportType"]?.ToString(), operation.ModalityCode);
            var shipment = after["shipmentType"]?.ToString();
            var previousShipment = before["shipmentType"]?.ToString();
            var origin = Point(before, "pol");
            input = input with { Legs = input.Legs.Select(leg =>
            {
                var main = leg.FromLocationId == origin && leg.Transport == previousTransport;
                var switchTransport = main && previousTransport != transport && transport is ("MARITIME" or "AIR" or "ROAD");
                return leg with { FromLocationId = replacements.GetValueOrDefault(leg.FromLocationId, leg.FromLocationId),
                    ToLocationId = replacements.GetValueOrDefault(leg.ToLocationId, leg.ToLocationId),
                    Transport = switchTransport ? transport : leg.Transport,
                    Shipment = switchTransport || main && shipment != previousShipment && leg.Shipment == previousShipment
                        ? null : leg.Shipment };
            }).ToArray() };
        }
        bool SameLeg(OperationsItineraryLeg registered, RoutingInputLeg leg, int index) =>
            registered.Id == leg.Id && registered.FromLocationId == leg.FromLocationId && registered.ToLocationId == leg.ToLocationId &&
            registered.TransportCode == leg.Transport && registered.DestinationKind == leg.DestinationKind &&
            registered.DestinationServiceLineId == leg.ServiceLineId && registered.Sequence == index + 1;
        if (input is not null && registeredLegs.Any(registered =>
            (registered.Status != "DRAFT" || registered.ActualDepartureAtUtc.HasValue || registered.ActualArrivalAtUtc.HasValue ||
                registered.DestinationExecutionJson is not null || registered.DestinationDraftJson is not null) &&
            !input.Legs.Where((leg, index) => SameLeg(registered, leg, index)).Any()))
            return Pending("ROUTING_EXECUTED_PREFIX_IMMUTABLE");
        var legs = input is null ? registeredLegs : input.Legs.Select((leg, index) =>
            registeredLegs.SingleOrDefault(l => SameLeg(l, leg, index)) ?? new OperationsItineraryLeg
            {
                Id = leg.Id, CaseId = operation.Id, Sequence = index + 1, FromLocationId = leg.FromLocationId,
                ToLocationId = leg.ToLocationId, TransportCode = leg.Transport,
                DestinationKind = leg.DestinationKind, DestinationServiceLineId = leg.ServiceLineId
            }).ToArray();
        var firstLeg = legs.FirstOrDefault();
        var explicitShipment = input?.Legs.FirstOrDefault()?.Shipment;
        var itineraryMode = firstLeg is null ? null : explicitShipment ??
            (firstLeg.TransportCode == "AIR" ? "AIR" : null);
        string? verifiedTerm = null;
        IReadOnlyDictionary<string, Guid>? verifiedIds = null;
        var resolved = OperationsCommercialRoutingScope.FromOpening(facts, services, accepted, historicalCosts: historicalCosts,
            itineraryMode: itineraryMode, itineraryTransport: firstLeg?.TransportCode, modification: previousOpening is not null || modifiedServices);
        if (resolveIncoterms is not null && (resolved.Commercial is null || resolved.ReviewReasons.Contains("INCOTERM_UNRESOLVED")))
        {
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(facts.OpeningDataJson));
            var values = await resolveIncoterms(ct, [opening.ToJsonString()]);
            var matches = new[] { "incoterm", "incotermId", "incotermCode", "incotermCatalogCode" }
                .Select(k => values.GetValueOrDefault(opening[k]?.ToString().Trim() ?? "")).OfType<string>().Distinct().ToArray();
            if (matches is [var term])
            {
                verifiedTerm = term;
                resolved = OperationsCommercialRoutingScope.FromOpening(facts, services, accepted,
                    historicalCosts: historicalCosts, verifiedTerm: verifiedTerm,
                    itineraryMode: itineraryMode, itineraryTransport: firstLeg?.TransportCode, modification: previousOpening is not null || modifiedServices);
            }
        }
        if (resolved.Commercial is null && resolved.ReviewReasons.Contains("INVALID_COMMERCIAL_SCOPE"))
        {
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(facts.OpeningDataJson));
            var transport = firstLeg?.TransportCode ?? OperationsOriginTransport.Normalize(opening["transportType"]?.ToString(),
                opening["shipmentType"]?.ToString() ?? operation.ModalityCode);
            var missing = new[] { ("pol", operation.OriginCountryCode), ("poe", opening["entryCountryCode"]?.ToString()),
                    ("pod", operation.DestinationCountryCode) }
                .Where(point => (!string.IsNullOrWhiteSpace(opening[point.Item1]?.ToString()) ||
                    !string.IsNullOrWhiteSpace(opening[point.Item1 + "CatalogCode"]?.ToString())) &&
                    (!Guid.TryParse(opening[point.Item1 + "CatalogId"]?.ToString(), out var id) || id == Guid.Empty))
                .Select(point => new OperationsItineraryPolicy.RouteAnchor(Guid.NewGuid(), point.Item1.ToUpperInvariant(),
                    opening[point.Item1]?.ToString().Trim() ?? opening[point.Item1 + "CatalogCode"]!.ToString(),
                    OperationsOriginRouting.Country(point.Item2, null) ?? point.Item2, opening[point.Item1 + "CatalogCode"]?.ToString(),
                    Terminal(transport, point.Item1))).ToArray();
            if (missing.Length > 0)
            {
                var verified = await ResolveLocations(missing.Select(m => m.Id).ToArray(), missing);
                if (verified is null) return Pending(locationError ?? "LOCATION_CATALOG_UNAVAILABLE");
                var unresolved = missing.Where(m => verified.GetValueOrDefault(m.Id)?.CanonicalId is null).ToArray();
                if (unresolved.Length > 0)
                    return Pending("LOCATION_NOT_FOUND:" + string.Join(",", unresolved.Select(m => m.Role)));
                verifiedIds = missing.ToDictionary(m => m.Role.ToLowerInvariant(), m => verified[m.Id].CanonicalId!.Value);
                resolved = OperationsCommercialRoutingScope.FromOpening(facts, services, accepted,
                    verifiedIds, historicalCosts, verifiedTerm,
                    itineraryMode, firstLeg?.TransportCode, modification: previousOpening is not null || modifiedServices);
            }
        }
        if (resolved.Commercial is not { } scope)
        {
            var fields = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(facts.OpeningDataJson));
            var missing = resolved.ReviewReasons.Contains("INVALID_COMMERCIAL_SCOPE")
                ? new[] { "pol", "poe" }.Where(r => string.IsNullOrWhiteSpace(fields[r]?.ToString()) &&
                    string.IsNullOrWhiteSpace(fields[r + "CatalogCode"]?.ToString()) &&
                    (!Guid.TryParse(fields[r + "CatalogId"]?.ToString(), out var id) || id == Guid.Empty))
                    .Select(r => r.ToUpperInvariant()).ToArray()
                : [];
            return Pending(missing.Length > 0 ? "ROUTE_LOCATION_MISSING:" + string.Join(",", missing) : resolved.ReviewReasons[0]);
        }
        var anchors = new[] { (scope.Pol, "POL"), (scope.Poe, "POE"), (scope.Pod ?? scope.Poe, "POD") }
            .DistinctBy(x => x.Item1.Id)
            .Select(x => new OperationsItineraryPolicy.RouteAnchor(x.Item1.Id, x.Item2, x.Item1.Name,
                OperationsOriginRouting.Country(x.Item1.Country, null) ?? x.Item1.Country, x.Item1.Code, Terminal(scope.TransportType, x.Item2))).ToArray();
        var ids = anchors.Select(a => a.Id).Concat(legs.SelectMany(l => new[] { l.FromLocationId, l.ToLocationId })).Distinct().ToArray();
        var locations = await ResolveLocations(ids, anchors);
        if (locations is null) return Pending(locationError ?? "LOCATION_CATALOG_UNAVAILABLE");
        RoutingScopePoint Verified(RoutingScopePoint point) => locations.TryGetValue(point.Id, out var location)
            ? point with { Country = location.CountryCode, Name = location.Label } : point;
        if (OperationsCommercialRoutingScope.CanInheritPod(operation.ModalityCode, scope.ShipmentMode, scope.TransportType))
        {
            var verifiedScope = OperationsCommercialRoutingScope.FromOpening(facts, services, accepted,
                verifiedIds, historicalCosts, verifiedTerm, itineraryMode, firstLeg?.TransportCode,
                previousOpening is not null || modifiedServices, verifiedPoints: locations);
            if (verifiedScope.Commercial is { } confirmed) scope = confirmed;
        }
        else
            scope = scope with { Pol = Verified(scope.Pol), Poe = Verified(scope.Poe), Pod = scope.Pod is { } pod ? Verified(pod) : null };
        // An equivalent POL correction retains accepted services when the remaining verified scope still matches.
        bool Matches(RoutingScopePoint point, RoutingScopePoint acceptedPoint) =>
            (locations.GetValueOrDefault(point.Id)?.CanonicalId ?? point.Id) ==
            (locations.GetValueOrDefault(acceptedPoint.Id)?.CanonicalId ?? acceptedPoint.Id);
        if (preserveAcceptedScope && !modifiedServices && accepted is not null &&
            OperationsOriginRouting.Country(accepted.Pol.Country, null) == scope.Pol.Country &&
            Matches(scope.Poe, accepted.Poe) && Matches(scope.Pod ?? scope.Poe, accepted.Pod ?? accepted.Poe) &&
            scope.Incoterm == accepted.Incoterm && scope.OperationType.Equals(accepted.OperationType, StringComparison.OrdinalIgnoreCase) &&
            scope.ShipmentMode == accepted.ShipmentMode && scope.TransportType == accepted.TransportType)
            scope = scope with { Origin = scope.Origin || accepted.Origin, Destination = scope.Destination || accepted.Destination,
                Pickup = scope.Pickup || accepted.Pickup, Delivery = scope.Delivery || accepted.Delivery, Inland = scope.Inland || accepted.Inland };
        var teams = await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId && t.IsActive).ToArrayAsync(ct);
        var teamIds = teams.Select(t => t.Id).ToArray();
        var rules = await db.AssignmentRules.AsNoTracking().Where(r => teamIds.Contains(r.TeamId) && r.IsActive).ToArrayAsync(ct);
        var shipments = input?.Legs.Where(l => l.Shipment is not null).ToDictionary(l => l.Id, l => l.Shipment!);
        var plan = OperationsDynamicRoutingPlan.Build(operation, OperationsCommercialRoutingScope.Resolve(scope, operation.ModalityCode),
            legs, locations, teams, rules, rows.Select(s => s.Id).ToHashSet(), shipments,
            input?.EntryHubServiceLineId, opening: true) with { Input = input };
        // An attested POL correction changes the location while retaining the operational stage and its evidence.
        if (prior?.Stages.FirstOrDefault(s => s.Kind == "ORIGIN") is { LocationRole: "POL" } existingOrigin &&
            plan.Stages.FirstOrDefault(s => s.Kind == "ORIGIN") is { LocationRole: "POL" } plannedOrigin &&
            existingOrigin.LocationId == plannedOrigin.LocationId && existingOrigin.Id != plannedOrigin.Id)
        {
            var correction = JsonSerializer.Serialize(new { id = scope.Pol.Id });
            if (await db.RoutingExecutionStages.AnyAsync(stage => stage.CaseId == operation.Id &&
                stage.PlanStageId == existingOrigin.Id && (stage.Status == "READY" || stage.Status == "IN_PROGRESS" || stage.Status == "COMPLETED") &&
                db.CaseAuditEntries.Any(a => a.CaseId == operation.Id && a.CaseStageId == stage.Id &&
                    a.ActionCode == OperationsPolCorrection.AuditAction && a.AfterJson != null &&
                    EF.Functions.JsonContains(a.AfterJson, correction)), ct))
            {
                plan = plan with { Stages = plan.Stages.Select(stage => stage.Id == plannedOrigin.Id
                    ? stage with { Id = existingOrigin.Id }
                    : stage.PreviousStageId == plannedOrigin.Id ? stage with { PreviousStageId = existingOrigin.Id } : stage).ToArray() };
            }
        }
        return new(plan, scope, services, snapshot?.Id ?? Guid.Empty) { VerifiedLocations = historical ? locations : null };
    }

    private static OperationsCaseServiceLine[] ReadSelections(string json)
    {
        var opening = OperationsCargoMeasurements.Parse(json);
        if (opening["serviceSelections"] is not JsonArray selections) return [];
        return selections.OfType<JsonObject>().Where(s => s["code"] is JsonValue && s["label"] is JsonValue)
            .Select(s => new OperationsCaseServiceLine { ServiceCode = s["code"]!.ToString(), ServiceName = s["label"]!.ToString() }).ToArray();
    }
}
