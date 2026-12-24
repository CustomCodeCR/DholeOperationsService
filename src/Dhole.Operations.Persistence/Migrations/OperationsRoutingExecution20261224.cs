using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612249901_OperationsRoutingExecution")]
public sealed class OperationsRoutingExecution20261224 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE operations.operations_routing_executions (
            case_id uuid PRIMARY KEY REFERENCES operations.operations_cases(id) ON DELETE RESTRICT,
            snapshot_id uuid NOT NULL, fingerprint text NOT NULL, state text NOT NULL,
            plan_json jsonb NOT NULL, version bigint NOT NULL
        );
        CREATE TABLE operations.operations_routing_execution_stages (
            id uuid PRIMARY KEY, case_id uuid NOT NULL REFERENCES operations.operations_routing_executions(case_id) ON DELETE RESTRICT,
            plan_stage_id uuid NOT NULL, sequence integer NOT NULL,
            department text NOT NULL, kind text NOT NULL, team_id uuid NOT NULL REFERENCES operations.operations_teams(id) ON DELETE RESTRICT,
            assignee_id uuid NULL, transfer_request_id uuid NULL, state text NOT NULL, plan_json jsonb NOT NULL, checklist_json jsonb NOT NULL,
            started_at_utc timestamptz NULL, completed_at_utc timestamptz NULL, version bigint NOT NULL
        );
        CREATE UNIQUE INDEX ux_routing_stage_sequence_live ON operations.operations_routing_execution_stages(case_id,sequence) WHERE state <> 'SUPERSEDED';
        CREATE UNIQUE INDEX ux_routing_transfer_request ON operations.operations_routing_execution_stages(transfer_request_id) WHERE transfer_request_id IS NOT NULL;
        CREATE INDEX ix_routing_stage_owner ON operations.operations_routing_execution_stages(team_id,state);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Routing execution history must be retained.");
}
