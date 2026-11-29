using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202611290001_OperationsChecklistTeamOwner")]
public sealed class OperationsChecklistTeamOwner20261129 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE operations.operations_case_tasks ADD COLUMN owner_team_id uuid NULL
            REFERENCES operations.operations_teams(id) ON DELETE RESTRICT;
        CREATE INDEX ix_operations_case_tasks_case_owner_team ON operations.operations_case_tasks(case_id,owner_team_id);
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Checklist ownership history must be retained.");
}
