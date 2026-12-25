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
        Assert.AreEqual(freight,plan.Stages.Any(x=>x.Department=="TRANSITO"));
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
    }

    [TestMethod]
    public void NoHubFromPortCallAndExternalDirectOnlyDestination()
    {
        var s=new Scenario(); s.Pools(); var cn=s.Point("CN"); var pa=s.Point("PA"); var cr=s.Point("CR");
        s.Leg(cn,pa,"MARITIME"); s.Leg(pa,cr,"MARITIME","FINAL");
        var result=s.Plan(cn,cr,cr,false);
        Assert.HasCount(1,result.Stages);
        Assert.AreEqual("DESTINATION",result.Stages[0].Kind);
        Assert.AreEqual("Operaciones Costa Rica",result.Stages[0].TeamName);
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
    [DataRow("PA","CR")]
    [DataRow("CR","PA")]
    public void DirectPanamaCostaRicaRoadUsesLocalTeams(string from,string to)
    {
        var s=new Scenario(); s.Pools(); var origin=s.Point(from,"SD"); var destination=s.Point(to,"SD");
        s.Leg(origin,destination,"ROAD","FINAL","LTL");
        var result=s.Plan(origin,destination,destination,true,"LTL","ROAD");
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
    public void MissingOrForeignTeamNeverBecomesOwner()
    {
        var s=new Scenario(); var cn=s.Point("CN"); var cr=s.Point("CR");
        s.Team("COSTA_RICA","Operaciones Costa Rica").CompanyId=Guid.NewGuid();
        var result=s.Plan(cn,cr,cr,false);
        Assert.IsTrue(result.RequiresReview); Assert.IsNull(result.Stages.Single().TeamId);
    }
}
