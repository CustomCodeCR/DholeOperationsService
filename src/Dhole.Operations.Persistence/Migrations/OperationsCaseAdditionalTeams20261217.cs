using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612170006_OperationsCaseAdditionalTeams")]
public sealed class OperationsCaseAdditionalTeams20261217 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS operations.operations_case_team_associations (
                id uuid PRIMARY KEY,
                case_id uuid NOT NULL REFERENCES operations.operations_cases(id) ON DELETE RESTRICT,
                team_id uuid NOT NULL REFERENCES operations.operations_teams(id) ON DELETE RESTRICT,
                user_id uuid NOT NULL, assigned_by uuid NOT NULL, assigned_at_utc timestamptz NOT NULL,
                released_by uuid NULL, released_at_utc timestamptz NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ux_operations_case_team_active
                ON operations.operations_case_team_associations(case_id, team_id) WHERE released_at_utc IS NULL;
            CREATE INDEX IF NOT EXISTS ix_operations_case_team_visibility
                ON operations.operations_case_team_associations(team_id, user_id, released_at_utc);
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE IF EXISTS operations.operations_case_team_associations;");
}
