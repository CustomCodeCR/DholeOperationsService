using System.Data;
using System.Text.Json;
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

/// <summary>Independent financial confirmation. An operative cannot create payment evidence by setting destination fields.</summary>
public static class OperationsRegionalTaxEndpoints
{
    public sealed record ConfirmInput(long ExpectedCaseVersion,long ExpectedStageVersion,DateOnly PaidAt,string PaymentReference,Guid DocumentId);
    private static async Task<Guid?> FinanceCompany(HttpContext http,OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)
    {
        var actor=OperationsCaseAccess.UserId(http.User);
        var company=await access.ResolveCompanyIdAsync(http.User,ct);
        if(!actor.HasValue||!company.HasValue||!OperationsCaseAccess.HasScope(http.User,"operations.finance.manage")||
            !OperationsCaseAccess.HasScope(http.User,"operations.closure.financial.approve")) return null;
        return await db.TeamMembers.AsNoTracking().AnyAsync(m=>m.UserId==actor.Value&&m.Team.CompanyId==company.Value&&
            m.Team.IsActive&&m.Team.DepartmentCode=="FINANZAS"&&m.RoleCode==OperationsTeamResponsibility.FinanceHead,ct) ? company : null;
    }
    private static async Task<Policy.Scope[]> Scopes(OperationsDbContext db,OperationsCase operation,OperationsCaseStage stage,CancellationToken ct) =>
        Policy.Scopes(operation,stage,
            await db.ItineraryLegs.AsNoTracking().Where(x=>x.CaseId==operation.Id && x.Status != "CANCELLED").ToArrayAsync(ct),
            await db.CaseServiceLines.AsNoTracking().Where(x=>x.CaseId==operation.Id).ToArrayAsync(ct),
            await db.CaseStages.AsNoTracking().Where(x=>x.CaseId==operation.Id).ToArrayAsync(ct)).Where(x=>x.RegionalTax).ToArray();
    internal static async Task<bool> CanReadReceipt(Guid stageId,Guid fileId,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)
    {
        var company=await FinanceCompany(http,access,db,ct);
        if(!company.HasValue)return false;
        var stage=await db.CaseStages.AsNoTracking().Include(s=>s.Case).SingleOrDefaultAsync(s=>s.Id==stageId&&s.Case.CompanyId==company.Value,ct);
        if(stage is null)return false;
        var scopes=await Scopes(db,stage.Case,stage,ct);
        var saved=Policy.Read(stage.DestinationCommonJson);
        if(!scopes.Any(s=>saved.TryGetValue(s.Key,out var progress)&&Policy.TaxRequest(progress.Fields,out _,out _)))return false;
        return await db.Documents.AsNoTracking().AnyAsync(d=>d.CaseId==stage.CaseId&&d.OwnerStageId==stageId&&d.AccessClass=="OPERATIONAL"&&d.Status!="REMOVED"&&d.Status!="ANNULLED"&&
            d.DocumentTypeCode=="REG_TAX_PAYMENT_RECEIPT"&&d.Versions.Any(v=>v.StorageFileId==fileId&&v.RemovedAtUtc==null),ct);
    }

