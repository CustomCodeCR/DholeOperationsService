using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612070001_OperationsClosure")]
public sealed class OperationsClosure20261207 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE operations.operations_closure_approvals (
            request_id uuid PRIMARY KEY,
            case_id uuid NOT NULL REFERENCES operations.operations_cases(id) ON DELETE RESTRICT,
            kind varchar(20) NOT NULL CHECK (kind IN ('OPERATIONAL','FINANCIAL')),
            approved_by uuid NOT NULL,
            expected_case_version bigint NOT NULL,
            approved_at_case_version bigint NOT NULL,
            checklist_json jsonb NOT NULL,
            evidence varchar(2000) NOT NULL,
            fingerprint varchar(64) NOT NULL,
            approved_at_utc timestamptz NOT NULL
        );
        CREATE INDEX ix_operations_closure_approvals_case_kind_version
            ON operations.operations_closure_approvals(case_id, kind, approved_at_case_version);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Closure approval history must be retained.");
}
