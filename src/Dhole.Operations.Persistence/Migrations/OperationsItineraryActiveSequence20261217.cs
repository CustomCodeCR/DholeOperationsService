using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612170007_OperationsItineraryActiveSequence")]
public sealed class OperationsItineraryActiveSequence20261217 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE operations.operations_itinerary_legs
                DROP CONSTRAINT IF EXISTS operations_itinerary_legs_case_id_sequence_key;
            CREATE UNIQUE INDEX IF NOT EXISTS ux_operations_active_itinerary_sequence
                ON operations.operations_itinerary_legs(case_id, sequence) WHERE status <> 'CANCELLED';
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Cancelled itinerary history must be retained; use a reviewed rollback.");
}
