using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612021800_OperationsAnalyticsBackfill")]
public sealed class OperationsAnalyticsBackfill : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
CREATE TABLE operations.analytics_case_backfill_jobs (
    company_id uuid NOT NULL,
    run_id uuid NOT NULL,
    last_case_id uuid NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
    started_at_utc timestamptz NOT NULL DEFAULT now(),
    scanned_at_utc timestamptz NULL,
    queued_count bigint NOT NULL DEFAULT 0,
    rejected_count bigint NOT NULL DEFAULT 0,
    PRIMARY KEY (company_id,run_id)
);
CREATE TABLE operations.analytics_case_backfill_rejections (
    company_id uuid NOT NULL,
    run_id uuid NOT NULL,
    case_id uuid NOT NULL,
    reason text NOT NULL,
    rejected_at_utc timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (company_id,run_id,case_id),
    FOREIGN KEY (company_id,run_id) REFERENCES operations.analytics_case_backfill_jobs(company_id,run_id)
);
CREATE INDEX ix_operations_analytics_backfill_company_case ON operations.operations_cases(company_id,id);
""");

    protected override void Down(MigrationBuilder m) => throw new NotSupportedException(
        "Preserve historical backfill checkpoints and rejection evidence.");
}
