using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612140099_OperationsAdditionalCosts")]
public sealed class OperationsAdditionalCosts20261214 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE operations.operations_cost_checks
            ADD COLUMN IF NOT EXISTS extra_description varchar(200) NULL,
            ADD COLUMN IF NOT EXISTS extra_supplier_name varchar(200) NULL,
            ADD COLUMN IF NOT EXISTS extra_area varchar(20) NULL,
            ADD COLUMN IF NOT EXISTS extra_charge_basis varchar(40) NULL,
            ADD COLUMN IF NOT EXISTS extra_quantity numeric NULL,
            ADD COLUMN IF NOT EXISTS extra_unit_cost numeric NULL;
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Additional cost history must be retained.");
}
