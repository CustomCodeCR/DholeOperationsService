using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612161330_OperationsRecoveredQuoteDocuments")]
public sealed class OperationsRecoveredQuoteDocuments20261216 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE operations.operations_accepted_quote_snapshots
        ADD COLUMN IF NOT EXISTS recovered_document_storage_ids uuid[] NOT NULL DEFAULT ARRAY[]::uuid[];
        """);

    // Retain recovered evidence if binaries are rolled back.
    protected override void Down(MigrationBuilder migrationBuilder) { }
}
