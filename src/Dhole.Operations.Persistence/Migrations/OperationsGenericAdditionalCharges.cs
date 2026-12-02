using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612022245_OperationsGenericAdditionalCharges")]
public sealed class OperationsGenericAdditionalCharges : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE operations.operations_cost_checks
            ADD COLUMN IF NOT EXISTS additional_name varchar(200),
            ADD COLUMN IF NOT EXISTS additional_section varchar(40),
            ADD COLUMN IF NOT EXISTS additional_charge_basis varchar(40),
            ADD COLUMN IF NOT EXISTS additional_catalog_item_id uuid,
            ADD COLUMN IF NOT EXISTS additional_detail_type varchar(40);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) { /* preserve commercial history */ }
}
