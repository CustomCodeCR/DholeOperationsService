\set ON_ERROR_STOP on

CREATE TEMP TABLE document_catalog AS
SELECT "Code" AS code, "Versioned" AS versioned
FROM jsonb_to_recordset(:'catalog'::jsonb) AS c("Code" text, "Versioned" boolean);

CREATE TEMP VIEW document_repair_inventory AS
SELECT d.*, c.versioned, s.id IS NOT NULL AND d.access_class IS NOT DISTINCT FROM 'OPERATIONAL' AS proven_scope,
       coalesce(d.document_department_code, s.department_code) AS area,
       CASE WHEN s.is_routing_stage THEN coalesce(nullif(s.plan_stage_id, '00000000-0000-0000-0000-000000000000'), s.id) ELSE s.id END AS plan_stage,
       EXISTS (SELECT 1 FROM operations.operations_document_case_links l WHERE l.document_id = d.id) AS case_linked,
       EXISTS (SELECT 1 FROM operations.operations_documents child WHERE child.master_document_id = d.id) AS is_master_reference
FROM operations.operations_documents d
LEFT JOIN document_catalog c ON c.code = d.document_type_code
LEFT JOIN operations.operations_case_stages s ON s.id = d.owner_stage_id AND s.case_id = d.case_id;

CREATE TEMP VIEW document_repair_plan AS
WITH unlimited AS (
    SELECT d.case_id, d.id AS document_id, d.document_type_code, v.id AS version_id,
           CASE WHEN NOT d.proven_scope OR d.is_master_reference THEN 'AMBIGUOUS_UNLIMITED'
                WHEN d.status IN ('REMOVED', 'ANNULLED') THEN 'RETAIN_TOMBSTONE'
                WHEN count(*) OVER (PARTITION BY d.id) > 1 THEN 'SPLIT'
                ELSE 'RESET_NUMBER' END AS action,
           first_value(v.id) OVER (PARTITION BY d.id ORDER BY
             (v.removed_at_utc IS NULL AND v.review_status <> 'ANNULLED') DESC,
             (v.id IS NOT DISTINCT FROM d.current_version_id) DESC, v.version_number DESC, v.id) AS anchor,
           1 AS new_number
    FROM document_repair_inventory d
    JOIN operations.operations_document_versions v ON v.document_id = d.id
    WHERE NOT d.versioned
), versioned_scope AS (
    SELECT d.case_id, d.document_type_code, d.area, d.plan_stage,
           bool_and(NOT d.case_linked AND NOT d.is_master_reference AND d.status NOT IN ('REMOVED', 'ANNULLED')
                    AND EXISTS (SELECT 1 FROM operations.operations_document_versions v WHERE v.document_id = d.id
                       AND v.removed_at_utc IS NULL AND v.review_status <> 'ANNULLED'))
             AND count(DISTINCT (d.owner_stage_id, d.document_number, d.master_document_id)) = 1 AS safe
    FROM document_repair_inventory d
    WHERE d.versioned AND d.proven_scope
    GROUP BY d.case_id, d.document_type_code, d.area, d.plan_stage
    HAVING count(*) FILTER (WHERE d.status NOT IN ('REMOVED', 'ANNULLED')) > 1
), merge AS (
    SELECT d.case_id, d.id AS document_id, d.document_type_code, v.id AS version_id,
           CASE WHEN s.safe THEN 'MERGE' ELSE 'AMBIGUOUS_VERSIONED' END AS action,
           first_value(d.id) OVER chronology AS anchor,
           (row_number() OVER chronology)::integer AS new_number
    FROM versioned_scope s
    JOIN document_repair_inventory d USING (case_id, document_type_code, area)
    JOIN operations.operations_document_versions v ON v.document_id = d.id
    LEFT JOIN LATERAL (
        SELECT min(a.occurred_at_utc) AS registered_at
        FROM operations.operations_case_audit_entries a
        WHERE a.case_id = d.case_id AND a.action_code = 'operations.document.registered' AND a.after_json->>'versionId' = v.id::text
    ) a ON true
    WHERE d.proven_scope AND d.plan_stage IS NOT DISTINCT FROM s.plan_stage
    WINDOW chronology AS (PARTITION BY d.case_id, d.document_type_code, d.area, d.plan_stage
                          ORDER BY coalesce(a.registered_at, v.uploaded_at_utc), v.id)
)
SELECT u.* FROM unlimited u
JOIN operations.operations_document_versions v ON v.id = u.version_id
WHERE u.action <> 'RESET_NUMBER' OR v.version_number <> 1 OR v.canonical_version_number IS NOT NULL
UNION ALL
SELECT * FROM merge
UNION ALL
SELECT d.case_id, d.id, d.document_type_code, v.id,
       CASE WHEN d.versioned IS NULL THEN 'UNKNOWN_TYPE' ELSE 'UNPROVEN_SCOPE' END, NULL, NULL
FROM document_repair_inventory d
LEFT JOIN operations.operations_document_versions v ON v.document_id = d.id
WHERE d.versioned IS NULL OR (d.versioned AND NOT d.proven_scope);

\if :apply
BEGIN;
SET LOCAL lock_timeout = '5s';
LOCK TABLE operations.operations_case_stages, operations.operations_documents,
    operations.operations_document_versions, operations.operations_document_case_links IN SHARE ROW EXCLUSIVE MODE;
