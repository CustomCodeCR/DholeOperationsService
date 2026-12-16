using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612020010_OperationsPricingReviewAmendment")]
public sealed class OperationsPricingReviewAmendment : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE operations.operations_quote_discrepancy_reviews
          ADD COLUMN IF NOT EXISTS amendment_version bigint NOT NULL DEFAULT 0,
          ADD COLUMN IF NOT EXISTS amended_at_utc timestamptz NULL;
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Review amendment history must be retained.");
}
