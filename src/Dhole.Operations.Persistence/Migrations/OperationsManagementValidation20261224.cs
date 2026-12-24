using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612242320_OperationsManagementValidation")]
public sealed class OperationsManagementValidation20261224 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<bool>("management_validation_pending", "operations_case_stages", "boolean",
            schema: "operations", nullable: false, defaultValue: false);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Management validation history must be retained.");
}
