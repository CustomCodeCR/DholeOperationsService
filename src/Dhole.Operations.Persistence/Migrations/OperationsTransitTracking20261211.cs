using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612110001_OperationsTransitTracking")]
public sealed class OperationsTransitTracking20261211 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        "ALTER TABLE operations.operations_case_stages ADD COLUMN transit_tracking_json jsonb NULL;");
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Transit evidence must be retained.");
}
