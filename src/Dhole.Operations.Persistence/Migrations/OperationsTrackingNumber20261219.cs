using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612190001_OperationsTrackingNumber")]
public sealed class OperationsTrackingNumber20261219 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE operations.operations_cases ADD COLUMN tracking_number text NULL;
        ALTER TABLE operations.operations_cases ADD COLUMN tracking_number_version bigint NOT NULL DEFAULT 0;
        -- ALTER TABLE holds ACCESS EXCLUSIVE until the EF migration transaction commits.
        -- Temporarily suspend only the cancellation guard for the historical backfill;
        -- no concurrent case write can enter, and failure rolls back both DDL and guard.
        ALTER TABLE operations.operations_cases DISABLE TRIGGER guard_cancelled_case;
        UPDATE operations.operations_cases
        SET tracking_number = NULLIF(CASE WHEN jsonb_typeof(opening_data_json->'originDetails') = 'object'
            AND (opening_data_json->'originDetails') ? 'tracking'
            THEN opening_data_json #>> '{originDetails,tracking}'
            ELSE opening_data_json->>'tracking' END, '');
        ALTER TABLE operations.operations_cases ENABLE TRIGGER guard_cancelled_case;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Tracking history must be retained.");
}
