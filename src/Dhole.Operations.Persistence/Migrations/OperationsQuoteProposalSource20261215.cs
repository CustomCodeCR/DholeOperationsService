using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

/// <summary>Enable the QUO proposal source without changing existing service rows or accepted snapshots.</summary>
[DbContext(typeof(OperationsDbContext))]
[Migration("202612151400_OperationsQuoteProposalSource")]
public sealed class OperationsQuoteProposalSource20261215 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE operations.operations_case_service_lines
                DROP CONSTRAINT IF EXISTS operations_case_service_lines_source_check;
            ALTER TABLE operations.operations_case_service_lines
                ADD CONSTRAINT ck_operations_case_service_lines_source
                    CHECK (source IN ('QUOTED','OPERATIONS_ADDED','QUOTE_PROPOSAL'));
            CREATE UNIQUE INDEX IF NOT EXISTS ux_operations_quote_proposal_idempotency
                ON operations.operations_case_service_lines(case_id, idempotency_key)
                WHERE source = 'QUOTE_PROPOSAL' AND idempotency_key IS NOT NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Persisted commercial proposals must be retained.");
}
