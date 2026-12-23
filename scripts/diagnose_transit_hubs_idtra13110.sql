-- Diagnosis only. Run with an authorized read-only staging or production connection.
-- Do not execute on production as a repair and do not infer missing actuals.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '30s';

-- Confirm the real schema before interpreting projections.
SELECT table_name, column_name, data_type
FROM information_schema.columns
WHERE table_schema = 'operations'
  AND table_name IN ('operations_cases','operations_case_stages',
    'operations_itinerary_legs','operations_origin_progress','operations_origin_transfers')
  AND (column_name IN ('id','case_id','case_stage_id','version','status',
    'actual_departure_at_utc','actual_arrival_at_utc','opening_data_json',
    'transit_tracking_json','from_location_id','to_location_id','sequence',
    'origin_stage_id','transit_stage_id','destination_stage_id')
    OR table_name = 'operations_itinerary_legs')
ORDER BY table_name, ordinal_position;

-- Exact case/version, no party details or document content.
SELECT id, idtra, version, modality_code, origin_country_code, destination_country_code,
       status, opening_data_json ->> 'polCatalogId' AS pol_catalog_id,
       opening_data_json ->> 'poeCatalogId' AS poe_catalog_id,
       opening_data_json ->> 'podCatalogId' AS pod_catalog_id,
       opening_data_json ->> 'shipmentType' AS shipment_type,
       opening_data_json ->> 'entryCountryCode' AS entry_country,
       (opening_data_json ->> 'sharedItineraryId') IS NOT NULL AS shared_itinerary_present,
       (opening_data_json ->> 'consolidationId') IS NOT NULL AS consolidation_present
FROM operations.operations_cases
WHERE id = '627adf5a-b390-484d-bfd9-009f2b09b1a8'::uuid;

SELECT s.id AS stage_id, s.department_code, s.status, s.version,
       p.actual_departure_at_utc,
       EXISTS (SELECT 1 FROM operations.operations_origin_transfers t
               WHERE t.origin_stage_id = s.id) AS recorded_origin_transfer
FROM operations.operations_case_stages s
LEFT JOIN operations.operations_origin_progress p ON p.case_stage_id = s.id
WHERE s.case_id = '627adf5a-b390-484d-bfd9-009f2b09b1a8'::uuid
ORDER BY s.department_code;

-- Include cancelled history separately. Do not treat a role-filtered API
-- response as proof that the database has no active legs.
SELECT id, sequence, status, version, transport_code, from_country_code, to_country_code,
       from_location_id, to_location_id, transit_stage_id, destination_stage_id,
       destination_kind, actual_departure_at_utc, actual_arrival_at_utc
FROM operations.operations_itinerary_legs
WHERE case_id = '627adf5a-b390-484d-bfd9-009f2b09b1a8'::uuid
ORDER BY sequence, status, id;

-- Aggregate active-case coverage; flag for review, never manufacture legs.
WITH legs AS (
  SELECT case_id, count(*) FILTER (WHERE status <> 'CANCELLED') AS active_legs,
         count(*) FILTER (WHERE status = 'CANCELLED') AS historical_legs
  FROM operations.operations_itinerary_legs GROUP BY case_id
)
SELECT c.modality_code, c.origin_country_code, c.destination_country_code,
       count(*) FILTER (WHERE coalesce(l.active_legs,0) = 0) AS no_active_legs,
       count(*) FILTER (WHERE coalesce(l.active_legs,0) = 0 AND coalesce(l.historical_legs,0) > 0) AS only_history,
       count(*) FILTER (WHERE coalesce(l.active_legs,0) > 0) AS with_active_legs
FROM operations.operations_cases c LEFT JOIN legs l ON l.case_id = c.id
WHERE c.status NOT IN ('CANCELLED','COMPLETED')
GROUP BY c.modality_code,c.origin_country_code,c.destination_country_code
ORDER BY c.modality_code,c.origin_country_code,c.destination_country_code;

ROLLBACK;
