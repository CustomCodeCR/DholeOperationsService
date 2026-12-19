using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612192200_OperationsDocumentSize")]
public sealed class OperationsDocumentSize20261219 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        "ALTER TABLE operations.operations_document_versions ADD COLUMN IF NOT EXISTS size_in_bytes bigint NULL;");

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        "ALTER TABLE operations.operations_document_versions DROP COLUMN IF EXISTS size_in_bytes;");
}
