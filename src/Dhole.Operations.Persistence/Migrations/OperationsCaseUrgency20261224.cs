using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612242300_OperationsCaseUrgency")]
public sealed class OperationsCaseUrgency20261224 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<bool>("is_urgent", "operations_cases", "boolean", schema: "operations", nullable: false, defaultValue: false);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Case urgency history must be retained.");
}
