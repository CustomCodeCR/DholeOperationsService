using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612170005_OperationsQuoteBindingVersion")]
public sealed class OperationsQuoteBindingVersion20261217 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("CREATE SEQUENCE IF NOT EXISTS operations.quote_binding_version AS bigint START WITH 1;");
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP SEQUENCE IF EXISTS operations.quote_binding_version;");
}
