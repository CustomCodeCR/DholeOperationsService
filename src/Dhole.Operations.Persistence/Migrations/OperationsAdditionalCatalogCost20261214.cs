using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612140100_OperationsAdditionalCatalogCost")]
public sealed class OperationsAdditionalCatalogCost20261214 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE operations.operations_cost_checks
            ADD COLUMN IF NOT EXISTS extra_source_cost_id uuid NULL,
            ADD COLUMN IF NOT EXISTS extra_cost_detail_type varchar(40) NULL;
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Additional cost catalog history must be retained.");
}
