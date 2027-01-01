using System.Security.Cryptography;
using System.Text;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

public sealed record DynamicRoutingStage(Guid Id, int Sequence, string Kind, Guid LocationId, string LocationLabel, string Country,
    Guid? LegId, string Transport, string? Shipment, string Department, Guid? TeamId, string? TeamName,
    string State, DateTimeOffset? PlannedStart, DateTimeOffset? PlannedEnd, DateTimeOffset? ActualStart,
    DateTimeOffset? ActualEnd, Guid? PreviousStageId, bool RequiresTeamTransfer, Guid? HubServiceLineId)
{
    public string? LocationRole { get; init; }
    public DateTimeOffset? EstimatedStart { get; init; }
    public DateTimeOffset? EstimatedEnd { get; init; }
    public short? EstimatedStartOffsetMinutes { get; init; }
    public short? EstimatedEndOffsetMinutes { get; init; }
}
public sealed record DynamicRoutingSegment(Guid Id, int Sequence, Guid FromLocationId, Guid ToLocationId,
    string FromCountry, string ToCountry, string Transport, string? Shipment, bool Provisional);
public sealed record RoutingInputLeg(Guid Id, Guid FromLocationId, Guid ToLocationId, string Transport,
    string DestinationKind, Guid? ServiceLineId, string? Shipment);
public sealed record RoutingInput(RoutingInputLeg[] Legs, Guid? EntryHubServiceLineId);

