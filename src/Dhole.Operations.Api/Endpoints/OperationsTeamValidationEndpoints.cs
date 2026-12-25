using System.Text.Json;
using Dhole.Operations.Persistence.Messaging;
using Dhole.Operations.Application.Cases;
using System.Data;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>One individually audited Aperturas validation decision per case.</summary>
public static class OperationsTeamValidationEndpoints
{
    public sealed record AssignReviewersRequest(Guid? TeamId);
    public sealed record ReviewDecisionRequest(string Decision, string? Comment, long? ExpectedVersion = null);

    // Supervisory approval is explicit, never an impersonation of the pool assignee.
    // Both the assigned reviewer and the actual decision actor are retained in audit.
    public static bool MayDecide(bool hasReviewScope, bool isAssignedActiveMember, bool isSystemAdministrator, bool isActiveAperturesSupervisor) =>
        hasReviewScope && (isAssignedActiveMember || isSystemAdministrator || isActiveAperturesSupervisor);

    private static Task<bool> IsAperturesSupervisorAsync(OperationsDbContext db, Guid actor, Guid? teamId, Guid companyId, CancellationToken ct) =>
        db.TeamMembers.AsNoTracking().AnyAsync(m => m.UserId == actor && m.TeamId == teamId &&
            m.Team.IsActive && m.Team.CompanyId == companyId && m.Team.DepartmentCode == "APERTURAS" && m.IsSupervisor, ct);

