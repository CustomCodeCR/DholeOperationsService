using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612110099_OperationsDestinationDraft")]
public sealed class OperationsDestinationDraft20261211 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        "ALTER TABLE operations.operations_itinerary_legs ADD COLUMN destination_draft_json jsonb NULL;");
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Destination drafts contain operational evidence and must be retained.");
}