public sealed record DynamicRoutingPlan(Guid CaseId, long CaseVersion, DynamicRoutingStage[] Stages,
    Guid[] ParticipatingTeamIds, string[] ReviewReasons)
{
    public bool RequiresReview => ReviewReasons.Length != 0;
    public DynamicRoutingSegment[] Segments { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? NormalizedPodId { get; init; }
    public RoutingInput? Input { get; init; }
    public string[] OpeningWarnings { get; init; } = [];

    public DynamicRoutingPlan ForInitialTransfer() => ForPlanning();

    public DynamicRoutingPlan ForPlanning()
    {
        var warnings = ReviewReasons.Where(reason => reason is "SERVICE_LOCATION_UNRESOLVED" or "ONWARD_SCOPE_UNRESOLVED" or "ONWARD_PHYSICAL_ROUTE_REQUIRED").ToArray();
        if (warnings.Length == 0) return this;
        return this with { ReviewReasons = ReviewReasons.Except(warnings).ToArray(), OpeningWarnings = OpeningWarnings.Concat(warnings).Distinct().ToArray() };
    }
}

/// <summary>Read-only physical plan. Stage identity is instance-based, never the legacy department key.</summary>
public static class OperationsDynamicRoutingPlan
{
    public const string Transversal = "TRANSVERSAL";
    private const string Origin = "COORDINACION_ORIGEN";
    public static DynamicRoutingPlan Build(OperationsCase operation, ResolvedRoutingScope resolved,
        IReadOnlyList<OperationsItineraryLeg> itinerary, IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location> locations,
        IReadOnlyCollection<OperationsTeam> teams, IReadOnlyCollection<OperationsAssignmentRule> rules,
        IReadOnlySet<Guid> approvedServices, IReadOnlyDictionary<Guid, string>? legShipments = null, Guid? entryHubServiceLineId = null,
        bool opening = false)
    {
        var stages = new List<DynamicRoutingStage>();
        var segments = new List<DynamicRoutingSegment>();
        var review = new List<string>();
        Guid? normalizedPodId = null;
        DynamicRoutingPlan Result() => new(operation.Id, operation.Version, stages.ToArray(),
            stages.Where(s => s.TeamId.HasValue).Select(s => s.TeamId!.Value).Distinct().ToArray(), review.Distinct().ToArray()) { Segments = segments.ToArray(), NormalizedPodId = normalizedPodId };
        DynamicRoutingPlan Invalid(string reason) { review.Add(reason); stages.Clear(); segments.Clear(); return Result(); }
        if (resolved.Commercial is not { } scope) { review.AddRange(resolved.ReviewReasons); return Result(); }
        review.AddRange(scope.ReviewReasons);
        var commercialMode = scope.TransportType == "AIR" ? "AIR" : OperationsOriginRouting.RoutingModality(scope.ShipmentMode);
        if (commercialMode is not ("FCL" or "LCL" or "AIR" or "FTL" or "LTL")) return Invalid("UNSUPPORTED_SHIPMENT");
        if (!locations.TryGetValue(scope.Pol.Id, out var pol)) return Invalid("LOCATION_UNVERIFIED:POL");
        if (!locations.TryGetValue(scope.Poe.Id, out var poe)) return Invalid("LOCATION_UNVERIFIED:POE");
        if (!locations.TryGetValue(scope.Pod?.Id ?? scope.Poe.Id, out var pod)) return Invalid("LOCATION_UNVERIFIED:POD");
        static Guid Canonical(OperationsItineraryPolicy.Location p) => p.CanonicalId ?? p.Id;
        static bool Same(OperationsItineraryPolicy.Location a, OperationsItineraryPolicy.Location b) => Canonical(a) == Canonical(b);
        var directModality = OperationsCommercialRoutingScope.CanInheritPod(operation.ModalityCode, scope.ShipmentMode, scope.TransportType);
        if (directModality) normalizedPodId = Canonical(pod);
        var hubCountries = OperationsItineraryPolicy.StandardHubCountries(commercialMode, pol.CountryCode, poe.CountryCode, pod.CountryCode);
        var legs = itinerary.OrderBy(l => l.Sequence).ToArray();
        var regionalCorridor = opening && commercialMode == "LCL" &&
            scope is { TransportType: "MARITIME", Incoterm: "FOB", OperationType: "IMPORT" or "TRANSITDOMESTIC" } &&
            pol.CountryCode != "PA" && poe.CountryCode == "PA" && OperationsDestinationCommonPolicy.RegionalCountry(pod.CountryCode);
        var verifiedRegionalCorridor = regionalCorridor && hubCountries is { Length: 4 } &&
            legs.Select(l => locations.GetValueOrDefault(l.ToLocationId)?.CountryCode).SequenceEqual(hubCountries.Skip(1)) &&
            legs.Select(l => l.TransportCode).SequenceEqual(new[] { "MARITIME", "ROAD", "ROAD" }) &&
            locations.TryGetValue(legs[0].ToLocationId, out var corridorEntry) && Same(corridorEntry, poe) &&
            locations.TryGetValue(legs[^1].ToLocationId, out var corridorDestination) && Same(corridorDestination, pod);
        // Establish ownership through POE while the actual onward itinerary is pending.
        var provisionalRegionalHandoff = regionalCorridor && scope.OperationType == "IMPORT" &&
            (legs.Length == 0 || legs is [{ TransportCode: "MARITIME" } mainLeg] &&
                locations.TryGetValue(mainLeg.ToLocationId, out var entry) && Same(entry, poe));
        var standardHub = opening && !Same(poe, pod) && poe.CountryCode != pod.CountryCode && hubCountries is { Length: >= 3 };
        // The standard FOB corridor establishes operational responsibility, independently of contracted delivery.
        var operationalHub = verifiedRegionalCorridor || provisionalRegionalHandoff || standardHub && scope is
            { TransportType: "MARITIME", Incoterm: "FOB", OperationType: "IMPORT" } &&
            poe.CountryCode == "PA" && (pod.CountryCode == "CR" ||
                commercialMode == "FCL" && OperationsDestinationCommonPolicy.RegionalCountry(pod.CountryCode));
        var tracksMainLeg = scope.TracksTransit || operationalHub;
        var trackedHub = standardHub && scope.TracksTransit && !scope.International;
        var externalCif = scope.ExternalCifImport && (scope.Destination || trackedHub);
        var direct = directModality && poe.CountryCode == pod.CountryCode && itinerary.Count <= 1 &&
            itinerary.All(leg => leg.TransportCode == scope.TransportType &&
                locations.TryGetValue(leg.ToLocationId, out var entry) && Same(entry, poe));
        var directRoad = direct && scope.TransportType == "ROAD";
        var verifiedDirectDelivery = direct && scope.Delivery && itinerary is [{ TransportCode: "ROAD", DestinationKind: "NONE" or "FINAL" } delivery] &&
            locations.TryGetValue(delivery.FromLocationId, out var deliveryFrom) && Same(deliveryFrom, pol) &&
            locations.TryGetValue(delivery.ToLocationId, out var deliveryTo) && Same(deliveryTo, pod);
        var regionalDirect = directRoad &&
            OperationsOriginRouting.IsRegionalRoad(commercialMode, pol.CountryCode, pod.CountryCode) &&
            (scope.TracksTransit || verifiedDirectDelivery);
        var verifiedOnward = legs.Length != 0 && locations.TryGetValue(legs[^1].ToLocationId, out var lastPoint) &&
            Same(lastPoint, pod) && (scope.Inland || legs.Any(l => l.DestinationKind == "ENTRY_TRANSFER" &&
                l.DestinationServiceLineId is Guid service && approvedServices.Contains(service)));
        var localFclArrival = commercialMode == "FCL" && scope.TransportType == "MARITIME" &&
            scope.International && pol.CountryCode != "CR" && poe.CountryCode == "CR" && pod.CountryCode == "CR";
        // A local destination can work from the port arrival before delivery is planned.
        var awaitsLocalDelivery = localFclArrival && (legs.Length == 0 ||
            locations.TryGetValue(legs[^1].ToLocationId, out var end) && Same(end, poe));
        var onward = !awaitsLocalDelivery && (scope.Delivery && scope.Inland || trackedHub || verifiedOnward || operationalHub) && !Same(poe, pod);
        if (!Same(poe,pod) && !onward && poe.CountryCode != pod.CountryCode) review.Add("ONWARD_SCOPE_UNRESOLVED");
        var localDelivery = OperationsPanamaHandoffPolicy.LocalDelivery(legs);
        var persistedLocalDestination = poe.CountryCode == pod.CountryCode && (scope.Destination || scope.TracksTransit && localDelivery is not null) &&
            legs.LastOrDefault() is { DestinationKind: "FINAL" } storedFinal &&
            locations.TryGetValue(storedFinal.ToLocationId, out var localFinal) && Same(localFinal, pod);
        var final = onward || persistedLocalDestination ? pod : poe;
        var destination = scope.Destination && poe.CountryCode == pod.CountryCode ? pod : final;
        var contractedEntryHub = onward && poe.CountryCode != pod.CountryCode && (standardHub || scope.Delivery && scope.Inland);
        if (legs.Length > 100 || legs.Any(l => l.Id == Guid.Empty || l.CaseId != operation.Id) ||
            legs.Select(l => l.Id).Distinct().Count() != legs.Length ||
            legs.Select(l => l.Sequence).Distinct().Count() != legs.Length) return Invalid("INVALID_LEG_IDENTITY");
        var synthetic = false;
        if (legs.Length == 0 && standardHub && hubCountries is { Length: 3 } && onward &&
            (tracksMainLeg || !scope.Origin) && !Same(pol, poe) &&
            OperationsItineraryPolicy.Compatible(scope.TransportType, pol.TerminalType, poe.TerminalType) &&
            OperationsItineraryPolicy.Compatible("ROAD", poe.TerminalType, pod.TerminalType))
        {
            legs = [
                new() { Id = Stable(operation.Id, "MAIN", Canonical(pol), Canonical(poe)), CaseId = operation.Id,
                    Sequence = 1, FromLocationId = pol.Id, ToLocationId = poe.Id, TransportCode = scope.TransportType },
                new() { Id = Stable(operation.Id, "ONWARD", Canonical(poe), Canonical(pod)), CaseId = operation.Id,
                    Sequence = 2, FromLocationId = poe.Id, ToLocationId = pod.Id, TransportCode = "ROAD" }
            ];
        }
        if (legs is [var main] && standardHub && hubCountries is { Length: 3 } && onward &&
            (main.DestinationKind == "NONE" && main.DestinationStageId is null ||
             main.DestinationKind == "ENTRY_TRANSFER" && main.DestinationServiceLineId is Guid hubService && approvedServices.Contains(hubService) ||
             operationalHub && main.DestinationKind == "FINAL" && main.Status == "DRAFT" &&
                main.ActualDepartureAtUtc is null && main.ActualArrivalAtUtc is null &&
                main.DestinationExecutionJson is null && main.DestinationDraftJson is null) &&
            locations.TryGetValue(main.ToLocationId, out var mainEnd) && Same(mainEnd, poe) &&
            OperationsItineraryPolicy.Compatible("ROAD", poe.TerminalType, pod.TerminalType))
        {
            // A historical draft marked the entry port as final before its verified onward leg was planned.
            var entryLeg = main.DestinationKind == "FINAL" ? new OperationsItineraryLeg
            {
                Id = main.Id, CaseId = main.CaseId, Sequence = main.Sequence, FromLocationId = main.FromLocationId,
                ToLocationId = main.ToLocationId, TransportCode = main.TransportCode,
                PlannedDepartureAtUtc = main.PlannedDepartureAtUtc, PlannedArrivalAtUtc = main.PlannedArrivalAtUtc
            } : main;
            legs = [entryLeg, new() { Id = Stable(operation.Id, "ONWARD", Canonical(poe), Canonical(pod)),
                CaseId = operation.Id, Sequence = main.Sequence + 1, FromLocationId = poe.Id,
                ToLocationId = pod.Id, TransportCode = "ROAD" }];
        }
        var showMainLeg = tracksMainLeg || verifiedDirectDelivery || opening && scope.Origin;
        if (legs.Length == 0 && showMainLeg && !Same(pol,poe) &&
            (!onward || OperationsItineraryPolicy.Compatible(scope.TransportType, pol.TerminalType, poe.TerminalType)))
        {
            synthetic = !opening;
            legs = [new() { Id = Stable(operation.Id, "MAIN", Canonical(pol), Canonical(poe)), CaseId = operation.Id,
                Sequence = 1, FromLocationId = pol.Id, ToLocationId = poe.Id, TransportCode = scope.TransportType }];
        }
        if (legs.Length == 0 && scope.TracksTransit && !Same(pol,poe)) review.Add("PHYSICAL_ROUTE_REQUIRED");
        var entryIndex = -1;
        for (var i = 0; i < legs.Length; i++)
        {
            var leg = legs[i];
            if (!locations.TryGetValue(leg.FromLocationId, out var from) || !locations.TryGetValue(leg.ToLocationId, out var to) ||
                Same(from,to) || !OperationsItineraryPolicy.Country(from.CountryCode) || !OperationsItineraryPolicy.Country(to.CountryCode))
                return Invalid("LOCATION_UNVERIFIED");
            if (!OperationsItineraryPolicy.Compatible(leg.TransportCode, from.TerminalType, to.TerminalType))
                return Invalid("TRANSPORT_LOCATION_MISMATCH");
            if (i > 0 && !Same(locations[legs[i-1].ToLocationId],from)) return Invalid("ROUTE_DISCONTINUITY");
            if (i == 0 && !Same(from,pol) && (scope.International || !Same(from,poe))) return Invalid("ROUTE_START_MISMATCH");
            if (Same(from,poe) && entryIndex < 0) entryIndex = i;
            if (Same(to,poe) && entryIndex < 0) entryIndex = i+1;
            if (leg.DestinationKind is not ("NONE" or "FINAL" or "ENTRY_TRANSFER")) return Invalid("INVALID_DESTINATION_KIND");
            if (leg.DestinationKind == "FINAL" && i != legs.Length-1) return Invalid("FINAL_NOT_LAST");
            if (leg.DestinationKind == "ENTRY_TRANSFER" && (leg.DestinationServiceLineId is not Guid service || !approvedServices.Contains(service)))
                return Invalid("HUB_SERVICE_UNVERIFIED");
        }
        if (legs.Length > 0 && entryIndex < 0) return Invalid("ITINERARY_ENTRY_MISSING:" + Canonical(poe));
        var awaitsOnwardItinerary = onward && (legs.Length == 0 ||
            Same(locations[legs[^1].ToLocationId], poe));
        if (awaitsOnwardItinerary) review.Add("ONWARD_PHYSICAL_ROUTE_REQUIRED");
        if (!awaitsOnwardItinerary && legs.Length > 0 && !Same(locations[legs[^1].ToLocationId], final))
            return Invalid("ITINERARY_FINAL_MISMATCH:" + Canonical(locations[legs[^1].ToLocationId]) + ":" + Canonical(final));
        var verifiedStandardHub = standardHub && legs.Length != 0 &&
            new[] { locations[legs[0].FromLocationId].CountryCode }.Concat(legs.Select(l => locations[l.ToLocationId].CountryCode))
                .SequenceEqual(hubCountries!);
        var configuredHubRoute = opening && onward && (entryHubServiceLineId is Guid configuredEntry && approvedServices.Contains(configuredEntry) ||
            legs.Any(l => l.DestinationKind == "ENTRY_TRANSFER" && l.DestinationServiceLineId is Guid service && approvedServices.Contains(service)));
        var transversalHub = (verifiedStandardHub || awaitsOnwardItinerary && standardHub) && poe.CountryCode == "PA" &&
            (operationalHub || commercialMode == "FCL" && scope.International);
        var explicitHubCount = legs.Count(l => l.DestinationKind == "ENTRY_TRANSFER") + (entryHubServiceLineId.HasValue ? 1 : 0);
        var transversalItinerary = verifiedRegionalCorridor || configuredHubRoute && explicitHubCount > 1;
        var eligible = teams.Where(t => t.IsActive && t.CompanyId == operation.CompanyId &&
            !OperationsOriginRouting.IsRetiredTeam(t.DepartmentCode,t.Name)).ToArray();
        static (string Department,string? Name) Local(string country) => (OperationsItineraryPolicy.DestinationDepartment(country), country switch
        { "PA" => "Operaciones Panamá", "CR" => "Operaciones Costa Rica", "GT" => "Operaciones Guatemala",
          "HN" => "Operaciones Honduras", "NI" => "Operaciones Nicaragua", "SV" => "Operaciones El Salvador",
          "CO" => "Operaciones Colombia", "CW" => "Operaciones Curazao", _ => null });
        static (string Department,string Name) Regional() => (Origin,OperationsOriginRouting.CentralAmericaTeam);
        static bool RoadRegional(string from,string to) => OperationsOriginRouting.IsRegionalRoad("FTL",from,to);
        static bool PanamaRoad(string from,string to) => OperationsOriginRouting.IsCentralAmericanRoad("FTL",from,to) && (from == "PA" || to == "PA");
        (string Department,string? Name) Ownership(string kind,string transport,string? mode,string from,string to)
        {
            if (kind == "HUB") return Local(to);
            if (transport == "ROAD")
            {
                if (RoadRegional(from,to)) return Regional();
                if (from == to && (from == "PA" || from == "CR" && kind != "ORIGIN")) return Local(from);
                if (PanamaRoad(from,to)) return Local(kind == "DESTINATION" ? to : from);
            }
            if (kind == "DESTINATION") return Local(to);
            if (kind == Transversal || kind == "TRANSIT" && transport == "MARITIME") return ("TRANSITO","Tránsito");
            if (kind == "TRANSIT" && transport == "AIR" && to == "CR") return Local("CR");
            if (kind == "ORIGIN" && transport == "AIR" && from == "US" && to == "CR" &&
                scope.OperationType.Equals("IMPORT", StringComparison.OrdinalIgnoreCase))
                return (Origin, OperationsOriginRouting.LclAirTeam);
            return (Origin,mode is null ? null : OperationsOriginRouting.TeamName2027(mode,from,to));
        }
        void Add(string kind, OperationsItineraryPolicy.Location point, string transport, string? mode, string from, string to,
            OperationsItineraryLeg? leg, bool dates, Guid? hubService = null)
        {
            var roadExportOrigin = kind == "ORIGIN" && commercialMode is ("FTL" or "LTL") &&
                pol.CountryCode == "CR" && pod.CountryCode != "CR";
            var regionalReceiver = (verifiedRegionalCorridor || provisionalRegionalHandoff) && kind == "DESTINATION" ||
                kind == "HUB" && point.CountryCode == "CR" && legs.FirstOrDefault(l => l.Sequence == leg?.Sequence + 1) is { TransportCode: "ROAD" } next &&
                RoadRegional(point.CountryCode, locations[next.ToLocationId].CountryCode);
            var ownershipKind = direct && kind == Transversal ? "TRANSIT" : kind;
            var coverage = regionalReceiver ? Regional() : regionalDirect ? (Origin, OperationsOriginRouting.CentralAmericaTeam) :
                OperationsOriginRouting.StageCoverage(ownershipKind, roadExportOrigin ? commercialMode : mode,
                point.CountryCode, from, roadExportOrigin ? pod.CountryCode : to);
            var (department,name) = coverage is { } owner ? (owner.Department, owner.Team) : Ownership(ownershipKind,transport,mode,from,to);
            var departmentTeams = eligible.Where(t => t.DepartmentCode == department &&
                (coverage is null || department != Origin || string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))).ToArray();
            var preferred = departmentTeams.Where(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            var eligibleIds = departmentTeams.Select(t => t.Id).ToHashSet();
            var matching = rules.Where(r => r.IsActive && r.DepartmentCode == department && eligibleIds.Contains(r.TeamId) &&
                (r.ModalityCode == null || r.ModalityCode == mode) &&
                (r.OriginCountryCode == null || r.OriginCountryCode == from) &&
                (r.DestinationCountryCode == null || r.DestinationCountryCode == to))
                .GroupBy(r => (Specificity: (r.ModalityCode == null ? 0 : 1) +
                    (r.OriginCountryCode == null ? 0 : 1) + (r.DestinationCountryCode == null ? 0 : 1), r.Priority))
                .OrderByDescending(g => g.Key.Specificity).ThenByDescending(g => g.Key.Priority).FirstOrDefault();
            var candidates = matching is null
                ? preferred.Length == 0 && OperationsItineraryPolicy.DestinationCountry(department) is not null
                    ? departmentTeams : preferred
                : departmentTeams.Where(t => matching.Any(r => r.TeamId == t.Id)).ToArray();
            var team = candidates.Length == 1 ? candidates[0] : candidates.Intersect(preferred).Take(2).ToArray() is [var standard] ? standard : null;
            if (team is null) review.Add("TEAM_COVERAGE_UNRESOLVED:" + kind + ":" + point.CountryCode);
            var previous = kind == Transversal ? null : stages.LastOrDefault(s => s.Kind != Transversal);
            var id = Stable(operation.Id,kind,leg?.Id ?? Canonical(point),Canonical(point));
            var stageDepartment = regionalDirect ? kind switch
            {
                "DESTINATION" => OperationsItineraryPolicy.DestinationDepartment(point.CountryCode),
                Transversal => "TRANSITO",
                _ => department
            } : direct && kind == Transversal ? "TRANSITO" : department;
            stages.Add(new(id,stages.Count+1,kind,Canonical(point),point.Label,point.CountryCode,leg?.Id,transport,mode,
                stageDepartment,team?.Id,team?.Name,"PLANNED",dates ? leg?.PlannedDepartureAtUtc : null,
                dates ? leg?.PlannedArrivalAtUtc : null,dates ? leg?.ActualDepartureAtUtc : null,
                dates ? leg?.ActualArrivalAtUtc : null,previous?.Id,
                previous?.TeamId is Guid previousTeam && team is not null && previousTeam != team.Id,hubService)
            {
                LocationRole = kind switch
                {
                    "ORIGIN" => "POL",
                    "HUB" => Same(point, poe) ? "POE" : "HUB",
                    "DESTINATION" or "REGIONAL" when (scope.Pod is not null || regionalDirect) && Same(point, pod) => "POD",
                    "DESTINATION" or "REGIONAL" when Same(point, poe) => "POE",
                    _ => null
                }
            });
        }
        string? Mode(OperationsItineraryLeg leg)
        {
            var explicitMode = legShipments?.GetValueOrDefault(leg.Id);
            var mode = explicitMode ?? (leg.TransportCode == "AIR" ? "AIR" :
                leg.TransportCode == "MARITIME" && commercialMode is ("FCL" or "LCL") ? commercialMode :
                leg.TransportCode == "ROAD" && commercialMode is ("FTL" or "LTL") ? commercialMode :
                leg.TransportCode == "ROAD" && commercialMode == "LCL" ? "LTL" :
                leg.TransportCode == "ROAD" && (standardHub || scope.Inland) && commercialMode == "FCL" ? "FTL" : null);
            if ((leg.TransportCode,mode) is ("AIR","AIR") or ("MARITIME","FCL" or "LCL") or ("ROAD","FTL" or "LTL")) return mode;
            review.Add("LEG_SHIPMENT_UNRESOLVED:" + leg.Id); return null;
        }
        if (scope.Origin || scope.International || operationalHub || verifiedDirectDelivery)
        {
            var departure = legs.FirstOrDefault();
            Add("ORIGIN",pol,departure?.TransportCode ?? scope.TransportType,departure is null ? commercialMode : Mode(departure),
                pol.CountryCode,departure is null ? poe.CountryCode : locations[departure.ToLocationId].CountryCode,null,false);
        }
        if (entryHubServiceLineId is Guid entryService)
        {
            if (!onward || entryIndex != 0 || !approvedServices.Contains(entryService)) return Invalid("ENTRY_HUB_SERVICE_UNVERIFIED");
            var first = legs[0];
            Add("HUB",poe,first.TransportCode,Mode(first),poe.CountryCode,poe.CountryCode,null,false,entryService);
        }
        for (var i = 0; i < legs.Length; i++)
        {
            var leg = legs[i]; var from = locations[leg.FromLocationId]; var to = locations[leg.ToLocationId];
            var localFinalLeg = persistedLocalDestination && localDelivery?.Road.Id == leg.Id;
            var inScope = i < entryIndex ? tracksMainLeg || verifiedDirectDelivery : onward || localFinalLeg;
            var mode = inScope || i < entryIndex && showMainLeg ? Mode(leg) : null;
            if (inScope || i < entryIndex && showMainLeg)
                segments.Add(new(leg.Id,segments.Count+1,Canonical(from),Canonical(to),from.CountryCode,to.CountryCode,leg.TransportCode,mode,synthetic || provisionalRegionalHandoff && i >= entryIndex));
            if (direct && inScope)
                Add(Transversal, to, leg.TransportCode, Mode(leg), from.CountryCode, to.CountryCode, leg, true);
            else if (!transversalItinerary && inScope)
            {
                if (!verifiedStandardHub && leg.TransportCode == "ROAD" && PanamaRoad(from.CountryCode,to.CountryCode) &&
                    from.CountryCode != "CR" && to.CountryCode != "CR") review.Add("PANAMA_CR_HUB_REQUIRED");
                var regionalLeg = leg.TransportCode == "ROAD" && RoadRegional(from.CountryCode,to.CountryCode);
                var externalArrival = externalCif && i < entryIndex;
                var transversePanamaArrival = transversalHub &&
                    leg.TransportCode == "MARITIME" && Same(to, poe);
                if (externalArrival && !transversePanamaArrival)
                    Add(Transversal, to, leg.TransportCode, mode, from.CountryCode, to.CountryCode, leg, true);
                else if (!externalArrival && !localFinalLeg && !transversePanamaArrival &&
                    (regionalLeg || !(verifiedStandardHub && leg.TransportCode == "ROAD")))
                    Add(regionalLeg ? "REGIONAL" : "TRANSIT", to,leg.TransportCode,mode,from.CountryCode,to.CountryCode,leg,true);
            }
            if (leg.DestinationKind == "ENTRY_TRANSFER" && (!direct || !Same(to, poe)) && (inScope || onward && i+1 == entryIndex))
                Add("HUB",to,leg.TransportCode,Mode(leg),from.CountryCode,to.CountryCode,leg,false,leg.DestinationServiceLineId);
            else if ((verifiedStandardHub && onward || awaitsOnwardItinerary && contractedEntryHub) &&
                (i+1 == entryIndex && !entryHubServiceLineId.HasValue || verifiedStandardHub && i+1 < legs.Length && to.CountryCode == "CR"))
                Add("HUB",to,leg.TransportCode,Mode(leg),from.CountryCode,to.CountryCode,leg,false);
        }
        if (awaitsOnwardItinerary && contractedEntryHub && legs.Length == 0)
            Add("HUB", poe, scope.TransportType, commercialMode, poe.CountryCode, poe.CountryCode, null, false);
        if (onward && poe.CountryCode != pod.CountryCode && legs.Length > 0 && !stages.Any(s => s.Kind == "HUB" && s.LocationId == Canonical(poe)))
            review.Add("ENTRY_HUB_SERVICE_REQUIRED");
        if (!verifiedStandardHub && !configuredHubRoute && onward && legs.Length > 0 && legs.Any(l => l.TransportCode == "ROAD" &&
                locations[l.FromLocationId].CountryCode == "PA") && final.CountryCode is not ("PA" or "CR") &&
            !stages.Any(s => s.Kind == "HUB" && s.Country == "CR")) review.Add("PANAMA_CR_HUB_REQUIRED");
        var regionalOwnsFinal = stages.LastOrDefault() is { Kind: "REGIONAL" } regionalStage &&
            regionalStage.LocationId == Canonical(final);
        var persistedHubDestination = verifiedStandardHub && onward &&
            legs.LastOrDefault() is { DestinationKind: "FINAL", DestinationStageId: not null };
        if ((scope.Destination || localFclArrival || trackedHub || operationalHub || configuredHubRoute || persistedLocalDestination || persistedHubDestination) &&
            (!regionalOwnsFinal || directModality && Same(poe, pod) && scope.Destination) && (scope.Pod is null || poe.CountryCode == pod.CountryCode || onward))
        {
            var last = awaitsOnwardItinerary ? null : legs.LastOrDefault();
            var transport = last?.TransportCode ?? scope.TransportType;
            var from = last is null ? pol.CountryCode : locations[last.FromLocationId].CountryCode;
            if (trackedHub) from = final.CountryCode;
            Add("DESTINATION",localFclArrival ? pod : destination,transport,last is null ? commercialMode : Mode(last),from,final.CountryCode,last,false);
        }
        if (transversalItinerary || transversalHub && segments.Any(s => s.Transport == "MARITIME"))
            Add(Transversal, poe, scope.TransportType, commercialMode, pol.CountryCode, poe.CountryCode, null, false);
        if (synthetic) review.Add("PHYSICAL_LEG_PROVISIONAL");
        if (stages.Count == 0) review.Add("NO_LOCATED_OPERATIONAL_SERVICE");
        return Result();
    }

    private static Guid Stable(Guid caseId,string kind,Guid leg,Guid location) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{caseId:N}:{kind}:{leg:N}:{location:N}")).AsSpan(0,16));
}
