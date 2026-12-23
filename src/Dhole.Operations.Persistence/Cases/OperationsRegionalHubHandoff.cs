using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>One real arrival transfers only its active owner to the verified next
/// hub/final stage. The caller owns the case lock and serializable transaction.</summary>
public static class OperationsRegionalHubHandoff
{
    public static async Task<bool> ApplyAsync(OperationsDbContext db, OperationsCase operation,
        IReadOnlyList<OperationsItineraryLeg> legs, OperationsItineraryLeg arrived,
        IReadOnlyCollection<OperationsCaseStage> stages, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var shipment=OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson))["shipmentType"]?.ToString()?.Trim().ToUpperInvariant() ?? operation.ModalityCode;
        if(actor==Guid.Empty || !OperationsRegionalHubPolicy.IsRoute(legs,shipment) ||
           operation.Status is not ("ACTIVE" or "OPEN" or "APERTURA_VALIDADA") ||
           !legs.Contains(arrived) || !OperationsPanamaHandoffPolicy.Arrived(arrived,now) ||
           legs[0].FromCountryCode!=operation.OriginCountryCode || legs[^1].ToCountryCode!=operation.DestinationCountryCode) return false;
        var ownerId=OperationsRegionalHubPolicy.OwnerStageId(arrived,legs,now);
        var ownerDepartment=OperationsRegionalHubPolicy.OwnerDepartment(arrived,legs,now);
        var owner=stages.SingleOrDefault(s=>s.Id==ownerId && s.CaseId==operation.Id && s.DepartmentCode==ownerDepartment);
        var receiver=stages.SingleOrDefault(s=>s.Id==arrived.DestinationStageId && s.CaseId==operation.Id &&
            s.DepartmentCode==OperationsItineraryPolicy.DestinationDepartment(arrived.ToCountryCode));
        if(owner is null || receiver is null || owner.Id==receiver.Id ||
           owner.Status is not ("READY" or "IN_PROGRESS" or "COMPLETED") ||
           receiver.Status is not ("WAITING_ARRIVAL" or "PENDING" or "READY" or "IN_PROGRESS" or "COMPLETED")) return false;
        var previous=legs.FirstOrDefault(l=>l.Sequence==arrived.Sequence-1);
        if(previous!=null && (!OperationsPanamaHandoffPolicy.Arrived(previous,now) || previous.DestinationExecutionJson==null)) return false;
        if(arrived.DestinationKind=="ENTRY_TRANSFER" && !await db.CaseServiceLines.AnyAsync(s=>
            s.Id==arrived.DestinationServiceLineId && s.CaseId==operation.Id && !s.RequiresPricingReview,ct)) return false;
        if(owner.Status=="COMPLETED" && receiver.Status!="WAITING_ARRIVAL") return true;
        if(owner.Status!="COMPLETED")
        {
            owner.Status="COMPLETED"; owner.CompletedAtUtc=now; owner.Version++;
            foreach(var assignment in await db.StageAssignments.Where(a=>a.CaseStageId==owner.Id && a.ReleasedAtUtc==null).ToArrayAsync(ct))
                assignment.ReleasedAtUtc=now;
            OperationsAuditWriter.Case(db,operation.Id,owner.Id,actor,"operations.hub.destination.transferred",null,
                new { legId=arrived.Id, fromDepartment=owner.DepartmentCode, destinationStageId=receiver.Id, department=receiver.DepartmentCode, automatic=true });
        }
        if(ownerDepartment=="TRANSITO")
        {
            foreach(var task in await db.CaseTasks.Where(t=>t.CaseId==operation.Id&&t.CaseStageId==owner.Id&&
                t.RuleCode=="TRANSIT_2027_DESTINATION_HANDOVER"&&(t.OwnerTeamId==null||t.OwnerTeamId==owner.TeamId)&&
                (t.Status=="PENDING"||t.Status=="IN_PROGRESS")).ToArrayAsync(ct))
            {
                task.Status="COMPLETED"; task.CompletedBy=actor; task.CompletedAtUtc=now; task.CompletionSource="AUTOMATIC";
                task.UpdatedAtUtc=now; task.Version++;
                OperationsAuditWriter.Case(db,operation.Id,owner.Id,actor,"operations.checklist.automatically-completed",null,
                    new { task.Id, task.RuleCode, source="HUB_ACTUAL_ARRIVAL" });
            }
        }
        if(receiver.Status=="WAITING_ARRIVAL")
        {
            receiver.Status="PENDING"; receiver.Version++;
            OperationsAuditWriter.Case(db,operation.Id,receiver.Id,actor,"operations.workflow.stage.queued",null,
                new { receiver.DepartmentCode, legId=arrived.Id, receiver.Version, automatic=true });
        }
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.itinerary.changed.v1",
            JsonSerializer.Serialize(new { caseId=operation.Id, version=operation.Version+1, legId=arrived.Id })));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",
            JsonSerializer.Serialize(new { caseId=operation.Id })));
        return true;
    }
}
