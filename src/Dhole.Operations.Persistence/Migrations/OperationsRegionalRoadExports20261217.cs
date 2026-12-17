using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612170004_OperationsRegionalRoadExports")]
public sealed class OperationsRegionalRoadExports20261217 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Resolve the standard catalog team once, then persist the real TeamId.
        // Do not create duplicate route rules or modify manually configured rules.
        migrationBuilder.Sql("""
            INSERT INTO operations.operations_assignment_rules
              (id, team_id, department_code, modality_code, origin_country_code, destination_country_code, priority, is_active)
            SELECT gen_random_uuid(), t.id, t.department_code, modes.mode, 'CR', countries.country, 200, true
            FROM operations.operations_teams t
            CROSS JOIN (VALUES ('FTL'), ('LTL')) modes(mode)
            CROSS JOIN (VALUES ('BZ'), ('GT'), ('SV'), ('HN'), ('NI'), ('PA')) countries(country)
            WHERE t.department_code = 'COORDINACION_ORIGEN' AND t.name = 'Origen · Centroamérica' AND t.is_active
              AND NOT EXISTS (SELECT 1 FROM operations.operations_assignment_rules r
                WHERE r.team_id = t.id AND r.department_code = t.department_code AND r.modality_code = modes.mode
                  AND r.origin_country_code = 'CR' AND r.destination_country_code = countries.country);
            """);
    }
    protected override void Down(MigrationBuilder migrationBuilder) { /* Retain configurable coverage. */ }
}
