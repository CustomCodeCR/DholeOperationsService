using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202611280009_OperationsChecklistRules")]
public sealed class OperationsChecklistRules20261128 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE operations.operations_case_tasks ADD COLUMN rule_code text NULL,
            ADD COLUMN automatic_trigger text NULL, ADD COLUMN last_automatic_event_id uuid NULL;
        CREATE UNIQUE INDEX ix_operations_case_tasks_stage_rule ON operations.operations_case_tasks(case_stage_id,rule_code);
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Checklist rule and completion history must be retained.");
}