    public static IEndpointRouteBuilder MapOperationsTeamValidationEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();
        api.MapGet("/apertures/validation-queue", async (
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            int? page, int? pageSize, string? q, string? status, string? apertureType,
            CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.case.read"))
                return Results.Forbid();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) && company is null) return Results.Forbid();
            var query = access.FilterVisibleCases(db.Cases.AsNoTracking(), http.User, company,
                    department: "APERTURAS")
                .Where(c => c.Status != "CANCELLED" && c.ApertureType == "AUTOMATIC" && c.Stages.Any(s =>
                    s.DepartmentCode == "APERTURAS" && s.Status != "COMPLETED" && s.Status != "SKIPPED"));
            if (q is { Length: > 120 } || status is { Length: > 40 } ||
                (apertureType is not null && apertureType is not ("" or "MANUAL" or "AUTOMATIC")))
                return Results.BadRequest(new { code = "OPERATIONS_APERTURE_FILTER_INVALID" });
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pattern = "%" + q.Trim().Replace("%", @"\%").Replace("_", @"\_") + "%";
                query = query.Where(c => EF.Functions.ILike(c.Idtra, pattern, @"\"));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var value = status.Trim().ToUpperInvariant();
                query = query.Where(c => c.Status == value);
            }
            if (!string.IsNullOrWhiteSpace(apertureType))
                query = query.Where(c => c.ApertureType == apertureType);
            var n = Math.Max(page ?? 1, 1);
            var size = Math.Clamp(pageSize ?? 25, 1, 100);
            return Results.Ok(new {
                page = n, pageSize = size, total = await query.CountAsync(ct),
                items = await query.OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id)
                    .Skip((n - 1) * size).Take(size).Select(c => new {
                        c.Id, c.Idtra, c.CompanyId, c.AccountId, c.ModalityCode,
                        c.Status, c.Priority, c.ApertureType, c.SourceQuoteId, c.SourceQuoteOptionId,
                        c.CreatedAtUtc,
                        Validators = db.ApertureValidations.Where(v => v.CaseStage.CaseId == c.Id)
                            .OrderBy(v => v.Slot)
                            .Select(v => new { v.Id, v.Slot, v.UserId, v.Status }).ToArray()
                    }).ToArrayAsync(ct)
            });
        });

        api.MapGet("/cases/{caseId:guid}/aperture-validations", async (
            Guid caseId, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            if (!await access.CanReadAsync(caseId, http.User, ct)) return Results.Forbid();
            var stage = await db.CaseStages.AsNoTracking()
                .Where(s => s.CaseId == caseId && s.DepartmentCode == "APERTURAS")
                .Select(s => new { s.Id, s.Status, s.TeamId, s.Case.CompanyId, CaseStatus = s.Case.Status }).SingleOrDefaultAsync(ct);
            if (stage is null) return Results.NotFound();
            var actor = OperationsCaseAccess.UserId(http.User);
            var mayReview = actor.HasValue && stage.Status == "PENDING_VALIDATION" && stage.CaseStatus == "PENDING_VALIDATION" &&
                OperationsCaseAccess.HasScope(http.User, "operations.aperture.validation.review");
            var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            var supervisor = actor.HasValue && await IsAperturesSupervisorAsync(db, actor.Value, stage.TeamId, stage.CompanyId, ct);
            var global = OperationsCaseAccess.HasGlobalCaseAccess(http.User);
            var supervisoryReview = mayReview && (admin || global || supervisor);
            var canAssign = actor.HasValue && (admin || (OperationsCaseAccess.HasScope(http.User, "operations.aperture.validation.assign") &&
                (global || OperationsCaseAccess.HasScope(http.User, "operations.team.manage")) &&
                await access.ResolveCompanyIdAsync(http.User, ct) == stage.CompanyId));
            var validators = await db.ApertureValidations.AsNoTracking()
                .Where(v => v.CaseStageId == stage.Id).OrderBy(v => v.Slot)
                .Select(v => new { v.Id, v.TeamId, v.UserId, v.Slot, v.Status,
                    v.AssignedAtUtc, v.ReviewedAtUtc, v.Comment,
                    CanReview = mayReview && v.Status == "PENDING" &&
                        ((v.UserId == actor && db.TeamMembers.Any(m => m.TeamId == v.TeamId && m.UserId == v.UserId && m.Team.IsActive)) ||
                         (supervisoryReview && (admin || global || v.TeamId == stage.TeamId))) &&
                        !db.ApertureValidations.Any(previous => previous.CaseStageId == v.CaseStageId && previous.Status == "PENDING" && previous.Slot < v.Slot),
                    SupervisoryReview = supervisoryReview && v.UserId != actor && (admin || global || v.TeamId == stage.TeamId) }).ToArrayAsync(ct);
            return Results.Ok(new { stage = new { stage.Id, stage.Status, stage.TeamId }, requiredReviewers = 1, validators, canAssign,
                reviewBlockedReason = validators.Any(v => v.CanReview) ? null :
                    !OperationsCaseAccess.HasScope(http.User, "operations.aperture.validation.review") ? "REVIEW_SCOPE_REQUIRED" :
                    stage.Status != "PENDING_VALIDATION" || stage.CaseStatus != "PENDING_VALIDATION" ? "REVIEW_NOT_OPEN" :
                    !validators.Any(v => v.Status == "PENDING") ? "REVIEW_NOT_ASSIGNED" : "REVIEW_ASSIGNED_TO_OTHER" });
        });

        // Safe, company-scoped team choices for a manual opening. Return only
        // aggregates; never expose individual Auth identities to form creators.
        api.MapGet("/apertures/assignment-teams", async (
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            Guid? companyId, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.case.create") &&
                !OperationsCaseAccess.HasScope(http.User, "operations.aperture.validation.assign"))
                return Results.Forbid();
            var ownCompany = await access.ResolveCompanyIdAsync(http.User, ct);
            var company = OperationsCaseAccess.IsSystemAdministrator(http.User) && companyId.HasValue
                ? companyId : ownCompany;
            if (company is null || company == Guid.Empty) return Results.Forbid();
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) &&
                ownCompany != company) return Results.Forbid();

            var teams = await db.Teams.AsNoTracking()
                .Where(t => t.CompanyId == company && t.IsActive && t.DepartmentCode == "APERTURAS")
                .Select(t => new {
                    t.Id, t.Name, t.DepartmentCode,
                    AvailableReviewers = t.Members
                        .Where(m => m.IsAvailable && m.CapacityPoints > 0)
                        .Select(m => m.UserId).Distinct().Count()
                })
                .OrderBy(t => t.Name).ToArrayAsync(ct);
            return Results.Ok(teams.Select(t => new {
                t.Id, t.Name, t.DepartmentCode, t.AvailableReviewers,
                CanAssign = t.AvailableReviewers >= 1
            }));
        });

        api.MapPost("/cases/{caseId:guid}/aperture-validations/assign", async (
            Guid caseId, AssignReviewersRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, OperationsAuthUserVerifier auth, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == caseId, ct);
            if (operation is null) return Results.NotFound();
            // Manual-case creators may choose an Aperturas team for their own new
            // case; broader assignment privileges still require both management scopes.
            var manager = OperationsCaseAccess.IsSystemAdministrator(http.User) ||
                (OperationsCaseAccess.HasScope(http.User, "operations.aperture.validation.assign") &&
                 (OperationsCaseAccess.HasGlobalCaseAccess(http.User) || OperationsCaseAccess.HasScope(http.User, "operations.team.manage")));
            var creator = operation.ApertureType == "MANUAL" && operation.CreatedBy == actor.Value &&
                operation.Status == "DRAFT" &&
                OperationsCaseAccess.HasScope(http.User, "operations.case.create") &&
                input.TeamId.HasValue;
            if (!manager && !creator) return Results.Forbid();
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) &&
                await access.ResolveCompanyIdAsync(http.User, ct) != operation.CompanyId) return Results.Forbid();
            var key = "apertures-pool:" + operation.CompanyId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
            var stage = await db.CaseStages.SingleOrDefaultAsync(s =>
                s.CaseId == caseId && s.DepartmentCode == "APERTURAS", ct);
            if (stage is null) return Results.NotFound();
            if (operation.Status is "CANCELLED" or "COMPLETED" or "APERTURA_VALIDADA" ||
                stage.Status is "COMPLETED" or "SKIPPED" or "CHANGES_REQUIRED")
                return Results.Conflict(new { code = "APERTURE_NOT_ASSIGNABLE" });
            if (operation.ApertureType == "MANUAL" && (operation.Status == "DRAFT" || operation.OpeningDataJson != "{}"))
            {
                var missing = OperationsOpeningDraftValidator.MissingFields(
                    operation.ModalityCode, operation.OpeningDataJson);
                if (missing.Length > 0)
                    return Results.Conflict(new {
                        code = "APERTURE_MISSING_REQUIRED_FIELDS", missingFields = missing
                    });
            }
            var existing = await db.ApertureValidations.AsNoTracking()
                .Where(x => x.CaseStageId == stage.Id).OrderBy(x => x.Slot)
                .Select(x => new { x.Id, x.UserId, x.Slot, x.Status }).ToArrayAsync(ct);
            if (existing.Length > 0)
                return Results.Ok(new { stageId = stage.Id, assigned = existing, duplicate = true });

            var rules = await db.AssignmentRules.AsNoTracking().Where(r =>
                r.IsActive && r.Team.IsActive && r.Team.CompanyId == operation.CompanyId &&
                r.DepartmentCode == "APERTURAS" &&
                (r.ModalityCode == null || r.ModalityCode == operation.ModalityCode) &&
                (r.OriginCountryCode == null || r.OriginCountryCode == operation.OriginCountryCode) &&
                (r.DestinationCountryCode == null ||
                    r.DestinationCountryCode == operation.DestinationCountryCode))
                .Select(r => new { r.TeamId, r.Priority }).ToArrayAsync(ct);
            var teamIds = rules.Select(r => r.TeamId).Distinct().ToArray();
            var teamsQuery = db.Teams.AsNoTracking().Include(t => t.Members).Where(t =>
                t.IsActive && t.CompanyId == operation.CompanyId && t.DepartmentCode == "APERTURAS");
            if (input.TeamId.HasValue)
                teamsQuery = teamsQuery.Where(t => t.Id == input.TeamId.Value);
            else if (teamIds.Length > 0)
                teamsQuery = teamsQuery.Where(t => teamIds.Contains(t.Id));
            var teams = await teamsQuery.ToArrayAsync(ct);
            if (input.TeamId.HasValue && teams.Length == 0)
                return Results.BadRequest(new { code = "APERTURE_TEAM_NOT_AVAILABLE",
                    message = "El equipo seleccionado no existe, no pertenece a Aperturas o está inactivo." });
            var workloads = await db.ApertureValidations.AsNoTracking()
                .Where(v => v.Status == "PENDING" && v.CaseStage.Case.CompanyId == operation.CompanyId &&
                    v.CaseStage.Status == "PENDING_VALIDATION" && v.CaseStage.Case.Status == "PENDING_VALIDATION" &&
                    !db.ApertureValidations.Any(previous => previous.CaseStageId == v.CaseStageId && previous.Status == "PENDING" && previous.Slot < v.Slot))
                .GroupBy(v => v.UserId).Select(g => new {
                    UserId = g.Key, Points = g.Sum(v => v.CaseStage.Case.ComplexityPoints)
                }).ToDictionaryAsync(x => x.UserId, x => x.Points, ct);
            var candidates = teams.SelectMany(team => team.Members
                .Where(member => member.IsAvailable && member.CapacityPoints > 0)
                .Select(member => new AperturePoolMember(team.Id, member.UserId,
                    member.CapacityPoints, workloads.GetValueOrDefault(member.UserId),
                    rules.Where(r => r.TeamId == team.Id).Select(r => r.Priority)
                        .DefaultIfEmpty(0).Max()))).ToList();
            AperturePoolMember? selected;
            try
            {
                while ((selected = OperationsDualPoolScoring.SelectSingle(candidates,
                    operation.ComplexityPoints)) is not null)
                {
                    if (await auth.IsEligibleAsync(selected.UserId,
                        http.Request.Headers.Authorization.ToString(), ct, requireReview: true)) break;
                    candidates.RemoveAll(x => x.UserId == selected.UserId);
                }
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (HttpRequestException) {
                return Results.Problem(statusCode: 503, title: "Auth unavailable, validation not assigned");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) {
                return Results.Problem(statusCode: 503, title: "Auth timed out, validation not assigned");
            }
            if (selected is null)
                return Results.Conflict(new {
                    code = "POOL_REQUIRES_ELIGIBLE_USER",
                    message = "El equipo no tiene un operativo disponible y autorizado en Auth. El IDTRA existente se conserva."
                });
            var assignments = new[] {
                new OperationsApertureValidation { CaseStageId = stage.Id,
                    TeamId = selected.TeamId, UserId = selected.UserId, Slot = 1,
                    AssignedBy = actor.Value }
            };
            db.ApertureValidations.AddRange(assignments);
            stage.TeamId = selected.TeamId;
            stage.Status = "PENDING_VALIDATION";
            stage.Version++;
            operation.Status = "PENDING_VALIDATION";
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, caseId, stage.Id, actor.Value,
                "operations.aperture.validation.assigned", null,
                new { teamId = selected.TeamId, slots = assignments.Select(a =>
                    new { a.Slot, a.UserId }).ToArray() });
            // Sanitized case event for the existing Operations SignalR inbox/relay.
            db.OutboxMessages.Add(OperationsOutboxFactory.Create(
                "operations.aperture.validation.assigned.v1",
                JsonSerializer.Serialize(new { caseId, stageId = stage.Id, operation.CompanyId,
                    version = operation.Version })));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { stageId = stage.Id, teamId = selected.TeamId,
                assigned = assignments.Select(a => new { a.Id, a.Slot, a.UserId, a.Status }), duplicate = false });
        });

        api.MapPost("/cases/{caseId:guid}/aperture-validations/{validationId:guid}/decision", async (
            Guid caseId, Guid validationId, ReviewDecisionRequest input, HttpContext http,
            OperationsDbContext db, OperationsCaseAccess access, AssignStageHandler originAssigner,
            ILoggerFactory loggerFactory, IConfiguration configuration, OperationsItineraryCatalog itineraryCatalog, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null ||
                !OperationsCaseAccess.HasScope(http.User, "operations.case.read") ||
                !OperationsCaseAccess.HasScope(http.User, "operations.aperture.validation.review"))
                return Results.Forbid();
            var decision = input.Decision?.Trim().ToUpperInvariant();
            if (decision is not ("APPROVED" or "REJECTED") ||
                input.Comment?.Length > 2000 ||
                (decision == "REJECTED" && string.IsNullOrWhiteSpace(input.Comment)))
                return Results.BadRequest(new { code = "VALIDATION_DECISION_INVALID" });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await OperationsStageChecklistGate.LockAsync(db, caseId, ct);
            var key = "apertures-decision:" + caseId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
            var validation = await db.ApertureValidations.SingleOrDefaultAsync(v =>
                v.Id == validationId && v.CaseStage.CaseId == caseId, ct);
            if (validation is null) return Results.NotFound();
            var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            if (!admin)
            {
                var company = await access.ResolveCompanyIdAsync(http.User, ct);
                if (!company.HasValue || !await db.Cases.AnyAsync(c => c.Id == caseId && c.CompanyId == company.Value, ct))
                    return Results.Forbid();
            }
            var stage = await db.CaseStages.SingleAsync(s => s.Id == validation.CaseStageId, ct);
            var operation = await db.Cases.SingleAsync(c => c.Id == caseId, ct);
            var assigned = validation.UserId == actor.Value && await db.TeamMembers.AnyAsync(m => m.TeamId == validation.TeamId &&
                m.UserId == actor.Value && m.Team.IsActive, ct);
            var supervisor = validation.TeamId == stage.TeamId &&
                await IsAperturesSupervisorAsync(db, actor.Value, stage.TeamId, operation.CompanyId, ct);
            if (!MayDecide(true, assigned, admin || OperationsCaseAccess.HasGlobalCaseAccess(http.User), supervisor)) return Results.Forbid();
            if (validation.Status == decision)
                return Results.Ok(new { validation.Id, validation.Status, duplicate = true });
            if (validation.Status != "PENDING")
                return Results.Conflict(new { code = "VALIDATION_ALREADY_RESOLVED" });
            if (input.ExpectedVersion.HasValue && input.ExpectedVersion.Value != operation.Version)
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            if (stage.Status != "PENDING_VALIDATION" || operation.Status != "PENDING_VALIDATION")
                return Results.Conflict(new { code = "APERTURE_REVIEW_CLOSED" });
            if (await db.ApertureValidations.AnyAsync(v => v.CaseStageId == stage.Id &&
                v.Slot < validation.Slot && v.Status == "PENDING", ct))
                return Results.Conflict(new { code = "VALIDATION_NOT_YOUR_TURN" });
            if (decision == "APPROVED")
            {
                var missing = OperationsOpeningDraftValidator.EvaluateCase(operation.ModalityCode,
                    operation.OpeningDataJson, operation.AccountId, operation.ApertureType == "MANUAL")
                    .Where(field => field.CompletionStatus == "PENDIENTE_BLOQUEANTE")
                    .Select(field => field.FieldCode).ToArray();
                if (operation.ExecutiveUserId == Guid.Empty) missing = missing.Append("executiveUserId").Distinct().ToArray();
                if (missing.Length > 0)
                    return Results.Conflict(new { code = "APERTURE_MISSING_REQUIRED_FIELDS", missingFields = missing });
                var checklistBlocked = await OperationsStageChecklistGate.CheckAsync(db, operation, stage, actor.Value, "OPENING_REVIEW", ct);
                if (checklistBlocked is not null) return checklistBlocked;
            }
            validation.Status = decision!;
            validation.Comment = input.Comment?.Trim();
            validation.ReviewedAtUtc = DateTimeOffset.UtcNow;
            var approved = decision == "APPROVED";
            // Cancel only unused legacy reservations; historical reviewed decisions are immutable.
            var unused = await db.ApertureValidations.AsNoTracking().Where(v => v.CaseStageId == stage.Id &&
                v.Id != validation.Id && v.Status == "PENDING" && v.ReviewedAtUtc == null && v.Comment == null)
                .Select(v => new { v.Id, v.UserId, v.Slot }).ToArrayAsync(ct);
            if (unused.Length > 0)
            {
                await db.ApertureValidations.Where(v => v.CaseStageId == stage.Id &&
                    v.Id != validation.Id && v.Status == "PENDING" && v.ReviewedAtUtc == null && v.Comment == null)
                    .ExecuteDeleteAsync(ct);
                OperationsAuditWriter.Case(db, caseId, stage.Id, actor.Value,
                    "operations.aperture.validation.legacy-reservations-released", unused, new { requiredReviewers = 1 });
            }
            Guid? originStageId = null;
            if (decision == "REJECTED")
            {
                stage.Status = "CHANGES_REQUIRED";
                operation.Status = "APERTURA_REQUIERE_CAMBIOS";
            }
            else if (approved)
            {
                stage.Status = "COMPLETED";
                stage.CompletedAtUtc = DateTimeOffset.UtcNow;
                operation.Status = "APERTURA_VALIDADA";
                var eligibility = http.RequestServices.GetService<IOperationsAssignmentEligibility>();
                var prepared = await db.RoutingExecutions.SingleOrDefaultAsync(r => r.CaseId == caseId, ct);
                if (prepared is not null && (!configuration.GetValue<bool>("OperationsRoutingExecution:Enabled") ||
                    await OperationsRoutingExecutionStore.CurrentAsync(db, operation, prepared, ct)))
                {
                    if (!configuration.GetValue<bool>("OperationsRoutingExecution:Enabled")) return Results.Conflict(new { code = "ROUTING_EXECUTION_DISABLED" });
                    var routingError = await OperationsRoutingExecutionStore.ActivateAsync(db,operation,actor.Value,ct,eligibility);
                    if (routingError is not null) return Results.Conflict(new { code = routingError });
                }
                else if (configuration.GetValue<bool>("OperationsRoutingExecution:Enabled"))
                {
                    var routing = await OperationsOpeningRouting.ResolveAsync(db, itineraryCatalog, operation,
                        http.Request.Headers.Authorization.ToString(), ct);
                    var routingError = await OperationsRoutingExecutionStore.StartOpeningAsync(db, operation, routing, actor.Value, ct, eligibility);
                    if (routingError is not null)
                        return Results.Conflict(new { code = routingError, routing.Plan.ReviewReasons });
                }
                else
                {
                var existingOrigin = await db.CaseStages.SingleOrDefaultAsync(s =>
                    s.CaseId == caseId && s.DepartmentCode == "COORDINACION_ORIGEN", ct);
                if (existingOrigin is null)
                {
                    existingOrigin = new OperationsCaseStage {
                        CaseId = caseId, DepartmentCode = "COORDINACION_ORIGEN", Status = "PENDING"
                    };
                    db.CaseStages.Add(existingOrigin);
                }
                originStageId = existingOrigin.Id;
                db.OutboxMessages.Add(OperationsOutboxFactory.Create(
                    "operations.case.validated.v1",
                    JsonSerializer.Serialize(new { caseId, stageId = stage.Id,
                        originStageId, actorId = actor.Value, operation.CompanyId })));
                }
            }
            stage.Version++;
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, caseId, stage.Id, actor.Value,
                "operations.aperture.validation.reviewed",
                new { validationId, status = "PENDING" },
                new { validationId, decision, slot = validation.Slot, approved, assignedReviewerId = validation.UserId,
                    decisionActorId = actor.Value, reviewAuthority = assigned ? "ASSIGNED" : admin ? "SYSTEM_ADMIN" : "TEAM_SUPERVISOR" });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create(
                "operations.aperture.validation.reviewed.v1",
                JsonSerializer.Serialize(new { caseId, stageId = stage.Id, operation.CompanyId,
                    version = operation.Version, status = operation.Status })));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            StageAssignedResult? originAssignment = null;
            if (approved && originStageId.HasValue)
            {
                try
                {
                    // Atomic weighted-pool assignment reuses the existing handler.
                    originAssignment = await originAssigner.HandleAsync(
                        new AssignStageCommand(caseId, originStageId.Value, actor.Value), ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The approval is committed; a worker retries the unassigned
                    // stage after transient failures instead of claiming success.
                    loggerFactory.CreateLogger("Operations.Apertures.Validation")
                        .LogError(ex, "Origin assignment pending for validated case {CaseId}", caseId);
                }
            }
            var routingAssigned = approved && await db.RoutingExecutionStages.AnyAsync(s =>
                s.CaseId == caseId && s.State == "READY" && s.AssigneeId.HasValue, ct);
            return Results.Ok(new { validation.Id, validation.Status,
                assigned = routingAssigned || originAssignment is not null,
                stageStatus = stage.Status, operationStatus = operation.Status,
                approved, bothApproved = approved, requiredReviewers = 1, originStageId, originAssigned = originAssignment is not null,
                originAssigneeId = originAssignment?.UserId, duplicate = false });
        });

        api.MapPatch("/teams/{teamId:guid}/active", async (
            Guid teamId, SetTeamActiveRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.team.manage"))
                return Results.Forbid();
            var team = await db.Teams.SingleOrDefaultAsync(t => t.Id == teamId, ct);
            if (team is null) return Results.NotFound();
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) &&
                await access.ResolveCompanyIdAsync(http.User, ct) != team.CompanyId) return Results.Forbid();
            if (input.IsActive && OperationsOriginRouting.IsLegacyTransitTeam(team.DepartmentCode, team.Name))
                return Results.Conflict(new { code = "OPERATIONS_TEAM_RETIRED" });
            if (team.IsActive == input.IsActive) return Results.Ok(new { team.Id, team.IsActive, duplicate = true });
            OperationsAuditWriter.Team(db, teamId, actor.Value, "operations.team.active.changed",
                new { team.IsActive }, new { input.IsActive });
            team.IsActive = input.IsActive;
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { team.Id, team.IsActive });
        });

        api.MapDelete("/teams/{teamId:guid}/members/{userId:guid}", async (
            Guid teamId, Guid userId, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasTeamPermission(http.User, "operations.team.member.remove"))
                return Results.Forbid();
            var team = await db.Teams.SingleOrDefaultAsync(t => t.Id == teamId, ct);
            if (team is null) return Results.NotFound();
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) &&
                await access.ResolveCompanyIdAsync(http.User, ct) != team.CompanyId) return Results.Forbid();
            var member = await db.TeamMembers.SingleOrDefaultAsync(m =>
                m.TeamId == teamId && m.UserId == userId, ct);
            if (member is null) return Results.NoContent();
            if (Dhole.Operations.Domain.Services.OperationsTeamResponsibility.IsLeadership(member.RoleCode) &&
                !OperationsCaseAccess.IsSystemAdministrator(http.User)) return Results.Forbid();
            var pending = await db.ApertureValidations.AnyAsync(v =>
                v.TeamId == teamId && v.UserId == userId && v.Status == "PENDING", ct);
            if (pending) return Results.Conflict(new { code = "MEMBER_HAS_PENDING_VALIDATIONS" });
            OperationsAuditWriter.Team(db, teamId, actor.Value, "operations.team.member.removed",
                new { member.UserId, member.CapacityPoints, member.IsSupervisor, member.IsAvailable, member.RoleCode },
                null);
            db.TeamMembers.Remove(member);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        api.MapGet("/teams/{teamId:guid}/audit", async (
            Guid teamId, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.audit.read") ||
                !OperationsCaseAccess.HasTeamPermission(http.User, "operations.team.read"))
                return Results.Forbid();
            var team = await db.Teams.AsNoTracking().SingleOrDefaultAsync(t => t.Id == teamId, ct);
            if (team is null) return Results.NotFound();
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) &&
                await access.ResolveCompanyIdAsync(http.User, ct) != team.CompanyId) return Results.Forbid();
            return Results.Ok(await db.TeamAuditEntries.AsNoTracking()
                .Where(a => a.TeamId == teamId).OrderByDescending(a => a.OccurredAtUtc)
                .Take(100).Select(a => new { a.EventId, a.ActionCode, a.ActorUserId,
                    a.BeforeJson, a.AfterJson, a.OccurredAtUtc }).ToArrayAsync(ct));
        });

        api.MapGet("/cases/{caseId:guid}/audit", async (
            Guid caseId, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.audit.read") ||
                !await access.CanReadAsync(caseId, http.User, ct)) return Results.Forbid();
            return Results.Ok(await db.CaseAuditEntries.AsNoTracking()
                .Where(a => a.CaseId == caseId).OrderByDescending(a => a.OccurredAtUtc)
                .Take(100).Select(a => new { a.EventId, a.ActionCode, a.ActorUserId,
                    a.BeforeJson, a.AfterJson, a.OccurredAtUtc }).ToArrayAsync(ct));
        });

        return app;
    }
    public sealed record SetTeamActiveRequest(bool IsActive);
}
