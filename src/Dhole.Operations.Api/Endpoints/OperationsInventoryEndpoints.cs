using System.Data;
using System.Text.Json;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsInventoryEndpoints
{
    public const string ReadScope="operations.inventory.read", WriteScope="operations.inventory.write", ReconcileScope="operations.inventory.reconcile";
    public sealed record CreateInput(Guid AccountId,Guid WarehouseId,string Country,string Reference);
    public sealed record MovementInput(Guid RequestId,long ExpectedVersion,string Kind,decimal Quantity,Guid? CaseId,Guid DocumentId,DateTimeOffset OccurredAt,string Reason);
    public sealed record CountInput(Guid RequestId,long ExpectedVersion,decimal Physical,Guid DocumentId);
    public sealed record ReconcileInput(long ExpectedVersion,Guid DocumentId,string Resolution);

    private static bool Has(HttpContext http,string scope)=>OperationsCaseAccess.HasScope(http.User,scope);
    private static async Task<Guid?> Company(HttpContext http,OperationsCaseAccess access,CancellationToken ct) =>
        OperationsCaseAccess.UserId(http.User).HasValue && Has(http,ReadScope) && Has(http,"operations.case.read")
            ? await access.ResolveCompanyIdAsync(http.User,ct) : null;
    internal static async Task<bool> CanAccessOwner(Guid id,Guid? fileId,bool write,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)
    {
        var company=await Company(http,access,ct);
        if(!company.HasValue || write && !Has(http,WriteScope) && !Has(http,ReconcileScope)) return false;
        if(!await db.InventoryItems.AsNoTracking().AnyAsync(x=>x.Id==id&&x.CompanyId==company.Value,ct)) return false;
        return !fileId.HasValue || await db.InventoryMovements.AsNoTracking().AnyAsync(x=>x.ItemId==id&&x.DocumentId==fileId.Value,ct)
            || await db.InventoryCounts.AsNoTracking().AnyAsync(x=>x.ItemId==id&&x.DocumentId==fileId.Value,ct);
    }
    private static Task<decimal> Balance(OperationsDbContext db,Guid id,CancellationToken ct) =>
        db.InventoryMovements.Where(x=>x.ItemId==id).SumAsync(x=>x.Delta,ct);
    private static bool Conflict(Exception e)=>e is DbUpdateConcurrencyException || e is PostgresException p && p.SqlState is ("40001" or "40P01" or "23505") ||
        e is DbUpdateException update && update.InnerException is PostgresException pg && pg.SqlState is ("40001" or "40P01" or "23505");
    private static IResult Stale()=>Results.Conflict(new {code="OPERATIONS_INVENTORY_VERSION_CONFLICT"});
    private static async Task<OperationsDocumentEndpoints.StorageMetadata?> Evidence(Guid owner,Guid file,HttpContext http,IHttpClientFactory factory,IConfiguration config,OperationsDbContext db,CancellationToken ct)
    {
        if(file==Guid.Empty || await db.InventoryMovements.AnyAsync(x=>x.DocumentId==file,ct) || await db.InventoryCounts.AnyAsync(x=>x.DocumentId==file,ct)) return null;
        return await OperationsDocumentEndpoints.ReadStorageMetadata(new(owner,file,"OTHER",1),http,factory,config,ct);
    }
    private static void Changed(OperationsDbContext db,OperationsInventoryItem item)
    {
        item.Version++;
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.inventory.changed.v1",JsonSerializer.Serialize(new {inventoryId=item.Id,version=item.Version})));
    }
    private static object[] Checklist(OperationsInventoryItem item,OperationsInventoryCount? count,bool hasMovements)
    {
        bool current=count is not null && (count.CountVersion==item.Version || count.ReconciledAtUtc.HasValue && count.CountVersion+1==item.Version);
        bool reconciled=current && count!.ReconciledAtUtc.HasValue;
        return [
            new {code="INV-01",title="Identificar mercancía",complete=true},
            new {code="INV-02",title="Validar movimientos y existencias",complete=hasMovements&&current},
            new {code="INV-03",title="Detectar discrepancias",complete=current},
            new {code="INV-04",title="Conciliar discrepancias",complete=reconciled},
            new {code="INV-05",title="Actualizar inventario y reportes",complete=reconciled}
        ];
    }

    public static IEndpointRouteBuilder MapOperationsInventoryEndpoints(this IEndpointRouteBuilder app)
    {
        var api=app.MapGroup("/api/operations/inventory").RequireAuthorization();
        api.MapGet("",async (string? country,int? page,int? pageSize,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>{
            var company=await Company(http,access,ct);
            if(!company.HasValue) return Results.Forbid();
            if(!string.IsNullOrEmpty(country) && !OperationsInventoryPolicy.Covered(country)) return Results.BadRequest();
            var n=Math.Clamp(page??1,1,100000);var size=Math.Clamp(pageSize??25,1,100);
            var query=db.InventoryItems.AsNoTracking().Where(x=>x.CompanyId==company.Value);
            if(!string.IsNullOrEmpty(country)) query=query.Where(x=>x.Country==country);
            var total=await query.CountAsync(ct);
            var items=await query.OrderBy(x=>x.Country).ThenBy(x=>x.Reference).ThenBy(x=>x.Id).Skip((n-1)*size).Take(size).ToArrayAsync(ct);
            var result=new List<object>();
            foreach(var item in items)
            {
                var balance=await Balance(db,item.Id,ct);
                var count=await db.InventoryCounts.AsNoTracking().Where(x=>x.ItemId==item.Id).OrderByDescending(x=>x.CountedAtUtc).FirstOrDefaultAsync(ct);
                result.Add(new {item,balance,count,accuracy=count is null?null:OperationsInventoryPolicy.Accuracy(count.Registered,count.Physical)});
            }
            http.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(new {items=result,total,page=n,pageSize=size});
        });
        api.MapGet("/options/{country}",async (string country,HttpContext http,OperationsCaseAccess access,OperationsDestinationCatalog catalog,CancellationToken ct)=>{
            if(!Has(http,WriteScope) || !(await Company(http,access,ct)).HasValue) return Results.Forbid();
            if(!OperationsInventoryPolicy.Covered(country)) return Results.BadRequest();
            var warehouses=await catalog.OptionsAsync("warehouse",country,http.Request.Headers.Authorization.ToString(),ct);
            return warehouses is null ? Results.StatusCode(503) : Results.Ok(warehouses);
        });
        api.MapPost("",async (CreateInput input,HttpContext http,OperationsCaseAccess access,OperationsCrmAccountResolver crm,OperationsDestinationCatalog catalog,OperationsDbContext db,CancellationToken ct)=>{
            var company=await Company(http,access,ct);var actor=OperationsCaseAccess.UserId(http.User);
            if(!company.HasValue || !actor.HasValue || !Has(http,WriteScope)) return Results.Forbid();
            var reference=input.Reference?.Trim().ToUpperInvariant()??"";
            if(!OperationsInventoryPolicy.Covered(input.Country) || reference.Length is <1 or >160 || input.AccountId==Guid.Empty || input.WarehouseId==Guid.Empty) return Results.BadRequest();
            var token=http.Request.Headers.Authorization.ToString();
            var account=await crm.ResolveAsync(input.AccountId,token,ct);
            if(account.ErrorCode is not null) return Results.StatusCode(account.StatusCode);
            var warehouses=await catalog.OptionsAsync("warehouse",input.Country,token,ct);
            var warehouse=warehouses?.SingleOrDefault(x=>string.Equals(x.Value,input.WarehouseId.ToString("D"),StringComparison.OrdinalIgnoreCase));
            if(warehouse is null || warehouse.Label.Length>255) return Results.Conflict(new {code="OPERATIONS_INVENTORY_WAREHOUSE_UNVERIFIED"});
            var existing=await db.InventoryItems.AsNoTracking().SingleOrDefaultAsync(x=>x.CompanyId==company.Value&&x.Country==input.Country&&x.AccountId==input.AccountId&&x.WarehouseId==input.WarehouseId&&x.Reference==reference,ct);
            if(existing is not null) return Results.Ok(existing);
            var item=new OperationsInventoryItem {CompanyId=company.Value,AccountId=input.AccountId,WarehouseId=input.WarehouseId,WarehouseLabel=warehouse.Label,
                Country=input.Country,Reference=reference,CreatedBy=actor.Value,CreatedAtUtc=DateTimeOffset.UtcNow};
            db.InventoryItems.Add(item);Changed(db,item);
            try {await db.SaveChangesAsync(ct);return Results.Ok(item);}
            catch(Exception e) when(Conflict(e)){return Stale();}
        });
        api.MapGet("/{id:guid}",async (Guid id,int? page,int? pageSize,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>{
            if(!await CanAccessOwner(id,null,false,http,access,db,ct)) return Results.Forbid();
            var item=await db.InventoryItems.AsNoTracking().SingleAsync(x=>x.Id==id,ct);
            var query=db.InventoryMovements.AsNoTracking().Where(x=>x.ItemId==id);
            var n=Math.Clamp(page??1,1,100000);var size=Math.Clamp(pageSize??25,1,100);
            var moves=await query.OrderByDescending(x=>x.RecordedAtUtc).ThenBy(x=>x.Id).Skip((n-1)*size).Take(size).ToArrayAsync(ct);
            var visible=await access.AccessibleCaseIdsAsync(moves.Where(x=>x.CaseId.HasValue).Select(x=>x.CaseId!.Value).Distinct().ToArray(),http.User,ct);
            var caseLabels=await db.Cases.AsNoTracking().Where(c=>visible.Contains(c.Id)).ToDictionaryAsync(c=>c.Id,c=>c.Idtra,ct);
            var counts=await db.InventoryCounts.AsNoTracking().Where(x=>x.ItemId==id).OrderByDescending(x=>x.CountedAtUtc).Take(50).ToArrayAsync(ct);
            var balance=await Balance(db,id,ct);var total=await query.CountAsync(ct);
            http.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(new {item,balance,movements=moves.Select(x=>new {x.Id,x.Kind,x.Delta,x.OccurredAtUtc,x.DocumentId,x.DocumentName,x.Reason,x.ActorId,x.RecordedAtUtc,
                caseId=x.CaseId.HasValue&&caseLabels.ContainsKey(x.CaseId.Value)?x.CaseId:null,idtra=x.CaseId.HasValue?caseLabels.GetValueOrDefault(x.CaseId.Value):null}),counts,total,page=n,pageSize=size,
                checklist=Checklist(item,counts.FirstOrDefault(),total>0)});
        });
        api.MapPost("/{id:guid}/movements",async (Guid id,MovementInput input,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,IHttpClientFactory factory,IConfiguration config,CancellationToken ct)=>{
            if(!Has(http,WriteScope) || !await CanAccessOwner(id,null,true,http,access,db,ct)) return Results.Forbid();
            var actor=OperationsCaseAccess.UserId(http.User)!.Value;var now=DateTimeOffset.UtcNow;
            if(input.RequestId==Guid.Empty || input.DocumentId==Guid.Empty || input.Kind is not ("IN" or "OUT") || input.Quantity<=0 ||
                !OperationsInventoryPolicy.ValidQuantity(input.Quantity) || input.OccurredAt>now || input.Reason is null || input.Reason.Length>2000) return Results.BadRequest();
            var delta=input.Kind=="IN"?input.Quantity:-input.Quantity;
            try {
                await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                var item=await db.InventoryItems.SingleAsync(x=>x.Id==id,ct);
                if(input.CaseId.HasValue && (!await access.CanReadAsync(input.CaseId.Value,http.User,ct) || !await db.Cases.AnyAsync(c=>c.Id==input.CaseId.Value&&c.CompanyId==item.CompanyId&&c.AccountId==item.AccountId&&
                    (c.OriginCountryCode==item.Country||c.DestinationCountryCode==item.Country||db.ItineraryLegs.Any(l=>l.CaseId==c.Id&&l.Status!="CANCELLED"&&(l.FromCountryCode==item.Country||l.ToCountryCode==item.Country))),ct))) return Results.Forbid();
                var previous=await db.InventoryMovements.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==input.RequestId,ct);
                if(previous is not null) return previous.ItemId==id && previous.Kind==input.Kind && previous.Delta==delta && previous.CaseId==input.CaseId && previous.DocumentId==input.DocumentId &&
                    previous.OccurredAtUtc==input.OccurredAt.ToUniversalTime() && previous.Reason==input.Reason ? Results.Ok(new {item.Version,duplicate=true}) : Stale();
                if(item.Version!=input.ExpectedVersion) return Stale();
                if(!OperationsInventoryPolicy.CanMove(await Balance(db,id,ct),input.Kind,delta)) return Results.Conflict(new {code="OPERATIONS_INVENTORY_INSUFFICIENT_STOCK"});
                var doc=await Evidence(id,input.DocumentId,http,factory,config,db,ct);
                if(doc is null) return Results.Conflict(new {code="OPERATIONS_INVENTORY_DOCUMENT_UNVERIFIED"});
                db.InventoryMovements.Add(new(){Id=input.RequestId,ItemId=id,CaseId=input.CaseId,Kind=input.Kind,Delta=delta,OccurredAtUtc=input.OccurredAt.ToUniversalTime(),
                    DocumentId=doc.Id,DocumentName=doc.FileName,Reason=input.Reason,ActorId=actor,RecordedAtUtc=now});
                Changed(db,item);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return Results.Ok(new {item.Version,duplicate=false});
            }catch(Exception e) when(Conflict(e)){return Stale();}
        });
        api.MapPost("/{id:guid}/counts",async (Guid id,CountInput input,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,IHttpClientFactory factory,IConfiguration config,CancellationToken ct)=>{
            if(!Has(http,WriteScope) || !await CanAccessOwner(id,null,true,http,access,db,ct)) return Results.Forbid();
            if(input.RequestId==Guid.Empty || !OperationsInventoryPolicy.ValidQuantity(input.Physical)) return Results.BadRequest();
            try {
                await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                var item=await db.InventoryItems.SingleAsync(x=>x.Id==id,ct);
                var prior=await db.InventoryCounts.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==input.RequestId,ct);
                if(prior is not null) return prior.ItemId==id&&prior.Physical==input.Physical&&prior.DocumentId==input.DocumentId ? Results.Ok(new {item.Version,duplicate=true}) : Stale();
                if(item.Version!=input.ExpectedVersion) return Stale();
                var doc=await Evidence(id,input.DocumentId,http,factory,config,db,ct);
                if(doc is null) return Results.Conflict(new {code="OPERATIONS_INVENTORY_DOCUMENT_UNVERIFIED"});
                var balance=await Balance(db,id,ct);
                Changed(db,item);
                db.InventoryCounts.Add(new(){Id=input.RequestId,ItemId=id,CountVersion=item.Version,Registered=balance,Physical=input.Physical,DocumentId=doc.Id,DocumentName=doc.FileName,
                    CountedAtUtc=DateTimeOffset.UtcNow,CountedBy=OperationsCaseAccess.UserId(http.User)!.Value});
                await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return Results.Ok(new {item.Version,duplicate=false});
            }catch(Exception e) when(Conflict(e)){return Stale();}
        });
        api.MapPost("/{id:guid}/counts/{countId:guid}/reconcile",async (Guid id,Guid countId,ReconcileInput input,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,IHttpClientFactory factory,IConfiguration config,CancellationToken ct)=>{
            if(!Has(http,ReconcileScope) || !await CanAccessOwner(id,null,true,http,access,db,ct)) return Results.Forbid();
            if(string.IsNullOrWhiteSpace(input.Resolution)||input.Resolution.Length>2000) return Results.BadRequest();
            try{
                await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                var item=await db.InventoryItems.SingleAsync(x=>x.Id==id,ct);
                var count=await db.InventoryCounts.SingleOrDefaultAsync(x=>x.Id==countId&&x.ItemId==id,ct);
                if(count is null) return Results.NotFound();
                if(count.ReconciledAtUtc.HasValue) return Results.Conflict(new {code="OPERATIONS_INVENTORY_ALREADY_RECONCILED"});
                if(item.Version!=input.ExpectedVersion||item.Version!=count.CountVersion) return Stale();
                var actor=OperationsCaseAccess.UserId(http.User)!.Value;
                if(actor==count.CountedBy) return Results.Conflict(new {code="OPERATIONS_INVENTORY_INDEPENDENT_REVIEW_REQUIRED"});
                var now=DateTimeOffset.UtcNow;var delta=count.Physical-count.Registered;
                if(delta!=0){
                    if(!OperationsInventoryPolicy.CanMove(await Balance(db,id,ct),"ADJUSTMENT",delta)) return Stale();
                    var doc=await Evidence(id,input.DocumentId,http,factory,config,db,ct);
                    if(doc is null) return Results.Conflict(new {code="OPERATIONS_INVENTORY_DOCUMENT_UNVERIFIED"});
                    var movementId=Guid.NewGuid();
                    db.InventoryMovements.Add(new(){Id=movementId,ItemId=id,Kind="ADJUSTMENT",Delta=delta,OccurredAtUtc=now,RecordedAtUtc=now,
                        DocumentId=doc.Id,DocumentName=doc.FileName,Reason=input.Resolution,ActorId=actor});
                    count.AdjustmentMovementId=movementId;
                }
                count.ReconciledAtUtc=now;count.ReconciledBy=actor;count.Resolution=input.Resolution;
                Changed(db,item);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return Results.Ok(new {item.Version});
            }catch(Exception e) when(Conflict(e)){return Stale();}
        });
        return app;
    }
}