    public static IEndpointRouteBuilder MapOperationsRegionalTaxEndpoints(this IEndpointRouteBuilder app)
    {
        var api=app.MapGroup("/api/operations/regional-tax").RequireAuthorization();
        api.MapGet("",async (string? idtra,int? page,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>{
            var company=await FinanceCompany(http,access,db,ct);
            if(!company.HasValue)return Results.Forbid();
            var n=Math.Clamp(page??1,1,10000);
            var query=db.CaseStages.AsNoTracking().Include(s=>s.Case).Where(s=>s.Case.CompanyId==company.Value&&s.DepartmentCode.StartsWith("DESTINO_")&&s.DestinationCommonJson!=null&&s.Status!="SKIPPED");
            if(!string.IsNullOrWhiteSpace(idtra))query=query.Where(s=>s.Case.Idtra==idtra.Trim());
            var total=await query.CountAsync(ct);
            var candidates=await query.OrderByDescending(s=>s.Case.UpdatedAtUtc).ThenBy(s=>s.Id).Skip((n-1)*25).Take(25).ToArrayAsync(ct);
            var items=new List<object>();
            foreach(var stage in candidates){
                var saved=Policy.Read(stage.DestinationCommonJson);
                foreach(var scope in await Scopes(db,stage.Case,stage,ct)){
                    if(!saved.TryGetValue(scope.Key,out var progress)||!Policy.TaxRequest(progress.Fields,out var amount,out var requested))continue;
                    var docs=await db.Documents.AsNoTracking().Where(d=>d.CaseId==stage.CaseId&&d.OwnerStageId==stage.Id&&d.DocumentTypeCode=="REG_TAX_PAYMENT_RECEIPT"&&d.AccessClass=="OPERATIONAL"&&d.Status!="REMOVED"&&d.Status!="ANNULLED").Include(d=>d.Versions).ToArrayAsync(ct);
                    items.Add(new {caseId=stage.CaseId,idtra=stage.Case.Idtra,caseVersion=stage.Case.Version,stageId=stage.Id,stageVersion=stage.Version,
                        scopeKey=scope.Key,country=scope.Country,reference=progress.Fields["REG_TAX_REFERENCE"],amount,currency=progress.Labels?.GetValueOrDefault("REG_TAX_CURRENCY")??progress.Fields["REG_TAX_CURRENCY"],
                        requestedAt=requested,tax=progress.Tax,canConfirm=progress.Tax is null&&stage.Status is ("READY" or "IN_PROGRESS"),
                        documents=docs.Select(d=>new {value=d.Id,label=d.Versions.Where(v=>v.RemovedAtUtc==null).OrderByDescending(v=>v.VersionNumber).FirstOrDefault()?.FileName??d.DocumentTypeCode,
                            fileId=d.Versions.Where(v=>v.RemovedAtUtc==null).OrderByDescending(v=>v.VersionNumber).FirstOrDefault()?.StorageFileId})});
                }
            }
            http.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(new {items,page=n,pageSize=25,total});
        });
        api.MapPost("/{id:guid}/{stageId:guid}/{scopeKey}",async (Guid id,Guid stageId,string scopeKey,ConfirmInput input,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>{
            var company=await FinanceCompany(http,access,db,ct);
            if(!company.HasValue)return Results.Forbid();
            var actor=OperationsCaseAccess.UserId(http.User)!.Value;
            var reference=input.PaymentReference?.Trim()??"";
            if(reference.Length is <1 or >160 || input.DocumentId==Guid.Empty)return Results.BadRequest();
            try{
                await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                await OperationsStageChecklistGate.LockAsync(db,id,ct);
                var operation=await db.Cases.SingleOrDefaultAsync(c=>c.Id==id&&c.CompanyId==company.Value,ct);
                var stage=await db.CaseStages.SingleOrDefaultAsync(s=>s.CaseId==id&&s.Id==stageId,ct);
                if(operation is null||stage is null||stage.Status is not ("READY" or "IN_PROGRESS")||operation.Status is not ("ACTIVE" or "OPEN" or "APERTURA_VALIDADA"))return Results.Forbid();
                if(operation.Version!=input.ExpectedCaseVersion||stage.Version!=input.ExpectedStageVersion)return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});
                var scope=(await Scopes(db,operation,stage,ct)).SingleOrDefault(s=>s.Key==scopeKey);
                var saved=Policy.Read(stage.DestinationCommonJson);
                if(scope is null||!saved.TryGetValue(scopeKey,out var progress)||progress.Tax is not null||!Policy.TaxRequest(progress.Fields,out var amount,out var requested)||
                    input.PaidAt<requested||input.PaidAt>Policy.LocalDate(DateTimeOffset.UtcNow,scope.Country))return Results.Conflict(new {code="OPERATIONS_REGIONAL_TAX_REQUEST_INVALID"});
                var doc=await db.Documents.AsNoTracking().SingleOrDefaultAsync(d=>d.Id==input.DocumentId&&d.CaseId==id&&d.Status!="REMOVED",ct);
                if(doc is null||!Policy.DocumentMatches(scope,"REG_TAX_RECEIPT",doc))return Results.Conflict(new {code="OPERATIONS_DESTINATION_DOCUMENT_UNVERIFIED"});
                if(saved.Values.Any(x=>x.Tax?.DocumentId==doc.Id || x.Tax?.PaymentReference==reference))
                    return Results.Conflict(new {code="OPERATIONS_REGIONAL_TAX_DUPLICATE_PAYMENT"});
                var now=DateTimeOffset.UtcNow;
                saved[scopeKey]=progress with {Tax=new Policy.TaxPayment(progress.Fields["REG_TAX_REFERENCE"],amount,progress.Fields["REG_TAX_CURRENCY"],requested,input.PaidAt,reference,doc.Id,actor,now),Validated=false};
                stage.DestinationCommonJson=Policy.Serialize(saved);stage.Version++;operation.Version++;operation.UpdatedAtUtc=now;
                OperationsAuditWriter.Case(db,id,stageId,actor,"operations.regional.tax.confirmed",null,new {scopeKey,docId=doc.Id,stage.Version});
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",JsonSerializer.Serialize(new {caseId=id,stageId,version=operation.Version})));
                await db.SaveChangesAsync(ct);await OperationsChecklistSynchronizer.ReconcileAsync(db,id,ct);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
                return Results.Ok(new {caseId=id,caseVersion=operation.Version,stageVersion=stage.Version});
            }catch(DbUpdateConcurrencyException){return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});}
            catch(PostgresException e) when(e.SqlState is "40001" or "40P01"){return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});}
        });
        return app;
    }
}
