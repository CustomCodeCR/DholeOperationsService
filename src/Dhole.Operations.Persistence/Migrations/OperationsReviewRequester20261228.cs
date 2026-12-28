using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612282100_OperationsReviewRequester")]
public sealed class OperationsReviewRequester20261228 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE operations.operations_quote_discrepancy_reviews
            ADD COLUMN IF NOT EXISTS submitted_by uuid,
            ADD COLUMN IF NOT EXISTS submitted_by_name text,
            ADD COLUMN IF NOT EXISTS submitted_by_team text,
            ADD COLUMN IF NOT EXISTS submitted_at_utc timestamptz;

        DO $backfill$
        BEGIN
        IF NOT EXISTS (SELECT 1 FROM operations.operations_quote_discrepancy_reviews WHERE submitted_by IS NULL) THEN
            RETURN;
        END IF;

        WITH audited AS (
            SELECT r.id, a.actor_user_id AS actor, a.occurred_at_utc AS recorded_at,
                CASE WHEN a.after_json ? 'changes' AND r.requested_by = a.actor_user_id
                    THEN r.requested_at_utc ELSE a.occurred_at_utc END AS sent_at
            FROM operations.operations_quote_discrepancy_reviews r
            JOIN operations.operations_case_audit_entries a ON a.case_id = r.case_id
                AND a.after_json->>'reviewId' = r.id::text
            WHERE r.submitted_by IS NULL AND a.actor_user_id <> '00000000-0000-0000-0000-000000000000'
              AND ((a.action_code = 'operations.pricing-review.submitted'
                    AND a.after_json->>'requestedBy' = a.actor_user_id::text)
                OR (a.action_code = 'operations.pricing-review.requested' AND a.after_json ? 'changes'
                    AND r.requested_by = a.actor_user_id))
        ), original_events AS (
            SELECT r.id, r.requested_by AS actor, o.created_at AS recorded_at, r.requested_at_utc AS sent_at
            FROM operations.outbox_messages o
            JOIN operations.operations_quote_discrepancy_reviews r ON r.id::text = o.correlation_id
                AND o.payload_json->>'reviewRequestId' = r.id::text
                AND o.payload_json->>'caseId' = r.case_id::text
                AND o.payload_json->>'requestedBy' = r.requested_by::text
            WHERE o.event_name = 'operations.pricing-review.requested.v1' AND r.submitted_by IS NULL
              AND o.payload_json->>'serviceCode' = 'QUOTE_DISCREPANCY'
              AND o.payload_json->>'manualSubmission' = 'true'
              AND coalesce(o.payload_json->>'respondsToCorrection', 'false') = 'false'
              AND r.requested_by <> '00000000-0000-0000-0000-000000000000'
              AND CASE WHEN (o.payload_json->>'evidenceJson') IS JSON OBJECT
                  THEN coalesce((o.payload_json->>'evidenceJson')::jsonb->>'amendmentVersion', '0') = '0'
                  ELSE false END
        ), submissions AS (
            SELECT DISTINCT ON (id) id, actor, recorded_at, sent_at
            FROM (SELECT * FROM audited UNION ALL SELECT * FROM original_events) sources
            ORDER BY id, sent_at, recorded_at, actor
        ), recovered AS (
            UPDATE operations.operations_quote_discrepancy_reviews r SET
                submitted_by = s.actor,
                submitted_at_utc = s.sent_at,
                submitted_by_name = identity.name,
                submitted_by_team = membership.names
            FROM submissions s
            JOIN operations.operations_quote_discrepancy_reviews recorded ON recorded.id = s.id
            JOIN operations.operations_cases c ON c.id = recorded.case_id
            LEFT JOIN LATERAL (
                SELECT nullif(btrim(a.after_json #>> '{Source,ActorName}'), '') AS name
                FROM operations.operations_case_audit_entries a
                WHERE a.case_id = recorded.case_id AND a.actor_user_id = s.actor
                  AND a.occurred_at_utc <= s.recorded_at
                  AND a.action_code = 'operations.commercial-field.changed'
                  AND a.after_json #>> '{Source,ActorId}' = s.actor::text
                  AND nullif(btrim(a.after_json #>> '{Source,ActorName}'), '') IS NOT NULL
                ORDER BY a.occurred_at_utc DESC, a.id DESC
                LIMIT 1
            ) identity ON true
            LEFT JOIN LATERAL (
                SELECT string_agg(DISTINCT created.after_json->>'Name', ' / ' ORDER BY created.after_json->>'Name') AS names
                FROM operations.operations_team_audit_entries created
                CROSS JOIN LATERAL (
                    SELECT m.action_code
                    FROM operations.operations_team_audit_entries m
                    WHERE m.team_id = created.team_id AND m.occurred_at_utc <= s.recorded_at
                      AND coalesce(m.after_json->>'UserId', m.before_json->>'UserId') = s.actor::text
                      AND m.action_code IN ('operations.team.member.added', 'operations.team.member.updated', 'operations.team.member.removed')
                    ORDER BY m.occurred_at_utc DESC, m.id DESC
                    LIMIT 1
                ) member
                WHERE created.action_code = 'operations.team.created' AND created.occurred_at_utc <= s.recorded_at
                  AND created.after_json->>'CompanyId' = c.company_id::text
                  AND member.action_code <> 'operations.team.member.removed'
                  AND coalesce((
                    SELECT active.after_json->>'IsActive'
                    FROM operations.operations_team_audit_entries active
                    WHERE active.team_id = created.team_id AND active.occurred_at_utc <= s.recorded_at
                      AND active.action_code = 'operations.team.active.changed'
                    ORDER BY active.occurred_at_utc DESC, active.id DESC
                    LIMIT 1
                  ), 'true') = 'true'
            ) membership ON true
            WHERE r.id = s.id AND r.submitted_by IS NULL
            RETURNING r.id, r.case_id, c.company_id, r.quote_id, r.accepted_option_id,
                r.submitted_by, r.submitted_by_name, r.submitted_by_team, r.submitted_at_utc
        )
        INSERT INTO operations.outbox_messages
            (id, event_id, event_name, event_type, source_service, correlation_id, payload_json, created_at, retry_count, status)
        SELECT gen_random_uuid(), gen_random_uuid(), 'operations.pricing-review.requester-backfilled.v1',
            'operations.pricing-review.requester-backfilled.v1', 'DholeOperationsService',
            'review-requester:' || r.id,
            jsonb_build_object('operationsRequestId', r.id, 'caseId', r.case_id, 'companyId', r.company_id,
                'quoteId', r.quote_id, 'acceptedOptionId', r.accepted_option_id,
                'submittedBy', r.submitted_by, 'submittedByName', r.submitted_by_name,
                'submittedByTeam', r.submitted_by_team, 'submittedAtUtc', r.submitted_at_utc),
            now(), 0, 'Pending'
        FROM recovered r;
        END
        $backfill$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Requester snapshots and their delivery history are retained across rollbacks.
    }
}
