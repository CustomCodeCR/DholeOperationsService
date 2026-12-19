using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612192100_OperationsUnifiedDocuments")]
public sealed class OperationsUnifiedDocuments20261219 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE operations.operations_documents
            ADD COLUMN IF NOT EXISTS document_number varchar(160) NULL,
            ADD COLUMN IF NOT EXISTS current_version_id uuid NULL,
            ADD COLUMN IF NOT EXISTS master_document_id uuid NULL REFERENCES operations.operations_documents(id) ON DELETE RESTRICT;
        ALTER TABLE operations.operations_document_versions
            ADD COLUMN IF NOT EXISTS storage_owner_stage_id uuid NULL REFERENCES operations.operations_case_stages(id) ON DELETE RESTRICT,
            ADD COLUMN IF NOT EXISTS uploaded_by_name varchar(255) NULL,
            ADD COLUMN IF NOT EXISTS department_code varchar(40) NULL,
            ADD COLUMN IF NOT EXISTS removed_at_utc timestamptz NULL,
            ADD COLUMN IF NOT EXISTS removed_by uuid NULL;
        CREATE TABLE IF NOT EXISTS operations.operations_document_case_links (
            document_id uuid NOT NULL REFERENCES operations.operations_documents(id) ON DELETE RESTRICT,
            case_id uuid NOT NULL REFERENCES operations.operations_cases(id) ON DELETE RESTRICT,
            linked_by uuid NOT NULL,
            linked_at_utc timestamptz NOT NULL,
            PRIMARY KEY(document_id, case_id)
        );
        CREATE INDEX IF NOT EXISTS ix_operations_document_case_links_case_id ON operations.operations_document_case_links(case_id);
        -- Only persisted verified ownership is carried forward; sparse legacy schemas
        -- have no proof of ownership and must retain NULL metadata. The cancelled-case
        -- guard stays enabled: cancelled records can use the read-time owner fallback.
        DO $guard$
        BEGIN
            IF (SELECT count(*) FROM information_schema.columns
                WHERE table_schema='operations' AND (
                    (table_name='operations_documents' AND column_name IN ('id','case_id','owner_stage_id','access_class')) OR
                    (table_name='operations_document_versions' AND column_name IN ('document_id','storage_owner_stage_id','department_code')) OR
                    (table_name='operations_case_stages' AND column_name IN ('id','case_id','department_code')) OR
                    (table_name='operations_cases' AND column_name IN ('id','status'))
                )) = 12 THEN
                EXECUTE $backfill$
                    UPDATE operations.operations_document_versions v
                    SET storage_owner_stage_id=d.owner_stage_id,
                        department_code=COALESCE(v.department_code, s.department_code)
                    FROM operations.operations_documents d
                    JOIN operations.operations_case_stages s ON s.id=d.owner_stage_id AND s.case_id=d.case_id
                    JOIN operations.operations_cases c ON c.id=d.case_id AND c.status <> 'CANCELLED'
                    WHERE v.document_id=d.id AND v.storage_owner_stage_id IS NULL AND d.access_class='OPERATIONAL'
                $backfill$;
            END IF;
        END
        $guard$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Document linkage, version removal and audit history must be retained.");
}
