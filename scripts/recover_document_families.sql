\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ;
SET LOCAL lock_timeout = '5s';
\if :apply
LOCK TABLE operations.operations_case_stages, operations.operations_documents,
    operations.operations_document_versions, operations.operations_document_case_links,
    operations.operations_case_audit_entries IN SHARE ROW EXCLUSIVE MODE;
\endif

CREATE TEMP TABLE document_catalog ON COMMIT DROP AS
SELECT * FROM jsonb_to_recordset(:'catalog'::jsonb) AS entry(code text, versioned boolean);
CREATE UNIQUE INDEX ON document_catalog (code);

CREATE TEMP TABLE document_families ON COMMIT DROP AS
SELECT d.*, c.versioned, s.id IS NOT NULL AND d.access_class IS NOT DISTINCT FROM 'OPERATIONAL' AS proven_owner,
       coalesce(d.document_department_code, s.department_code) AS department,
       CASE WHEN s.is_routing_stage THEN coalesce(nullif(s.plan_stage_id, '00000000-0000-0000-0000-000000000000'), s.id)
            ELSE s.id END AS context_stage_id,
       nullif(upper(trim(d.document_number)), '') AS reference,
       evidence.total_versions, evidence.numbered_versions, evidence.active_versions,
       EXISTS (SELECT 1 FROM operations.operations_document_case_links l WHERE l.document_id = d.id) AS linked,
       EXISTS (SELECT 1 FROM operations.operations_documents child WHERE child.master_document_id = d.id) AS is_master
FROM operations.operations_documents d
LEFT JOIN document_catalog c ON c.code = d.document_type_code
LEFT JOIN operations.operations_case_stages s ON s.id = d.owner_stage_id AND s.case_id = d.case_id
CROSS JOIN LATERAL (
    SELECT count(*) AS total_versions,
           count(*) FILTER (WHERE v.version_number <> 1 OR v.canonical_version_number IS NOT NULL) AS numbered_versions,
           count(*) FILTER (WHERE v.removed_at_utc IS NULL AND v.review_status <> 'ANNULLED') AS active_versions
    FROM operations.operations_document_versions v WHERE v.document_id = d.id
) evidence;

CREATE TEMP TABLE split_candidates ON COMMIT DROP AS
SELECT d.*, CASE WHEN NOT coalesce(proven_owner, false) THEN 'UNPROVEN_OWNER'
                 WHEN is_master OR master_document_id IS NOT NULL THEN 'TRANSPORT_RELATION'
                 WHEN EXISTS (
                     SELECT 1 FROM operations.operations_document_versions v
                     JOIN operations.operations_documents occupied ON occupied.id = v.id
                     WHERE v.document_id = d.id
                 ) THEN 'DOCUMENT_ID_COLLISION'
                 WHEN d.active_versions = 0 THEN 'NO_ACTIVE_UPLOAD'
            END AS blocker
FROM document_families d
WHERE NOT versioned AND status NOT IN ('REMOVED', 'ANNULLED')
  AND (total_versions > 1 OR numbered_versions > 0);

CREATE TEMP TABLE parallel_families ON COMMIT DROP AS
SELECT case_id, document_type_code, department, context_stage_id,
       array_agg(id ORDER BY created_at_utc, id) AS document_ids,
       CASE WHEN NOT coalesce(bool_and(proven_owner), false) OR context_stage_id IS NULL THEN 'UNPROVEN_OWNER'
            WHEN count(DISTINCT owner_stage_id) <> 1 THEN 'DIFFERENT_STAGE_OWNERS'
            WHEN count(DISTINCT coalesce(reference, '')) <> 1 THEN 'DIFFERENT_REFERENCES'
            WHEN count(DISTINCT coalesce(master_document_id::text, '')) <> 1 THEN 'DIFFERENT_TRANSPORT_MASTERS'
            WHEN bool_or(linked OR is_master) THEN 'EXTERNAL_DOCUMENT_RELATION'
            WHEN bool_or(status = 'ANNULLED' OR active_versions = 0) THEN 'INACTIVE_FAMILY'
       END AS blocker
FROM document_families
WHERE versioned AND status <> 'REMOVED'
GROUP BY case_id, document_type_code, department, context_stage_id
HAVING count(*) > 1;

CREATE TEMP TABLE recovery_plan ON COMMIT DROP AS
WITH independent AS (
    SELECT d.case_id, d.owner_stage_id, d.id AS source_id,
           CASE WHEN row_number() OVER (PARTITION BY d.id ORDER BY
                (v.removed_at_utc IS NULL AND v.review_status <> 'ANNULLED') DESC,
                (v.id IS NOT DISTINCT FROM d.current_version_id) DESC, v.uploaded_at_utc DESC, v.id DESC) = 1
                THEN d.id ELSE v.id END AS target_id,
           v.id AS version_id, v.version_number AS old_number, 1 AS new_number,
           v.canonical_version_number AS old_canonical_number, v.uploaded_at_utc, v.removed_at_utc, v.review_status,
           'SPLIT_UNLIMITED' AS action
    FROM split_candidates d JOIN operations.operations_document_versions v ON v.document_id = d.id
    WHERE d.blocker IS NULL
), chronological AS (
    SELECT f.case_id, d.owner_stage_id, d.id AS source_id, f.document_ids[1] AS target_id,
           v.id AS version_id, v.version_number AS old_number,
           row_number() OVER (PARTITION BY f.document_ids[1] ORDER BY v.uploaded_at_utc, v.id)::integer AS new_number,
           v.canonical_version_number AS old_canonical_number, v.uploaded_at_utc, v.removed_at_utc, v.review_status,
           'MERGE_VERSIONED' AS action
    FROM parallel_families f JOIN document_families d ON d.id = ANY(f.document_ids)
    JOIN operations.operations_document_versions v ON v.document_id = d.id
    WHERE f.blocker IS NULL
)
SELECT * FROM independent UNION ALL SELECT * FROM chronological;
CREATE UNIQUE INDEX ON recovery_plan (version_id);

