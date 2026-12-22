using System.Text.Json;
using System.Text.Json.Serialization;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsConsolidationItineraryEndpoints
{
    public sealed record SaveSchedule(string Name,string Modality,string Origin,string Destination,DateOnly? Cutoff,DateOnly? Etd,long? ExpectedVersion,string? CargoCutoffAt=null,string? DocumentCutoffAt=null);
    public sealed record LinkCase(string Idtra);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record ChangeDates(long ExpectedVersion, DateOnly? Cutoff, DateOnly? Etd);
    
    // Pricing calendars are global. Require evidence of the company's relationship,
    // not the caller's visibility of an individual case. The route/team and action
    // grants are evaluated separately for both the list and the mutation endpoint.
    // A calendar shared with another company (or without a company relationship)
    // remains read-only until a dedicated ownership model is available.
    private static async Task<bool> PricingCompanyAllowsEditAsync(OperationsDbContext db,
        Guid company, Guid id, CancellationToken ct)
    {
        var associated = db.Cases.AsNoTracking().ForConsolidation(id);
        if (await associated.AnyAsync(c => c.CompanyId != company, ct)) return false;
        var ownIdentity = JsonSerializer.Serialize(new { consolidationId = id });
        return await associated.AnyAsync(c => EF.Functions.JsonContains(c.OpeningDataJson, ownIdentity) &&
            c.CompanyId == company && c.ModalityCode == "LCL" && c.Status != "CANCELLED", ct);
    }
    private static bool Valid(SaveSchedule input) =>
        !string.IsNullOrWhiteSpace(input.Name) && input.Name.Length<=200 &&
        input.Modality is "LCL" or "LTL" or "FCL" or "FTL" or "AIR" &&
        !string.IsNullOrWhiteSpace(input.Origin) && input.Origin.Length<=250 &&
        !string.IsNullOrWhiteSpace(input.Destination) && input.Destination.Length<=250 &&
        OperationsConsolidationSchedulePolicy.ValidDates(input.Cutoff,input.Etd) &&
        (string.IsNullOrEmpty(input.CargoCutoffAt) || OperationsOriginDetails.ValidCutoffInstant(input.CargoCutoffAt)) &&
        (string.IsNullOrEmpty(input.DocumentCutoffAt) || OperationsOriginDetails.ValidCutoffInstant(input.DocumentCutoffAt));

    private static void Notify(OperationsDbContext db, OperationsConsolidationSchedule row) =>
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.consolidation-itinerary.changed.v1",
            JsonSerializer.Serialize(new {scheduleId=row.Id,version=row.Version})));

    public static IEndpointRouteBuilder MapOperationsConsolidationItineraryEndpoints(this IEndpointRouteBuilder app)
    {
        var api=app.MapGroup("/api/operations/consolidation-itineraries").RequireAuthorization();
        api.MapGet("/",async (int? page,int? pageSize,string? search,string? modality,HttpContext http,
            OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct) =>
        {
            if (!ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.View)) return Results.Forbid();
            if (page is <1 or >100000 || pageSize is <1 or >100 || search?.Length>200) return Results.BadRequest();
            var admin=OperationsCaseAccess.IsSystemAdministrator(http.User);
            var company=await access.ResolveCompanyIdAsync(http.User,ct);
            if (!admin && !company.HasValue) return Results.Forbid();
            var query=db.ConsolidationSchedules.AsNoTracking().Where(s=>s.Active &&
                (s.Source=="PRICING" || admin || s.CompanyId==company));
            if (!string.IsNullOrWhiteSpace(modality))
            {
                var mode = modality.Trim().ToUpperInvariant();
                if (mode is not ("LCL" or "LTL" or "FCL" or "FTL" or "AIR")) return Results.BadRequest();
                query = query.Where(s => s.Modality == mode);
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term=search.Trim().ToLowerInvariant();
                query=query.Where(s=>s.Name.ToLower().Contains(term) || (s.Origin!=null && s.Origin.ToLower().Contains(term)) ||
                    (s.Destination!=null && s.Destination.ToLower().Contains(term)));
            }
            var current=page??1; var size=pageSize??25;
            var total=await query.CountAsync(ct);
            var items=await query.OrderByDescending(s=>s.Etd).ThenBy(s=>s.Id).Skip((current-1)*size).Take(size)
                .Select(s=>new {s.Id,s.CompanyId,s.Name,s.Modality,s.Origin,s.Destination,s.Cutoff,s.Etd,s.Version,s.Source,s.CargoCutoffAt,s.DocumentCutoffAt,
                    gcfMaster=db.GcfReferences.Where(g=>g.OwnerKey=="schedule:"+s.Id.ToString() && g.RetiredAtUtc==null)
                        .Select(g=>g.Code).FirstOrDefault()}).ToArrayAsync(ct);
            var policy = company.HasValue ? await ConsolidationItineraryAccess.LoadAsync(http.User, db, company.Value, ct) : null;
            // Evaluate resource grants on the server; the frontend must never infer access from source.
            var pricingEditable = new HashSet<Guid>();
            if (company.HasValue && policy is not null)
                foreach (var row in items.Where(s => s.Source == "PRICING" &&
                    policy.AllowsPricing(ConsolidationItineraryAccess.Edit, s.Origin, s.Destination)))
                    if (await PricingCompanyAllowsEditAsync(db, company.Value, row.Id, ct))
                        pricingEditable.Add(row.Id);
            var capabilities = items.Select(s => new {s.Id,s.Name,s.Modality,s.Origin,s.Destination,s.Cutoff,s.Etd,s.Version,s.Source,s.CargoCutoffAt,s.DocumentCutoffAt,s.gcfMaster,
                canEdit = s.Source == "PRICING" ? pricingEditable.Contains(s.Id) :
                    s.CompanyId.HasValue && policy?.Allows(ConsolidationItineraryAccess.Edit, s.CompanyId.Value, s.Modality, s.Origin, s.Destination) == true,
                canLink = s.Source == "PRICING"
                    ? policy?.AllowsPricing(ConsolidationItineraryAccess.Link, s.Origin, s.Destination) == true
                    : s.CompanyId.HasValue && policy?.Allows(ConsolidationItineraryAccess.Link, s.CompanyId.Value, s.Modality, s.Origin, s.Destination) == true
            });
            http.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(new {items=capabilities,total,page=current,pageSize=size,canManage=ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.Edit),canCreate=policy?.CanCreate == true,canViewCases=ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.ViewCases)});
        });
        api.MapPost("/",async (SaveSchedule input,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>
        {
            if (!ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.Create)) return Results.Forbid();
            var company=await access.ResolveCompanyIdAsync(http.User,ct);
            if (!company.HasValue) return Results.Forbid();
            if (!Valid(input)) return Results.BadRequest(new {code="OPERATIONS_CONSOLIDATION_SCHEDULE_INVALID"});
            var policy = await ConsolidationItineraryAccess.LoadAsync(http.User, db, company.Value, ct);
            if (!policy.Allows(ConsolidationItineraryAccess.Create, company.Value, input.Modality, input.Origin, input.Destination)) return Results.Forbid();
            var row=new OperationsConsolidationSchedule {Id=Guid.NewGuid(),CompanyId=company,Name=input.Name.Trim(),
                Modality=input.Modality,Origin=input.Origin.Trim(),Destination=input.Destination.Trim(),Cutoff=input.Cutoff,Etd=input.Etd,CargoCutoffAt=string.IsNullOrEmpty(input.CargoCutoffAt)?null:input.CargoCutoffAt,DocumentCutoffAt=string.IsNullOrEmpty(input.DocumentCutoffAt)?null:input.DocumentCutoffAt};
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            db.ConsolidationSchedules.Add(row);
            if (row.Modality=="LTL")
                await OperationsGcfStore.EnsureMasterAsync(db,row.Id,OperationsCaseAccess.UserId(http.User)!.Value,DateTimeOffset.UtcNow,ct);
            Notify(db,row);
            OperationsAuditWriter.Entity(db,"OperationsConsolidationSchedule",row.Id,OperationsCaseAccess.UserId(http.User)!.Value,
                "operations.consolidation-itinerary.created",null,row);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/operations/consolidation-itineraries/{row.Id}",new {row.Id,row.Version});
        });
        api.MapPut("/{id:guid}",async (Guid id,SaveSchedule input,HttpContext http,OperationsDbContext db,CancellationToken ct)=>
        {
            if (!ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.Edit)) return Results.Forbid();
            var row=await db.ConsolidationSchedules.SingleOrDefaultAsync(s=>s.Id==id && s.Source=="OPERATIONS" && s.Active,ct);
            if (row is null || !row.CompanyId.HasValue) return Results.NotFound();
            var policy = await ConsolidationItineraryAccess.LoadAsync(http.User, db, row.CompanyId.Value, ct);
            if (!policy.Allows(ConsolidationItineraryAccess.Edit, row.CompanyId.Value, row.Modality, row.Origin, row.Destination)) return Results.NotFound();
            if (!Valid(input) || input.Modality!=row.Modality) return Results.BadRequest(new {code="OPERATIONS_CONSOLIDATION_SCHEDULE_INVALID"});
            if (!policy.Allows(ConsolidationItineraryAccess.Edit, row.CompanyId.Value, input.Modality, input.Origin, input.Destination)) return Results.Forbid();
            if (input.ExpectedVersion!=row.Version) return Results.Conflict(new {code="OPERATIONS_CONSOLIDATION_SCHEDULE_VERSION_CONFLICT"});
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var before=new {row.Name,row.Origin,row.Destination,row.Cutoff,row.Etd,row.Version,row.CargoCutoffAt,row.DocumentCutoffAt};
            if (row.Modality=="LTL")
                await OperationsGcfStore.EnsureMasterAsync(db,row.Id,OperationsCaseAccess.UserId(http.User)!.Value,DateTimeOffset.UtcNow,ct);
            row.Name=input.Name.Trim();row.Origin=input.Origin.Trim();row.Destination=input.Destination.Trim();
            row.Cutoff=input.Cutoff;row.Etd=input.Etd;
            if (input.CargoCutoffAt is not null) row.CargoCutoffAt=string.IsNullOrEmpty(input.CargoCutoffAt)?null:input.CargoCutoffAt;
            if (input.DocumentCutoffAt is not null) row.DocumentCutoffAt=string.IsNullOrEmpty(input.DocumentCutoffAt)?null:input.DocumentCutoffAt;
            row.Version++;
            Notify(db,row);
            OperationsAuditWriter.Entity(db,"OperationsConsolidationSchedule",row.Id,OperationsCaseAccess.UserId(http.User)!.Value,
                "operations.consolidation-itinerary.updated",before,row);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new {code="OPERATIONS_CONSOLIDATION_SCHEDULE_VERSION_CONFLICT"}); }
            await tx.CommitAsync(ct);
            return Results.Ok(new {row.Id,row.Version});
        });
        api.MapPatch("/{id:guid}/dates", async (Guid id, ChangeDates input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.Edit)) return Results.Forbid();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (!company.HasValue) return Results.Forbid();
            var row = await db.ConsolidationSchedules.AsNoTracking().SingleOrDefaultAsync(
                s => s.Id == id && s.Source == "PRICING" && s.Active, ct);
            if (row is null) return Results.NotFound();
            var policy = await ConsolidationItineraryAccess.LoadAsync(http.User, db, company.Value, ct);
            if (!policy.AllowsPricing(ConsolidationItineraryAccess.Edit, row.Origin, row.Destination) ||
                !await PricingCompanyAllowsEditAsync(db, company.Value, id, ct))
                return Results.Forbid();
            if (input.ExpectedVersion < 1 || !input.Etd.HasValue ||
                !OperationsConsolidationSchedulePolicy.ValidDates(input.Cutoff, input.Etd))
                return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_SCHEDULE_INVALID" });
            // The signed operational authorization applies to this exact resource revision.
            if (input.ExpectedVersion != row.Version)
                return Results.Conflict(new { code = "OPERATIONS_CONSOLIDATION_SCHEDULE_VERSION_CONFLICT" });
            var client = http.RequestServices.GetRequiredService<PricingScheduleClient>();
            var actor = OperationsCaseAccess.UserId(http.User)!.Value;
            OperationsAuditWriter.Entity(db, "OperationsConsolidationSchedule", id, actor,
                "operations.consolidation-itinerary.pricing-dates.requested",
                new { row.Cutoff, row.Etd, row.Version }, new { companyId = company, input.Cutoff, input.Etd, input.ExpectedVersion });
            await db.SaveChangesAsync(ct);
            var result = await client.UpdateAsync(id, input.ExpectedVersion, input.Cutoff, input.Etd, ct);
            if (result.StatusCode == 409)
                return Results.Conflict(new { code = "OPERATIONS_CONSOLIDATION_SCHEDULE_VERSION_CONFLICT" });
            if (result.StatusCode != 200 || result.Schedule is null)
                return Results.Json(new { code = "OPERATIONS_PRICING_SCHEDULE_UNAVAILABLE" }, statusCode: 503);
            OperationsAuditWriter.Entity(db, "OperationsConsolidationSchedule", id, actor,
                "operations.consolidation-itinerary.pricing-dates.updated",
                new { row.Cutoff, row.Etd, row.Version }, result.Schedule);
            await db.SaveChangesAsync(ct);
            // Pricing's transactional Outbox remains the only source for projection and SignalR updates.
            return Results.Ok(result.Schedule);
        });
        api.MapPost("/{id:guid}/cases",async (Guid id,LinkCase input,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>
        {
            if (!ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.Link)) return Results.Forbid();
            var company=await access.ResolveCompanyIdAsync(http.User,ct);
            if (!company.HasValue) return Results.Forbid();
            var schedule=await db.ConsolidationSchedules.AsNoTracking().SingleOrDefaultAsync(s=>s.Id==id && s.Active &&
                (s.Source=="PRICING" || s.CompanyId==company),ct);
            if (schedule is null) return Results.NotFound();
            var policy = await ConsolidationItineraryAccess.LoadAsync(http.User, db, company.Value, ct);
            if (schedule.Source == "PRICING"
                ? !policy.AllowsPricing(ConsolidationItineraryAccess.Link, schedule.Origin, schedule.Destination)
                : !policy.Allows(ConsolidationItineraryAccess.Link, company.Value, schedule.Modality, schedule.Origin, schedule.Destination)) return Results.Forbid();
            var code=input.Idtra?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code) || code.Length>32) return Results.BadRequest();
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var operation=await access.FilterVisibleCases(db.Cases,http.User,company).SingleOrDefaultAsync(c=>c.CompanyId==company && c.Idtra==code,ct);
            if (operation is null) return Results.NotFound();
            if (!policy.HasGlobalResourceAccess)
            {
                // Linking writes the case; visibility alone (e.g. a supporting team) is not editing authority.
                var originStages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == operation.Id &&
                    s.DepartmentCode == "COORDINACION_ORIGEN" && (s.Status == "READY" || s.Status == "IN_PROGRESS"))
                    .Select(s => s.Id).ToArrayAsync(ct);
                var mayEditCase = false;
                foreach (var stageId in originStages)
                    if (await access.CanEditAssignedStageAsync(stageId, http.User, ct)) { mayEditCase = true; break; }
                if (!mayEditCase) return Results.Forbid();
            }
            if (operation.ModalityCode!=schedule.Modality || operation.Status is "COMPLETED" or "CANCELLED")
                return Results.Conflict(new {code="OPERATIONS_CONSOLIDATION_CASE_NOT_ELIGIBLE"});
            var data=OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
            var own=Guid.TryParse(data["consolidationId"]?.ToString(),out var ownId) && ownId!=Guid.Empty;
            var manual=Guid.TryParse(data["sharedItineraryId"]?.ToString(),out var manualId) && manualId!=Guid.Empty;
            if (own && (schedule.Source!="PRICING" || ownId!=id) || manual && (schedule.Source!="OPERATIONS" || manualId!=id) ||
                schedule.Source=="PRICING" && !own)
                return Results.Conflict(new {code="OPERATIONS_CONSOLIDATION_CASE_ALREADY_LINKED_OR_PRICING_REQUIRED"});
            if (schedule.Source=="OPERATIONS") data["sharedItineraryId"]=id.ToString("D");
            OperationsConsolidationSchedulePolicy.Link(data,schedule);
            if (!await OperationsGcfStore.SyncCaseAsync(db,operation,data,null,data["gcf"]?.ToString(),
                OperationsCaseAccess.UserId(http.User)!.Value,DateTimeOffset.UtcNow,ct))
                return Results.Conflict(new {code="OPERATIONS_GCF_REFERENCE_CONFLICT"});
            operation.OpeningDataJson=data.ToJsonString();
            OperationsConsolidationSchedulePolicy.Apply(operation,schedule);
            operation.Version++;operation.UpdatedAtUtc=DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db,operation.Id,null,OperationsCaseAccess.UserId(http.User)!.Value,
                "operations.consolidation-itinerary.linked",null,new {scheduleId=id});
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",JsonSerializer.Serialize(new {caseId=operation.Id,version=operation.Version})));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
            await tx.CommitAsync(ct);
            return Results.Ok(new {caseId=operation.Id});
        });
        api.MapGet("/{id:guid}/cases",async (Guid id,int? page,int? pageSize,string? countryCode,HttpContext http,
            OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>
        {
            if (!ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.ViewCases)) return Results.Forbid();
            if (id==Guid.Empty || page is <1 or >100000 || pageSize is <1 or >100) return Results.BadRequest();
            var company=await access.ResolveCompanyIdAsync(http.User,ct);
            var admin=OperationsCaseAccess.IsSystemAdministrator(http.User);
            if (!admin && !company.HasValue) return Results.Forbid();
            if (!await db.ConsolidationSchedules.AnyAsync(s=>s.Id==id && (s.Source=="PRICING" || admin || s.CompanyId==company),ct)) return Results.NotFound();
            var visible=access.FilterVisibleCases(db.Cases.AsNoTracking(),http.User,company).ForConsolidation(id);
            var country=countryCode?.Trim().ToUpperInvariant();
            if (!string.IsNullOrEmpty(country) && country!="UNSPECIFIED" && (country.Length!=2 || country.Any(x=>x<'A'||x>'Z'))) return Results.BadRequest();
            var countries=await visible.GroupBy(c=>c.DestinationCountryCode).Select(g=>new {countryCode=g.Key,count=g.Count()})
                .OrderBy(g=>g.countryCode).ToArrayAsync(ct);
            var selected=country=="UNSPECIFIED"?visible.Where(c=>c.DestinationCountryCode==null || c.DestinationCountryCode==""):
                string.IsNullOrEmpty(country)?visible:visible.Where(c=>c.DestinationCountryCode==country);
            var current=page??1;var size=pageSize??25;var total=await selected.CountAsync(ct);
            var rows=await selected.OrderBy(c=>c.DestinationCountryCode).ThenByDescending(c=>c.SequenceNumber).ThenBy(c=>c.Id)
                .Skip((current-1)*size).Take(size).Select(c=>new {caseId=c.Id,c.Idtra,c.DestinationCountryCode,c.ModalityCode,c.Status,c.SourceQuoteId,
                    gcf=db.GcfReferences.Where(g=>g.OwnerKey=="case:"+c.Id.ToString() && g.RetiredAtUtc==null)
                        .Select(g=>g.Code).FirstOrDefault(),
                    gcfMasterCountry=db.GcfReferences.Where(g=>g.OwnerKey=="case:"+c.Id.ToString() && g.RetiredAtUtc==null && g.Kind=="CHILD")
                        .Select(g=>g.ParentCode).FirstOrDefault()}).ToArrayAsync(ct);
            http.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(new {consolidationId=id,countries,page=current,pageSize=size,total,
                groups=rows.GroupBy(c=>string.IsNullOrWhiteSpace(c.DestinationCountryCode)?"UNSPECIFIED":c.DestinationCountryCode)
                    .Select(g=>new {countryCode=g.Key,cases=g.ToArray()}).ToArray()});
        });
        return app;
    }
}
