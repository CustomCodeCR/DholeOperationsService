using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202611290002_OperationsCostChecks")]
public sealed class OperationsCostChecks20261129 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE operations.operations_cost_checks (
            id uuid PRIMARY KEY,
            case_id uuid NOT NULL REFERENCES operations.operations_cases(id) ON DELETE CASCADE,
            snapshot_id uuid NOT NULL REFERENCES operations.operations_accepted_quote_snapshots(id) ON DELETE CASCADE,
            commercial_revision integer NOT NULL, line_id varchar(36) NOT NULL,
            stage_id uuid NULL, status varchar(20) NOT NULL, currency_code varchar(60) NOT NULL,
            quoted_amount numeric NOT NULL, actual_amount numeric NOT NULL, difference numeric NOT NULL,
            reason varchar(2000) NULL, checked_by uuid NOT NULL, checked_at_utc timestamptz NOT NULL,
            UNIQUE(snapshot_id,commercial_revision,line_id)
        );
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Cost validation history must be retained.");
}
