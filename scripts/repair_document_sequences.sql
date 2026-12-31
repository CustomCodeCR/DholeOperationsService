\set ON_ERROR_STOP on
\if :{?apply}
\else
\set apply false
\endif
\if :{?revert}
\else
\set revert false
\endif

-- Default: report from a read-only snapshot. Apply/revert during a maintenance window.
\if :apply
BEGIN;
\elif :revert
BEGIN;
\else
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
\endif
SET LOCAL lock_timeout = '5s';
\if :apply
LOCK TABLE operations.operations_case_stages, operations.operations_documents,
    operations.operations_document_versions IN SHARE ROW EXCLUSIVE MODE;
CREATE TABLE IF NOT EXISTS operations.document_sequence_repair_backup (
    version_id uuid PRIMARY KEY, case_id uuid NOT NULL, document_id uuid NOT NULL,
    original_version_number integer NOT NULL, resulting_version_number integer NOT NULL,
    previous_canonical_version_number integer, registered_at timestamptz NOT NULL,
    backed_up_at timestamptz NOT NULL DEFAULT clock_timestamp(), backed_up_by text NOT NULL DEFAULT current_user
);
INSERT INTO operations.document_sequence_repair_backup
    (version_id, case_id, document_id, original_version_number, resulting_version_number,
     previous_canonical_version_number, registered_at)
SELECT version_id, case_id, document_id, original_version_number, sequence_number,
       canonical_version_number, registered_at
  FROM operations.operations_document_sequence
 WHERE canonical_version_number IS NULL
ON CONFLICT (version_id) DO NOTHING;

UPDATE operations.operations_document_versions v
   SET canonical_version_number = b.resulting_version_number
  FROM operations.document_sequence_repair_backup b
 WHERE v.id = b.version_id AND v.canonical_version_number IS NULL
RETURNING b.case_id, b.document_id, v.id AS version_id, b.original_version_number, v.canonical_version_number;
\elif :revert
LOCK TABLE operations.operations_case_stages, operations.operations_documents,
    operations.operations_document_versions IN SHARE ROW EXCLUSIVE MODE;
UPDATE operations.operations_document_versions v
   SET canonical_version_number = b.previous_canonical_version_number
  FROM operations.document_sequence_repair_backup b
 WHERE v.id = b.version_id AND v.canonical_version_number = b.resulting_version_number
RETURNING b.case_id, b.document_id, v.id AS version_id, b.original_version_number, b.resulting_version_number;
\endif

WITH families AS (
    SELECT case_id, document_type_code, department_code, plan_stage_id,
           count(DISTINCT document_id) AS document_families, count(*) AS versions
      FROM operations.operations_document_sequence
     GROUP BY case_id, document_type_code, department_code, plan_stage_id
)
SELECT (SELECT count(*) FROM operations.operations_cases) AS cases_audited,
       (SELECT count(*) FROM families WHERE document_families > 1) AS multi_family_sequences,
       (SELECT coalesce(sum(versions), 0) FROM families WHERE document_families > 1) AS versions_in_multi_family_sequences,
       (SELECT count(*) FROM operations.operations_document_sequence WHERE canonical_version_number IS NULL) AS versions_pending_backfill,
       (SELECT count(*) FROM operations.operations_document_versions v WHERE NOT EXISTS
           (SELECT 1 FROM operations.operations_document_sequence s WHERE s.version_id = v.id)) AS versions_without_proven_operational_scope;

\if :apply
COMMIT;
\elif :revert
COMMIT;
\else
SELECT case_id, document_type_code, department_code, plan_stage_id, document_id, version_id,
       registered_at, active, original_version_number, sequence_number AS resulting_version_number
  FROM operations.operations_document_sequence
 WHERE canonical_version_number IS NULL
 ORDER BY case_id, document_type_code, department_code, plan_stage_id, sequence_number;
ROLLBACK;
\endif
