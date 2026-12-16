using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202611280010_OperationsCustomerNotifications")]
public sealed class OperationsCustomerNotifications20261128 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE operations.operations_customer_notifications (
            id uuid PRIMARY KEY, case_id uuid NOT NULL REFERENCES operations.operations_cases(id) ON DELETE RESTRICT,
            notification_id uuid NOT NULL UNIQUE, status_code text NOT NULL, status_label text NOT NULL,
            recipients_json text NOT NULL, attachments_json text NOT NULL, fingerprint text NOT NULL,
            created_by uuid NOT NULL, created_at_utc timestamptz NOT NULL);
        CREATE INDEX ix_operations_customer_notifications_case_created ON operations.operations_customer_notifications(case_id,created_at_utc);
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Customer communication history must be retained.");
}
