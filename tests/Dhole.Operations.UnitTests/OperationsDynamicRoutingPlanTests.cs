using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsDynamicRoutingPlanTests
{
    private sealed class Scenario
    {
        public OperationsCase Case { get; } = new() { CompanyId = Guid.NewGuid() };
        public Dictionary<Guid, OperationsItineraryPolicy.Location> Locations { get; } = [];
        public List<OperationsItineraryLeg> Legs { get; } = [];
        public List<OperationsTeam> Teams { get; } = [];
        public HashSet<Guid> Services { get; } = [];
        public Dictionary<Guid,string> Modes { get; } = [];
        public RoutingScopePoint Point(string country,string terminal = "CY")
        {
            var p = new RoutingScopePoint(Guid.NewGuid(),country,"",country);
            Locations[p.Id] = new(p.Id,p.Name,country,terminal);
            return p;
        }
        public OperationsTeam Team(string dept,string name)
        {
            var team = new OperationsTeam { CompanyId = Case.CompanyId, DepartmentCode = dept, Name = name };
            Teams.Add(team); return team;
        }
        public void Pools()
        {
            Team("COORDINACION_ORIGEN",OperationsOriginRouting.FclTeam);
            Team("COORDINACION_ORIGEN",OperationsOriginRouting.CentralAmericaTeam);
            Team("COORDINACION_ORIGEN",OperationsOriginRouting.CostaRicaOriginTeam);
            Team("TRANSITO","Tránsito"); Team("PANAMA","Operaciones Panamá"); Team("COSTA_RICA","Operaciones Costa Rica");
        }
        public void Leg(RoutingScopePoint from,RoutingScopePoint to,string transport,string kind = "NONE",string? shipment = null)
        {
            var l = new OperationsItineraryLeg { CaseId = Case.Id, Sequence = Legs.Count+1, FromLocationId = from.Id,
                ToLocationId = to.Id, TransportCode = transport, DestinationKind = kind };
            if (kind == "ENTRY_TRANSFER") { var service = Guid.NewGuid(); Services.Add(service); l.DestinationServiceLineId = service; }
            if (shipment is not null) Modes[l.Id] = shipment;
            Legs.Add(l);
        }
        public DynamicRoutingPlan Plan(RoutingScopePoint pol,RoutingScopePoint poe,RoutingScopePoint pod,
            bool freight = true,string shipment = "FCL",string transport = "MARITIME",Guid? entryService = null) =>
            OperationsDynamicRoutingPlan.Build(Case,OperationsCommercialRoutingScope.Resolve(new(1,freight?"EXW":"CIF",null,
                "Import",shipment,transport,pol,poe,pod,null,null,null,null,[],[],freight,freight,freight,true,
                poe.Id != pod.Id,poe.Id != pod.Id,!freight,[])),Legs,Locations,Teams,[],Services,Modes,entryService);
    }

    [TestMethod]
    [DataRow("FTL", "ROAD", false, false)]
    [DataRow("LTL", "ROAD", false, true)]
    [DataRow("AIR", "AIR", false, true)]
    [DataRow("FTL", "ROAD", true, false)]
    [DataRow("AIR", "AIR", true, true)]
    public void OpeningUsesTheCanonicalDestinationForDirectModes(string mode, string transport, bool explicitPod, bool automatic)
    {
        var s = new Scenario();
        s.Pools();
        s.Team("COORDINACION_ORIGEN", OperationsOriginRouting.LclAirTeam);
        var pol = s.Point(transport == "ROAD" ? "CR" : "US", transport == "ROAD" ? "SD" : "APT");
        var poe = s.Point(transport == "ROAD" ? "SV" : "CR", transport == "ROAD" ? "SD" : "APT");
        var pod = explicitPod ? s.Point(poe.Country!, "SD") : poe;
        s.Case.ModalityCode = mode;
        s.Case.OriginCountryCode = pol.Country;
        s.Case.DestinationCountryCode = pod.Country;
        s.Case.OpeningDataJson = JsonSerializer.Serialize(new
        {
            incoterm = "CPT", operationDirection = transport == "ROAD" ? "EXPORT" : "IMPORT", transportType = transport,
            pol = pol.Name, polCatalogId = pol.Id, poe = poe.Name, poeCatalogId = poe.Id, entryCountryCode = poe.Country,
            pod = explicitPod ? pod.Name : null, podCatalogId = explicitPod ? pod.Id : (Guid?)null
        });
        var accepted = automatic ? new QuotedRoutingScope(1, "CPT", null, "IMPORT", mode, transport,
            pol, poe, explicitPod ? pod : null, null, null, null, null, [], [], false, false, true, true, false, false, false, []) : null;
        var services = new[] { new OperationsChecklistPolicy.Service("INT_TRANSPORT", "Transporte"), new("RECEPTION", "Recepción") };
        var scope = OperationsCommercialRoutingScope.FromOpening(s.Case, services, accepted);
        var plan = OperationsDynamicRoutingPlan.Build(s.Case, scope, [], s.Locations, s.Teams, [], s.Services, opening: true);
        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        Assert.AreEqual(pod.Id, scope.Commercial!.Pod!.Id);
        Assert.AreEqual(pod.Id, plan.NormalizedPodId);
        var destination = plan.Stages.Single(stage => stage.Kind == "DESTINATION");
        Assert.AreEqual(pod.Id, destination.LocationId);
        Assert.IsFalse(plan.Stages.Any(stage => stage.Kind == "HUB"));
        Assert.IsFalse(plan.Segments.Any(leg => leg.FromLocationId == leg.ToLocationId));
        if (!explicitPod)
        {
            var origin = plan.Stages.Single(stage => stage.Kind == "ORIGIN");
            Assert.AreEqual<Guid?>(origin.Id, destination.PreviousStageId);
            Assert.IsNull(plan.Stages.Single(stage => stage.Kind == OperationsDynamicRoutingPlan.Transversal).PreviousStageId);
            if (transport == "ROAD") Assert.AreEqual(origin.TeamId, destination.TeamId);
        }
    }

    [TestMethod]
    public void DirectRoadFreightWithoutDestinationServiceKeepsOriginAndTransversalTracking()
    {
        var s = new Scenario();
        s.Pools();
        var pol = s.Point("CR", "SD");
        var poe = s.Point("SV", "SD");
        s.Case.ModalityCode = "FTL";
        var commercial = new QuotedRoutingScope(1, "CPT", null, "EXPORT", "FTL", "ROAD",
            pol, poe, null, null, null, null, null, [], [], false, false, true, false, false, false, false, []);
        var plan = OperationsDynamicRoutingPlan.Build(s.Case, OperationsCommercialRoutingScope.Resolve(commercial),
            [], s.Locations, s.Teams, [], s.Services, opening: true);
        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        CollectionAssert.AreEqual(new[] { "ORIGIN", "TRANSVERSAL" }, plan.Stages.Select(stage => stage.Kind).ToArray());
    }

    [TestMethod]
    [DataRow("CR", "CR")]
    [DataRow("GT", "HN")]
    public void ConfiguredItineraryKeepsThreeDistinctHubsAndOneTransversalStage(string intermediate, string destination)
    {
        var route = new Scenario();
        route.Pools();
        route.Team("DESTINO_GT", "Operaciones Guatemala");
        route.Team("DESTINO_HN", "Operaciones Honduras");
        var pol = route.Point("CN");
        var entry = route.Point("PA");
        var first = route.Point(intermediate, "SD");
        var second = route.Point(intermediate, "SD");
        var pod = route.Point(destination, "SD");
        route.Leg(pol, entry, "MARITIME", "ENTRY_TRANSFER");
        route.Leg(entry, first, "ROAD", "ENTRY_TRANSFER", "FTL");
        route.Leg(first, second, "ROAD", "ENTRY_TRANSFER", "FTL");
        route.Leg(second, pod, "ROAD", "FINAL", "FTL");
        var scope = new QuotedRoutingScope(1, "EXW", null, "IMPORT", "FCL", "MARITIME", pol, entry, pod,
            null, null, null, null, [], [], true, true, true, true, true, true, false, []);

        var plan = OperationsDynamicRoutingPlan.Build(route.Case, OperationsCommercialRoutingScope.Resolve(scope),
            route.Legs, route.Locations, route.Teams, [], route.Services, route.Modes, opening: true);

        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        CollectionAssert.AreEqual(new[] { "ORIGIN", "HUB", "HUB", "HUB", "DESTINATION", "TRANSVERSAL" },
            plan.Stages.Select(stage => stage.Kind).ToArray());
        CollectionAssert.AreEqual(new[] { pol.Id, entry.Id, first.Id, second.Id, pod.Id },
            plan.Stages.Where(stage => stage.Kind != "TRANSVERSAL").Select(stage => stage.LocationId).ToArray());
        if (intermediate == "CR") Assert.AreEqual(plan.Stages[2].TeamId, plan.Stages[3].TeamId);
        Assert.AreNotEqual(plan.Stages[2].Id, plan.Stages[3].Id);
        Assert.AreEqual(plan.Stages[3].Id, plan.Stages[4].PreviousStageId);
    }

    [TestMethod]
    [DataRow("MANUAL", "FCL", "FOB", true)]
    [DataRow("AUTOMATIC", "FCL", "FOB", true)]
    [DataRow("MANUAL", "LCL", "FOB", true)]
    [DataRow("AUTOMATIC", "LCL", "FOB", true)]
    [DataRow("MANUAL", "LCL", "FOB", true, true)]
    [DataRow("AUTOMATIC", "LCL", "FOB", true, true)]
    [DataRow("MANUAL", "LCL", "FAS", false)]
    public void PanamaImportResolvesOperationalHandoffWithoutInventingDelivery(string apertureType, string shipment, string term, bool expected, bool freight = false)
    {
        var s = new Scenario();
        s.Pools();
        var pol = s.Point("CN");
        var poe = s.Point("PA");
        var pod = s.Point("CR", "SD");
        s.Case.ApertureType = apertureType;
        s.Case.ModalityCode = shipment;
        s.Team("COORDINACION_ORIGEN", OperationsOriginRouting.LclAirTeam);
        s.Case.OpeningDataJson = JsonSerializer.Serialize(new {
            incoterm = term, operationDirection = "IMPORT",
            polCatalogId = pol.Id, poeCatalogId = poe.Id, podCatalogId = pod.Id
        });
        var scope = OperationsCommercialRoutingScope.FromOpening(s.Case, freight ? [new("INT_TRANSPORT", "Flete")] : []);
        Assert.AreEqual(freight, scope.Commercial!.International);
        Assert.IsFalse(scope.Commercial.Delivery);
        Assert.IsFalse(scope.Commercial.Inland);
        Assert.HasCount(freight ? 1 : 0, scope.Commercial.ServiceCodes);
        var plan = OperationsDynamicRoutingPlan.Build(s.Case, scope, [], s.Locations, s.Teams, [], s.Services, opening: true);
        if (!expected)
        {
            CollectionAssert.Contains(plan.ReviewReasons, "ONWARD_SCOPE_UNRESOLVED");
            return;
        }
        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        CollectionAssert.AreEqual(new[] { "ORIGIN", "HUB", "DESTINATION", OperationsDynamicRoutingPlan.Transversal }, plan.Stages.Select(stage => stage.Kind).ToArray());
        CollectionAssert.AreEqual(new[] { "MARITIME", "ROAD" }, plan.Segments.Select(leg => leg.Transport).ToArray());
        Assert.AreEqual(shipment == "LCL" ? OperationsOriginRouting.LclAirTeam : OperationsOriginRouting.FclTeam, plan.Stages[0].TeamName);
        Assert.AreEqual(poe.Id, plan.Stages.Single(stage => stage.Kind == "HUB").LocationId);
        Assert.AreEqual("Operaciones Panamá", plan.Stages.Single(stage => stage.Kind == "HUB").TeamName);
        Assert.AreEqual(pod.Id, plan.Stages.Single(stage => stage.Kind == "DESTINATION").LocationId);
        Assert.AreEqual("Operaciones Costa Rica", plan.Stages.Single(stage => stage.Kind == "DESTINATION").TeamName);
        Assert.AreEqual(pod.Id, plan.Segments[1].ToLocationId);
        Assert.IsTrue(plan.Stages.All(stage => stage.TeamId.HasValue && stage.HubServiceLineId is null));
    }

    [TestMethod]
    public void CrossBorderDestinationIsNeverMaterializedAtEntryWhenOnwardScopeIsUnknown()
    {
        var s = new Scenario();
        s.Pools();
        var pol = s.Point("CN");
        var poe = s.Point("PA");
        var pod = s.Point("HN", "SD");
        var scope = new QuotedRoutingScope(1, "FAS", null, "IMPORT", "FCL", "MARITIME", pol, poe, pod,
            null, null, null, null, [], [], false, false, false, true, false, false, true, []);

        var plan = OperationsDynamicRoutingPlan.Build(s.Case, OperationsCommercialRoutingScope.Resolve(scope),
            [], s.Locations, s.Teams, [], s.Services, opening: true).ForPlanning();

        CollectionAssert.Contains(plan.OpeningWarnings, "ONWARD_SCOPE_UNRESOLVED");
        Assert.IsFalse(plan.Stages.Any(stage => stage.Kind == "DESTINATION" && stage.LocationId == poe.Id));
    }

    [TestMethod]
    [DataRow("IMPORT")]
    [DataRow("TRANSITDOMESTIC")]
    public void RegionalFobPlansKnownStagesWithoutInventingAnIntermediateTerminal(string verifiedDirection)
    {
        var s = new Scenario();
        s.Pools();
        s.Case.ModalityCode = "LCL";
        s.Team("COORDINACION_ORIGEN", OperationsOriginRouting.LclAirTeam);
        var pol = s.Point("CN");
        var poe = s.Point("PA");
        var pod = s.Point("HN", "SD");
        s.Case.OpeningDataJson = JsonSerializer.Serialize(new
        {
            incoterm = "FOB", operationDirection = "IMPORT",
            polCatalogId = pol.Id, poeCatalogId = poe.Id, podCatalogId = pod.Id
        });
        var scope = OperationsCommercialRoutingScope.FromOpening(s.Case, [new("INT_TRANSPORT", "Flete")]);
        var plan = OperationsDynamicRoutingPlan.Build(s.Case, scope, [], s.Locations, s.Teams, [], s.Services, opening: true).ForPlanning();

        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        CollectionAssert.AreEqual(new[] { "ONWARD_PHYSICAL_ROUTE_REQUIRED" }, plan.OpeningWarnings);
        CollectionAssert.AreEqual(new[] { "ORIGIN", "HUB", "DESTINATION", OperationsDynamicRoutingPlan.Transversal },
            plan.Stages.Select(stage => stage.Kind).ToArray());
        Assert.AreEqual(poe.Id, plan.Segments.Single().ToLocationId);
        Assert.AreEqual(pod.Id, plan.Stages[2].LocationId);
        Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam, plan.Stages[2].TeamName);

        var hub = s.Point("CR", "SD");
        s.Leg(pol, poe, "MARITIME");
        s.Legs[0].ActualDepartureAtUtc = DateTimeOffset.UnixEpoch;
        s.Leg(poe, hub, "ROAD");
        s.Leg(hub, pod, "ROAD", "FINAL");
        var verifiedScope = OperationsCommercialRoutingScope.Resolve(scope.Commercial! with { OperationType = verifiedDirection });
        plan = OperationsDynamicRoutingPlan.Build(s.Case, verifiedScope, s.Legs, s.Locations, s.Teams, [], s.Services, opening: true);
        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        CollectionAssert.AreEqual(new[] { "ORIGIN", "HUB", "HUB", "DESTINATION", OperationsDynamicRoutingPlan.Transversal },
            plan.Stages.Select(stage => stage.Kind).ToArray());
        Assert.HasCount(3, plan.Segments);
        Assert.AreEqual(plan.Stages[2].TeamId, plan.Stages[3].TeamId);
        Assert.AreNotEqual(plan.Stages[2].Id, plan.Stages[3].Id);
        Assert.AreEqual(DateTimeOffset.UnixEpoch, s.Legs[0].ActualDepartureAtUtc);
    }

    [TestMethod]
    [DataRow("SERVICE_LOCATION_UNRESOLVED", false)]
    [DataRow("ONWARD_SCOPE_UNRESOLVED", false)]
    [DataRow("ONWARD_SCOPE_UNRESOLVED", true)]
    public void OnlyInitialTransferDefersLocationAndOnwardReview(string warning, bool missingTeam)
    {
        var s = new Scenario();
        s.Pools();
        var pol = s.Point("CN");
        var poe = s.Point("CR");
        s.Leg(pol, poe, "MARITIME");
        var plan = s.Plan(pol, poe, poe);
        Assert.IsFalse(plan.RequiresReview);
        var reasons = missingTeam ? new[] { warning, "TEAM_COVERAGE_UNRESOLVED:TRANSIT:CR" } : [warning];
        var withReview = plan with { ReviewReasons = reasons };
        var initial = withReview.ForInitialTransfer();

        Assert.IsTrue(withReview.RequiresReview);
        Assert.AreEqual(missingTeam, initial.RequiresReview);
        CollectionAssert.AreEqual(new[] { warning }, initial.OpeningWarnings);
        CollectionAssert.AreEqual(plan.Stages, initial.Stages);
        CollectionAssert.AreEqual(plan.Segments, initial.Segments);
    }

    [TestMethod]
    [DataRow("FINAL", "DRAFT", true)]
    [DataRow("ENTRY_TRANSFER", "DRAFT", true)]
    [DataRow("FINAL", "IN_PROGRESS", false)]
    public void OpeningCompletesVerifiedPanamaConnectionWithoutRewritingRegisteredLeg(
        string destinationKind, string status, bool canTransfer)
    {
        var s = new Scenario();
        s.Pools();
        var pol = s.Point("CN");
        var poe = s.Point("PA");
        var pod = s.Point("CR", "SD");
        s.Leg(pol, poe, "MARITIME", destinationKind);
        s.Legs[0].Status = status;
        var scope = new QuotedRoutingScope(1, "FOB", null, "IMPORT", "FCL", "MARITIME", pol, poe, pod,
            null, null, null, null, [], [], false, false, false, false, false, false, false, []);
        var plan = OperationsDynamicRoutingPlan.Build(s.Case, OperationsCommercialRoutingScope.Resolve(scope),
            s.Legs, s.Locations, s.Teams, [], s.Services, opening: true);

        Assert.AreEqual(canTransfer, !plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        Assert.AreEqual(destinationKind, s.Legs[0].DestinationKind);
        if (canTransfer)
        {
            CollectionAssert.AreEqual(new[] { "ORIGIN", "HUB", "DESTINATION", OperationsDynamicRoutingPlan.Transversal }, plan.Stages.Select(stage => stage.Kind).ToArray());
            Assert.AreEqual(pod.Id, plan.Segments[^1].ToLocationId);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MaritimeFclArrivalMaterializesLocalDestinationWithoutAddingAnInlandLeg(bool hasOceanLeg)
    {
        var route = new Scenario();
        route.Pools();
        var pol = route.Point("CN");
        var poe = route.Point("CR");
        var pod = route.Point("CR", "SD");
        if (hasOceanLeg) route.Leg(pol, poe, "MARITIME");
        var scope = new QuotedRoutingScope(1, "EXW", null, "IMPORT", "FCL", "MARITIME", pol, poe, pod,
            null, null, null, null, ["INT_TRANSPORT"], ["Freight"], true, true, true, true, true, true, false, []);

        var plan = OperationsDynamicRoutingPlan.Build(route.Case, OperationsCommercialRoutingScope.Resolve(scope),
            route.Legs, route.Locations, route.Teams, [], route.Services, opening: true);

        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        CollectionAssert.AreEqual(new[] { "ORIGIN", "TRANSIT", "DESTINATION" }, plan.Stages.Select(stage => stage.Kind).ToArray());
        Assert.AreEqual(pod.Id, plan.Stages.Single(stage => stage.Kind == "DESTINATION").LocationId);
        Assert.AreEqual(poe.Id, plan.Segments.Single().ToLocationId);
    }

    [TestMethod]
    public void ExistingExwPickupDoesNotReplanAuthorizedRoute()
    {
        var serviceId = Guid.NewGuid();
        const string original = """{"incoterm":"EXW","pol":"Puerto de salida"}""";
        var operation = new OperationsCase
        {
            ModalityCode = "FCL",
            OpeningDataJson = JsonSerializer.Serialize(new { incoterm = "EXW", pol = "Puerto de salida",
                pickupAddress = "Punto de recolecta", services = new[] { new { serviceId } } })
        };

        Assert.IsTrue(OperationsRoutingExecutionPolicy.ModificationChangesRoute(operation, original, "FCL", null, null));
        Assert.IsFalse(OperationsRoutingExecutionPolicy.ModificationChangesRoute(operation, original, "FCL", null, null, true, serviceId));
        Assert.IsTrue(OperationsRoutingExecutionPolicy.ModificationChangesRoute(operation, original, "FCL", null, null, true, Guid.NewGuid()));
        Assert.IsTrue(OperationsRoutingExecutionPolicy.ModificationChangesRoute(operation, """{"incoterm":"EXW","pol":"Otro puerto"}""",
            "FCL", null, null, true, serviceId));
    }

    public static IEnumerable<object[]> IncotermTransportMatrix()
    {
        foreach (var term in new[] { "EXW", "FCA", "FAS", "FOB", "CFR", "CIF", "CPT", "CIP", "DAP", "DPU", "DDP" })
        foreach (var direction in new[] { "IMPORT", "EXPORT" })
        foreach (var (transport, shipment) in new[] { ("MARITIME", "FCL"), ("MARITIME", "LCL"), ("AIR", "AIR"), ("ROAD", "FTL"), ("ROAD", "LTL") })
        foreach (var freight in new[] { false, true })
            yield return [term, direction, transport, shipment, freight];
    }

    [TestMethod]
    [DynamicData(nameof(IncotermTransportMatrix))]
    public void IncotermScopeFollowsTheAcceptedServicesAndTransport(
        string term, string direction, string transport, string shipment, bool freight)
    {
        var s = new Scenario();
        var terminal = transport == "AIR" ? "APT" : transport == "ROAD" ? "SD" : "CY";
        var foreign = transport == "ROAD" ? "GT" : "CN";
        var pol = s.Point(direction == "IMPORT" ? foreign : "CR", terminal);
        var poe = s.Point(direction == "IMPORT" ? "CR" : foreign, terminal);
        s.Case.ModalityCode = shipment;
        s.Case.OriginCountryCode = pol.Country;
        s.Case.DestinationCountryCode = poe.Country;
        s.Case.OpeningDataJson = JsonSerializer.Serialize(new
        {
            incoterm = term, operationDirection = direction, transportType = transport, shipmentType = shipment,
            polCatalogId = pol.Id, poeCatalogId = poe.Id
        });
        var scope = OperationsCommercialRoutingScope.FromOpening(s.Case, freight
            ? [new("INT_TRANSPORT", "Flete"), new("RECEPTION", "Recepción")]
            : [new("RECEPTION", "Recepción")]);
        var commercial = scope.Commercial!;

        Assert.AreEqual(term, commercial.Incoterm);
        Assert.AreEqual(freight, commercial.International);
        Assert.AreEqual(term == "EXW", commercial.Pickup);
        Assert.AreEqual(term == "EXW" || freight, scope.Applicable.Any(stage => stage.Kind == "ORIGIN"));
        Assert.AreEqual(transport != "MARITIME" && term is ("FOB" or "FAS" or "CFR" or "CIF"),
            scope.ReviewReasons.Contains("INCOTERM_TRANSPORT_CONFLICT"));
        Assert.AreEqual(poe.Id, scope.Applicable.Single(stage => stage.Kind == "DESTINATION").End.Id);
    }

    [TestMethod]
    [DataRow("EXW", "IMPORT", "FCL", "MARITIME", "CN,CR", "ORIGIN,TRANSIT,DESTINATION")]
    [DataRow("EXW", "IMPORT", "FCL", "MULTIMODAL", "CN,PA,CR", "ORIGIN,HUB,DESTINATION,TRANSVERSAL")]
    [DataRow("FCA", "IMPORT", "FCL", "MARITIME", "CN,CR", "ORIGIN,TRANSIT,DESTINATION")]
    [DataRow("FAS", "IMPORT", "FCL", "MARITIME", "CN,CR", "ORIGIN,TRANSIT,DESTINATION")]
    [DataRow("FOB", "IMPORT", "FCL", "MARITIME", "CN,CR", "ORIGIN,TRANSIT,DESTINATION")]
    [DataRow("FOB", "IMPORT", "FCL", "MULTIMODAL", "CN,PA,CR", "ORIGIN,HUB,DESTINATION,TRANSVERSAL")]
    [DataRow("FOB", "IMPORT", "FCL", "MULTIMODAL", "CN,PA,HN", "ORIGIN,HUB,DESTINATION,TRANSVERSAL")]
    [DataRow("CFR", "IMPORT", "FCL", "MARITIME", "CN,CR", "ORIGIN,TRANSIT,DESTINATION")]
    [DataRow("CPT", "IMPORT", "FCL", "MARITIME", "CN,CR", "ORIGIN,TRANSIT,DESTINATION")]
    [DataRow("CIP", "IMPORT", "FCL", "MARITIME", "CN,CR", "ORIGIN,TRANSIT,DESTINATION")]
    [DataRow("DAP", "IMPORT", "FCL", "MARITIME", "CN,CR", "ORIGIN,TRANSIT,DESTINATION")]
    [DataRow("DPU", "IMPORT", "FCL", "MARITIME", "CN,CR", "ORIGIN,TRANSIT,DESTINATION")]
    [DataRow("DDP", "IMPORT", "FCL", "MARITIME", "CN,CR", "ORIGIN,TRANSIT,DESTINATION")]
    [DataRow("CIF", "IMPORT", "FCL", "MARITIME", "CN,CR", "TRANSVERSAL,DESTINATION")]
    [DataRow("CIF", "IMPORT", "FCL", "MULTIMODAL", "CN,PA,CR", "TRANSVERSAL,HUB,DESTINATION")]
    [DataRow("CIF", "IMPORT", "LCL", "MULTIMODAL", "CN,PA,CR,HN", "TRANSVERSAL,HUB,HUB,REGIONAL")]
    [DataRow("CPT", "EXPORT", "FCL", "MARITIME", "CR,CN", "ORIGIN,TRANSIT")]
    [DataRow("EXW", "EXPORT", "FTL", "ROAD", "CR,GT", "ORIGIN,TRANSVERSAL,DESTINATION")]
    [DataRow("CPT", "EXPORT", "FTL", "ROAD", "CR,GT", "ORIGIN,TRANSVERSAL,DESTINATION")]
    [DataRow("CPT", "TRANSITDOMESTIC", "FTL", "ROAD", "HN,NI", "ORIGIN,TRANSVERSAL,DESTINATION")]
    [DataRow("CPT", "TRANSITDOMESTIC", "LTL", "ROAD", "HN,NI", "ORIGIN,TRANSVERSAL,DESTINATION")]
    [DataRow("CPT", "IMPORT", "FTL", "ROAD", "PA,CR", "ORIGIN,TRANSVERSAL,DESTINATION")]
    [DataRow("CPT", "IMPORT", "LTL", "ROAD", "PA,CR", "ORIGIN,TRANSVERSAL,DESTINATION")]
    [DataRow("EXW", "IMPORT", "AIR", "AIR", "US,CR", "ORIGIN,TRANSVERSAL,DESTINATION")]
    [DataRow("EXW", "IMPORT", "AIRCONSOL", "AIR", "US,CR", "ORIGIN,TRANSVERSAL,DESTINATION")]
    public void OpeningAuthorityUsesActualRouteAndContractedServices(string term, string direction, string shipment,
        string transport, string countries, string expected)
    {
        var s = new Scenario();
        s.Pools();
        s.Team("COORDINACION_ORIGEN", OperationsOriginRouting.LclAirTeam);
        var route = countries.Split(',');
        var points = route.Select((country, i) => s.Point(country, transport == "AIR" ? "APT" :
            transport == "ROAD" || i > 1 ? "SD" : "CY")).ToArray();
        s.Case.ModalityCode = transport == "MULTIMODAL" ? transport : shipment;
        s.Case.OpeningDataJson = JsonSerializer.Serialize(new {
            incoterm = term, operationDirection = direction, shipmentType = shipment, transportType = transport,
            polCatalogId = points[0].Id, poeCatalogId = points[1].Id,
            podCatalogId = points.Length > 2 ? points[^1].Id : (Guid?)null
        });
        var services = new List<OperationsChecklistPolicy.Service>();
        if (term != "CIF") services.Add(new("INT_TRANSPORT", "Transporte"));
        if (term == "CIF" && route.SequenceEqual(new[] { "CN", "PA", "CR" }))
            services.Add(new("RECEPTION", "Recepción"));
        else if (expected.Split(',').Contains("DESTINATION")) services.Add(new("DELIVERY", "Entrega"));
        // A third-country consolidation needs a registered CR terminal and physical legs.
        if (points.Length == 4)
        {
            s.Leg(points[0], points[1], "MARITIME");
            s.Leg(points[1], points[2], "ROAD");
            s.Leg(points[2], points[3], "ROAD", "FINAL");
        }
        var scope = OperationsCommercialRoutingScope.FromOpening(s.Case, services);
        var plan = OperationsDynamicRoutingPlan.Build(s.Case, scope, s.Legs, s.Locations, s.Teams, [], s.Services, opening: true);
        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        CollectionAssert.AreEqual(expected.Split(','), plan.Stages.Select(stage => stage.Kind).ToArray());
        if (points.Length == 4)
            CollectionAssert.AreEqual(new[] { "POE", "HUB", "POD" }, plan.Stages
                .Where(stage => stage.LocationRole is not null).Select(stage => stage.LocationRole).ToArray());
        if (transport == "AIR") Assert.AreEqual(OperationsOriginRouting.LclAirTeam, plan.Stages[0].TeamName);
        if (route[0] == "PA") Assert.AreEqual("Operaciones Panamá", plan.Stages[0].TeamName);
        if (route[0] == "CR" && shipment == "FCL") Assert.AreEqual(OperationsOriginRouting.CostaRicaOriginTeam, plan.Stages[0].TeamName);
        if (route is ["CN", "PA", "HN"])
        {
            var destination = plan.Stages.Single(stage => stage.Kind == "DESTINATION");
            var hub = plan.Stages.Single(stage => stage.Kind == "HUB");
            var transit = plan.Stages.Single(stage => stage.Kind == OperationsDynamicRoutingPlan.Transversal);
            Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam, destination.TeamName);
            Assert.AreEqual(hub.Id, destination.PreviousStageId);
            Assert.IsNull(transit.PreviousStageId);
            Assert.IsFalse(transit.RequiresTeamTransfer);
        }
    }

    [TestMethod]
    [DataRow("CIF", false, false)]
    [DataRow("CIF", true, false)]
    [DataRow("CFR", true, false)]
    [DataRow("CIF", true, true)]
    public void ExternalFreightOpeningUsesTrackingWithoutOrigin(string term, bool hub, bool accepted)
    {
        var s = new Scenario(); s.Pools();
        var pol = s.Point("CN"); var pod = s.Point("CR"); var poe = hub ? s.Point("PA") : pod;
        s.Case.ModalityCode = "FCL";
        s.Case.OpeningDataJson = JsonSerializer.Serialize(new {
            incoterm = term, shipmentType = "FCL", transportType = hub && !accepted ? "MULTIMODAL" : "MARITIME",
            operationDirection = "IMPORT", polCatalogId = pol.Id, poeCatalogId = poe.Id, podCatalogId = pod.Id
        });
        OperationsChecklistPolicy.Service[] services = hub ? [] : [new("CUSTOMS_CR", "Aduana Costa Rica")];
        QuotedRoutingScope? commercial = accepted ? new(1, term, term, "Import", "FCL", "MARITIME", pol, poe, pod,
            null, null, null, null, [], [], false, false, false, false, false, false, true, []) : null;
        var scope = OperationsCommercialRoutingScope.FromOpening(s.Case, services, commercial);
        var plan = OperationsDynamicRoutingPlan.Build(s.Case, scope, [], s.Locations, s.Teams, [], s.Services, opening: true);
        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        Assert.AreEqual("Tránsito", plan.Stages[0].TeamName);
        Assert.AreEqual("Operaciones Costa Rica", plan.Stages[^1].TeamName);
        Assert.AreEqual(pod.Id, plan.Stages[^1].LocationId);
        if (term == "CIF")
        {
            Assert.AreEqual(OperationsDynamicRoutingPlan.Transversal, plan.Stages[0].Kind);
            Assert.IsNull(plan.Stages[1].PreviousStageId);
            Assert.IsFalse(plan.Stages[0].RequiresTeamTransfer);
            Assert.AreEqual(pol.Id, scope.Commercial!.Pol.Id);
            Assert.AreEqual(hub ? poe.Id : pod.Id, plan.Stages[1].LocationId);
        }
        Assert.AreEqual(hub, plan.Stages.Any(stage => stage.Kind == "HUB" && stage.TeamName == "Operaciones Panamá"));
        Assert.IsFalse(plan.Stages.Any(stage => stage.Kind == "ORIGIN"));
        var checks = plan.Stages.SelectMany(stage => OperationsRoutingExecutionPolicy.Checklist(stage, scope.Commercial!, services)).ToArray();
        Assert.IsTrue(checks.Any(check => check.Code == "TRANSIT_TRACKING"));
        Assert.IsFalse(checks.Any(check => check.Code.Contains("BOOKING") || check.Code == "PICKUP"));
    }

    [TestMethod]
    [DataRow("EXW", false)]
    [DataRow("FCA", false)]
    [DataRow("FAS", false)]
    [DataRow("FOB", false)]
    [DataRow("CFR", false)]
    [DataRow("CIF", false)]
    [DataRow("CPT", true)]
    [DataRow("CIP", false)]
    [DataRow("DAP", false)]
    [DataRow("DPU", false)]
    [DataRow("DDP", false)]
    public void OpeningIncotermUsesRegisteredServicesAndRegionalCoverage(string term, bool regional)
    {
        var s = new Scenario(); s.Pools();
        var pol = s.Point(regional ? "CR" : "CN", regional ? "SD" : "CY");
        var poe = s.Point(regional ? "HN" : "CR", regional ? "SD" : "CY");
        s.Case.ModalityCode = regional ? "FTL" : "FCL";
        s.Case.OpeningDataJson = JsonSerializer.Serialize(new {
            incoterm = term, operationDirection = regional ? "EXPORT" : "IMPORT", polCatalogId = pol.Id, poeCatalogId = poe.Id
        });
        OperationsChecklistPolicy.Service[] services = [new("INT_TRANSPORT", "Transporte internacional")];
        var manual = OperationsCommercialRoutingScope.FromOpening(s.Case, services);
        var automatic = OperationsCommercialRoutingScope.FromOpening(s.Case, services, manual.Commercial);
        foreach (var scope in new[] { manual, automatic })
        {
            var plan = OperationsDynamicRoutingPlan.Build(s.Case, scope, [], s.Locations, s.Teams, [], s.Services, opening: true);
            Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
            Assert.AreEqual(regional ? OperationsOriginRouting.CentralAmericaTeam : OperationsOriginRouting.FclTeam, plan.Stages[0].TeamName);
            Assert.AreEqual(term == "EXW", scope.Commercial!.Pickup);
            Assert.IsTrue(scope.Commercial.International);
        }
    }

    [TestMethod]
    [DataRow("PA", "FCL", "ORIGIN,HUB,DESTINATION,TRANSVERSAL")]
    [DataRow("PA", "LCL", "ORIGIN,HUB,DESTINATION,TRANSVERSAL")]
    [DataRow("CR", "LCL", "ORIGIN,TRANSIT,DESTINATION")]
    public void PreservesVerifiedFinalWorkspaceWithoutAnExtraTransitTeam(string entry, string shipment, string expected)
    {
        var s = new Scenario();
        s.Pools();
        s.Team("COORDINACION_ORIGEN", OperationsOriginRouting.LclAirTeam);
        var pol = s.Point("CN");
        var poe = s.Point(entry);
        var pod = s.Point("CR", "SD");
        s.Leg(pol, poe, "MARITIME", entry == "PA" ? "ENTRY_TRANSFER" : "NONE");
        s.Leg(poe, pod, "ROAD", "FINAL");
        var transit = Guid.NewGuid();
        s.Legs[0].TransitStageId = transit;
        s.Legs[0].FromCountryCode = "CN";
        s.Legs[0].ToCountryCode = entry;
        if (entry == "PA") s.Legs[0].DestinationStageId = Guid.NewGuid();
        s.Legs[1].TransitStageId = transit;
        s.Legs[1].FromCountryCode = entry;
        s.Legs[1].ToCountryCode = "CR";
        s.Legs[1].DestinationStageId = Guid.NewGuid();
        var scope = new QuotedRoutingScope(1, "FOB", null, "IMPORT", shipment, "MARITIME", pol, poe, pod,
            null, null, null, null, [], [], false, true, true, false, false, false, false, []);
        var plan = OperationsDynamicRoutingPlan.Build(s.Case, OperationsCommercialRoutingScope.Resolve(scope),
            s.Legs, s.Locations, s.Teams, [], s.Services, opening: true);
        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        CollectionAssert.AreEqual(expected.Split(','), plan.Stages.Select(x => x.Kind).ToArray());
        CollectionAssert.AreEqual(s.Legs.Select(x => x.Id).ToArray(), plan.Segments.Select(x => x.Id).ToArray());
        Assert.AreEqual(pod.Id, plan.Stages.Last(stage => stage.Kind != OperationsDynamicRoutingPlan.Transversal).LocationId);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MultipleExplicitHubsAndRegionalOnwardRespectCommercialScope(bool freight)
    {
        var s = new Scenario(); s.Pools();
        var cn=s.Point("CN"); var pa=s.Point("PA"); var cr=s.Point("CR"); var hn=s.Point("HN","SD");
        s.Leg(cn,pa,"MARITIME","ENTRY_TRANSFER");
        s.Leg(pa,cr,"ROAD","ENTRY_TRANSFER","FTL"); s.Leg(cr,hn,"ROAD","FINAL","FTL");
        var plan=s.Plan(cn,pa,hn,freight);
        Assert.IsFalse(plan.RequiresReview,string.Join(",",plan.ReviewReasons));
        CollectionAssert.AreEqual(new[]{"PA","CR"},plan.Stages.Where(x=>x.Kind=="HUB").Select(x=>x.Country).ToArray());
        Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam,plan.Stages.Last().TeamName);
        Assert.AreEqual(freight,plan.Stages.Any(x=>x.Kind=="ORIGIN"));
        Assert.IsTrue(plan.Stages.Any(x=>x.Department=="TRANSITO"));
        Assert.HasCount(plan.Stages.Length,plan.Stages.Select(x=>x.Id).Distinct());
        CollectionAssert.AreEqual(plan.Stages.Select(x=>x.Id).ToArray(),s.Plan(cn,pa,hn,freight).Stages.Select(x=>x.Id).ToArray());
    }

    [TestMethod]
    [DataRow("GT")]
    [DataRow("HN")]
    [DataRow("NI")]
    [DataRow("SV")]
    [DataRow("BZ")]
    public void RegionalRoadUsesOneTeamWithoutTransfers(string country)
    {
        var s = new Scenario(); s.Pools(); var cr=s.Point("CR","SD"); var other=s.Point(country,"SD");
        s.Leg(cr,other,"ROAD","FINAL");
        var result=s.Plan(cr,other,other,true,"FTL","ROAD");
        Assert.IsFalse(result.RequiresReview);
        Assert.IsTrue(result.Stages.All(x=>x.TeamName==OperationsOriginRouting.CentralAmericaTeam && !x.RequiresTeamTransfer));
        Assert.HasCount(1,result.ParticipatingTeamIds);
        CollectionAssert.AreEqual(new[] { "ORIGIN", "TRANSVERSAL", "DESTINATION" }, result.Stages.Select(stage => stage.Kind).ToArray());
        var origin = result.Stages[0];
        var transit = result.Stages[1];
        var destination = result.Stages[2];
        Assert.AreEqual(cr.Id, origin.LocationId);
        Assert.AreEqual(other.Id, destination.LocationId);
        Assert.AreEqual(origin.Id, destination.PreviousStageId);
        Assert.IsNull(transit.PreviousStageId);
        Assert.AreEqual(s.Legs.Single().Id, transit.LegId);
        Assert.HasCount(3, result.Stages.Select(stage => stage.Id).Distinct().ToArray());
        Assert.HasCount(1, result.Segments);
    }

    [TestMethod]
    public void NoHubFromPortCallAndExternalDirectTracksTransit()
    {
        var s=new Scenario(); s.Pools(); var cn=s.Point("CN"); var pa=s.Point("PA"); var cr=s.Point("CR");
        s.Leg(cn,pa,"MARITIME"); s.Leg(pa,cr,"MARITIME","FINAL");
        var result=s.Plan(cn,cr,cr,false);
        CollectionAssert.AreEqual(new[] { OperationsDynamicRoutingPlan.Transversal, OperationsDynamicRoutingPlan.Transversal, "DESTINATION" },
            result.Stages.Select(s => s.Kind).ToArray());
        Assert.HasCount(2, result.Segments);
        Assert.IsTrue(result.Stages.All(s => s.PreviousStageId is null));
        Assert.AreEqual("Operaciones Costa Rica", result.Stages[^1].TeamName);
    }

    [TestMethod]
    public void RepeatedCountryHubsHaveDifferentIdentityAndNoDuplicateTeamTransfer()
    {
        var s=new Scenario(); s.Pools(); var cn=s.Point("CN"); var p1=s.Point("PA"); var p2=s.Point("PA"); var cr=s.Point("CR");
        s.Leg(cn,p1,"MARITIME","ENTRY_TRANSFER"); s.Leg(p1,p2,"ROAD","ENTRY_TRANSFER","FTL"); s.Leg(p2,cr,"ROAD","FINAL","FTL");
        var result=s.Plan(cn,p1,cr);
        var hubs=result.Stages.Where(x=>x.Kind=="HUB").ToArray();
        Assert.HasCount(2,hubs); Assert.AreNotEqual(hubs[0].Id,hubs[1].Id);
        Assert.AreEqual(hubs[0].TeamId,hubs[1].TeamId);
    }

    [TestMethod]
    public void UnverifiedHubAndDiscontinuousRoutesFailClosed()
    {
        var s=new Scenario(); s.Pools(); var cn=s.Point("CN"); var pa=s.Point("PA"); var cr=s.Point("CR");
        s.Leg(cn,pa,"MARITIME","ENTRY_TRANSFER"); s.Leg(pa,cr,"ROAD","FINAL","FTL"); s.Services.Clear();
        var result=s.Plan(cn,pa,cr);
        Assert.IsTrue(result.RequiresReview); Assert.IsEmpty(result.Stages);
        CollectionAssert.Contains(result.ReviewReasons,"HUB_SERVICE_UNVERIFIED");
        s.Services.Add(s.Legs[0].DestinationServiceLineId!.Value); s.Legs[1].FromLocationId=cn.Id;
        result=s.Plan(cn,pa,cr); CollectionAssert.Contains(result.ReviewReasons,"ROUTE_DISCONTINUITY");
    }

    [TestMethod]
    public void ExternalFreightMayStartAtVerifiedEntryWithoutInventingInboundLeg()
    {
        var s=new Scenario(); s.Pools(); var cn=s.Point("CN"); var pa=s.Point("PA"); var cr=s.Point("CR");
        s.Leg(pa,cr,"ROAD","FINAL","FTL");
        var service=Guid.NewGuid(); s.Services.Add(service);
        var result=s.Plan(cn,pa,cr,false,entryService:service);
        Assert.IsFalse(result.RequiresReview,string.Join(",",result.ReviewReasons));
        Assert.AreEqual("HUB",result.Stages.First().Kind);
        Assert.AreEqual(service,result.Stages.First().HubServiceLineId);
        Assert.HasCount(1,result.Segments);
        Assert.AreEqual(pa.Id,result.Segments[0].FromLocationId);
    }

    [TestMethod]
    [DataRow("PA","CR","FTL")]
    [DataRow("CR","PA","FTL")]
    [DataRow("CR","PA","LTL")]
    public void DirectPanamaCostaRicaRoadUsesCoverageAtEachEndpoint(string from,string to,string mode)
    {
        var s=new Scenario(); s.Pools(); var origin=s.Point(from,"SD"); var destination=s.Point(to,"SD");
        s.Leg(origin,destination,"ROAD","FINAL",mode);
        var result=s.Plan(origin,destination,destination,true,mode,"ROAD");
        Assert.AreEqual(from == "CR" ? OperationsOriginRouting.CentralAmericaTeam : "Operaciones Panamá",
            result.Stages.First().TeamName);
        Assert.IsFalse(result.RequiresReview,string.Join(",",result.ReviewReasons));
        Assert.HasCount(2,result.ParticipatingTeamIds);
        Assert.IsTrue(result.Stages.Last().RequiresTeamTransfer);
        Assert.AreEqual(to=="PA"?"Operaciones Panamá":"Operaciones Costa Rica",result.Stages.Last().TeamName);
    }

    [TestMethod]
    public void MissingCostaRicaHubIsReviewNotInvented()
    {
        var s=new Scenario(); s.Pools(); var cn=s.Point("CN"); var pa=s.Point("PA"); var hn=s.Point("HN","SD");
        s.Leg(cn,pa,"MARITIME","ENTRY_TRANSFER"); s.Leg(pa,hn,"ROAD","FINAL","FTL");
        var result=s.Plan(cn,pa,hn);
        Assert.IsTrue(result.RequiresReview);
        CollectionAssert.Contains(result.ReviewReasons,"PANAMA_CR_HUB_REQUIRED");
        Assert.IsFalse(result.Stages.Any(x=>x.Kind=="HUB" && x.Country=="CR"));
    }

    [TestMethod]
    [DataRow("FCL", "FOB", "CN", "CR", false)]
    [DataRow("LCL", "CPT", "CN", "CR", true)]
    public void ConfiguredCoverageUsesSpecificityThenPriority(string mode, string term, string from, string to, bool tie)
    {
        var s = new Scenario();
        var pol = s.Point(from);
        var poe = s.Point(to);
        var generic = s.Team("TRANSITO", "Pool general");
        var route = s.Team("TRANSITO", "Pool de ruta");
        var second = s.Team("TRANSITO", "Segundo pool de ruta");
        var scope = new QuotedRoutingScope(1, term, null, "IMPORT", mode, "MARITIME", pol, poe, null,
            null, null, null, null, [], [], false, false, true, false, false, false, false, []);
        var plan = OperationsDynamicRoutingPlan.Build(s.Case, OperationsCommercialRoutingScope.Resolve(scope), [],
            s.Locations, s.Teams, [
                new() { TeamId = generic.Id, DepartmentCode = "TRANSITO", Priority = 50 },
                new() { TeamId = route.Id, DepartmentCode = "TRANSITO", ModalityCode = mode, OriginCountryCode = from, Priority = 10 },
                new() { TeamId = second.Id, DepartmentCode = "TRANSITO", ModalityCode = mode, OriginCountryCode = from, Priority = tie ? 10 : 9 }
            ], s.Services, opening: true);
        Assert.AreEqual(tie ? (Guid?)null : route.Id, plan.Stages.Single(x => x.Kind == "TRANSIT").TeamId);
    }

    [TestMethod]
    public void MissingOrForeignTeamNeverBecomesOwner()
    {
        var s=new Scenario(); var cn=s.Point("CN"); var cr=s.Point("CR");
        s.Team("COSTA_RICA","Operaciones Costa Rica").CompanyId=Guid.NewGuid();
        var result=s.Plan(cn,cr,cr,false);
        Assert.IsTrue(result.RequiresReview); Assert.IsTrue(result.Stages.All(s => s.TeamId is null));
    }
}
