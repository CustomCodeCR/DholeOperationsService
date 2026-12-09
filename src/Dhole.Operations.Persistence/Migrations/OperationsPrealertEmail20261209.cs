using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612090020_OperationsPrealertEmail")]
public sealed class OperationsPrealertEmail20261209 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- Repair only recent prealerts of live cases. Preserve the original System
        -- delivery and respect the notification service's 24-hour backlog policy.
        INSERT INTO operations.outbox_messages
            (id,event_id,event_name,event_type,source_service,payload_json,created_at,retry_count,status)
        SELECT gen_random_uuid(),gen_random_uuid(),o.event_name,o.event_type,o.source_service,
            jsonb_set(jsonb_set(o.payload_json,'{channel}','"Email"'::jsonb),
                '{idempotencyKey}',to_jsonb((o.payload_json->>'idempotencyKey') || ':email')),
            now(),0,'Pending'
        FROM (
            SELECT DISTINCT ON (payload_json->>'idempotencyKey') *
            FROM operations.outbox_messages
            WHERE event_name = 'notifications.notification.requested'
              AND payload_json->>'notificationType' = 'operations.origin.prealert'
              AND payload_json->>'channel' = 'System'
              AND payload_json->>'idempotencyKey' IS NOT NULL
              AND created_at >= now() - interval '24 hours'
            ORDER BY payload_json->>'idempotencyKey',created_at DESC,event_id
        ) o
        JOIN operations.operations_cases c ON c.id::text = o.payload_json->>'entityId'
        WHERE o.event_name = 'notifications.notification.requested'
          AND o.payload_json->>'notificationType' = 'operations.origin.prealert'
          AND o.payload_json->>'channel' = 'System'
          AND o.payload_json->>'idempotencyKey' IS NOT NULL
          AND o.created_at >= now() - interval '24 hours'
          AND to_jsonb(c)->>'status' NOT IN ('CANCELLED','COMPLETED')
          AND NOT EXISTS (SELECT 1 FROM operations.outbox_messages e
            WHERE e.event_name = o.event_name
              AND e.payload_json->>'idempotencyKey' = (o.payload_json->>'idempotencyKey') || ':email');
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Prealert delivery intents are retained for audit.");
}
