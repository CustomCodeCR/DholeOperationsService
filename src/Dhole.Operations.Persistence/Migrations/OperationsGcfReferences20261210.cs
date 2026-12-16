using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612101500_OperationsGcfReferences")]
public sealed class OperationsGcfReferences20261210 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE operations.operations_gcf_annual_sequences (
            year integer PRIMARY KEY CHECK (year BETWEEN 1 AND 9999),
            last_number bigint NOT NULL CHECK (last_number BETWEEN 0 AND 999999999999)
        );
        CREATE TABLE operations.operations_gcf_references (
            id uuid PRIMARY KEY,
            code varchar(120) NOT NULL UNIQUE,
            owner_key varchar(180) NOT NULL,
            kind varchar(20) NOT NULL CHECK (kind IN ('MANUAL','INDIVIDUAL','MASTER','COUNTRY','CHILD','LEGACY')),
            parent_code varchar(120) NULL REFERENCES operations.operations_gcf_references(code),
            child_number bigint NULL,
            issued_at_utc timestamptz NOT NULL,
            retired_at_utc timestamptz NULL,
            CHECK ((kind IN ('COUNTRY','CHILD')) = (parent_code IS NOT NULL)),
            CHECK ((kind = 'CHILD') = (child_number IS NOT NULL)),
            CHECK (child_number IS NULL OR child_number BETWEEN 1 AND 999999999999)
        );
        CREATE UNIQUE INDEX ix_operations_gcf_active_owner ON operations.operations_gcf_references(owner_key)
            WHERE retired_at_utc IS NULL;
        CREATE UNIQUE INDEX ix_operations_gcf_child ON operations.operations_gcf_references(parent_code, child_number)
            WHERE child_number IS NOT NULL;
        -- Reserve historic references without rewriting existing cases or guessing ownership
        -- when a reference appears in multiple migrated cases.
        INSERT INTO operations.operations_gcf_references (id,code,owner_key,kind,issued_at_utc)
        SELECT gen_random_uuid(), code,
            CASE WHEN count(*) = 1 THEN 'case:' || min(case_id::text) ELSE 'legacy:' || code END,
            CASE WHEN count(*) = 1 THEN 'MANUAL' ELSE 'LEGACY' END, now()
        FROM (
            SELECT id AS case_id, upper(btrim(coalesce(opening_data_json #>> '{originDetails,gcf}', opening_data_json ->> 'gcf'))) AS code
            FROM operations.operations_cases
        ) legacy
        WHERE length(code) BETWEEN 1 AND 120
        GROUP BY code
        ON CONFLICT (code) DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("GCF reference history must not be removed.");
}
