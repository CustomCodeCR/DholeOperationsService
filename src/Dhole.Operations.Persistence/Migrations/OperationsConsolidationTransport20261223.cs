using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612230100_OperationsConsolidationTransport")]
public sealed class OperationsConsolidationTransport20261223 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE operations.operations_consolidation_transport (
            schedule_id uuid PRIMARY KEY REFERENCES operations.operations_consolidation_schedules(id) ON DELETE RESTRICT,
            version bigint NOT NULL CHECK (version > 0),
            updated_by uuid NOT NULL,
            updated_at_utc timestamptz NOT NULL,
            eta date NULL,
            vessel varchar(250) NULL,
            voyage varchar(250) NULL,
            booking varchar(250) NULL
        );
        CREATE TABLE operations.operations_consolidation_equipment (
            schedule_id uuid NOT NULL REFERENCES operations.operations_consolidation_transport(schedule_id) ON DELETE RESTRICT,
            id uuid NOT NULL,
            number varchar(250) NOT NULL CHECK (length(btrim(number)) > 0),
            seal varchar(250) NULL,
            active boolean NOT NULL,
            PRIMARY KEY (schedule_id, id)
        );
        CREATE UNIQUE INDEX ux_operations_consolidation_equipment_active_number
            ON operations.operations_consolidation_equipment(schedule_id, lower(btrim(number))) WHERE active;
        ALTER TABLE operations.operations_itinerary_legs
            ADD COLUMN consolidation_transport_snapshot_json jsonb NULL,
            ADD CONSTRAINT uq_operations_itinerary_leg_id_case UNIQUE(id, case_id);
        CREATE TABLE operations.operations_consolidation_equipment_assignments (
            id uuid PRIMARY KEY,
            schedule_id uuid NOT NULL,
            equipment_id uuid NOT NULL,
            case_id uuid NOT NULL REFERENCES operations.operations_cases(id) ON DELETE RESTRICT,
            leg_id uuid NULL,
            retired_at_utc timestamptz NULL,
            FOREIGN KEY(schedule_id, equipment_id)
                REFERENCES operations.operations_consolidation_equipment(schedule_id, id) ON DELETE RESTRICT,
            FOREIGN KEY(leg_id, case_id)
                REFERENCES operations.operations_itinerary_legs(id, case_id) ON DELETE RESTRICT
        );
        CREATE UNIQUE INDEX ux_operations_consolidation_equipment_assignment_origin
            ON operations.operations_consolidation_equipment_assignments(schedule_id, equipment_id, case_id)
            WHERE leg_id IS NULL AND retired_at_utc IS NULL;
        CREATE UNIQUE INDEX ux_operations_consolidation_equipment_assignment_leg
            ON operations.operations_consolidation_equipment_assignments(schedule_id, equipment_id, case_id, leg_id)
            WHERE leg_id IS NOT NULL AND retired_at_utc IS NULL;
        CREATE INDEX ix_operations_consolidation_equipment_assignment_case
            ON operations.operations_consolidation_equipment_assignments(case_id, leg_id);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Preserve consolidation transport history; a reviewed rollback is required.");
}
