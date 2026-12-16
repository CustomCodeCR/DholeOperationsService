using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202611300003_OperationsReconciledCostReference")]
public sealed class OperationsReconciledCostReference : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE operations.operations_quote_discrepancy_reviews
          ADD COLUMN IF NOT EXISTS reconciled_revision integer NULL,
          ADD COLUMN IF NOT EXISTS reconciled_snapshot_json jsonb NULL;
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Reconciliation history must be retained.");
}
