using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612152359_OperationsHouseBillDraft")]
public sealed class OperationsHouseBillDraft20261215 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS operations.operations_house_bill_drafts (
                case_id uuid PRIMARY KEY REFERENCES operations.operations_cases(id) ON DELETE RESTRICT,
                payload_json jsonb NOT NULL,
                version bigint NOT NULL CHECK (version > 0),
                updated_by uuid NOT NULL,
                updated_at_utc timestamptz NOT NULL
            );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Persisted HBL draft history must be retained.");
}
