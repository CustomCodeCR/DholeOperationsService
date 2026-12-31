using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612312350_OperationsDocumentSequence")]
public sealed class OperationsDocumentSequence20261231 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE operations.operations_document_versions ADD COLUMN canonical_version_number integer;

        CREATE INDEX ix_operations_document_registration_audit
            ON operations.operations_case_audit_entries (case_id, (after_json->>'versionId'), occurred_at_utc)
            WHERE action_code = 'operations.document.registered';

        CREATE VIEW operations.operations_document_sequence AS
        WITH source AS NOT MATERIALIZED (
            SELECT d.case_id, d.id AS document_id, d.document_type_code,
                   coalesce(d.document_department_code, s.department_code) AS department_code,
                   CASE WHEN s.is_routing_stage THEN
                       coalesce(nullif(s.plan_stage_id, '00000000-0000-0000-0000-000000000000'), s.id)
                   END AS plan_stage_id,
                   v.id AS version_id, v.version_number AS original_version_number, v.canonical_version_number,
                   coalesce(a.registered_at, v.uploaded_at_utc) AS registered_at,
                   d.status NOT IN ('REMOVED', 'ANNULLED') AND v.removed_at_utc IS NULL
                       AND v.review_status <> 'ANNULLED' AS active
              FROM operations.operations_documents d
              JOIN operations.operations_case_stages s ON s.id = d.owner_stage_id AND s.case_id = d.case_id
              JOIN operations.operations_document_versions v ON v.document_id = d.id
              LEFT JOIN LATERAL (
                  SELECT min(occurred_at_utc) AS registered_at
                    FROM operations.operations_case_audit_entries
                   WHERE case_id = d.case_id AND action_code = 'operations.document.registered'
                     AND after_json->>'versionId' = v.id::text
              ) a ON v.canonical_version_number IS NULL
             WHERE d.access_class = 'OPERATIONAL'
        ), ordered AS NOT MATERIALIZED (
            SELECT *, row_number() OVER (
                PARTITION BY case_id, document_type_code, department_code, plan_stage_id, canonical_version_number IS NULL
                ORDER BY canonical_version_number, registered_at, version_id
            ) AS position
              FROM source
        )
        SELECT v.case_id, v.document_id, v.document_type_code, v.department_code, v.plan_stage_id, v.version_id,
               v.original_version_number, v.canonical_version_number, v.registered_at, v.active,
               coalesce(v.canonical_version_number, (v.position + (
                   -- A persisted number occupies one slot. Count the occupied slots before this legacy position.
                   SELECT count(*) FROM ordered fixed
                    WHERE fixed.case_id = v.case_id AND fixed.document_type_code = v.document_type_code
                      AND fixed.department_code = v.department_code
                      AND fixed.plan_stage_id IS NOT DISTINCT FROM v.plan_stage_id
                      AND fixed.canonical_version_number IS NOT NULL
                      AND fixed.canonical_version_number - fixed.position < v.position
               ))::integer) AS sequence_number
          FROM ordered v;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP VIEW operations.operations_document_sequence;
        DROP INDEX operations.ix_operations_document_registration_audit;
        ALTER TABLE operations.operations_document_versions DROP COLUMN canonical_version_number;
        """);
}
