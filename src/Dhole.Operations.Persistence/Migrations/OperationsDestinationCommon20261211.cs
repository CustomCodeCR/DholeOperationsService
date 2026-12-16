using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612110100_OperationsDestinationCommon")]
public sealed class OperationsDestinationCommon20261211 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        "ALTER TABLE operations.operations_case_stages ADD COLUMN destination_common_json jsonb NULL;");
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Destination operational evidence must be retained.");
}
