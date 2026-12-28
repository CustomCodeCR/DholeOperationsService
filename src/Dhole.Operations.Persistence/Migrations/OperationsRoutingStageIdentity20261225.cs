using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612250100_OperationsRoutingStageIdentity")]
public sealed class OperationsRoutingStageIdentity20261225 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        LOCK TABLE operations.operations_routing_execution_stages IN SHARE ROW EXCLUSIVE MODE;

        ALTER TABLE operations.operations_case_stages
            ADD COLUMN is_routing_stage boolean NOT NULL DEFAULT false,
            ADD COLUMN plan_stage_id uuid,
            ADD COLUMN sequence integer,
            ADD COLUMN kind text,
            ADD COLUMN assignee_id uuid,
            ADD COLUMN transfer_request_id uuid,
            ADD COLUMN plan_json jsonb,
            ADD COLUMN checklist_json jsonb,
            DROP CONSTRAINT IF EXISTS operations_case_stages_case_id_department_code_key;

        DROP INDEX IF EXISTS operations.ix_operations_case_stages_case_id_department_code;

        CREATE UNIQUE INDEX ix_operations_case_stages_case_id_department_code
            ON operations.operations_case_stages(case_id, department_code) WHERE NOT is_routing_stage;

        INSERT INTO operations.operations_case_stages
            (id, case_id, is_routing_stage, plan_stage_id, sequence, department_code, kind, team_id,
             assignee_id, transfer_request_id, status, plan_json, checklist_json, started_at_utc, completed_at_utc, version)
        SELECT id, case_id, true, plan_stage_id, sequence, department, kind, team_id,
               assignee_id, transfer_request_id, state, plan_json, checklist_json, started_at_utc, completed_at_utc, version
        FROM operations.operations_routing_execution_stages;

        DO $copy_check$
        BEGIN
            IF EXISTS (
                SELECT id, case_id, plan_stage_id, sequence, department, kind, team_id,
                       assignee_id, transfer_request_id, state, plan_json, checklist_json, started_at_utc, completed_at_utc, version
                FROM operations.operations_routing_execution_stages
                EXCEPT
                SELECT id, case_id, plan_stage_id, sequence, department_code, kind, team_id,
                       assignee_id, transfer_request_id, status, plan_json, checklist_json, started_at_utc, completed_at_utc, version
                FROM operations.operations_case_stages WHERE is_routing_stage
            ) THEN
                RAISE EXCEPTION 'Routing stage copy did not preserve every legacy stage';
            END IF;
        END
        $copy_check$;

        -- Retain the legacy table and its indexes for the production transition.
        ALTER INDEX operations.ux_routing_stage_sequence_live RENAME TO ux_legacy_routing_stage_sequence_live;
        ALTER INDEX operations.ux_routing_transfer_request RENAME TO ux_legacy_routing_transfer_request;
        ALTER INDEX operations.ix_routing_stage_owner RENAME TO ix_legacy_routing_stage_owner;

        CREATE UNIQUE INDEX ux_routing_stage_sequence_live
            ON operations.operations_case_stages(case_id, sequence) WHERE is_routing_stage AND status <> 'SUPERSEDED';
        CREATE UNIQUE INDEX ux_routing_transfer_request
            ON operations.operations_case_stages(transfer_request_id) WHERE transfer_request_id IS NOT NULL;
        CREATE INDEX ix_routing_stage_owner
            ON operations.operations_case_stages(team_id, status) WHERE is_routing_stage;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Routing workspaces may already reference dynamic stage instances.");
}