CREATE TABLE IF NOT EXISTS operations.document_classification_repair_audit (
    audit_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, version_id uuid NOT NULL, case_id uuid NOT NULL, action text NOT NULL, target_document_id uuid NOT NULL,
    previous_document jsonb NOT NULL, previous_version jsonb NOT NULL,
    changed_at_utc timestamptz NOT NULL DEFAULT clock_timestamp(), changed_by text NOT NULL DEFAULT current_user
);
CREATE TEMP TABLE document_repair_changes ON COMMIT DROP AS
SELECT p.*, CASE p.action WHEN 'MERGE' THEN p.anchor
                         WHEN 'SPLIT' THEN CASE WHEN p.version_id = p.anchor THEN p.document_id ELSE gen_random_uuid() END
                         ELSE p.document_id END AS target
FROM document_repair_plan p
WHERE p.action IN ('MERGE', 'SPLIT', 'RESET_NUMBER');

INSERT INTO operations.document_classification_repair_audit
    (version_id, case_id, action, target_document_id, previous_document, previous_version)
SELECT p.version_id, p.case_id, p.action, p.target, to_jsonb(d), to_jsonb(v)
FROM document_repair_changes p
JOIN operations.operations_documents d ON d.id = p.document_id
JOIN operations.operations_document_versions v ON v.id = p.version_id;

INSERT INTO operations.operations_documents
    (id, case_id, owner_stage_id, access_class, document_type_code, document_department_code,
     document_number, master_document_id, status, version, created_at_utc, current_version_id)
SELECT p.target, d.case_id, d.owner_stage_id, d.access_class, d.document_type_code, d.document_department_code,
       d.document_number, d.master_document_id,
       CASE WHEN v.removed_at_utc IS NOT NULL THEN 'REMOVED'
            WHEN v.review_status = 'ANNULLED' THEN 'ANNULLED'
            WHEN v.review_status IN ('APPROVED', 'REJECTED', 'CHANGES_REQUIRED') THEN v.review_status
            ELSE 'PENDING_REVIEW' END,
       1, v.uploaded_at_utc, CASE WHEN v.removed_at_utc IS NULL AND v.review_status <> 'ANNULLED' THEN v.id END
FROM document_repair_changes p
JOIN operations.operations_documents d ON d.id = p.document_id
JOIN operations.operations_document_versions v ON v.id = p.version_id
WHERE p.action = 'SPLIT' AND p.version_id <> p.anchor;

INSERT INTO operations.operations_document_case_links (document_id, case_id, linked_by, linked_at_utc)
SELECT p.target, link.case_id, link.linked_by, link.linked_at_utc
FROM document_repair_changes p
JOIN operations.operations_document_case_links link ON link.document_id = p.document_id
WHERE p.action = 'SPLIT' AND p.target <> p.document_id;

-- Stage unique (document, number) keys before moving or renumbering revisions.
UPDATE operations.operations_document_versions v SET version_number = -v.version_number
FROM document_repair_changes p WHERE v.id = p.version_id;

UPDATE operations.operations_document_versions v
SET document_id = p.target, version_number = p.new_number,
    canonical_version_number = CASE WHEN p.action = 'MERGE' THEN p.new_number END
FROM document_repair_changes p WHERE v.id = p.version_id;

UPDATE operations.operations_documents d
SET version = d.version + 1, current_version_id = CASE
        WHEN v.removed_at_utc IS NULL AND v.review_status <> 'ANNULLED' THEN v.id END,
    status = CASE WHEN v.removed_at_utc IS NOT NULL THEN 'REMOVED'
                  WHEN v.review_status = 'ANNULLED' THEN 'ANNULLED'
                  WHEN v.review_status IN ('APPROVED', 'REJECTED', 'CHANGES_REQUIRED') THEN v.review_status
                  ELSE 'PENDING_REVIEW' END
FROM document_repair_changes p
JOIN operations.operations_document_versions v ON v.id = p.version_id
WHERE d.id = p.document_id AND p.action = 'SPLIT' AND p.version_id = p.anchor;

UPDATE operations.operations_documents d
SET status = 'REMOVED', current_version_id = NULL, version = d.version + 1
WHERE d.id IN (SELECT document_id FROM document_repair_changes WHERE action = 'MERGE' AND target <> document_id);

UPDATE operations.operations_documents d
SET current_version_id = current.id, version = d.version + 1,
    status = CASE WHEN current.review_status IN ('APPROVED', 'REJECTED', 'CHANGES_REQUIRED') THEN current.review_status ELSE 'PENDING_REVIEW' END
FROM (
    SELECT DISTINCT ON (p.target) p.target, v.id, v.review_status
    FROM document_repair_changes p JOIN operations.operations_document_versions v ON v.id = p.version_id
    WHERE p.action = 'MERGE' AND v.removed_at_utc IS NULL AND v.review_status <> 'ANNULLED'
    ORDER BY p.target, p.new_number DESC
) current
WHERE d.id = current.target;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM document_repair_plan WHERE action IN ('MERGE', 'SPLIT', 'RESET_NUMBER')) THEN
        RAISE EXCEPTION 'La recuperación dejó cambios pendientes. La transacción se revertirá.';
    END IF;
END $$;

SELECT case_id, document_type_code, action, count(*) AS versions
FROM document_repair_changes GROUP BY 1, 2, 3 ORDER BY 1, 2, 3;
SELECT case_id, document_id, document_type_code, version_id, action, target, new_number
FROM document_repair_changes ORDER BY case_id, document_type_code, target, new_number;
\else
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
\endif

SELECT (SELECT count(*) FROM document_repair_inventory) AS documents_audited,
       (SELECT count(*) FROM operations.operations_document_versions) AS versions_audited;
SELECT document_type_code, action, count(*) AS rows
FROM document_repair_plan GROUP BY 1, 2 ORDER BY 1, 2;
SELECT case_id, document_id, document_type_code, version_id, action, anchor, new_number
FROM document_repair_plan ORDER BY case_id, document_type_code, document_id, new_number;

\if :apply
COMMIT;
\else
ROLLBACK;
\endif
