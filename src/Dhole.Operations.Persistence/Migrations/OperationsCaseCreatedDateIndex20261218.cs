using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612180005_OperationsCaseCreatedDateIndex")]
public sealed class OperationsCaseCreatedDateIndex20261218 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS ix_operations_cases_created_at_utc_id ON operations.operations_cases (created_at_utc, id);");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP INDEX IF EXISTS operations.ix_operations_cases_created_at_utc_id;");
}
