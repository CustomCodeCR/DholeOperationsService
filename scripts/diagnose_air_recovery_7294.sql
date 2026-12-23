-- Read-only. No automatic repair and no changes to immutable accepted snapshots.
BEGIN TRANSACTION READ ONLY;
SET LOCAL statement_timeout = '30s';
WITH evidence AS (
 SELECT c.id, c.idtra,c.sequence_number,c.company_id,c.status,c.version,c.modality_code,
 q.quote_id,q.accepted_option_id,q.commercial_revision,q.snapshot_json,
 upper(q.snapshot_json->>'transportType') AS explicit_transport,
 upper(q.snapshot_json->>'shipmentMode') AS shipment_mode,
 upper(c.opening_data_json->>'transportType') AS actual_transport,
 upper(c.opening_data_json->>'shipmentType') AS actual_shipment,
 c.opening_data_json->>'polCatalogCode' AS actual_pol_code,c.opening_data_json->>'poeCatalogCode' AS actual_poe_code,
 q.snapshot_json#>>'{route,polCode}' AS pol_code,q.snapshot_json#>>'{route,poeCode}' AS poe_code,
 q.snapshot_json#>>'{route,polName}' AS pol,q.snapshot_json#>>'{route,poeName}' AS poe,
 (SELECT count(*) FROM jsonb_array_elements(CASE WHEN jsonb_typeof(q.snapshot_json->'costLines')='array' THEN q.snapshot_json->'costLines' ELSE '[]'::jsonb END) f
   WHERE f->>'costDetailType'='Freight') AS freight_count,
 (SELECT count(*) FROM jsonb_array_elements(CASE WHEN jsonb_typeof(q.snapshot_json->'costLines')='array' THEN q.snapshot_json->'costLines' ELSE '[]'::jsonb END) f
   WHERE f->>'costDetailType'='Freight' AND f->>'chargeBasis' IN ('PerKg','PerLb','Per100Kg')
     AND CASE WHEN jsonb_typeof(f->'quantity')='number' THEN (f->>'quantity')::numeric>0 ELSE false END) AS weight_freight_count,
 (coalesce(q.snapshot_json->>'consolidationId','') NOT IN ('','00000000-0000-0000-0000-000000000000') OR
  coalesce(q.snapshot_json->>'consolidationNumber','') NOT IN ('','0') OR EXISTS (
  SELECT 1 FROM jsonb_array_elements(CASE WHEN jsonb_typeof(q.snapshot_json->'costLines')='array' THEN q.snapshot_json->'costLines' ELSE '[]'::jsonb END) f
  WHERE coalesce(f->>'notes','') ~* 'LCL[[:space:]]*PROPIO|ConsolidadoId:|Fuente LCL:[[:space:]]*Propio')) AS own_maritime
 FROM operations.operations_cases c
 JOIN operations.operations_accepted_quote_snapshots q ON q.case_id=c.id
 WHERE c.aperture_type='AUTOMATIC'
), classified AS (
 SELECT *, CASE
 WHEN explicit_transport IN ('AIR','AÉREO','AEREO') OR shipment_mode IN ('AIR','AIRCONSOL') THEN 'AIR'
 WHEN shipment_mode='LCL' AND NOT own_maritime AND upper(pol_code) ~ '(^|_)APT(_|$)' AND upper(poe_code) ~ '(^|_)APT(_|$)' THEN 'AIR_LEGACY_EVIDENCE'
 WHEN coalesce(explicit_transport,'')='' AND shipment_mode='LCL' AND NOT own_maritime
  AND pol ~ '[(][A-Z]{3}[)][[:space:]]*$' AND poe ~ '[(][A-Z]{3}[)][[:space:]]*$'
  AND freight_count > 0 AND freight_count=weight_freight_count THEN 'AIR_LEGACY_EVIDENCE'
 ELSE 'OTHER_OR_UNCONFIRMED' END AS expected_profile
 FROM evidence
)
SELECT id,idtra,company_id,status,version,quote_id,accepted_option_id,commercial_revision,
 shipment_mode,explicit_transport,modality_code,actual_transport,actual_shipment,actual_pol_code,actual_poe_code,pol_code,poe_code,pol,poe,freight_count,weight_freight_count,own_maritime,expected_profile
 FROM classified
 WHERE sequence_number=13066 OR snapshot_json->>'quoteNumber'='QUO-00000-001013'
 OR (expected_profile IN ('AIR','AIR_LEGACY_EVIDENCE') AND (modality_code<>'AIR' OR actual_transport IS DISTINCT FROM 'AIR' OR actual_shipment IS DISTINCT FROM 'AIR' OR coalesce(actual_pol_code,'')='' OR coalesce(actual_poe_code,'')=''))
 ORDER BY idtra,commercial_revision;
SELECT c.idtra,s.id,s.department_code,s.status,s.team_id,s.version
 FROM operations.operations_cases c JOIN operations.operations_case_stages s ON s.case_id=c.id
 WHERE c.sequence_number=13066;
ROLLBACK;
