using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612170001_OperationsCustomerStatusManualTasks")]
public sealed class OperationsCustomerStatusManualTasks20261217 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE operations.operations_cases ADD COLUMN customer_status_notes text NOT NULL DEFAULT '';
        ALTER TABLE operations.operations_cases ADD COLUMN customer_status_version bigint NOT NULL DEFAULT 0;
        ALTER TABLE operations.operations_case_tasks ADD COLUMN is_blocking boolean NOT NULL DEFAULT true;
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Customer status and checklist history must be retained.");
}
