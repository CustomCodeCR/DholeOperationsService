using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612242310_OperationsFinancialStatus")]
public sealed class OperationsFinancialStatus20261224 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>("financial_status_code", "operations_cases", "character varying(50)",
            schema: "operations", maxLength: 50, nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Financial status history must be retained.");
}
