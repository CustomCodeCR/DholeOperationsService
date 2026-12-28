using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612271900_OperationsRecoverAutomaticCommercialRequests")]
public sealed class RecoverAutomaticCommercialRequests20261227 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $recovery$
        BEGIN
        IF NOT EXISTS (SELECT 1 FROM operations.outbox_messages WHERE event_name = 'operations.pricing-review.requested.v1') THEN
            RETURN;
        END IF;
        WITH automatic AS (
            SELECT r.id, r.case_id, r.quote_id, r.accepted_option_id, r.requested_by, r.id AS service_id
            FROM operations.operations_quote_discrepancy_reviews r
            WHERE r.status = 'PENDING_PRICING' AND r.amendment_version = 0 AND r.latest_pricing_version = 0
              AND (
                  r.reason IN ('Cambios operativos verificados en el expediente.',
                    'Recotización integral requerida: Cambios operativos verificados en el expediente.')
                  OR r.reason LIKE 'Cambio de cliente/división: %'
                  OR EXISTS (
                      SELECT 1 FROM operations.operations_case_audit_entries a
                      WHERE a.case_id = r.case_id AND a.after_json->>'reviewId' = r.id::text
                        AND a.action_code IN ('operations.pricing-review.route-edit-requested', 'operations.pricing-review.exw-routed')))
              AND NOT EXISTS (
                  SELECT 1 FROM operations.operations_case_audit_entries a
                  WHERE a.case_id = r.case_id AND a.after_json->>'reviewId' = r.id::text
                    AND (a.action_code = 'operations.pricing-review.submitted'
                      OR (a.action_code = 'operations.pricing-review.requested' AND a.after_json ? 'changes')))
            UNION ALL
            SELECT r.id, r.case_id, r.quote_id, r.accepted_option_id, r.requested_by, r.service_line_id
            FROM operations.operations_pricing_review_requests r
            JOIN operations.operations_case_service_lines s ON s.id = r.service_line_id AND s.case_id = r.case_id
            WHERE r.status = 'PENDING_PRICING' AND r.latest_pricing_version = 0
              AND r.reason = 'Servicio de recolección requerido por cambio operativo a EXW.'
              AND s.source = 'OPERATIONS_ADDED' AND s.pricing_service_id IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM operations.operations_quote_discrepancy_reviews q WHERE q.id = r.id)
        )
        INSERT INTO operations.outbox_messages
            (id, event_id, event_name, event_type, source_service, correlation_id, payload_json, created_at, retry_count, status)
        SELECT gen_random_uuid(), gen_random_uuid(), 'operations.pricing-review.recovery-candidate.v1',
            'operations.pricing-review.recovery-candidate.v1', 'DholeOperationsService',
            'automatic-review:' || r.id,
            jsonb_build_object('operationsRequestId', r.id, 'caseId', r.case_id, 'quoteId', r.quote_id,
                'acceptedOptionId', r.accepted_option_id, 'requestedBy', r.requested_by, 'serviceId', r.service_id,
                'companyId', c.company_id, 'idtra', c.idtra),
            now(), 0, 'Pending'
        FROM automatic r
        JOIN operations.operations_cases c ON c.id = r.case_id
            AND c.source_quote_id = r.quote_id AND c.source_quote_option_id = r.accepted_option_id
        WHERE EXISTS (
            SELECT 1 FROM operations.outbox_messages o
            WHERE o.event_name = 'operations.pricing-review.requested.v1'
              AND o.payload_json->>'reviewRequestId' = r.id::text)
          AND NOT EXISTS (
            SELECT 1 FROM operations.outbox_messages o
            WHERE o.correlation_id = 'automatic-review:' || r.id);
        END
        $recovery$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Recovery receipts and superseded requests are commercial history.
    }
}
