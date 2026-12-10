using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612092300_OperationsConsolidationSchedules")]
public sealed class OperationsConsolidationSchedules20261209 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE operations.operations_consolidation_schedules (
            id uuid PRIMARY KEY, company_id uuid NULL,
            source text NOT NULL CHECK (source IN ('PRICING','OPERATIONS')),
            name text NOT NULL, modality text NOT NULL, origin text NULL, destination text NULL,
            cutoff date NULL, etd date NULL, version bigint NOT NULL CHECK (version > 0), active boolean NOT NULL,
            CHECK ((source='PRICING' AND company_id IS NULL) OR (source='OPERATIONS' AND company_id IS NOT NULL)),
            CHECK (cutoff IS NULL OR etd IS NULL OR cutoff <= etd)
        );
        CREATE INDEX ix_operations_consolidation_schedules ON operations.operations_consolidation_schedules(company_id, active, etd);
        CREATE INDEX ix_operations_cases_consolidation_identity ON operations.operations_cases((opening_data_json->>'consolidationId'));
        CREATE INDEX ix_operations_cases_shared_itinerary ON operations.operations_cases((opening_data_json->>'sharedItineraryId'));
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Shared schedule history must be retained.");
}
