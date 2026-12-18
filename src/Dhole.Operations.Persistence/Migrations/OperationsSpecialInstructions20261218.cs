using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612180007_OperationsSpecialInstructions")]
public sealed class OperationsSpecialInstructions20261218 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE operations.operations_special_instructions
            ADD COLUMN updated_by uuid NULL,
            ADD COLUMN updated_at_utc timestamptz NULL,
            ADD COLUMN deleted_at_utc timestamptz NULL;
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Operational history requires a reviewed rollback.");
}
