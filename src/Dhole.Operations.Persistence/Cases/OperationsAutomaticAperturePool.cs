using System.Data;
using System.Text.Json;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Initialize Aperturas and assign one authorized reviewer using the existing pool.</summary>
public static class OperationsAutomaticAperturePool
{
    public static async Task<bool> TryAssignAsync(OperationsDbContext db, Guid caseId,
        IOperationsAssignmentEligibility eligibility, CancellationToken ct, IOperationsRouteCountryResolver? locations = null)
    {
        var company = await db.Cases.AsNoTracking().Where(c => c.Id == caseId)
            .Select(c => (Guid?)c.CompanyId).SingleOrDefaultAsync(ct);
        if (!company.HasValue) return false;
        await using var tx = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct) : null;
        var key = "apertures-pool:" + company.Value.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        await OperationsChecklistSynchronizer.LockAsync(db, caseId, ct);
        var decisionKey = "apertures-decision:" + caseId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({decisionKey}, 0));", ct);
        var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == caseId && c.CompanyId == company.Value, ct);
        if (operation is null || operation.CreatedBy == Guid.Empty ||
            (operation.Status != "PENDING_VALIDATION" &&
             !(operation.ApertureType == "MANUAL" && operation.Status is ("DRAFT" or "OPEN"))))
            return false;
        var stage = await db.CaseStages.SingleOrDefaultAsync(x => x.CaseId == caseId && x.DepartmentCode == "APERTURAS", ct);
        if (stage is not null &&
            (stage.Status is not ("PENDING" or "READY" or "IN_PROGRESS" or "PENDING_VALIDATION" or "SKIPPED") ||
             stage.CompletedAtUtc.HasValue && stage.Status != "SKIPPED")) return false;
        if (await OperationsRoutingExecutionStore.OwnsExecutionAsync(db, caseId, ct)) return false;
        var downstream = await db.CaseStages.AsNoTracking().Where(x => x.CaseId == caseId &&
            x.DepartmentCode != "APERTURAS" && x.DepartmentCode != "DOCUMENTACION" &&
            x.Status != "SKIPPED" && x.Status != "CANCELLED").ToArrayAsync(ct);
        if (downstream.Any(x => x.StartedAtUtc.HasValue || x.CompletedAtUtc.HasValue ||
                x.Status is not ("PENDING" or "WAITING_ARRIVAL")) ||
            await OperationsRoutingExecutionStore.HasProgressAsync(db, caseId, downstream, ct))
        {
            await RecordPendingAsync(db, operation, stage, "DOWNSTREAM_PROGRESS_REVIEW_REQUIRED", ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return false;
        }
        if (stage?.Status == "SKIPPED" && !await db.RoutingExecutions.AnyAsync(r => r.CaseId == caseId && r.State == "PREPARED", ct))
            return false;
        if (operation.Status == "DRAFT" && OperationsOpeningDraftPolicy.MissingFields(
            operation.ModalityCode, operation.OpeningDataJson, true).Length != 0) return false;

        var missingStage = stage is null;
        stage ??= new OperationsCaseStage { CaseId = caseId, DepartmentCode = "APERTURAS" };
        var existing = await db.ApertureValidations.AsNoTracking().Where(v => v.CaseStageId == stage.Id)
            .OrderBy(v => v.Slot).ToArrayAsync(ct);
        // An already recorded approval satisfies the existing policy.
        var approved = existing.FirstOrDefault(v => v.Status == "APPROVED");
        if (approved is not null && existing.All(v => v.Status is "APPROVED" or "PENDING"))
        {
            if (locations is null) return false;
            var routing = await OperationsOpeningRouting.ResolveAsync(db, operation,
                locations.ResolveRoutingLocationsAsync, ct, historical: true,
                resolveIncoterms: locations.ResolveRoutingIncotermsAsync);
            var routingError = await OperationsRoutingExecutionStore.StartOpeningAsync(db, operation, routing, approved.UserId, ct, eligibility);
            if (routingError is not null) return false;
            await db.ApertureValidations.Where(v => v.CaseStageId == stage.Id && v.Status == "PENDING" &&
                v.ReviewedAtUtc == null && v.Comment == null).ExecuteDeleteAsync(ct);
            stage.Status = "COMPLETED";
            stage.StartedAtUtc ??= approved.AssignedAtUtc;
            stage.CompletedAtUtc ??= approved.ReviewedAtUtc ?? DateTimeOffset.UtcNow;
            stage.Version++;
            operation.Status = "APERTURA_VALIDADA";
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, caseId, stage.Id, approved.UserId,
                "operations.aperture.validation.policy-reconciled",
                existing.Select(v => new { v.Id, v.Slot, v.UserId, v.Status }).ToArray(),
                new { approved.Id, approved = true, requiredReviewers = 1, source = "SingleReviewPolicy" });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.validated.v1",
                JsonSerializer.Serialize(new { caseId, stageId = stage.Id,
                    actorId = approved.UserId, operation.CompanyId, version = operation.Version })));
            await db.SaveChangesAsync(ct);
            await OperationsChecklistSynchronizer.ReconcileAsync(db, caseId, ct);
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return true;
        }
        var reviewer = existing.FirstOrDefault(v => v.Status == "PENDING");
        if (reviewer is null && existing.Length > 0) return false;
        var previous = new { stage.TeamId, stage.Status, stage.StartedAtUtc, stage.CompletedAtUtc };
        var activeAssignment = await db.StageAssignments.AsNoTracking().SingleOrDefaultAsync(
            a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null, ct);
        var preservedTeam = stage.TeamId ?? reviewer?.TeamId ?? activeAssignment?.TeamId;
        if (preservedTeam.HasValue && !await db.Teams.AnyAsync(t => t.Id == preservedTeam &&
            t.CompanyId == operation.CompanyId && t.DepartmentCode == "APERTURAS" && t.IsActive, ct) ||
            reviewer is not null && reviewer.TeamId != preservedTeam ||
            activeAssignment is not null && (activeAssignment.TeamId != preservedTeam ||
                reviewer is not null && reviewer.UserId != activeAssignment.UserId))
        {
            await RecordPendingAsync(db, operation, stage, "OPENING_ASSIGNMENT_REVIEW_REQUIRED", ct);
            if (tx is not null) await tx.CommitAsync(ct);
            return false;
        }

        string? emailAddress = null;
        var pools = await ReviewerTeamsAsync(db, operation, preservedTeam, ct);
        AperturePoolMember? selected = null;
        if (reviewer is null)
        {
            try
            {
                selected = await SelectReviewerAsync(db, operation, pools, async (userId, token) =>
                {
                    if (activeAssignment is not null && activeAssignment.UserId != userId) return false;
                    var recipient = await eligibility.GetRecipientAsync(userId, token);
                    emailAddress = recipient?.Email;
                    return recipient?.CanReviewAperturas == true;
                }, ct);
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }

        var now = DateTimeOffset.UtcNow;
        var nextTeam = selected?.TeamId ?? preservedTeam ?? (pools.Length == 1 ? pools[0].Team.Id : (Guid?)null);
        if (reviewer is not null && !await db.TeamMembers.AnyAsync(m => m.TeamId == nextTeam &&
            m.UserId == reviewer.UserId && m.Team.IsActive, ct)) return false;
        stage.TeamId = nextTeam;
        stage.Status = nextTeam.HasValue ? "PENDING_VALIDATION" : "PENDING";
        stage.CompletedAtUtc = null;
        if (nextTeam.HasValue) stage.StartedAtUtc ??= reviewer?.AssignedAtUtc ?? activeAssignment?.AssignedAtUtc ?? now;
        var changed = missingStage || stage.TeamId != previous.TeamId || stage.Status != previous.Status ||
            stage.StartedAtUtc != previous.StartedAtUtc || stage.CompletedAtUtc != previous.CompletedAtUtc || operation.Status != "PENDING_VALIDATION";
        if (missingStage) db.Set<OperationsCaseStage>().Add(stage);
        var assignment = selected is null ? null : new OperationsApertureValidation {
            CaseStageId = stage.Id, TeamId = selected.TeamId, UserId = selected.UserId,
            Slot = 1, AssignedBy = operation.CreatedBy
        };
        if (assignment is not null) db.ApertureValidations.Add(assignment);
        if (changed || assignment is not null)
        {
            stage.Version++;
            operation.Status = "PENDING_VALIDATION";
            operation.Version++;
            operation.UpdatedAtUtc = now;
            OperationsAuditWriter.Case(db, caseId, stage.Id, operation.CreatedBy,
                assignment is null ? "operations.aperture.initialized" : "operations.aperture.validation.assigned", previous,
                new { stage.TeamId, stage.Status, stage.StartedAtUtc, userId = assignment?.UserId });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create(assignment is null
                    ? "operations.case.updated.v1" : "operations.aperture.validation.assigned.v1",
                JsonSerializer.Serialize(new { caseId, stageId = stage.Id, operation.CompanyId, version = operation.Version })));
        }
        if (reviewer is null && assignment is null)
            await RecordPendingAsync(db, operation, stage,
                pools.Length == 0 ? "NO_MATCHING_OPENING_TEAM" : "NO_AVAILABLE_AUTHORIZED_REVIEWER", ct);
        // Match Notifications' existing 24-hour backlog safety policy. Do not
        // resend notifications for untouched legacy reviewer pairs or old imports.
        var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
        if (assignment is not null && await db.AcceptedQuoteSnapshots.AsNoTracking().AnyAsync(
                s => s.CaseId == caseId && s.AcceptedAtUtc >= cutoff, ct))
        {
            db.OutboxMessages.Add(OperationsOutboxFactory.CreateOpeningAssignedNotification(
                caseId, operation.Idtra, assignment.Id, assignment.UserId));
            if (System.Net.Mail.MailAddress.TryCreate(emailAddress, out var email))
                db.OutboxMessages.Add(OperationsOutboxFactory.CreateOpeningAssignedNotification(
                    caseId, operation.Idtra, assignment.Id, assignment.UserId, email.Address));
            else
                OperationsAuditWriter.Case(db, caseId, stage.Id, operation.CreatedBy,
                    "operations.aperture.notification.email.unavailable", null, new { userId = assignment.UserId });
        }
        await db.SaveChangesAsync(ct);
        // Materialize the assigned stage's generated checklist within this transaction;
        // the existing durable backfill also repairs previously missed openings.
        await OperationsChecklistSynchronizer.ReconcileAsync(db, caseId, ct);
        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return changed || assignment is not null;
    }

    private static async Task RecordPendingAsync(OperationsDbContext db, OperationsCase operation,
        OperationsCaseStage? stage, string reason, CancellationToken ct)
    {
        const string action = "operations.aperture.assignment.pending";
        var stageId = (Guid?)stage?.Id;
        var payload = JsonSerializer.Serialize(new { reason });
        if (await db.CaseAuditEntries.AnyAsync(a => a.CaseId == operation.Id && a.CaseStageId == stageId &&
            a.ActionCode == action && a.AfterJson != null && EF.Functions.JsonContains(a.AfterJson, payload), ct)) return;
        OperationsAuditWriter.Case(db, operation.Id, stageId, operation.CreatedBy, action, null, new { reason });
        await db.SaveChangesAsync(ct);
    }

    public static async Task<AperturePoolMember?> SelectReviewerAsync(OperationsDbContext db, OperationsCase operation,
        Guid? teamId, Func<Guid, CancellationToken, Task<bool>> eligible, CancellationToken ct) =>
        await SelectReviewerAsync(db, operation, await ReviewerTeamsAsync(db, operation, teamId, ct), eligible, ct);

    private static async Task<(OperationsTeam Team, int Priority)[]> ReviewerTeamsAsync(
        OperationsDbContext db, OperationsCase operation, Guid? teamId, CancellationToken ct)
    {
        var rules = await db.AssignmentRules.AsNoTracking().Where(r => r.IsActive &&
            r.Team.IsActive && r.Team.CompanyId == operation.CompanyId && r.DepartmentCode == "APERTURAS" &&
            (r.ModalityCode == null || r.ModalityCode == operation.ModalityCode) &&
            (r.OriginCountryCode == null || r.OriginCountryCode == operation.OriginCountryCode) &&
            (r.DestinationCountryCode == null || r.DestinationCountryCode == operation.DestinationCountryCode))
            .Select(r => new { r.TeamId, r.Priority }).ToArrayAsync(ct);
        var teamIds = rules.Select(r => r.TeamId).Distinct().ToArray();
        var teamsQuery = db.Teams.AsNoTracking().Include(t => t.Members).Where(t =>
            t.IsActive && t.CompanyId == operation.CompanyId && t.DepartmentCode == "APERTURAS");
        if (teamId.HasValue) teamsQuery = teamsQuery.Where(t => t.Id == teamId.Value);
        else if (teamIds.Length > 0) teamsQuery = teamsQuery.Where(t => teamIds.Contains(t.Id));
        // A deliberately inactive or nonmatching configured rule must not silently become a wildcard.
        else if (await db.AssignmentRules.AnyAsync(r => r.Team.CompanyId == operation.CompanyId &&
            r.DepartmentCode == "APERTURAS", ct)) return [];
        return (await teamsQuery.ToArrayAsync(ct)).Select(team =>
            (team, rules.Where(r => r.TeamId == team.Id).Select(r => r.Priority).DefaultIfEmpty(0).Max())).ToArray();
    }

    private static async Task<AperturePoolMember?> SelectReviewerAsync(OperationsDbContext db, OperationsCase operation,
        (OperationsTeam Team, int Priority)[] pools, Func<Guid, CancellationToken, Task<bool>> eligible, CancellationToken ct)
    {
        if (pools.Length == 0) return null;
        var workloads = await db.ApertureValidations.AsNoTracking()
            .Where(v => v.Status == "PENDING" && v.CaseStage.Case.CompanyId == operation.CompanyId &&
                v.CaseStage.Status == "PENDING_VALIDATION" && v.CaseStage.Case.Status == "PENDING_VALIDATION" &&
                !db.ApertureValidations.Any(previous => previous.CaseStageId == v.CaseStageId && previous.Status == "PENDING" && previous.Slot < v.Slot))
            .GroupBy(v => v.UserId).Select(gr => new { UserId = gr.Key,
                Points = gr.Sum(v => v.CaseStage.Case.ComplexityPoints) })
            .ToDictionaryAsync(x => x.UserId, x => x.Points, ct);
        var stageWorkloads = await db.StageAssignments.AsNoTracking()
            .Where(v => v.ReleasedAtUtc == null && v.CaseStage.Case.CompanyId == operation.CompanyId &&
                v.CaseStage.Case.Status != "CANCELLED" &&
                v.CaseStage.Status != "COMPLETED" && v.CaseStage.Status != "SKIPPED")
            .GroupBy(v => v.UserId).Select(gr => new { UserId = gr.Key, Points = gr.Sum(v => v.AssignedPoints) })
            .ToDictionaryAsync(x => x.UserId, x => x.Points, ct);
        var candidates = pools.SelectMany(pool => pool.Team.Members
            .Where(member => member.IsAvailable && member.CapacityPoints > 0)
            .Select(member => new AperturePoolMember(pool.Team.Id, member.UserId, member.CapacityPoints,
                workloads.GetValueOrDefault(member.UserId) + stageWorkloads.GetValueOrDefault(member.UserId),
                pool.Priority))).ToList();
        while (OperationsDualPoolScoring.SelectSingle(candidates, operation.ComplexityPoints) is { } selected)
        {
            if (await eligible(selected.UserId, ct)) return selected;
            candidates.RemoveAll(x => x.UserId == selected.UserId);
        }
        return null;
    }
}
