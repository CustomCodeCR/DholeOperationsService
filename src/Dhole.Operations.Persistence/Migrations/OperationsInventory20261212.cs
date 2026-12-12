using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612120200_OperationsInventory")]
public sealed class OperationsInventory20261212 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE operations.operations_inventory_items (
            id uuid PRIMARY KEY, company_id uuid NOT NULL, account_id uuid NOT NULL,
            warehouse_id uuid NOT NULL, country varchar(2) NOT NULL CHECK(country IN ('GT','SV','HN','NI','CO','CW','CR','PA')),
            reference varchar(160) NOT NULL, warehouse_label varchar(255) NOT NULL, created_by uuid NOT NULL,
            created_at_utc timestamptz NOT NULL, version bigint NOT NULL CHECK(version>=1),
            UNIQUE(company_id,country,account_id,warehouse_id,reference)
        );
        CREATE TABLE operations.operations_inventory_movements (
            id uuid PRIMARY KEY, item_id uuid NOT NULL REFERENCES operations.operations_inventory_items(id),
            case_id uuid NULL, kind varchar(12) NOT NULL CHECK(kind IN ('IN','OUT','ADJUSTMENT')),
            delta numeric(18,3) NOT NULL CHECK(delta<>0), occurred_at_utc timestamptz NOT NULL,
            document_id uuid NOT NULL UNIQUE, document_name varchar(255) NOT NULL, reason varchar(2000) NOT NULL,
            actor_id uuid NOT NULL, recorded_at_utc timestamptz NOT NULL,
            CHECK((kind='IN' AND delta>0) OR (kind='OUT' AND delta<0) OR kind='ADJUSTMENT')
        );
        CREATE INDEX ON operations.operations_inventory_movements(item_id,recorded_at_utc);
        CREATE TABLE operations.operations_inventory_counts (
            id uuid PRIMARY KEY, item_id uuid NOT NULL REFERENCES operations.operations_inventory_items(id),
            count_version bigint NOT NULL, registered numeric(18,3) NOT NULL CHECK(registered>=0),
            physical numeric(18,3) NOT NULL CHECK(physical>=0), document_id uuid NOT NULL UNIQUE,
            document_name varchar(255) NOT NULL, counted_by uuid NOT NULL, counted_at_utc timestamptz NOT NULL,
            reconciled_by uuid NULL, reconciled_at_utc timestamptz NULL, adjustment_movement_id uuid NULL, resolution varchar(2000) NULL
        );
        CREATE INDEX ON operations.operations_inventory_counts(item_id,counted_at_utc);
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Inventory audit history must be retained.");
}
