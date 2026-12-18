using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612180001_OperationsTransitCoverage")]
public sealed class OperationsTransitCoverage20261218 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Preserve legacy IDs and membership history. Only the canonical Transit pool
        // receives the operational memberships; existing roles are never overwritten.
        migrationBuilder.Sql("""
            INSERT INTO operations.operations_teams (id, company_id, department_code, name, is_active)
            SELECT gen_random_uuid(), l.company_id, 'TRANSITO', 'Tránsito', true
            FROM (SELECT DISTINCT company_id FROM operations.operations_teams
                  WHERE department_code = 'COORDINACION_ORIGEN'
                    AND lower(name) IN ('origen · tránsito', 'tránsito · origen') AND is_active) l
            WHERE NOT EXISTS (SELECT 1 FROM operations.operations_teams t
                WHERE t.company_id = l.company_id AND t.department_code = 'TRANSITO' AND t.name = 'Tránsito')
            ON CONFLICT DO NOTHING;

            INSERT INTO operations.operations_team_members
                (id, team_id, user_id, is_supervisor, is_available, capacity_points, role_code)
            SELECT DISTINCT ON (t.id, m.user_id) gen_random_uuid(), t.id, m.user_id, m.is_supervisor,
                CASE WHEN m.role_code IN ('LOGISTICS_MANAGER','OPERATIONS_HEAD','ORIGIN_SUPERVISOR','FINANCE_HEAD') THEN false ELSE m.is_available END,
                m.capacity_points, m.role_code
            FROM operations.operations_team_members m
            JOIN operations.operations_teams l ON l.id = m.team_id
            JOIN operations.operations_teams t ON t.company_id = l.company_id AND t.department_code = 'TRANSITO' AND t.name = 'Tránsito' AND t.is_active
            WHERE l.department_code = 'COORDINACION_ORIGEN' AND l.is_active
                AND lower(l.name) IN ('origen · tránsito', 'tránsito · origen')
                AND (m.role_code IS NULL OR m.role_code IN ('OPERATOR','TEAM_SUPERVISOR','LOGISTICS_MANAGER','OPERATIONS_HEAD'))
                AND NOT EXISTS (SELECT 1 FROM operations.operations_team_members x
                    WHERE x.team_id = t.id AND x.user_id = m.user_id)
            ORDER BY t.id, m.user_id, l.id
            ON CONFLICT DO NOTHING;

            -- Preserve cross-Origin supervision on a valid Origin pool, never as an available operator.
            INSERT INTO operations.operations_team_members
                (id, team_id, user_id, is_supervisor, is_available, capacity_points, role_code)
            SELECT DISTINCT ON (target.id, m.user_id) gen_random_uuid(), target.id, m.user_id, true, false, m.capacity_points, m.role_code
            FROM operations.operations_team_members m
            JOIN operations.operations_teams l ON l.id = m.team_id
            JOIN LATERAL (
                SELECT t.id FROM operations.operations_teams t
                WHERE t.company_id = l.company_id AND t.department_code = 'COORDINACION_ORIGEN' AND t.is_active
                  AND lower(t.name) NOT IN ('origen · tránsito', 'tránsito · origen')
                  AND NOT EXISTS (SELECT 1 FROM operations.operations_team_members x WHERE x.team_id = t.id AND x.user_id = m.user_id)
                ORDER BY (t.name = 'Origen · FCL internacional') DESC, t.id LIMIT 1
            ) target ON true
            WHERE l.department_code = 'COORDINACION_ORIGEN' AND l.is_active
              AND lower(l.name) IN ('origen · tránsito', 'tránsito · origen') AND m.role_code = 'ORIGIN_SUPERVISOR'
              AND NOT EXISTS (SELECT 1 FROM operations.operations_team_members x JOIN operations.operations_teams t ON t.id = x.team_id
                WHERE t.company_id = l.company_id AND t.department_code = 'COORDINACION_ORIGEN' AND t.is_active
                AND lower(t.name) NOT IN ('origen · tránsito', 'tránsito · origen') AND x.user_id = m.user_id AND x.role_code = 'ORIGIN_SUPERVISOR')
            ORDER BY target.id, m.user_id, l.id
            ON CONFLICT DO NOTHING;

            INSERT INTO operations.operations_assignment_rules
                (id, team_id, department_code, priority, is_active)
            SELECT gen_random_uuid(), t.id, 'TRANSITO', 100, true
            FROM operations.operations_teams t
            WHERE t.department_code = 'TRANSITO' AND t.name = 'Tránsito' AND t.is_active
              AND NOT EXISTS (SELECT 1 FROM operations.operations_assignment_rules r WHERE r.team_id = t.id);

            UPDATE operations.operations_assignment_rules r SET is_active = false
            FROM operations.operations_teams t WHERE r.team_id = t.id AND r.is_active
              AND t.department_code = 'COORDINACION_ORIGEN' AND lower(t.name) IN ('origen · tránsito', 'tránsito · origen');

            UPDATE operations.operations_teams SET is_active = false
            WHERE department_code = 'COORDINACION_ORIGEN' AND lower(name) IN ('origen · tránsito', 'tránsito · origen') AND is_active;
            """);
    }
    protected override void Down(MigrationBuilder migrationBuilder) { /* Never restore invalid routing or delete membership history. */ }
}
