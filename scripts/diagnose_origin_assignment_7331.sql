-- Read-only: identify the incident and comparable validated automatic Origin cases.
-- Run with the existing Operations database connection; never expose customer payloads.
BEGIN TRANSACTION READ ONLY;
SELECT c.idtra, c.status AS case_status, s.id AS stage_id, s.status AS stage_status,
       s.team_id, a.team_id AS assignment_team_id, a.user_id AS assigned_user_id,
       EXISTS (SELECT 1 FROM operations.operations_stage_assignments h
           WHERE h.case_stage_id = s.id AND h.released_at_utc IS NOT NULL) AS has_released_history,
       EXISTS (SELECT 1 FROM operations.operations_case_stages o
           WHERE o.case_id = c.id AND o.department_code = 'APERTURAS' AND o.status = 'COMPLETED') AS opening_completed,
       EXISTS (SELECT 1 FROM operations.operations_aperture_validations v
           JOIN operations.operations_case_stages o ON o.id = v.case_stage_id
           WHERE o.case_id = c.id AND o.department_code = 'APERTURAS' AND v.status = 'APPROVED') AS has_approval
FROM operations.operations_cases c
JOIN operations.operations_case_stages s ON s.case_id = c.id AND s.department_code = 'COORDINACION_ORIGEN'
LEFT JOIN operations.operations_stage_assignments a ON a.case_stage_id = s.id AND a.released_at_utc IS NULL
WHERE upper(c.idtra) IN ('IDTRA999.12930', 'IDTRA12930', 'IDTRA 999.12930', '999.12930', '12930')
   OR (c.aperture_type = 'AUTOMATIC' AND c.status IN ('ACTIVE', 'APERTURA_VALIDADA')
       AND s.status IN ('PENDING', 'READY', 'IN_PROGRESS') AND (s.team_id IS NULL OR a.id IS NULL))
ORDER BY c.idtra, s.id;
ROLLBACK;
