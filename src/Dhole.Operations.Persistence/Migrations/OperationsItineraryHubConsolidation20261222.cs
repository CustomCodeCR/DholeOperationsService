using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612220020_OperationsItineraryHubConsolidation")]
public sealed class OperationsItineraryHubConsolidation20261222 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE operations.operations_itinerary_legs
            ADD COLUMN consolidation_schedule_id uuid NULL,
            ADD COLUMN consolidation_reference_snapshot varchar(200) NULL,
            ADD CONSTRAINT fk_operations_itinerary_leg_consolidation
                FOREIGN KEY (consolidation_schedule_id) REFERENCES operations.operations_consolidation_schedules(id) ON DELETE RESTRICT,
            ADD CONSTRAINT ck_operations_itinerary_leg_consolidation_reference
                CHECK ((consolidation_schedule_id IS NULL) = (consolidation_reference_snapshot IS NULL));
        CREATE INDEX ix_operations_itinerary_leg_consolidation ON operations.operations_itinerary_legs(consolidation_schedule_id);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Preserve linked consolidation history; a reviewed rollback is required.");
}
