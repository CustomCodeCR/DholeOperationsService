using System.ComponentModel.DataAnnotations.Schema;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence;

/// <summary>Relational counterpart of the canonical responsibility policy for list filters.
/// The caller must supply its already authorized case query.</summary>
public static class OperationsCaseListFilters
{
    private static readonly string[] Destinations = (from a in Enumerable.Range('A', 26)
        from b in Enumerable.Range('A', 26)
        let department = "DESTINO_" + (char)a + (char)b
        where OperationsItineraryPolicy.DestinationCountry(department) != null
        select department).Concat(new[] { "PANAMA", "COSTA_RICA" }).ToArray();

    public sealed class Facet
    {
        [Column("case_id")]
        public Guid CaseId { get; init; }
        [Column("stage_id")]
        public Guid? StageId { get; init; }
        [Column("status_code")]
        public string StatusCode { get; init; } = "";
        [Column("financial_status_code")]
        public string? FinancialStatusCode { get; init; }
        [Column("operator_id")]
        public Guid? OperatorId { get; init; }
        [Column("operational_block")]
        public int OperationalBlock { get; init; }
        [Column("actual_departure")]
        public DateTimeOffset? ActualDeparture { get; init; }
    }

    public static IQueryable<Facet> Project(IQueryable<OperationsCase> authorized, OperationsDbContext db, Guid? responsibilityTeamId = null)
    {
        // Lateral terms keep the responsibility and status expressions from being expanded at each sort key.
        var facets = db.Database.SqlQueryRaw<Facet>("""
            SELECT c.id AS case_id, stage.id AS stage_id, effective.code AS status_code,
                c.financial_status_code AS financial_status_code,
                CASE WHEN stage.is_routing_stage THEN stage.assignee_id
                    WHEN c.aperture_type = 'AUTOMATIC' AND stage.department_code = 'APERTURAS' THEN validator.user_id
                    ELSE assignment.user_id END AS operator_id,
                origin.actual_departure_at_utc AS actual_departure,
                CASE
                    WHEN effective.code = 'CANCELLED' THEN 90
                    WHEN effective.code = 'PENDING_VALIDATION' THEN 10
                    WHEN stage.department_code = 'COORDINACION_ORIGEN' THEN CASE effective.code
                        WHEN 'ORIGIN_COORDINATION' THEN 20
                        WHEN 'CARGO_PICKUP' THEN 25
                        WHEN 'ORIGIN_WAREHOUSE' THEN 30
                        WHEN 'BOOKING_READY' THEN 40
                        WHEN 'PORT_OF_LOADING' THEN 45
                        WHEN 'DEPARTURE_AIRPORT' THEN 45
                        WHEN 'PREPARING_DISPATCH' THEN 45
                        WHEN 'ORIGIN_TRANSFER_PENDING' THEN 50
                        ELSE 80 END
                    WHEN stage.department_code = 'TRANSITO' AND effective.code = 'IN_TRANSIT' THEN 70
                    WHEN stage.department_code = 'TRANSITO' AND effective.code = 'READY'
                        AND route.origin_closed
                        AND EXISTS (
                            SELECT 1 FROM operations.operations_itinerary_legs l
                            WHERE l.case_id = c.id AND l.transit_stage_id = stage.id
                                AND l.status = 'DRAFT' AND l.actual_departure_at_utc IS NULL
                                AND (l.sequence = 1 OR (
                                    SELECT previous.actual_arrival_at_utc IS NOT NULL
                                        AND (previous.destination_kind = 'NONE' OR previous.destination_execution_json IS NOT NULL)
                                    FROM operations.operations_itinerary_legs previous
                                    WHERE previous.case_id = c.id AND previous.sequence < l.sequence
                                        AND previous.status <> 'CANCELLED'
                                    ORDER BY previous.sequence DESC, previous.id LIMIT 1
                                ))) THEN 60
                    ELSE 80
                END AS operational_block
            FROM operations.operations_cases c
            LEFT JOIN operations.operations_routing_executions execution ON execution.case_id = c.id
            CROSS JOIN LATERAL (
                SELECT COALESCE(bool_or(s.department_code = 'COORDINACION_ORIGEN' AND s.status = 'COMPLETED'), false) AS origin_closed,
                    COALESCE(bool_or(s.department_code = 'TRANSITO' AND s.status = 'COMPLETED'), false) AS transit_completed,
                    COALESCE(bool_or(s.department_code = 'TRANSITO' AND s.status NOT IN ('COMPLETED', 'SKIPPED', 'CANCELLED', 'SUPERSEDED')), false) AS transit_open,
                    COALESCE(bool_or(s.department_code = 'APERTURAS' AND s.status NOT IN ('COMPLETED', 'SKIPPED')), false) AS opening_open,
                    COALESCE(bool_or(s.department_code = ANY ({0}) AND s.status = 'COMPLETED'), false) AS destination_completed
                FROM operations.operations_case_stages s WHERE s.case_id = c.id
                    AND (s.is_routing_stage OR execution.state IS NULL OR execution.state = 'PREPARED'
                        OR s.department_code IN ('APERTURAS', 'DOCUMENTACION', 'FINANZAS'))
            ) route
            LEFT JOIN LATERAL (
                SELECT s.id, s.department_code, s.status, s.destination_common_json, s.assignee_id, s.is_routing_stage
                FROM operations.operations_case_stages s
                CROSS JOIN LATERAL (
                    SELECT s.department_code = ANY ({0}) AS destination,
                        s.department_code = ANY ({0}) OR s.department_code IN ('TRANSITO', 'COORDINACION_ORIGEN') AS cargo,
                        s.status IN ('READY', 'IN_PROGRESS', 'PENDING_VALIDATION', 'CHANGES_REQUIRED') AS active,
                        s.status IN ('COMPLETED', 'SKIPPED') AS closed
                ) flags
                CROSS JOIN LATERAL (
                    SELECT CASE
                        WHEN s.is_routing_stage AND s.kind = 'TRANSVERSAL' THEN 6
                        WHEN s.is_routing_stage AND execution.state = 'ACTIVE' AND s.status IN ('READY', 'IN_PROGRESS') THEN -1
                        WHEN s.is_routing_stage AND execution.state = 'COMPLETED' AND s.status = 'COMPLETED' THEN 5
                        WHEN s.is_routing_stage OR s.status IN ('SKIPPED', 'CANCELLED') THEN 6
                        WHEN flags.cargo AND execution.state IN ('ACTIVE', 'COMPLETED') THEN 6
                        WHEN flags.cargo AND flags.active THEN 0
                        WHEN s.status = 'PENDING' AND (
                            (s.department_code = 'COORDINACION_ORIGEN' AND NOT route.opening_open)
                            OR (s.department_code = 'TRANSITO' AND route.origin_closed)
                            OR (flags.destination AND (route.transit_completed
                                OR (route.origin_closed AND NOT route.transit_open) OR route.destination_completed))) THEN 1
                        WHEN s.department_code = 'APERTURAS' AND NOT flags.closed AND s.status <> 'WAITING_ARRIVAL' THEN 2
                        WHEN NOT flags.cargo AND s.department_code NOT IN ('APERTURAS', 'DOCUMENTACION') AND flags.active THEN 3
                        WHEN NOT flags.cargo AND s.department_code <> 'DOCUMENTACION' AND s.status = 'PENDING' THEN 4
                        WHEN flags.cargo AND s.status = 'COMPLETED' THEN 5
                        ELSE 6 END AS rank
                ) responsibility
                WHERE s.case_id = c.id AND responsibility.rank < 6 AND ({1} = '00000000-0000-0000-0000-000000000000'::uuid OR s.team_id = {1})
                ORDER BY responsibility.rank,
                    CASE WHEN s.is_routing_stage THEN s.sequence END DESC NULLS LAST,
                    CASE WHEN flags.destination THEN 3 WHEN s.department_code = 'TRANSITO' THEN 2
                        WHEN s.department_code = 'COORDINACION_ORIGEN' THEN 1 ELSE 0 END DESC,
                    (s.status = 'IN_PROGRESS') DESC, s.started_at_utc DESC NULLS LAST, s.department_code COLLATE "C", s.id
                LIMIT 1
            ) stage ON true
            LEFT JOIN operations.operations_origin_progress origin ON origin.case_stage_id = stage.id AND stage.department_code = 'COORDINACION_ORIGEN'
            LEFT JOIN LATERAL (
                SELECT l.id, l.destination_kind, l.destination_execution_json, l.actual_arrival_at_utc
                FROM operations.operations_itinerary_legs l
                WHERE l.case_id = c.id AND l.destination_stage_id = stage.id AND l.status <> 'CANCELLED'
                  AND l.destination_kind IN ('FINAL','ENTRY_TRANSFER')
                ORDER BY (l.destination_execution_json IS NULL) DESC,
                    (l.actual_arrival_at_utc IS NOT NULL) DESC, l.sequence DESC, l.id LIMIT 1
            ) incoming ON true
            CROSS JOIN LATERAL (
                SELECT CASE
                    WHEN c.status = 'CANCELLED' THEN 'CANCELLED'
                    WHEN origin.status_code = 'IN_TRANSIT' AND stage.status NOT IN ('COMPLETED', 'SKIPPED') THEN 'ORIGIN_TRANSFER_PENDING'
                    WHEN NULLIF(origin.status_code, '') IS NOT NULL THEN origin.status_code
                    WHEN stage.department_code = 'COORDINACION_ORIGEN' AND stage.status IN ('READY','IN_PROGRESS') THEN 'ORIGIN_COORDINATION'
                    WHEN stage.department_code = 'TRANSITO' AND stage.status = 'IN_PROGRESS' THEN 'IN_TRANSIT'
                    WHEN stage.department_code = 'FINANZAS' AND EXISTS (
                        SELECT 1 FROM operations.operations_case_stages d
                        WHERE d.case_id=c.id AND d.status='COMPLETED'
                        AND d.department_code=ANY ({0}) AND (d.department_code='DESTINO_'||c.destination_country_code
                            OR (d.department_code='COSTA_RICA' AND c.destination_country_code='CR')
                            OR (d.department_code='PANAMA' AND c.destination_country_code='PA'))) THEN 'DEST_OPERATION_COMPLETED'
                    WHEN stage.department_code = ANY ({0}) AND incoming.destination_execution_json IS NOT NULL
                        AND incoming.destination_kind='FINAL' THEN 'DEST_OPERATION_COMPLETED'
                    WHEN stage.department_code = ANY ({0}) AND incoming.actual_arrival_at_utc IS NOT NULL THEN
                        COALESCE(stage.destination_common_json -> incoming.id::text ->> 'operationalStatusCode', 'DEST_CARGO_ARRIVED')
                    WHEN stage.department_code = ANY ({0}) AND stage.status IN ('READY','IN_PROGRESS') AND incoming.id IS NULL
                        AND stage.destination_common_json -> 'legacy' ->> 'operationalStatusCode' IS NOT NULL
                        THEN stage.destination_common_json -> 'legacy' ->> 'operationalStatusCode'
                    WHEN stage.department_code = ANY ({0}) AND stage.status IN ('READY','IN_PROGRESS') AND incoming.id IS NOT NULL
                        THEN 'DEST_ARRIVAL_COORDINATION'
                    WHEN stage.department_code = ANY ({0}) AND stage.status='COMPLETED' AND incoming.id IS NULL
                        AND (stage.department_code='DESTINO_'||c.destination_country_code
                            OR (stage.department_code='COSTA_RICA' AND c.destination_country_code='CR')
                            OR (stage.department_code='PANAMA' AND c.destination_country_code='PA')) THEN 'DEST_OPERATION_COMPLETED'
                    WHEN stage.department_code = 'APERTURAS' AND c.status IN ('DRAFT', 'PENDING_VALIDATION', 'APERTURA_REQUIERE_CAMBIOS', 'APERTURA_VALIDADA') THEN c.status
                    ELSE COALESCE(stage.status, c.status)
                END AS code OFFSET 0
            ) raw
            CROSS JOIN LATERAL (
                SELECT CASE WHEN raw.code IN ('ACTIVE', 'OPEN', '') THEN 'PENDING'
                    WHEN raw.code = 'HOLD' THEN 'ON_HOLD' ELSE raw.code END AS code OFFSET 0
            ) effective
            LEFT JOIN LATERAL (
                SELECT a.user_id FROM operations.operations_stage_assignments a
                WHERE a.case_stage_id = stage.id AND a.released_at_utc IS NULL
                ORDER BY a.id LIMIT 1
            ) assignment ON true
            LEFT JOIN LATERAL (
                SELECT v.user_id FROM operations.operations_aperture_validations v
                JOIN operations.operations_case_stages a ON a.id = v.case_stage_id
                WHERE a.case_id = c.id AND a.status = 'PENDING_VALIDATION' AND v.status = 'PENDING'
                    AND c.status = 'PENDING_VALIDATION' AND stage.department_code = 'APERTURAS'
                ORDER BY v.slot, v.id LIMIT 1
            ) validator ON true
            """, (object)Destinations, responsibilityTeamId ?? Guid.Empty);

        return from c in authorized
               join f in facets on c.Id equals f.CaseId
               select f;
    }

