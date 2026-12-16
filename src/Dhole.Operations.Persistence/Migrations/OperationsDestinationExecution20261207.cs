using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612070002_OperationsDestinationExecution")]
public sealed class OperationsDestinationExecution20261207 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        "ALTER TABLE operations.operations_itinerary_legs ADD COLUMN destination_execution_json jsonb NULL;");
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Destination evidence must be retained.");
}