SELECT action, count(*) AS versions, count(DISTINCT source_id) AS original_documents,
       count(DISTINCT target_id) AS resulting_documents FROM recovery_plan GROUP BY action ORDER BY action;
SELECT case_id, document_type_code, department, context_stage_id, document_ids, blocker
FROM parallel_families WHERE blocker IS NOT NULL ORDER BY case_id, document_type_code, context_stage_id;
SELECT case_id, document_type_code, id AS document_id, blocker FROM split_candidates
WHERE blocker IS NOT NULL ORDER BY case_id, document_type_code, id;
SELECT case_id, document_type_code, id AS document_id,
       CASE WHEN versioned IS NULL THEN 'UNKNOWN_TYPE' ELSE 'LOGICALLY_INACTIVE' END AS finding
FROM document_families
WHERE versioned IS NULL OR (NOT versioned AND status IN ('REMOVED', 'ANNULLED') AND
                            (total_versions > 1 OR numbered_versions > 0))
ORDER BY case_id, document_type_code, id;
SELECT case_id, source_id, target_id, version_id, old_number, new_number, action
FROM recovery_plan ORDER BY case_id, target_id, new_number, version_id;

\if :apply
-- Keep the document ID of the last valid independent upload and every original Storage/version ID.
INSERT INTO operations.operations_documents
    (id, case_id, owner_stage_id, access_class, document_type_code, document_department_code, document_number,
     current_version_id, master_document_id, version, status, created_at_utc)
SELECT p.target_id, d.case_id, d.owner_stage_id, d.access_class, d.document_type_code, d.document_department_code,
       d.document_number, CASE WHEN p.removed_at_utc IS NULL THEN p.version_id END, d.master_document_id, 1,
       CASE WHEN p.removed_at_utc IS NOT NULL THEN 'REMOVED'
            WHEN p.review_status = 'PENDING' THEN 'PENDING_REVIEW' ELSE p.review_status END, p.uploaded_at_utc
FROM recovery_plan p JOIN document_families d ON d.id = p.source_id
WHERE p.action = 'SPLIT_UNLIMITED' AND p.target_id <> p.source_id;

INSERT INTO operations.operations_document_case_links (document_id, case_id, linked_by, linked_at_utc)
SELECT p.target_id, l.case_id, l.linked_by, l.linked_at_utc
FROM recovery_plan p JOIN operations.operations_document_case_links l ON l.document_id = p.source_id
WHERE p.action = 'SPLIT_UNLIMITED' AND p.target_id <> p.source_id;

-- Move into unused positive numbers first to respect the existing immediate unique index.
WITH offsets AS (
    SELECT target_id, greatest(max(old_number), max(new_number)) AS offset_number
    FROM recovery_plan GROUP BY target_id
)
UPDATE operations.operations_document_versions v
SET document_id = p.target_id, version_number = offsets.offset_number + p.new_number,
    canonical_version_number = NULL
FROM recovery_plan p JOIN offsets USING (target_id)
WHERE v.id = p.version_id;

UPDATE operations.operations_document_versions v SET version_number = p.new_number
FROM recovery_plan p WHERE v.id = p.version_id;

WITH active AS (
    SELECT DISTINCT ON (target_id) target_id, version_id, source_id, action, review_status
    FROM recovery_plan WHERE removed_at_utc IS NULL AND review_status <> 'ANNULLED'
    ORDER BY target_id, new_number DESC
)
UPDATE operations.operations_documents d
SET current_version_id = a.version_id, version = d.version + 1,
    status = CASE WHEN a.action = 'SPLIT_UNLIMITED' AND d.current_version_id = a.version_id THEN d.status
                  WHEN a.review_status = 'PENDING' THEN 'PENDING_REVIEW' ELSE a.review_status END
FROM active a WHERE d.id = a.target_id AND (a.action = 'MERGE_VERSIONED' OR a.target_id = a.source_id);

UPDATE operations.operations_documents d SET current_version_id = NULL, status = 'REMOVED', version = d.version + 1
FROM parallel_families p
WHERE p.blocker IS NULL AND d.id = ANY(p.document_ids) AND d.id <> p.document_ids[1];

INSERT INTO operations.operations_case_audit_entries
    (id, event_id, case_id, case_stage_id, action_code, before_json, after_json, occurred_at_utc)
SELECT gen_random_uuid(), gen_random_uuid(), p.case_id, p.owner_stage_id, 'operations.document.family.recovered',
       jsonb_build_object('documentId', p.source_id, 'versionId', p.version_id, 'versionNumber', p.old_number,
                          'canonicalVersionNumber', p.old_canonical_number, 'documentStatus', d.status,
                          'currentVersionId', d.current_version_id),
       jsonb_build_object('documentId', p.target_id, 'versionId', p.version_id, 'versionNumber', p.new_number,
                          'action', p.action, 'databaseActor', current_user),
       clock_timestamp()
FROM recovery_plan p JOIN document_families d ON d.id = p.source_id;

UPDATE operations.operations_cases c
SET version = c.version + 1, updated_at_utc = clock_timestamp()
WHERE EXISTS (SELECT 1 FROM recovery_plan p WHERE p.case_id = c.id);
COMMIT;
\else
ROLLBACK;
\endif
