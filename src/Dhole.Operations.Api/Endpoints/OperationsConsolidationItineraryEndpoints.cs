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
    public sealed record SaveSchedule(string Name,string Modality,string Origin,string Destination,DateOnly? Cutoff,DateOnly? Etd,long? ExpectedVersion,string? CargoCutoffAt=null,string? DocumentCutoffAt=null,TransportDraft? Transport=null);
    public sealed record LinkCase(string Idtra, Guid? LegId = null, long? ExpectedCaseVersion = null, long? ExpectedLegVersion = null);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record ChangeDates(long ExpectedVersion, DateOnly? Cutoff, DateOnly? Etd);
    
    public sealed record TransportEquipmentInput(Guid Id, string Number, string? Seal);
    public sealed record TransportDraft(long ExpectedTransportVersion, DateOnly? Eta, string? Vessel, string? Voyage,
        string? Booking, TransportEquipmentInput[] Equipment);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record SaveTransport(long ExpectedScheduleVersion, long ExpectedTransportVersion,
        DateOnly? Eta, string? Vessel, string? Voyage, string? Booking, TransportEquipmentInput[] Equipment);

    private static object TransportResponse(OperationsConsolidationSchedule schedule, OperationsConsolidationTransport? data) =>
        new { scheduleId = schedule.Id, scheduleVersion = schedule.Version, transportVersion = data?.Version ?? 0,
            schedule.Modality, schedule.Etd, eta = data?.Eta, vessel = data?.Vessel, voyage = data?.Voyage,
            booking = data?.Booking, equipment = data?.Equipment.Where(e => e.Active).OrderBy(e => e.Id)
                .Select(e => new TransportEquipmentInput(e.Id, e.Number, e.Seal)).ToArray() ?? [] };

    private static async Task<(object? Response, IResult? Error)> PersistTransportAsync(OperationsDbContext db,
        OperationsConsolidationSchedule schedule, TransportDraft input, Guid actor, CancellationToken ct)
    {
        if (input.ExpectedTransportVersion < 0 || input.Equipment is null ||
            input.Equipment.Any(e => e is null || e.Id == Guid.Empty || string.IsNullOrWhiteSpace(e.Number)) ||
            input.Equipment.Select(e => e.Id).Distinct().Count() != input.Equipment.Length)
            return (null, Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_TRANSPORT_INVALID" }));
        var id = schedule.Id;
            var row = await db.ConsolidationTransport.Include(x => x.Equipment).SingleOrDefaultAsync(x => x.ScheduleId == id, ct);
            if ((row?.Version ?? 0) != input.ExpectedTransportVersion)
                return (null, Results.Conflict(new { code = "OPERATIONS_CONSOLIDATION_TRANSPORT_VERSION_CONFLICT" }));

            var proposed = new OperationsConsolidationTransport { ScheduleId = id, Version = (row?.Version ?? 0) + 1,
                UpdatedBy = actor, UpdatedAtUtc = DateTimeOffset.UtcNow,
                Eta = input.Eta, Vessel = NormalizeTransportText(input.Vessel), Voyage = NormalizeTransportText(input.Voyage),
                Booking = NormalizeTransportText(input.Booking),
                Equipment = input.Equipment.Select(e => new OperationsConsolidationEquipment
                    { ScheduleId = id, Id = e.Id, Number = e.Number.Trim(), Seal = NormalizeTransportText(e.Seal) }).ToList() };
            if (!OperationsConsolidationTransportPolicy.Valid(schedule, proposed))
                return (null, Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_TRANSPORT_INVALID" }));
            var before = JsonSerializer.Serialize(TransportResponse(schedule, row));
            if (row is null)
            {
                row = proposed;
                db.ConsolidationTransport.Add(row);
            }
            else
            {
                var removed = row.Equipment.Where(e => e.Active && proposed.Equipment.All(p => p.Id != e.Id)).ToArray();
                var removedIds = removed.Select(e => e.Id).ToArray();
                if (proposed.Equipment.Any(e => row.Equipment.Any(old => old.Id == e.Id && !old.Active)) ||
                    await db.ConsolidationEquipmentAssignments.AnyAsync(a => a.ScheduleId == id &&
                        removedIds.Contains(a.EquipmentId) && a.RetiredAtUtc == null, ct))
                    return (null, Results.Conflict(new { code = "OPERATIONS_CONSOLIDATION_EQUIPMENT_ASSIGNMENT_CONFLICT" }));

                foreach (var old in removed) old.Active = false;
                foreach (var next in proposed.Equipment)
                {
                    var existing = row.Equipment.SingleOrDefault(e => e.Id == next.Id);
                    if (existing is null) row.Equipment.Add(next);
                    else { existing.Number = next.Number; existing.Seal = next.Seal; }
                }
                row.Eta = proposed.Eta; row.Vessel = proposed.Vessel; row.Voyage = proposed.Voyage;
                row.Booking = proposed.Booking; row.Version = proposed.Version;
                row.UpdatedBy = proposed.UpdatedBy; row.UpdatedAtUtc = proposed.UpdatedAtUtc;
            }
            var after = TransportResponse(schedule, row);
            OperationsAuditWriter.Entity(db, "OperationsConsolidationSchedule", id,
                actor, "operations.consolidation-itinerary.transport.updated",
                JsonSerializer.Deserialize<JsonElement>(before), after);
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.consolidation-itinerary.changed.v1",
                JsonSerializer.Serialize(new { scheduleId = id, version = schedule.Version, transportVersion = row.Version })));
            try
            {
                await db.SaveChangesAsync(ct);
                await OperationsConsolidationTransportSynchronizer.SynchronizeAsync(db, schedule, row, proposed.UpdatedBy, ct);
            }
            catch (DbUpdateConcurrencyException)
            { return (null, Results.Conflict(new { code = "OPERATIONS_CONSOLIDATION_TRANSPORT_VERSION_CONFLICT" })); }

        return (after, null);
    }

    public sealed record AssignTransportEquipment(Guid CaseId, Guid? LegId, long ExpectedTransportVersion, Guid[] EquipmentIds);

    private static string? NormalizeTransportText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool Valid(SaveSchedule input) =>
        !string.IsNullOrWhiteSpace(input.Name) && input.Name.Length<=200 &&
        input.Modality is "LCL" or "LTL" or "FCL" or "FTL" or "AIR" &&
        !string.IsNullOrWhiteSpace(input.Origin) && input.Origin.Length<=250 &&
        !string.IsNullOrWhiteSpace(input.Destination) && input.Destination.Length<=250 &&
        (!input.Etd.HasValue || !input.Cutoff.HasValue || input.Cutoff.Value <= input.Etd.Value) &&
        (input.Modality is "LCL" or "LTL" || input.Etd.HasValue && input.Transport is null) &&
        (string.IsNullOrEmpty(input.CargoCutoffAt) || OperationsOriginDetails.ValidCutoffInstant(input.CargoCutoffAt)) &&
        (string.IsNullOrEmpty(input.DocumentCutoffAt) || OperationsOriginDetails.ValidCutoffInstant(input.DocumentCutoffAt));

    private static void Notify(OperationsDbContext db, OperationsConsolidationSchedule row) =>
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.consolidation-itinerary.changed.v1",
            JsonSerializer.Serialize(new {scheduleId=row.Id,version=row.Version})));

    public static IEndpointRouteBuilder MapOperationsConsolidationItineraryEndpoints(this IEndpointRouteBuilder app)
    {
        var api=app.MapGroup("/api/operations/consolidation-itineraries").RequireAuthorization();
        api.MapGet("/",async (int? page,int? pageSize,string? search,string? modality,Guid? planningCaseId,Guid? planningLegId,HttpContext http,
            OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct) =>
        {
            if (!ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.View)) return Results.Forbid();
            if (page is <1 or >100000 || pageSize is <1 or >100 || search?.Length>200) return Results.BadRequest();
            var admin=OperationsCaseAccess.IsSystemAdministrator(http.User);
            var company=await access.ResolveCompanyIdAsync(http.User,ct);
            if (!admin && !company.HasValue) return Results.Forbid();
            OperationsCase? planningCase = null;
            OperationsItineraryLeg? planningLeg = null;
            if (planningCaseId.HasValue || planningLegId.HasValue)
            {
                if (!planningCaseId.HasValue || !planningLegId.HasValue ||
                    !ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.Link)) return Results.Forbid();
                planningCase = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == planningCaseId, ct);
                if (planningCase is null || !await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, planningCase, ct)) return Results.Forbid();
                planningLeg = await db.ItineraryLegs.AsNoTracking().SingleOrDefaultAsync(l => l.Id == planningLegId && l.CaseId == planningCaseId, ct);
                if (planningLeg is null) return Results.NotFound();
            }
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
            var capabilities = items.Select(s => new {s.Id,s.Name,s.Modality,s.Origin,s.Destination,s.Cutoff,s.Etd,s.Version,s.Source,s.CargoCutoffAt,s.DocumentCutoffAt,s.gcfMaster,
                canEdit = s.Source == "PRICING" ? policy?.AllowsPricingEdit(s.CompanyId) == true :
                    s.CompanyId.HasValue && policy?.Allows(ConsolidationItineraryAccess.Edit, s.CompanyId.Value, s.Modality, s.Origin, s.Destination) == true,
                canLink = planningCase != null && planningLeg != null
                    ? OperationsConsolidationSchedulePolicy.CanLinkLeg(new OperationsConsolidationSchedule
                        { Id = s.Id, CompanyId = s.CompanyId, Source = s.Source, Active = true, Modality = s.Modality, Name = s.Name,
                            Origin = s.Origin, Destination = s.Destination }, planningCase,
                            OperationsWorkflow2027Endpoints.Shipment(planningCase), planningLeg)
                    : s.Source == "PRICING"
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
            if (input.Transport is not null)
            {
                var (_, error) = await PersistTransportAsync(db, row, input.Transport, OperationsCaseAccess.UserId(http.User)!.Value, ct);
                if (error is not null) return error;
            }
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
            try
            {
                await db.SaveChangesAsync(ct);
                if (input.Transport is not null)
                {
                    var (_, error) = await PersistTransportAsync(db, row, input.Transport, OperationsCaseAccess.UserId(http.User)!.Value, ct);
                    if (error is not null) return error;
                }
                else
                {
                    var transport = await db.ConsolidationTransport.AsNoTracking().Include(x => x.Equipment).SingleOrDefaultAsync(x => x.ScheduleId == id, ct);
                    if (transport is not null)
                    {
                        if (!OperationsConsolidationTransportPolicy.Valid(row, transport)) return Results.BadRequest(new {code="OPERATIONS_CONSOLIDATION_TRANSPORT_INVALID"});
                        await OperationsConsolidationTransportSynchronizer.SynchronizeAsync(db, row, transport, OperationsCaseAccess.UserId(http.User)!.Value, ct);
                    }
                }
            }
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
            if (!policy.AllowsPricingEdit(row.CompanyId))
                return Results.Forbid();
            if (input.ExpectedVersion < 1 || !input.Etd.HasValue ||
                !OperationsConsolidationSchedulePolicy.ValidDates(input.Cutoff, input.Etd))
                return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_SCHEDULE_INVALID" });
            var storedEta = await db.ConsolidationTransport.AsNoTracking().Where(t => t.ScheduleId == id).Select(t => t.Eta).SingleOrDefaultAsync(ct);
            if (storedEta.HasValue && input.Etd.HasValue && input.Etd.Value > storedEta.Value)
                return Results.Conflict(new { code = "OPERATIONS_CONSOLIDATION_TRANSPORT_DATE_CONFLICT" });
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
        // Transport execution is owned by Operations; Pricing retains its authoritative calendar revision.
        api.MapGet("/{id:guid}/transport", async (Guid id, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            if (!ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.View)) return Results.Forbid();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            if (!admin && !company.HasValue) return Results.Forbid();
            var schedule = await db.ConsolidationSchedules.AsNoTracking().SingleOrDefaultAsync(s =>
                s.Id == id && s.Active && (s.Modality == "LCL" || s.Modality == "LTL") &&
                (s.Source == "PRICING" || admin || s.CompanyId == company), ct);
            if (schedule is null) return Results.NotFound();
            var data = await db.ConsolidationTransport.AsNoTracking().Include(x => x.Equipment)
                .SingleOrDefaultAsync(x => x.ScheduleId == id, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(TransportResponse(schedule, data));
        });
        api.MapPut("/{id:guid}/transport", async (Guid id, SaveTransport input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.Edit)) return Results.Forbid();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (!company.HasValue) return Results.Forbid();
            if (input.ExpectedScheduleVersion < 1 || input.ExpectedTransportVersion < 0 || input.Equipment is null ||
                input.Equipment.Any(e => e is null || e.Id == Guid.Empty || string.IsNullOrWhiteSpace(e.Number)) ||
                input.Equipment.Select(e => e.Id).Distinct().Count() != input.Equipment.Length)
                return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_TRANSPORT_INVALID" });

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Serialize the initial insert and later transport revisions against the canonical calendar row.
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM operations.operations_consolidation_schedules WHERE id={id} FOR UPDATE", ct);
            var schedule = await db.ConsolidationSchedules.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == id && x.Active && (x.Modality == "LCL" || x.Modality == "LTL"), ct);
            if (schedule is null) return Results.NotFound();
            var policy = await ConsolidationItineraryAccess.LoadAsync(http.User, db, company.Value, ct);
            if (schedule.Source == "PRICING" ? !policy.AllowsPricingEdit(schedule.CompanyId) :
                !schedule.CompanyId.HasValue || !policy.Allows(ConsolidationItineraryAccess.Edit,
                    schedule.CompanyId.Value, schedule.Modality, schedule.Origin, schedule.Destination))
                return Results.Forbid();
            if (input.ExpectedScheduleVersion != schedule.Version)
                return Results.Conflict(new { code = "OPERATIONS_CONSOLIDATION_TRANSPORT_VERSION_CONFLICT" });
            var (after, error) = await PersistTransportAsync(db, schedule,
                new TransportDraft(input.ExpectedTransportVersion, input.Eta, input.Vessel, input.Voyage, input.Booking, input.Equipment),
                OperationsCaseAccess.UserId(http.User)!.Value, ct);
            if (error is not null) return error;
            await tx.CommitAsync(ct);
            return Results.Ok(after);
        });
        api.MapPut("/{id:guid}/transport/assignments", async (Guid id, AssignTransportEquipment input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.Edit) ||
                !ConsolidationItineraryAccess.HasAction(http.User, ConsolidationItineraryAccess.ViewCases)) return Results.Forbid();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (!company.HasValue) return Results.Forbid();
            if (input.CaseId == Guid.Empty || input.LegId == Guid.Empty || input.EquipmentIds is null ||
                input.EquipmentIds.Any(e => e == Guid.Empty) || input.EquipmentIds.Distinct().Count() != input.EquipmentIds.Length)
                return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_EQUIPMENT_ASSIGNMENT_INVALID" });
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM operations.operations_consolidation_schedules WHERE id={id} FOR UPDATE", ct);
            var schedule = await db.ConsolidationSchedules.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && s.Active, ct);
            if (schedule is null) return Results.NotFound();
            var policy = await ConsolidationItineraryAccess.LoadAsync(http.User, db, company.Value, ct);
            if (schedule.Source == "PRICING" ? !policy.AllowsPricingEdit(schedule.CompanyId) :
                !schedule.CompanyId.HasValue || !policy.Allows(ConsolidationItineraryAccess.Edit, schedule.CompanyId.Value,
                    schedule.Modality, schedule.Origin, schedule.Destination)) return Results.Forbid();
            var operation = await access.FilterVisibleCases(db.Cases.AsNoTracking(), http.User, company)
                .SingleOrDefaultAsync(c => c.Id == input.CaseId, ct);
            if (operation is null) return Results.NotFound();
            await OperationsStageChecklistGate.LockAsync(db, operation.Id, ct);
            operation = await access.FilterVisibleCases(db.Cases.AsNoTracking(), http.User, company)
                .SingleOrDefaultAsync(c => c.Id == input.CaseId, ct);
            if (operation is null) return Results.NotFound();
            if (input.LegId.HasValue)
            {
                var leg = await db.ItineraryLegs.AsNoTracking().SingleOrDefaultAsync(l => l.CaseId == operation.Id && l.Id == input.LegId, ct);
                var shipment = OperationsWorkflow2027Endpoints.Shipment(operation);
                if (leg is null || !OperationsConsolidationTransportPolicy.AppliesToLeg(schedule, operation, leg, shipment))
                    return Results.Conflict(new {code="OPERATIONS_CONSOLIDATION_EQUIPMENT_ASSIGNMENT_INVALID"});
            }
            else if (!OperationsConsolidationTransportProjection.OwnsOrigin(schedule, operation))
                return Results.Conflict(new {code="OPERATIONS_CONSOLIDATION_EQUIPMENT_ASSIGNMENT_INVALID"});
            var transport = await db.ConsolidationTransport.Include(t => t.Equipment).SingleOrDefaultAsync(t => t.ScheduleId == id, ct);
            if (transport is null || transport.Version != input.ExpectedTransportVersion)
                return Results.Conflict(new {code="OPERATIONS_CONSOLIDATION_TRANSPORT_VERSION_CONFLICT"});
            if (input.EquipmentIds.Any(e => !transport.Equipment.Any(eq => eq.Id == e && eq.Active)))
                return Results.BadRequest(new {code="OPERATIONS_CONSOLIDATION_EQUIPMENT_ASSIGNMENT_INVALID"});
            var active = await db.ConsolidationEquipmentAssignments.Where(a => a.ScheduleId == id &&
                a.CaseId == operation.Id && a.LegId == input.LegId && a.RetiredAtUtc == null).ToArrayAsync(ct);
            var previous = active.Select(a => a.EquipmentId).ToArray();
            // Do not claim a change on the same assignment set.
            if (previous.Order().SequenceEqual(input.EquipmentIds.Order()))
                return Results.Ok(new {transportVersion=transport.Version});
            foreach (var old in active.Where(a => !input.EquipmentIds.Contains(a.EquipmentId)))
                old.RetiredAtUtc = DateTimeOffset.UtcNow;
            foreach (var e in input.EquipmentIds.Where(e => !previous.Contains(e)))
                db.ConsolidationEquipmentAssignments.Add(new OperationsConsolidationEquipmentAssignment
                    {ScheduleId=id, EquipmentId=e, CaseId=operation.Id, LegId=input.LegId});
            var actor = OperationsCaseAccess.UserId(http.User)!.Value;
            transport.Version++; transport.UpdatedBy=actor; transport.UpdatedAtUtc=DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, operation.Id, null, actor, "operations.consolidation-itinerary.equipment-assigned",
                new { scheduleId=id, input.LegId, equipmentIds=previous },
                new { scheduleId=id, input.LegId, equipmentIds=input.EquipmentIds, transport.Version });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.consolidation-itinerary.changed.v1",
                JsonSerializer.Serialize(new {scheduleId=id, version=schedule.Version, transportVersion=transport.Version})));
            try
            {
                await db.SaveChangesAsync(ct);
                await OperationsConsolidationTransportSynchronizer.SynchronizeAsync(db, schedule, transport, actor, ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new {code="OPERATIONS_CONSOLIDATION_TRANSPORT_VERSION_CONFLICT"}); }
            await tx.CommitAsync(ct);
            return Results.Ok(new {transportVersion=transport.Version});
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
            if (!input.LegId.HasValue && (schedule.Source == "PRICING"
                ? !policy.AllowsPricing(ConsolidationItineraryAccess.Link, schedule.Origin, schedule.Destination)
                : !policy.Allows(ConsolidationItineraryAccess.Link, company.Value, schedule.Modality, schedule.Origin, schedule.Destination))) return Results.Forbid();
            var code=input.Idtra?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code) || code.Length>32) return Results.BadRequest();
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var operation=await access.FilterVisibleCases(db.Cases,http.User,company).SingleOrDefaultAsync(c=>c.CompanyId==company && c.Idtra==code,ct);
            if (operation is null) return Results.NotFound();
            await OperationsStageChecklistGate.LockAsync(db, operation.Id, ct);
            await db.Entry(operation).ReloadAsync(ct);
            if (operation.Status is "COMPLETED" or "CANCELLED" or "CLOSED") return Results.Forbid();
            if (input.LegId.HasValue)
            {
                if (input.LegId == Guid.Empty || !input.ExpectedCaseVersion.HasValue || !input.ExpectedLegVersion.HasValue)
                    return Results.BadRequest(new { code = "OPERATIONS_HUB_LINK_VERSION_REQUIRED" });
                if (operation.Version != input.ExpectedCaseVersion) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
                var legs = await db.ItineraryLegs.Where(l => l.CaseId == operation.Id && l.Status != "CANCELLED")
                    .OrderBy(l => l.Sequence).ToArrayAsync(ct);
                var leg = legs.SingleOrDefault(l => l.Id == input.LegId);
                if (leg is null) return Results.NotFound();
                if (leg.Version != input.ExpectedLegVersion) return Results.Conflict(new { code = "OPERATIONS_LEG_VERSION_CONFLICT" });
                var now = DateTimeOffset.UtcNow;
                var regionalHub = OperationsRegionalHubPolicy.IsRoute(legs, OperationsWorkflow2027Endpoints.Shipment(operation));
                var owner = regionalHub ? OperationsRegionalHubPolicy.OwnerStageId(leg, legs, now) :
                    OperationsPanamaHandoffPolicy.OwnerStageId(leg, OperationsPanamaHandoffPolicy.Route(legs), now);
                var ownerStage = await db.CaseStages.AsNoTracking().SingleOrDefaultAsync(s => s.Id == owner && s.CaseId == operation.Id, ct);
                if (ownerStage is null || !await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, ct))
                    return Results.Forbid();
                // Route compatibility and draft-only protection below apply to every planner,
                // regardless of which department owns the eventual execution.
                var shared = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
                var shipment = shared["shipmentType"]?.ToString()?.Trim().ToUpperInvariant() ?? operation.ModalityCode;
                if (!OperationsConsolidationSchedulePolicy.CanLinkLeg(schedule, operation, shipment, leg))
                    return Results.Conflict(new { code = "OPERATIONS_HUB_CONSOLIDATION_ROUTE_MISMATCH" });
                if (leg.ConsolidationScheduleId == schedule.Id)
                    return Results.Ok(new { caseId = operation.Id, legId = leg.Id, caseVersion = operation.Version, legVersion = leg.Version });
                var before = new { leg.ConsolidationScheduleId, leg.ConsolidationReferenceSnapshot };
                leg.ConsolidationScheduleId = schedule.Id;
                leg.ConsolidationReferenceSnapshot = schedule.Name;
                leg.Version++;
                operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                OperationsAuditWriter.Case(db, operation.Id, owner, OperationsCaseAccess.UserId(http.User)!.Value,
                    "operations.itinerary.consolidation.linked", before, new { legId = leg.Id, scheduleId = schedule.Id, schedule.Name, leg.Version });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.itinerary.changed.v1",
                    JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version, legId = leg.Id })));
                try
                {
                    await db.SaveChangesAsync(ct);
                    var transport = await db.ConsolidationTransport.AsNoTracking().Include(x => x.Equipment).SingleOrDefaultAsync(x => x.ScheduleId == id, ct);
                    if (transport is not null)
                        await OperationsConsolidationTransportSynchronizer.SynchronizeAsync(db, schedule, transport, OperationsCaseAccess.UserId(http.User)!.Value, ct, operation.Id);
                    else
                    {
                        await OperationsChecklistSynchronizer.ReconcileAsync(db, operation.Id, ct);
                        await db.SaveChangesAsync(ct);
                    }
                }
                catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
                await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = operation.Id, legId = leg.Id, caseVersion = operation.Version, legVersion = leg.Version });
            }
            // Calendar editing is independent, but changing the inherited
            // Origin association is an edit to the transferred expediente.
            var originTransferred = await db.CaseStages.AnyAsync(s => s.CaseId == operation.Id &&
                s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status == "COMPLETED", ct) ||
                await db.OriginTransfers.AnyAsync(t => t.CaseId == operation.Id, ct);
            if (originTransferred && !OperationsCaseAccess.HasTransferredOriginCorrectionRole(http.User)) return Results.Forbid();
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
            try
            {
                await db.SaveChangesAsync(ct);
                var transport = await db.ConsolidationTransport.AsNoTracking().Include(x => x.Equipment).SingleOrDefaultAsync(x => x.ScheduleId == id, ct);
                if (transport is not null)
                    await OperationsConsolidationTransportSynchronizer.SynchronizeAsync(db, schedule, transport, OperationsCaseAccess.UserId(http.User)!.Value, ct, operation.Id);
            }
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
            var accessible = access.FilterVisibleCases(db.Cases.AsNoTracking(),http.User,company);
            var originalCaseIds = accessible.ForConsolidation(id).Select(c => c.Id);
            var visible = accessible.Where(c => originalCaseIds.Contains(c.Id) ||
                db.ItineraryLegs.Any(l => l.CaseId == c.Id && l.Status != "CANCELLED" && l.ConsolidationScheduleId == id));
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
            var rowIds = rows.Select(c => c.caseId).ToArray();
            var originIds = await originalCaseIds.Where(c => rowIds.Contains(c)).ToArrayAsync(ct);
            var allocationLegs = await db.ItineraryLegs.AsNoTracking().Where(l => rowIds.Contains(l.CaseId) &&
                l.ConsolidationScheduleId == id && l.Status != "CANCELLED").Select(l => new {l.CaseId,l.Id,l.FromLabel,l.ToLabel}).ToArrayAsync(ct);
            var allocations = await db.ConsolidationEquipmentAssignments.AsNoTracking().Where(a => a.ScheduleId == id &&
                rowIds.Contains(a.CaseId) && a.RetiredAtUtc == null).ToArrayAsync(ct);
            var projected = rows.Select(c => new {c.caseId,c.Idtra,c.DestinationCountryCode,c.ModalityCode,c.Status,c.SourceQuoteId,c.gcf,c.gcfMasterCountry,
                allocationScopes = (new[] { new {legId=(Guid?)null,label="Origen",
                    equipmentIds=allocations.Where(a=>a.CaseId==c.caseId && a.LegId==null).Select(a=>a.EquipmentId).ToArray()} }.Take(originIds.Contains(c.caseId) ? 1 : 0))
                    .Concat(allocationLegs.Where(l=>l.CaseId==c.caseId).Select(l=>new {legId=(Guid?)l.Id,label=l.FromLabel+" → "+l.ToLabel,
                        equipmentIds=allocations.Where(a=>a.CaseId==c.caseId && a.LegId==l.Id).Select(a=>a.EquipmentId).ToArray()})).ToArray() });
            http.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(new {consolidationId=id,countries,page=current,pageSize=size,total,
                groups=projected.GroupBy(c=>string.IsNullOrWhiteSpace(c.DestinationCountryCode)?"UNSPECIFIED":c.DestinationCountryCode)
                    .Select(g=>new {countryCode=g.Key,cases=g.ToArray()}).ToArray()});
        });
        return app;
    }
}
