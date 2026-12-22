DO $$
DECLARE cid uuid='00000000-0000-0000-0000-000000000071'; future uuid='00000000-0000-0000-0000-000000000072';
 original jsonb='{"version":2,"savedAt":1797930000000,"step":2,"form":{"pol":"A","pod":"B","volumeValue":"001.50","isImo":null,"requiresPickup":true,"consolidationNumber":1,"services":["S","S"],"contactIds":[],"shippers":null,"pickupLocations":[{"address":"x","latitude":9.12345678,"longitude":null},{"address":"y"}],"deliveryLocations":[],"equipment":[{"equipmentType":"40HC","quantity":2,"unitConditions":[{"unitNumber":1,"isImo":true,"overweight":false,"imoClass":"3"},{"unitNumber":2,"isImo":null}]}],"legacyContainerConditions":{"isImo":true,"overweight":false},"serviceSelections":[{"id":"S","code":"X","label":"Flete"}],"supportDocuments":[{"id":"00000000-0000-0000-0000-000000000031","fileName":"invoice.pdf","category":"INVOICE","categoryLabel":"Factura","sizeInBytes":98765}]},"routeIds":{"pol":"P","poe":null,"pod":""}}';
 unknown jsonb='{"version":2,"form":{"shipmentType":"LCL","future":{"x":1}},"routeIds":{"pol":"P"}}';
BEGIN
 INSERT INTO operations.operations_manual_opening_drafts(id,payload_json) VALUES(cid,original),(future,unknown);
 PERFORM operations.backfill_manual_draft_relational(NULL,100);
 PERFORM operations.backfill_manual_draft_relational(NULL,100);
 IF (SELECT state FROM operations.manual_draft_relational_reconciliation WHERE draft_id=cid) IS DISTINCT FROM 'matched' THEN RAISE EXCEPTION 'known form not matched'; END IF;
 IF (SELECT payload FROM operations.manual_draft_relational_payload WHERE draft_id=cid) IS DISTINCT FROM original THEN RAISE EXCEPTION 'known form roundtrip'; END IF;
 IF (SELECT unmapped_payload FROM operations.operations_manual_draft_details WHERE draft_id=cid) IS DISTINCT FROM '{}'::jsonb THEN RAISE EXCEPTION 'known form residual'; END IF;
 IF (SELECT count(*) FROM operations.operations_manual_draft_strings WHERE draft_id=cid AND kind='services')<>2 THEN RAISE EXCEPTION 'duplicate services lost'; END IF;
 IF (SELECT count(*) FROM operations.operations_manual_draft_equipment_conditions WHERE draft_id=cid)<>2 THEN RAISE EXCEPTION 'equipment conditions lost'; END IF;
 IF (SELECT f_size_in_bytes FROM operations.operations_manual_draft_documents WHERE draft_id=cid) IS DISTINCT FROM 98765::numeric THEN RAISE EXCEPTION 'document metadata'; END IF;
 IF (SELECT state FROM operations.manual_draft_relational_reconciliation WHERE draft_id=future) IS DISTINCT FROM 'partial' THEN RAISE EXCEPTION 'unknown form falsely matched'; END IF;
 IF (SELECT payload FROM operations.manual_draft_relational_payload WHERE draft_id=future) IS DISTINCT FROM unknown THEN RAISE EXCEPTION 'unknown form lost'; END IF;
 IF EXISTS(SELECT 1 FROM operations.operations_manual_draft_form WHERE draft_id=future) THEN RAISE EXCEPTION 'unknown form partial children leaked'; END IF;
 IF NOT EXISTS(SELECT 1 FROM operations.operations_manual_draft_route WHERE draft_id=future) THEN RAISE EXCEPTION 'independent route mapping omitted'; END IF;
 UPDATE operations.manual_draft_relational_settings SET dual_write=true;
 UPDATE operations.operations_manual_opening_drafts SET payload_json='{"version":2,"form":{},"routeIds":{}}' WHERE id=cid;
 IF (SELECT state FROM operations.manual_draft_relational_reconciliation WHERE draft_id=cid) IS DISTINCT FROM 'matched' THEN RAISE EXCEPTION 'dual write'; END IF;
 IF EXISTS(SELECT 1 FROM operations.operations_manual_draft_equipment_conditions WHERE draft_id=cid) THEN RAISE EXCEPTION 'obsolete equipment conditions'; END IF;
 DELETE FROM operations.operations_manual_opening_drafts WHERE id=cid;
 IF EXISTS(SELECT 1 FROM operations.operations_manual_draft_form WHERE draft_id=cid) THEN RAISE EXCEPTION 'cascade'; END IF;
END $$;
