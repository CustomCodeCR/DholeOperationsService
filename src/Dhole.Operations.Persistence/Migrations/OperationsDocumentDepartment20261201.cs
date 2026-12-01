using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612010010_OperationsDocumentDepartment")]
public sealed class OperationsDocumentDepartment20261201 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE operations.operations_documents ADD COLUMN document_department_code varchar(40) NULL;");
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Document classification history requires reviewed rollback.");
}
