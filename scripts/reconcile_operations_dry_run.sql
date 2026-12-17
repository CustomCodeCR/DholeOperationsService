-- READ ONLY. Run against staging first. No production data modification.
-- This is a candidate scan, not proof of wrong manual ownership or pricing identity.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
WITH active_cases AS (
    SELECT c.*
    FROM operations.operations_cases c
    WHERE c.status NOT IN ('COMPLETED', 'CANCELLED', 'CLOSED')
), flags AS (
    SELECT c.id, c.idtra, c.modality_code, c.origin_country_code, c.destination_country_code,
        (c.origin_country_code IS NULL OR c.destination_country_code IS NULL) AS route_incomplete,
        NOT EXISTS (SELECT 1 FROM operations.operations_case_stages s
                    WHERE s.case_id = c.id AND s.department_code = 'DOCUMENTACION') AS documentary_stage_missing,
        EXISTS (SELECT 1 FROM operations.operations_case_stages s WHERE s.case_id = c.id
                AND s.status IN ('PENDING', 'READY', 'IN_PROGRESS', 'PENDING_VALIDATION')
                AND s.team_id IS NULL) AS team_missing,
        EXISTS (SELECT 1 FROM operations.operations_case_stages s WHERE s.case_id = c.id
                AND s.status IN ('PENDING', 'READY', 'IN_PROGRESS')
                AND NOT EXISTS (SELECT 1 FROM operations.operations_stage_assignments a
                                WHERE a.case_stage_id = s.id AND a.released_at_utc IS NULL)) AS operator_missing,
        EXISTS (SELECT 1 FROM operations.operations_case_stages s WHERE s.case_id = c.id
                AND s.status IN ('PENDING', 'READY', 'IN_PROGRESS')
                AND (s.team_id IS NOT NULL OR s.department_code = 'DOCUMENTACION')
                AND NOT EXISTS (SELECT 1 FROM operations.operations_case_tasks t
                                WHERE t.case_stage_id = s.id AND t.rule_code IS NOT NULL)) AS checklist_review,
        EXISTS (SELECT 1 FROM operations.operations_case_stages s
                JOIN operations.operations_teams t ON t.id = s.team_id
                WHERE s.case_id = c.id AND s.department_code = 'COORDINACION_ORIGEN'
                AND s.status IN ('PENDING', 'READY', 'IN_PROGRESS')
                AND c.modality_code IN ('FTL', 'LTL')
                AND c.origin_country_code IN ('CR','PA','GT','SV','HN','NI','BZ')
                AND c.destination_country_code IN ('CR','PA','GT','SV','HN','NI','BZ')
                AND c.origin_country_code <> c.destination_country_code
                AND t.name <> CASE WHEN c.origin_country_code = 'PA' THEN 'Origen · Panamá'
                                  ELSE 'Origen · Centroamérica' END) AS origin_coverage_review,
        (c.source_quote_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM operations.operations_case_quote_links l WHERE l.case_id = c.id
            AND l.quote_id = c.source_quote_id AND l.quote_option_id = c.source_quote_option_id
            AND l.status = 'ACCEPTED')) AS quote_binding_review
    FROM active_cases c
)
SELECT * FROM flags
WHERE route_incomplete OR documentary_stage_missing OR team_missing
   OR operator_missing OR checklist_review OR origin_coverage_review OR quote_binding_review
ORDER BY idtra;
ROLLBACK;
