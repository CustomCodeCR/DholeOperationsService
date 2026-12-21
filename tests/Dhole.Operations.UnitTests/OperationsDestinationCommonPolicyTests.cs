using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Policy = Dhole.Operations.Domain.Services.OperationsDestinationCommonPolicy;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsDestinationCommonPolicyTests
{
    private static Policy.Scope Scope(Guid stage,Guid notice) => new("leg",stage,Guid.NewGuid(),"CR","FINAL","MARITIME",
        Guid.NewGuid(),"Terminal",new DateTimeOffset(2026,12,10,8,0,0,TimeSpan.Zero),new DateTimeOffset(2026,12,10,9,0,0,TimeSpan.Zero),
        notice,true,true,true,true,true,true,true,false,["MSCU1234567"],5,["Bodega cliente"],[Guid.NewGuid().ToString("D")]);
    private static OperationsDocument Doc(Guid stage,string type,string status="APPROVED")=>new()
    {OwnerStageId=stage,AccessClass=OperationsDocumentPolicy.Operational,DocumentTypeCode=type,Status=status};
    private static readonly DateTimeOffset Now=new(2026,12,12,12,0,0,TimeSpan.Zero);

    [TestMethod]
    public void ConfirmedHistoricalArrivalDoesNotRequireInventingAnEtaForArrivalNotice()
    {
        var notice = Guid.NewGuid();
        var scope = Scope(Guid.NewGuid(), notice) with { Country = "PA", Kind = "ENTRY_TRANSFER", Eta = null };
        var document = Doc(notice, "ARRIVAL_NOTICE", "PENDING_REVIEW");
        var data = Policy.Empty();
        bool NoticeReady(Policy.Scope current, OperationsDocument[] documents) =>
            Policy.Evaluate(current, data, documents, [], [], Now).Single(c => c.Code == "DES-01").Complete;
        Assert.IsTrue(NoticeReady(scope, [document]));
        Assert.IsFalse(NoticeReady(scope, []));
        Assert.IsFalse(NoticeReady(scope with { Arrival = null }, [document]));
        Assert.IsFalse(NoticeReady(scope with { Arrival = Now.AddDays(1) }, [document]));
        document.Status = "REJECTED";
        Assert.IsTrue(NoticeReady(scope, [document]));
        document.Status = "REMOVED";
        Assert.IsFalse(NoticeReady(scope, [document]));
    }

    [TestMethod]
    public void FreeDaysRequireExplicitCountingAndApprovedOverride()
    {
        var stage=Guid.NewGuid();
        var scope=Scope(stage,Guid.NewGuid());
        var unit=new Policy.Unit("MSCU1234567",new DateOnly(2026,12,10),"CALENDAR_INCLUSIVE",null,null,null,null,null,null);
        var status=Policy.FreeDays(scope,unit,[],new DateOnly(2026,12,12));
        Assert.AreEqual(new DateOnly(2026,12,14),status.Expiry);
        Assert.AreEqual(2,status.Remaining);
        Assert.AreEqual(new DateOnly(2026,12,15),Policy.FreeDays(scope,unit with {Counting="CALENDAR_EXCLUSIVE"},[],new DateOnly(2026,12,12)).Expiry);
        var evidence=Doc(stage,"FREE_DAYS_CONDITION");
        var custom=unit with {AuthorizedDays=10,ConditionDocumentId=evidence.Id};
        Assert.IsNull(Policy.FreeDays(scope,custom,[],new DateOnly(2026,12,12)).Expiry);
        Assert.AreEqual(new DateOnly(2026,12,19),Policy.FreeDays(scope,custom,[evidence],new DateOnly(2026,12,12)).Expiry);
        Assert.AreEqual("EXPIRED",Policy.FreeDays(scope,unit,[],new DateOnly(2026,12,16)).Alert);
    }

    [TestMethod]
    public void CommonChecklistUsesEveryApplicableFactAndReopensIfEvidenceChanges()
    {
        var stage=Guid.NewGuid(); var notice=Guid.NewGuid(); var docsStage=Guid.NewGuid();
        var scope=Scope(stage,notice);
        var release=Doc(docsStage,"DOCUMENTARY_RELEASE");
        var arrival=Doc(notice,"ARRIVAL_NOTICE","PENDING_REVIEW");
        var customs=Doc(stage,"CUSTOMS_RELEASE");
        var delivery=Doc(stage,"PROOF_OF_DELIVERY");
        var equipment=Doc(stage,"EQUIPMENT_RETURN_PROOF");
        var deconsolidation=Doc(stage,"WAREHOUSE_RECEIPT");
        var docs=new[]{release,arrival,customs,delivery,equipment,deconsolidation};
        var stages=new[]{new OperationsCaseStage{Id=docsStage,DepartmentCode="DOCUMENTACION",Status="IN_PROGRESS"}};
        var tasks=new[]{new OperationsCaseTask{CaseStageId=docsStage,RuleCode="DOC_2027_RELEASE",Status="COMPLETED"}};
        var fields=new Dictionary<string,string>{
            ["PREALERT_REFERENCE"]="Recibida",["DOCUMENT_REVIEW_REFERENCE"]="Revisada",["ETA_CONFIRMATION_REFERENCE"]="Confirmada",["CLIENT_ARRIVAL_NOTICE_REFERENCE"]="Aviso",["ARRIVAL_COORDINATION_REFERENCE"]="Coordinada",["CARGO_RELEASE_REFERENCE"]="Liberada",["FINAL_COST_REVIEW_REFERENCE"]="Revisados",
            ["DISCHARGE_DATE"]="2026-12-10",["WAREHOUSE"]=Guid.NewGuid().ToString(),["ACTUAL_WAREHOUSE_ENTRY"]="2026-12-10",["WAREHOUSE_ENTRY_REFERENCE"]="Ingreso",
            ["ACTUAL_DECONSOLIDATION"]="2026-12-11",["DECONSOLIDATION_REFERENCE"]="Desconsolidado",["CUSTOMS_AGENCY"]=Guid.NewGuid().ToString(),
            ["CUSTOMS_DECLARATION"]="D-1",["CUSTOMS_SUBMISSION_DATE"]="2026-12-10",["CUSTOMS_RELEASE_DATE"]="2026-12-11",["CUSTOMS_STATUS"]="RELEASED",
            ["CUSTOMS_RELEASE_PROOF"]=customs.Id.ToString(),["LOCAL_CARRIER"]=Guid.NewGuid().ToString(),["PICKUP_LOCATION"]=Guid.NewGuid().ToString(),
            ["DELIVERY_ADDRESS"]=scope.Addresses[0],["DELIVERY_CONTACT"]=scope.ContactIds[0],["PLANNED_PICKUP"]="2026-12-11",["PLANNED_DELIVERY"]="2026-12-12",
            ["ACTUAL_PICKUP"]="2026-12-11",["ACTUAL_DELIVERY"]="2026-12-12",["DELIVERY_PROOF"]=delivery.Id.ToString(),["INCIDENT_STATUS"]="NONE",
            ["WAREHOUSE_TYPE"]="FISCAL",["RECEIVED_PACKAGES"]="10",["RECEIPT_DIFFERENCES"]="Sin diferencias",
            ["DECONSOLIDATION_PROOF"]=deconsolidation.Id.ToString(),["LOCAL_COORDINATION_STATUS"]="NONE"};
        var unit=new Policy.Unit(scope.EquipmentNumbers[0],new DateOnly(2026,12,10),"CALENDAR_INCLUSIVE",null,null,new DateOnly(2026,12,12),new DateOnly(2026,12,12),Guid.NewGuid(),equipment.Id);
        var progress=new Policy.Progress(fields,[unit],Now,true);
        Assert.IsTrue(Policy.ValidInput(scope,fields,[unit],Now));
        var checks=Policy.Evaluate(scope,progress,docs,stages,tasks,Now);
        Assert.HasCount(26,checks);
        Assert.IsTrue(checks.All(c=>c.Complete));
        delivery.Status="REJECTED";
        Assert.IsTrue(Policy.Evaluate(scope,progress,docs,stages,tasks,Now).Single(c=>c.Code=="DES-08").Complete);
        delivery.Status="REMOVED";
        checks=Policy.Evaluate(scope,progress,docs,stages,tasks,Now);
        Assert.IsFalse(checks.Single(c=>c.Code=="DES-08").Complete);
        Assert.IsFalse(checks.Single(c=>c.Code=="CRC-04").Complete);
        Assert.IsFalse(checks.Single(c=>c.Code=="DES-12").Complete);
        fields["ACTUAL_DELIVERY"]="2026-12-09";
        Assert.IsFalse(Policy.ValidInput(scope,fields,[unit],Now));
    }

    [TestMethod]
    public void CostaRicaRequirementsAreCountryAndServiceScoped()
    {
        var scope = Scope(Guid.NewGuid(),Guid.NewGuid());
        var fields = Policy.Fields(scope);
        Assert.IsTrue(fields.Any(f => f.Code == "WAREHOUSE_TYPE"));
        Assert.IsTrue(fields.Any(f => f.Code == "DECONSOLIDATION_PROOF"));
        Assert.IsFalse(Policy.ValidInput(scope,new() {["RECEIVED_PACKAGES"]="-1"},[],Now));
        Assert.IsFalse(Policy.ValidInput(scope,new() {["RECEIVED_PACKAGES"]="1.5"},[],Now));
        Assert.IsTrue(Policy.ValidInput(scope,new() {["RECEIVED_PACKAGES"]="0",["WAREHOUSE_TYPE"]="FISCAL"},[],Now));
        var noServices = scope with {Warehouse=false,Deconsolidation=false,Customs=false,Delivery=false,Equipment=false};
        var checks = Policy.Evaluate(noServices,Policy.Empty(),[],[],[],Now);
        Assert.IsFalse(checks.Any(c=>c.Code is "CRC-01" or "CRC-02" or "CRC-03" or "CRC-04" or "CRC-05"));
        Assert.IsTrue(checks.Any(c=>c.Code=="CRC-06"));
        Assert.IsTrue(checks.Any(c=>c.Code=="CRC-07"));
        var panama = scope with {Country="PA"};
        Assert.IsFalse(Policy.Fields(panama).Any(f=>f.Code=="WAREHOUSE_TYPE"));
        Assert.IsFalse(Policy.Evaluate(panama,Policy.Empty(),[],[],[],Now).Any(c=>c.Code.StartsWith("CRC-")));
    }

    [TestMethod]
    public void PanamaTransferDoesNotRequireFinalDeliveryAndNeedsCurrentEvidence()
    {
        var scope=Scope(Guid.NewGuid(),Guid.NewGuid()) with {
            Country="PA",Kind="ENTRY_TRANSFER",Delivery=false,Customs=false,Equipment=false,
            Warehouse=false,Deconsolidation=false,Discharge=false
        };
        var fields=new Dictionary<string,string> {
            ["PA_CONNECTION_LOCATION"]=Guid.NewGuid().ToString("D"),
            ["PA_CONNECTION_DATE"]="2026-12-11",
            ["PA_CONNECTION_REFERENCE"]="Conexión coordinada",
            ["INCIDENT_STATUS"]="NONE"
        };
        Assert.IsTrue(Policy.ValidInput(scope,fields,[],Now));
        var checks=Policy.Evaluate(scope,new(fields,[],Now,false),[],[],[],Now);
        Assert.IsTrue(checks.Single(c=>c.Code=="PAN-07").Complete);
        Assert.IsTrue(checks.Single(c=>c.Code=="PAN-10").Complete);
        Assert.IsFalse(checks.Any(c=>c.Code is "PAN-01" or "PAN-06" or "PAN-09" or "DES-08"));
        fields.Remove("PA_CONNECTION_REFERENCE");
        Assert.IsFalse(Policy.Evaluate(scope,new(fields,[],Now,false),[],[],[],Now).Single(c=>c.Code=="PAN-10").Complete);
        fields["PA_CONNECTION_DATE"]="2026-12-13";
        Assert.IsFalse(Policy.ValidInput(scope,fields,[],Now));
        Assert.IsFalse(Policy.Fields(scope with {Country="CR"}).Any(f=>f.Code.StartsWith("PA_")));
        Assert.IsFalse(Policy.Fields(scope with {Kind="FINAL"}).Any(f=>f.Code.StartsWith("PA_CONNECTION_")));
    }

    [TestMethod]
    public void PanamaSpecificChecksRequireDocumentsAndScope()
    {
        var stage=Guid.NewGuid();
        var scope=Scope(stage,Guid.NewGuid()) with {Country="PA",PanamaRequired=["TI","DMC","TRANSFER","ZLC"],
            LocalServices=[new(Guid.NewGuid().ToString("D"),"Servicio local")]};
        var ti=Doc(stage,"PA_INTERNAL_TRANSIT");
        var dmc=Doc(stage,"PA_DMC_ENTRY");
        var transfer=Doc(stage,"PA_TRANSFER_PROOF");
        var support=Doc(stage,"PA_SETTLEMENT_SUPPORT");
        var location=Guid.NewGuid().ToString("D");
        var fields=new Dictionary<string,string>{
            ["PA_ZLC_WAREHOUSE"]=location,["PA_ZLC_ENTRY"]="2026-12-10",["PA_ZLC_ENTRY_REF"]="Ingreso",["PA_ZLC_EXIT"]="2026-12-11",
            ["PA_TI_NUMBER"]="TI-1",["PA_TI_REQUEST"]="2026-12-10",["PA_TI_APPROVAL"]="2026-12-10",["PA_TI_EXECUTION"]="2026-12-11",["PA_TI_STATUS"]="EXECUTED",["PA_TI_ORIGIN"]=location,["PA_TI_DESTINATION"]=location,["PA_TI_DOCUMENT"]=ti.Id.ToString("D"),["PA_TI_RESULT"]="Ejecutado",
            ["PA_DMC_NUMBER"]="DMC-1",["PA_DMC_REGISTER"]="2026-12-10",["PA_DMC_STATUS"]="APPROVED",["PA_DMC_APPROVAL"]="2026-12-11",["PA_DMC_DOCUMENT"]=dmc.Id.ToString("D"),["PA_DMC_RESULT"]="Aprobado",
            ["PA_TRANSFER_REFERENCE"]="T-1",["PA_TRANSFER_ORIGIN"]=location,["PA_TRANSFER_DESTINATION"]=location,["PA_TRANSFER_PROVIDER"]=location,["PA_TRANSFER_PLANNED"]="2026-12-10",["PA_TRANSFER_ACTUAL"]="2026-12-11",["PA_TRANSFER_DOCUMENT"]=transfer.Id.ToString("D"),["PA_TRANSFER_RESULT"]="Realizado",
            ["PA_SETTLEMENT_SERVICES"]=scope.LocalServices![0].Value,["PA_SETTLEMENT_SUPPORTS"]=support.Id.ToString("D"),["PA_SETTLEMENT_DATE"]="2026-12-11",["PA_SETTLEMENT_RESULT"]="VALIDATED",["PA_SETTLEMENT_NOTE"]="Validación operativa"
        };
        Assert.IsTrue(Policy.ValidInput(scope,fields,[],Now));
        var progress=new Policy.Progress(fields,[],Now,true);
        var docs=new[]{ti,dmc,transfer,support};
        var checks=Policy.Evaluate(scope,progress,docs,[],[],Now);
        Assert.IsTrue(checks.Where(c=>c.Code is "PAN-03" or "PAN-04" or "PAN-05" or "PAN-08").All(c=>c.Complete));
        fields["PA_SETTLEMENT_EXTRA"]=Guid.NewGuid().ToString("D");
        Assert.IsFalse(Policy.Evaluate(scope,progress,docs,[],[],Now).Single(c=>c.Code=="PAN-08").Complete);
        var authorization=Doc(stage,"PA_EXTRA_COST_AUTHORIZATION");
        fields["PA_SETTLEMENT_EXTRA_PROOF"]=authorization.Id.ToString("D");
        Assert.IsTrue(Policy.Evaluate(scope,progress,[..docs,authorization],[],[],Now).Single(c=>c.Code=="PAN-08").Complete);
        ti.Status="REJECTED";
        Assert.IsTrue(Policy.Evaluate(scope,progress,docs,[],[],Now).Single(c=>c.Code=="PAN-03").Complete);
        ti.Status="REMOVED";
        Assert.IsFalse(Policy.Evaluate(scope,progress,docs,[],[],Now).Single(c=>c.Code=="PAN-03").Complete);
        fields["PA_TI_EXECUTION"]="2026-12-13";
        Assert.IsFalse(Policy.ValidInput(scope,fields,[],Now));
        fields["PA_TI_EXECUTION"]="2026-12-11";fields["PA_SETTLEMENT_SERVICES"]=Guid.NewGuid().ToString("D");
        Assert.IsFalse(Policy.ValidInput(scope,fields,[],Now));
    }

    [TestMethod]
    public void PanamaLocalExportIsExplicitAndSupportsRoad()
    {
        var operation=new OperationsCase{OriginCountryCode="PA",DestinationCountryCode="CR",ModalityCode="FTL",OpeningDataJson="{\"shipmentType\":\"FTL\",\"transportType\":\"ROAD\"}"};
        var stage=new OperationsCaseStage{DepartmentCode="PANAMA",Status="READY"};
        Assert.IsTrue(Policy.PanamaExport(operation));
        Assert.IsEmpty(Policy.Scopes(operation,stage,[],[],[stage]));
        stage.DestinationCommonJson=Policy.Serialize(new(){[Policy.LocalExportKey]=Policy.Empty()});
        var scope=Policy.Scopes(operation,stage,[],[],[stage]).Single();
        Assert.AreEqual("PA",scope.Country);
        Assert.AreEqual(Policy.LocalExportKind,scope.Kind);
        Assert.IsNull(scope.Arrival);
    }

    [TestMethod]
    public void CostaRicaLocalExportUsesExplicitStageWithoutInventingArrival()
    {
        var operation = new OperationsCase { OriginCountryCode="CR", DestinationCountryCode="US", ModalityCode="FCL", OpeningDataJson="{\"shipmentType\":\"FCL\",\"transportType\":\"MARITIME\"}" };
        var stage = new OperationsCaseStage { DepartmentCode="COSTA_RICA", Status="READY" };
        Assert.IsTrue(Policy.CostaRicaExport(operation));
        Assert.IsEmpty(Policy.Scopes(operation,stage,[],[],[stage]));
        stage.DestinationCommonJson=Policy.Serialize(new() { [Policy.LocalExportKey]=Policy.Empty() });
        var scope=Policy.Scopes(operation,stage,[],[],[stage]).Single();
        Assert.AreEqual(Policy.LocalExportKind,scope.Kind);
        Assert.IsNull(scope.Arrival);
        Assert.IsFalse(Policy.Evaluate(scope,Policy.Empty(),[],[],[],Now).Single(c=>c.Code=="CRC-08").Complete);
        var fields=new Dictionary<string,string> { ["EXPORT_LOCAL_DATE"]="2026-12-10",["EXPORT_HANDOFF_DATE"]="2026-12-11",["EXPORT_COORDINATION_NOTE"]="Gestión local registrada",["EXPORT_HANDOFF_REFERENCE"]="Transferencia a equipo autorizado" };
        Assert.IsTrue(Policy.ValidInput(scope,fields,[],Now));
        Assert.IsTrue(Policy.Evaluate(scope,new(fields,[],Now,true),[],[],[],Now).All(c=>c.Complete));
        fields["EXPORT_HANDOFF_DATE"]="2026-12-09";
        Assert.IsFalse(Policy.ValidInput(scope,fields,[],Now));
        operation.ModalityCode="FTL";
        operation.OpeningDataJson="{\"shipmentType\":\"FTL\",\"transportType\":\"ROAD\"}";
        Assert.IsFalse(Policy.CostaRicaExport(operation));
        Assert.IsEmpty(Policy.Scopes(operation,stage,[],[],[stage]));
        operation.ModalityCode="AIR";
        operation.OpeningDataJson="{\"shipmentType\":\"AIR\",\"transportType\":\"AIR\"}";
        Assert.IsTrue(Policy.CostaRicaExport(operation));
    }

    [TestMethod]
    public void IntermediatePortWithoutContractNeverCreatesScopeAndDirectFinalIsSupported()
    {
        var operation=new OperationsCase{OriginCountryCode="GT",DestinationCountryCode="CR",ModalityCode="FTL",OpeningDataJson="{\"shipmentType\":\"FTL\",\"transportType\":\"ROAD\"}"};
        var pa=new OperationsCaseStage{DepartmentCode="PANAMA",Status="READY"};
        var cr=new OperationsCaseStage{DepartmentCode="COSTA_RICA",Status="READY"};
        var origin=new OperationsCaseStage{DepartmentCode="COORDINACION_ORIGEN",Status="COMPLETED",TransitTrackingJson=System.Text.Json.JsonSerializer.Serialize(new TransitTracking([],Now.AddHours(-2),"Confirmed arrival evidence"))};
        Assert.IsEmpty(Policy.Scopes(operation,pa,[],[],[pa,cr,origin]));
        var direct=Policy.Scopes(operation,cr,[],[],[pa,cr,origin]);
        Assert.HasCount(1,direct);
        Assert.AreEqual("legacy",direct[0].Key);
        Assert.IsNotNull(direct[0].Arrival);
        var leg=new OperationsItineraryLeg{DestinationStageId=pa.Id,DestinationKind="ENTRY_TRANSFER",ToCountryCode="PA",TransportCode="MARITIME",Status="COMPLETED"};
        Assert.IsEmpty(Policy.Scopes(operation,pa,[leg],[],[pa,cr,origin]));
        Assert.IsEmpty(Policy.Scopes(operation,cr,[leg],[],[pa,cr,origin]));
    }

    [TestMethod]
    [DataRow("FCL","MARITIME")]
    [DataRow("LCL","MARITIME")]
    [DataRow("AIR","AIR")]
    [DataRow("FTL","ROAD")]
    [DataRow("LTL","ROAD")]
    public void FutureDestinationHasApplicableRulesWithoutFabricatedArrival(string modality,string transport)
    {
        var operation = new OperationsCase { OriginCountryCode = "CN", DestinationCountryCode = "CR",
            ModalityCode = modality, OpeningDataJson = System.Text.Json.JsonSerializer.Serialize(new {
                shipmentType = modality, transportType = transport, poeCatalogId = Guid.NewGuid(),
                podCatalogId = Guid.NewGuid(), pol = "Shanghai", poe = "Caldera", pod = "San José" }) };
        var stage = new OperationsCaseStage { DepartmentCode = "COSTA_RICA", Status = "WAITING_ARRIVAL" };
        var scope = Policy.Scopes(operation, stage, [], [], [stage]).Single();
        Assert.AreEqual("CR", scope.Country);
        Assert.IsNull(scope.Arrival);
        Assert.IsFalse(scope.Customs);
        Assert.IsFalse(scope.Delivery);
        var checks = Policy.StageChecks(operation, stage, [], [], [stage], [], [], Now);
        Assert.IsTrue(checks.Any(c => c.Code == "DES-02" && !c.Complete));
        Assert.IsFalse(checks.Any(c => c.Code is "DES-06" or "DES-07" or "DES-08"));
        Assert.AreEqual("WAITING_ARRIVAL", stage.Status);
    }
    [TestMethod]
    public void ProgressiveDestinationChecksOnlyChangedFactsAndTheirDependencies()
    {
        var scope=Scope(Guid.NewGuid(),Guid.NewGuid());
        var fields=new Dictionary<string,string> { ["WAREHOUSE"]="historical-reference", ["PLANNED_PICKUP"]="2026-12-11",["PLANNED_DELIVERY"]="2026-12-12" };
        var baseline=new Policy.Progress(fields,[],Now,false);
        var changes=new Dictionary<string,string>(fields) { ["DELIVERY_NOTES"]="Avance parcial" };
        Assert.IsTrue(Policy.ValidInput(scope,changes,[],Now,baseline));
        Assert.IsFalse(Policy.ValidInput(scope,changes,[],Now));
        changes["PLANNED_DELIVERY"]="2026-12-09";
        Assert.IsFalse(Policy.ValidInput(scope,changes,[],Now,baseline));
    }
}
