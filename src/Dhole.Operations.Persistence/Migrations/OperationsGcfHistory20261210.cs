using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612101700_OperationsGcfHistory")]
public sealed class OperationsGcfHistory20261210 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE operations.operations_gcf_references ADD COLUMN issued_by uuid NULL;
        ALTER TABLE operations.operations_gcf_references ADD COLUMN retired_by uuid NULL;
        CREATE INDEX ix_operations_gcf_history_owner ON operations.operations_gcf_references(owner_key);
        CREATE INDEX ix_operations_gcf_history_parent ON operations.operations_gcf_references(parent_code);
        CREATE INDEX ix_operations_gcf_history_date ON operations.operations_gcf_references(issued_at_utc DESC, id);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("GCF history must be retained.");
}
