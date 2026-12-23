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
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Preserve consolidation transport history; a reviewed rollback is required.");
}
