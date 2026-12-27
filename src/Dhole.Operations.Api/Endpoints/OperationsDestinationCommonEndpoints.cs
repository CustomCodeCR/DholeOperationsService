using System.Data;
using System.Text.Json;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Policy = Dhole.Operations.Domain.Services.OperationsDestinationCommonPolicy;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>Shared destination records, scoped to persisted stages and explicit legs (or the actual direct final stage).
/// Draft saves never finalize a stage, update the quote or fabricate a local operation from a port call.</summary>
public static class OperationsDestinationCommonEndpoints
{
    public sealed record SaveRequest(long ExpectedCaseVersion,long ExpectedStageVersion,
        Dictionary<string,string> Fields,Policy.Unit[]? Units,bool Validate,bool SavePartialOnValidationFailure=false,bool Partial=false);
    private static bool Has(HttpContext http,string scope)=>OperationsCaseAccess.HasScope(http.User,scope);
    private static bool Open(OperationsCase operation)=>operation.Status is "ACTIVE" or "OPEN" or "APERTURA_VALIDADA";
    private static bool Permitted(HttpContext http,string country,bool write,string department)
    {
        if(department==Policy.RegionalCrDepartment)
            return Has(http,"operations.destination.read") && (!write || Has(http,"operations.destination.update")) &&
                (Has(http,Policy.RegionalCrScope)||Has(http,"operations.destination.all"));
        var legacy=country=="CR"?"operations.costa-rica.manage":country=="PA"?"operations.panama.manage":null;
        return legacy is not null && Has(http,legacy) ||
            Has(http,"operations.destination.read") && (!write || Has(http,"operations.destination.update")) &&
            (Has(http,"operations.destination.all") || Has(http,"operations.destination."+country.ToLowerInvariant()));
    }
    private static async Task<bool> CanRead(OperationsCase operation,OperationsCaseStage stage,HttpContext http,
        OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)
    {
        if(OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode) is not { } country) return false;
        if (stage is OperationsRoutingExecutionStage routing)
            return await access.CanAccessRoutingStageAsync(routing, http.User, false, ct);
        if (OperationsCaseAccess.IsSystemAdministrator(http.User) || OperationsCaseAccess.HasGlobalCaseAccess(http.User)) return true; // caller already verified case ACL
        if (!Permitted(http,country,false,stage.DepartmentCode)) return false;
        return await access.CanReadStageInstanceAsync(operation.Id,stage.Id,http.User,ct);
    }
    private static async Task<bool> CanEdit(OperationsCase operation,OperationsCaseStage stage,HttpContext http,OperationsCaseAccess access,CancellationToken ct)=>
        Open(operation) && stage.Status is ("READY" or "IN_PROGRESS") &&
        (stage is OperationsRoutingExecutionStage routing
            ? await access.CanAccessRoutingStageAsync(routing, http.User, true, ct)
            : OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode) is { } country &&
                Permitted(http,country,true,stage.DepartmentCode) &&
                await access.CanEditAssignedStageAsync(stage.Id,http.User,ct));

    internal sealed record CaseData(OperationsCaseStage[] Stages,OperationsItineraryLeg[] Legs,OperationsCaseServiceLine[] Services,
        OperationsDocument[] Documents,OperationsCaseTask[] Tasks);
    internal static async Task<CaseData> ReadData(OperationsDbContext db,Guid id,CancellationToken ct)=>new(
        await db.StageInstances.AsNoTracking().Where(s=>s.CaseId==id).ToArrayAsync(ct),
        await db.ItineraryLegs.AsNoTracking().Where(l=>l.CaseId==id && l.Status!="CANCELLED").ToArrayAsync(ct),
        await db.CaseServiceLines.AsNoTracking().Where(s=>s.CaseId==id).ToArrayAsync(ct),
        await db.Documents.AsNoTracking().Where(d=>d.Status != "REMOVED" && d.CaseId==id && d.AccessClass==OperationsDocumentPolicy.Operational).Include(d=>d.Versions).ToArrayAsync(ct),
        await db.CaseTasks.AsNoTracking().Where(t=>t.CaseId==id).ToArrayAsync(ct));
    private static async Task<OperationsDestinationCatalog.Option[]> CostOptions(OperationsDbContext db,Guid id,HttpContext http,CancellationToken ct)
    {
        if(!Has(http,"operations.cost.read")) return [];
        var linked=await db.CaseQuoteLinks.AsNoTracking().Where(q=>q.CaseId==id).Select(q=>q.Id).ToArrayAsync(ct);
        var checks=await db.Set<OperationsCostCheck>().AsNoTracking().Where(c=>c.CaseId==id).Select(c=>new {c.Id,c.LineId}).ToArrayAsync(ct);
        var lines=await db.CaseQuoteCosts.AsNoTracking().Where(c=>linked.Contains(c.QuoteLinkId)).Select(c=>new {c.Id,c.Description}).ToArrayAsync(ct);
        return checks.Select(c=>new OperationsDestinationCatalog.Option(c.Id.ToString("D"),"Validación de costo · "+c.LineId))
            .Concat(lines.Select(c=>new OperationsDestinationCatalog.Option(c.Id.ToString("D"),c.Description))).DistinctBy(x=>x.Value).ToArray();
    }
    private static OperationsDestinationCatalog.Option[] DocOptions(Policy.Scope scope,string code,CaseData data)=>data.Documents
        .Where(d=>Policy.DocumentMatches(scope,code,d)).Select(d=>new OperationsDestinationCatalog.Option(d.Id.ToString("D"),
            d.Versions.OrderByDescending(v=>v.VersionNumber).FirstOrDefault()?.FileName??d.DocumentTypeCode)).ToArray();
    public sealed record CompleteRequest(long ExpectedCaseVersion,long ExpectedStageVersion);

    // Callers must enforce authorization, exact scope, concurrency and transaction before invoking.
    public static bool StartReadyStage(OperationsCaseStage stage,DateTimeOffset now)
    {
        if(stage.Status!="READY") return false;
        stage.Status="IN_PROGRESS";
        stage.StartedAtUtc??=now;
        return true;
    }
    private static readonly string[] DocumentCodes=["ARRIVAL_NOTICE","CUSTOMS_RELEASE_PROOF","DELIVERY_PROOF","RETURN_PROOF","FREE_DAYS_CONDITION","DECONSOLIDATION_PROOF","PA_ZLC_PROOF","PA_TI_DOCUMENT","PA_DMC_DOCUMENT","PA_TRANSFER_DOCUMENT","PA_SETTLEMENT_INVOICES","PA_SETTLEMENT_SUPPORTS","PA_SETTLEMENT_EXTRA_PROOF","PA_EXPORT_CUSTOMS_PROOF","REG_BORDER_DOCUMENT","REG_PICKUP_PROOF","REG_TAX_RECEIPT","CR_DUA_ANTICIPATED_DOCUMENT","CR_DUA_REDESTINATION_DOCUMENT","PA_EXIT_DMC_DOCUMENT","PA_EXIT_DUCA_T_DOCUMENT","PA_EXIT_DUCA_F_DOCUMENT","PA_EXIT_REEXPORT_DOCUMENT"];

    public static IEndpointRouteBuilder MapOperationsDestinationCommonEndpoints(this IEndpointRouteBuilder app)
    {
        var api=app.MapGroup("/api/operations/cases/{id:guid}/destination/common").RequireAuthorization();
        api.MapGet("",async (Guid id,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,IConfiguration config,CancellationToken ct)=>
        {
            if(!await access.CanReadAsync(id,http.User,ct)) return Results.Forbid();
            var operation=await db.Cases.AsNoTracking().SingleOrDefaultAsync(c=>c.Id==id,ct);
            if(operation is null) return Results.NotFound();
            var data=await ReadData(db,id,ct);
            var rows=new List<object>(); var now=DateTimeOffset.UtcNow;
            foreach(var stage in data.Stages)
            {
                if(!await CanRead(operation,stage,http,access,db,ct)) continue;
                var scopes=Policy.Scopes(operation,stage,data.Legs,data.Services,data.Stages);
                if(scopes.Length==0) continue;
                var read=await OperationsRelationalRead.DestinationAsync(db,id,stage.Id,stage.Version,stage.DestinationCommonJson,OperationsRelationalRead.Enabled(config,"Destination"),ct);
                var progress=Policy.Read(read.Payload);
                var canEdit=await CanEdit(operation,stage,http,access,ct);
                foreach(var planned in scopes)
                {
                    var value=progress.GetValueOrDefault(planned.Key)??Policy.Empty();
                    var scope=Policy.ApplyRecordedDates(planned,value);
                    var checks=Policy.Evaluate(scope,value,data.Documents,data.Stages,data.Tasks,now);
                    var documentation=data.Stages.SingleOrDefault(s=>s.DepartmentCode=="DOCUMENTACION");
                    var releaseTask=data.Tasks.FirstOrDefault(t=>t.CaseStageId==documentation?.Id && t.RuleCode=="DOC_2027_RELEASE" && t.Status=="COMPLETED");
                    var releaseDocs=data.Documents.Where(d=>documentation!=null && d.OwnerStageId==documentation.Id && Policy.IsReceivedDocument(d) &&
                        d.DocumentTypeCode is "DOCUMENTARY_RELEASE" or "DELIVERY_ORDER" or "TELEX_RELEASE" or "SEA_WAYBILL" or "ORIGINAL_BL")
                        .Select(d=>new {d.Id,label=d.Versions.OrderByDescending(v=>v.VersionNumber).FirstOrDefault()?.FileName??d.DocumentTypeCode}).ToArray();
                    var operationalStatus=OperationsOperationalProgressPolicy.Destination(scope,value,checks,now,
                        scope.LegId.HasValue ? data.Legs.Any(l=>l.Id==scope.LegId && l.DestinationExecutionJson!=null) : stage.Status=="COMPLETED");
                    rows.Add(new {scope,stageVersion=stage.Version,stageStatus=stage.Status,
                        canEdit=canEdit && (scope.LegId is null || data.Legs.Any(l=>l.Id==scope.LegId && l.DestinationExecutionJson==null)),
                        fields=Policy.Fields(scope),progress=value,checks,
                        operationalStatusCode=operationalStatus, operationalStatusLabel=OperationsOperationalStatusCatalog.All.FirstOrDefault(d=>d.Code==operationalStatus)?.Label,
                        documents=DocumentCodes.ToDictionary(code=>code,code=>DocOptions(scope,code,data)),
                        freeDays=value.Units.Select(u=>new {u.Number,details=Policy.FreeDays(scope,u,data.Documents,Policy.LocalDate(now,scope.Country))}),
                        documentaryRelease=new {confirmed=checks.Any(c=>c.Code=="DES-05"&&c.Complete),date=checks.Any(c=>c.Code=="DES-05"&&c.Complete)?releaseTask?.CompletedAtUtc:null,evidence=releaseDocs},
                        today=Policy.LocalDate(now,scope.Country)});
                }
            }
            http.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(new {caseId=id,caseVersion=operation.Version,sections=rows,costs=await CostOptions(db,id,http,ct)});
        });

        api.MapGet("/{stageId:guid}/{scopeKey}/options",async (Guid id,Guid stageId,string scopeKey,HttpContext http,
            OperationsCaseAccess access,OperationsDbContext db,OperationsDestinationCatalog catalog,CancellationToken ct)=>
        {
            if(!await access.CanReadAsync(id,http.User,ct)) return Results.Forbid();
            var operation=await db.Cases.AsNoTracking().SingleOrDefaultAsync(c=>c.Id==id,ct);
            if(operation is null) return Results.NotFound();
            var data=await ReadData(db,id,ct);
            var stage=data.Stages.SingleOrDefault(s=>s.Id==stageId);
            if(stage is null || !await CanRead(operation,stage,http,access,db,ct) || !await CanEdit(operation,stage,http,access,ct)) return Results.Forbid();
            var scope=Policy.Scopes(operation,stage,data.Legs,data.Services,data.Stages).SingleOrDefault(s=>s.Key==scopeKey);
            if(scope is null) return Results.NotFound();
            var kinds=Policy.Fields(scope).Select(f=>f.Kind).Where(k=>k is "location" or "warehouse" or "customs" or "carrier" or "agent" or "currency")
                .Concat(scope.Equipment?new[]{"location"}:Array.Empty<string>()).Distinct().ToArray();
            var options=new Dictionary<string,OperationsDestinationCatalog.Option[]>();
            var unavailable=new List<string>();
            foreach(var kind in kinds)
            {
                var values=await catalog.OptionsAsync(kind,scope.Country,http.Request.Headers.Authorization.ToString(),ct);
                if(values is null) unavailable.Add(kind); else options[kind]=values;
            }
            http.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(new {caseId=id,stageId,scopeKey,options,unavailable});
        });

        // A separate command cannot be mistaken for a draft replacement by older API deployments.
        api.MapPost("/{stageId:guid}/{scopeKey}/start",async (Guid id,Guid stageId,string scopeKey,CompleteRequest input,HttpContext http,
            OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>
        {
            var actor=OperationsCaseAccess.UserId(http.User);
            if(actor is null || !await access.CanReadAsync(id,http.User,ct)) return Results.Forbid();
            if(input.ExpectedCaseVersion<1 || input.ExpectedStageVersion<1) return Results.BadRequest();
            try
            {
                // Take the case lock before reading the versions committed by the previous writer.
                await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
                await OperationsStageChecklistGate.LockAsync(db,id,ct);
                var operation=await db.Cases.SingleOrDefaultAsync(c=>c.Id==id,ct);
                var stage=await db.StageInstances.SingleOrDefaultAsync(s=>s.CaseId==id&&s.Id==stageId,ct);
                if(operation is null || stage is null || !await CanRead(operation,stage,http,access,db,ct) || !await CanEdit(operation,stage,http,access,ct)) return Results.Forbid();
                if(operation.Version!=input.ExpectedCaseVersion || stage.Version!=input.ExpectedStageVersion)
                    return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});
                var data=await ReadData(db,id,ct);
                var scope=Policy.Scopes(operation,stage,data.Legs,data.Services,data.Stages).SingleOrDefault(s=>s.Key==scopeKey);
                if(scope is null || scope.LegId.HasValue && data.Legs.Any(l=>l.Id==scope.LegId&&l.DestinationExecutionJson!=null)) return Results.Forbid();
                if(StartReadyStage(stage,DateTimeOffset.UtcNow))
                {
                    stage.Version++;
                    OperationsAuditWriter.Case(db,id,stageId,actor.Value,"operations.destination.started",null,new {scopeKey,stage.Version});
                    await OperationsWorkflow2027Endpoints.Changed(db,operation,ct);
                }
                await tx.CommitAsync(ct);
                return Results.Ok(new {caseId=id,caseVersion=operation.Version,stageVersion=stage.Version});
            }
            catch(DbUpdateConcurrencyException) { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
            catch(PostgresException e) when(e.SqlState is "40001" or "40P01") { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
        });

        api.MapPost("/{stageId:guid}/{scopeKey}",async (Guid id,Guid stageId,string scopeKey,SaveRequest input,HttpContext http,
            OperationsCaseAccess access,OperationsDbContext db,OperationsDestinationCatalog catalog,CancellationToken ct)=>
        {
            var actor=OperationsCaseAccess.UserId(http.User);
            if(actor is null || !await access.CanReadAsync(id,http.User,ct)) return Results.Forbid();
            if(input.ExpectedCaseVersion<1 || input.ExpectedStageVersion<1) return Results.BadRequest();
            try
            {
                await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
                await OperationsStageChecklistGate.LockAsync(db,id,ct);
                var operation=await db.Cases.SingleOrDefaultAsync(c=>c.Id==id,ct);
                var stage=await db.StageInstances.SingleOrDefaultAsync(s=>s.CaseId==id&&s.Id==stageId,ct);
                if(operation is null || stage is null || !await CanRead(operation,stage,http,access,db,ct) || !await CanEdit(operation,stage,http,access,ct)) return Results.Forbid();
                if(operation.Version!=input.ExpectedCaseVersion || stage.Version!=input.ExpectedStageVersion)
                    return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});
                var data=await ReadData(db,id,ct);
                var scope=Policy.Scopes(operation,stage,data.Legs,data.Services,data.Stages).SingleOrDefault(s=>s.Key==scopeKey);
                if(scope is null || scope.LegId.HasValue && data.Legs.Any(l=>l.Id==scope.LegId&&l.DestinationExecutionJson!=null)) return Results.Forbid();
                var now=DateTimeOffset.UtcNow;
                var saved=Policy.Read(stage.DestinationCommonJson);
                var previous=saved.GetValueOrDefault(scopeKey)??Policy.Empty();
                if(input.Fields is null || input.Fields.Values.Any(value=>value is null || value.Length>2000) || (!input.Partial && input.Units is null) || (input.Partial && input.Validate))
                    return Results.BadRequest(new {code="OPERATIONS_DESTINATION_DATA_INVALID"});
                var fields=input.Partial ? new Dictionary<string,string>(previous.Fields,StringComparer.Ordinal) : new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(var (key,value) in input.Fields)
                {
                    if(string.IsNullOrWhiteSpace(value)) fields.Remove(key);
                    else fields[key]=value.Trim();
                }
                var units=input.Units??previous.Units;
                var suppliedFields=input.Fields.Keys.ToHashSet(StringComparer.Ordinal);
                if(suppliedFields.Any(key=>!Policy.Fields(scope).Any(field=>field.Code==key)) ||
                    !Policy.ValidInput(scope,fields,units,now,input.Partial?previous:null))
                    return Results.BadRequest(new {code="OPERATIONS_DESTINATION_DATA_INVALID"});
                bool FieldChanged(string key)=>!input.Partial || previous.Fields.GetValueOrDefault(key)!=fields.GetValueOrDefault(key);
                bool UnitChanged(Policy.Unit unit)=>!input.Partial || !previous.Units.Contains(unit);
                if(input.Partial && !suppliedFields.Any(FieldChanged) && units.SequenceEqual(previous.Units))
                    return Results.Ok(new {caseId=id,caseVersion=operation.Version,stageVersion=stage.Version,validated=previous.Validated,pending=Array.Empty<object>()});
                var options=new Dictionary<string,OperationsDestinationCatalog.Option[]>();
                async Task<bool> CatalogValid(string kind,string value)
                {
                    if(!options.TryGetValue(kind,out var rows))
                    {
                        var resolved=await catalog.OptionsAsync(kind,scope.Country,http.Request.Headers.Authorization.ToString(),ct);
                        if(resolved is null) return false;
                        rows=resolved; options[kind]=rows;
                    }
                    return rows.Any(x=>string.Equals(x.Value,value,StringComparison.OrdinalIgnoreCase));
                }
                var allowedCosts=await CostOptions(db,id,http,ct);
                foreach(var field in Policy.Fields(scope).Where(f=>fields.ContainsKey(f.Code)&&FieldChanged(f.Code)))
                {
                    var value=fields[field.Code];
                    if((field.Kind is "location" or "warehouse" or "customs" or "carrier" or "agent" or "currency") && !await CatalogValid(field.Kind,value))
                        return Results.Conflict(new {code="OPERATIONS_DESTINATION_CATALOG_UNVERIFIED",field=field.Code});
                    if(field.Kind=="document-list" && Policy.ReferenceIds(value).Any(id=>!DocOptions(scope,field.Code,data).Any(x=>string.Equals(x.Value,id,StringComparison.OrdinalIgnoreCase))))
                        return Results.Conflict(new {code="OPERATIONS_DESTINATION_DOCUMENT_UNVERIFIED",field=field.Code});
                    if(field.Kind=="cost-list" && Policy.ReferenceIds(value).Any(id=>!allowedCosts.Any(x=>string.Equals(x.Value,id,StringComparison.OrdinalIgnoreCase))))
                        return Results.Conflict(new {code="OPERATIONS_DESTINATION_COST_UNVERIFIED",field=field.Code});
                    if(field.Kind=="document" && !DocOptions(scope,field.Code,data).Any(x=>string.Equals(x.Value,value,StringComparison.OrdinalIgnoreCase)))
                        return Results.Conflict(new {code="OPERATIONS_DESTINATION_DOCUMENT_UNVERIFIED",field=field.Code});
                    if(field.Kind=="cost" && !(await CostOptions(db,id,http,ct)).Any(x=>string.Equals(x.Value,value,StringComparison.OrdinalIgnoreCase)))
                        return Results.Conflict(new {code="OPERATIONS_DESTINATION_COST_UNVERIFIED",field=field.Code});
                }
                foreach(var unit in units.Where(UnitChanged))
                {
                    if(unit.ReturnLocationId.HasValue && !await CatalogValid("location",unit.ReturnLocationId.Value.ToString("D")))
                        return Results.Conflict(new {code="OPERATIONS_DESTINATION_RETURN_LOCATION_UNVERIFIED"});
                    if(unit.ProofId.HasValue && !data.Documents.Any(d=>d.Id==unit.ProofId&&Policy.DocumentMatches(scope,"RETURN_PROOF",d)) ||
                        unit.ConditionDocumentId.HasValue && !data.Documents.Any(d=>d.Id==unit.ConditionDocumentId&&Policy.DocumentMatches(scope,"FREE_DAYS_CONDITION",d)))
                        return Results.Conflict(new {code="OPERATIONS_DESTINATION_DOCUMENT_UNVERIFIED"});
                }
                var labels=input.Partial && previous.Labels is not null ? new Dictionary<string,string>(previous.Labels,StringComparer.Ordinal) : new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(var key in suppliedFields.Where(FieldChanged)) labels.Remove(key);
                foreach(var old in previous.Units.Where(old=>!units.Contains(old))) labels.Remove("unit:"+old.Number+":location");
                foreach(var field in Policy.Fields(scope).Where(f=>fields.ContainsKey(f.Code)&&FieldChanged(f.Code)))
                {
                    var value=fields[field.Code];
                    var label=options.GetValueOrDefault(field.Kind)?.FirstOrDefault(o=>string.Equals(o.Value,value,StringComparison.OrdinalIgnoreCase))?.Label;
                    if(field.Kind=="document") label=DocOptions(scope,field.Code,data).FirstOrDefault(o=>string.Equals(o.Value,value,StringComparison.OrdinalIgnoreCase))?.Label;
                    if(field.Kind=="cost") label=(await CostOptions(db,id,http,ct)).FirstOrDefault(o=>string.Equals(o.Value,value,StringComparison.OrdinalIgnoreCase))?.Label;
                    if(field.Kind is "document-list" or "cost-list" or "service-list")
                    {
                        var list=field.Kind=="document-list"?DocOptions(scope,field.Code,data):
                            field.Kind=="cost-list"?allowedCosts:(scope.LocalServices??[]).Select(x=>new OperationsDestinationCatalog.Option(x.Value,x.Label)).ToArray();
                        label=string.Join(", ",Policy.ReferenceIds(value).Select(id=>list.FirstOrDefault(o=>string.Equals(o.Value,id,StringComparison.OrdinalIgnoreCase))?.Label??id));
                    }
                    if(!string.IsNullOrWhiteSpace(label)) labels[field.Code]=label;
                }
                foreach(var unit in units.Where(u=>u.ReturnLocationId.HasValue&&UnitChanged(u)))
                {
                    var label=options.GetValueOrDefault("location")?.FirstOrDefault(o=>string.Equals(o.Value,unit.ReturnLocationId!.Value.ToString("D"),StringComparison.OrdinalIgnoreCase))?.Label;
                    if(!string.IsNullOrWhiteSpace(label)) labels["unit:"+unit.Number+":location"]=label;
                }
                var progress=new Policy.Progress(fields,units,now,input.Validate,labels,previous.Tax,previous.OperationalStatusCode);
                if(previous.Tax is not null && (!input.Partial || suppliedFields.Any(key=>key.StartsWith("REG_TAX_",StringComparison.Ordinal)&&FieldChanged(key))) && !Policy.TaxMatches(progress))
                    return Results.Conflict(new {code="OPERATIONS_REGIONAL_TAX_ALREADY_CONFIRMED"});
                scope=Policy.ApplyRecordedDates(scope,progress);
                var checks=Policy.Evaluate(scope,progress,data.Documents,data.Stages,data.Tasks,now);
                var pending=checks.Where(c=>!c.Complete).ToArray();
                if(input.Validate && pending.Length>0)
                {
                    if(!input.SavePartialOnValidationFailure)
                        return Results.Conflict(new {code="OPERATIONS_DESTINATION_CHECKLIST_INCOMPLETE",pending=pending.Select(c=>c.Code)});
                    // Preserve verified draft facts without claiming the blocked validation succeeded.
                    progress=progress with {Validated=false};
                }
                // Observations remain linked to the exact authorized team and destination stage.
                foreach(var key in new[]{"DELIVERY_NOTES","INCIDENT_DETAILS","LOCAL_COORDINATION_NOTE","CUSTOMS_INCIDENT_REFERENCE","RECEIPT_DIFFERENCES","EXPORT_COORDINATION_NOTE","EXPORT_HANDOFF_REFERENCE","PA_INCIDENT_DETAILS","PA_CONNECTION_REFERENCE","PA_SETTLEMENT_NOTE","PA_TI_RESULT","PA_DMC_RESULT","PA_TRANSFER_RESULT","REG_COORDINATION_REFERENCE","REG_CONNECTION_REFERENCE","REG_BORDER_INCIDENT"})
                    if(stage.TeamId.HasValue && fields.TryGetValue(key,out var note) && previous.Fields.GetValueOrDefault(key)!=note)
                        db.InternalNotes.Add(new OperationsInternalNote {CaseId=id,CaseStageId=stageId,OwnerTeamId=stage.TeamId,CreatedBy=actor.Value,Body="Destino · "+scopeKey+" · "+note});
                var priorOperationalStatus=previous.OperationalStatusCode;
                progress=progress with {OperationalStatusCode=OperationsOperationalProgressPolicy.Destination(scope,progress,checks,now)};
                if(priorOperationalStatus!=progress.OperationalStatusCode)
                    OperationsAuditWriter.Case(db,id,stageId,actor.Value,"operations.destination.operational-status.changed",
                        new {scopeKey,state=priorOperationalStatus},new {scopeKey,state=progress.OperationalStatusCode,operation.Idtra,stage.TeamId,reason="verified destination facts",operationVersion=operation.Version+1});
                saved[scopeKey]=progress;
                stage.DestinationCommonJson=Policy.Serialize(saved);
                if (stage is OperationsRoutingExecutionStage routing)
                {
                    var routeChecks = OperationsRoutingExecutionEndpoints.ReadChecks(routing);
                    var local = Array.FindIndex(routeChecks, c => c.Code == OperationsRoutingExecutionPolicy.LocalExecution);
                    if (local >= 0)
                    {
                        routeChecks[local] = routeChecks[local] with
                        {
                            CompletedBy = progress.Validated ? actor.Value : null,
                            CompletedAt = progress.Validated ? now : null,
                            Evidence = progress.Validated ? "DESTINATION_WORKSPACE_VALIDATED" : null
                        };
                        routing.ChecklistJson = JsonSerializer.Serialize(routeChecks);
                    }
                }
                if(StartReadyStage(stage,now))
                    OperationsAuditWriter.Case(db,id,stageId,actor.Value,"operations.destination.started",null,new {scopeKey});
                stage.Version++; operation.Version++; operation.UpdatedAtUtc=now;
                OperationsAuditWriter.Case(db,id,stageId,actor.Value,progress.Validated?"operations.destination.common.validated":"operations.destination.common.saved",
                    new {scopeKey,fields=previous.Fields,units=previous.Units,validated=previous.Validated},
                    new {scopeKey,stage.Version,operationVersion=operation.Version,fields,units,validated=progress.Validated});
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",JsonSerializer.Serialize(new {caseId=id,stageId,version=operation.Version})));
                await db.SaveChangesAsync(ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db,id,ct);
                await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
                return Results.Ok(new {caseId=id,caseVersion=operation.Version,stageVersion=stage.Version,validated=progress.Validated,operationalStatusCode=progress.OperationalStatusCode,pending=pending.Select(c=>new {c.Code,c.Title})});
            }
            catch(DbUpdateConcurrencyException) { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
            catch(PostgresException e) when(e.SqlState is "40001" or "40P01") { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
        });
        api.MapPost("/{stageId:guid}/legacy/complete",async (Guid id,Guid stageId,CompleteRequest input,HttpContext http,
            OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>
        {
            var actor=OperationsCaseAccess.UserId(http.User);
            if(actor is null || !await access.CanReadAsync(id,http.User,ct)) return Results.Forbid();
            try
            {
                await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
                await OperationsStageChecklistGate.LockAsync(db,id,ct);
                var operation=await db.Cases.SingleOrDefaultAsync(c=>c.Id==id,ct);
                var stages=await db.CaseStages.Where(s=>s.CaseId==id).ToListAsync(ct);
                var stage=stages.SingleOrDefault(s=>s.Id==stageId);
                if(operation is null || stage is null || !await CanRead(operation,stage,http,access,db,ct) || !await CanEdit(operation,stage,http,access,ct))
                    return Results.Forbid();
                if(operation.Version!=input.ExpectedCaseVersion || stage.Version!=input.ExpectedStageVersion)
                    return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});
                var data=await ReadData(db,id,ct);
                var scope=Policy.Scopes(operation,stage,data.Legs,data.Services,data.Stages).SingleOrDefault(s=>s.Key=="legacy" || s.Key==Policy.LocalExportKey);
                var saved=scope is null ? null : Policy.Read(stage.DestinationCommonJson).GetValueOrDefault(scope.Key);
                if(scope is null || saved is null || scope.Kind!=Policy.LocalExportKind && !OperationsTransportOwnership.TransitSatisfied(operation,stages) ||
                    Policy.Evaluate(scope,saved,data.Documents,data.Stages,data.Tasks,DateTimeOffset.UtcNow).Any(c=>!c.Complete))
                    return Results.Conflict(new {code="OPERATIONS_DESTINATION_CHECKLIST_INCOMPLETE"});
                var blocked=await OperationsStageChecklistGate.CheckAsync(db,operation,stage,actor.Value,null,ct);
                if(blocked is not null) return blocked;
                await OperationsWorkflow2027Endpoints.Complete(db,stage,DateTimeOffset.UtcNow,ct);
                OperationsAuditWriter.Case(db,id,stageId,actor.Value,"operations.destination.completed",null,new {scope=scope.Key,stage.Version});
                await OperationsWorkflow2027Endpoints.Changed(db,operation,ct);
                await OperationsRoutingExecutionStore.QueueFinanceAsync(db, operation, actor.Value, ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {caseId=id,caseVersion=operation.Version});
            }
            catch(DbUpdateConcurrencyException) { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
            catch(PostgresException e) when(e.SqlState is "40001" or "40P01") { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
        });
        return app;
    }
}
