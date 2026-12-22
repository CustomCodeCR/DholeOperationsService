-- Read-only diagnosis. Run with authorized Operations reader. Never apply production repairs from this output.
BEGIN TRANSACTION READ ONLY;
SET LOCAL statement_timeout = '30s';
WITH snapshot_cases AS (
    SELECT c.id, c.idtra, c.sequence_number, c.company_id, c.status, c.version, c.modality_code,
           c.origin_country_code, c.destination_country_code, c.opening_data_json,
           q.snapshot_json, q.quote_id, q.accepted_option_id, q.commercial_revision,
           upper(q.snapshot_json->>'shipmentMode') AS quoted_mode,
           upper(q.snapshot_json->>'transportType') AS quoted_transport,
           s.id AS origin_stage_id, s.status AS origin_stage_status, s.team_id,
           t.name AS team_name, t.is_active AS team_active
    FROM operations.operations_cases c
    JOIN operations.operations_accepted_quote_snapshots q ON q.case_id = c.id
    LEFT JOIN operations.operations_case_stages s ON s.case_id = c.id AND s.department_code = 'COORDINACION_ORIGEN'
    LEFT JOIN operations.operations_teams t ON t.id = s.team_id AND t.company_id = c.company_id
    WHERE c.aperture_type = 'AUTOMATIC'
), evidence AS (
    SELECT x.*, CASE
        WHEN quoted_transport IN ('AIR','AEREO','AÉREO') OR quoted_mode IN ('AIR','AIRCONSOL') THEN 'AIR'
        WHEN quoted_transport = 'MULTIMODAL' OR quoted_mode = 'MULTIMODAL' THEN 'MULTIMODAL'
        WHEN quoted_transport IN ('ROAD','LAND') OR quoted_mode IN ('FTL','LTL') THEN 'ROAD'
        WHEN quoted_transport IN ('SEA','MARITIME','OCEAN') OR quoted_mode IN ('FCL','LCL') THEN 'MARITIME'
    END AS expected_transport,
    upper(coalesce(nullif(opening_data_json->>'transportType',''),
        CASE WHEN modality_code IN ('AIR','AIRCONSOL') THEN 'AIR'
             WHEN modality_code IN ('FCL','LCL') THEN 'MARITIME'
             WHEN modality_code IN ('FTL','LTL') THEN 'ROAD' ELSE modality_code END)) AS actual_transport,
    (SELECT count(*) FROM operations.operations_case_tasks a
       WHERE a.case_stage_id = x.origin_stage_id AND a.rule_code IS NOT NULL) AS checklist_count,
    (SELECT count(*) FROM operations.operations_case_audit_entries a WHERE a.case_id = x.id
       AND a.action_code LIKE 'operations.origin.%') AS origin_audit_count
    FROM snapshot_cases x
)
SELECT idtra, id AS case_id, company_id, status, version, quote_id, accepted_option_id, commercial_revision,
       quoted_mode, quoted_transport, expected_transport, actual_transport, modality_code,
       origin_country_code, destination_country_code, origin_stage_status, team_id, team_name, team_active, checklist_count,
       origin_audit_count, expected_transport IS DISTINCT FROM actual_transport AS classification_mismatch,
       (origin_stage_id IS NOT NULL AND team_id IS NULL) AS missing_team,
       (origin_stage_id IS NOT NULL AND checklist_count = 0) AS missing_checklist,
       (origin_country_code = 'US' AND team_name IS DISTINCT FROM 'Origen · Estados Unidos') AS us_team_review
FROM evidence
WHERE sequence_number = 13113 OR snapshot_json->>'quoteNumber' = 'QUO-00000-000917'
   OR (status NOT IN ('CANCELLED','COMPLETED') AND
       (expected_transport IS DISTINCT FROM actual_transport OR origin_country_code IS NULL OR destination_country_code IS NULL
       OR (origin_stage_id IS NOT NULL AND (team_id IS NULL OR checklist_count = 0 OR team_active IS DISTINCT FROM true
          OR (origin_country_code = 'US' AND team_name IS DISTINCT FROM 'Origen · Estados Unidos')))))
ORDER BY sequence_number;
-- Specific incident audit metadata; review operational edits before authorizing any repair.
SELECT c.idtra, a.action_code, a.occurred_at_utc
FROM operations.operations_case_audit_entries a
JOIN operations.operations_cases c ON c.id = a.case_id
WHERE c.sequence_number = 13113 ORDER BY a.occurred_at_utc;
ROLLBACK;
