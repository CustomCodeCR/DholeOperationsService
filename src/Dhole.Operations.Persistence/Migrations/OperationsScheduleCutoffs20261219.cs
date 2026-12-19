using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612191600_OperationsScheduleCutoffs")]
public sealed class OperationsScheduleCutoffs20261219 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE operations.operations_consolidation_schedules
            ADD COLUMN IF NOT EXISTS cargo_cutoff_at text NULL,
            ADD COLUMN IF NOT EXISTS document_cutoff_at text NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Cutoff history must be retained.");
}
