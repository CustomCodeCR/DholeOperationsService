using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202611280007_OperationsCaseCollaboration")]
public sealed class OperationsCaseCollaboration20261128 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE operations.operations_internal_notes ADD COLUMN owner_team_id uuid NULL REFERENCES operations.operations_teams(id) ON DELETE RESTRICT;
        ALTER TABLE operations.operations_case_tasks ADD COLUMN completed_by uuid NULL, ADD COLUMN completion_source text NULL;
        CREATE TABLE operations.operations_special_instructions (
            id uuid PRIMARY KEY, group_id uuid NOT NULL,
            case_id uuid NOT NULL REFERENCES operations.operations_cases(id) ON DELETE CASCADE,
            team_id uuid NOT NULL REFERENCES operations.operations_teams(id) ON DELETE RESTRICT,
            body text NOT NULL, status text NOT NULL CHECK (status IN ('PENDING','IN_PROGRESS','COMPLETED')),
            created_by uuid NOT NULL, created_at_utc timestamptz NOT NULL, version bigint NOT NULL,
            UNIQUE(group_id, team_id));
        CREATE INDEX ix_operations_special_instructions_case_team ON operations.operations_special_instructions(case_id,team_id);
        CREATE TABLE operations.operations_instruction_followups (
            id uuid PRIMARY KEY, instruction_id uuid NOT NULL REFERENCES operations.operations_special_instructions(id) ON DELETE CASCADE,
            body text NOT NULL, status text NOT NULL, created_by uuid NOT NULL, created_at_utc timestamptz NOT NULL);
        CREATE INDEX ix_operations_instruction_followups_instruction_created ON operations.operations_instruction_followups(instruction_id,created_at_utc);
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Operational history requires a reviewed rollback.");
}