    public static IQueryable<OperationsCaseStage> UnassignedStages(OperationsDbContext db) =>
        db.StageInstances.Where(s =>
            (s.Case.Status == "ACTIVE" || s.Case.Status == "OPEN" || s.Case.Status == "APERTURA_VALIDADA") &&
            s.DepartmentCode != "APERTURAS" && s.DepartmentCode != "DOCUMENTACION" &&
            (s is OperationsRoutingExecutionStage
                ? (s.Status == "READY" || s.Status == "IN_PROGRESS") && ((OperationsRoutingExecutionStage)s).AssigneeId == null
                : (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS") &&
                  (s.DepartmentCode == "FINANZAS" ||
                   !db.RoutingExecutions.Any(r => r.CaseId == s.CaseId && r.State != "PREPARED")) &&
                  !db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.ReleasedAtUtc == null)));

    // Caller supplies the ACL-filtered stage instances. A management review is
    // independent of the logistical or financial progression and never rewrites it.
    public static IQueryable<OperationsCaseStage> PendingManagementValidations(
        IQueryable<OperationsCaseStage> readable, Guid? teamId = null) =>
        readable.Where(s => s.ManagementValidationPending && s.Case.Status != "CANCELLED" &&
            s.Status != "SKIPPED" && (!teamId.HasValue || s.TeamId == teamId));

    // ACCEPTED is the persisted confirmed binding for automatic and manual openings.
    // LINKED is retained for compatible confirmed associations. Pending and historical
    // links must never be interpreted as current commercial associations.
    public static IQueryable<OperationsCaseQuoteLink> CurrentQuoteLinks(OperationsDbContext db) =>
        db.CaseQuoteLinks.AsNoTracking().Where(l => l.Status == "ACCEPTED" || l.Status == "LINKED");

    public static IQueryable<OperationsCase> FilterQuote(IQueryable<OperationsCase> cases, OperationsDbContext db, string? quotePresence) =>
        quotePresence == "with" ? cases.Where(c => CurrentQuoteLinks(db).Any(l => l.CaseId == c.Id)) :
        quotePresence == "without" ? cases.Where(c => !CurrentQuoteLinks(db).Any(l => l.CaseId == c.Id)) : cases;
}
