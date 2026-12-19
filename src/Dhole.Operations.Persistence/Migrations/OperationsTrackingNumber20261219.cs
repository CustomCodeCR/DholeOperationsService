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
        UPDATE operations.operations_cases
        SET tracking_number = NULLIF(CASE WHEN jsonb_typeof(opening_data_json->'originDetails') = 'object'
            AND (opening_data_json->'originDetails') ? 'tracking'
            THEN opening_data_json #>> '{originDetails,tracking}'
            ELSE opening_data_json->>'tracking' END, '');
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Tracking history must be retained.");
}
